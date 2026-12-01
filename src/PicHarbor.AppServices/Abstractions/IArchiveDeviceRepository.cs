using PicHarbor.Core.Search;

namespace PicHarbor.AppServices.Abstractions;

/// <summary>
/// Testable instance abstraction over <see cref="ArchiveRepository"/> device-metadata queries and updates.
/// </summary>
public interface IArchiveDeviceRepository
{
    /// <summary>Gets the persisted archive subfolder name for a device, if any.</summary>
    Task<string?> GetDeviceArchiveFolderAsync(string destinationRoot, string deviceUid);

    /// <summary>Persists the locked archive subfolder name for a device.</summary>
    Task<bool> SetDeviceArchiveFolderAsync(string destinationRoot, string deviceUid, string folder);

    /// <summary>Gets the persisted display name for a device, if any.</summary>
    Task<string?> GetDeviceNameAsync(string destinationRoot, string deviceUid);

    /// <summary>Infers a device's archive subfolder name from its recorded backup history.</summary>
    Task<string?> InferDeviceArchiveFolderFromHistoryAsync(string destinationRoot, string deviceUid);

    /// <summary>Checks whether an archive subfolder name is already claimed by another device.</summary>
    Task<bool> IsDeviceArchiveFolderTakenByOtherAsync(string destinationRoot, string folder, string excludeUid);

    /// <summary>Migrates a device's backup records from <paramref name="oldUid"/> to <paramref name="newUid"/>.</summary>
    Task<bool> MigrateDeviceUdidAsync(string destinationRoot, string oldUid, string newUid);

    /// <summary>Synchronizes the device's <c>hardware_serial</c> column with its paired identifier.</summary>
    Task<bool> UpdateDeviceHardwareSerialAsync(string destinationRoot, string deviceUid, string serial);

    /// <summary>Gets aggregate backup session and file totals for a device.</summary>
    Task<(int TotalSessions, int TotalFiles, long TotalBytes)> GetDeviceBackupSummaryAsync(string destinationRoot, string deviceUid);
}

/// <summary>
/// Default <see cref="IArchiveDeviceRepository"/> delegating directly to <see cref="ArchiveRepository"/>.
/// </summary>
public sealed class ArchiveDeviceRepository : IArchiveDeviceRepository
{
    /// <inheritdoc />
    public Task<string?> GetDeviceArchiveFolderAsync(string destinationRoot, string deviceUid) =>
        ArchiveRepository.GetDeviceArchiveFolderAsync(destinationRoot, deviceUid);

    /// <inheritdoc />
    public Task<bool> SetDeviceArchiveFolderAsync(string destinationRoot, string deviceUid, string folder) =>
        ArchiveRepository.SetDeviceArchiveFolderAsync(destinationRoot, deviceUid, folder);

    /// <inheritdoc />
    public Task<string?> GetDeviceNameAsync(string destinationRoot, string deviceUid) =>
        ArchiveRepository.GetDeviceNameAsync(destinationRoot, deviceUid);

    /// <inheritdoc />
    public Task<string?> InferDeviceArchiveFolderFromHistoryAsync(string destinationRoot, string deviceUid) =>
        ArchiveRepository.InferDeviceArchiveFolderFromHistoryAsync(destinationRoot, deviceUid);

    /// <inheritdoc />
    public Task<bool> IsDeviceArchiveFolderTakenByOtherAsync(string destinationRoot, string folder, string excludeUid) =>
        ArchiveRepository.IsDeviceArchiveFolderTakenByOtherAsync(destinationRoot, folder, excludeUid);

    /// <inheritdoc />
    public Task<bool> MigrateDeviceUdidAsync(string destinationRoot, string oldUid, string newUid) =>
        ArchiveRepository.MigrateDeviceUdidAsync(destinationRoot, oldUid, newUid);

    /// <inheritdoc />
    public Task<bool> UpdateDeviceHardwareSerialAsync(string destinationRoot, string deviceUid, string serial) =>
        ArchiveRepository.UpdateDeviceHardwareSerialAsync(destinationRoot, deviceUid, serial);

    /// <inheritdoc />
    public Task<(int TotalSessions, int TotalFiles, long TotalBytes)> GetDeviceBackupSummaryAsync(string destinationRoot, string deviceUid) =>
        ArchiveRepository.GetDeviceBackupSummaryAsync(destinationRoot, deviceUid);
}
