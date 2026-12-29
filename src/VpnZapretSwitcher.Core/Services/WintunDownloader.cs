using System.IO.Compression;
using System.Runtime.InteropServices;

namespace VpnZapretSwitcher.Core.Services;

public static class WintunDownloader
{
    public const string WintunZipUrl = "https://www.wintun.net/builds/wintun-0.14.1.zip";

    public static string GetArchFolder(Architecture osArchitecture) => osArchitecture switch
    {
        Architecture.Arm64 => "arm64",
        Architecture.X86 => "x86",
        _ => "amd64"
    };

    public static void ExtractWintunFromZip(string zipPath, string targetDllPath, Architecture osArchitecture)
    {
        if (string.IsNullOrWhiteSpace(zipPath) || !File.Exists(zipPath))
            throw new FileNotFoundException("Архив wintun не найден.", zipPath);

        string arch = GetArchFolder(osArchitecture);
        string expectedSuffix = $"/{arch}/wintun.dll";

        string fullTarget = Path.GetFullPath(targetDllPath);
        string? targetDir = Path.GetDirectoryName(fullTarget);
        if (!string.IsNullOrWhiteSpace(targetDir))
        {
            Directory.CreateDirectory(targetDir);
        }

        string tempDll = fullTarget + ".new";
        try
        {
            using (var archive = ZipFile.OpenRead(zipPath))
            {
                var entry = archive.Entries.FirstOrDefault(e =>
                    e.FullName.Replace('\\', '/').EndsWith(expectedSuffix, StringComparison.OrdinalIgnoreCase));

                if (entry is null)
                    throw new InvalidOperationException($"В архиве wintun не найден файл для архитектуры {arch}.");

                entry.ExtractToFile(tempDll, overwrite: true);
            }

            File.Move(tempDll, fullTarget, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TryDeleteFile(tempDll);
            throw new IOException("Файл wintun.dll занят — сначала отключите VPN и повторите попытку.", ex);
        }
        catch
        {
            TryDeleteFile(tempDll);
            throw;
        }
    }

    public static async Task<string> DownloadAsync(
        string targetDllPath,
        IProgress<string>? progress = null,
        CancellationToken ct = default)
    {
        string fullTarget = Path.GetFullPath(targetDllPath);
        string targetDir = Path.GetDirectoryName(fullTarget)
                           ?? throw new InvalidOperationException($"Не удалось определить папку для {fullTarget}.");

        Directory.CreateDirectory(targetDir);
        string tempZip = Path.Combine(targetDir, $"wintun-{Guid.NewGuid():N}.zip.tmp");

        using var http = new HttpClient
        {
            Timeout = TimeSpan.FromMinutes(2)
        };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Relay-VPN-Client/1.0");

        try
        {
            progress?.Report("Скачивание wintun.dll...");
            using (var resp = await http.GetAsync(WintunZipUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
            {
                resp.EnsureSuccessStatusCode();
                await using var remote = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                await using var local = new FileStream(tempZip, FileMode.Create, FileAccess.Write, FileShare.None, 65536, useAsync: true);
                await remote.CopyToAsync(local, ct).ConfigureAwait(false);
            }

            progress?.Report("Распаковка wintun.dll...");
            ExtractWintunFromZip(tempZip, fullTarget, RuntimeInformation.OSArchitecture);
            return fullTarget;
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
