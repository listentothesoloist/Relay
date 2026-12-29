using VpnZapretSwitcher.Core.Models;

namespace VpnZapretSwitcher.Core.Services;

public interface IVpnEngine : IDisposable
{
    string EngineName { get; }
    bool Supports(VpnProtocol protocol);
    bool IsRunning { get; }
    event Action<int, string>? UnexpectedExit;

    Task StartAsync(AppSettings settings, AwgProfile profile, Action<string>? onInfo = null, CancellationToken ct = default);
    Task StopAsync(AppSettings settings, CancellationToken ct = default);
    Task<TunnelStats> QueryStatsAsync(AppSettings settings, CancellationToken ct = default);
}
