namespace VpnZapretSwitcher.Core.Models;

public sealed class VpnSubscription
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    public DateTimeOffset? LastUpdated { get; set; }
}
