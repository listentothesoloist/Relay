using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace VpnZapretSwitcher.Core.Services;

public sealed record SteamGameCandidate(string GameName, string ExecutableName, string FullPath)
{
    public string DisplayLabel => $"{GameName}  ({ExecutableName})";
    public override string ToString() => DisplayLabel;
}

public static partial class SteamLibraryScanner
{
    private const uint RRF_RT_REG_SZ = 0x00000002;
    private const uint RRF_RT_REG_EXPAND_SZ = 0x00000004;
    private static readonly IntPtr HKEY_CURRENT_USER = new(unchecked((int)0x80000001));
    private static readonly IntPtr HKEY_LOCAL_MACHINE = new(unchecked((int)0x80000002));

    private static readonly string[] IgnoredExeSubstrings =
    [
        "unins",
        "crashhandler",
        "crashreporter",
        "vcredist",
        "vc_redist",
        "dxsetup",
        "redist",
        "installer",
        "setup",
        "beservice",
        "beclient",
        "easyanticheat",
        "ueprereq",
        "dotnet",
        "unitycrashhandler",
        "cefprocess",
        "webview",
        "helper",
        "updater",
        "patcher",
        "benchmark",
        "dedicatedserver",
        "server.exe",
        "compiler",
        "reportbug",
        "createdump"
    ];

    private static readonly string[] IgnoredGameNames =
    [
        "Steamworks Common Redistributables",
        "Steam Linux Runtime",
        "Proton "
    ];

    public static List<string> ParseLibraryFoldersVdf(string vdfContent)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (string.IsNullOrWhiteSpace(vdfContent))
            return result;

