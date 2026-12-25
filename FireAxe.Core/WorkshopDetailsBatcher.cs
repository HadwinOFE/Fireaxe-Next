using Serilog;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace FireAxe;

/// <summary>
/// Coalesces concurrent workshop item detail requests from the same
/// <see cref="AddonRoot"/> into batched Steam Web API calls.
/// </summary>
internal sealed class WorkshopDetailsBatcher : IDisposable
{
    private static readonly TimeSpan CoalesceWindow = TimeSpan.FromMilliseconds(25);

    private readonly AddonRoot _root;
    private readonly object _lock = new();
    private readonly CancellationTokenSource _disposeCts = new();

    private Dictionary<ulong, TaskCompletionSource<GetPublishedFileDetailsResult>> _pending = new();
    private CancellationTokenSource? _flushDelayCts;
    private int _deferFlushCount;
    private bool _disposed;

    public WorkshopDetailsBatcher(AddonRoot root)
    {
        ArgumentNullException.ThrowIfNull(root);
        _root = root;
    }

    public IDisposable DeferFlush()
    {
        lock (_lock)
        {
            if (_disposed)
            {
                return NoopDisposable.Instance;
            }
            _deferFlushCount++;
            if (_flushDelayCts is not null)
            {
                _flushDelayCts.Cancel();
                _flushDelayCts.Dispose();
                _flushDelayCts = null;
            }
        }
        return new DeferFlushScope(this);
    }

    private void EndDeferFlush()
    {
        Dictionary<ulong, TaskCompletionSource<GetPublishedFileDetailsResult>>? batchToFlush = null;
        lock (_lock)
        {
            if (_deferFlushCount > 0)
            {
                _deferFlushCount--;
            }
            if (!_disposed && _deferFlushCount == 0 && _pending.Count > 0)
            {
                if (_flushDelayCts is not null)
                {
                    _flushDelayCts.Cancel();
                    _flushDelayCts.Dispose();
                    _flushDelayCts = null;
                }
                batchToFlush = _pending;
                _pending = new Dictionary<ulong, TaskCompletionSource<GetPublishedFileDetailsResult>>();
            }
        }

        if (batchToFlush is not null)
        {
            _ = DispatchBatchAsync(batchToFlush);
        }
    }

    private sealed class NoopDisposable : IDisposable
    {
        public static readonly NoopDisposable Instance = new();
        public void Dispose() { }
    }

    private sealed class DeferFlushScope(WorkshopDetailsBatcher batcher) : IDisposable
    {
        private int _disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                batcher.EndDeferFlush();
            }
        }
    }

    public Task<GetPublishedFileDetailsResult> FetchAsync(ulong publishedFileId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        TaskCompletionSource<GetPublishedFileDetailsResult> tcs;
        Dictionary<ulong, TaskCompletionSource<GetPublishedFileDetailsResult>>? immediateBatch = null;
        CancellationToken? delayToken = null;

        lock (_lock)
        {
            if (_disposed)
            {
                return Task.FromCanceled<GetPublishedFileDetailsResult>(
                    new CancellationToken(canceled: true));
            }

            if (!_pending.TryGetValue(publishedFileId, out tcs!))
            {
                tcs = new TaskCompletionSource<GetPublishedFileDetailsResult>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                _pending[publishedFileId] = tcs;
            }

            if (_pending.Count >= PublishedFileUtils.MaxDetailsBatchSize)
            {
                immediateBatch = _pending;
                _pending = new Dictionary<ulong, TaskCompletionSource<GetPublishedFileDetailsResult>>();
                if (_flushDelayCts is not null)
                {
                    _flushDelayCts.Cancel();
                    _flushDelayCts.Dispose();
                    _flushDelayCts = null;
                }
            }
            else if (_deferFlushCount == 0 && _flushDelayCts is null)
            {
                _flushDelayCts = new CancellationTokenSource();
                delayToken = _flushDelayCts.Token;
            }
        }

        if (immediateBatch is not null)
        {
            _ = DispatchBatchAsync(immediateBatch);
        }
        else if (delayToken.HasValue)
        {
            _ = FlushAfterDelayAsync(delayToken.Value);
        }

        return tcs.Task.WaitAsync(cancellationToken);
    }

    private async Task FlushAfterDelayAsync(CancellationToken delayToken)
    {
        try
        {
            await Task.Delay(CoalesceWindow, delayToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        Dictionary<ulong, TaskCompletionSource<GetPublishedFileDetailsResult>>? batch = null;
        lock (_lock)
        {
            if (_disposed || delayToken.IsCancellationRequested || _deferFlushCount > 0 || _pending.Count == 0)
            {
                return;
            }
            batch = _pending;
            _pending = new Dictionary<ulong, TaskCompletionSource<GetPublishedFileDetailsResult>>();
            _flushDelayCts?.Dispose();
            _flushDelayCts = null;
        }

        await DispatchBatchAsync(batch).ConfigureAwait(false);
    }

    private async Task DispatchBatchAsync(Dictionary<ulong, TaskCompletionSource<GetPublishedFileDetailsResult>> batch)
    {
        try
        {
            using var lease = _root.ProxyGenerations?.Acquire();
            var results = await PublishedFileUtils.GetPublishedFileDetailsAsync(
                batch.Keys,
                lease?.Http ?? _root.HttpClient,
                _root.SteamApiKey,
                _disposeCts.Token, metadataOptions: _root.MetadataOptions(lease) with { Purpose = WorkshopQueryPurpose.Download }).ConfigureAwait(false);

            foreach (var (id, tcs) in batch)
            {
                if (results.TryGetValue(id, out var result))
                {
                    tcs.TrySetResult(result);
                }
                else
                {
                    tcs.TrySetResult(new GetPublishedFileDetailsResult(null, GetPublishedFileDetailsResultStatus.Failed));
                }
            }
        }
        catch (OperationCanceledException) when (_disposeCts.IsCancellationRequested)
        {
            foreach (var tcs in batch.Values)
            {
                tcs.TrySetCanceled(_disposeCts.Token);
            }
        }
        catch (Exception ex)
        {
            var nf = NetworkFailure.Classify(ex);
            Log.Warning("Workshop batch failed ({Error})", nf.Reason);
            foreach (var tcs in batch.Values)
            {
                tcs.TrySetResult(new GetPublishedFileDetailsResult(
                    null,
                    GetPublishedFileDetailsResultStatus.Failed,
                    nf.Reason,
                    nf.Status,
                    WorkshopFailureStage.DetailsApi));
            }
        }
    }

    public void Dispose()
    {
        Dictionary<ulong, TaskCompletionSource<GetPublishedFileDetailsResult>>? remaining = null;
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            if (_flushDelayCts is not null)
            {
                _flushDelayCts.Cancel();
                _flushDelayCts.Dispose();
                _flushDelayCts = null;
            }
            if (_pending.Count > 0)
            {
                remaining = _pending;
                _pending = new Dictionary<ulong, TaskCompletionSource<GetPublishedFileDetailsResult>>();
            }
        }

        _disposeCts.Cancel();
        _disposeCts.Dispose();

        if (remaining is not null)
        {
            foreach (var tcs in remaining.Values)
            {
                tcs.TrySetCanceled();
            }
        }
    }
}
