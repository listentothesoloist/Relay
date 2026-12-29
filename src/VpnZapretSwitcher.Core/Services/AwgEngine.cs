using System.Diagnostics;
using System.IO.Pipes;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using VpnZapretSwitcher.Core.Models;
using VpnZapretSwitcher.Core.Native;
using VpnZapretSwitcher.Core.Parsers;

namespace VpnZapretSwitcher.Core.Services;

public sealed class AwgEngine : IVpnEngine
{
    public const string TunnelName = "vz_awg";
    public const string ServiceName = "AmneziaWGTunnel$" + TunnelName;
    public const string WireGuardServiceName = "WireGuardTunnel$" + TunnelName;
    public const string TunnelServicePrefix = "AmneziaWGTunnel$";
    public const string WireGuardTunnelServicePrefix = "WireGuardTunnel$";
    public const string DefaultAmneziaVpnTunnelDllPath = @"C:\Program Files\AmneziaVPN\tunnel.dll";
    public const string DefaultAmneziaWgExePath = @"C:\Program Files\AmneziaWG\amneziawg.exe";
    public const string DefaultWireGuardExePath = @"C:\Program Files\WireGuard\wireguard.exe";
    public const string DefaultAwgExePath = @"C:\Program Files\AmneziaWG\awg.exe";
    public const string DefaultWgExePath = @"C:\Program Files\WireGuard\wg.exe";

