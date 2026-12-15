using PicHarbor.AppServices.Abstractions;

namespace PicHarbor.Gui.Services;

internal sealed class WpfStringLocalizer : IStringLocalizer
{
    public static WpfStringLocalizer Instance { get; } = new();

    public string GetString(string key, string fallback = "") =>
        App.GetString(key, fallback);
}
