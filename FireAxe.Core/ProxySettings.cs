using System.Security.Cryptography;
using Newtonsoft.Json.Linq;

namespace FireAxe;

public sealed class ProxyDraftState
{
    public bool HasChanges { get; private set; }
    public bool HasTestResults { get; private set; }

    // Never display embedded credentials or query values from malformed legacy addresses.
    public static string DisplayAddress(ProxySettings saved) =>
        saved.Address.IndexOfAny(['@', '?', '#']) >= 0 ? "" : saved.Address;

    public void Update(ProxySettings saved, ProxyMode mode, string address, string user, string password, bool clear)
    {
        HasChanges = mode != saved.Mode || mode == ProxyMode.Custom &&
            (address != DisplayAddress(saved) || user != saved.User || password.Length != 0 || clear);
        CancelTests();
    }

    public void StartTests() => HasTestResults = true;
    public void CancelTests() => HasTestResults = false;
}

public sealed class ProxySettings
{
    private const string ModeKey = "WebProxyMode";
    private const string AddressKey = "WebProxyAddress";
    private const string UserKey = "WebProxyCredentialUserName";
    private const string SecretKey = "WebProxyCredentialPassword";
    private readonly JObject _fields;
    private readonly Func<ProtectedSecretStore> _newStore;
    private readonly ProtectedSecretStore _secret;
    public ProxyMode Mode { get; }
    public string Address => _fields[AddressKey]?.ToString() ?? "";
    public string User => _fields[UserKey]?.ToString() ?? "";
    public bool HasPassword => _secret.HasUndecryptable || _secret.PlainText.Length != 0;
    public bool DecryptionFailed => _secret.HasUndecryptable;
    public ProxyRoute Route { get; }
    public bool Invalid => Route is { Mode: ProxyMode.Custom, Endpoint: null };

    private ProxySettings(JObject fields, Func<ProtectedSecretStore> newStore, ProtectedSecretStore? secret = null)
    {
        _fields = fields;
        _newStore = newStore;
        _secret = secret ?? newStore();
        if (secret == null) _secret.LoadSerialized(fields[SecretKey]?.ToString());

        bool badMode = fields[AddressKey]?.Type is not (null or JTokenType.String);
        if (fields[ModeKey] == null)
        {
            Mode = !badMode && Address.Length == 0 && !DecryptionFailed ? ProxyMode.System : ProxyMode.Custom;
            fields[ModeKey] = Mode.ToString();
        }
        else if (fields[ModeKey]?.Type == JTokenType.String &&
                 Enum.TryParse<ProxyMode>(fields[ModeKey]!.ToString(), out var mode) && Enum.IsDefined(mode)
                 && fields[ModeKey]!.ToString() == mode.ToString())
            Mode = mode;
        else
        {
            Mode = ProxyMode.Custom;
            badMode = true;
        }

        if (Mode != ProxyMode.Custom)
            Route = new(Mode, null);
        else
        {
            bool valid = ProxyRoute.TryParse(Address, out var uri) && !badMode && !DecryptionFailed &&
                fields[UserKey]?.Type is null or JTokenType.String &&
                fields[SecretKey]?.Type is null or JTokenType.String;
            Route = new(Mode, valid ? uri : null);
        }
    }

    // Extract raw tokens before Json.NET population, preserving even malformed endpoints.
    public static ProxySettings Extract(JObject settings, Func<ProtectedSecretStore> newStore)
    {
        var fields = new JObject();
        foreach (string key in new[] { ModeKey, AddressKey, UserKey, SecretKey })
        {
            if (settings.Property(key, StringComparison.OrdinalIgnoreCase) is not { } property) continue;
            fields[key] = property.Value;
            property.Remove();
        }
        return new(fields, newStore);
    }

    public bool SameServer(string address) => ProxyRoute.TryParse(Address, out var a)
        && ProxyRoute.TryParse(address, out var b) && a!.IdnHost == b!.IdnHost && a.Port == b.Port;

    public ProxySettings Edit(ProxyMode mode, string address, string user, string password, bool clear)
    {
        if (!Enum.IsDefined(mode)) throw new NetworkFailure(NetworkError.Configuration);
        var fields = (JObject)_fields.DeepClone();
        fields[ModeKey] = mode.ToString();
        if (mode != ProxyMode.Custom) return new(fields, _newStore, _secret);
        if (!ProxyRoute.TryParse(address, out _)) throw new NetworkFailure(NetworkError.Configuration);
        bool keep = !clear && password.Length == 0;
        if (keep && HasPassword && (DecryptionFailed || !SameServer(address) || user != User))
            throw new NetworkFailure(NetworkError.Configuration);
        fields[AddressKey] = address;
        fields[UserKey] = user;
        var secret = _secret;
        if (!keep)
        {
            secret = _newStore();
            secret.SetPlainText(clear ? "" : password);
            fields.Remove(SecretKey);
        }
        var result = new ProxySettings(fields, _newStore, secret);
        if (result.Invalid) throw new NetworkFailure(NetworkError.Configuration);
        return result;
    }

    public void WriteTo(JObject settings)
    {
        if (_fields[SecretKey] == null || _fields[SecretKey]?.Type == JTokenType.String &&
            ProtectedSecretStore.IsLegacyPlainSecret(_fields[SecretKey]?.ToString()))
        {
            if (!_secret.TrySerialize(out var cipher)) throw new CryptographicException("Cannot protect proxy password.");
            _fields[SecretKey] = cipher;
        }
        foreach (var field in _fields.Properties()) settings[field.Name] = field.Value;
    }

    public ProxyGenerationProvider Open(string userAgent) => new(Route, userAgent, User, _secret.PlainText);

    public void Publish(ProxyGenerationProvider provider, Action write)
        => provider.PublishAfterSave(Route, User, _secret.PlainText, write);
}

// Serialized settings writes, including synchronous exit saves and delayed autosave snapshots.
public sealed class SettingsWriteQueue
{
    private readonly object _gate = new();
    private long _next;
    private long _written;
    public long Capture() => Interlocked.Increment(ref _next);

    public bool Write(long revision, Action write)
    {
        lock (_gate)
        {
            if (revision <= _written) return false;
            write();
            _written = revision;
            return true;
        }
    }
}
