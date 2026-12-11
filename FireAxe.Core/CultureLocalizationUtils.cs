using System;
using System.Globalization;

namespace FireAxe;

public static class CultureLocalizationUtils
{
    public static CultureInfo ResolveSupportedCulture(CultureInfo? requestedCulture, CultureInfo? systemDefaultCulture = null)
    {
        var candidate = requestedCulture ?? systemDefaultCulture ?? CultureInfo.InstalledUICulture;

        if (string.Equals(candidate.TwoLetterISOLanguageName, "zh", StringComparison.OrdinalIgnoreCase))
        {
            var current = candidate;
            while (!current.Equals(CultureInfo.InvariantCulture))
            {
                if (string.Equals(current.Name, "zh-Hans", StringComparison.OrdinalIgnoreCase))
                {
                    return candidate;
                }
                if (current.Parent.Equals(current))
                {
                    break;
                }
                current = current.Parent;
            }
            return new CultureInfo("zh-Hans");
        }

        if (string.Equals(candidate.TwoLetterISOLanguageName, "en", StringComparison.OrdinalIgnoreCase))
        {
            return candidate;
        }

        return new CultureInfo("en");
    }

    public static CultureInfo MapToComponentLocale(CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(culture);

        return string.Equals(culture.TwoLetterISOLanguageName, "zh", StringComparison.OrdinalIgnoreCase)
            ? new CultureInfo("zh-CN")
            : new CultureInfo("en-US");
    }
}
