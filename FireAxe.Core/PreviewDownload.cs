namespace FireAxe;

/// <summary>The file belongs to the flight and is valid only during consume.</summary>
public static class PreviewDownload
{
    private static readonly Dictionary<PreviewFlightKey, Flight> Flights = new();
    private static readonly SemaphoreSlim Gate = new(4);

    private sealed class Flight
    {
        internal int Subscribers;
        internal readonly CancellationTokenSource Stop = new();
        internal readonly TaskCompletionSource<string> Ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public static async Task<T> UseAsync<T>(IProxyGenerationProvider routes, Uri uri, string directory,
        Func<string, CancellationToken, Task<T>> consume, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (uri.Scheme is not ("http" or "https")) throw new HttpRequestException();
        Flight flight;
        IProxyLease? producer = null;
        PreviewFlightKey key;
        using (var lease = routes.Acquire())
        {
            key = new PreviewFlightKey(lease.GenerationId, uri.AbsoluteUri);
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

    private static void Remove(PreviewFlightKey key, Flight flight)
    {
        if (Flights.GetValueOrDefault(key) == flight) Flights.Remove(key);
    }

    private static async Task ProduceAsync(PreviewFlightKey key, Flight flight, IProxyLease lease,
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
                using var response = await lease.Http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, token)
                    .ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                await using var body = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
                await using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                    65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
                await body.CopyToAsync(file, token).ConfigureAwait(false);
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
