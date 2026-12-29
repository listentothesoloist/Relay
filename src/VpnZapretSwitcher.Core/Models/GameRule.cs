using System.Text.Json.Serialization;
using VpnZapretSwitcher.Core.Localization;

namespace VpnZapretSwitcher.Core.Models;

public enum GameAction
{
    Zapret = 0,
    Off = 1,
    Ignore = 2,
    Vpn = 3
}

public sealed class GameRule
{
    public string Executable { get; set; } = string.Empty;
    public string? DisplayTitle { get; set; }
    public GameAction Action { get; set; } = GameAction.Zapret;
    public string? ZapretPresetName { get; set; }

    [JsonIgnore]
    public string ActionSummary => Action switch
    {
        GameAction.Off => AppLanguage.IsEnglish ? "Direct" : "Напрямую",
        GameAction.Vpn => "VPN",
        GameAction.Ignore => AppLanguage.IsEnglish ? "No action" : "Не реагировать",
        _ => string.IsNullOrWhiteSpace(ZapretPresetName)
            ? (AppLanguage.IsEnglish ? "Zapret (default)" : "Zapret (по умолчанию)")
            : $"Zapret: {ZapretPresetName}"
    };

    [JsonIgnore]
    public string DisplayName => string.IsNullOrWhiteSpace(DisplayTitle)
        ? Executable
        : $"{DisplayTitle} ({Executable})";

    [JsonIgnore]
    public string DisplayLine => $"{DisplayName}  —  {ActionSummary}";

    public override string ToString() => DisplayLine;
}
