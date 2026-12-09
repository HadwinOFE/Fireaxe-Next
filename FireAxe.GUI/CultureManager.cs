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
        culture ??= DefaultCulture;

        CultureInfo.DefaultThreadCurrentCulture = culture;
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        CultureInfo.CurrentCulture = culture;
        CultureInfo.CurrentUICulture = culture;

        if (Application.Current is { } app) 
        {
            SemiTheme.OverrideLocaleResources(app, culture);
            // Ursa locale keys (1.15.1; re-verify for 2.3.2) are exact zh-CN/en-US/fr-FR/ru-RU,
            // while the app uses zh-Hans/en; map before overriding.
            UrsaSemiTheme.OverrideLocaleResources(app, MapToUrsaLocale(culture));
        }
    }

    public void SetCurrentCulture(string? cultureStr) => SetCurrentCulture(cultureStr is null ? null : new CultureInfo(cultureStr));

    private static CultureInfo MapToUrsaLocale(CultureInfo culture) => culture.TwoLetterISOLanguageName switch
    {
        "zh" => new CultureInfo("zh-CN"),
        "en" => new CultureInfo("en-US"),
        _ => culture,
    };
}
