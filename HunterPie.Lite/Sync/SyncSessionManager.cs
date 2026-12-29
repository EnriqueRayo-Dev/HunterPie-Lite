using HunterPie.Lite.Backend;
using HunterPie.Lite.Config;
using System.Net;

namespace HunterPie.Lite.Sync;

public enum SyncConnectionState
{
    Off,
    IdleSolo,
    Connecting,
    Hosting,
    ConnectedAsClient,
    FallbackLocal,
    Reconnecting,
    Error
}

public sealed record SyncStatusSnapshot(
    SyncConnectionState State,
    string ActiveRoomId,
    string PeerId,
    string HostPeerId,
    string HostName,
    int PeerCount,
    long RttMs,
    bool IsLocalHost,
    bool UsingRemoteData,
    string LastError)
{
    public static SyncStatusSnapshot Off { get; } = new(
        SyncConnectionState.Off,
        string.Empty,
        string.Empty,
        string.Empty,
        string.Empty,
        0,
        0,
        false,
        false,
        string.Empty);
}

/// <summary>
/// Orchestrates v2 Host -> Client sync across Auto-Room (SHA-256 anchored to Slot 0),
/// Manual Room codes, Direct LAN/VPN embedded WebSocket hub, and configurable BYOR Relay URLs.
/// </summary>
internal sealed class SyncSessionManager : IAsyncDisposable, IDisposable
{
    private static readonly int[] ReconnectBackoffMs = [1000, 2000, 4000, 8000, 15000];

    private readonly LiteConfig _config;
    private readonly Func<ISyncTransport> _transportFactory;
    private readonly Func<long> _clockMs;
    private readonly object _lock = new();

    private DirectWebSocketHub? _directHub;
    private int _directHubPort;
    private string? _directHubToken;
    private ISyncTransport? _transport;
    private CancellationTokenSource? _sessionCts;
    private Task? _sessionTask;
    private Task? _publishTask;
    private readonly SemaphoreSlim _publishSignal = new(0, 1);

    private int _loopGeneration;
    private string? _desiredRoomId;
    private string _desiredRole = "client";
    private Uri? _activeEndpoint;
    private const long HostlessFallbackDelayMs = 1500;

    private bool _manualHostYielded;
    private bool _explicitHostRelease;
    private bool _fatalAuthError;
    private long _hostlessSinceMs;
    private long _lastAutoClaimAttemptMs = long.MinValue / 2;

    private RawHuntSnapshot _latestLocalRaw = RawHuntSnapshot.Empty;
    private LocalClientContext? _latestLocalContext;
    private RawHuntSnapshot? _pendingHostSnapshot;
    private long _lastPublishMs = long.MinValue / 2;
    private int _lastPublishedDigest;
    private long _sendSeq;

    private RemoteSyncState? _remoteState;
    private bool _wasStaleFallback;
    private Dictionary<string, string> _peersById = new(StringComparer.Ordinal);
    private SyncStatusSnapshot _status = SyncStatusSnapshot.Off;
    private bool _disposed;

    public SyncStatusSnapshot Status
    {
        get
        {
            lock (_lock)
                return _status;
        }
    }

    public int ActiveDirectHubPort => _directHub?.BoundPort ?? 0;

    public event Action<SyncStatusSnapshot>? StatusChanged;
    public event Action? RemoteStateUpdated;

    public SyncSessionManager(
        LiteConfig config,
        Func<ISyncTransport>? transportFactory = null,
        Func<long>? clockMs = null)
    {
        _config = config;
        _transportFactory = transportFactory ?? (static () => new WebSocketSyncClient());
        _clockMs = clockMs ?? (static () => Environment.TickCount64);
    }

