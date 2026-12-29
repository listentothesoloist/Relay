using System.Text;
using System.Text.RegularExpressions;
using VpnZapretSwitcher.Core.Models;

namespace VpnZapretSwitcher.Core.Parsers;

public static partial class ZapretBatParser
{
    private static readonly HashSet<string> UtilityScripts = new(StringComparer.OrdinalIgnoreCase)
    {
        "service.bat",
        "check_updates.bat",
        "service_remove.bat",
        "service_status.bat",
        "service_install.bat",
        "service_goodbye_discord.bat"
    };

    public static string? ResolveWinwsPath(string? zapretDirectory)
    {
        if (string.IsNullOrWhiteSpace(zapretDirectory) || !Directory.Exists(zapretDirectory))
            return null;

        string[] candidates =
        [
            Path.Combine(zapretDirectory, "bin", "winws2.exe"),
            Path.Combine(zapretDirectory, "winws2.exe"),
            Path.Combine(zapretDirectory, "bin", "winws.exe"),
            Path.Combine(zapretDirectory, "winws.exe")
        ];

        foreach (var path in candidates)
        {
            if (File.Exists(path)) return path;
        }

        return null;
    }

    public static List<ZapretPreset> ScanDirectory(string? zapretDirectory, bool gameFilterEnabled)
    {
        var presets = new List<ZapretPreset>();
        if (string.IsNullOrWhiteSpace(zapretDirectory) || !Directory.Exists(zapretDirectory))
            return presets;

        string rootDir = Path.GetFullPath(zapretDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string binDir = Directory.Exists(Path.Combine(rootDir, "bin"))
            ? Path.Combine(rootDir, "bin") + Path.DirectorySeparatorChar
            : rootDir + Path.DirectorySeparatorChar;
        string listsDir = Directory.Exists(Path.Combine(rootDir, "lists"))
            ? Path.Combine(rootDir, "lists") + Path.DirectorySeparatorChar
            : rootDir + Path.DirectorySeparatorChar;
        string luaDir = Directory.Exists(Path.Combine(rootDir, "lua"))
            ? Path.Combine(rootDir, "lua") + Path.DirectorySeparatorChar
            : rootDir + Path.DirectorySeparatorChar;
        string dp0 = rootDir + Path.DirectorySeparatorChar;
        string gameFilter = gameFilterEnabled ? "1024-65535" : "12";
        string gameFilterMode = gameFilterEnabled ? "udp" : "none";
        var (youtubeWsOptions, youtubeWsProfile) = ResolveYoutubeWs(rootDir);

        var batFiles = Directory.EnumerateFiles(rootDir, "*.bat", SearchOption.TopDirectoryOnly)
            .OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase);

        foreach (var batFile in batFiles)
        {
            string fileName = Path.GetFileName(batFile);
            if (UtilityScripts.Contains(fileName))
                continue;

            try
            {
                string? args = ParseBatFile(
                    batFile,
                    binDir,
                    listsDir,
                    luaDir,
                    dp0,
                    gameFilter,
                    gameFilterMode,
                    youtubeWsOptions,
                    youtubeWsProfile);

                if (!string.IsNullOrWhiteSpace(args))
                {
                    presets.Add(new ZapretPreset
                    {
                        Name = Path.GetFileNameWithoutExtension(fileName),
                        Arguments = args,
                        SourceFile = batFile,
                        IsCustom = false
                    });
                }
            }
            catch
            {
                // Skip unreadable or malformed batch scripts
            }
        }

        return presets;
    }

    public static string? ParseBatFile(
        string batFilePath,
        string binDir,
        string listsDir,
        string dp0,
        string gameFilter,
        string gameFilterMode)
    {
        return ParseBatFile(batFilePath, binDir, listsDir, dp0, dp0, gameFilter, gameFilterMode, string.Empty, string.Empty);
    }

