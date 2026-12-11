using System;
using System.Diagnostics.CodeAnalysis;

namespace FireAxe;

public static class WebUriUtils
{
    public static bool TryNormalizeHttpUrl(string? url, [NotNullWhen(true)] out string? normalizedUrl)
    {
        normalizedUrl = null;
        if (string.IsNullOrWhiteSpace(url))
        {
            return false;
        }

        string trimmed = url.Trim();
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
        {
            return false;
        }

        if ((uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            && !string.IsNullOrEmpty(uri.Host))
        {
            normalizedUrl = uri.AbsoluteUri;
            return true;
        }

        return false;
    }
}
