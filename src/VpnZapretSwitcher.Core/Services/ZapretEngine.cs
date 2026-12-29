using System.Diagnostics;
using System.Text;
using VpnZapretSwitcher.Core.Native;
using VpnZapretSwitcher.Core.Parsers;

namespace VpnZapretSwitcher.Core.Services;

public sealed class ZapretEngine : IDisposable
{
    public static readonly string[] ZapretProcessNames = ["winws", "winws2"];
    public static readonly string[] WinDivertServices = ["WinDivert", "WinDivert14"];

    private readonly object _lock = new();
    private Process? _process;
    private JobObject? _jobObject;
    private bool _intentionalStop;
    private bool _disposed;

    public event Action<int, string>? UnexpectedExit;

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

    public static bool HasAnyZapretProcessRunning()
    {
        foreach (var name in ZapretProcessNames)
        {
            var procs = Process.GetProcessesByName(name);
            bool anyAlive = false;
            foreach (var p in procs)
            {
                try
                {
                    if (!p.HasExited) anyAlive = true;
                }
                catch
                {
                    // Treat inaccessible running process as alive to avoid wedging WinDivert
                    anyAlive = true;
                }
                finally
                {
                    p.Dispose();
                }
            }
            if (anyAlive) return true;
        }
        return false;
    }

    public static List<string> GetRunningZapretProcessNames()
    {
        var found = new List<string>();
        foreach (var name in ZapretProcessNames)
        {
            var procs = Process.GetProcessesByName(name);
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
            if (anyAlive) found.Add(name + ".exe");
        }
        return found;
    }

    public async Task StartAsync(
        string zapretDirectory,
        string arguments,
        Action<string> onOutput,
        CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        string? winwsPath = ZapretBatParser.ResolveWinwsPath(zapretDirectory);
        if (string.IsNullOrWhiteSpace(winwsPath) || !File.Exists(winwsPath))
            throw new FileNotFoundException($"Не найден winws.exe / winws2.exe в папке Zapret: {zapretDirectory}");

        if (string.IsNullOrWhiteSpace(arguments))
            throw new InvalidOperationException("Не заданы аргументы запуска для Zapret (winws.exe / winws2.exe).");

        EnsureUserListsExist(zapretDirectory);

        // Ensure clean state before starting winws.exe / winws2.exe
        await StopAsync(ct).ConfigureAwait(false);
        await KillOrphanWinwsProcessesAsync(ct).ConfigureAwait(false);
        await StopWinDivertDriversAsync(ct).ConfigureAwait(false);

        string exeFileName = Path.GetFileName(winwsPath);
        string workingDir = Path.GetDirectoryName(winwsPath) ?? Path.GetFullPath(zapretDirectory);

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
            onOutput(line);
        }

        var job = new JobObject();
        Process? proc = null;

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = winwsPath,
                Arguments = arguments,
                WorkingDirectory = workingDir,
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
            }

            if (!proc.Start())
                throw new InvalidOperationException($"Не удалось запустить процесс {exeFileName}.");

            job.AssignProcess(proc);
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();

            proc.Exited += (_, _) => OnProcessExited(proc, exeFileName, recentOutput, outputLock);

            lock (_lock)
            {
                _jobObject = job;
                _process = proc;
            }

            // Wait briefly to catch immediate argument/driver startup errors
            await Task.Delay(450, ct).ConfigureAwait(false);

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
                    diag = recentOutput.ToString().Trim();
                }

                await StopAsync(CancellationToken.None).ConfigureAwait(false);
                throw new InvalidOperationException(
                    $"{exeFileName} завершился сразу после запуска (код {exitCode}). {(diag.Length > 0 ? diag : "Проверьте аргументы стратегии и наличие WinDivert64.sys.")}");
            }
        }
        catch
        {
            lock (_lock)
            {
                if (_process == proc) _process = null;
                if (_jobObject == job) _jobObject = null;
            }
            try
            {
                if (proc is not null && !proc.HasExited)
                    proc.Kill(entireProcessTree: true);
            }
            catch { }
            proc?.Dispose();
            job.Dispose();
            throw;
        }
    }

    public async Task StopAsync(CancellationToken ct = default)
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

        // Disposing JobObject guarantees termination of winws/winws2 and any child process it spawned
        job?.Dispose();

        await StopWinDivertDriversAsync(ct).ConfigureAwait(false);
    }

    public static async Task KillOrphanWinwsProcessesAsync(CancellationToken ct = default)
    {
        foreach (var name in ZapretProcessNames)
        {
            var procs = Process.GetProcessesByName(name);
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
    }

    /// <summary>
    /// Stops WinDivert/WinDivert14 kernel drivers only when no winws/winws2 process holds an open handle,
    /// preventing the driver from getting wedged in STOP_PENDING.
    /// </summary>
    public static async Task<bool> StopWinDivertDriversAsync(CancellationToken ct = default)
    {
        if (HasAnyZapretProcessRunning())
        {
            return false;
        }

        foreach (var svc in WinDivertServices)
        {
            var status = WindowsServiceNative.GetServiceStatus(svc);
            if (status.Exists && status.State != WinServiceState.Stopped)
            {
                await WindowsServiceNative.StopServiceAsync(
                    svc,
                    TimeSpan.FromSeconds(3),
                    forceKillPidOnTimeout: false,
                    ct).ConfigureAwait(false);
            }
        }

        return true;
    }

    private static void EnsureUserListsExist(string zapretDirectory)
    {
        try
        {
            string listsDir = Path.Combine(Path.GetFullPath(zapretDirectory), "lists");
            if (!Directory.Exists(listsDir)) return;

            string ipsetExcludeUser = Path.Combine(listsDir, "ipset-exclude-user.txt");
            if (!File.Exists(ipsetExcludeUser))
                File.WriteAllText(ipsetExcludeUser, "203.0.113.113/32\r\n");

            string listGeneralUser = Path.Combine(listsDir, "list-general-user.txt");
            if (!File.Exists(listGeneralUser))
                File.WriteAllText(listGeneralUser, "# Never leave this file empty\r\ndomain.example.abc\r\n");

            string listExcludeUser = Path.Combine(listsDir, "list-exclude-user.txt");
            if (!File.Exists(listExcludeUser))
                File.WriteAllText(listExcludeUser, "domain.example.abc\r\n");
        }
        catch
        {
            // Non-fatal; user may still have read-only folder or custom lists
        }
    }

    private void OnProcessExited(Process proc, string exeFileName, StringBuilder recentOutput, object outputLock)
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
            }
        }

        if (shouldNotify)
        {
            string diag;
            lock (outputLock)
            {
                diag = recentOutput.ToString().Trim();
            }
            UnexpectedExit?.Invoke(code, $"{exeFileName}: {diag}".Trim());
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
        }

        try
        {
            if (proc is not null && !proc.HasExited)
                proc.Kill(entireProcessTree: true);
        }
        catch { }
        proc?.Dispose();
        job?.Dispose();
    }
}