    public static string? ParseBatFile(
        string batFilePath,
        string binDir,
        string listsDir,
        string luaDir,
        string dp0,
        string gameFilter,
        string gameFilterMode,
        string youtubeWsOptions,
        string youtubeWsProfile)
    {
        string raw = File.ReadAllText(batFilePath, Encoding.UTF8);
        var joinedLines = JoinCaretContinuations(raw);

        foreach (var line in joinedLines)
        {
            string trimmed = line.Trim();
            if (trimmed.StartsWith("REM ", StringComparison.OrdinalIgnoreCase)
                || trimmed.StartsWith("::", StringComparison.Ordinal)
                || trimmed.StartsWith("echo ", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var match = WinwsLineRegex().Match(trimmed);
            if (!match.Success)
                continue;

            string args = match.Groups["args"].Value.Trim();
            if (string.IsNullOrWhiteSpace(args))
                continue;

            // Substitute common Flowseal / bol-van batch variables (including Zapret 2.0.0)
            args = ReplaceCaseInsensitive(args, "%BIN%", binDir);
            args = ReplaceCaseInsensitive(args, "%LISTS%", listsDir);
            args = ReplaceCaseInsensitive(args, "%LUA%", luaDir);
            args = ReplaceCaseInsensitive(args, "%~dp0", dp0);
            args = ReplaceCaseInsensitive(args, "%GameFilter%", gameFilter);
            args = ReplaceCaseInsensitive(args, "%GameFilterTCP%", gameFilter);
            args = ReplaceCaseInsensitive(args, "%GameFilterUDP%", gameFilter);
            args = ReplaceCaseInsensitive(args, "%GameFilterMode%", gameFilterMode);
            args = ReplaceCaseInsensitive(args, "%YoutubeWSOptions%", youtubeWsOptions);
            args = ReplaceCaseInsensitive(args, "%YoutubeWSProfile%", youtubeWsProfile);

            // Clean double-quotes artifact like ""C:\path\file.txt"" that can arise when bat wraps %LISTS% in quotes
            args = DoubleQuotedFixRegex().Replace(args, "\"$1\"");

            // Normalize redundant spaces outside quotes
            args = NormalizeSpaces(args);

            if (!string.IsNullOrWhiteSpace(args))
                return args;
        }

        return null;
    }

    private static (string Options, string Profile) ResolveYoutubeWs(string rootDir)
    {
        string compensateLua = Path.Combine(rootDir, "lua", "wssize-compensate.lua");
        if (!File.Exists(compensateLua))
            return (string.Empty, string.Empty);

        string mode = "ws-disorder";
        string flagFile = Path.Combine(rootDir, "utils", "youtube_ws.enabled");
        if (File.Exists(flagFile))
        {
            try
            {
                foreach (var line in File.ReadAllLines(flagFile))
                {
                    string trimmed = line.Trim();
                    if (trimmed.StartsWith("mode=", StringComparison.OrdinalIgnoreCase))
                    {
                        mode = trimmed["mode=".Length..].Trim().ToLowerInvariant();
                        break;
                    }
                }
            }
            catch
            {
                // Keep default mode
            }
        }

        if (mode == "disabled")
            return (string.Empty, string.Empty);

        string actions;
        string extra = string.Empty;
        switch (mode)
        {
            case "ws-fake":
                actions = "--lua-desync=fake:blob=gz:tcp_seq=-10000:tcp_ack=-66000:ip_id=zero:repeats=5 --lua-desync=multidisorder:pos=1,midsld:ip_id=zero";
                extra = "--blob=gz:0x00000000";
                break;
            case "ws-disorder2":
                actions = "--lua-desync=multidisorder:pos=1,sld+2,midsld+2,endhost-3:ip_id=zero";
                break;
            default:
                actions = "--lua-desync=multidisorder:pos=1,midsld-1:ip_id=zero";
                break;
        }

        string options = "--wf-tcp-empty=1 --ipcache-hostname=1 --lua-init=@\"..\\lua\\wssize-compensate.lua\" --lua-init=@\"..\\lua\\wssize-retry.lua\"";
        if (extra.Length > 0)
            options = $"{options} {extra}";

        string profile = $"--name=GooglevideoWS --filter-tcp=443 --hostlist-domains=googlevideo.com --payload=all --in-range=-s1 --lua-desync=wssize_first_retry --lua-desync=wssize_compensate --in-range=x --lua-desync=wssize:wsize=1:scale=1 --payload=tls_client_hello {actions} --new";

        return (options, profile);
    }

    private static List<string> JoinCaretContinuations(string content)
    {
        var rawLines = content.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var result = new List<string>();
        var current = new StringBuilder();
        bool inContinuation = false;

        foreach (var rawLine in rawLines)
        {
            string trimmedEnd = rawLine.TrimEnd();

            // Windows cmd.exe skips blank lines that follow a caret continuation (as used in Zapret 2.0.0 general.bat)
            if (inContinuation && string.IsNullOrWhiteSpace(trimmedEnd))
            {
                continue;
            }

            if (trimmedEnd.EndsWith('^'))
            {
                current.Append(trimmedEnd[..^1]).Append(' ');
                inContinuation = true;
            }
            else
            {
                current.Append(rawLine);
                result.Add(current.ToString());
                current.Clear();
                inContinuation = false;
            }
        }

        if (current.Length > 0)
            result.Add(current.ToString());

        return result;
    }

    private static string ReplaceCaseInsensitive(string input, string token, string value)
    {
        return Regex.Replace(input, Regex.Escape(token), _ => value, RegexOptions.IgnoreCase);
    }

    private static string NormalizeSpaces(string input)
    {
        var sb = new StringBuilder(input.Length);
        bool inQuotes = false;
        bool prevSpace = false;

        foreach (char c in input)
        {
            if (c == '"')
            {
                inQuotes = !inQuotes;
                sb.Append(c);
                prevSpace = false;
            }
            else if (char.IsWhiteSpace(c) && !inQuotes)
            {
                if (!prevSpace)
                {
                    sb.Append(' ');
                    prevSpace = true;
                }
            }
            else
            {
                sb.Append(c);
                prevSpace = false;
            }
        }

        return sb.ToString().Trim();
    }

    [GeneratedRegex(@"winws2?\.exe""?\s+(?<args>.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex WinwsLineRegex();

    [GeneratedRegex("\"\"([^\"]+)\"\"")]
    private static partial Regex DoubleQuotedFixRegex();
}
