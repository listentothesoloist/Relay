using System.Text.Json;
using System.Text.Json.Serialization;
using VpnZapretSwitcher.Core.Models;
using VpnZapretSwitcher.Core.Parsers;

namespace VpnZapretSwitcher.Core.Services;

public sealed class SettingsStore
{
    public const string DefaultAmneziaVpnTunnelDllPath = @"C:\Program Files\AmneziaVPN\tunnel.dll";
    public const string DefaultAmneziaWgPath = @"C:\Program Files\AmneziaWG\amneziawg.exe";
    public const string DefaultWireGuardExePath = @"C:\Program Files\WireGuard\wireguard.exe";
    public const string DefaultSingBoxExePath = @"C:\Program Files\sing-box\sing-box.exe";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string _settingsPath;

    public SettingsStore(string? customSettingsPath = null)
    {
        if (!string.IsNullOrWhiteSpace(customSettingsPath))
        {
            _settingsPath = customSettingsPath;
        }
        else
        {
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            _settingsPath = Path.Combine(appData, "VpnZapretSwitcher", "settings.json");
        }
    }

    public string SettingsPath => _settingsPath;

    public AppSettings Load()
    {
        AppSettings settings;
        try
        {
            if (File.Exists(_settingsPath))
            {
                string json = File.ReadAllText(_settingsPath);
                settings = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
            }
            else
            {
                settings = new AppSettings();
            }
        }
        catch
        {
            settings = new AppSettings();
        }

        if (string.IsNullOrWhiteSpace(settings.AmneziaWgExePath))
        {
            if (File.Exists(DefaultAmneziaVpnTunnelDllPath))
                settings.AmneziaWgExePath = DefaultAmneziaVpnTunnelDllPath;
            else if (File.Exists(DefaultAmneziaWgPath))
                settings.AmneziaWgExePath = DefaultAmneziaWgPath;
            else if (File.Exists(DefaultWireGuardExePath))
                settings.AmneziaWgExePath = DefaultWireGuardExePath;
        }

        if (string.IsNullOrWhiteSpace(settings.SingBoxExePath))
        {
            string? foundSingBox = FindDefaultSingBoxPath();
            if (foundSingBox is not null)
                settings.SingBoxExePath = foundSingBox;
        }

        if (string.IsNullOrWhiteSpace(settings.ZapretDirectory)
            && ZapretBatParser.ResolveWinwsPath(ZapretDownloader.DefaultInstallDirectory) is not null)
        {
            settings.ZapretDirectory = ZapretDownloader.DefaultInstallDirectory;
        }

        if (settings.ReturnToVpnDelaySeconds < 0)
            settings.ReturnToVpnDelaySeconds = 0;

        settings.AwgProfiles ??= [];
        settings.Subscriptions ??= [];
        settings.GameExecutables ??= [];
        settings.GameRules ??= [];
        settings.Language = VpnZapretSwitcher.Core.Localization.AppLanguage.Normalize(settings.Language);

        if (settings.GameRules.Count == 0 && settings.GameExecutables.Count > 0)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var exe in settings.GameExecutables)
            {
                string norm = GameWatcherService.NormalizeProcessName(exe);
                if (norm.Length == 0) continue;
                string normalizedExe = norm + ".exe";
                if (seen.Add(normalizedExe))
                {
                    settings.GameRules.Add(new GameRule
                    {
                        Executable = normalizedExe,
                        Action = GameAction.Zapret
                    });
                }
            }
        }

        return settings;
    }

    public void Save(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        string? dir = Path.GetDirectoryName(_settingsPath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        string tempPath = _settingsPath + ".tmp";
        string json = JsonSerializer.Serialize(settings, JsonOptions);
        File.WriteAllText(tempPath, json);
        File.Move(tempPath, _settingsPath, overwrite: true);
    }

    public static string? FindDefaultSingBoxPath()
    {
        string[] candidates =
        [
            Path.Combine(AppContext.BaseDirectory, "sing-box.exe"),
            Path.Combine(AppContext.BaseDirectory, "bin", "sing-box.exe"),
            DefaultSingBoxExePath,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "sing-box", "sing-box.exe")
        ];

        return candidates.FirstOrDefault(File.Exists);
    }
}
