namespace VpnZapretSwitcher.Core.Models;

public sealed class ZapretPreset
{
    public string Name { get; set; } = string.Empty;
    public string Arguments { get; set; } = string.Empty;
    public string SourceFile { get; set; } = string.Empty;
    public bool IsCustom { get; set; }

    public override string ToString() => Name;
}
