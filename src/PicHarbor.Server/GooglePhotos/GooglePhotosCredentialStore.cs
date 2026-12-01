using System.Text;
using System.Text.Json;
using PicHarbor.AppServices.GooglePhotos;
using PicHarbor.Core.Platform;
using PicHarbor.Server.Configuration;
using PicHarbor.Server.Storage;

namespace PicHarbor.Server.GooglePhotos;

public sealed record GooglePhotosCredentialSnapshot(
    bool Connected,
    string? Email,
    string Proxy,
    string AuthData);

/// <summary>
/// Persists Google Photos credentials in <see cref="ServerOptions.ResolveDataDir"/> using
/// <see cref="PlatformServices.DataProtector"/> (DPAPI CurrentUser on Windows; owner-only <c>0600</c>
/// file under <see cref="PlatformServices.SecureDirectory"/> on macOS/Linux). Never stores credentials
/// in <c>server-settings.json</c> or plaintext config.
/// </summary>
public sealed class GooglePhotosCredentialStore
{
    public const string AuthFileName = "google-photos-auth.dat";
    public const string EmbeddedSetupUrl = "https://accounts.google.com/EmbeddedSetup";

    private sealed record PersistedAuthPayload(string AuthData, string? Email);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private readonly object sync = new();
    private readonly string authFilePath;
    private readonly ServerSettingsStore settingsStore;

    private string authData = "";
    private string? email;

    public GooglePhotosCredentialStore(ServerOptions options, ServerSettingsStore settingsStore)
    {
        this.settingsStore = settingsStore;
        authFilePath = Path.Combine(options.ResolveDataDir(), AuthFileName);
        LoadFromDisk();
    }

    public GooglePhotosCredentialSnapshot GetSnapshot()
    {
        string proxy = settingsStore.Snapshot().GooglePhotosProxy ?? "";
        lock (sync)
        {
            return new GooglePhotosCredentialSnapshot(
                Connected: !string.IsNullOrWhiteSpace(authData),
                Email: email,
                Proxy: proxy,
                AuthData: authData);
        }
    }

    public GooglePhotosCredentialSnapshot SaveAuthorized(string newAuthData, string? resolvedEmail, string? proxy = null)
    {
        string trimmedAuth = newAuthData.Trim();
        string? finalEmail = string.IsNullOrWhiteSpace(resolvedEmail)
            ? GooglePhotosScopeService.ExtractCredentialState(trimmedAuth, null).Email
            : resolvedEmail.Trim();

        lock (sync)
        {
            PersistProtected(authFilePath, new PersistedAuthPayload(trimmedAuth, finalEmail));
            authData = trimmedAuth;
            email = finalEmail;
        }

        if (proxy is not null)
        {
            SaveProxy(proxy);
        }

        return GetSnapshot();
    }

    public void SaveProxy(string proxy)
    {
        settingsStore.Update(s => s with { GooglePhotosProxy = proxy.Trim() });
    }

    public void ClearAuth()
    {
        lock (sync)
        {
            authData = "";
            email = null;
            if (File.Exists(authFilePath))
            {
                File.Delete(authFilePath);
            }
        }
    }

    private void LoadFromDisk()
    {
        if (!File.Exists(authFilePath))
        {
            return;
        }

        try
        {
            byte[] protectedBytes = File.ReadAllBytes(authFilePath);
            byte[] plainBytes = PlatformServices.DataProtector.Unprotect(protectedBytes);
            PersistedAuthPayload? payload = JsonSerializer.Deserialize<PersistedAuthPayload>(
                Encoding.UTF8.GetString(plainBytes),
                JsonOptions);

            if (payload is not null && !string.IsNullOrWhiteSpace(payload.AuthData))
            {
                authData = payload.AuthData.Trim();
                email = string.IsNullOrWhiteSpace(payload.Email)
                    ? GooglePhotosScopeService.ExtractCredentialState(authData, null).Email
                    : payload.Email.Trim();
            }
        }
        catch
        {
            // Ignore unreadable or machine-mismatched credential file; user can re-authenticate.
        }
    }

    private static void PersistProtected(string path, PersistedAuthPayload payload)
    {
        string dir = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(dir);
        PlatformServices.SecureDirectory.RestrictToCurrentUser(dir);

        byte[] plainBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload, JsonOptions));
        byte[] protectedBytes = PlatformServices.DataProtector.Protect(plainBytes);

        string tempPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllBytes(tempPath, protectedBytes);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(tempPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        File.Move(tempPath, path, overwrite: true);
    }
}
