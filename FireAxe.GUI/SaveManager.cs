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
    private bool _isAutoSaving = false;
    private Task? _currentBackgroundIoTask = null;

    private readonly App _app;
    
    private readonly List<ISaveable> _saveables = new();

    private readonly Dictionary<Type, long> _lastSaveErrorLogTicks = new();

    private readonly DispatcherTimer _autoSaveTimer;

    public SaveManager(App app)
    {
        ArgumentNullException.ThrowIfNull(app);
        _app = app;

        _autoSaveTimer = new(DefaultAutoSaveInterval, DispatcherPriority.Normal, (sender, e) =>
        {
            TriggerAutoSave();
        });
        _app.ShutdownRequested += OnAppShutdownRequested;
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
        if (_disposed || _isAutoSaving)
        {
            return;
        }
        _ = RunAutoSaveAsync();
    }

    private async Task RunAutoSaveAsync()
    {
        _isAutoSaving = true;
        try
        {
            foreach (var saveable in _saveables.ToArray())
            {
                if (_disposed || !saveable.RequestSave)
                {
                    continue;
                }

                // Clear RequestSave before capturing the snapshot so edits made
                // while background disk IO runs trigger another save cycle.
                saveable.RequestSave = false;
                try
                {
                    var asyncSave = saveable.CaptureAsyncSaveAction();
                    if (asyncSave is not null)
                    {
                        var ioTask = asyncSave(CancellationToken.None);
                        _currentBackgroundIoTask = ioTask;
                        await ioTask;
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
                finally
                {
                    _currentBackgroundIoTask = null;
                }
            }
        }
        finally
        {
            _isAutoSaving = false;
        }
    }

    public void SaveAll(bool forceSave = false)
    {
        if (_currentBackgroundIoTask is { IsCompleted: false } pendingIo)
        {
            try
            {
                pendingIo.GetAwaiter().GetResult();
            }
            catch
            {
            }
        }

        foreach (var saveable in _saveables)
        {
            if (forceSave || saveable.RequestSave)
            {
                try
                {
                    saveable.Save();
                    saveable.RequestSave = false;
                    _lastSaveErrorLogTicks.Remove(saveable.GetType());
                }
                catch (Exception ex)
                {
                    LogSaveErrorThrottled(saveable.GetType(), ex);
                }
            }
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

            _app.ShutdownRequested -= OnAppShutdownRequested;

            _disposed = true;
        }
    }

    private void OnAppShutdownRequested()
    {
        SaveAll(true);
    }
}
