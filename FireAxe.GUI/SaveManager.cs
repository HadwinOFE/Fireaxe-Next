using AwAUI.UI;
using Serilog;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace FireAxe;

public sealed class SaveManager : IDisposable
{
    public static readonly TimeSpan DefaultAutoSaveInterval = TimeSpan.FromSeconds(3);

    private bool _disposed = false;
    private Task _autoSaveTask = Task.CompletedTask;
    private Task _snapshotWrite = Task.CompletedTask;
    private bool _leaving;

    private readonly List<ISaveable> _saveables = new();

    private readonly Dictionary<Type, long> _lastSaveErrorLogTicks = new();

    private IDisposable? _timer;

    public void Run(UIClock clock)
    {
        if (_disposed || _timer != null) return;
        void Schedule() => _timer = clock.Schedule(DefaultAutoSaveInterval, () =>
        {
            if (_disposed) return;
            TriggerAutoSave();
            Schedule();
        });
        Schedule();
    }

    internal void Bind(ISaveable settings, ISaveable? library)
    {
        _saveables.Clear();
        _saveables.Add(settings);
        if (library != null) _saveables.Add(library);
    }

    private void TriggerAutoSave()
    {
        if (_disposed || _leaving || !_autoSaveTask.IsCompleted)
        {
            return;
        }
        _autoSaveTask = RunAutoSaveAsync();
    }

    private async Task RunAutoSaveAsync()
    {
        foreach (var saveable in _saveables.ToArray())
        {
            if (_disposed || _leaving || !saveable.CanSave || !saveable.RequestSave)
            {
                continue;
            }

            // Changes during IO request a fresh snapshot on the next tick.
            saveable.RequestSave = false;
            try
            {
                if (saveable.CaptureAsyncSaveAction() is { } asyncSave)
                {
                    _snapshotWrite = asyncSave(CancellationToken.None);
                    await _snapshotWrite;
                }
                else
                {
                    saveable.Save();
                }
                _lastSaveErrorLogTicks.Remove(saveable.GetType());
            }
            catch (Exception ex)
            {
                saveable.RequestSave = true;
                LogSaveErrorThrottled(saveable.GetType(), ex);
            }
        }
    }

    public async Task<bool> PrepareToLeaveAsync(
        Func<ISaveable, Exception, Task<SaveFailureChoice>> onError, ISaveable? only = null)
    {
        if (_leaving || _disposed)
        {
            return false;
        }
        _leaving = true;
        try
        {
            // Finish the old snapshot and its UI continuation before switching roots.
            await _autoSaveTask;
            if (only != null)
            {
                return await only.SaveBeforeLeavingAsync(ex => onError(only, ex));
            }
            foreach (var item in _saveables)
            {
                if (!await item.SaveBeforeLeavingAsync(ex => onError(item, ex)))
                {
                    return false;
                }
            }
            return true;
        }
        finally
        {
            _leaving = false;
        }
    }

    private void LogSaveErrorThrottled(Type saveableType, Exception ex)
    {
        // RequestSave stays set so the next cycle retries; log at most once a minute.
        long now = Environment.TickCount64;
        if (!_lastSaveErrorLogTicks.TryGetValue(saveableType, out long last) || now - last >= 60_000)
        {
            _lastSaveErrorLogTicks[saveableType] = now;
            Log.Error(ex, "Exception occurred during ISaveable.Save. (ClassName: {ClassName})", saveableType.FullName);
        }
    }

    public void Dispose()
    {
        if (!_disposed)
        {
            _disposed = true;
            _timer?.Dispose();
            // A forced unmount can bypass PrepareToLeaveAsync. Only join the background
            // file write here, never the continuation that needs the UI dispatcher.
            try { _snapshotWrite.GetAwaiter().GetResult(); }
            catch (Exception ex) { Log.Error(ex, "Could not finish the last autosave during shutdown."); }
        }
    }
}
