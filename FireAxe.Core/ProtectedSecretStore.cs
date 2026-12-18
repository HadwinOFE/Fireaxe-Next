using System.Text;
using Serilog;

namespace FireAxe;

/// <summary>
/// Manages an in-memory plaintext secret alongside a preserved undecryptable
/// serialized ciphertext so autosave never overwrites synced/cross-machine secrets.
/// </summary>
public sealed class ProtectedSecretStore
{
    public const string ProtectedPrefix = "dpapi:";

    private readonly string _description;
    private readonly Func<byte[], byte[]> _protect;
    private readonly Func<byte[], byte[]> _unprotect;
    private readonly bool _trimPlainText;

    public ProtectedSecretStore(
        string description,
        Func<byte[], byte[]> protect,
        Func<byte[], byte[]> unprotect,
        bool trimPlainText = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        ArgumentNullException.ThrowIfNull(protect);
        ArgumentNullException.ThrowIfNull(unprotect);

        _description = description;
        _protect = protect;
        _unprotect = unprotect;
        _trimPlainText = trimPlainText;
    }

    public string PlainText { get; private set; } = "";

    public string? UndecryptableSerialized { get; private set; }

    public bool HasUndecryptable => UndecryptableSerialized is not null;

    public static bool IsLegacyPlainSecret(string? serializedValue)
        => !string.IsNullOrEmpty(serializedValue)
            && !serializedValue.StartsWith(ProtectedPrefix, StringComparison.Ordinal);

    public (bool PlainTextChanged, bool HadUndecryptable) SetPlainText(string? plainText)
    {
        string normalized = plainText ?? "";
        if (_trimPlainText)
        {
            normalized = normalized.Trim();
        }

        bool hadUndecryptable = UndecryptableSerialized is not null;
        UndecryptableSerialized = null;

        bool plainTextChanged = !string.Equals(PlainText, normalized, StringComparison.Ordinal);
        PlainText = normalized;
        return (plainTextChanged, hadUndecryptable);
    }

    public void LoadSerialized(string? serializedValue)
    {
        if (string.IsNullOrEmpty(serializedValue))
        {
            PlainText = "";
            UndecryptableSerialized = null;
            return;
        }

        if (!serializedValue.StartsWith(ProtectedPrefix, StringComparison.Ordinal))
        {
            // Legacy plain text value; the next save stores it protected.
            PlainText = _trimPlainText ? serializedValue.Trim() : serializedValue;
            UndecryptableSerialized = null;
            return;
        }

        try
        {
            byte[] cipherBytes = Convert.FromBase64String(serializedValue[ProtectedPrefix.Length..]);
            byte[] plainBytes = _unprotect(cipherBytes);
            string plainText = Encoding.UTF8.GetString(plainBytes);
            PlainText = _trimPlainText ? plainText.Trim() : plainText;
            UndecryptableSerialized = null;
        }
        catch (Exception ex)
        {
            // Preserve the original ciphertext: it may still decrypt on the
            // machine/user it came from, and autosave must not destroy it.
            Log.Error("Failed to unprotect {Description} ({ErrorType})", _description, ex.GetType().Name);
            PlainText = "";
            UndecryptableSerialized = serializedValue;
        }
    }

    public string Serialize() => TrySerialize(out var value) ? value : "";

    public bool TrySerialize(out string value)
    {
        if (PlainText.Length == 0)
        {
            value = UndecryptableSerialized ?? "";
            return true;
        }

        try
        {
            byte[] protectedBytes = _protect(Encoding.UTF8.GetBytes(PlainText));
            value = ProtectedPrefix + Convert.ToBase64String(protectedBytes);
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("Failed to protect {Description} ({ErrorType})", _description, ex.GetType().Name);
            value = "";
            return false;
        }
    }
}
