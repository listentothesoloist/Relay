namespace VpnZapretSwitcher.Core.Models;

public enum LogLevel
{
    Info,
    Warn,
    Error,
    Process
}

public sealed record LogEntry(DateTimeOffset Timestamp, LogLevel Level, string Message)
{
    public override string ToString()
    {
        var levelTag = Level switch
        {
            LogLevel.Info => "INFO",
            LogLevel.Warn => "WARN",
            LogLevel.Error => "ERR ",
            LogLevel.Process => "PROC",
            _ => "INFO"
        };
        return $"[{Timestamp.ToLocalTime():HH:mm:ss}] [{levelTag}] {Message}";
    }
}
