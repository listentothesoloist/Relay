using System.Text.Json.Serialization;

namespace VpnZapretSwitcher.Core.Models;

public sealed class AwgProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = string.Empty;
    public VpnProtocol Protocol { get; set; } = VpnProtocol.AmneziaWg;
    public string ConfigContent { get; set; } = string.Empty;
    public string? SubscriptionId { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    [JsonIgnore]
    public int? LastLatencyMs { get; set; }

    [JsonIgnore]
    public bool UsesSingBox => Protocol is VpnProtocol.Vless
        or VpnProtocol.Hysteria2
        or VpnProtocol.Shadowsocks
        or VpnProtocol.Trojan
        or VpnProtocol.SingBoxJson;

    [JsonIgnore]
    public string ProtocolBadge => Protocol switch
    {
        VpnProtocol.AmneziaWg => "AWG",
        VpnProtocol.WireGuard => "WG",
        VpnProtocol.Vless => "VLESS",
        VpnProtocol.Hysteria2 => "HY2",
        VpnProtocol.Shadowsocks => "SS",
        VpnProtocol.Trojan => "Trojan",
        VpnProtocol.SingBoxJson => "sing-box",
        _ => "VPN"
    };

    [JsonIgnore]
    public string ProtocolDisplayName => Protocol switch
    {
        VpnProtocol.AmneziaWg => "Amnezia",
        VpnProtocol.WireGuard => "WireGuard",
        VpnProtocol.Vless => "VLESS",
        VpnProtocol.Hysteria2 => "Hysteria2",
        VpnProtocol.Shadowsocks => "Shadowsocks",
        VpnProtocol.Trojan => "Trojan",
        VpnProtocol.SingBoxJson => "sing-box",
        _ => "VPN"
    };

    [JsonIgnore]
    public string DisplayName => LastLatencyMs switch
    {
        > 0 => $"{Name}  [{ProtocolBadge}]  {LastLatencyMs} мс",
        < 0 => $"{Name}  [{ProtocolBadge}]  таймаут",
        _ => $"{Name}  [{ProtocolBadge}]"
    };

    public override string ToString() => DisplayName;
}
