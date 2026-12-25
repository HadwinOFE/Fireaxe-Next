using System.Diagnostics;
using LogKind = FireAxe.WorkshopProgressLogKind;
using System.Reflection;
using SteamKit2;
using SteamKit2.Internal;
using RawDetails = SteamKit2.Internal.PublishedFileDetails;
using Results = System.Collections.Generic.IReadOnlyDictionary<ulong, FireAxe.GetPublishedFileDetailsResult>;

namespace FireAxe;

public sealed class SteamKitAnonymousMetadataSource : ISteamAnonymousWorkshopMetadataClient
{
    public static string AssemblyVersion => typeof(SteamClient).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? typeof(SteamClient).Assembly.GetName().Version?.ToString() ?? "unknown";

    private const ulong ControlId = 2847580324;
    private readonly object _sync = new();
    private readonly Dictionary<ProxyGenerationId, Session> _sessions = [];
    private readonly Func<IProxyLease, ulong[], bool, CancellationToken, Task<Results>>? _query;
    private long _latest;
    private bool _disposed;

    public SteamKitAnonymousMetadataSource() { }

    internal SteamKitAnonymousMetadataSource(Func<IProxyLease, ulong[], bool, CancellationToken, Task<Results>> query)
        => _query = query;

    private static GetPublishedFileDetailsResult Failed(
        WorkshopMetadataFailureKind kind = WorkshopMetadataFailureKind.SteamAnonymousFailed, NetworkError? error = null)
        => new(null, GetPublishedFileDetailsResultStatus.Failed, error, failureKind: kind);

    internal static GetPublishedFileDetailsResult ValidateAndConvertDetails(
        ulong requestedId, RawDetails raw, bool childrenRequested, DateTimeOffset utcNow)
    {
        if (requestedId == 0 || raw.publishedfileid != requestedId) return Failed();
        if (raw.result is 15 or 24 or 17 || raw.ShouldSerializebanned() && raw.banned
            || raw.ShouldSerializevisibility() && raw.visibility is 1 or 2)
            return Failed(WorkshopMetadataFailureKind.AccessRestricted);
        if (raw.result == 9) return new(null, GetPublishedFileDetailsResultStatus.InvalidPublishedFileId);
        if (raw.result != 1 || !raw.ShouldSerializeconsumer_appid() || raw.consumer_appid != 550
            || !raw.ShouldSerializevisibility() || raw.visibility is not (0 or 3)
            || !raw.ShouldSerializetime_updated() || raw.time_updated == 0
            || raw.time_updated > utcNow.ToUnixTimeSeconds() + 86400
            || raw.ShouldSerializefile_size() && raw.file_size > long.MaxValue)
            return Failed();

        int? type = raw.ShouldSerializefile_type() ? (int)raw.file_type : null;
        if (type != 2)
        {
            if (!raw.ShouldSerializefile_url() || string.IsNullOrWhiteSpace(raw.file_url))
                return Failed(WorkshopMetadataFailureKind.PendingDetails);
            if (!Uri.TryCreate(raw.file_url, UriKind.Absolute, out var file) || !ConnectionDiagnostics.IsSteamFile(file))
                return Failed();
        }
        var children = childrenRequested
            ? raw.children.Select(c => c.publishedfileid).Where(id => id != 0).Distinct().ToArray() : null;
        int? childCount = childrenRequested && !raw.children.Any(c => c.publishedfileid == 0)
            && raw.ShouldSerializenum_children() && raw.num_children <= int.MaxValue ? (int)raw.num_children : null;
        return new(new PublishedFileDetails
        {
            HasGameId = true, FileType = type, FileName = raw.filename,
            Title = WorkshopDependencies.SanitizeTitle(raw.title) ?? "",
            Description = raw.file_description, TimeUpdated = raw.time_updated, TimeCreated = raw.time_created,
            FileUrl = type == 2 ? "" : raw.file_url,
            FileSize = raw.ShouldSerializefile_size() ? raw.file_size : null,
            PreviewUrl = raw.ShouldSerializepreview_url() && Uri.TryCreate(raw.preview_url, UriKind.Absolute, out var preview)
                && ConnectionDiagnostics.IsPublicSteamPreview(preview) ? raw.preview_url : "",
            ChildIds = children, ChildCount = childCount,
            Tags = raw.tags.Select(tag => new PublishedFileDetails.TagObject { Tag = tag.tag }).ToArray(),
            Subscriptions = raw.subscriptions, Favorited = raw.favorited, Views = raw.views,
            LifetimeSubscriptions = raw.lifetime_subscriptions, LifetimeFavorited = raw.lifetime_favorited
        }, GetPublishedFileDetailsResultStatus.Succeeded);
    }

