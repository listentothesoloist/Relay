using System.Windows;
using VpnZapretSwitcher.Core.Localization;

namespace VpnZapretSwitcher.App.Localization;

public static class Loc
{
    private const string StringsPathPrefix = "Localization/Strings.";
    private static readonly Uri RuUri = new("Localization/Strings.ru.xaml", UriKind.Relative);
    private static readonly Uri EnUri = new("Localization/Strings.en.xaml", UriKind.Relative);

    public static string CurrentLanguage => AppLanguage.Current;

    public static void Apply(string? languageCode)
    {
        string normalized = AppLanguage.Normalize(languageCode);
        AppLanguage.SetCurrent(normalized);

        var app = System.Windows.Application.Current;
        if (app is null) return;

        var targetUri = normalized == AppLanguage.English ? EnUri : RuUri;
        var merged = app.Resources.MergedDictionaries;

        ResourceDictionary? existing = merged.FirstOrDefault(d =>
            d.Source is not null && d.Source.OriginalString.StartsWith(StringsPathPrefix, StringComparison.OrdinalIgnoreCase));

        var newDict = new ResourceDictionary { Source = targetUri };
        if (existing is not null)
        {
            int idx = merged.IndexOf(existing);
            merged[idx] = newDict;
        }
        else
        {
            merged.Add(newDict);
        }
    }

    public static string Get(string key)
    {
        var app = System.Windows.Application.Current;
        if (app?.TryFindResource(key) is string value)
            return value;
        return key;
    }

    public static string Format(string key, params object[] args)
    {
        string template = Get(key);
        try
        {
            return string.Format(template, args);
        }
        catch
        {
            return template;
        }
    }
}
