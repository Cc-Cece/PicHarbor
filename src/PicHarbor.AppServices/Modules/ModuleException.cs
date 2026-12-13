namespace PicHarbor.AppServices.Modules;

/// <summary>
/// Structured domain exception thrown by the PicHarbor Module Framework.
/// Carries a stable machine-readable <see cref="ErrorCode"/> suitable for API responses and i18n mapping.
/// </summary>
public sealed class ModuleFrameworkException : Exception
{
    /// <summary>Stable machine-readable error code (see <see cref="ModuleErrorCodes"/>).</summary>
    public string ErrorCode { get; }

    /// <summary>Creates a new <see cref="ModuleFrameworkException"/>.</summary>
    public ModuleFrameworkException(string errorCode, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        ErrorCode = string.IsNullOrWhiteSpace(errorCode) ? "MODULE_ERROR" : errorCode;
    }
}
