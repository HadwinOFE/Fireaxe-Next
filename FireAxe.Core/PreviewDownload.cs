namespace FireAxe;

/// <summary>The file belongs to the flight and is valid only during consume.</summary>
public static class PreviewDownload
{
    internal const long MaxBytes = 128L * 1024 * 1024;
    private readonly record struct FlightKey(PreviewFlightKey Request, Func<Uri, bool> Policy, long Limit);
    private static readonly Dictionary<FlightKey, Flight> Flights = new();
    private static readonly SemaphoreSlim Gate = new(4);

    private sealed class Flight
    {
        internal int Subscribers;
        internal readonly CancellationTokenSource Stop = new();
        internal readonly TaskCompletionSource<string> Ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public static Task<T> UseAsync<T>(IProxyGenerationProvider routes, Uri uri, string directory,
        Func<string, CancellationToken, Task<T>> consume, CancellationToken token)
        => UseAsync(routes, uri, directory, consume, token, null);

    internal static async Task<T> UseAsync<T>(IProxyGenerationProvider routes, Uri uri, string directory,
        Func<string, CancellationToken, Task<T>> consume, CancellationToken token,
        Func<Uri, bool>? uriPolicy = null, long maxBytes = MaxBytes)
    {
        token.ThrowIfCancellationRequested();
        if (!uri.IsAbsoluteUri) throw new NetworkFailure(NetworkError.InvalidContent);
        Flight flight;
        IProxyLease? producer = null;
        FlightKey key;
        using (var lease = routes.Acquire())
        {
            key = new(new(lease.GenerationId, uri.AbsoluteUri), uriPolicy ?? ConnectionDiagnostics.IsPublicSteamPreview, maxBytes);
            lock (Flights)
            {
                if (!Flights.TryGetValue(key, out flight!))
                {
                    producer = lease.Retain();
                    Flights.Add(key, flight = new());
                }
                flight.Subscribers++;
            }
        }

        if (producer != null)
            _ = ProduceAsync(key, flight, producer, uri, directory);
        try
        {
            var file = await flight.Ready.Task.WaitAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return await consume(file, token).ConfigureAwait(false);
        }
        finally
        {
            bool last;
            lock (Flights)
            {
                last = --flight.Subscribers == 0;
                if (last) Remove(key, flight);
            }
            if (last)
            {
                try { await flight.Stop.CancelAsync().ConfigureAwait(false); }
                finally { flight.Drained.SetResult(); }
                await flight.Finished.Task.ConfigureAwait(false);
            }
        }
    }

    private static void Remove(FlightKey key, Flight flight)
    {
        if (Flights.GetValueOrDefault(key) == flight) Flights.Remove(key);
    }

    private static async Task ProduceAsync(FlightKey key, Flight flight, IProxyLease lease,
        Uri uri, string directory)
    {
        string? path = null;
        var token = flight.Stop.Token;
        try
        {
            await Gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                Directory.CreateDirectory(directory);
                path = Path.Join(directory, $"{Guid.NewGuid():N}.tmp");
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(lease.Http.Timeout);
                using var response = await ConnectionDiagnostics.SendWithRedirectsAsync(
                    ProxyGenerationProvider.NoRedirect(lease), HttpMethod.Get, uri, key.Policy, timeout.Token,
                    userAgent: lease.Http.DefaultRequestHeaders.UserAgent.ToString()).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                if (response.Content.Headers.ContentLength > key.Limit)
                    throw new NetworkFailure(NetworkError.InvalidContent);
                await using var body = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
                await using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                    65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
                byte[] buffer = new byte[65536];
                long written = 0;
                int read;
                while ((read = await body.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
                {
                    written += read;
                    if (written > key.Limit) throw new NetworkFailure(NetworkError.InvalidContent);
                    await file.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                }
            }
            finally { Gate.Release(); }
            flight.Ready.SetResult(path);
        }
        catch (Exception ex)
        {
            lock (Flights) Remove(key, flight);
            flight.Ready.SetException(ex);
            _ = flight.Ready.Task.Exception;
        }
        finally
        {
            await flight.Drained.Task.ConfigureAwait(false);
            Exception? cleanupError = null;
            try { if (path != null) File.Delete(path); }
            catch (Exception ex) { cleanupError = ex; }
            finally
            {
                lease.Dispose();
                flight.Stop.Dispose();
                lock (Flights) Remove(key, flight);
                if (cleanupError == null) flight.Finished.SetResult();
                else flight.Finished.SetException(cleanupError);
            }
        }
    }
}
