using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;

namespace HunterPie.Lite.Sync;

/// <summary>
/// Non-admin embedded RFC 6455 WebSocket Hub built on TcpListener + WebSocket.CreateFromStream
/// (NO HttpListener, so it runs under asInvoker permissions on LAN / Tailscale / Radmin / ZeroTier).
/// Supports isolated multi-room routing, late-join cached state, host rotation, token check, and rate-limiting.
/// </summary>
internal sealed class DirectWebSocketHub : IAsyncDisposable
{
    private const string WebSocketGuid = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";
    private const int MaxHttpHeaderBytes = 8 * 1024;
    private const int MaxTotalConnections = 32;
    private const int MaxRooms = 16;
    private const int HelloTimeoutMs = 5000;
    private const int PeerSendTimeoutMs = 1500;

    private sealed class HubPeer(string id, string name, string roomId, WebSocket socket)
    {
        public string Id { get; } = id;
        public string Name { get; } = name;
        public string RoomId { get; } = roomId;
        public WebSocket Socket { get; } = socket;
        public SemaphoreSlim SendLock { get; } = new(1, 1);
        public volatile bool IsWelcomed;

        public async Task SendBytesAsync(byte[] utf8, CancellationToken ct)
        {
            if (Socket.State != WebSocketState.Open)
                return;

            using var sendCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            sendCts.CancelAfter(PeerSendTimeoutMs);
            bool acquired = false;
            try
            {
                await SendLock.WaitAsync(sendCts.Token).ConfigureAwait(false);
                acquired = true;
                if (Socket.State == WebSocketState.Open)
                    await Socket.SendAsync(utf8, WebSocketMessageType.Text, endOfMessage: true, sendCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // Slow or half-open peer timed out -> abort so it cannot stall other squad members.
                try { Socket.Abort(); } catch { }
            }
            catch
            {
                // Receive loop handles peer removal cleanly.
            }
            finally
            {
                if (acquired)
                    SendLock.Release();
            }
        }
    }

    private sealed class HubRoom(string roomId)
    {
        public SemaphoreSlim ControlLock { get; } = new(1, 1);
        public object Lock { get; } = new();
        public string RoomId { get; } = roomId;
        public bool IsRemoved { get; set; }
        public Dictionary<string, HubPeer> Peers { get; } = new(StringComparer.Ordinal);
        public string? HostPeerId { get; set; }
        public byte[]? LastStateBytes { get; set; }
        public Queue<long> StateTimestampsMs { get; } = new();
        public int NextPeerSeq { get; set; }

        public List<SyncPeerInfo> SnapshotPeersUnsafe()
        {
            var list = new List<SyncPeerInfo>(Peers.Count);
            foreach (HubPeer p in Peers.Values)
                list.Add(new SyncPeerInfo { Id = p.Id, Name = p.Name });
            return list;
        }
    }

    private readonly IPAddress _bindAddress;
    private readonly int _requestedPort;
    private readonly string? _requiredToken;
    private readonly object _roomsLock = new();
    private readonly Dictionary<string, HubRoom> _rooms = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<long, Task> _activeClientTasks = new();
    private readonly ConcurrentDictionary<long, WebSocket> _activeSockets = new();

    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptTask;
    private long _nextConnId;
    private bool _running;

    public int BoundPort { get; private set; }
    public bool IsRunning => _running;
    public Uri LoopbackUri => new($"ws://127.0.0.1:{BoundPort}/ws");

    public DirectWebSocketHub(IPAddress bindAddress, int port, string? requiredToken = null)
    {
        _bindAddress = bindAddress;
        _requestedPort = port;
        _requiredToken = string.IsNullOrEmpty(requiredToken) ? null : requiredToken;
    }

    public void Start()
    {
        if (_running)
            return;

        _cts = new CancellationTokenSource();
        _listener = new TcpListener(_bindAddress, _requestedPort);
        _listener.Start();
        BoundPort = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _running = true;
        _acceptTask = Task.Run(() => AcceptLoopAsync(_listener, _cts.Token));
    }

