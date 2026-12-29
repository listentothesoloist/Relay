using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace VpnZapretSwitcher.Core.Services;

public sealed record AppUpdateProgress(string StageKey, long BytesDownloaded, long? TotalBytes);

public sealed record AppReleaseInfo(
    string TagName,
    Version Version,
    string ReleaseNotes,
    string HtmlUrl,
    string AssetName,
    string DownloadUrl,
    long SizeBytes,
    string? ChecksumsUrl);

public sealed record AppUpdateCheckResult(
    Version CurrentVersion,
    AppReleaseInfo? LatestRelease,
    bool IsUpdateAvailable);

public sealed record AppUpdateDownloadResult(
    AppReleaseInfo Release,
    string ExtractedExePath,
    string StagingDirectory,
    bool ChecksumVerified);

public static class AppUpdater
{
    public const string DefaultRepository = "listentothesoloist/Relay";
    public static readonly string LatestReleaseApiUrl = $"https://api.github.com/repos/{DefaultRepository}/releases/latest";
    public static readonly string ReleasesPageUrl = $"https://github.com/{DefaultRepository}/releases/latest";

    public static string StagingRootDirectory => Path.Combine(Path.GetTempPath(), "RelayUpdate");

    public static Version NormalizeVersion(Version version)
    {
        ArgumentNullException.ThrowIfNull(version);
        return new Version(
            Math.Max(0, version.Major),
            Math.Max(0, version.Minor),
            Math.Max(0, version.Build));
    }

    public static bool TryParseVersion(string? raw, out Version version)
    {
        version = new Version(0, 0, 0);
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        string cleaned = raw.Trim();
        if (cleaned.StartsWith('v') || cleaned.StartsWith('V'))
            cleaned = cleaned[1..];

        int plusIdx = cleaned.IndexOf('+');
        if (plusIdx >= 0)
            cleaned = cleaned[..plusIdx];

        int dashIdx = cleaned.IndexOf('-');
        if (dashIdx >= 0)
            cleaned = cleaned[..dashIdx];

        cleaned = cleaned.Trim();
        if (!Version.TryParse(cleaned, out var parsed))
            return false;

        version = NormalizeVersion(parsed);
        return true;
    }

    public static Version ParseVersion(string raw)
    {
        if (!TryParseVersion(raw, out var version))
            throw new FormatException($"Не удалось разобрать версию: {raw}");
        return version;
    }

    public static Version GetCurrentAppVersion(Assembly? assembly = null)
    {
        var asm = assembly ?? Assembly.GetEntryAssembly() ?? Assembly.GetExecutingAssembly();

        var infoAttr = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>();
        if (TryParseVersion(infoAttr?.InformationalVersion, out var infoVersion))
            return infoVersion;

        var asmVersion = asm.GetName().Version;
        if (asmVersion is not null)
            return NormalizeVersion(asmVersion);

        return new Version(1, 0, 0);
    }

    public static AppReleaseInfo ParseReleaseJson(string releaseJson)
    {
        if (string.IsNullOrWhiteSpace(releaseJson))
            throw new InvalidOperationException("Пустой ответ от GitHub API.");

        using var doc = JsonDocument.Parse(releaseJson);
        var root = doc.RootElement;

        string tagName = root.TryGetProperty("tag_name", out var tagProp) && tagProp.ValueKind == JsonValueKind.String
            ? tagProp.GetString()?.Trim() ?? string.Empty
            : string.Empty;

        if (string.IsNullOrWhiteSpace(tagName))
            throw new InvalidOperationException("В ответе GitHub API отсутствует tag_name.");

        var version = ParseVersion(tagName);

        string releaseNotes = root.TryGetProperty("body", out var bodyProp) && bodyProp.ValueKind == JsonValueKind.String
            ? bodyProp.GetString() ?? string.Empty
            : string.Empty;

        string htmlUrl = root.TryGetProperty("html_url", out var htmlProp) && htmlProp.ValueKind == JsonValueKind.String
            ? htmlProp.GetString()?.Trim() ?? string.Empty
            : string.Empty;
        if (!htmlUrl.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase))
            htmlUrl = ReleasesPageUrl;

