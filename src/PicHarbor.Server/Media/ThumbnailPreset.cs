namespace PicHarbor.Server.Media;

public static class ThumbnailPreset
{
    public const string DefaultName = "md";

    private static readonly Dictionary<string, int> Presets = new(StringComparer.OrdinalIgnoreCase)
    {
        ["sm"] = 240,
        ["md"] = 480,
        ["lg"] = 960,
        ["xl"] = 2048
    };

    public static bool TryResolve(string? name, out int maxDimension)
    {
        string key = string.IsNullOrWhiteSpace(name) ? DefaultName : name.Trim();
        return Presets.TryGetValue(key, out maxDimension);
    }
}
