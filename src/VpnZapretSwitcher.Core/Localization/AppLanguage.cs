namespace VpnZapretSwitcher.Core.Localization;

public static class AppLanguage
{
    public const string Russian = "ru";
    public const string English = "en";

    private static string _current = Russian;

    public static string Current => _current;
    public static bool IsEnglish => _current == English;

    public static string Normalize(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return Russian;
        string trimmed = code.Trim().ToLowerInvariant();
        return trimmed.StartsWith("en", StringComparison.Ordinal) ? English : Russian;
    }

    public static void SetCurrent(string? code)
    {
        _current = Normalize(code);
    }
}
