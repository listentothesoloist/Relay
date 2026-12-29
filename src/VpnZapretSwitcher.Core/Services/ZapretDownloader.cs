using System.IO.Compression;
using System.Text.Json;

namespace VpnZapretSwitcher.Core.Services;

public sealed record ZapretDownloadProgress(string Stage, long BytesDownloaded, long? TotalBytes);

public sealed record ZapretReleaseAsset(string TagName, string AssetName, string DownloadUrl, long SizeBytes);

public sealed record ZapretDownloadResult(string TagName, string DirectoryPath);

public static class ZapretDownloader
{
    public const string LatestReleaseApiUrl = "https://api.github.com/repos/Flowseal/zapret-discord-youtube/releases/latest";

    private static readonly HashSet<string> PreservedUserLists = new(StringComparer.OrdinalIgnoreCase)
    {
        "lists/list-general-user.txt",
        "lists/list-exclude-user.txt",
        "lists/ipset-exclude-user.txt"
    };

    public static string DefaultInstallDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Relay", "zapret");

    public static ZapretReleaseAsset SelectReleaseAsset(string releaseJson)
    {
        if (string.IsNullOrWhiteSpace(releaseJson))
            throw new InvalidOperationException("Пустой ответ от GitHub API.");

        using var doc = JsonDocument.Parse(releaseJson);
        var root = doc.RootElement;

        string tagName = root.TryGetProperty("tag_name", out var tagProp) && tagProp.ValueKind == JsonValueKind.String
            ? tagProp.GetString() ?? "latest"
            : "latest";

        if (!root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
            throw new InvalidOperationException($"В релизе Zapret {tagName} отсутствует список файлов (assets).");

        ZapretReleaseAsset? fallback = null;

        foreach (var asset in assets.EnumerateArray())
        {
            string? name = asset.TryGetProperty("name", out var nameProp) && nameProp.ValueKind == JsonValueKind.String
                ? nameProp.GetString()
                : null;
            if (string.IsNullOrWhiteSpace(name) || !name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                continue;

            string? url = asset.TryGetProperty("browser_download_url", out var urlProp) && urlProp.ValueKind == JsonValueKind.String
                ? urlProp.GetString()
                : null;
            if (string.IsNullOrWhiteSpace(url) || !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"Небезопасный или пустой URL загрузки для {name}.");

            long size = asset.TryGetProperty("size", out var sizeProp) && sizeProp.TryGetInt64(out long s) ? s : 0;
            var candidate = new ZapretReleaseAsset(tagName, name, url, size);

            if (name.Contains("zapret", StringComparison.OrdinalIgnoreCase))
                return candidate;

            fallback ??= candidate;
        }

        if (fallback is not null)
            return fallback;

        throw new InvalidOperationException($"В релизе Zapret {tagName} не найден .zip архив.");
    }

    public static void ExtractZapretFromZip(string zipPath, string targetDirectory)
    {
        if (string.IsNullOrWhiteSpace(zipPath) || !File.Exists(zipPath))
            throw new FileNotFoundException("Архив Zapret не найден.", zipPath);

        string fullTarget = Path.GetFullPath(targetDirectory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string fullTargetPrefix = fullTarget + Path.DirectorySeparatorChar;
        Directory.CreateDirectory(fullTarget);

        try
        {
            using var archive = ZipFile.OpenRead(zipPath);

            // Determine if all file entries share a single common root folder
            string? commonPrefix = FindCommonRootPrefix(archive);

            foreach (var entry in archive.Entries)
            {
                if (string.IsNullOrEmpty(entry.Name))
                    continue; // Directory entry

                string normalized = entry.FullName.Replace('\\', '/');
                if (commonPrefix is not null && normalized.StartsWith(commonPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    normalized = normalized[commonPrefix.Length..];
                }

                normalized = normalized.TrimStart('/');
                if (string.IsNullOrWhiteSpace(normalized))
                    continue;

                string destPath = Path.GetFullPath(Path.Combine(fullTarget, normalized.Replace('/', Path.DirectorySeparatorChar)));
                if (!destPath.StartsWith(fullTargetPrefix, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"Обнаружен небезопасный путь в архиве: {entry.FullName}");

                if (PreservedUserLists.Contains(normalized) && File.Exists(destPath))
                    continue;

                string? destDir = Path.GetDirectoryName(destPath);
                if (!string.IsNullOrWhiteSpace(destDir))
                {
                    Directory.CreateDirectory(destDir);
                }

                entry.ExtractToFile(destPath, overwrite: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new IOException("Файлы Zapret заняты — сначала отключите Zapret и повторите попытку.", ex);
        }
    }

    public static async Task<ZapretDownloadResult> DownloadLatestAsync(
        string? targetDirectory = null,
        IProgress<ZapretDownloadProgress>? progress = null,
        CancellationToken ct = default)
    {
        string destDir = string.IsNullOrWhiteSpace(targetDirectory)
            ? DefaultInstallDirectory
            : Path.GetFullPath(targetDirectory.Trim());

        using var http = new HttpClient
        {
            Timeout = TimeSpan.FromMinutes(5)
        };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Relay-VPN-Client/1.0");
        http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");

        progress?.Report(new ZapretDownloadProgress("Поиск релиза...", 0, null));

        string releaseJson;
        using (var apiResp = await http.GetAsync(LatestReleaseApiUrl, ct).ConfigureAwait(false))
        {
            apiResp.EnsureSuccessStatusCode();
            releaseJson = await apiResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        }

        var asset = SelectReleaseAsset(releaseJson);

        Directory.CreateDirectory(destDir);
        string tempZip = Path.Combine(destDir, $"zapret-{Guid.NewGuid():N}.zip.tmp");

        try
        {
            using var dlResp = await http.GetAsync(asset.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            dlResp.EnsureSuccessStatusCode();

            long? totalBytes = dlResp.Content.Headers.ContentLength
                               ?? (asset.SizeBytes > 0 ? asset.SizeBytes : null);

            string stage = $"Скачивание {asset.TagName}";
            progress?.Report(new ZapretDownloadProgress(stage, 0, totalBytes));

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
                        progress?.Report(new ZapretDownloadProgress(stage, totalRead, totalBytes));
                    }
                }

                progress?.Report(new ZapretDownloadProgress("Распаковка...", totalRead, totalBytes ?? totalRead));
            }

            ExtractZapretFromZip(tempZip, destDir);
            return new ZapretDownloadResult(asset.TagName, destDir);
        }
        finally
        {
            TryDeleteFile(tempZip);
        }
    }

    private static string? FindCommonRootPrefix(ZipArchive archive)
    {
        string? root = null;
        foreach (var entry in archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name))
                continue;

            string normalized = entry.FullName.Replace('\\', '/').TrimStart('/');
            int slash = normalized.IndexOf('/');
            if (slash <= 0)
                return null;

            string firstSegment = normalized[..(slash + 1)];
            if (root is null)
            {
                root = firstSegment;
            }
            else if (!root.Equals(firstSegment, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
        }
        return root;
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
