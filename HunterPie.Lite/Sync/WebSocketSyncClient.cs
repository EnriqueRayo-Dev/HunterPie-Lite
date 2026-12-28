using System.Net.WebSockets;

namespace HunterPie.Lite.Sync;

/// <summary>
/// Lightweight WebSocket client using .NET 10 BCL with serialized sends, strict 16 KB message cap,
/// and clean teardown with zero unobserved exceptions.
/// </summary>
internal sealed class WebSocketSyncClient : ISyncTransport
{
    private readonly object _lifecycleLock = new();
    private readonly SemaphoreSlim _sendLock = new(1, 1);

    private ClientWebSocket? _socket;
    private CancellationTokenSource? _receiveCts;
    private Task? _receiveTask;
    private int _generation;
    private bool _disposed;

    public bool IsConnected
    {
        get
        {
            lock (_lifecycleLock)
                return _socket?.State == WebSocketState.Open;
        }
    }

    public event Action<SyncWireEnvelope>? MessageReceived;
    public event Action<bool, string?>? ConnectionChanged;

    public async Task ConnectAsync(Uri endpoint, CancellationToken ct)
    {
        await DisconnectAsync(ct).ConfigureAwait(false);

        var ws = new ClientWebSocket();
        ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(15);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(6));

        try
        {
            await ws.ConnectAsync(endpoint, timeoutCts.Token).ConfigureAwait(false);
        }
        catch
        {
            ws.Dispose();
            throw;
        }

        int myGen;
        CancellationTokenSource receiveCts = new();
        lock (_lifecycleLock)
        {
            if (_disposed)
            {
                ws.Dispose();
                receiveCts.Dispose();
                throw new ObjectDisposedException(nameof(WebSocketSyncClient));
            }

            _generation++;
            myGen = _generation;
            _socket = ws;
            _receiveCts = receiveCts;
            _receiveTask = Task.Run(() => ReceiveLoopAsync(ws, myGen, receiveCts.Token));
        }

        ConnectionChanged?.Invoke(true, null);
    }

    public async Task SendAsync(SyncWireEnvelope message, CancellationToken ct)
    {
        ClientWebSocket? ws;
        lock (_lifecycleLock)
            ws = _socket;

        if (ws is null || ws.State != WebSocketState.Open)
            return;

        byte[] payload = SyncProtocol.Serialize(message);
        if (payload.Length > SyncProtocol.MaxMessageBytes)
            throw new InvalidOperationException($"Sync payload exceeded {SyncProtocol.MaxMessageBytes} bytes ({payload.Length}).");

        await _sendLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (ws.State == WebSocketState.Open)
                await ws.SendAsync(payload, WebSocketMessageType.Text, endOfMessage: true, ct).ConfigureAwait(false);
        }
        finally
        {
            _sendLock.Release();
        }
    }

    public async Task DisconnectAsync(CancellationToken ct = default)
    {
        ClientWebSocket? ws;
        CancellationTokenSource? cts;
        Task? rxTask;
        bool wasConnected;

        lock (_lifecycleLock)
        {
            _generation++;
            ws = _socket;
            cts = _receiveCts;
            rxTask = _receiveTask;
            wasConnected = ws is not null && ws.State == WebSocketState.Open;
            _socket = null;
            _receiveCts = null;
            _receiveTask = null;
        }

        if (cts is not null)
        {
            try { cts.Cancel(); } catch { }
        }

        if (ws is not null)
        {
            try
            {
                if (ws.State is WebSocketState.Open or WebSocketState.CloseReceived)
                {
                    using var closeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    closeCts.CancelAfter(TimeSpan.FromMilliseconds(500));
                    await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", closeCts.Token).ConfigureAwait(false);
                }
            }
            catch { }
        }

        if (rxTask is not null)
        {
            try
            {
                await rxTask.WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false);
            }
            catch { }
        }

        cts?.Dispose();
        ws?.Dispose();

        if (wasConnected)
            ConnectionChanged?.Invoke(false, "disconnected");
    }

    private async Task ReceiveLoopAsync(ClientWebSocket ws, int myGen, CancellationToken ct)
    {
        byte[] buffer = new byte[SyncProtocol.MaxMessageBytes];
        string? disconnectReason = null;

        try
        {
            while (!ct.IsCancellationRequested && ws.State == WebSocketState.Open)
            {
                int total = 0;
                ValueWebSocketReceiveResult result = default;
                bool overflowed = false;

                do
                {
                    int remaining = buffer.Length - total;
                    if (remaining <= 0)
                    {
                        overflowed = true;
                        break;
                    }

                    result = await ws.ReceiveAsync(buffer.AsMemory(total, remaining), ct).ConfigureAwait(false);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        disconnectReason = ws.CloseStatusDescription ?? "closed";
                        return;
                    }

                    total += result.Count;
                }
                while (!result.EndOfMessage);

                if (overflowed)
                {
                    disconnectReason = "frame_too_large";
                    return;
                }

                if (result.MessageType != WebSocketMessageType.Text || total == 0)
                    continue;

                if (SyncProtocol.TryDeserialize(buffer.AsSpan(0, total), out SyncWireEnvelope? env) && env is not null)
                {
                    try { MessageReceived?.Invoke(env); } catch { }
                }
            }
        }
        catch (OperationCanceledException)
        {
            disconnectReason = "cancelled";
        }
        catch (Exception ex)
        {
            disconnectReason = ex.Message;
        }
        finally
        {
            bool notify = false;
            lock (_lifecycleLock)
            {
                if (_generation == myGen)
                {
                    _socket = null;
                    _receiveTask = null;
                    _receiveCts = null;
                    notify = true;
                }
            }

            if (notify)
            {
                try { ws.Dispose(); } catch { }
                ConnectionChanged?.Invoke(false, disconnectReason ?? "closed");
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        lock (_lifecycleLock)
            _disposed = true;

        await DisconnectAsync().ConfigureAwait(false);
        _sendLock.Dispose();
    }
}
