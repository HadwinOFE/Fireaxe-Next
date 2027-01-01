using FireAxe.Resources;

using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;


namespace FireAxe.ViewModels;

internal sealed class ProxyDraft : ObservableObject
{
    private readonly AppSettings _settings;
    private readonly ProxyDraftState _state = new();
    public bool HasChanges => _state.HasChanges;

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
    }

    public void Clear()
    {
        Password = "";
        _clear = true;
        DraftChanged();
    }

    public int Mode
    {
        get => _mode;
        set
        {
            if (value is < 0 or > 2 || _mode == value) return;
            NotifyAndSetIfChanged(ref _mode, value);
            NotifyChanged(nameof(Custom));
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
            NotifyAndSetIfChanged(ref _address, value ?? "");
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
            NotifyAndSetIfChanged(ref _user, value ?? "");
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
            NotifyAndSetIfChanged(ref _password, value ?? "");
            DraftChanged();
        }
    }

    private bool CredentialsChanged => !_settings.Proxy.SameServer(Address) || _settings.Proxy.User != User;
    public string Placeholder => _clear ? Texts.ProxyCleared :
        _settings.Proxy.HasPassword && !CredentialsChanged ? Texts.Hidden : "";

    public string Message
    {
        get => _message;
        private set => NotifyAndSetIfChanged(ref _message, value);
    }

    public void Reset()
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
        NotifyChanged(nameof(HasChanges));
        NotifyChanged(nameof(Placeholder));
        Message = Custom && !_clear && Password.Length == 0 && _settings.Proxy.HasPassword
            ? _settings.Proxy.DecryptionFailed ? Texts.WebProxyCredentialPasswordDecryptFailed
                : CredentialsChanged ? Texts.ProxyChanged : ""
            : "";
    }

    public void CancelTests()
    {
        Edited?.Invoke();
        _state.CancelTests();
    }

    internal ProxySettings? Snapshot()
    {
        if (Custom && !_clear && Password.Length == 0 && _settings.Proxy.HasPassword
            && (_settings.Proxy.DecryptionFailed || CredentialsChanged)) return null;
        try { return _settings.Proxy.Edit((ProxyMode)Mode, Address, User, Password, _clear); }
        catch (NetworkFailure) { Message = Texts.ProxyInvalid; return null; }
    }

    public void Apply()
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