    public async Task ApplyConfigAsync()
    {
        SyncOptions opts = _config.Sync;
        opts.Sanitize();

        if (opts.Mode == SyncMode.Off)
        {
            await DisconnectAsync().ConfigureAwait(false);
            SetStatus(SyncStatusSnapshot.Off);
            return;
        }

        // Start or stop embedded DirectWebSocketHub as needed (restarts cleanly if port or token changed)
        if (opts.Transport == SyncTransportKind.DirectLan && opts.HostDirectHub)
        {
            string? requiredToken = string.IsNullOrWhiteSpace(opts.RelayToken) ? null : opts.RelayToken.Trim();
            bool needsRestart = _directHub is null
                || !_directHub.IsRunning
                || _directHubPort != opts.DirectPort
                || !string.Equals(_directHubToken, requiredToken, StringComparison.Ordinal);

            if (needsRestart)
            {
                await StopDirectHubAsync().ConfigureAwait(false);
                try
                {
                    _directHub = new DirectWebSocketHub(IPAddress.Any, opts.DirectPort, requiredToken);
                    _directHub.Start();
                    _directHubPort = opts.DirectPort;
                    _directHubToken = requiredToken;
                }
                catch (Exception ex)
                {
                    await StopTransportLoopAsync().ConfigureAwait(false);
                    SetStatus(SyncStatusSnapshot.Off with { State = SyncConnectionState.Error, LastError = ex.Message });
                    return;
                }
            }
        }
        else
        {
            await StopDirectHubAsync().ConfigureAwait(false);
        }

        if (!TryResolveEndpoint(opts, out Uri? endpoint, out string? error))
        {
            await StopTransportLoopAsync().ConfigureAwait(false);
            SetStatus(SyncStatusSnapshot.Off with { State = SyncConnectionState.Error, LastError = error ?? "Invalid endpoint" });
            return;
        }

        if (opts.Mode == SyncMode.ManualRoom)
        {
            if (string.IsNullOrWhiteSpace(opts.RoomCode))
            {
                if (opts.Transport == SyncTransportKind.DirectLan && opts.HostDirectHub)
                {
                    opts.RoomCode = SyncProtocol.GenerateRoomCode();
                }
                else
                {
                    await StopTransportLoopAsync().ConfigureAwait(false);
                    SetStatus(SyncStatusSnapshot.Off with { State = SyncConnectionState.Error, LastError = "Room code required." });
                    return;
                }
            }

            if (!SyncProtocol.TryNormalizeRoomId(opts.RoomCode, out string normalizedRoom))
            {
                await StopTransportLoopAsync().ConfigureAwait(false);
                SetStatus(SyncStatusSnapshot.Off with { State = SyncConnectionState.Error, LastError = "Invalid room code." });
                return;
            }

            opts.RoomCode = normalizedRoom;
            bool isHostRole = opts.AutoClaimHost && (opts.HostDirectHub || (_latestLocalContext?.IsLocalQuestLeader ?? false));
            await StartRoomConnectionAsync(normalizedRoom, isHostRole ? "host" : "client", endpoint!).ConfigureAwait(false);
            return;
        }

        // SyncMode.Auto: connect only once a >1-human group is active
        RawHuntSnapshot raw;
        LocalClientContext? ctx;
        lock (_lock)
        {
            raw = _latestLocalRaw;
            ctx = _latestLocalContext;
        }

        AutoRoomIdentity? autoRoom = ctx is not null ? AutoRoomKeyCalculator.TryCompute(raw, ctx) : null;
        if (autoRoom is { } identity)
        {
            string role = (identity.IsLocalLeader && opts.AutoClaimHost) ? "host" : "client";
            await StartRoomConnectionAsync(identity.RoomId, role, endpoint!).ConfigureAwait(false);
        }
        else
        {
            await StopTransportLoopAsync().ConfigureAwait(false);
            lock (_lock)
            {
                _desiredRoomId = null;
                _activeEndpoint = endpoint;
                _remoteState = null;
            }
            SetStatus(SyncStatusSnapshot.Off with { State = SyncConnectionState.IdleSolo });
        }
    }

