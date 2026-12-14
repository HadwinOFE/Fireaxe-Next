using Avalonia.Threading;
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
    private bool _active = false;
    private Task _autoSaveTask = Task.CompletedTask;
    private bool _leaving;

    private readonly List<ISaveable> _saveables = new();

    private readonly Dictionary<Type, long> _lastSaveErrorLogTicks = new();

    private readonly DispatcherTimer _autoSaveTimer;

    public SaveManager()
    {
        _autoSaveTimer = new(DefaultAutoSaveInterval, DispatcherPriority.Normal, (sender, e) =>
        {
            TriggerAutoSave();
        });
    }

    public IEnumerable<ISaveable> Saveables => _saveables;

    public TimeSpan AutoSaveInterval
    {
        get => _autoSaveTimer.Interval;
        set => _autoSaveTimer.Interval = value;
    }

    public void Run()
    {
        if (_active)
        {
            return;
        }

        _autoSaveTimer.Start();
        _active = true;
    }

    public void Register(ISaveable saveable)
    {
        _saveables.Add(saveable);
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
                    await asyncSave(CancellationToken.None);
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
            _autoSaveTimer.Stop();

            _disposed = true;
        }
    }
}
