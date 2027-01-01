// Port of FireAxe.GUI/ViewModels/AutoPushCoordinator.cs (v0.8.10). The host supplies its dispatcher.
using Serilog;
using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Check = FireAxe.AddonRoot.AutoPushCheck;
using Plan = FireAxe.AddonRoot.AutoPushPlan;

namespace FireAxe.ViewModels;

// Reserve the slot before calling user code (including synchronous dialog handlers).
internal sealed class DeploymentGate
{
    public Task Running { get; private set; } = Task.CompletedTask;
    public event Action? Released;

    public async Task RunAsync(Func<Task> operation)
    {
        if (!Running.IsCompleted) return;
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Running = done.Task;
        try { await operation(); }
        finally
        {
            done.SetResult();
            Released?.Invoke();
        }
    }
}

internal enum AutoPushPhase { Idle, Debouncing, Preflight, Committing, Finishing }
internal enum AutoPushPause
{
    None, User, PendingChanges, InvalidGamePath, MissingFiles, ExternalDrift, InspectionUnavailable,
    PermissionRequired, SourceBusy, PushFailed, Restored, RecoveryRequired
}

internal class AutoPushDeployment
{
    public virtual Task<Check> InspectAsync(AddonRoot root, Plan plan, Check? baseline, CancellationToken token)
        => root.InspectAutoPushAsync(plan, baseline, token);

    public virtual Task<Check> CommitAsync(AddonRoot root, Check check, Func<Task<bool>> beginCommit, CancellationToken token)
        => root.CommitAutoPushAsync(check, beginCommit, token);
}

// One coordinator per main window. Only the owner thread mutates this state. Timers and the
// lock holder post back to it; neither inspects the live tree on a thread-pool thread.
internal sealed class AutoPushCoordinator : IDisposable
{
    private static readonly ConditionalWeakTable<AddonRoot, AutoPushCoordinator> Sessions = new();
    private readonly DeploymentGate _gate;
    private readonly AutoPushDeployment _deployment;
    private readonly TimeProvider _time;
    private readonly Action<Action> _post;
    private AddonRoot? _root;
    private AddonImportQueue? _imports;
    private Plan? _anchor, _desired, _committing;
    private Check? _proof;
    private CancellationTokenSource? _preflight;
    private ITimer? _timer;
    private long _ticket, _generation, _revision, _batch, _lastEdit;
    private int _delay, _editing;
    private bool _leaving, _userPaused, _immediate, _verify, _untrusted, _readingAnchor;
    private string _source = "baseline";
    private AutoPushPause _block;

    public AutoPushCoordinator(DeploymentGate gate, AutoPushDeployment? deployment = null,
        TimeProvider? time = null, Action<Action>? post = null)
    {
        _gate = gate;
        _deployment = deployment ?? new();
        _time = time ?? TimeProvider.System;
        _post = post ?? (action => action());
        gate.Released += Drive;
    }

    public bool Enabled { get; private set; }
    public bool IsAutomatic => Enabled || IsCommitting;
    public bool IsCommitting => _committing != null;
    public AutoPushPhase Phase { get; private set; }
    public AutoPushPause Pause => _block != AutoPushPause.None ? _block :
        _userPaused ? AutoPushPause.User : AutoPushPause.None;
    public bool Paused => Pause != AutoPushPause.None;
    public bool Pending => _desired != null && !_desired.SameTargets((_committing ?? _anchor)!);
    public bool Verified => _proof != null && !_untrusted && !Pending && _block == AutoPushPause.None;
    public bool NeedsManualSync => Enabled && !IsCommitting && _block is
        AutoPushPause.PendingChanges or AutoPushPause.InspectionUnavailable or AutoPushPause.ExternalDrift
        or AutoPushPause.InvalidGamePath or AutoPushPause.RecoveryRequired;
    public event Action? Changed;
    public event Action<AutoPushPause>? Blocked;
    public event Action? NothingToPush;
    public event Action<Check, DeploymentReport, bool>? Committed;

    public void Attach(AddonRoot? root, AddonImportQueue? imports, bool enabled, int delay)
    {
        if (IsCommitting) throw new InvalidOperationException("Drain the deployment before switching libraries.");
        if (_root != null) Sessions.Remove(_root);
        CancelPending();
        _generation++;
        _root = root;
        _imports = imports;
        Enabled = enabled;
        _delay = (delay is >= 200 and <= 5000) ? delay : 2000;
        _anchor = _desired = null;
        _proof = null;
        _block = AutoPushPause.None;
        _leaving = _userPaused = _untrusted = _verify = _readingAnchor = false;
        Phase = AutoPushPhase.Idle;
        if (enabled && root != null)
        {
            Sessions.Add(root, this);
            ReadAnchor(root);
        }
        Changed?.Invoke();
    }