        if (!root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
            throw new InvalidOperationException($"В релизе {tagName} отсутствует список файлов (assets).");

        string? selectedName = null;
        string? selectedUrl = null;
        long selectedSize = 0;

        string? fallbackName = null;
        string? fallbackUrl = null;
        long fallbackSize = 0;

        string? checksumsUrl = null;

        foreach (var asset in assets.EnumerateArray())
        {
            string? name = asset.TryGetProperty("name", out var nameProp) && nameProp.ValueKind == JsonValueKind.String
                ? nameProp.GetString()?.Trim()
                : null;
            if (string.IsNullOrWhiteSpace(name))
                continue;

            string? url = asset.TryGetProperty("browser_download_url", out var urlProp) && urlProp.ValueKind == JsonValueKind.String
                ? urlProp.GetString()?.Trim()
                : null;

            long size = asset.TryGetProperty("size", out var sizeProp) && sizeProp.TryGetInt64(out long s) ? s : 0;

            if (checksumsUrl is null
                && (name.Equals("checksums.txt", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("sha256.txt", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("sha256sums.txt", StringComparison.OrdinalIgnoreCase)))
            {
                if (!string.IsNullOrWhiteSpace(url) && url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    checksumsUrl = url;
                continue;
            }

            if (name.StartsWith("Relay-", StringComparison.OrdinalIgnoreCase)
                && name.EndsWith("-win-x64.zip", StringComparison.OrdinalIgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(url) || !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"Небезопасный или пустой URL загрузки для {name}.");

                selectedName = name;
                selectedUrl = url;
                selectedSize = size;
            }
            else if (fallbackUrl is null
                     && name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
                     && name.Contains("Relay", StringComparison.OrdinalIgnoreCase)
                     && name.Contains("win-x64", StringComparison.OrdinalIgnoreCase)
                     && !string.IsNullOrWhiteSpace(url)
                     && url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                fallbackName = name;
                fallbackUrl = url;
                fallbackSize = size;
            }
        }

        if (selectedUrl is null || selectedName is null)
        {
            if (fallbackUrl is not null && fallbackName is not null)
            {
                selectedName = fallbackName;
                selectedUrl = fallbackUrl;
                selectedSize = fallbackSize;
            }
            else
            {
                throw new InvalidOperationException($"В релизе {tagName} не найден архив Relay для Windows (win-x64).");
            }
        }

        return new AppReleaseInfo(
            TagName: tagName,
            Version: version,
            ReleaseNotes: releaseNotes,
            HtmlUrl: htmlUrl,
            AssetName: selectedName,
            DownloadUrl: selectedUrl,
            SizeBytes: selectedSize,
            ChecksumsUrl: checksumsUrl);
    }

    public static string? ParseExpectedSha256(string checksumsContent, string assetName)
    {
        if (string.IsNullOrWhiteSpace(checksumsContent) || string.IsNullOrWhiteSpace(assetName))
            return null;

        var lines = checksumsContent
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        string targetFileName = Path.GetFileName(assetName);

        foreach (var line in lines)
        {
            if (line.StartsWith('#'))
                continue;

            int sepIdx = line.IndexOfAny([' ', '\t']);
            if (sepIdx < 0)
            {
                if (lines.Length == 1 && IsValidSha256Hex(line))
                    return line.ToLowerInvariant();
                continue;
            }

            string hashPart = line[..sepIdx].Trim();
            string filePart = line[(sepIdx + 1)..].Trim();
            if (filePart.StartsWith('*'))
                filePart = filePart[1..].Trim();

            if (!IsValidSha256Hex(hashPart))
                continue;

            string entryFileName = Path.GetFileName(filePart);
            if (entryFileName.Equals(targetFileName, StringComparison.OrdinalIgnoreCase))
                return hashPart.ToLowerInvariant();
        }

        return null;
    }

    private static bool IsValidSha256Hex(string value)
    {
        if (value.Length != 64)
            return false;

        foreach (char c in value)
        {
            bool isHex = (c >= '0' && c <= '9')
                         || (c >= 'a' && c <= 'f')
                         || (c >= 'A' && c <= 'F');
            if (!isHex)
                return false;
        }
        return true;
    }

    public static string ComputeSha256Hex(string filePath)
    {
        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        byte[] hash = SHA256.HashData(fs);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static void ExtractRelayExeFromZip(string zipPath, string destinationExePath)
    {
        if (string.IsNullOrWhiteSpace(zipPath) || !File.Exists(zipPath))
            throw new FileNotFoundException("Архив обновления не найден.", zipPath);

        string fullDest = Path.GetFullPath(destinationExePath);
        string? destDir = Path.GetDirectoryName(fullDest);
        if (!string.IsNullOrWhiteSpace(destDir))
            Directory.CreateDirectory(destDir);

        using var archive = ZipFile.OpenRead(zipPath);
        var entry = archive.Entries.FirstOrDefault(e =>
            string.Equals(e.Name, "Relay.exe", StringComparison.OrdinalIgnoreCase));

        if (entry is null)
            throw new InvalidOperationException("В скачанном архиве не найден файл Relay.exe.");

        entry.ExtractToFile(fullDest, overwrite: true);
    }

    public static string GetFirstReleaseNoteLine(string? releaseNotes, int maxLength = 120)
    {
        if (string.IsNullOrWhiteSpace(releaseNotes))
            return string.Empty;

        foreach (var rawLine in releaseNotes.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            string line = rawLine.Trim();
            if (line.Length == 0)
                continue;

            while (line.StartsWith('#'))
                line = line[1..].TrimStart();

            if (line.StartsWith("- ", StringComparison.Ordinal) || line.StartsWith("* ", StringComparison.Ordinal))
                line = line[2..].TrimStart();

            if (line.Length == 0)
                continue;

            if (line.Length > maxLength)
                return line[..(maxLength - 1)].TrimEnd() + "…";

            return line;
        }

        return string.Empty;
    }

    public static async Task<AppUpdateCheckResult> CheckForUpdateAsync(
        Version currentVersion,
        string? apiUrl = null,
        CancellationToken ct = default)
    {
        var normalizedCurrent = NormalizeVersion(currentVersion);
        string url = string.IsNullOrWhiteSpace(apiUrl) ? LatestReleaseApiUrl : apiUrl;

        using var http = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(20)
        };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"Relay-VPN-Client/{normalizedCurrent}");
        http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");

        using var response = await http.GetAsync(url, ct).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return new AppUpdateCheckResult(normalizedCurrent, null, false);
        }

        response.EnsureSuccessStatusCode();
        string json = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        var release = ParseReleaseJson(json);
        bool isAvailable = release.Version > normalizedCurrent;

        return new AppUpdateCheckResult(normalizedCurrent, release, isAvailable);
    }

    public static async Task<AppUpdateDownloadResult> DownloadAndStageUpdateAsync(
        AppReleaseInfo release,
        IProgress<AppUpdateProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(release);

        string stagingDir = Path.Combine(StagingRootDirectory, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stagingDir);

        string tempZip = Path.Combine(stagingDir, release.AssetName);
        string extractedExe = Path.Combine(stagingDir, "Relay.exe");

        try
        {
            using var http = new HttpClient
            {
                Timeout = TimeSpan.FromMinutes(10)
            };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("Relay-VPN-Client/1.0");
            http.DefaultRequestHeaders.Accept.ParseAdd("application/octet-stream");

            using (var dlResp = await http.GetAsync(release.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
            {
                dlResp.EnsureSuccessStatusCode();

                long? totalBytes = dlResp.Content.Headers.ContentLength
                                   ?? (release.SizeBytes > 0 ? release.SizeBytes : null);

                progress?.Report(new AppUpdateProgress("downloading", 0, totalBytes));

                await using var remoteStream = await dlResp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                await using var localStream = new FileStream(tempZip, FileMode.Create, FileAccess.Write, FileShare.None, 65536, useAsync: true);

                var buffer = new byte[65536];
                long totalRead = 0;
                long lastReportTick = Environment.TickCount64;

                int read;
                while ((read = await remoteStream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    await localStream.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    totalRead += read;

                    long nowTick = Environment.TickCount64;
                    if (nowTick - lastReportTick >= 100)
                    {
                        lastReportTick = nowTick;
                        progress?.Report(new AppUpdateProgress("downloading", totalRead, totalBytes));
                    }
                }

                progress?.Report(new AppUpdateProgress("downloading", totalRead, totalBytes ?? totalRead));
            }

            bool checksumVerified = false;
            if (!string.IsNullOrWhiteSpace(release.ChecksumsUrl))
            {
                progress?.Report(new AppUpdateProgress("verifying", 0, null));
                using var sumHttp = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
                sumHttp.DefaultRequestHeaders.UserAgent.ParseAdd("Relay-VPN-Client/1.0");
                string checksumsText = await sumHttp.GetStringAsync(release.ChecksumsUrl, ct).ConfigureAwait(false);
                string? expectedHash = ParseExpectedSha256(checksumsText, release.AssetName);
                if (!string.IsNullOrWhiteSpace(expectedHash))
                {
                    string actualHash = ComputeSha256Hex(tempZip);
                    if (!string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidDataException(
                            $"Контрольная сумма SHA-256 не совпадает (ожидалось {expectedHash[..12]}…, получено {actualHash[..12]}…).");
                    }
                    checksumVerified = true;
                }
            }

            progress?.Report(new AppUpdateProgress("extracting", 0, null));
            ExtractRelayExeFromZip(tempZip, extractedExe);
            TryDeleteFile(tempZip);

            return new AppUpdateDownloadResult(release, extractedExe, stagingDir, checksumVerified);
        }
        catch
        {
            TryDeleteDirectory(stagingDir);
            throw;
        }
    }

    public static bool IsSafeStagingDirectory(string? dirPath)
    {
        if (string.IsNullOrWhiteSpace(dirPath))
            return false;

        try
        {
            string root = Path.GetFullPath(StagingRootDirectory);
            if (!root.EndsWith(Path.DirectorySeparatorChar))
                root += Path.DirectorySeparatorChar;

            string candidate = Path.GetFullPath(dirPath);
            return candidate.StartsWith(root, StringComparison.OrdinalIgnoreCase)
                   && candidate.Length > root.Length;
        }
        catch
        {
            return false;
        }
    }

    public static void ReplaceTargetExecutable(string stagedExePath, string targetExePath)
    {
        if (string.IsNullOrWhiteSpace(stagedExePath) || !File.Exists(stagedExePath))
            throw new FileNotFoundException("Подготовленный файл обновления не найден.", stagedExePath);

        string fullTarget = Path.GetFullPath(targetExePath);
        string? targetDir = Path.GetDirectoryName(fullTarget);
        if (!string.IsNullOrWhiteSpace(targetDir))
            Directory.CreateDirectory(targetDir);

        string targetTemp = fullTarget + ".new";
        string targetBak = fullTarget + ".bak";

        try
        {
            File.Copy(stagedExePath, targetTemp, overwrite: true);

            Exception? lastError = null;
            for (int attempt = 0; attempt < 30; attempt++)
            {
                try
                {
                    if (File.Exists(fullTarget))
                    {
                        File.Replace(targetTemp, fullTarget, targetBak, ignoreMetadataErrors: true);
                    }
                    else
                    {
                        File.Move(targetTemp, fullTarget, overwrite: true);
                    }

                    TryDeleteFile(targetBak);
                    return;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    lastError = ex;
                    Thread.Sleep(500);
                }
            }

            throw new IOException($"Не удалось заменить {fullTarget} после нескольких попыток.", lastError);
        }
        catch
        {
            TryDeleteFile(targetTemp);
            throw;
        }
    }

    public static int RunApplyUpdateHelper(int oldPid, string targetExePath, string stagingDir)
    {
        try
        {
            if (oldPid > 0)
            {
                try
                {
                    using var oldProc = Process.GetProcessById(oldPid);
                    oldProc.WaitForExit(20000);
                }
                catch (ArgumentException)
                {
                    // Process already exited
                }
            }

            string? stagedExePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(stagedExePath) || !File.Exists(stagedExePath))
                throw new InvalidOperationException("Не удалось определить путь к файлу обновления.");

            ReplaceTargetExecutable(stagedExePath, targetExePath);

            var psi = new ProcessStartInfo
            {
                FileName = targetExePath,
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(targetExePath) ?? string.Empty
            };
            psi.ArgumentList.Add("--cleanup-update");
            psi.ArgumentList.Add(stagingDir);
            Process.Start(psi);

            return 0;
        }
        catch (Exception ex)
        {
            try
            {
                Directory.CreateDirectory(StagingRootDirectory);
                string logPath = Path.Combine(StagingRootDirectory, "update-error.log");
                File.AppendAllText(logPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {ex}\r\n");
            }
            catch
            {
                // Non-fatal
            }

            try
            {
                if (File.Exists(targetExePath))
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = targetExePath,
                        UseShellExecute = false,
                        WorkingDirectory = Path.GetDirectoryName(targetExePath) ?? string.Empty
                    });
                }
            }
            catch
            {
                // Non-fatal
            }

            return 1;
        }
    }

    public static async Task CleanupStagingDirectoryAsync(string? stagingDir, string? currentExePath = null)
    {
        await Task.Delay(1500).ConfigureAwait(false);

        if (!string.IsNullOrWhiteSpace(currentExePath))
        {
            TryDeleteFile(currentExePath + ".bak");
        }

        if (!IsSafeStagingDirectory(stagingDir))
            return;

        for (int attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                if (Directory.Exists(stagingDir))
                    Directory.Delete(stagingDir, recursive: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                await Task.Delay(500).ConfigureAwait(false);
            }
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // Non-fatal
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch
        {
            // Non-fatal
        }
    }
}
