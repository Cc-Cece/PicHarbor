using PicHarbor.Core.Device;

namespace PicHarbor.AppServices.Abstractions;

/// <summary>
/// Policy deciding whether a previously deleted photo should be re-backed up when encountered again on a device.
/// </summary>
public interface IDeletedPhotoDecisionPolicy
{
    /// <summary>
    /// Returns <c>true</c> to re-backup, <c>false</c> to skip, or <c>null</c> to cancel the transfer.
    /// </summary>
    /// <param name="file">The remote file previously marked deleted.</param>
    /// <returns>Decision value.</returns>
    bool? DecideDeletedPhoto(RemoteFile file);
}