    public void OnLocalRawSnapshotCaptured(RawHuntSnapshot raw, LocalClientContext local)
    {
        if (_disposed)
            return;

        SyncOptions opts = _config.Sync;
        string? roomToJoin = null;
        string roleToJoin = "client";
        bool shouldDisconnectToSolo = false;
        bool shouldAutoClaim = false;
        Uri? endpointToUse = null;

        lock (_lock)
        {
            _latestLocalRaw = raw;
            _latestLocalContext = local;

            if (opts.Mode == SyncMode.Off)
                return;

            long nowMs = _clockMs();

            if (opts.Mode == SyncMode.Auto)
            {
                AutoRoomIdentity? autoRoom = AutoRoomKeyCalculator.TryCompute(raw, local);
                if (autoRoom is null)
                {
                    if (_desiredRoomId is not null)
                    {
                        _desiredRoomId = null;
                        _manualHostYielded = false;
                        shouldDisconnectToSolo = true;
                    }
                    else if (_status.State != SyncConnectionState.IdleSolo && _status.State != SyncConnectionState.Error)
                    {
                        SetStatusUnsafe(SyncStatusSnapshot.Off with { State = SyncConnectionState.IdleSolo });
                    }
                }
                else
                {
                    AutoRoomIdentity id = autoRoom.Value;
                    if (!string.Equals(_desiredRoomId, id.RoomId, StringComparison.Ordinal))
                    {
                        if (TryResolveEndpoint(opts, out endpointToUse, out _))
                        {
                            _manualHostYielded = false;
                            roomToJoin = id.RoomId;
                            roleToJoin = (id.IsLocalLeader && opts.AutoClaimHost) ? "host" : "client";
                        }
                    }
                    else if (_transport?.IsConnected == true
                        && opts.AutoClaimHost
                        && !_status.IsLocalHost
                        && !_manualHostYielded
                        && (nowMs - _lastAutoClaimAttemptMs) >= 2000)
                    {
                        bool hostlessFallback = string.IsNullOrEmpty(_status.HostPeerId)
                            && _peersById.Count >= 2
                            && _hostlessSinceMs > 0
                            && (nowMs - _hostlessSinceMs) >= HostlessFallbackDelayMs
                            && IsLowestPeerIdUnsafe(_status.PeerId);

                        if (id.IsLocalLeader || hostlessFallback)
                        {
                            _lastAutoClaimAttemptMs = nowMs;
                            shouldAutoClaim = true;
                        }
                    }
                }
            }
            else if (opts.Mode == SyncMode.ManualRoom
                && _transport?.IsConnected == true
                && opts.AutoClaimHost
                && !_status.IsLocalHost
                && !_manualHostYielded
                && !_explicitHostRelease
                && (nowMs - _lastAutoClaimAttemptMs) >= 2000)
            {
                bool noActiveHost = string.IsNullOrEmpty(_status.HostPeerId);
                bool hostlessFallback = noActiveHost
                    && _peersById.Count >= 2
                    && _hostlessSinceMs > 0
                    && (nowMs - _hostlessSinceMs) >= HostlessFallbackDelayMs
                    && IsLowestPeerIdUnsafe(_status.PeerId);

                // Never steal Host from an active room host just because a friend is solo (Slot 0) in camp;
                // only claim over an existing host when genuinely leading a multiplayer quest (>1 human).
                bool isMultiplayerQuestLeader = local.IsLocalQuestLeader && raw.IsInQuest && CountHumans(raw) > 1;
                if ((noActiveHost && (local.IsLocalQuestLeader || hostlessFallback)) || isMultiplayerQuestLeader)
                {
                    _lastAutoClaimAttemptMs = nowMs;
                    shouldAutoClaim = true;
                }
            }

            if (_status.IsLocalHost && _transport?.IsConnected == true)
                QueueHostPublishUnsafe(raw, nowMs, forceImmediate: false);
        }

        if (shouldDisconnectToSolo)
        {
            _ = Task.Run(async () =>
            {
                await StopTransportLoopAsync().ConfigureAwait(false);
                lock (_lock)
                {
                    if (_desiredRoomId is null && _config.Sync.Mode == SyncMode.Auto)
                        SetStatusUnsafe(SyncStatusSnapshot.Off with { State = SyncConnectionState.IdleSolo });
                }
            });
            return;
        }

        if (roomToJoin is not null && endpointToUse is not null)
        {
            _ = Task.Run(() => StartRoomConnectionAsync(roomToJoin, roleToJoin, endpointToUse));
            return;
        }

        if (shouldAutoClaim)
            _ = Task.Run(() => SendEnvelopeBestEffortAsync(new SyncWireEnvelope { Type = SyncProtocol.TypeClaimHost, Version = SyncProtocol.ProtocolVersion }));
    }

