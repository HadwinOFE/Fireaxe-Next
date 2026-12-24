using FireAxe.Resources;
using ReactiveUI;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;

namespace FireAxe.ViewModels;

public sealed class ProxyDraft : ViewModelBase
{
    private readonly AppSettings _settings;
    private readonly ProxyDraftState _state = new();
    public bool HasChanges => _state.HasChanges;
    public bool HasTestResults => _state.HasTestResults;

    private int _mode;
    private string _address = "";
    private string _user = "";
    private string _password = "";
    private bool _clear;
    private string _message = "";

    public ProxyDraft(AppSettings settings)
    {
        _settings = settings;
        Reset();
        ResetCommand = ReactiveCommand.Create(Reset);
        ClearCommand = ReactiveCommand.Create(() =>
        {
            Password = "";
            _clear = true;
            DraftChanged();
        });
        ApplyCommand = ReactiveCommand.Create(Apply);
        TestCommand = ReactiveCommand.CreateFromTask(TestAsync);
    }

    public ICommand ResetCommand { get; }
    public ICommand ClearCommand { get; }
    public ICommand ApplyCommand { get; }
    public ICommand TestCommand { get; }
    public ProxyTestRow[] Rows { get; } = [new(ConnectionTarget.Steam, "Steam API"),
        new(ConnectionTarget.Workshop, Texts.ProxyWorkshop), new(ConnectionTarget.GitHub, Texts.ProxyGithub)];

    public int Mode
    {
        get => _mode;
        set
        {
            if (value is < 0 or > 2 || _mode == value) return;
            this.RaiseAndSetIfChanged(ref _mode, value);
            this.RaisePropertyChanged(nameof(Custom));
            DraftChanged();
        }
    }

    public bool Custom => Mode == (int)ProxyMode.Custom;
    public string Address
    {
        get => _address;
        set
        {
            if (value == _address) return;
            this.RaiseAndSetIfChanged(ref _address, value ?? "");
            User = "";
            ResetPassword();
        }
    }

    public string User
    {
        get => _user;
        set
        {
            if (value == _user) return;
            this.RaiseAndSetIfChanged(ref _user, value ?? "");
            ResetPassword();
        }
    }

    public string Password
    {
        get => _password;
        set
        {
            if (value == _password) return;
            _clear = false;
            this.RaiseAndSetIfChanged(ref _password, value ?? "");
            DraftChanged();
        }
    }

    private bool CredentialsChanged => !_settings.Proxy.SameServer(Address) || _settings.Proxy.User != User;
    public string Placeholder => _clear ? Texts.ProxyCleared :
        _settings.Proxy.HasPassword && !CredentialsChanged ? Texts.Hidden : "";

    public string Message
    {
        get => _message;
        private set => this.RaiseAndSetIfChanged(ref _message, value);
    }

    private void Reset()
    {
        var saved = _settings.Proxy;
        Mode = (int)saved.Mode;
        Address = ProxyDraftState.DisplayAddress(saved);
        User = saved.User;
        ResetPassword();
        if (saved.Invalid) Message = saved.DecryptionFailed ? Texts.WebProxyCredentialPasswordDecryptFailed : Texts.ProxyInvalid;
    }

    public void ResetPassword()
    {
        Password = "";
        _clear = false;
        DraftChanged();
    }

    internal event Action? Edited;

    private void DraftChanged()
    {
        Edited?.Invoke();
        _state.Update(_settings.Proxy, (ProxyMode)Mode, Address, User, Password, _clear);
        this.RaisePropertyChanged(nameof(HasChanges));
        InvalidateRows();
        this.RaisePropertyChanged(nameof(Placeholder));
        Message = Custom && !_clear && Password.Length == 0 && _settings.Proxy.HasPassword
            ? _settings.Proxy.DecryptionFailed ? Texts.WebProxyCredentialPasswordDecryptFailed
                : CredentialsChanged ? Texts.ProxyChanged : ""
            : "";
    }

    public void CancelTests()
    {
        Edited?.Invoke();
        _state.CancelTests();
        InvalidateRows();
    }

