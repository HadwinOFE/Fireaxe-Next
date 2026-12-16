using System;
using ValveKeyValue;

namespace FireAxe;

internal static class KVObjectExtensions
{
    public static KVObject? TryGetChildValueIgnoreCase(this KVObject obj, string name)
    {
        ArgumentNullException.ThrowIfNull(name);

        foreach (var (key, value) in obj)
        {
            if (string.Equals(name, key, StringComparison.OrdinalIgnoreCase))
            {
                return value;
            }
        }

        return null;
    }
}
