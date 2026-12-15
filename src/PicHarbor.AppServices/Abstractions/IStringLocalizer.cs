namespace PicHarbor.AppServices.Abstractions;

/// <summary>
/// UI-independent string lookup abstraction replacing direct static <c>App.GetString</c> calls in services.
/// </summary>
public interface IStringLocalizer
{
    /// <summary>Looks up a localized resource string by key, returning <paramref name="fallback"/> if not found.</summary>
    /// <param name="key">Resource dictionary key.</param>
    /// <param name="fallback">Fallback text when key is missing.</param>
    /// <returns>Localized string or fallback.</returns>
    string GetString(string key, string fallback = "");

    /// <summary>Looks up and formats a localized resource string with arguments.</summary>
    /// <param name="key">Resource dictionary key.</param>
    /// <param name="fallback">Fallback format template when key is missing.</param>
    /// <param name="args">Format arguments.</param>
    /// <returns>Formatted string.</returns>
    string Format(string key, string fallback, params object[] args)
    {
        string template = GetString(key, fallback);
        return args.Length == 0 ? template : string.Format(template, args);
    }
}

/// <summary>
/// Headless <see cref="IStringLocalizer"/> that always returns the supplied fallback strings (for unit tests).
/// </summary>
public sealed class FallbackStringLocalizer : IStringLocalizer
{
    /// <summary>Gets the shared singleton instance.</summary>
    public static FallbackStringLocalizer Instance { get; } = new();

    /// <inheritdoc />
    public string GetString(string key, string fallback = "") => fallback;
}