    private void InvalidateRows()
    {
        this.RaisePropertyChanged(nameof(HasTestResults));
        foreach (var row in Rows) row.Invalidate();
    }

    internal ProxySettings? Snapshot()
    {
        if (Custom && !_clear && Password.Length == 0 && _settings.Proxy.HasPassword
            && (_settings.Proxy.DecryptionFailed || CredentialsChanged)) return null;
        try { return _settings.Proxy.Edit((ProxyMode)Mode, Address, User, Password, _clear); }
        catch (NetworkFailure) { Message = Texts.ProxyInvalid; return null; }
    }

    private void Apply()
    {
        if (Snapshot() is not { } snapshot) return;
        try
        {
            _settings.SaveProxy(snapshot);
            Reset();
            Message = Texts.ProxyApplied;
        }
        catch (Exception) { Message = Texts.ProxySaveFailed; }
    }

    private async Task TestAsync()
    {
        if (Snapshot() is not { } snapshot) return;
        using var isolated = snapshot.Open(AppSettingsExtensions.UserAgent);
        _state.StartTests();
        this.RaisePropertyChanged(nameof(HasTestResults));
        await Task.WhenAll(Rows.Select(row => row.RunAsync(isolated, _settings.IsCheckPrereleaseUpdateEnabled)));
    }

    internal static string Explain(NetworkError error, System.Net.HttpStatusCode? status) =>
        status is { } code ? $"{Explain(error)} (HTTP {(int)code})" : Explain(error);

    internal static string Explain(NetworkError error) => error switch
    {
        NetworkError.Configuration => Texts.ProxyInvalid,
        NetworkError.ProxyAuthentication => Texts.ProxyAuth,
        NetworkError.ProxyConnection => Texts.ProxyConnection,
        NetworkError.Tls => Texts.ProxyTls,
        NetworkError.Timeout => Texts.ProxyTimeout,
        NetworkError.Service => Texts.ProxyService,
        NetworkError.RateLimited => Texts.ProxyRateLimited,
        NetworkError.InvalidContent => Texts.ProxyInvalidContent,
        NetworkError.Resume => Texts.ResumeIncompatible,
        _ => Texts.ProxyNetwork
    };
}

public sealed class ProxyTestRow : ViewModelBase
{
    private readonly ConnectionTarget _target;
    private CancellationTokenSource? _current;
    private string _result = "";

    public ProxyTestRow(ConnectionTarget target, string title)
    {
        _target = target;
        Title = title;
        CancelCommand = ReactiveCommand.Create(() => { _current?.Cancel(); });
    }

    public string Title { get; }
    public ICommand CancelCommand { get; }
    public bool Running => _current != null;
    public string Result
    {
        get => _result;
        private set => this.RaiseAndSetIfChanged(ref _result, value);
    }

    internal void Invalidate()
    {
        var old = _current;
        _current = null;
        old?.Cancel();
        Result = "";
        this.RaisePropertyChanged(nameof(Running));
    }

    internal async Task RunAsync(IProxyGenerationProvider provider, bool prerelease)
    {
        using var lease = provider.Acquire();
        using var run = _current = new CancellationTokenSource();
        this.RaisePropertyChanged(nameof(Running));
        Result = Texts.ProxyTesting;
        var outcome = await ConnectionDiagnostics.TestAsync(_target, lease, AppGlobal.GitHubApiUrl, prerelease, run.Token);
        // The source doubles as the form revision. Edits/close invalidate even a queued UI continuation.
        if (_current != run) return;
        _current = null;
        this.RaisePropertyChanged(nameof(Running));
        var status = outcome.Cancelled || run.IsCancellationRequested ? Texts.ProxyCancelled :
            outcome.Error is { } error ? ProxyDraft.Explain(error) : Texts.Success;
        if (outcome.Status is { } code) status += $" (HTTP {(int)code})";
        Result = Texts.ProxyTestResult.FormatNoThrow(status, outcome.Milliseconds);
    }
}
