using System.Text.Json.Serialization;

namespace StreamDeckHost.Persistence.Models;

/// <summary>
/// Persisted slot assignments. Stored in layout-manifest.json alongside the executable.
/// Only host-owned facts (client_id, button_id, slot). Never stores labels or images.
/// </summary>
internal sealed class LayoutManifest
{
    [JsonPropertyName("schema_version")]
    public int SchemaVersion { get; set; } = 1;

    [JsonPropertyName("assignments")]
    public List<ManifestEntry> Assignments { get; set; } = new();
}

internal sealed class ManifestEntry
{
    [JsonPropertyName("client_id")]
    public string ClientId { get; set; } = "";

    [JsonPropertyName("button_id")]
    public string ButtonId { get; set; } = "";

    [JsonPropertyName("slot")]
    public int Slot { get; set; }
}
