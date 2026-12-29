using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace VpnZapretSwitcher.Core.Services;

public sealed record SingBoxDownloadProgress(string Stage, long BytesDownloaded, long? TotalBytes);

public sealed record SingBoxDownloadResult(string TagName, string ExePath);

public sealed record SingBoxReleaseAsset(string TagName, string AssetName, string DownloadUrl, long SizeBytes);

public static class SingBoxDownloader
{
    public const string LatestReleaseApiUrl = "https://api.github.com/repos/SagerNet/sing-box/releases/latest";

    public static string DefaultInstallPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "sing-box", "sing-box.exe");

    public static SingBoxReleaseAsset SelectReleaseAsset(string releaseJson, Architecture osArchitecture)
    {
        if (string.IsNullOrWhiteSpace(releaseJson))
            throw new InvalidOperationException("Пустой ответ от GitHub API.");

        using var doc = JsonDocument.Parse(releaseJson);
        var root = doc.RootElement;

        string tagName = root.TryGetProperty("tag_name", out var tagProp) && tagProp.ValueKind == JsonValueKind.String
            ? tagProp.GetString() ?? "latest"
            : "latest";

        if (!root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
            throw new InvalidOperationException($"В релизе sing-box {tagName} отсутствует список файлов (assets).");

        string archSuffix = osArchitecture switch
        {
            Architecture.Arm64 => "arm64",
            Architecture.X86 => "386",
            _ => "amd64"
        };

        string expectedEnding = $"-windows-{archSuffix}.zip";

        foreach (var asset in assets.EnumerateArray())
        {
            string? name = asset.TryGetProperty("name", out var nameProp) && nameProp.ValueKind == JsonValueKind.String
                ? nameProp.GetString()
                : null;
            if (string.IsNullOrWhiteSpace(name))
                continue;

            if (!name.StartsWith("sing-box-", StringComparison.OrdinalIgnoreCase)
                || !name.EndsWith(expectedEnding, StringComparison.OrdinalIgnoreCase)
                || name.Contains("legacy", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string? url = asset.TryGetProperty("browser_download_url", out var urlProp) && urlProp.ValueKind == JsonValueKind.String
                ? urlProp.GetString()
                : null;

            if (string.IsNullOrWhiteSpace(url) || !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"Небезопасный или пустой URL загрузки для {name}.");

            long size = asset.TryGetProperty("size", out var sizeProp) && sizeProp.TryGetInt64(out long s) ? s : 0;
            return new SingBoxReleaseAsset(tagName, name, url, size);
        }

        throw new InvalidOperationException($"В релизе sing-box {tagName} не найден архив для Windows ({archSuffix}).");
    }

    public static void ExtractSingBoxFromZip(string zipPath, string targetExePath)
    {
        if (string.IsNullOrWhiteSpace(zipPath) || !File.Exists(zipPath))
            throw new FileNotFoundException("Архив sing-box не найден.", zipPath);

        string fullTarget = Path.GetFullPath(targetExePath);
        string? targetDir = Path.GetDirectoryName(fullTarget);
        if (!string.IsNullOrWhiteSpace(targetDir))
        {
            Directory.CreateDirectory(targetDir);
        }

        string tempExe = fullTarget + ".new";
        try
        {
            using (var archive = ZipFile.OpenRead(zipPath))
            {
                var entry = archive.Entries.FirstOrDefault(e =>
                    string.Equals(e.Name, "sing-box.exe", StringComparison.OrdinalIgnoreCase));

                if (entry is null)
                    throw new InvalidOperationException("В скачанном архиве не найден файл sing-box.exe.");

                entry.ExtractToFile(tempExe, overwrite: true);
            }

            File.Move(tempExe, fullTarget, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TryDeleteFile(tempExe);
            throw new IOException("Файл sing-box.exe занят — сначала отключите VPN и повторите попытку.", ex);
        }
        catch
        {
            TryDeleteFile(tempExe);
            throw;
        }
    }

    public static async Task<SingBoxDownloadResult> DownloadLatestAsync(
        string? targetExePath = null,
        IProgress<SingBoxDownloadProgress>? progress = null,
        CancellationToken ct = default)
    {
        string destExe = string.IsNullOrWhiteSpace(targetExePath)
            ? DefaultInstallPath
            : Path.GetFullPath(targetExePath.Trim());

        string destDir = Path.GetDirectoryName(destExe)
                         ?? throw new InvalidOperationException($"Не удалось определить папку для {destExe}.");

        using var http = new HttpClient
        {
            Timeout = TimeSpan.FromMinutes(5)
        };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Relay-VPN-Client/1.0");
        http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");

        progress?.Report(new SingBoxDownloadProgress("Поиск релиза...", 0, null));

        string releaseJson;
        using (var apiResp = await http.GetAsync(LatestReleaseApiUrl, ct).ConfigureAwait(false))
        {
            apiResp.EnsureSuccessStatusCode();
            releaseJson = await apiResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        }

        var asset = SelectReleaseAsset(releaseJson, RuntimeInformation.OSArchitecture);

        Directory.CreateDirectory(destDir);
        string tempZip = Path.Combine(destDir, $"sing-box-{Guid.NewGuid():N}.zip.tmp");

        try
        {
            using var dlResp = await http.GetAsync(asset.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            dlResp.EnsureSuccessStatusCode();

            long? totalBytes = dlResp.Content.Headers.ContentLength
                               ?? (asset.SizeBytes > 0 ? asset.SizeBytes : null);

            string stage = $"Скачивание {asset.TagName}";
            progress?.Report(new SingBoxDownloadProgress(stage, 0, totalBytes));

            await using (var remoteStream = await dlResp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var localStream = new FileStream(tempZip, FileMode.Create, FileAccess.Write, FileShare.None, 65536, useAsync: true))
            {
                var buffer = new byte[65536];
                long totalRead = 0;
                var lastReportTick = Environment.TickCount64;

                int read;
                while ((read = await remoteStream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    await localStream.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    totalRead += read;

                    long nowTick = Environment.TickCount64;
                    if (nowTick - lastReportTick >= 100)
                    {
                        lastReportTick = nowTick;
                        progress?.Report(new SingBoxDownloadProgress(stage, totalRead, totalBytes));
                    }
                }

                progress?.Report(new SingBoxDownloadProgress("Распаковка...", totalRead, totalBytes ?? totalRead));
            }

            ExtractSingBoxFromZip(tempZip, destExe);

            // Best-effort: fetch wintun.dll next to sing-box.exe if not present anywhere on the machine
            string siblingWintun = Path.Combine(destDir, "wintun.dll");
            bool hasWintun = File.Exists(siblingWintun)
                             || File.Exists(Path.Combine(AppContext.BaseDirectory, "wintun.dll"))
                             || File.Exists(@"C:\Program Files\AmneziaVPN\wintun.dll")
                             || File.Exists(@"C:\Program Files\AmneziaWG\wintun.dll")
                             || File.Exists(@"C:\Program Files\WireGuard\wintun.dll");

            if (!hasWintun)
            {
                try
                {
                    progress?.Report(new SingBoxDownloadProgress("Скачивание wintun.dll...", 0, null));
                    await WintunDownloader.DownloadAsync(siblingWintun, ct: ct).ConfigureAwait(false);
                }
                catch
                {
                    // Non-fatal: SingBoxEngine will retry downloading wintun.dll on first launch
                }
            }

            return new SingBoxDownloadResult(asset.TagName, destExe);
        }
        finally
        {
            TryDeleteFile(tempZip);
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // Non-fatal
        }
    }
}