    private void ReadAnchor(AddonRoot root)
    {
        _proof = null;
        _source = "baseline";
        _untrusted = false;
        try { _anchor = _desired = root.CaptureAutoPushPlan(); }
        catch (Exception ex) { Reject(AutoPushPause.InspectionUnavailable, ex); return; }
        _verify = true;
        Drive();
    }

    public void Configure(bool enabled, int delay)
    {
        if (!(delay is >= 200 and <= 5000)) return;
        if (Enabled != enabled)
        {
            if (!IsCommitting) Attach(_root, _imports, enabled, delay);
            else
            {
                Enabled = enabled;
                CancelPending();
                Phase = AutoPushPhase.Finishing;
                Changed?.Invoke();
            }
            return;
        }
        if (_delay == delay) return;
        _delay = delay;
        if (!enabled || _leaving || !Pending || IsCommitting || _immediate || Paused) return;
        InvalidateCandidate();
        Drive();
    }

    public void Leave()
    {
        if (_leaving) return;
        _leaving = true;
        _generation++;
        CancelPending();
        Phase = IsCommitting ? AutoPushPhase.Finishing : AutoPushPhase.Idle;
        Changed?.Invoke();
    }

    public void LeaveCancelled()
    {
        if (!_leaving) return;
        _leaving = false;
        if (IsCommitting) Phase = AutoPushPhase.Committing;
        Changed?.Invoke();
        if (!Enabled || _root == null) return;
        // A cancelled close is still the same library. Do not revive an expired authorization.
        if (Pending || _untrusted) Reject(AutoPushPause.PendingChanges);
        else if (!IsCommitting && _block == AutoPushPause.None) ReadAnchor(_root);
    }

    public void Dispose()
    {
        _gate.Released -= Drive;
        Leave();
        if (_root != null) Sessions.Remove(_root);
    }

    // Explicit, synchronous command boundary. Nested group changes are one user action.
    public static void Edit(AddonRoot root, Action change, [CallerMemberName] string source = "")
        => Edit(root, () => { change(); return true; }, source);

    public static T Edit<T>(AddonRoot root, Func<T> change, [CallerMemberName] string source = "")
    {
        if (!Sessions.TryGetValue(root, out var session) || session._editing != 0 ||
            !session.Enabled || session._leaving || session._untrusted) return change();
        return session.RecordEdit(root, change, source);
    }

    private T RecordEdit<T>(AddonRoot root, Func<T> change, string source)
    {
        var before = _desired;
        if (before == null || !Matches(root, before))
        {
            Unrelated();
            return change();
        }
        _editing++;
        T result;
        try { result = change(); }
        catch { Unrelated(); throw; }
        finally { _editing--; }
        if (_untrusted || _root != root || !Enabled || _leaving) return result;
        try
        {
            long edited = _time.GetTimestamp();
            _desired = root.CaptureAutoPushPlan(before, _committing ?? _anchor);
            if (before.SameTargets(_desired)) return result;
            _source = source;
            _lastEdit = edited;
            InvalidateCandidate();
            if (_desired.HasMissing) Reject(AutoPushPause.MissingFiles);
            else if (!_gate.Running.IsCompleted) Changed?.Invoke();
            else Drive();
        }
        catch (Exception ex) { Reject(AutoPushPause.InspectionUnavailable, ex); }
        return result;
    }

    private static bool Matches(AddonRoot root, Plan plan)
    {
        try { return root.IsValid && root.GamePath == plan.Game && plan.SameIntent(root.CaptureAutoPushPlan()); }
        catch (Exception) { return false; }
    }

    public void Observe(AddonNode? node, string? property)
    {
        if (!Enabled || _leaving || _untrusted || _root == null) return;
        if (property is nameof(AddonNode.IsEnabled) or nameof(AddonNode.IsEnabledInHierarchy)
            && _editing > 0 && !_root.IsApplyingAutomaticRepair) return;
        // FileSize is a cached scan result. Source identity, including size, is checked on disk.
        if (property == nameof(AddonNode.FileSize)) return;
        if (property == nameof(VpkAddon.VpkFilePath) && node != null && _desired?.Awaits(node.Id) == true)
        {
            // A previously missing download can only be reconsidered by an explicit resume.
            Reject(AutoPushPause.MissingFiles);
            return;
        }
        if (_editing == 0 && !_root.IsApplyingAutomaticRepair && _desired != null && Matches(_root, _desired))
        {
            return;
        }
        Unrelated();
    }

    private void Unrelated()
    {
        _untrusted = true;
        Reject(AutoPushPause.PendingChanges);
    }

    private void StopTimer()
    {
        _ticket++;
        _timer?.Dispose();
        _timer = null;
    }

    private void InvalidateCandidate()
    {
        _revision++;
        StopTimer();
        _immediate = false;
        if (!_readingAnchor && !IsCommitting) _preflight?.Cancel();
    }

