using System.Collections.Frozen;

namespace FireAxe;

/// <summary>Anchored paths. * spans directories, ? matches one non-separator,
/// **/ also matches zero directories. A trailing slash includes the entire subtree.</summary>
public sealed class VpkConflictIgnoreRules : IVpkAddonConflictIgnoringFileSet
{
    private readonly FrozenSet<string> _exact;
    private readonly string[] _patterns;
    private readonly IVpkAddonConflictIgnoringFileSet? _additional;

    public VpkConflictIgnoreRules(IEnumerable<string> rules, IVpkAddonConflictIgnoringFileSet? additional = null)
    {
        _additional = additional;
        var normalized = Normalize(rules);
        _exact = normalized.Where(rule => !IsPattern(rule)).ToFrozenSet(StringComparer.OrdinalIgnoreCase);
        _patterns = normalized.Where(IsPattern).Select(rule => rule.EndsWith('/') ? rule + "*" : rule).ToArray();
    }

    private static bool IsPattern(string rule) => rule.EndsWith('/') || rule.IndexOfAny(['*', '?']) >= 0;

    // Keep only the most recent star's retry point. Unlike compiling an imported
    // pattern as a regex, this also accepts arbitrarily long literal prefixes.
    private static bool Matches(string rule, string file)
    {
        int pattern = 0, position = 0, resume = -1, retry = 0;
        bool directories = false;
        while (position < file.Length)
        {
            if (pattern < rule.Length && rule[pattern] == '*')
            {
                directories = (pattern == 0 || rule[pattern - 1] == '/')
                    && rule.AsSpan(pattern).StartsWith("**/", StringComparison.Ordinal);
                pattern += directories ? 3 : 1;
                resume = pattern;
                retry = position;
            }
            else if (pattern < rule.Length && (rule[pattern] == '?'
                ? file[position] != '/'
                : char.ToUpperInvariant(rule[pattern]) == char.ToUpperInvariant(file[position])))
            {
                pattern++;
                position++;
            }
            else
            {
                if (resume < 0) return false;
                if (directories)
                {
                    retry = file.IndexOf('/', retry);
                    if (retry < 0) return false;
                }
                position = ++retry;
                pattern = resume;
            }
        }
        return rule.AsSpan(pattern).Trim('*').IsEmpty;
    }

    private static string PathText(string value)
    {
        value = value.Trim().Replace('\\', '/').TrimStart('/');
        while (value.StartsWith("./", StringComparison.Ordinal)) value = value[2..].TrimStart('/');
        return value;
    }

    public static string[] Normalize(IEnumerable<string> rules) =>
        rules.Where(line => !string.IsNullOrWhiteSpace(line)).Select(PathText)
            .Where(line => line.Length > 0 && !line.StartsWith('#'))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    public bool ShouldIgnore(string file)
    {
        if (_additional?.ShouldIgnore(file) == true) return true;
        file = PathText(file);
        if (_exact.Contains(file)) return true;
        foreach (var pattern in _patterns)
            if (Matches(pattern, file)) return true;
        return false;
    }
}
