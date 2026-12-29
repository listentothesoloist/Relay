using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using VpnZapretSwitcher.Core.Models;
using VpnZapretSwitcher.Core.Parsers;

namespace VpnZapretSwitcher.Core.Services;

public sealed record ConnectionCheckResult(string? Ip, string? CountryCode, int? PingMs, string? Error);

public static class NetworkDiagnosticsService
{
    public static (string? Ip, string? CountryCode) ParseCloudflareTrace(string traceBody)
    {
        if (string.IsNullOrWhiteSpace(traceBody))
            return (null, null);

        string? ip = null;
        string? loc = null;

        foreach (var rawLine in traceBody.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (rawLine.StartsWith("ip=", StringComparison.OrdinalIgnoreCase))
            {
                ip = rawLine[3..].Trim();
            }
            else if (rawLine.StartsWith("loc=", StringComparison.OrdinalIgnoreCase))
            {
                loc = rawLine[4..].Trim();
            }
        }

        return (string.IsNullOrWhiteSpace(ip) ? null : ip,
                string.IsNullOrWhiteSpace(loc) ? null : loc);
    }

    public static async Task<ConnectionCheckResult> CheckConnectionAsync(CancellationToken ct = default)
    {
        var pingTask = MeasureIcmpPingAsync("1.1.1.1", 2500, ct);
        var traceTask = FetchTraceAsync(ct);

        await Task.WhenAll(pingTask, traceTask).ConfigureAwait(false);

        int? pingMs = await pingTask.ConfigureAwait(false);
        var (ip, loc, error) = await traceTask.ConfigureAwait(false);

        return new ConnectionCheckResult(ip, loc, pingMs, error);
    }

    public static (string? Host, int Port, bool UseIcmp) ExtractProbeTarget(AwgProfile profile)
    {
        if (profile.Protocol is VpnProtocol.AmneziaWg or VpnProtocol.WireGuard)
        {
            string? endpoint = ExtractWgEndpoint(profile.ConfigContent);
            if (TryParseHostPort(endpoint, out string host, out int port))
                return (host, port, UseIcmp: true);
            return (null, 0, true);
        }

        string? proxyEndpoint = ProxyUriParser.ExtractEndpointDisplay(profile);
        if (TryParseHostPort(proxyEndpoint, out string pHost, out int pPort))
        {
            bool useIcmp = profile.Protocol == VpnProtocol.Hysteria2;
            return (pHost, pPort, useIcmp);
        }

        return (null, 0, false);
    }

    public static async Task<int?> MeasureProfileLatencyMsAsync(
        AwgProfile profile,
        int timeoutMs = 2500,
        CancellationToken ct = default)
    {
        var (host, port, useIcmp) = ExtractProbeTarget(profile);
        if (string.IsNullOrWhiteSpace(host))
            return null;

        if (useIcmp)
            return await MeasureIcmpPingAsync(host, timeoutMs, ct).ConfigureAwait(false);

        if (port is < 1 or > 65535)
            return await MeasureIcmpPingAsync(host, timeoutMs, ct).ConfigureAwait(false);

        return await MeasureTcpConnectMsAsync(host, port, timeoutMs, ct).ConfigureAwait(false);
    }

    public static async Task MeasureAllProfilesAsync(
        IReadOnlyList<AwgProfile> profiles,
        CancellationToken ct = default)
    {
        using var gate = new SemaphoreSlim(6, 6);
        var tasks = profiles.Select(async profile =>
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                int? ms = await MeasureProfileLatencyMsAsync(profile, 2500, ct).ConfigureAwait(false);
                profile.LastLatencyMs = ms ?? -1;
            }
            catch
            {
                profile.LastLatencyMs = -1;
            }
            finally
            {
                gate.Release();
            }
        });

        await Task.WhenAll(tasks).ConfigureAwait(false);
    }

    private static async Task<(string? Ip, string? Loc, string? Error)> FetchTraceAsync(CancellationToken ct)
    {
        try
        {
            // Force a fresh socket so we don't reuse a keep-alive connection from the previous VPN/Zapret mode
            using var handler = new SocketsHttpHandler
            {
                PooledConnectionLifetime = TimeSpan.Zero,
                ConnectTimeout = TimeSpan.FromSeconds(3)
            };
            using var http = new HttpClient(handler)
            {
                Timeout = TimeSpan.FromSeconds(4)
            };

            string body = await http.GetStringAsync("https://1.1.1.1/cdn-cgi/trace", ct).ConfigureAwait(false);
            var (ip, loc) = ParseCloudflareTrace(body);
            return (ip, loc, null);
        }
        catch (Exception ex)
        {
            return (null, null, ex.Message);
        }
    }

    private static async Task<int?> MeasureIcmpPingAsync(string host, int timeoutMs, CancellationToken ct)
    {
        try
        {
            ct.ThrowIfCancellationRequested();
            using var ping = new Ping();
            var reply = await ping.SendPingAsync(host, timeoutMs).ConfigureAwait(false);
            if (reply.Status == IPStatus.Success)
            {
                return Math.Max(1, (int)reply.RoundtripTime);
            }
            return null;
        }
        catch
        {
            return null;
        }
    }

    private static async Task<int?> MeasureTcpConnectMsAsync(string host, int port, int timeoutMs, CancellationToken ct)
    {
        using var client = new TcpClient();
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeoutMs);

        var sw = Stopwatch.StartNew();
        try
        {
            await client.ConnectAsync(host, port, timeoutCts.Token).ConfigureAwait(false);
            sw.Stop();
            return Math.Max(1, (int)sw.ElapsedMilliseconds);
        }
        catch
        {
            return null;
        }
    }

    private static string? ExtractWgEndpoint(string config)
    {
        bool inPeer = false;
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
                return line[(eq + 1)..].Trim();
        }
        return null;
    }

    private static bool TryParseHostPort(string? endpoint, out string host, out int port)
    {
        host = string.Empty;
        port = 0;
        if (string.IsNullOrWhiteSpace(endpoint)) return false;

        string trimmed = endpoint.Trim();
        if (trimmed.StartsWith('['))
        {
            int endBracket = trimmed.IndexOf(']');
            if (endBracket <= 1) return false;
            host = trimmed[1..endBracket];
            if (endBracket + 2 < trimmed.Length && trimmed[endBracket + 1] == ':')
                int.TryParse(trimmed[(endBracket + 2)..], out port);
            return !string.IsNullOrWhiteSpace(host);
        }

        int lastColon = trimmed.LastIndexOf(':');
        if (lastColon > 0 && int.TryParse(trimmed[(lastColon + 1)..], out int p))
        {
            host = trimmed[..lastColon].Trim();
            port = p;
            return !string.IsNullOrWhiteSpace(host);
        }

        host = trimmed;
        return !string.IsNullOrWhiteSpace(host);
    }
}