    private void CancelPending()
    {
        InvalidateCandidate();
        _verify = false;
        if (!IsCommitting) _preflight?.Cancel();
    }

    public void TogglePause()
    {
        if (!Enabled || _leaving || _root == null) return;
        if (!Paused)
        {
            _userPaused = true;
            InvalidateCandidate();
            if (!IsCommitting && !_readingAnchor) Phase = AutoPushPhase.Idle;
        }
        else if (!IsCommitting || _block == AutoPushPause.None)
        {
            _userPaused = false;
            var prior = _block;
            _block = AutoPushPause.None;
            if (prior is AutoPushPause.ExternalDrift or AutoPushPause.InspectionUnavailable
                or AutoPushPause.InvalidGamePath or AutoPushPause.RecoveryRequired)
            {
                _proof = null;
            }
            if (_untrusted || _anchor == null || _proof == null && !_readingAnchor)
            {
                // An untrusted plan can only become a fresh, already-installed baseline.
                CancelPending();
                ReadAnchor(_root);
            }
            else if (!IsCommitting)
            {
                if (prior == AutoPushPause.MissingFiles && _desired!.HasMissing)
                {
                    try
                    {
                        var updated = _root.CaptureAutoPushPlan(_desired, _anchor);
                        if (!_desired.ResolvesOnlyMissing(updated)) { Unrelated(); return; }
                        _desired = updated;
                    }
                    catch (Exception ex) { Reject(AutoPushPause.InspectionUnavailable, ex); return; }
                }
                _verify = true;
                Drive();
            }
        }
        Changed?.Invoke();
    }

    public void Reanchor(AddonRoot root)
    {
        if (!Enabled || _leaving || _root != root || IsCommitting) return;
        _userPaused = false;
        _block = AutoPushPause.None;
        _proof = null;
        _source = "baseline";
        _untrusted = false;
        CancelPending();
        try { _anchor = _desired = root.CaptureAutoPushPlan(); }
        catch (Exception ex) { Reject(AutoPushPause.InspectionUnavailable, ex); return; }
        _verify = true;
        Changed?.Invoke();
        Drive();
    }

    public Task PushNowAsync()
    {
        if (!Enabled || _root == null || _leaving || IsCommitting || !_gate.Running.IsCompleted)
            return Task.CompletedTask;
        if (_untrusted || !Pending || _proof == null ||
            _block is not (AutoPushPause.None or AutoPushPause.PushFailed or AutoPushPause.Restored
                or AutoPushPause.PermissionRequired or AutoPushPause.SourceBusy))
        {
            if (_userPaused && Verified) NothingToPush?.Invoke();
            else if (Paused) Blocked?.Invoke(Pause);
            return Task.CompletedTask;
        }
        _block = AutoPushPause.None;
        StopTimer();
        _immediate = true;
        Drive();
        return _gate.Running;
    }

    private void Drive()
    {
        if (!Enabled || _root == null || _leaving || _desired == null || IsCommitting || !_gate.Running.IsCompleted)
            return;
        StopTimer();
        bool first = _proof == null;
        if (_untrusted || _block != AutoPushPause.None || !first && _userPaused && !_immediate ||
            !_verify && !Pending)
        {
            Phase = AutoPushPhase.Idle;
            Changed?.Invoke();
            return;
        }
        if (!_root.IsValid || _root.GamePath != _desired.Game)
        {
            _untrusted = true;
            Reject(AutoPushPause.InvalidGamePath);
            return;
        }
        if (!first && Pending && !_immediate)
        {
            var remaining = TimeSpan.FromMilliseconds(_delay) - _time.GetElapsedTime(_lastEdit);
            if (remaining > TimeSpan.Zero)
            {
                var ticket = _ticket;
                Phase = AutoPushPhase.Debouncing;
                _timer = _time.CreateTimer(_ => _post(() => { if (ticket == _ticket) Drive(); }), null,
                    TimeSpan.FromMilliseconds(Math.Ceiling(remaining.TotalMilliseconds)), Timeout.InfiniteTimeSpan);
                Changed?.Invoke();
                return;
            }
        }
        _ = _gate.RunAsync(() => ProcessAsync(_root, first ? _anchor! : _desired, first));
    }