    public RawHuntSnapshot MergeSnapshot(RawHuntSnapshot local, LocalClientContext localCtx)
    {
        SyncOptions opts = _config.Sync;
        if (opts.Mode == SyncMode.Off)
            return local;

        RemoteSyncState? remote;
        bool isLocalHost;
        SyncConnectionState curState;
        lock (_lock)
        {
            remote = _remoteState;
            isLocalHost = _status.IsLocalHost;
            curState = _status.State;
        }

        if (isLocalHost || remote is null)
            return local;

        long nowMs = _clockMs();
        MergeResult merged = HybridSnapshotMerger.Merge(local, localCtx, remote, opts, nowMs);

        bool changed = false;
        SyncStatusSnapshot? nextStatus = null;
        lock (_lock)
        {
            if (merged.IsStaleFallback != _wasStaleFallback)
            {
                _wasStaleFallback = merged.IsStaleFallback;
                if (merged.IsStaleFallback && _status.State == SyncConnectionState.ConnectedAsClient)
                {
                    _status = _status with { State = SyncConnectionState.FallbackLocal, UsingRemoteData = false };
                    nextStatus = _status;
                    changed = true;
                }
                else if (!merged.IsStaleFallback && _status.State == SyncConnectionState.FallbackLocal && _transport?.IsConnected == true)
                {
                    _status = _status with { State = SyncConnectionState.ConnectedAsClient, UsingRemoteData = true };
                    nextStatus = _status;
                    changed = true;
                }
            }
            else if (curState == SyncConnectionState.ConnectedAsClient)
            {
                bool usingRemote = merged.UsedRemoteMonsters || merged.UsedRemoteDamage || merged.UsedRemoteDeaths;
                if (_status.UsingRemoteData != usingRemote)
                {
                    _status = _status with { UsingRemoteData = usingRemote };
                    nextStatus = _status;
                    changed = true;
                }
            }
        }

        if (changed && nextStatus is not null)
            StatusChanged?.Invoke(nextStatus);

        return merged.EffectiveSnapshot;
    }

    public async Task ClaimHostAsync()
    {
        lock (_lock)
        {
            _manualHostYielded = false;
            _explicitHostRelease = false;
        }

        await SendEnvelopeBestEffortAsync(new SyncWireEnvelope
        {
            Type = SyncProtocol.TypeClaimHost,
            Version = SyncProtocol.ProtocolVersion
        }).ConfigureAwait(false);
    }

    public async Task ReleaseHostAsync()
    {
        lock (_lock)
        {
            _manualHostYielded = true;
            _explicitHostRelease = true;
        }

        await SendEnvelopeBestEffortAsync(new SyncWireEnvelope
        {
            Type = SyncProtocol.TypeReleaseHost,
            Version = SyncProtocol.ProtocolVersion
        }).ConfigureAwait(false);
    }

    public async Task DisconnectAsync()
    {
        await StopTransportLoopAsync().ConfigureAwait(false);
        await StopDirectHubAsync().ConfigureAwait(false);

        lock (_lock)
        {
            _desiredRoomId = null;
            _remoteState = null;
            _wasStaleFallback = false;
            _fatalAuthError = false;
            _hostlessSinceMs = 0;
            _peersById.Clear();
            _manualHostYielded = false;
            _explicitHostRelease = false;
            _lastPublishedDigest = 0;
            _lastPublishMs = long.MinValue / 2;
        }
    }

    private async Task StartRoomConnectionAsync(string roomId, string role, Uri endpoint)
    {
        if (_disposed)
            return;

        await StopTransportLoopAsync().ConfigureAwait(false);

        CancellationTokenSource cts = new();
        int myGen;
        lock (_lock)
        {
            if (_disposed)
            {
                cts.Dispose();
                return;
            }

            _loopGeneration++;
            myGen = _loopGeneration;
            _desiredRoomId = roomId;
            _desiredRole = role;
            _activeEndpoint = endpoint;
            _remoteState = null;
            _wasStaleFallback = false;
            _fatalAuthError = false;
            _hostlessSinceMs = 0;
            _manualHostYielded = false;
            _explicitHostRelease = false;
            _peersById.Clear();
            _lastPublishedDigest = 0;
            _lastPublishMs = long.MinValue / 2;
            _sessionCts = cts;
            _sessionTask = Task.Run(() => ConnectionLoopAsync(endpoint, roomId, role, myGen, cts.Token));
            _publishTask = Task.Run(() => PublishPumpAsync(myGen, cts.Token));
            SetStatusUnsafe(new SyncStatusSnapshot(
                SyncConnectionState.Connecting,
                roomId,
                string.Empty,
                string.Empty,
                string.Empty,
                0,
                0,
                false,
                false,
                string.Empty));
        }
    }

    private async Task StopTransportLoopAsync()
    {
        CancellationTokenSource? cts;
        ISyncTransport? transport;
        Task? sessionTask;
        Task? publishTask;

        lock (_lock)
        {
            _loopGeneration++;
            cts = _sessionCts;
            transport = _transport;
            sessionTask = _sessionTask;
            publishTask = _publishTask;
            _sessionCts = null;
            _transport = null;
            _sessionTask = null;
            _publishTask = null;
            _pendingHostSnapshot = null;
        }

        try { cts?.Cancel(); } catch { }

        if (transport is not null)
        {
            try { await transport.DisposeAsync().ConfigureAwait(false); } catch { }
        }

        if (sessionTask is not null)
        {
            try { await sessionTask.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); } catch { }
        }

