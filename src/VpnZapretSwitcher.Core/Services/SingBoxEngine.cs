using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using VpnZapretSwitcher.Core.Models;
using VpnZapretSwitcher.Core.Native;
using VpnZapretSwitcher.Core.Parsers;

namespace VpnZapretSwitcher.Core.Services;

public sealed partial class SingBoxEngine : IVpnEngine
{
    public const string TunInterfaceName = "relay_tun";

    private static readonly HttpClient StatsHttp = new()
    {
        Timeout = TimeSpan.FromSeconds(1)
    };

    private readonly object _lock = new();
    private Process? _process;
    private JobObject? _jobObject;
    private bool _intentionalStop;
    private bool _disposed;
    private int _clashApiPort;
    private string? _activeEndpoint;

    public string EngineName => "sing-box";

    public event Action<int, string>? UnexpectedExit;

    public static string RuntimeDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "VpnZapretSwitcher", "singbox");

    public static string RuntimeConfigPath => Path.Combine(RuntimeDirectory, "config.json");

    public bool Supports(VpnProtocol protocol) =>
        protocol is VpnProtocol.Vless
            or VpnProtocol.Hysteria2
            or VpnProtocol.Shadowsocks
            or VpnProtocol.Trojan
            or VpnProtocol.SingBoxJson;

    public bool IsRunning
    {
        get
        {
            lock (_lock)
            {
                try
                {
                    return _process is not null && !_process.HasExited;
                }
                catch
                {
                    return false;
                }
            }
        }
    }

    public static (int Major, int Minor) ParseSingBoxVersion(string versionOutput)
    {
        if (string.IsNullOrWhiteSpace(versionOutput))
            return (1, 12);

        var match = VersionRegex().Match(versionOutput);
        if (match.Success
            && int.TryParse(match.Groups[1].Value, out int major)
            && int.TryParse(match.Groups[2].Value, out int minor))
        {
            return (major, minor);
        }

        return (1, 12);
    }

    public static bool HasAnySingBoxProcessRunning()
    {
        var procs = Process.GetProcessesByName("sing-box");
        bool anyAlive = false;
        foreach (var p in procs)
        {
            try
            {
                if (!p.HasExited) anyAlive = true;
            }
            catch
            {
                anyAlive = true;
            }
            finally
            {
                p.Dispose();
            }
        }
        return anyAlive;
    }

    public static async Task KillOrphanSingBoxProcessesAsync(CancellationToken ct = default)
    {
        var procs = Process.GetProcessesByName("sing-box");
        foreach (var p in procs)
        {
            try
            {
                if (!p.HasExited)
                {
                    p.Kill(entireProcessTree: true);
                    using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    cts.CancelAfter(TimeSpan.FromMilliseconds(2500));
                    await p.WaitForExitAsync(cts.Token).ConfigureAwait(false);
                }
            }
            catch
            {
                // Already exited or access denied
            }
            finally
            {
                p.Dispose();
            }
        }
    }

    public async Task StartAsync(
        AppSettings settings,
        AwgProfile profile,
        Action<string>? onInfo = null,
        CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        string singBoxExe = ResolveSingBoxExePath(settings.SingBoxExePath);
        Directory.CreateDirectory(RuntimeDirectory);
        await EnsureWintunDllAvailableAsync(singBoxExe, onInfo, ct).ConfigureAwait(false);

        var (major, minor) = await DetectVersionAsync(singBoxExe, ct).ConfigureAwait(false);
        onInfo?.Invoke($"Бэкенд VPN: sing-box {major}.{minor} ({profile.ProtocolDisplayName})");

        int clashPort = FindFreeLoopbackPort();
        string configJson = ProxyUriParser.BuildSingBoxConfig(profile, major, minor, clashPort, TunInterfaceName);
        await File.WriteAllTextAsync(RuntimeConfigPath, configJson, new UTF8Encoding(false), ct).ConfigureAwait(false);

        string? endpoint = ProxyUriParser.ExtractEndpointDisplay(profile);

        var startedTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var recentOutput = new StringBuilder();
        object outputLock = new();

        void CaptureOutput(string? line)
        {
            if (string.IsNullOrWhiteSpace(line)) return;
            lock (outputLock)
            {
                if (recentOutput.Length < 4000)
                    recentOutput.AppendLine(line);
            }

            if (line.Contains("sing-box started", StringComparison.OrdinalIgnoreCase))
            {
                startedTcs.TrySetResult(true);
            }
        }

        var job = new JobObject();
        Process? proc = null;

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = singBoxExe,
                Arguments = $"run -c \"{RuntimeConfigPath}\"",
                WorkingDirectory = RuntimeDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };

            proc = new Process
            {
                StartInfo = psi,
                EnableRaisingEvents = true
            };

            proc.OutputDataReceived += (_, e) => CaptureOutput(e.Data);
            proc.ErrorDataReceived += (_, e) => CaptureOutput(e.Data);

            lock (_lock)
            {
                _intentionalStop = false;
                _clashApiPort = clashPort;
                _activeEndpoint = endpoint;
            }

            if (!proc.Start())
                throw new InvalidOperationException("Не удалось запустить sing-box.exe.");

            job.AssignProcess(proc);
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();

            proc.Exited += (_, _) =>
            {
                startedTcs.TrySetResult(false);
                OnProcessExited(proc, recentOutput, outputLock);
            };

            lock (_lock)
            {
                _jobObject = job;
                _process = proc;
            }

            // Wait for "sing-box started" up to 4s, or at least 600ms of stable execution
            var earlyCheck = Task.Delay(600, ct);
            var maxWait = Task.Delay(4000, ct);
            var first = await Task.WhenAny(startedTcs.Task, earlyCheck).ConfigureAwait(false);
            if (first == earlyCheck && !proc.HasExited)
            {
                // Still running cleanly; give a bit more time if started line hasn't appeared yet
                await Task.WhenAny(startedTcs.Task, maxWait).ConfigureAwait(false);
            }

            bool exitedEarly;
            int exitCode = 0;
            lock (_lock)
            {
                exitedEarly = proc.HasExited;
                if (exitedEarly) exitCode = proc.ExitCode;
            }

            if (exitedEarly)
            {
                await Task.Delay(100, CancellationToken.None).ConfigureAwait(false);
                string diag;
                lock (outputLock)
                {
                    diag = SanitizeDiagnostics(recentOutput.ToString());
                }

                await StopAsync(settings, CancellationToken.None).ConfigureAwait(false);
                throw new InvalidOperationException(
                    $"sing-box.exe завершился сразу после запуска (код {exitCode}). {(diag.Length > 0 ? diag : "Проверьте профиль и наличие wintun.dll.")}");
            }

            if (!string.IsNullOrWhiteSpace(endpoint))
            {
                onInfo?.Invoke($"Сервер {profile.ProtocolDisplayName}: {endpoint}");
            }
        }
        catch
        {
            lock (_lock)
            {
                if (_process == proc) _process = null;
                if (_jobObject == job) _jobObject = null;
                _clashApiPort = 0;
                _activeEndpoint = null;
            }
            try
            {
                if (proc is not null && !proc.HasExited)
                    proc.Kill(entireProcessTree: true);
            }
            catch { }
            proc?.Dispose();
            job.Dispose();
            TryDeleteConfig();
            throw;
        }
    }

    public async Task StopAsync(AppSettings settings, CancellationToken ct = default)
    {
        Process? proc;
        JobObject? job;

        lock (_lock)
        {
            _intentionalStop = true;
            proc = _process;
            job = _jobObject;
            _process = null;
            _jobObject = null;
            _clashApiPort = 0;
            _activeEndpoint = null;
        }

        if (proc is not null)
        {
            try
            {
                if (!proc.HasExited)
                {
                    proc.Kill(entireProcessTree: true);
                    using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    cts.CancelAfter(TimeSpan.FromSeconds(3));
                    await proc.WaitForExitAsync(cts.Token).ConfigureAwait(false);
                }
            }
            catch
            {
                // JobObject disposal below enforces termination
            }
            finally
            {
                proc.Dispose();
            }
        }

        job?.Dispose();
        TryDeleteConfig();

        var ifaceWait = Stopwatch.StartNew();
        while (ifaceWait.Elapsed < TimeSpan.FromSeconds(2))
        {
            if (!IsTunInterfacePresent())
                break;
            try
            {
                await Task.Delay(150, ct).ConfigureAwait(false);
            }
            catch
            {
                break;
            }
        }
    }

    public async Task<TunnelStats> QueryStatsAsync(AppSettings settings, CancellationToken ct = default)
    {
        int port;
        string? endpoint;
        bool isUp;

        lock (_lock)
        {
            isUp = _process is not null && !_process.HasExited;
            port = _clashApiPort;
            endpoint = _activeEndpoint;
        }

        var result = new TunnelStats
        {
            IsUp = isUp,
            Endpoint = endpoint
        };

        if (!isUp || port <= 0)
            return result;

        try
        {
            using var resp = await StatsHttp.GetAsync($"http://127.0.0.1:{port}/connections", ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return result;

            await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
            var root = doc.RootElement;

            if (root.TryGetProperty("downloadTotal", out var dl) && dl.TryGetInt64(out long rx))
                result.RxBytes = rx;
            if (root.TryGetProperty("uploadTotal", out var ul) && ul.TryGetInt64(out long tx))
                result.TxBytes = tx;
        }
        catch
        {
            // Clash API stats are best-effort
        }

        return result;
    }

    private static string ResolveSingBoxExePath(string? configuredPath)
    {
        if (!string.IsNullOrWhiteSpace(configuredPath) && File.Exists(configuredPath))
            return configuredPath.Trim();

        string? found = SettingsStore.FindDefaultSingBoxPath();
        if (found is not null)
            return found;

        throw new FileNotFoundException(
            "Не найден sing-box.exe. Скачайте sing-box для Windows (SagerNet/sing-box) и укажите путь к sing-box.exe во вкладке «Конфиги».");
    }

    private static async Task EnsureWintunDllAvailableAsync(string singBoxExePath, Action<string>? onInfo, CancellationToken ct)
    {
        string? singBoxDir = Path.GetDirectoryName(singBoxExePath);
        if (!string.IsNullOrWhiteSpace(singBoxDir) && File.Exists(Path.Combine(singBoxDir, "wintun.dll")))
            return;

        string target = Path.Combine(RuntimeDirectory, "wintun.dll");
        if (File.Exists(target))
            return;

        string[] candidates =
        [
            Path.Combine(AppContext.BaseDirectory, "wintun.dll"),
            @"C:\Program Files\AmneziaVPN\wintun.dll",
            @"C:\Program Files\AmneziaWG\wintun.dll",
            @"C:\Program Files\WireGuard\wintun.dll"
        ];

        string? source = candidates.FirstOrDefault(File.Exists);
        if (source is not null)
        {
            File.Copy(source, target, overwrite: true);
            onInfo?.Invoke($"Скопирован wintun.dll из {source}");
            return;
        }

        onInfo?.Invoke("wintun.dll не найден — скачиваю автоматически...");
        await WintunDownloader.DownloadAsync(target, ct: ct).ConfigureAwait(false);
        onInfo?.Invoke($"Скачан wintun.dll: {target}");
    }

    private static async Task<(int Major, int Minor)> DetectVersionAsync(string singBoxExe, CancellationToken ct)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = singBoxExe,
                Arguments = "version",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            using var proc = Process.Start(psi);
            if (proc is null) return (1, 12);

            var stdoutTask = proc.StandardOutput.ReadToEndAsync(ct);
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(3));
            await proc.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            string output = await stdoutTask.ConfigureAwait(false);
            return ParseSingBoxVersion(output);
        }
        catch
        {
            return (1, 12);
        }
    }

    private static int FindFreeLoopbackPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static bool IsTunInterfacePresent()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Any(ni => ni.Name.Equals(TunInterfaceName, StringComparison.OrdinalIgnoreCase)
                           && ni.OperationalStatus == OperationalStatus.Up);
        }
        catch
        {
            return false;
        }
    }

    private static string SanitizeDiagnostics(string raw)
    {
        var lines = raw.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return string.Join(" | ", lines.TakeLast(5));
    }

    private static void TryDeleteConfig()
    {
        try
        {
            if (File.Exists(RuntimeConfigPath))
                File.Delete(RuntimeConfigPath);
        }
        catch
        {
            // Non-fatal
        }
    }

    private void OnProcessExited(Process proc, StringBuilder recentOutput, object outputLock)
    {
        bool shouldNotify;
        int code = -1;
        lock (_lock)
        {
            shouldNotify = !_intentionalStop && _process == proc;
            if (shouldNotify)
            {
                try { code = proc.ExitCode; } catch { }
                _process = null;
                _jobObject?.Dispose();
                _jobObject = null;
                _clashApiPort = 0;
                _activeEndpoint = null;
            }
        }

        if (shouldNotify)
        {
            TryDeleteConfig();
            string diag;
            lock (outputLock)
            {
                diag = SanitizeDiagnostics(recentOutput.ToString());
            }
            UnexpectedExit?.Invoke(code, $"sing-box.exe: {diag}".Trim());
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        Process? proc;
        JobObject? job;
        lock (_lock)
        {
            _intentionalStop = true;
            proc = _process;
            job = _jobObject;
            _process = null;
            _jobObject = null;
            _clashApiPort = 0;
            _activeEndpoint = null;
        }

        try
        {
            if (proc is not null && !proc.HasExited)
                proc.Kill(entireProcessTree: true);
        }
        catch { }
        proc?.Dispose();
        job?.Dispose();
        TryDeleteConfig();
    }

    [GeneratedRegex(@"sing-box\s+version\s+(\d+)\.(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex VersionRegex();
}
