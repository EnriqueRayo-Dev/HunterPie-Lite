namespace HunterPie.Lite.Sync;

internal interface ISyncTransport : IAsyncDisposable
{
    bool IsConnected { get; }
    event Action<SyncWireEnvelope>? MessageReceived;
    event Action<bool, string?>? ConnectionChanged;

    Task ConnectAsync(Uri endpoint, CancellationToken ct);
    Task SendAsync(SyncWireEnvelope message, CancellationToken ct);
    Task DisconnectAsync(CancellationToken ct = default);
}
