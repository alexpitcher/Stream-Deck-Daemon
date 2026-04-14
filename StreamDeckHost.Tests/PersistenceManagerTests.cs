using StreamDeckHost.Persistence;
using StreamDeckHost.Persistence.Models;

namespace StreamDeckHost.Tests;

public class PersistenceManagerTests : IDisposable
{
    private readonly string _dir;

    public PersistenceManagerTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), $"sdhost_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_dir);
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    // ── HostSettings ──────────────────────────────────────────────────────────

    [Fact]
    public void LoadHostSettings_MissingFile_WritesAndReturnsDefaults()
    {
        var pm = new PersistenceManager(_dir);
        var settings = pm.LoadHostSettings();

        Assert.Equal(1,  settings.SchemaVersion);
        Assert.Equal(30, settings.TombstoneTimeoutSeconds);
        Assert.Equal(10, settings.PingIntervalSeconds);
        Assert.Equal(5,  settings.PingTimeoutSeconds);
        Assert.True(File.Exists(Path.Combine(_dir, "host-settings.json")));
    }

    [Fact]
    public void HostSettings_RoundTrip()
    {
        var pm = new PersistenceManager(_dir);
        var original = new HostSettings
        {
            SchemaVersion           = 1,
            TombstoneTimeoutSeconds = 60,
            PingIntervalSeconds     = 15,
            PingTimeoutSeconds      = 8,
        };
        pm.SaveHostSettings(original);

        var loaded = pm.LoadHostSettings();
        Assert.Equal(60, loaded.TombstoneTimeoutSeconds);
        Assert.Equal(15, loaded.PingIntervalSeconds);
        Assert.Equal(8,  loaded.PingTimeoutSeconds);
    }

    [Fact]
    public void HostSettings_SchemaVersionTooHigh_ReturnsDefaults()
    {
        var path = Path.Combine(_dir, "host-settings.json");
        File.WriteAllText(path, """{"schema_version":99,"tombstone_timeout_seconds":999}""");

        var pm      = new PersistenceManager(_dir);
        var loaded  = pm.LoadHostSettings();

        Assert.Equal(30, loaded.TombstoneTimeoutSeconds); // default, not 999
    }

    [Fact]
    public void HostSettings_AtomicWrite_NoTmpFileLeft()
    {
        var pm = new PersistenceManager(_dir);
        pm.SaveHostSettings(HostSettings.Defaults());

        var tmpFile = Path.Combine(_dir, "host-settings.json.tmp");
        Assert.False(File.Exists(tmpFile));
    }

    // ── LayoutManifest ────────────────────────────────────────────────────────

    [Fact]
    public void LoadLayoutManifest_MissingFile_ReturnsEmpty()
    {
        var pm       = new PersistenceManager(_dir);
        var manifest = pm.LoadLayoutManifest();

        Assert.NotNull(manifest);
        Assert.Empty(manifest.Assignments);
    }

    [Fact]
    public void LayoutManifest_RoundTrip()
    {
        var pm = new PersistenceManager(_dir);
        var manifest = new LayoutManifest
        {
            Assignments = new List<ManifestEntry>
            {
                new() { ClientId = "mac-1", ButtonId = "btn_mute", Slot = 0 },
                new() { ClientId = "mac-1", ButtonId = "btn_rec",  Slot = 1 },
            }
        };
        pm.SaveLayoutManifest(manifest);

        var loaded = pm.LoadLayoutManifest();
        Assert.Equal(2, loaded.Assignments.Count);
        Assert.Equal("btn_mute", loaded.Assignments[0].ButtonId);
        Assert.Equal(0, loaded.Assignments[0].Slot);
    }

    [Fact]
    public void LayoutManifest_SchemaVersionTooHigh_ReturnsEmpty()
    {
        var path = Path.Combine(_dir, "layout-manifest.json");
        File.WriteAllText(path, """{"schema_version":5,"assignments":[{"client_id":"x","button_id":"b","slot":0}]}""");

        var pm       = new PersistenceManager(_dir);
        var manifest = pm.LoadLayoutManifest();

        Assert.Empty(manifest.Assignments);
    }

    [Fact]
    public void LayoutManifest_AtomicWrite_NoTmpFileLeft()
    {
        var pm = new PersistenceManager(_dir);
        pm.SaveLayoutManifest(new LayoutManifest());

        var tmpFile = Path.Combine(_dir, "layout-manifest.json.tmp");
        Assert.False(File.Exists(tmpFile));
    }
}
