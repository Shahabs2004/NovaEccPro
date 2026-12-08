namespace NovaCdr.Core.Numbering;

/// <summary>Site-specific numbering. Nothing organization-specific is set by default.</summary>
public sealed class NumberingSettings
{
    public int InternalMaxDigits { get; set; } = 5;
    public List<string> OutsidePrefixes { get; set; } = new();
    public List<string> SystemNumbers { get; set; } = new();
    public List<string> SystemDevicePatterns { get; set; } = new();
}
