using System.Text;
using System.Text.Json;
using StreamDeckHost.Persistence.Models;

namespace StreamDeckHost.Persistence;

/// <summary>
/// Loads and saves host-settings.json and layout-manifest.json.
/// All writes use an atomic write-rename pattern (write to .tmp, then File.Move).
/// schema_version > 1 is treated as an unknown future format: logged and ignored.
/// </summary>
internal sealed class PersistenceManager
{
    private static readonly JsonSerializerOptions _opts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    private readonly string _settingsPath;
    private readonly string _manifestPath;

    public PersistenceManager(string baseDir)
    {
        _settingsPath = Path.Combine(baseDir, "host-settings.json");
        _manifestPath = Path.Combine(baseDir, "layout-manifest.json");
    }

    // ── Host settings ─────────────────────────────────────────────────────────

    public HostSettings LoadHostSettings()
    {
        if (!File.Exists(_settingsPath))
        {
            var defaults = HostSettings.Defaults();
            SaveHostSettings(defaults);
            return defaults;
        }

        try
        {
            var json     = File.ReadAllText(_settingsPath, Encoding.UTF8);
            var settings = JsonSerializer.Deserialize<HostSettings>(json, _opts);
            if (settings is null) throw new InvalidDataException("Null deserialization result");

            if (settings.SchemaVersion > 1)
            {
                Console.WriteLine($"WARN: host-settings.json has schema_version={settings.SchemaVersion} (expected 1). Using defaults.");
                return HostSettings.Defaults();
            }

            return settings;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"WARN: Could not load host-settings.json ({ex.Message}). Using defaults.");
            return HostSettings.Defaults();
        }
    }

    public void SaveHostSettings(HostSettings settings)
    {
        AtomicWrite(_settingsPath, JsonSerializer.Serialize(settings, _opts));
    }

    // ── Layout manifest ───────────────────────────────────────────────────────

    public LayoutManifest LoadLayoutManifest()
    {
        if (!File.Exists(_manifestPath))
            return new LayoutManifest();

        try
        {
            var json     = File.ReadAllText(_manifestPath, Encoding.UTF8);
            var manifest = JsonSerializer.Deserialize<LayoutManifest>(json, _opts);
            if (manifest is null) throw new InvalidDataException("Null deserialization result");

            if (manifest.SchemaVersion > 1)
            {
                Console.WriteLine($"WARN: layout-manifest.json has schema_version={manifest.SchemaVersion} (expected 1). Ignoring.");
                return new LayoutManifest();
            }

            return manifest;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"WARN: Could not load layout-manifest.json ({ex.Message}). Starting fresh.");
            return new LayoutManifest();
        }
    }

    public void SaveLayoutManifest(LayoutManifest manifest)
    {
        AtomicWrite(_manifestPath, JsonSerializer.Serialize(manifest, _opts));
    }

    // ── Atomic write ──────────────────────────────────────────────────────────

    private static void AtomicWrite(string path, string json)
    {
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, json, Encoding.UTF8);
        File.Move(tmp, path, overwrite: true);
    }
}
