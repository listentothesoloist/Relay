namespace VpnZapretSwitcher.Core.Models;

public sealed class AppSettings
{
    public string AmneziaWgExePath { get; set; } = string.Empty;
    public string SingBoxExePath { get; set; } = string.Empty;
    public string ZapretDirectory { get; set; } = string.Empty;
    public string? SelectedAwgProfileId { get; set; }
    public List<AwgProfile> AwgProfiles { get; set; } = [];
    public List<VpnSubscription> Subscriptions { get; set; } = [];
    public string? SelectedZapretPresetName { get; set; }
    public string CustomZapretArguments { get; set; } = string.Empty;
    public bool ZapretGameFilterEnabled { get; set; } = true;
    public bool AutoSwitchForGames { get; set; } = true;
    public bool SwitchToZapretFromOffOnGame { get; set; } = false;
    public int ReturnToVpnDelaySeconds { get; set; } = 8;
    public List<string> GameExecutables { get; set; } = ["cs2.exe", "dota2.exe"];
    public List<GameRule> GameRules { get; set; } = [];
    public OperatingMode StartupMode { get; set; } = OperatingMode.Off;
    public bool StartMinimized { get; set; } = false;
    public bool GlobalHotkeyEnabled { get; set; } = true;
    public bool FlushDnsOnSwitch { get; set; } = true;
    public bool ShowStatsOnHome { get; set; } = true;
    public bool AutoCheckUpdates { get; set; } = true;
    public string Language { get; set; } = "ru";
}
