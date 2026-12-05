namespace PicHarbor.AppServices.Abstractions;

/// <summary>
/// Gate preventing new transfer/backup jobs from starting while an application update is installing.
/// </summary>
public interface IUpdateWorkGate
{
    /// <summary>Gets a value indicating whether an application update installation is currently in progress.</summary>
    bool IsInstalling { get; }
}
