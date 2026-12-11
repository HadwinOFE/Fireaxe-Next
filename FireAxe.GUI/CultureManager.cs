using Avalonia;
using Semi.Avalonia;
using UrsaSemiTheme = Ursa.Themes.Semi.UrsaSemiTheme;
using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Globalization;

namespace FireAxe;

public sealed class CultureManager
{
    private static readonly FrozenSet<string> s_supportedCultureStrings = ["en", "zh-Hans"];

    private static readonly Lazy<CultureManager> s_instance = new(() => new CultureManager());

    private readonly CultureInfo _defaultCulture = CultureInfo.CurrentUICulture;

    private CultureManager()
    {

    }

    public static IReadOnlySet<string> SupportedCultureStrings => s_supportedCultureStrings;

    public static CultureManager Instance => s_instance.Value;

    public CultureInfo DefaultCulture => _defaultCulture;

    public void SetCurrentCulture(CultureInfo? culture)
    {
        var resolved = CultureLocalizationUtils.ResolveSupportedCulture(culture, _defaultCulture);

        CultureInfo.DefaultThreadCurrentCulture = resolved;
        CultureInfo.DefaultThreadCurrentUICulture = resolved;
        CultureInfo.CurrentCulture = resolved;
        CultureInfo.CurrentUICulture = resolved;

        if (Application.Current is { } app) 
        {
            var componentLocale = CultureLocalizationUtils.MapToComponentLocale(resolved);
            SemiTheme.OverrideLocaleResources(app, componentLocale);
            UrsaSemiTheme.OverrideLocaleResources(app, componentLocale);
        }
    }

    public void SetCurrentCulture(string? cultureStr) => SetCurrentCulture(cultureStr is null ? null : new CultureInfo(cultureStr));
}