    private static readonly HashSet<string> ExtendedAwgKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "HeaderProtectionKey",
        "RandomTrailers",
        "DisableCookies",
        "RekeyAfterTime",
        "RekeyTimeout",
        "RejectAfterTime",
        "KeepaliveTimeout",
        "MaxHandshakeAttempts"
    };

    private static readonly HashSet<string> AnyAwgKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "Jc", "Jmin", "Jmax",
        "S1", "S2", "S3", "S4",
        "H1", "H2", "H3", "H4",
        "I1", "I2", "I3", "I4", "I5",
        "HeaderProtectionKey",
        "RandomTrailers",
        "DisableCookies",
        "RekeyAfterTime",
        "RekeyTimeout",
        "RejectAfterTime",
        "KeepaliveTimeout",
        "MaxHandshakeAttempts"
    };

    private string? _activeEndpointBypassIp;
    private int? _activeEndpointBypassIfIndex;
    private string _activeServiceName = ServiceName;

    public string EngineName => "WireGuard / AmneziaWG";

    public bool Supports(VpnProtocol protocol) =>
        protocol is VpnProtocol.AmneziaWg or VpnProtocol.WireGuard;

    bool IVpnEngine.IsRunning => IsRunning();

    public event Action<int, string>? UnexpectedExit
    {
        add { }
        remove { }
    }

    public Task StartAsync(AppSettings settings, AwgProfile profile, Action<string>? onInfo = null, CancellationToken ct = default) =>
        StartAsync(settings.AmneziaWgExePath, profile, onInfo, ct);

    public Task StopAsync(AppSettings settings, CancellationToken ct = default) =>
        StopAsync(settings.AmneziaWgExePath, ct);

    public Task<TunnelStats> QueryStatsAsync(AppSettings settings, CancellationToken ct = default) =>
        QueryStatsAsync(settings.AmneziaWgExePath, ct);

    public void Dispose()
    {
    }

    public static string TunnelConfigDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "VpnZapretSwitcher", "tunnels");

    public static string TunnelHostDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "VpnZapretSwitcher", "host");

    public static string TunnelConfigPath => Path.Combine(TunnelConfigDirectory, TunnelName + ".conf");

    public static string TunnelHostLogPath => Path.Combine(TunnelConfigDirectory, "tunnel-host.log");

    public static bool HasExtendedAwgKeys(string configContent)
    {
        if (string.IsNullOrWhiteSpace(configContent)) return false;

        foreach (var rawLine in configContent.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            string line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#') || line.StartsWith('[') || line.StartsWith(';'))
                continue;

            int eq = line.IndexOf('=');
            if (eq <= 0) continue;

            string key = line[..eq].Trim();
            if (ExtendedAwgKeys.Contains(key))
                return true;
        }

        return false;
    }

    public static bool HasAnyAwgKeys(string configContent)
    {
        if (string.IsNullOrWhiteSpace(configContent)) return false;

        foreach (var rawLine in configContent.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            string line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#') || line.StartsWith('[') || line.StartsWith(';'))
                continue;

            int eq = line.IndexOf('=');
            if (eq <= 0) continue;

            string key = line[..eq].Trim();
            if (AnyAwgKeys.Contains(key))
                return true;
        }

        return false;
    }

    public static VpnProtocol DetectWireGuardProtocol(string configContent) =>
        HasAnyAwgKeys(configContent) ? VpnProtocol.AmneziaWg : VpnProtocol.WireGuard;

    public static (bool UseTunnelDll, string BackendPath, string Reason) ResolveBackend(string? configuredPath, string configContent)
    {
        string trimmed = configuredPath?.Trim() ?? string.Empty;
        bool hasExtended = HasExtendedAwgKeys(configContent);
        bool hasAnyAwg = HasAnyAwgKeys(configContent);

        if (trimmed.EndsWith("tunnel.dll", StringComparison.OrdinalIgnoreCase) && File.Exists(trimmed))
        {
            return (true, trimmed, "выбран tunnel.dll");
        }

        if (hasExtended)
        {
            if (File.Exists(DefaultAmneziaVpnTunnelDllPath))
            {
                return (true, DefaultAmneziaVpnTunnelDllPath,
                    "профиль использует расширенные параметры AWG (HeaderProtectionKey и др.) — автоматически выбран tunnel.dll из AmneziaVPN");
            }

            throw new InvalidOperationException(
                "Профиль содержит расширенные параметры AmneziaWG 2.5+ (HeaderProtectionKey и др.), которые не поддерживает amneziawg.exe 2.0.1. " +
                "Укажите путь к tunnel.dll из AmneziaVPN 5.x во вкладке «Конфиги».");
        }

        if (!string.IsNullOrWhiteSpace(trimmed) && File.Exists(trimmed))
        {
            bool isWireGuardExe = trimmed.EndsWith("wireguard.exe", StringComparison.OrdinalIgnoreCase);
            if (isWireGuardExe && hasAnyAwg)
            {
                if (File.Exists(DefaultAmneziaVpnTunnelDllPath))
                    return (true, DefaultAmneziaVpnTunnelDllPath, "профиль использует параметры AWG — автоматически выбран tunnel.dll");
                if (File.Exists(DefaultAmneziaWgExePath))
                    return (false, DefaultAmneziaWgExePath, "профиль использует параметры AWG — автоматически выбран amneziawg.exe");
            }

            return (false, trimmed, $"используется {Path.GetFileName(trimmed)}");
        }

        if (File.Exists(DefaultAmneziaVpnTunnelDllPath))
        {
            return (true, DefaultAmneziaVpnTunnelDllPath, "автоматически выбран tunnel.dll из AmneziaVPN");
        }

        if (File.Exists(DefaultAmneziaWgExePath))
        {
            return (false, DefaultAmneziaWgExePath, "автоматически выбран amneziawg.exe");
        }

        if (!hasAnyAwg && File.Exists(DefaultWireGuardExePath))
        {
            return (false, DefaultWireGuardExePath, "автоматически выбран wireguard.exe");
        }

        throw new FileNotFoundException("Не найден ни tunnel.dll (AmneziaVPN), ни amneziawg.exe (AmneziaWG), ни wireguard.exe. Укажите путь во вкладке «Конфиги».");
    }

    public bool IsRunning()
    {
        var status = WindowsServiceNative.GetServiceStatus(_activeServiceName);
        if (status.Exists && status.State == WinServiceState.Running)
            return true;

        string other = _activeServiceName.Equals(ServiceName, StringComparison.OrdinalIgnoreCase)
            ? WireGuardServiceName
            : ServiceName;
        var otherStatus = WindowsServiceNative.GetServiceStatus(other);
        return otherStatus.Exists && otherStatus.State == WinServiceState.Running;
    }

    public async Task StartAsync(
        string amneziaWgExePath,
        AwgProfile profile,
        Action<string>? onInfo = null,
        CancellationToken ct = default)
    {
        var (isValid, error, normalizedConfig) = AmneziaUriDecoder.ValidateAwgConfig(profile.ConfigContent);
        if (!isValid)
            throw new InvalidOperationException($"Некорректный профиль {profile.ProtocolDisplayName} «{profile.Name}»: {error}");

        var (useTunnelDll, backendPath, reason) = ResolveBackend(amneziaWgExePath, normalizedConfig);
        onInfo?.Invoke($"Бэкенд VPN: {reason}");

        // Ensure no stale tunnel service remains before starting
        if (WindowsServiceNative.ServiceExists(ServiceName) || WindowsServiceNative.ServiceExists(WireGuardServiceName))
        {
            await StopAsync(amneziaWgExePath, ct).ConfigureAwait(false);
        }

        bool isWireGuardExe = !useTunnelDll && backendPath.EndsWith("wireguard.exe", StringComparison.OrdinalIgnoreCase);
        _activeServiceName = isWireGuardExe ? WireGuardServiceName : ServiceName;

        // Capture physical gateway and resolve VPN endpoint IP BEFORE modifying routes
        string? endpointIp = useTunnelDll
            ? await ResolveEndpointIpv4Async(normalizedConfig, ct).ConfigureAwait(false)
            : null;
        var physRoute = useTunnelDll ? FindPhysicalDefaultRoute() : null;

        if (useTunnelDll)
        {
            normalizedConfig = EnsureDefaultMtu(normalizedConfig, 1376);
        }

        Directory.CreateDirectory(TunnelConfigDirectory);
        // Write UTF-8 without BOM to a clean ASCII path accessible to LocalSystem
        await File.WriteAllTextAsync(TunnelConfigPath, normalizedConfig, new UTF8Encoding(false), ct).ConfigureAwait(false);
        LockDownTunnelDirectoryAndFile(TunnelConfigDirectory, TunnelConfigPath);

        if (useTunnelDll)
        {
            if (!string.IsNullOrWhiteSpace(endpointIp) && physRoute is { } pr)
            {
                await AddEndpointBypassRouteAsync(endpointIp, pr.InterfaceIndex, pr.GatewayIp, onInfo, ct).ConfigureAwait(false);
            }

            await StartWithTunnelDllAsync(backendPath, ct).ConfigureAwait(false);
            await ConfigureTunnelInterfaceAsync(normalizedConfig, onInfo, ct).ConfigureAwait(false);
        }
        else
        {
            await StartWithAmneziaWgExeAsync(backendPath, ct).ConfigureAwait(false);
        }
    }

    private async Task StartWithTunnelDllAsync(string tunnelDllPath, CancellationToken ct)
    {
        string? hostExe = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(hostExe) || !File.Exists(hostExe))
            throw new InvalidOperationException("Не удалось определить путь к исполняемому файлу приложения для запуска службы туннеля.");

        string dllDir = Path.GetDirectoryName(tunnelDllPath)
                        ?? throw new InvalidOperationException($"Не удалось определить папку tunnel.dll: {tunnelDllPath}");

        // Stage the service host binaries into a clean non-OneDrive ASCII path so WFP app-id rules
        // (FwpmGetAppIdFromFileName0) never block outbound UDP handshake packets from LocalSystem.
        string serviceExePath = StageTunnelHostBinaries(hostExe, dllDir);

        TryDeleteFile(TunnelHostLogPath);

        string binaryPathName = $"\"{serviceExePath}\" --tunnel-service \"{TunnelName}\" \"{dllDir}\" \"{TunnelConfigPath}\"";
        try
        {
            WindowsServiceNative.CreateAndStartTunnelService(
                ServiceName,
                "VpnZapretSwitcher AmneziaWG Tunnel",
                binaryPathName);
        }
        catch
        {
            TryDeleteTempConfig();
            throw;
        }

        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < TimeSpan.FromSeconds(10))
        {
            ct.ThrowIfCancellationRequested();
            var status = WindowsServiceNative.GetServiceDetailedStatus(ServiceName);
            if (status.Exists && status.State == WinServiceState.Running)
            {
                return;
            }

            if (status.Exists && status.State == WinServiceState.Stopped && sw.Elapsed > TimeSpan.FromSeconds(1))
            {
                string diag = await CollectTunnelDiagnosticsAsync().ConfigureAwait(false);
                await StopAsync(tunnelDllPath, CancellationToken.None).ConfigureAwait(false);
                throw new InvalidOperationException(
                    $"Служба туннеля tunnel.dll остановилась (win32={status.Win32ExitCode}, spec={status.ServiceSpecificExitCode}). {diag}".Trim());
            }

            await Task.Delay(200, ct).ConfigureAwait(false);
        }

        string timeoutDiag = await CollectTunnelDiagnosticsAsync().ConfigureAwait(false);
        await StopAsync(tunnelDllPath, CancellationToken.None).ConfigureAwait(false);
        throw new TimeoutException($"Тайм-аут ожидания запуска службы {ServiceName}. {timeoutDiag}".Trim());
    }

    private static async Task ConfigureTunnelInterfaceAsync(string normalizedConfig, Action<string>? onInfo, CancellationToken ct)
    {
        var (ipv4Addr, ipv4Prefix, dnsServers, mtu) = ParseInterfaceNetworkSettings(normalizedConfig);
        int targetMtu = mtu > 0 ? mtu : 1376;

        // 1. Set MTU (1376 for AWG 2.5+ overhead), metric=5 (beats Ethernet=25), disable DAD so IPv4 is immediately usable
        await RunProcessCaptureAsync(
            "netsh.exe",
            $"interface ipv4 set interface \"{TunnelName}\" mtu={targetMtu} metric=5 dadtransmits=0",
            TimeSpan.FromSeconds(5),
            ct).ConfigureAwait(false);

        // 2. Re-apply static IPv4 address if parsed and wait until Preferred (clears any half-bound IPv4 state)
        if (!string.IsNullOrWhiteSpace(ipv4Addr))
        {
            string mask = PrefixLengthToNetmask(ipv4Prefix);
            await RunProcessCaptureAsync(
                "netsh.exe",
                $"interface ipv4 set address name=\"{TunnelName}\" source=static address={ipv4Addr} mask={mask}",
                TimeSpan.FromSeconds(5),
                ct).ConfigureAwait(false);

            for (int attempt = 0; attempt < 8; attempt++)
            {
                var ni = NetworkInterface.GetAllNetworkInterfaces()
                    .FirstOrDefault(n => n.Name.Equals(TunnelName, StringComparison.OrdinalIgnoreCase));
                var v4Addr = ni?.GetIPProperties().UnicastAddresses
                    .FirstOrDefault(u => u.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork);
                if (v4Addr is not null && v4Addr.DuplicateAddressDetectionState == DuplicateAddressDetectionState.Preferred)
                    break;
                await Task.Delay(120, ct).ConfigureAwait(false);
            }

            onInfo?.Invoke($"IPv4 адрес назначен на {TunnelName}: {ipv4Addr}/{ipv4Prefix}");
        }

        // 3. Configure IPv4 DNS servers (tunnel.dll does not apply IPv4 DNS from config)
        var ipv4Dns = dnsServers
            .Where(d => System.Net.IPAddress.TryParse(d, out var ip) && ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
            .ToList();
        if (ipv4Dns.Count == 0)
        {
            ipv4Dns.Add("1.1.1.1");
            ipv4Dns.Add("1.0.0.1");
        }

        await RunProcessCaptureAsync(
            "netsh.exe",
            $"interface ipv4 set dnsservers name=\"{TunnelName}\" source=static address={ipv4Dns[0]} register=none validate=no",
            TimeSpan.FromSeconds(5),
            ct).ConfigureAwait(false);

        for (int i = 1; i < ipv4Dns.Count; i++)
        {
            await RunProcessCaptureAsync(
                "netsh.exe",
                $"interface ipv4 add dnsservers name=\"{TunnelName}\" address={ipv4Dns[i]} index={i + 1} validate=no",
                TimeSpan.FromSeconds(5),
                ct).ConfigureAwait(false);
        }

        // 4. Replace any half-bound metric=0 default route with a clean active default route (metric=5)
        try
        {
            await RunProcessCaptureAsync(
                "netsh.exe",
                $"interface ipv4 delete route 0.0.0.0/0 \"{TunnelName}\" 0.0.0.0 store=active",
                TimeSpan.FromSeconds(5),
                ct).ConfigureAwait(false);
        }
        catch
        {
            // Ignore if route wasn't present
        }

        await RunProcessCaptureAsync(
            "netsh.exe",
            $"interface ipv4 add route 0.0.0.0/0 \"{TunnelName}\" 0.0.0.0 metric=5 store=active",
            TimeSpan.FromSeconds(5),
            ct).ConfigureAwait(false);

        DnsNative.FlushResolverCache();
        onInfo?.Invoke($"Настроен интерфейс {TunnelName}: MTU={targetMtu}, DNS={string.Join(", ", ipv4Dns)}");
    }

    private static (string? Ipv4Addr, int Ipv4Prefix, List<string> DnsServers, int Mtu) ParseInterfaceNetworkSettings(string config)
    {
        string? ipv4Addr = null;
        int ipv4Prefix = 32;
        var dnsServers = new List<string>();
        int mtu = 0;
        bool inInterface = false;

        foreach (var rawLine in config.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            string line = rawLine.Trim();
            if (line.StartsWith('['))
            {
                inInterface = line.Equals("[Interface]", StringComparison.OrdinalIgnoreCase);
                continue;
            }
            if (!inInterface) continue;

            int eq = line.IndexOf('=');
            if (eq <= 0) continue;

            string key = line[..eq].Trim();
            string val = line[(eq + 1)..].Trim();

            if (key.Equals("Address", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var part in val.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    var segs = part.Split('/');
                    if (System.Net.IPAddress.TryParse(segs[0], out var ip)
                        && ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                    {
                        ipv4Addr = ip.ToString();
                        if (segs.Length > 1 && int.TryParse(segs[1], out int pfx) && pfx is >= 0 and <= 32)
                            ipv4Prefix = pfx;
                        break;
                    }
                }
            }
            else if (key.Equals("DNS", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var part in val.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    dnsServers.Add(part);
                }
            }
            else if (key.Equals("MTU", StringComparison.OrdinalIgnoreCase))
            {
                int.TryParse(val, out mtu);
            }
        }

        return (ipv4Addr, ipv4Prefix, dnsServers, mtu);
    }

    private static string PrefixLengthToNetmask(int prefixLength)
    {
        uint mask = prefixLength == 0 ? 0 : uint.MaxValue << (32 - prefixLength);
        return $"{(mask >> 24) & 0xFF}.{(mask >> 16) & 0xFF}.{(mask >> 8) & 0xFF}.{mask & 0xFF}";
    }

    private static string EnsureDefaultMtu(string config, int defaultMtu)
    {
        var (_, _, _, mtu) = ParseInterfaceNetworkSettings(config);
        if (mtu > 0) return config;

        var lines = config.Replace("\r\n", "\n").Split('\n').ToList();
        int ifaceIdx = lines.FindIndex(l => l.Trim().Equals("[Interface]", StringComparison.OrdinalIgnoreCase));
        if (ifaceIdx >= 0)
        {
            lines.Insert(ifaceIdx + 1, $"MTU = {defaultMtu}");
            return string.Join("\r\n", lines);
        }
        return config;
    }

    private static (int InterfaceIndex, string GatewayIp)? FindPhysicalDefaultRoute()
    {
        try
        {
            var candidates = new List<(int Priority, int IfIndex, string Gateway)>();
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;

                string name = ni.Name ?? string.Empty;
                string desc = ni.Description ?? string.Empty;
                if (name.Equals(TunnelName, StringComparison.OrdinalIgnoreCase)
                    || name.Contains("Tailscale", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("Amnezia", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("WireGuard", StringComparison.OrdinalIgnoreCase)
                    || name.StartsWith("vEthernet", StringComparison.OrdinalIgnoreCase)
                    || desc.Contains("VirtualBox", StringComparison.OrdinalIgnoreCase)
                    || desc.Contains("Hyper-V", StringComparison.OrdinalIgnoreCase)
                    || desc.Contains("Wintun", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var props = ni.GetIPProperties();
                var gw = props.GatewayAddresses
                    .Select(g => g.Address)
                    .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !a.Equals(IPAddress.Any));
                if (gw is null) continue;

                var v4 = props.GetIPv4Properties();
                int priority = v4.Index;
                if (ni.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.Wireless80211)
                    priority = 0;
                candidates.Add((priority, v4.Index, gw.ToString()));
            }

            if (candidates.Count > 0)
            {
                var best = candidates.OrderBy(c => c.Priority).First();
                return (best.IfIndex, best.Gateway);
            }
        }
        catch
        {
            // Best-effort
        }
        return null;
    }

    private static async Task<string?> ResolveEndpointIpv4Async(string config, CancellationToken ct)
    {
        bool inPeer = false;
        string? endpoint = null;

        foreach (var rawLine in config.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            string line = rawLine.Trim();
            if (line.StartsWith('['))
            {
                inPeer = line.Equals("[Peer]", StringComparison.OrdinalIgnoreCase);
                continue;
            }
            if (!inPeer) continue;

            int eq = line.IndexOf('=');
            if (eq <= 0) continue;

            if (line[..eq].Trim().Equals("Endpoint", StringComparison.OrdinalIgnoreCase))
            {
                endpoint = line[(eq + 1)..].Trim();
                break;
            }
        }

        if (string.IsNullOrWhiteSpace(endpoint)) return null;

        string host;
        if (endpoint.StartsWith('['))
        {
            int endBracket = endpoint.IndexOf(']');
            if (endBracket <= 1) return null;
            host = endpoint[1..endBracket];
        }
        else
        {
            int lastColon = endpoint.LastIndexOf(':');
            host = lastColon > 0 ? endpoint[..lastColon] : endpoint;
        }

        if (IPAddress.TryParse(host, out var literal))
            return literal.AddressFamily == AddressFamily.InterNetwork ? literal.ToString() : null;

        try
        {
            var addrs = await Dns.GetHostAddressesAsync(host, AddressFamily.InterNetwork, ct).ConfigureAwait(false);
            return addrs.FirstOrDefault()?.ToString();
        }
        catch
        {
            return null;
        }
    }

    private async Task AddEndpointBypassRouteAsync(string endpointIp, int physIfIndex, string gatewayIp, Action<string>? onInfo, CancellationToken ct)
    {
        try
        {
            await RunProcessCaptureAsync(
                "netsh.exe",
                $"interface ipv4 delete route {endpointIp}/32 {physIfIndex} {gatewayIp} store=active",
                TimeSpan.FromSeconds(4),
                ct).ConfigureAwait(false);
        }
        catch { }

        var (code, output) = await RunProcessCaptureAsync(
            "netsh.exe",
            $"interface ipv4 add route {endpointIp}/32 {physIfIndex} {gatewayIp} metric=1 store=active",
            TimeSpan.FromSeconds(4),
            ct).ConfigureAwait(false);

        if (code == 0 || output.Contains("exists", StringComparison.OrdinalIgnoreCase))
        {
            _activeEndpointBypassIp = endpointIp;
            _activeEndpointBypassIfIndex = physIfIndex;
            onInfo?.Invoke($"Маршрут к серверу VPN: {endpointIp}/32 -> {gatewayIp} (if={physIfIndex})");
        }
    }

    private async Task RemoveEndpointBypassRouteAsync(CancellationToken ct)
    {
        string? ip = _activeEndpointBypassIp;
        int? ifIdx = _activeEndpointBypassIfIndex;
        _activeEndpointBypassIp = null;
        _activeEndpointBypassIfIndex = null;

        if (string.IsNullOrWhiteSpace(ip)) return;

        try
        {
            string args = ifIdx is { } idx
                ? $"interface ipv4 delete route {ip}/32 {idx} store=active"
                : $"delete {ip}";
            string exe = ifIdx is not null ? "netsh.exe" : "route.exe";
            await RunProcessCaptureAsync(exe, args, TimeSpan.FromSeconds(4), ct).ConfigureAwait(false);
        }
        catch
        {
            // Non-fatal
        }

        try
        {
            await RunProcessCaptureAsync("route.exe", $"delete {ip}", TimeSpan.FromSeconds(4), ct).ConfigureAwait(false);
        }
        catch { }
    }

    private static async Task<string> CollectTunnelDiagnosticsAsync()
    {
        var parts = new List<string>();
        string hostLog = ReadTunnelHostLogTail();
        if (hostLog.Length > 0) parts.Add(hostLog);

        if (File.Exists(DefaultAmneziaWgExePath))
        {
            string tunLog = await ReadAmneziaWgDumpLogTailAsync(DefaultAmneziaWgExePath, CancellationToken.None).ConfigureAwait(false);
            if (tunLog.Length > 0) parts.Add($"TUN: {tunLog}");
        }

        return string.Join(" || ", parts);
    }

    private async Task StartWithAmneziaWgExeAsync(string amneziaWgExePath, CancellationToken ct)
    {
        string targetService = _activeServiceName;
        string exeName = Path.GetFileName(amneziaWgExePath);

        var (exitCode, output) = await RunProcessCaptureAsync(
            amneziaWgExePath,
            $"/installtunnelservice \"{TunnelConfigPath}\"",
            TimeSpan.FromSeconds(15),
            ct).ConfigureAwait(false);

        if (exitCode != 0)
        {
            TryDeleteTempConfig();
            throw new InvalidOperationException(
                $"{exeName} вернул код {exitCode} при запуске туннеля. {output}".Trim());
        }

        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < TimeSpan.FromSeconds(10))
        {
            ct.ThrowIfCancellationRequested();
            var status = WindowsServiceNative.GetServiceDetailedStatus(targetService);
            if (status.Exists && status.State == WinServiceState.Running)
            {
                return;
            }
            if (status.Exists && status.State == WinServiceState.Stopped && sw.Elapsed > TimeSpan.FromSeconds(1.5))
            {
                string logTail = await ReadAmneziaWgDumpLogTailAsync(amneziaWgExePath, CancellationToken.None).ConfigureAwait(false);
                await StopAsync(amneziaWgExePath, CancellationToken.None).ConfigureAwait(false);
                throw new InvalidOperationException(
                    $"Служба туннеля {exeName} остановилась сразу после запуска. {(logTail.Length > 0 ? logTail : "Проверьте конфиг и права доступа.")}");
            }

            await Task.Delay(200, ct).ConfigureAwait(false);
        }

        await StopAsync(amneziaWgExePath, CancellationToken.None).ConfigureAwait(false);
        throw new TimeoutException($"Тайм-аут ожидания запуска службы {targetService}.");
    }

    public async Task StopAsync(string amneziaWgExePath, CancellationToken ct = default)
    {
        string[] servicesToStop = [ServiceName, WireGuardServiceName];
        foreach (var svcName in servicesToStop)
        {
            if (!WindowsServiceNative.ServiceExists(svcName)) continue;

            await WindowsServiceNative.StopServiceAsync(
                svcName,
                TimeSpan.FromSeconds(5),
                forceKillPidOnTimeout: true,
                ct).ConfigureAwait(false);

            WindowsServiceNative.DeleteService(svcName);

            var sw = Stopwatch.StartNew();
            while (sw.Elapsed < TimeSpan.FromSeconds(3))
            {
                if (!WindowsServiceNative.ServiceExists(svcName))
                    break;
                await Task.Delay(150, ct).ConfigureAwait(false);
            }

            // Fallback to amneziawg.exe / wireguard.exe /uninstalltunnelservice if still registered
            if (WindowsServiceNative.ServiceExists(svcName)
                && !string.IsNullOrWhiteSpace(amneziaWgExePath)
                && (amneziaWgExePath.EndsWith("amneziawg.exe", StringComparison.OrdinalIgnoreCase)
                    || amneziaWgExePath.EndsWith("wireguard.exe", StringComparison.OrdinalIgnoreCase))
                && File.Exists(amneziaWgExePath))
            {
                try
                {
                    await RunProcessCaptureAsync(
                        amneziaWgExePath,
                        $"/uninstalltunnelservice {TunnelName}",
                        TimeSpan.FromSeconds(8),
                        ct).ConfigureAwait(false);
                }
                catch
                {
                    // Non-fatal
                }
            }
        }

        _activeServiceName = ServiceName;

        // Wait briefly for the virtual network interface to disappear
        var ifaceWait = Stopwatch.StartNew();
        while (ifaceWait.Elapsed < TimeSpan.FromSeconds(3))
        {
            if (!IsTunnelInterfacePresent())
                break;
            await Task.Delay(150, ct).ConfigureAwait(false);
        }

        await RemoveEndpointBypassRouteAsync(ct).ConfigureAwait(false);
        TryDeleteTempConfig();
    }

    public async Task<TunnelStats> QueryStatsAsync(string amneziaWgExePath, CancellationToken ct = default)
    {
        var result = new TunnelStats { IsUp = IsRunning() };
        if (!result.IsUp) return result;

        // 1. Try awg.exe / wg.exe dump (fast when installed alongside amneziawg.exe / wireguard.exe)
        string? cliExe = null;
        if (!string.IsNullOrWhiteSpace(amneziaWgExePath))
        {
            string? dir = Path.GetDirectoryName(amneziaWgExePath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                string awgCandidate = Path.Combine(dir, "awg.exe");
                string wgCandidate = Path.Combine(dir, "wg.exe");
                if (File.Exists(awgCandidate)) cliExe = awgCandidate;
                else if (File.Exists(wgCandidate)) cliExe = wgCandidate;
            }
        }
        cliExe ??= File.Exists(DefaultAwgExePath) ? DefaultAwgExePath
            : File.Exists(DefaultWgExePath) ? DefaultWgExePath
            : null;

        if (cliExe is not null)
        {
            try
            {
                var (exitCode, output) = await RunProcessCaptureAsync(
                    cliExe,
                    $"show {TunnelName} dump",
                    TimeSpan.FromSeconds(3),
                    ct).ConfigureAwait(false);

                if (exitCode == 0 && !string.IsNullOrWhiteSpace(output))
                {
                    var lines = output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
                    if (lines.Length >= 2)
                    {
                        var cols = lines[1].Split('\t');
                        if (cols.Length >= 7)
                        {
                            if (!string.IsNullOrWhiteSpace(cols[2]) && cols[2] != "(none)")
                                result.Endpoint = cols[2];
                            if (long.TryParse(cols[4], out long hsUnix) && hsUnix > 0)
                                result.LatestHandshake = DateTimeOffset.FromUnixTimeSeconds(hsUnix);
                            if (long.TryParse(cols[5], out long rx))
                                result.RxBytes = rx;
                            if (long.TryParse(cols[6], out long tx))
                                result.TxBytes = tx;
                            return result;
                        }
                    }
                }
            }
            catch
            {
                // Fall back to UAPI named pipe below
            }
        }

        // 2. Fallback: read WireGuard/AmneziaWG UAPI named pipe directly (works for tunnel.dll backend)
        var candidatePipes = new List<string>
        {
            $@"ProtectedPrefix\Administrators\WireGuard\{TunnelName}",
            $@"ProtectedPrefix\Administrators\AmneziaWG\{TunnelName}"
        };

        try
        {
            foreach (var rawPipe in Directory.GetFiles(@"\\.\pipe\", $"*{TunnelName}*"))
            {
                string name = rawPipe.StartsWith(@"\\.\pipe\", StringComparison.OrdinalIgnoreCase)
                    ? rawPipe[@"\\.\pipe\".Length..]
                    : rawPipe;
                if (!candidatePipes.Contains(name, StringComparer.OrdinalIgnoreCase))
                    candidatePipes.Add(name);
            }
        }
        catch
        {
            // Pipe enumeration is best-effort
        }

        foreach (var pipeName in candidatePipes)
        {
            try
            {
                using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(TimeSpan.FromMilliseconds(1000));

                await pipe.ConnectAsync(timeoutCts.Token).ConfigureAwait(false);
                byte[] req = Encoding.ASCII.GetBytes("get=1\n\n");
                await pipe.WriteAsync(req, timeoutCts.Token).ConfigureAwait(false);
                await pipe.FlushAsync(timeoutCts.Token).ConfigureAwait(false);

                using var reader = new StreamReader(pipe, Encoding.ASCII, leaveOpen: true);
                string? line;
                bool readAny = false;
                while ((line = await reader.ReadLineAsync(timeoutCts.Token).ConfigureAwait(false)) is not null)
                {
                    if (line.Length == 0) break;
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;

                    readAny = true;
                    string key = line[..eq];
                    string val = line[(eq + 1)..];
                    switch (key)
                    {
                        case "endpoint":
                            result.Endpoint = val;
                            break;
                        case "rx_bytes":
                            if (long.TryParse(val, out long rx)) result.RxBytes = rx;
                            break;
                        case "tx_bytes":
                            if (long.TryParse(val, out long tx)) result.TxBytes = tx;
                            break;
                        case "last_handshake_time_sec":
                            if (long.TryParse(val, out long hs) && hs > 0)
                                result.LatestHandshake = DateTimeOffset.FromUnixTimeSeconds(hs);
                            break;
                    }
                }

                if (readAny) return result;
            }
            catch
            {
                // Try next pipe candidate
            }
        }

        return result;
    }

    private static string StageTunnelHostBinaries(string hostExe, string dllDir)
    {
        string? srcDir = Path.GetDirectoryName(hostExe);
        if (string.IsNullOrWhiteSpace(srcDir))
            return hostExe;

        Directory.CreateDirectory(TunnelHostDirectory);
        LockDownTunnelDirectory(TunnelHostDirectory);

        string baseName = Path.GetFileNameWithoutExtension(hostExe);
        string[] appFiles =
        [
            $"{baseName}.exe",
            $"{baseName}.dll",
            $"{baseName}.deps.json",
            $"{baseName}.runtimeconfig.json",
            "VpnZapretSwitcher.Core.dll"
        ];

        foreach (var file in appFiles)
        {
            string src = Path.Combine(srcDir, file);
            string dst = Path.Combine(TunnelHostDirectory, file);
            CopyIfChanged(src, dst);
        }

        string srcWintun = Path.Combine(dllDir, "wintun.dll");
        if (File.Exists(srcWintun))
        {
            CopyIfChanged(srcWintun, Path.Combine(TunnelHostDirectory, "wintun.dll"));
        }

        string stagedExe = Path.Combine(TunnelHostDirectory, Path.GetFileName(hostExe));
        return File.Exists(stagedExe) ? stagedExe : hostExe;
    }

    private static void CopyIfChanged(string src, string dst)
    {
        try
        {
            if (!File.Exists(src)) return;

            bool needCopy = !File.Exists(dst);
            if (!needCopy)
            {
                var srcInfo = new FileInfo(src);
                var dstInfo = new FileInfo(dst);
                needCopy = srcInfo.Length != dstInfo.Length
                           || srcInfo.LastWriteTimeUtc != dstInfo.LastWriteTimeUtc;
            }

            if (needCopy)
            {
                File.Copy(src, dst, overwrite: true);
            }
        }
        catch
        {
            // Non-fatal if currently loaded/locked by an active service
        }
    }

    private static void LockDownTunnelDirectory(string dirPath)
    {
        try
        {
            var systemSid = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
            var adminsSid = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);

            var dirInfo = new DirectoryInfo(dirPath);
            var dirSec = new DirectorySecurity();
            dirSec.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            dirSec.AddAccessRule(new FileSystemAccessRule(
                systemSid,
                FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));
            dirSec.AddAccessRule(new FileSystemAccessRule(
                adminsSid,
                FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));
            dirInfo.SetAccessControl(dirSec);
        }
        catch
        {
            // Non-fatal in restricted contexts
        }
    }

    private static void LockDownTunnelDirectoryAndFile(string dirPath, string filePath)
    {
        try
        {
            var systemSid = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
            var adminsSid = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);

            var dirInfo = new DirectoryInfo(dirPath);
            var dirSec = new DirectorySecurity();
            dirSec.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            dirSec.AddAccessRule(new FileSystemAccessRule(
                systemSid,
                FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));
            dirSec.AddAccessRule(new FileSystemAccessRule(
                adminsSid,
                FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));
            dirInfo.SetAccessControl(dirSec);

            var fileInfo = new FileInfo(filePath);
            var fileSec = new FileSecurity();
            fileSec.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            fileSec.AddAccessRule(new FileSystemAccessRule(systemSid, FileSystemRights.FullControl, AccessControlType.Allow));
            fileSec.AddAccessRule(new FileSystemAccessRule(adminsSid, FileSystemRights.FullControl, AccessControlType.Allow));
            fileInfo.SetAccessControl(fileSec);
        }
        catch
        {
            // Non-fatal in non-admin or restricted contexts
        }
    }

    private static async Task<string> ReadAmneziaWgDumpLogTailAsync(string amneziaWgExePath, CancellationToken ct)
    {
        try
        {
            var (_, output) = await RunProcessCaptureAsync(amneziaWgExePath, "/dumplog", TimeSpan.FromSeconds(4), ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(output)) return string.Empty;
            var lines = output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
            return string.Join(" | ", lines.TakeLast(5));
        }
        catch
        {
            return string.Empty;
        }
    }

    private static string ReadTunnelHostLogTail()
    {
        try
        {
            if (!File.Exists(TunnelHostLogPath)) return string.Empty;
            var lines = File.ReadAllLines(TunnelHostLogPath);
            return string.Join(" | ", lines.TakeLast(6));
        }
        catch
        {
            return string.Empty;
        }
    }

    private static bool IsTunnelInterfacePresent()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Any(ni => ni.Name.Equals(TunnelName, StringComparison.OrdinalIgnoreCase)
                           && ni.OperationalStatus == OperationalStatus.Up);
        }
        catch
        {
            return false;
        }
    }

    private static void TryDeleteTempConfig() => TryDeleteFile(TunnelConfigPath);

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

    private static async Task<(int ExitCode, string Output)> RunProcessCaptureAsync(
        string fileName,
        string arguments,
        TimeSpan timeout,
        CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            Arguments = arguments,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        using var process = Process.Start(psi)
            ?? throw new InvalidOperationException($"Не удалось запустить {fileName}");

        var stdoutTask = process.StandardOutput.ReadToEndAsync(ct);
        var stderrTask = process.StandardError.ReadToEndAsync(ct);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeout);

        try
        {
            await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            try { process.Kill(entireProcessTree: true); } catch { }
            throw new TimeoutException($"Превышено время ожидания процесса {Path.GetFileName(fileName)}.");
        }

        string stdout = await stdoutTask.ConfigureAwait(false);
        string stderr = await stderrTask.ConfigureAwait(false);
        string combined = string.Join(" ", new[] { stdout.Trim(), stderr.Trim() }.Where(s => s.Length > 0));
        return (process.ExitCode, combined);
    }
}