        if (publishTask is not null)
        {
            try { await publishTask.WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false); } catch { }
        }

        cts?.Dispose();
    }

    private async Task StopDirectHubAsync()
    {
        DirectWebSocketHub? hub;
        lock (_lock)
        {
            hub = _directHub;
            _directHub = null;
            _directHubPort = 0;
            _directHubToken = null;
        }

        if (hub is not null)
        {
            try { await hub.DisposeAsync().ConfigureAwait(false); } catch { }
        }
    }

    private async Task ConnectionLoopAsync(Uri endpoint, string roomId, string initialRole, int myGen, CancellationToken ct)
    {
        int attempt = 0;

        while (!ct.IsCancellationRequested)
        {
            ISyncTransport transport = _transportFactory();
            var disconnectedTcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);

            void OnMsg(SyncWireEnvelope env) => HandleIncomingMessage(env, myGen);
            void OnConn(bool connected, string? reason)
            {
                if (!connected)
                    disconnectedTcs.TrySetResult(reason);
            }

            transport.MessageReceived += OnMsg;
            transport.ConnectionChanged += OnConn;

            try
            {
                lock (_lock)
                {
                    if (_loopGeneration != myGen || ct.IsCancellationRequested)
                        return;
                    _transport = transport;
                }

                Uri connectUri = BuildRoomEndpointUri(endpoint, roomId);
                await transport.ConnectAsync(connectUri, ct).ConfigureAwait(false);
                attempt = 0;

                string myName;
                string? token;
                lock (_lock)
                {
                    myName = string.IsNullOrWhiteSpace(_latestLocalContext?.LocalPlayerName)
                        ? Environment.UserName
                        : _latestLocalContext!.LocalPlayerName;
                    token = !string.IsNullOrWhiteSpace(_config.Sync.RelayToken)
                        ? _config.Sync.RelayToken.Trim()
                        : null;
                }

                await transport.SendAsync(new SyncWireEnvelope
                {
                    Type = SyncProtocol.TypeHello,
                    Version = SyncProtocol.ProtocolVersion,
                    Room = roomId,
                    Name = myName,
                    Role = initialRole,
                    Token = token
                }, ct).ConfigureAwait(false);

                using var pingTimer = new PeriodicTimer(TimeSpan.FromSeconds(5));
                Task pingLoop = Task.Run(async () =>
                {
                    try
                    {
                        while (await pingTimer.WaitForNextTickAsync(ct).ConfigureAwait(false))
                        {
                            if (!transport.IsConnected)
                                break;

                            await transport.SendAsync(new SyncWireEnvelope
                            {
                                Type = SyncProtocol.TypePing,
                                Ts = _clockMs()
                            }, ct).ConfigureAwait(false);
                        }
                    }
                    catch { }
                }, ct);

                await Task.WhenAny(disconnectedTcs.Task, Task.Delay(Timeout.Infinite, ct)).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                lock (_lock)
                {
                    if (_loopGeneration == myGen && !_fatalAuthError)
                        SetStatusUnsafe(_status with { State = SyncConnectionState.Reconnecting, LastError = ex.Message, UsingRemoteData = false });
                }
            }
            finally
            {
                transport.MessageReceived -= OnMsg;
                transport.ConnectionChanged -= OnConn;
                try { await transport.DisposeAsync().ConfigureAwait(false); } catch { }
                lock (_lock)
                {
                    if (ReferenceEquals(_transport, transport))
                        _transport = null;
                }
            }

            if (ct.IsCancellationRequested)
                break;

            lock (_lock)
            {
                if (_fatalAuthError || _loopGeneration != myGen)
                    break;
                SetStatusUnsafe(_status with { State = SyncConnectionState.Reconnecting, UsingRemoteData = false });
            }

            int delayMs = ReconnectBackoffMs[Math.Min(attempt, ReconnectBackoffMs.Length - 1)] + Random.Shared.Next(0, 300);
            attempt++;
            try { await Task.Delay(delayMs, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
    }

    private async Task PublishPumpAsync(int myGen, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await _publishSignal.WaitAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            RawHuntSnapshot? toSend;
            ISyncTransport? transport;
            long seq;

            lock (_lock)
            {
                if (_loopGeneration != myGen)
                    break;

                toSend = _pendingHostSnapshot;
                _pendingHostSnapshot = null;
                transport = _transport;
                if (toSend is null || !_status.IsLocalHost || transport?.IsConnected != true)
                    continue;

                seq = ++_sendSeq;
            }

            try
            {
                SyncWireEnvelope env = SyncProtocol.BuildStateEnvelopeWithinLimit(seq, _clockMs(), toSend);
                await transport.SendAsync(env, ct).ConfigureAwait(false);
            }
            catch
            {
                // Connection loop handles reconnect cleanly.
            }
        }
    }

    private void HandleIncomingMessage(SyncWireEnvelope env, int myGen)
    {
        bool notifyRemote = false;
        SyncStatusSnapshot? statusToPublish = null;

        lock (_lock)
        {
            if (_loopGeneration != myGen)
                return;

            switch (env.Type)
            {
                case SyncProtocol.TypeWelcome:
                    {
                        UpdatePeersUnsafe(env.Peers);
                        string peerId = env.PeerId ?? string.Empty;
                        string hostPeerId = env.HostPeerId ?? string.Empty;
                        bool isLocalHost = !string.IsNullOrEmpty(peerId) && peerId == hostPeerId;
                        string hostName = ResolveHostNameUnsafe(hostPeerId);

                        if (string.IsNullOrEmpty(hostPeerId))
                        {
                            if (_hostlessSinceMs == 0)
                                _hostlessSinceMs = _clockMs();
                        }
                        else
                        {
                            _hostlessSinceMs = 0;
                        }

                        _status = new SyncStatusSnapshot(
                            State: isLocalHost ? SyncConnectionState.Hosting : SyncConnectionState.ConnectedAsClient,
                            ActiveRoomId: env.Room ?? _desiredRoomId ?? string.Empty,
                            PeerId: peerId,
                            HostPeerId: hostPeerId,
                            HostName: hostName,
                            PeerCount: _peersById.Count,
                            RttMs: _status.RttMs,
                            IsLocalHost: isLocalHost,
                            UsingRemoteData: !isLocalHost && _remoteState is not null,
                            LastError: string.Empty
                        );
                        statusToPublish = _status;

                        if (isLocalHost)
                            QueueHostPublishUnsafe(_latestLocalRaw, _clockMs(), forceImmediate: true);
                        break;
                    }

                case SyncProtocol.TypeRoomUpdate:
                    {
                        bool wasLocalHost = _status.IsLocalHost;
                        UpdatePeersUnsafe(env.Peers);
                        string hostPeerId = env.HostPeerId ?? string.Empty;
                        bool isLocalHost = !string.IsNullOrEmpty(_status.PeerId) && _status.PeerId == hostPeerId;
                        string hostName = ResolveHostNameUnsafe(hostPeerId);

                        // If another peer explicitly claimed host, yield so AutoClaimHost won't steal it right back
                        if (wasLocalHost && !isLocalHost && !string.IsNullOrEmpty(hostPeerId))
                            _manualHostYielded = true;

                        if (string.IsNullOrEmpty(hostPeerId))
                        {
                            if (_hostlessSinceMs == 0)
                                _hostlessSinceMs = _clockMs();
                            // If the previous host disconnected (not an explicit local release), allow failover election!
                            if (!_explicitHostRelease)
                                _manualHostYielded = false;
                        }
                        else
                        {
                            _hostlessSinceMs = 0;
                        }

                        if (isLocalHost)
                            _remoteState = null;
                        else if (hostPeerId != _status.HostPeerId)
                            _remoteState = null;

                        _wasStaleFallback = false;
                        _status = _status with
                        {
                            State = isLocalHost ? SyncConnectionState.Hosting : SyncConnectionState.ConnectedAsClient,
                            HostPeerId = hostPeerId,
                            HostName = hostName,
                            PeerCount = _peersById.Count,
                            IsLocalHost = isLocalHost,
                            UsingRemoteData = !isLocalHost && _remoteState is not null
                        };
                        statusToPublish = _status;

                        if (isLocalHost)
                            QueueHostPublishUnsafe(_latestLocalRaw, _clockMs(), forceImmediate: true);
                        break;
                    }

                case SyncProtocol.TypeState:
                    {
                        if (_status.IsLocalHost || env.State is null)
                            break;

                        long nowMs = _clockMs();
                        RawHuntSnapshot remoteSnap = SyncProtocol.FromDto(env.State, nowMs);
                        _remoteState = new RemoteSyncState(
                            Snapshot: remoteSnap,
                            HostPeerId: _status.HostPeerId,
                            HostName: _status.HostName,
                            ReceivedAtMs: nowMs,
                            Sequence: env.Seq ?? 0
                        );
                        _wasStaleFallback = false;
                        notifyRemote = true;

                        if (_status.State is SyncConnectionState.FallbackLocal or SyncConnectionState.Connecting or SyncConnectionState.Reconnecting || !_status.UsingRemoteData)
                        {
                            _status = _status with
                            {
                                State = SyncConnectionState.ConnectedAsClient,
                                UsingRemoteData = true,
                                LastError = string.Empty
                            };
                            statusToPublish = _status;
                        }
                        break;
                    }

                case SyncProtocol.TypePong:
                    {
                        if (env.Ts is { } sentTs)
                        {
                            long rtt = Math.Max(0, _clockMs() - sentTs);
                            _status = _status with { RttMs = rtt };
                            statusToPublish = _status;
                        }
                        break;
                    }

                case SyncProtocol.TypeError:
                    {
                        if (string.Equals(env.Code, "BAD_TOKEN", StringComparison.OrdinalIgnoreCase))
                        {
                            _fatalAuthError = true;
                            _status = _status with
                            {
                                State = SyncConnectionState.Error,
                                UsingRemoteData = false,
                                LastError = $"{env.Code}: {env.Message}"
                            };
                        }
                        else
                        {
                            _status = _status with { LastError = $"{env.Code}: {env.Message}" };
                        }
                        statusToPublish = _status;
                        break;
                    }
            }
        }

        if (statusToPublish is not null)
            StatusChanged?.Invoke(statusToPublish);

        if (notifyRemote)
            RemoteStateUpdated?.Invoke();
    }

    private void QueueHostPublishUnsafe(RawHuntSnapshot raw, long nowMs, bool forceImmediate)
    {
        int digest = ComputeRawDigest(raw);
        long elapsed = nowMs - _lastPublishMs;

        bool changedAndReady = digest != _lastPublishedDigest && elapsed >= SyncProtocol.HostPublishMinIntervalMs;
        bool heartbeatDue = elapsed >= SyncProtocol.HostHeartbeatIntervalMs;

        if (!forceImmediate && !changedAndReady && !heartbeatDue)
            return;

        _lastPublishedDigest = digest;
        _lastPublishMs = nowMs;
        _pendingHostSnapshot = raw;

        if (_publishSignal.CurrentCount == 0)
            _publishSignal.Release();
    }

    private void UpdatePeersUnsafe(List<SyncPeerInfo>? peers)
    {
        _peersById.Clear();
        if (peers is null)
            return;

        for (int i = 0; i < peers.Count; i++)
            _peersById[peers[i].Id] = peers[i].Name;
    }

    private string ResolveHostNameUnsafe(string hostPeerId)
    {
        if (string.IsNullOrEmpty(hostPeerId))
            return string.Empty;
        return _peersById.TryGetValue(hostPeerId, out string? name) ? name : hostPeerId;
    }

    private bool IsLowestPeerIdUnsafe(string peerId)
    {
        if (string.IsNullOrEmpty(peerId) || _peersById.Count == 0)
            return false;

        foreach (string other in _peersById.Keys)
        {
            if (string.Compare(other, peerId, StringComparison.Ordinal) < 0)
                return false;
        }
        return true;
    }

    private async Task SendEnvelopeBestEffortAsync(SyncWireEnvelope envelope)
    {
        ISyncTransport? transport;
        lock (_lock)
            transport = _transport;

        if (transport?.IsConnected != true)
            return;

        try
        {
            await transport.SendAsync(envelope, CancellationToken.None).ConfigureAwait(false);
        }
        catch { }
    }

    private void SetStatus(SyncStatusSnapshot next)
    {
        lock (_lock)
            _status = next;
        StatusChanged?.Invoke(next);
    }

    private void SetStatusUnsafe(SyncStatusSnapshot next)
    {
        _status = next;
        SyncStatusSnapshot captured = next;
        _ = Task.Run(() => StatusChanged?.Invoke(captured));
    }

    internal static Uri BuildRoomEndpointUri(Uri baseEndpoint, string roomId)
    {
        if (string.IsNullOrWhiteSpace(roomId))
            return baseEndpoint;

        string query = baseEndpoint.Query;
        if (query.Contains("?room=", StringComparison.OrdinalIgnoreCase)
            || query.Contains("&room=", StringComparison.OrdinalIgnoreCase))
        {
            return baseEndpoint;
        }

        string separator = string.IsNullOrEmpty(query) ? "?" : "&";
        string raw = baseEndpoint.AbsoluteUri;
        int fragIdx = raw.IndexOf('#');
        string escaped = Uri.EscapeDataString(roomId);
        if (fragIdx >= 0)
            return new Uri($"{raw[..fragIdx]}{separator}room={escaped}{raw[fragIdx..]}");

        return new Uri($"{raw}{separator}room={escaped}");
    }

    private bool TryResolveEndpoint(SyncOptions opts, out Uri? endpoint, out string? error)
    {
        endpoint = null;
        error = null;

        if (opts.Transport == SyncTransportKind.DirectLan)
        {
            if (opts.HostDirectHub)
            {
                if (_directHub is null || !_directHub.IsRunning)
                {
                    error = "Direct hub is not running.";
                    return false;
                }
                endpoint = _directHub.LoopbackUri;
                return true;
            }

            string host = opts.DirectHostAddress.Trim();
            if (Uri.TryCreate($"ws://{host}:{opts.DirectPort}/ws", UriKind.Absolute, out Uri? directUri))
            {
                endpoint = directUri;
                return true;
            }

            error = "Invalid LAN host address.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(opts.RelayUrl))
        {
            error = "Relay URL is not configured.";
            return false;
        }

        if (!Uri.TryCreate(opts.RelayUrl, UriKind.Absolute, out Uri? relayUri)
            || relayUri.Scheme is not ("ws" or "wss"))
        {
            error = "Relay URL must start with ws:// or wss://";
            return false;
        }

        endpoint = relayUri;
        return true;
    }

    private static int ComputeRawDigest(RawHuntSnapshot s)
    {
        var hc = new HashCode();
        hc.Add(s.IsInHuntingZone);
        hc.Add(s.IsInQuest);
        hc.Add(s.QuestId);
        hc.Add(s.StageId);
        hc.Add((int)s.Party.CombatElapsedSec);
        hc.Add(s.Party.IsCombatFrozen);
        hc.Add(s.Party.QuestDeaths);
        hc.Add(s.Party.QuestMaxDeaths);

        for (int i = 0; i < s.Party.Members.Count; i++)
        {
            RawPartyMemberState m = s.Party.Members[i];
            hc.Add(m.Name);
            hc.Add(m.Damage);
            hc.Add(m.Weapon);
            hc.Add(m.Slot);
            hc.Add(m.IsQuestLeader);
            hc.Add(m.HunterRank);
            hc.Add(m.Affinity);
            hc.Add((int)m.ActiveCombatSec);
        }

        for (int i = 0; i < s.Monsters.Count; i++)
        {
            RawMonsterState mon = s.Monsters[i];
            hc.Add(mon.TargetKey);
            hc.Add(mon.MonsterId);
            hc.Add((int)mon.Health);
            hc.Add((int)mon.MaxHealth);
            hc.Add((int)(mon.CaptureThreshold * 100f));
            hc.Add(mon.Crown);
            hc.Add(mon.IsQuestTarget);
            hc.Add(mon.IsEnraged);
            hc.Add((int)mon.EnrageTimer);
            hc.Add(mon.IsDeadOrCaptured);

            for (int p = 0; p < mon.Parts.Count; p++)
            {
                RawPartState part = mon.Parts[p];
                hc.Add(part.Id);
                hc.Add((int)part.Current);
                hc.Add((int)part.Max);
                hc.Add(part.Breaks);
                hc.Add(part.IsFullyBroken);
            }

            for (int a = 0; a < mon.Ailments.Count; a++)
            {
                RawAilmentState ail = mon.Ailments[a];
                hc.Add(ail.Id);
                hc.Add((int)ail.BuildUp);
                hc.Add((int)(ail.Timer * 2f));
                hc.Add(ail.Counter);
                hc.Add(ail.IsActive);
                hc.Add(ail.IsAtResistanceCap);
            }
        }

        return hc.ToHashCode();
    }

    private static int CountHumans(RawHuntSnapshot raw)
    {
        int count = 0;
        for (int i = 0; i < raw.Party.Members.Count; i++)
        {
            if (!raw.Party.Members[i].IsNpc)
                count++;
        }
        return count;
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
            return;

        _disposed = true;
        await DisconnectAsync().ConfigureAwait(false);
        _publishSignal.Dispose();
    }

    public void Dispose()
    {
        DisposeAsync().AsTask().GetAwaiter().GetResult();
    }
}
