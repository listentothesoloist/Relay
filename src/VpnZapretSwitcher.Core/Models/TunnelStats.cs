namespace VpnZapretSwitcher.Core.Models;

public sealed class TunnelStats
{
    public string? Endpoint { get; set; }
    public long RxBytes { get; set; }
    public long TxBytes { get; set; }
    public DateTimeOffset? LatestHandshake { get; set; }
    public bool IsUp { get; set; }

    public static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        double kb = bytes / 1024.0;
        if (kb < 1024) return $"{kb:F1} KB";
        double mb = kb / 1024.0;
        if (mb < 1024) return $"{mb:F1} MB";
        double gb = mb / 1024.0;
        return $"{gb:F2} GB";
    }
}