    public async Task StopAsync()
    {
        if (!_running)
            return;

        _running = false;
        CancellationTokenSource? cts = _cts;
        TcpListener? listener = _listener;
        Task? acceptTask = _acceptTask;
        _cts = null;
        _listener = null;
        _acceptTask = null;

        try { cts?.Cancel(); } catch { }
        try { listener?.Stop(); } catch { }

        foreach (var kv in _activeSockets)
        {
            try
            {
                if (kv.Value.State is WebSocketState.Open or WebSocketState.CloseReceived)
                    kv.Value.Abort();
            }
            catch { }
        }

        if (acceptTask is not null)
        {
            try { await acceptTask.WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false); } catch { }
        }

        Task[] remaining = _activeClientTasks.Values.ToArray();
        if (remaining.Length > 0)
        {
            try { await Task.WhenAll(remaining).WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); } catch { }
        }

        cts?.Dispose();
        lock (_roomsLock)
            _rooms.Clear();
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
            }
            catch
            {
                break;
            }

            if (_activeClientTasks.Count >= MaxTotalConnections)
            {
                try { client.Dispose(); } catch { }
                continue;
            }

            long connId = Interlocked.Increment(ref _nextConnId);
            Task task = HandleTcpClientAsync(client, connId, ct);
            _activeClientTasks[connId] = task;
            _ = task.ContinueWith(
                static (_, state) =>
                {
                    if (state is Tuple<DirectWebSocketHub, long> pair)
                        pair.Item1._activeClientTasks.TryRemove(pair.Item2, out Task? _);
                },
                Tuple.Create(this, connId),
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }
    }

    private async Task HandleTcpClientAsync(TcpClient tcpClient, long connId, CancellationToken ct)
    {
        tcpClient.NoDelay = true;
        WebSocket? ws = null;
        HubPeer? joinedPeer = null;
        HubRoom? joinedRoom = null;

        try
        {
            using NetworkStream stream = tcpClient.GetStream();
            string? wsKey = await ReadWebSocketUpgradeKeyAsync(stream, ct).ConfigureAwait(false);
            if (string.IsNullOrEmpty(wsKey))
            {
                byte[] badReq = Encoding.ASCII.GetBytes("HTTP/1.1 400 Bad Request\r\nConnection: close\r\n\r\n");
                await stream.WriteAsync(badReq, ct).ConfigureAwait(false);
                return;
            }

            string acceptKey = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(wsKey + WebSocketGuid)));
            string response =
                "HTTP/1.1 101 Switching Protocols\r\n" +
                "Upgrade: websocket\r\n" +
                "Connection: Upgrade\r\n" +
                $"Sec-WebSocket-Accept: {acceptKey}\r\n\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(response), ct).ConfigureAwait(false);
            await stream.FlushAsync(ct).ConfigureAwait(false);

            ws = WebSocket.CreateFromStream(stream, isServer: true, subProtocol: null, keepAliveInterval: TimeSpan.FromSeconds(15));
            _activeSockets[connId] = ws;

            byte[] buffer = new byte[SyncProtocol.MaxMessageBytes];
            long helloDeadlineMs = Environment.TickCount64 + HelloTimeoutMs;
            while (!ct.IsCancellationRequested && ws.State == WebSocketState.Open)
            {
                int total = 0;
                ValueWebSocketReceiveResult result = default;
                bool overflowed = false;

                CancellationTokenSource? helloTimeoutCts = null;
                CancellationToken receiveToken = ct;
                if (joinedPeer is null)
                {
                    long remainingHelloMs = helloDeadlineMs - Environment.TickCount64;
                    if (remainingHelloMs <= 0)
                    {
                        await TryCloseAsync(ws, WebSocketCloseStatus.PolicyViolation, "HELLO_TIMEOUT").ConfigureAwait(false);
                        return;
                    }
                    helloTimeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    helloTimeoutCts.CancelAfter((int)Math.Min(remainingHelloMs, HelloTimeoutMs));
                    receiveToken = helloTimeoutCts.Token;
                }

                try
                {
                    do
                    {
                        int remaining = buffer.Length - total;
                        if (remaining <= 0)
                        {
                            overflowed = true;
                            break;
                        }

                        result = await ws.ReceiveAsync(buffer.AsMemory(total, remaining), receiveToken).ConfigureAwait(false);
                        if (result.MessageType == WebSocketMessageType.Close)
                            return;

                        total += result.Count;
                    }
                    while (!result.EndOfMessage);
                }
                finally
                {
                    helloTimeoutCts?.Dispose();
                }

                if (overflowed)
                {
                    await SendErrorAsync(ws, "TOO_LARGE", "Message exceeded 16 KB limit.", ct).ConfigureAwait(false);
                    return;
                }

                if (result.MessageType != WebSocketMessageType.Text || total == 0)
                    continue;

                ReadOnlySpan<byte> frameSpan = buffer.AsSpan(0, total);
                if (!SyncProtocol.TryDeserialize(frameSpan, out SyncWireEnvelope? msg) || msg is null)
                {
                    await SendErrorAsync(ws, "BAD_JSON", "Invalid protocol frame.", ct).ConfigureAwait(false);
                    continue;
                }

                switch (msg.Type)
                {
                    case SyncProtocol.TypeHello:
                        {
                            if (joinedPeer is not null)
                                break;

                            var (ok, peer, room, errCode, errMsg) = await HandleHelloAsync(ws, msg, ct).ConfigureAwait(false);
                            if (!ok)
                            {
                                await SendErrorAsync(ws, errCode!, errMsg!, ct).ConfigureAwait(false);
                                await TryCloseAsync(ws, WebSocketCloseStatus.PolicyViolation, errCode!).ConfigureAwait(false);
                                return;
                            }
                            joinedPeer = peer;
                            joinedRoom = room;
                            break;
                        }

                    case SyncProtocol.TypeClaimHost:
                        if (joinedPeer is not null && joinedRoom is not null)
                            await HandleClaimHostAsync(joinedRoom, joinedPeer, ct).ConfigureAwait(false);
                        break;

                    case SyncProtocol.TypeReleaseHost:
                        if (joinedPeer is not null && joinedRoom is not null)
                            await HandleReleaseHostAsync(joinedRoom, joinedPeer, ct).ConfigureAwait(false);
                        break;

                    case SyncProtocol.TypeState:
                        if (joinedPeer is not null && joinedRoom is not null)
                            await HandleStateAsync(joinedRoom, joinedPeer, frameSpan.ToArray(), ct).ConfigureAwait(false);
                        break;

                    case SyncProtocol.TypePing:
                        {
                            byte[] pong = SyncProtocol.Serialize(new SyncWireEnvelope
                            {
                                Type = SyncProtocol.TypePong,
                                Ts = msg.Ts
                            });
                            if (joinedPeer is not null)
                                await joinedPeer.SendBytesAsync(pong, ct).ConfigureAwait(false);
                            else
                                await ws.SendAsync(pong, WebSocketMessageType.Text, endOfMessage: true, ct).ConfigureAwait(false);
                            break;
                        }
                }
            }
        }
        catch
        {
            // Peer closed or aborted cleanly.
        }
        finally
        {
            _activeSockets.TryRemove(connId, out _);
            if (joinedPeer is not null && joinedRoom is not null)
                await HandlePeerDisconnectedAsync(joinedRoom, joinedPeer, ct).ConfigureAwait(false);

            joinedPeer?.SendLock.Dispose();
            ws?.Dispose();
            tcpClient.Dispose();
        }
    }

    private async Task<(bool Ok, HubPeer? Peer, HubRoom? Room, string? ErrCode, string? ErrMsg)> HandleHelloAsync(
        WebSocket ws,
        SyncWireEnvelope msg,
        CancellationToken ct)
    {
        if (msg.Version != SyncProtocol.ProtocolVersion)
            return (false, null, null, "BAD_VERSION", $"Expected protocol version {SyncProtocol.ProtocolVersion}.");

        if (!SyncProtocol.TryNormalizeRoomId(msg.Room, out string roomId))
            return (false, null, null, "BAD_ROOM", "Invalid room identifier.");

        if (_requiredToken is not null && !ConstantTimeEquals(msg.Token, _requiredToken))
            return (false, null, null, "BAD_TOKEN", "Invalid room token.");

        while (true)
        {
            HubRoom room;
            lock (_roomsLock)
            {
                if (!_rooms.TryGetValue(roomId, out room!))
                {
                    if (_rooms.Count >= MaxRooms)
                        return (false, null, null, "HUB_FULL", "Maximum active rooms reached.");

                    room = new HubRoom(roomId);
                    _rooms[roomId] = room;
                }
            }

            await room.ControlLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                HubPeer peer;
                byte[] welcomeBytes;
                byte[]? cachedState;
                byte[] roomUpdateBytes;
                List<HubPeer> otherPeers;

                lock (_roomsLock)
                {
                    if (room.IsRemoved)
                        continue;

                    lock (room.Lock)
                    {
                        if (room.Peers.Count >= SyncProtocol.MaxPeersPerRoom)
                            return (false, null, null, "ROOM_FULL", "Room has reached maximum capacity.");

                        room.NextPeerSeq++;
                        string peerId = $"p{room.NextPeerSeq}";
                        string peerName = string.IsNullOrWhiteSpace(msg.Name) ? peerId : msg.Name.Trim();
                        if (peerName.Length > 32)
                            peerName = peerName[..32];

                        peer = new HubPeer(peerId, peerName, roomId, ws);
                        room.Peers[peerId] = peer;

                        if (room.HostPeerId is null && string.Equals(msg.Role, "host", StringComparison.OrdinalIgnoreCase))
                            room.HostPeerId = peerId;

                        List<SyncPeerInfo> peersSnapshot = room.SnapshotPeersUnsafe();
                        welcomeBytes = SyncProtocol.Serialize(new SyncWireEnvelope
                        {
                            Type = SyncProtocol.TypeWelcome,
                            Version = SyncProtocol.ProtocolVersion,
                            Room = roomId,
                            PeerId = peerId,
                            HostPeerId = room.HostPeerId,
                            Peers = peersSnapshot
                        });
                        cachedState = room.LastStateBytes;
                        roomUpdateBytes = SyncProtocol.Serialize(new SyncWireEnvelope
                        {
                            Type = SyncProtocol.TypeRoomUpdate,
                            Version = SyncProtocol.ProtocolVersion,
                            Room = roomId,
                            HostPeerId = room.HostPeerId,
                            Peers = peersSnapshot
                        });
                        otherPeers = new List<HubPeer>(room.Peers.Count);
                        foreach (HubPeer existing in room.Peers.Values)
                        {
                            if (existing.Id != peerId)
                                otherPeers.Add(existing);
                        }
                    }
                }

                await peer.SendBytesAsync(welcomeBytes, ct).ConfigureAwait(false);
                if (cachedState is not null)
                    await peer.SendBytesAsync(cachedState, ct).ConfigureAwait(false);

                byte[]? newerState;
                lock (room.Lock)
                {
                    peer.IsWelcomed = true;
                    newerState = room.LastStateBytes is not null && !ReferenceEquals(room.LastStateBytes, cachedState)
                        ? room.LastStateBytes
                        : null;
                }

                if (newerState is not null)
                    await peer.SendBytesAsync(newerState, ct).ConfigureAwait(false);

                if (otherPeers.Count > 0)
                    await BroadcastAsync(otherPeers, roomUpdateBytes, ct).ConfigureAwait(false);

                return (true, peer, room, null, null);
            }
            finally
            {
                room.ControlLock.Release();
            }
        }
    }

    private static async Task HandleClaimHostAsync(HubRoom room, HubPeer peer, CancellationToken ct)
    {
        await room.ControlLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            byte[]? updateBytes = null;
            List<HubPeer>? targets = null;

            lock (room.Lock)
            {
                if (room.IsRemoved || !room.Peers.ContainsKey(peer.Id) || room.HostPeerId == peer.Id)
                    return;

                room.HostPeerId = peer.Id;
                room.LastStateBytes = null;
                updateBytes = SyncProtocol.Serialize(new SyncWireEnvelope
                {
                    Type = SyncProtocol.TypeRoomUpdate,
                    Version = SyncProtocol.ProtocolVersion,
                    Room = room.RoomId,
                    HostPeerId = room.HostPeerId,
                    Peers = room.SnapshotPeersUnsafe()
                });
                targets = new List<HubPeer>(room.Peers.Values);
            }

            await BroadcastAsync(targets, updateBytes, ct).ConfigureAwait(false);
        }
        finally
        {
            room.ControlLock.Release();
        }
    }

    private static async Task HandleReleaseHostAsync(HubRoom room, HubPeer peer, CancellationToken ct)
    {
        await room.ControlLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            byte[]? updateBytes = null;
            List<HubPeer>? targets = null;

            lock (room.Lock)
            {
                if (room.IsRemoved || !room.Peers.ContainsKey(peer.Id) || room.HostPeerId != peer.Id)
                    return;

                room.HostPeerId = null;
                room.LastStateBytes = null;
                updateBytes = SyncProtocol.Serialize(new SyncWireEnvelope
                {
                    Type = SyncProtocol.TypeRoomUpdate,
                    Version = SyncProtocol.ProtocolVersion,
                    Room = room.RoomId,
                    HostPeerId = null,
                    Peers = room.SnapshotPeersUnsafe()
                });
                targets = new List<HubPeer>(room.Peers.Values);
            }

            await BroadcastAsync(targets, updateBytes, ct).ConfigureAwait(false);
        }
        finally
        {
            room.ControlLock.Release();
        }
    }

    private static async Task HandleStateAsync(HubRoom room, HubPeer sender, byte[] rawBytes, CancellationToken ct)
    {
        if (rawBytes.Length > SyncProtocol.MaxMessageBytes)
            return;

        List<HubPeer>? targets = null;
        bool rateLimited = false;
        long nowMs = Environment.TickCount64;

        lock (room.Lock)
        {
            if (room.HostPeerId != sender.Id)
                return;

            while (room.StateTimestampsMs.Count > 0 && nowMs - room.StateTimestampsMs.Peek() >= 1000)
                room.StateTimestampsMs.Dequeue();

            if (room.StateTimestampsMs.Count >= SyncProtocol.MaxHostFramesPerSecond)
            {
                rateLimited = true;
            }
            else
            {
                room.StateTimestampsMs.Enqueue(nowMs);
                room.LastStateBytes = rawBytes;
                targets = new List<HubPeer>(room.Peers.Count);
                foreach (HubPeer p in room.Peers.Values)
                {
                    if (p.Id != sender.Id && p.IsWelcomed)
                        targets.Add(p);
                }
            }
        }

        if (rateLimited)
        {
            byte[] err = SyncProtocol.Serialize(new SyncWireEnvelope
            {
                Type = SyncProtocol.TypeError,
                Code = "RATE_LIMIT",
                Message = "Host state rate limit exceeded."
            });
            await sender.SendBytesAsync(err, ct).ConfigureAwait(false);
            return;
        }

        if (targets is null || targets.Count == 0)
            return;

        await BroadcastAsync(targets, rawBytes, ct).ConfigureAwait(false);
    }

    private async Task HandlePeerDisconnectedAsync(HubRoom room, HubPeer peer, CancellationToken ct)
    {
        if (ct.IsCancellationRequested)
            return;

        try
        {
            await room.ControlLock.WaitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        try
        {
            byte[]? updateBytes = null;
            List<HubPeer>? targets = null;

            lock (_roomsLock)
            {
                lock (room.Lock)
                {
                    room.Peers.Remove(peer.Id);
                    if (room.HostPeerId == peer.Id)
                    {
                        room.HostPeerId = null;
                        room.LastStateBytes = null;
                    }

                    if (room.Peers.Count == 0)
                    {
                        room.IsRemoved = true;
                        _rooms.Remove(room.RoomId);
                        return;
                    }

                    updateBytes = SyncProtocol.Serialize(new SyncWireEnvelope
                    {
                        Type = SyncProtocol.TypeRoomUpdate,
                        Version = SyncProtocol.ProtocolVersion,
                        Room = room.RoomId,
                        HostPeerId = room.HostPeerId,
                        Peers = room.SnapshotPeersUnsafe()
                    });
                    targets = new List<HubPeer>(room.Peers.Values);
                }
            }

            if (targets is null || updateBytes is null)
                return;

            await BroadcastAsync(targets, updateBytes, ct).ConfigureAwait(false);
        }
        finally
        {
            room.ControlLock.Release();
        }
    }

    private static Task BroadcastAsync(List<HubPeer> targets, byte[] payload, CancellationToken ct)
    {
        if (targets.Count == 0)
            return Task.CompletedTask;
        if (targets.Count == 1)
            return targets[0].SendBytesAsync(payload, ct);

        Task[] tasks = new Task[targets.Count];
        for (int i = 0; i < targets.Count; i++)
            tasks[i] = targets[i].SendBytesAsync(payload, ct);
        return Task.WhenAll(tasks);
    }

    private static bool ConstantTimeEquals(string? provided, string expected)
    {
        if (string.IsNullOrEmpty(provided))
            return false;

        byte[] a = Encoding.UTF8.GetBytes(provided);
        byte[] b = Encoding.UTF8.GetBytes(expected);
        return CryptographicOperations.FixedTimeEquals(a, b);
    }

    private static async Task<string?> ReadWebSocketUpgradeKeyAsync(NetworkStream stream, CancellationToken ct)
    {
        using var headerTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        headerTimeout.CancelAfter(TimeSpan.FromSeconds(5));

        byte[] buf = new byte[MaxHttpHeaderBytes];
        int total = 0;
        int headerEnd = -1;

        while (total < buf.Length)
        {
            int read = await stream.ReadAsync(buf.AsMemory(total, buf.Length - total), headerTimeout.Token).ConfigureAwait(false);
            if (read <= 0)
                return null;

            total += read;
            headerEnd = FindHeaderEnd(buf.AsSpan(0, total));
            if (headerEnd >= 0)
                break;
        }

        if (headerEnd < 0)
            return null;

        string headersText = Encoding.ASCII.GetString(buf, 0, headerEnd);
        string[] lines = headersText.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0 || !lines[0].StartsWith("GET ", StringComparison.OrdinalIgnoreCase))
            return null;

        string? wsKey = null;
        bool hasUpgrade = false;
        for (int i = 1; i < lines.Length; i++)
        {
            int colon = lines[i].IndexOf(':');
            if (colon <= 0)
                continue;

            ReadOnlySpan<char> name = lines[i].AsSpan(0, colon).Trim();
            ReadOnlySpan<char> value = lines[i].AsSpan(colon + 1).Trim();
            // Reject browser-originated cross-site WebSocket hijack attempts (native ClientWebSocket never sends Origin).
            if (name.Equals("Origin", StringComparison.OrdinalIgnoreCase))
                return null;
            if (name.Equals("Sec-WebSocket-Key", StringComparison.OrdinalIgnoreCase))
                wsKey = value.ToString();
            else if (name.Equals("Upgrade", StringComparison.OrdinalIgnoreCase) && value.Equals("websocket", StringComparison.OrdinalIgnoreCase))
                hasUpgrade = true;
        }

        return hasUpgrade && !string.IsNullOrWhiteSpace(wsKey) ? wsKey : null;
    }

    private static int FindHeaderEnd(ReadOnlySpan<byte> data)
    {
        for (int i = 0; i <= data.Length - 4; i++)
        {
            if (data[i] == '\r' && data[i + 1] == '\n' && data[i + 2] == '\r' && data[i + 3] == '\n')
                return i;
        }
        return -1;
    }

    private static async Task SendErrorAsync(WebSocket ws, string code, string message, CancellationToken ct)
    {
        if (ws.State != WebSocketState.Open)
            return;

        try
        {
            byte[] bytes = SyncProtocol.Serialize(new SyncWireEnvelope
            {
                Type = SyncProtocol.TypeError,
                Code = code,
                Message = message
            });
            await ws.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, ct).ConfigureAwait(false);
        }
        catch { }
    }

    private static async Task TryCloseAsync(WebSocket ws, WebSocketCloseStatus status, string desc)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
            if (ws.State is WebSocketState.Open or WebSocketState.CloseReceived)
                await ws.CloseAsync(status, desc, cts.Token).ConfigureAwait(false);
        }
        catch { }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
    }
}
