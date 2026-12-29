namespace VpnZapretSwitcher.Core.Models;

public enum OperatingMode
{
    Off,
    Vpn,
    Zapret
}

public enum EngineState
{
    Off,
    Vpn,
    Zapret,
    Switching,
    Error
}
