using PicHarbor.Core.Organize;
using PicHarbor.Core.Storage;
using Xunit;

namespace PicHarbor.Tests;

public sealed class DaySchemeAndSharedPrefsTests
{
    [Fact]
    public void OrganizeScheme_Day_ParsesAndFormatsToYyyyMmDd()
    {
        Assert.Equal(OrganizeScheme.Day, OrganizeSchemes.Parse("day"));
        Assert.Equal(OrganizeScheme.Day, OrganizeSchemes.TryParse("DAY"));
        Assert.Equal("day", OrganizeSchemes.ToToken(OrganizeScheme.Day));
        Assert.Contains("day", OrganizeSchemes.AllTokens);

        var organizer = new DateFolderOrganizer();
        string rel = organizer.GetRelativeDestination("IMG_0001.JPG", new DateTime(2026, 12, 2, 10, 30, 0), OrganizeScheme.Day);
        Assert.Equal(Path.Combine("2026-12-02", "IMG_0001.JPG"), rel);

        string withDev = organizer.GetRelativeDestination("IMG_0001.JPG", new DateTime(2026, 12, 2), OrganizeScheme.Day, "iPhone 15");
        Assert.Equal(Path.Combine("iPhone 15", "2026-12-02", "IMG_0001.JPG"), withDev);
    }

    [Fact]
    public void SharedPreferencesStore_MigratesLegacyWpfAndServerWithNewerWins()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "picharbor-prefs-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string prefsPath = Path.Combine(tempDir, "preferences.json");
            string wpfPath = Path.Combine(tempDir, "config.json");
            string srvPath = Path.Combine(tempDir, "server-settings.json");

            File.WriteAllText(wpfPath, """
                {
                  "SelectedScheme": "day (YYYY-MM-DD)",
                  "GooglePhotosThreads": 5,
                  "IdleLockMinutes": 10,
                  "ReadTimeoutSeconds": 45,
                  "GooglePhotosProxy": "http://127.0.0.1:7890"
                }
                """);
            File.SetLastWriteTimeUtc(wpfPath, DateTime.UtcNow.AddMinutes(-10));

            File.WriteAllText(srvPath, """
                {
                  "googlePhotosProxy": "",
                  "preferences": {
                    "organizeScheme": "year",
                    "googlePhotosThreads": 4,
                    "wirelessReceiveEnabled": false
                  }
                }
                """);
            File.SetLastWriteTimeUtc(srvPath, DateTime.UtcNow);

            var store = new SharedPreferencesStore(prefsPath, wpfPath, srvPath);
            SharedPreferences loaded = store.Load();

            // Newer server file wins on conflicting keys, while non-empty WPF proxy fills empty server default.
            Assert.Equal("year", loaded.OrganizeScheme);
            Assert.Equal(4, loaded.GooglePhotosThreads);
            Assert.False(loaded.WirelessReceiveEnabled);
            Assert.Equal("http://127.0.0.1:7890", loaded.GooglePhotosProxy);
            Assert.True(File.Exists(prefsPath));

            // Subsequent update persists atomically and clamps values.
            SharedPreferences updated = store.Update(p => p with { OrganizeScheme = "day", ReadTimeoutSeconds = 999 });
            Assert.Equal("day", updated.OrganizeScheme);
            Assert.Equal(120, updated.ReadTimeoutSeconds);
            Assert.Equal("day", store.Load().OrganizeScheme);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }
}
