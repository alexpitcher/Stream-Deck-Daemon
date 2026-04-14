using System.Text.Json.Serialization;

namespace StreamDeckHost.Persistence.Models;

/// <summary>
/// Persisted host configuration. Stored in host-settings.json alongside the executable.
/// </summary>
internal sealed class HostSettings
{
    [JsonPropertyName("schema_version")]
    public int SchemaVersion { get; set; } = 1;

    [JsonPropertyName("tombstone_timeout_seconds")]
    public int TombstoneTimeoutSeconds { get; set; } = 30;

    [JsonPropertyName("ping_interval_seconds")]
    public int PingIntervalSeconds { get; set; } = 10;

    [JsonPropertyName("ping_timeout_seconds")]
    public int PingTimeoutSeconds { get; set; } = 5;

    public static HostSettings Defaults() => new();
}