    private sealed class Batch
    {
        internal readonly CancellationTokenSource Stop = new();
        internal int Waiters;
        internal Task? CancelTask { get; private set; }

        // Called under _sync. Only the first CancelAsync tracks all outstanding callbacks.
        internal void RequestStop() => CancelTask ??= Stop.CancelAsync();
    }

    private sealed class Flight(Batch batch)
    {
        internal readonly Batch Batch = batch;
        internal readonly TaskCompletionSource<GetPublishedFileDetailsResult> Ready =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public async Task<Results> GetPublishedFileDetailsAsync(IEnumerable<ulong> publishedFileIds, IProxyLease lease,
        bool includeChildren, CancellationToken cancellationToken, WorkshopProgressLogHandler? onLog = null)
    {
        void Emit(LogKind kind, int count = 0, string? code = null)
        {
            if (cancellationToken.IsCancellationRequested) return;
            try { onLog?.Invoke(kind, count, code); } catch { }
        }
        var results = new Dictionary<ulong, GetPublishedFileDetailsResult>();
        foreach (var ids in publishedFileIds.Distinct().Chunk(PublishedFileUtils.MaxDetailsBatchSize))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var pending = new Dictionary<ulong, Flight>();
            var fresh = new Dictionary<ulong, Flight>();
            var batch = new Batch();
            Session session;
            lock (_sync)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                var generation = lease.GenerationId;
                if (!_sessions.TryGetValue(generation, out session!))
                {
                    _latest = Math.Max(_latest, generation.Value);
                    foreach (var old in _sessions.Values.Where(s => s.Active == 0 && s.Lease.GenerationId.Value != _latest).ToArray())
                        Retire(old);
                    session = new Session(lease.Retain());
                    _sessions.Add(generation, session);
                }
                session.Idle?.Dispose();
                session.Idle = null;
                foreach (var id in ids)
                {
                    if (!session.Flights.TryGetValue((id, includeChildren), out var flight)
                        || flight.Batch.Stop.IsCancellationRequested)
                    {
                        flight = new(batch);
                        session.Flights[(id, includeChildren)] = fresh[id] = flight;
                    }
                    pending.Add(id, flight);
                    flight.Batch.Waiters++;
                }
                if (fresh.Count > 0) session.Active++;
            }
            if (fresh.Count > 0) _ = RunBatchAsync(session, batch, fresh, includeChildren, Emit);
            else
            {
                Emit(LogKind.WaitingSharedSteam3Query, ids.Length);
                batch.Stop.Dispose();
            }
            try
            {
                foreach (var (id, flight) in pending)
                    results[id] = await flight.Ready.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                lock (_sync)
                    foreach (var flight in pending.Values)
                        if (--flight.Batch.Waiters == 0 && !flight.Ready.Task.IsCompleted)
                            flight.Batch.RequestStop();
            }
        }
        return results;
    }

    private async Task RunBatchAsync(Session session, Batch batch, Dictionary<ulong, Flight> fresh, bool children, WorkshopProgressLogHandler? onLog = null)
    {
        Results? values = null;
        var failure = Failed();
        try
        {
            var ids = fresh.Keys.ToArray();
            values = _query == null
                ? await session.QueryAsync(ids, children, batch.Stop.Token, onLog).ConfigureAwait(false)
                : await _query(session.Lease, ids, children, batch.Stop.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            failure = Failed(error: ex is TimeoutException or OperationCanceledException
                ? NetworkError.Timeout : NetworkFailure.Classify(ex).Reason);
        }
        lock (_sync)
        {
            foreach (var (id, flight) in fresh)
            {
                if (session.Flights.GetValueOrDefault((id, children)) == flight)
                    session.Flights.Remove((id, children));
                flight.Ready.TrySetResult(values?.GetValueOrDefault(id) ?? failure);
            }
            if (--session.Active == 0)
            {
                if (_disposed || session.Retiring || session.Lease.GenerationId.Value != _latest) Retire(session);
                else
                {
                    var idle = new Timer(_ =>
                    {
                        lock (_sync)
                            if (session.Idle != null && session.Active == 0 && Environment.TickCount64 >= session.Expires)
                                Retire(session);
                    });
                    session.Expires = Environment.TickCount64 + 120000;
                    session.Idle = idle;
                    idle.Change(TimeSpan.FromMinutes(2), Timeout.InfiniteTimeSpan);
                }
            }
        }

        // All flights are detached and ready. No new cancellation can start for this batch.
        try
        {
            if (batch.CancelTask is { } cancellation) await cancellation.ConfigureAwait(false);
        }
        catch (AggregateException ex)
        {
            Serilog.Log.Error(ex, "Anonymous Workshop RPC cancellation callback failed.");
        }
        finally
        {
            batch.Stop.Dispose();
        }
    }

    private void Retire(Session session)
    {
        _sessions.Remove(session.Lease.GenerationId);
        session.Dispose();
    }

    public void RetireSessions()
    {
        lock (_sync)
            foreach (var session in _sessions.Values.ToArray())
            {
                session.Retiring = true;
                if (session.Active == 0) Retire(session);
            }
    }

    public void ResetCircuitBreaker()
    {
        lock (_sync)
            foreach (var session in _sessions.Values) session.Reset();
    }

    public void Dispose()
    {
        lock (_sync)
        {
            _disposed = true;
            foreach (var session in _sessions.Values.ToArray())
            {
                foreach (var flight in session.Flights.Values)
                    flight.Batch.RequestStop();
                if (session.Active == 0) Retire(session);
            }
        }
    }

    public async Task<SteamAnonymousTestResult> TestConnectionAsync(IProxyGenerationProvider isolatedRoutes, CancellationToken cancellationToken)
    {
        var timer = Stopwatch.StartNew();
        try
        {
            using var lease = isolatedRoutes.Acquire();
            using var isolated = new Session(lease.Retain());
            var values = await isolated.QueryAsync([ControlId], true, cancellationToken).ConfigureAwait(false);
            var result = values.GetValueOrDefault(ControlId) ?? Failed();
            return new(result.IsSucceeded, timer.ElapsedMilliseconds, result.FailureKind, result.FailureReason,
                result.FailureKind?.ToString(), false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new(false, timer.ElapsedMilliseconds, null, null, null, true);
        }
        catch (Exception ex)
        {
            return new(false, timer.ElapsedMilliseconds, WorkshopMetadataFailureKind.SteamAnonymousFailed,
                ex is OperationCanceledException ? NetworkError.Timeout : NetworkFailure.Classify(ex).Reason, ex.GetType().Name, false);
        }
    }

    internal sealed class RpcBreaker
    {
        private int _count;
        private long _until;
        internal bool Open => Environment.TickCount64 < Interlocked.Read(ref _until);
        internal int Failure()
        {
            int count = Interlocked.Increment(ref _count);
            if (count >= 3) Interlocked.Exchange(ref _until, Environment.TickCount64 + 15000);
            return 250 << Math.Min(count - 1, 4);
        }

        internal void Reset()
        {
            Interlocked.Exchange(ref _count, 0);
            Interlocked.Exchange(ref _until, 0);
        }
    }

    internal sealed class BatchDetail : IDisposable
    {
        private volatile WorkshopProgressLogHandler? Active;
        internal IDisposable Bind(WorkshopProgressLogHandler? callback)
        {
            Active = callback;
            return this;
        }
        public void Dispose() => Active = null;
        internal void Report(LogKind kind, string? code = null) => Active?.Invoke(kind, 0, code);
    }

    private sealed class Session(IProxyLease lease) : IDisposable
    {
        internal readonly IProxyLease Lease = lease;
        internal readonly Dictionary<(ulong, bool), Flight> Flights = [];
        internal int Active;
        internal bool Retiring;
        internal Timer? Idle;
        internal long Expires;

        private readonly SemaphoreSlim _gate = new(1, 1);
        private Connection? _connection;
        private readonly RpcBreaker _rpc = new();
        private int _failures;
        private long _retryAt;

        internal void Reset()
        {
            _rpc.Reset();
            Interlocked.Exchange(ref _failures, 0);
            Interlocked.Exchange(ref _retryAt, 0);
        }

        internal async Task<Results> QueryAsync(ulong[] ids, bool children, CancellationToken token, WorkshopProgressLogHandler? onLog = null)
        {
            await _gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                for (int attempt = 0; ; attempt++)
                {
                    if (_rpc.Open || Environment.TickCount64 < Interlocked.Read(ref _retryAt))
                    {
                        onLog?.Invoke(LogKind.Steam3CircuitBreakerActive);
                        throw new NetworkFailure(NetworkError.Service);
                    }
                    bool loggedOn = false;
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(20));
                    try
                    {
                        var detail = _connection?.Detail ?? new BatchDetail();
                        using var binding = detail.Bind(onLog);
                        if (_connection is null)
                        {
                            onLog?.Invoke(LogKind.ConnectingSteam3);
                            _connection = new Connection(Lease, detail);
                        }
                        else
                        {
                            onLog?.Invoke(LogKind.ReusingSteam3Session);
                        }
                        await _connection.Ready.Task.WaitAsync(timeout.Token).ConfigureAwait(false);
                        loggedOn = true;
                        Interlocked.Exchange(ref _failures, 0);
                        var result = await _connection.FetchAsync(ids, children, timeout.Token, onLog).ConfigureAwait(false);
                        _rpc.Reset();
                        return result;
                    }
                    catch (Exception ex)
                    {
                        _connection?.Dispose();
                        _connection = null;
                        token.ThrowIfCancellationRequested();
                        int delay = loggedOn ? _rpc.Failure() : 250;
                        if (_rpc.Open)
                        {
                            onLog?.Invoke(LogKind.Steam3Cooldown);
                            throw;
                        }
                        if (!loggedOn && Interlocked.Increment(ref _failures) >= 3)
                        {
                            onLog?.Invoke(LogKind.Steam3Cooldown);
                            Interlocked.Exchange(ref _retryAt, Environment.TickCount64 + 15000);
                            throw;
                        }
                        if (ex is NetworkFailure { Reason: NetworkError.Configuration }) throw;
                        if (attempt != 0)
                        {
                            if (loggedOn) await Task.Delay(delay, token).ConfigureAwait(false);
                            throw;
                        }
                        onLog?.Invoke(LogKind.Steam3RetryingOnce);
                        await Task.Delay(delay, token).ConfigureAwait(false);
                    }
                }
            }
            finally
            {
                _gate.Release();
            }
        }

        public void Dispose()
        {
            Idle?.Dispose();
            Idle = null;
            _connection?.Dispose();
            _gate.Dispose();
            Lease.Dispose();
        }
    }

    private sealed class Connection : IDisposable
    {
        private readonly SteamClient _client;
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _pump;
        internal readonly TaskCompletionSource Ready = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal BatchDetail Detail { get; }

        internal Connection(IProxyLease lease, BatchDetail detail)
        {
            Detail = detail;
            if (lease is not ISteamKitHttpClientFactoryLease factory || lease.Route is { Mode: ProxyMode.Custom, Endpoint: null })
                throw new NetworkFailure(NetworkError.Configuration);
            _client = new SteamClient(SteamConfiguration.Create(b => b
                .WithProtocolTypes(ProtocolTypes.WebSocket)
                .WithConnectionTimeout(TimeSpan.FromSeconds(8))
                .WithHttpClientFactory(_ => factory.CreateSteamKitHttpClient())));
            var callbacks = new CallbackManager(_client);
            callbacks.Subscribe<SteamClient.ConnectedCallback>(_ =>
            {
                detail.Report(LogKind.ConnectedLoggingOn);
                _client.GetHandler<SteamUser>()!.LogOnAnonymous();
            });
            callbacks.Subscribe<SteamUser.LoggedOnCallback>(logon =>
            {
                if (logon.Result == EResult.OK) detail.Report(LogKind.AnonymousLogonSucceeded);
                else detail.Report(LogKind.AnonymousLogonFailed, Enum.GetName(logon.Result));
                if (logon.Result == EResult.OK) Ready.TrySetResult();
                else Ready.TrySetException(new NetworkFailure(NetworkError.Service));
            });
            callbacks.Subscribe<SteamClient.DisconnectedCallback>(cb =>
            {
                if (!cb.UserInitiated) detail.Report(LogKind.Steam3Disconnected);
                Ready.TrySetException(new NetworkFailure(NetworkError.Network));
                _stop.Cancel();
            });
            _client.Connect();
            _pump = Task.Run(async () =>
            {
                try
                {
                    while (!_stop.IsCancellationRequested)
                        await callbacks.RunWaitCallbackAsync(_stop.Token).ConfigureAwait(false);
                }
                catch (Exception)
                {
                    Ready.TrySetException(new NetworkFailure(NetworkError.Network));
                    _stop.Cancel();
                }
            });
        }

        internal async Task<Results> FetchAsync(ulong[] ids, bool children, CancellationToken token, WorkshopProgressLogHandler? onLog = null)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, _stop.Token);
            linked.Token.ThrowIfCancellationRequested();
            onLog?.Invoke(LogKind.QueryingSteam3Items, ids.Length);
            var service = _client.GetHandler<SteamUnifiedMessages>()!.CreateService<PublishedFile>();
            var request = new CPublishedFile_GetDetails_Request { includechildren = children, includetags = true };
            request.publishedfileids.AddRange(ids);
            var response = await service.GetDetails(request).ToTask().WaitAsync(linked.Token).ConfigureAwait(false);
            onLog?.Invoke(LogKind.Steam3ReturnedItems, response.Body.publishedfiledetails.Count);
            if ((int)response.Result is 15 or 24 or 17)
                return ids.ToDictionary(id => id, _ => Failed(WorkshopMetadataFailureKind.AccessRestricted));
            if (response.Result != EResult.OK) throw new NetworkFailure(NetworkError.Service);
            var now = DateTimeOffset.UtcNow;
            var results = new Dictionary<ulong, GetPublishedFileDetailsResult>();
            foreach (var raw in response.Body.publishedfiledetails)
                if (ids.Contains(raw.publishedfileid) && results.GetValueOrDefault(raw.publishedfileid)?.FailureKind != WorkshopMetadataFailureKind.AccessRestricted)
                    results[raw.publishedfileid] = ValidateAndConvertDetails(raw.publishedfileid, raw, children, now);
            return results;
        }

        public void Dispose()
        {
            _stop.Cancel();
            _client.Disconnect();
            _ = _pump.ContinueWith(_ => _stop.Dispose(), TaskScheduler.Default);
        }
    }
}