        foreach (Match m in VdfPathRegex().Matches(vdfContent))
        {
            string raw = m.Groups[1].Value.Replace(@"\\", @"\").Trim();
            if (raw.Length > 0 && seen.Add(raw))
                result.Add(raw);
        }

        // Legacy libraryfolders.vdf format: "1" "D:\\SteamLibrary"
        if (result.Count == 0)
        {
            foreach (Match m in LegacyVdfPathRegex().Matches(vdfContent))
            {
                string raw = m.Groups[1].Value.Replace(@"\\", @"\").Trim();
                if (raw.Length > 0 && seen.Add(raw))
                    result.Add(raw);
            }
        }

        return result;
    }

    public static (string? AppName, string? InstallDir) ParseAppManifestAcf(string acfContent)
    {
        if (string.IsNullOrWhiteSpace(acfContent))
            return (null, null);

        string? name = null;
        string? installDir = null;

        var nameMatch = AcfNameRegex().Match(acfContent);
        if (nameMatch.Success)
            name = nameMatch.Groups[1].Value.Trim();

        var dirMatch = AcfInstallDirRegex().Match(acfContent);
        if (dirMatch.Success)
            installDir = dirMatch.Groups[1].Value.Trim();

        return (name, installDir);
    }

    public static List<SteamGameCandidate> ScanInstalledGames()
    {
        var libraries = DiscoverLibraryPaths();
        var candidates = new List<SteamGameCandidate>();
        var seenKey = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var library in libraries)
        {
            string steamApps = Path.Combine(library, "steamapps");
            if (!Directory.Exists(steamApps)) continue;

            string[] manifests;
            try
            {
                manifests = Directory.GetFiles(steamApps, "appmanifest_*.acf");
            }
            catch
            {
                continue;
            }

            foreach (var manifest in manifests)
            {
                string acfText;
                try
                {
                    acfText = File.ReadAllText(manifest);
                }
                catch
                {
                    continue;
                }

                var (appName, installDir) = ParseAppManifestAcf(acfText);
                if (string.IsNullOrWhiteSpace(appName) || string.IsNullOrWhiteSpace(installDir))
                    continue;

                if (IgnoredGameNames.Any(ign => appName.StartsWith(ign, StringComparison.OrdinalIgnoreCase)))
                    continue;

                string gameDir = Path.Combine(steamApps, "common", installDir);
                if (!Directory.Exists(gameDir)) continue;

                var bestExes = FindBestExecutables(gameDir, appName, installDir);
                foreach (var exePath in bestExes)
                {
                    string exeName = Path.GetFileName(exePath);
                    string key = $"{appName}|{exeName}";
                    if (seenKey.Add(key))
                    {
                        candidates.Add(new SteamGameCandidate(appName, exeName, exePath));
                    }
                }
            }
        }

        return candidates
            .OrderBy(c => c.GameName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(c => c.ExecutableName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static List<string> DiscoverLibraryPaths()
    {
        var roots = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddIfExists(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            string normalized = path.Replace('/', '\\').TrimEnd('\\');
            if (normalized.Length > 0 && Directory.Exists(normalized) && seen.Add(normalized))
                roots.Add(normalized);
        }

        AddIfExists(ReadRegistryString(HKEY_CURRENT_USER, @"Software\Valve\Steam", "SteamPath"));
        AddIfExists(ReadRegistryString(HKEY_LOCAL_MACHINE, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath"));
        AddIfExists(ReadRegistryString(HKEY_LOCAL_MACHINE, @"SOFTWARE\Valve\Steam", "InstallPath"));
        AddIfExists(@"C:\Program Files (x86)\Steam");
        AddIfExists(@"C:\Program Files\Steam");

        var allLibraries = new List<string>(roots);
        var libSeen = new HashSet<string>(roots, StringComparer.OrdinalIgnoreCase);

        foreach (var root in roots)
        {
            string vdfPath = Path.Combine(root, "steamapps", "libraryfolders.vdf");
            if (!File.Exists(vdfPath)) continue;

            try
            {
                string content = File.ReadAllText(vdfPath);
                foreach (var lib in ParseLibraryFoldersVdf(content))
                {
                    string norm = lib.Replace('/', '\\').TrimEnd('\\');
                    if (Directory.Exists(norm) && libSeen.Add(norm))
                        allLibraries.Add(norm);
                }
            }
            catch
            {
                // Ignore unreadable VDF
            }
        }

        return allLibraries;
    }

    private static List<string> FindBestExecutables(string gameDir, string appName, string installDir)
    {
        var found = new List<(string Path, long Size, int Score)>();
        var appTokens = ExtractTokens(appName).Concat(ExtractTokens(installDir)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        CollectExesRecursive(gameDir, depth: 0, maxDepth: 4, found, appTokens);

        if (found.Count == 0)
            return [];

        return found
            .OrderByDescending(f => f.Score)
            .ThenByDescending(f => f.Size)
            .GroupBy(f => Path.GetFileName(f.Path), StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First().Path)
            .Take(2)
            .ToList();
    }

    private static void CollectExesRecursive(
        string dir,
        int depth,
        int maxDepth,
        List<(string Path, long Size, int Score)> found,
        List<string> appTokens)
    {
        if (depth > maxDepth) return;

        try
        {
            foreach (var file in Directory.EnumerateFiles(dir, "*.exe"))
            {
                string fileName = Path.GetFileName(file);
                if (IgnoredExeSubstrings.Any(s => fileName.Contains(s, StringComparison.OrdinalIgnoreCase)))
                    continue;

                long size;
                try
                {
                    size = new FileInfo(file).Length;
                }
                catch
                {
                    continue;
                }

                // Skip tiny stub executables (< 100 KB) unless nothing else exists
                if (size < 100 * 1024 && depth > 1) continue;

                string stem = Path.GetFileNameWithoutExtension(fileName);
                int score = 0;
                if (stem.EndsWith("-Win64-Shipping", StringComparison.OrdinalIgnoreCase)) score += 30;
                if (appTokens.Any(t => t.Length >= 3 && stem.Contains(t, StringComparison.OrdinalIgnoreCase))) score += 20;
                if (file.Contains(@"\bin\win64\", StringComparison.OrdinalIgnoreCase)) score += 10;
                if (depth == 0) score += 5;

                found.Add((file, size, score));
            }
        }
        catch
        {
            return;
        }

        if (depth == maxDepth) return;

        try
        {
            foreach (var sub in Directory.EnumerateDirectories(dir))
            {
                string subName = Path.GetFileName(sub);
                if (subName.StartsWith('_')
                    || subName.Contains("redist", StringComparison.OrdinalIgnoreCase)
                    || subName.Contains("crash", StringComparison.OrdinalIgnoreCase)
                    || subName.Equals("locales", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                CollectExesRecursive(sub, depth + 1, maxDepth, found, appTokens);
            }
        }
        catch
        {
            // Ignore inaccessible directories
        }
    }

    private static List<string> ExtractTokens(string text)
    {
        return text
            .Split([' ', '-', '_', ':', '.', '™', '®'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(t => t.Length >= 2)
            .ToList();
    }

    private static string? ReadRegistryString(IntPtr rootKey, string subKey, string valueName)
    {
        try
        {
            uint sizeBytes = 1024;
            char[] buffer = new char[512];
            int status = RegGetValueW(rootKey, subKey, valueName, RRF_RT_REG_SZ | RRF_RT_REG_EXPAND_SZ, IntPtr.Zero, buffer, ref sizeBytes);
            if (status != 0) return null;

            int charCount = (int)(sizeBytes / 2);
            int nullIdx = Array.IndexOf(buffer, '\0', 0, Math.Min(charCount, buffer.Length));
            return new string(buffer, 0, nullIdx >= 0 ? nullIdx : Math.Min(charCount, buffer.Length)).Trim();
        }
        catch
        {
            return null;
        }
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegGetValueW(
        IntPtr hkey,
        string lpSubKey,
        string lpValue,
        uint dwFlags,
        IntPtr pdwType,
        char[] pvData,
        ref uint pcbData);

    [GeneratedRegex("\"path\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase)]
    private static partial Regex VdfPathRegex();

    [GeneratedRegex("\"\\d+\"\\s+\"([A-Za-z]:[^\"]+)\"")]
    private static partial Regex LegacyVdfPathRegex();

    [GeneratedRegex("\"name\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase)]
    private static partial Regex AcfNameRegex();

    [GeneratedRegex("\"installdir\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase)]
    private static partial Regex AcfInstallDirRegex();
}