    private async Task ProcessAsync(AddonRoot root, Plan candidate, bool first)
    {
        long generation = _generation, revision = _revision, batch = ++_batch;
        bool manual = _immediate;
        var source = manual ? "immediate" : _source;
        string outcome = "superseded";
        var started = Stopwatch.GetTimestamp();
        using var cancellation = new CancellationTokenSource();
        var token = cancellation.Token;
        _preflight = cancellation;
        _readingAnchor = first;
        _verify = false;
        Phase = AutoPushPhase.Preflight;
        Changed?.Invoke();
        IDisposable? holdImports = null, holdSources = null;
        bool Current() => !token.IsCancellationRequested && _generation == generation && _root == root
            && Enabled && !_leaving && !_untrusted && root.GamePath == candidate.Game
            && (first || revision == _revision && (!Paused || _immediate));
        try
        {
            var check = await _deployment.InspectAsync(root, candidate, _proof, token);
            if (!Current()) return;
            if (first)
            {
                _proof = check;
                outcome = "baseline";
                return;
            }
            if (!Matches(root, candidate)) { outcome = "unrelated"; Unrelated(); return; }
            if (!Pending) { outcome = "verified"; return; }
            var diff = check.Report;
            Log.Information("Auto Push {Source} batch {Batch} generation {Generation} revision {Revision}: +{Added} -{Removed} reordered {Moved}",
                source, batch, generation, revision, diff.ToAdd, diff.ToRemove, diff.OrderChanged);

            // The worker owns the game lock and source handles. Accept the immutable plan
            // on the owner thread once more before it may stage any links.
            Task<bool> BeginCommit()
            {
                var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                _post(() =>
                {
                    try
                    {
                        if (!Current()) { ready.SetResult(false); return; }
                        if (!Matches(root, candidate)) throw new AutoPushRefusedException(AutoPushRefusal.PendingChanges);
                        if (_imports != null && (_imports.IsBlocked || !_imports.DrainAsync().IsCompleted))
                            throw new AutoPushRefusedException(AutoPushRefusal.SourceBusy);
                        holdImports = _imports?.BlockNew();
                        holdSources = root.HoldAutoPushSources(_anchor!, candidate);
                        _committing = candidate;
                        Phase = AutoPushPhase.Committing;
                        _immediate = false;
                        Changed?.Invoke();
                        ready.SetResult(true);
                    }
                    catch (Exception ex) { ready.SetException(ex); }
                });
                return ready.Task;
            }

            var after = await _deployment.CommitAsync(root, check, BeginCommit, token);
            _anchor = candidate;
            _proof = after;
            outcome = "committed";
            if (_root == root) Committed?.Invoke(after, diff, manual);
        }
        catch (OperationCanceledException) when (!IsCommitting && !Current()) { outcome = "cancelled"; }
        catch (Exception ex)
        {
            if (Current() || IsCommitting)
            {
                var reason = Classify(ex, IsCommitting);
                outcome = reason.ToString();
                Reject(reason, ex);
            }
        }
        finally
        {
            holdSources?.Dispose();
            holdImports?.Dispose();
            _preflight = null;
            _readingAnchor = false;
            _committing = null;
            _immediate = false;
            Phase = AutoPushPhase.Idle;
            Log.Information("Auto Push {Source} batch {Batch} generation {Generation} revision {Revision} finished in {Elapsed} ms: {Result}",
                source, batch, generation, revision, Stopwatch.GetElapsedTime(started).TotalMilliseconds, outcome);
            Changed?.Invoke();
        }
    }

    private static AutoPushPause Classify(Exception ex, bool committing) => ex switch
    {
        AutoPushRefusedException refused => refused.Reason switch
        {
            AutoPushRefusal.InvalidGamePath => AutoPushPause.InvalidGamePath,
            AutoPushRefusal.PendingChanges => AutoPushPause.PendingChanges,
            AutoPushRefusal.MissingFiles => AutoPushPause.MissingFiles,
            AutoPushRefusal.ExternalDrift => AutoPushPause.ExternalDrift,
            AutoPushRefusal.RecoveryRequired => AutoPushPause.RecoveryRequired,
            AutoPushRefusal.SourceBusy => AutoPushPause.SourceBusy,
            _ => AutoPushPause.InspectionUnavailable
        },
        PushPermissionException or UnauthorizedAccessException => AutoPushPause.PermissionRequired,
        InvalidGamePathException => AutoPushPause.InvalidGamePath,
        PushRollbackException { Restored: true } => AutoPushPause.Restored,
        PushRollbackException or PushRecoveryException => AutoPushPause.RecoveryRequired,
        IOException when !committing => AutoPushPause.InspectionUnavailable,
        _ => AutoPushPause.PushFailed
    };

    private void Reject(AutoPushPause reason, Exception? ex = null)
    {
        bool notify = _block != reason;
        _block = reason;
        if (_readingAnchor && reason == AutoPushPause.MissingFiles) InvalidateCandidate();
        else CancelPending();
        if (!IsCommitting) Phase = AutoPushPhase.Idle;
        Log.Warning("Auto Push {Source} batch {Batch} generation {Generation} paused: {Reason} ({Error}, {HResult}) {Detail}",
            _source, _batch, _generation, reason, ex?.GetType().Name, ex?.HResult, ex?.Message);
        Changed?.Invoke();
        if (notify && !_leaving) Blocked?.Invoke(reason);
    }
}
