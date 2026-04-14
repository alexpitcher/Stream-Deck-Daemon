using System.Text.Json;
using System.Text.Json.Serialization;

namespace StreamDeckHost.Protocol;

// ── Wire records ─────────────────────────────────────────────────────────────
// All properties use snake_case to match the JSON wire format.

/// <summary>Client → Host: first message on a new connection.</summary>
internal sealed record IdentifyMsg(
    [property: JsonPropertyName("type")]      string Type,
    [property: JsonPropertyName("client_id")] string ClientId,
    [property: JsonPropertyName("token")]     string Token);

/// <summary>Host → Client: authentication result.</summary>
internal sealed record IdentifyAckMsg(
    [property: JsonPropertyName("type")]    string Type,
    [property: JsonPropertyName("status")]  string Status,           // "ok" | "error"
    [property: JsonPropertyName("message")] string? Message = null);

/// <summary>One entry in a RegisterActions payload.</summary>
internal sealed record ActionEntry(
    [property: JsonPropertyName("button_id")]    string  ButtonId,
    [property: JsonPropertyName("label")]        string  Label,
    [property: JsonPropertyName("image_base64")] string? ImageBase64 = null);

/// <summary>Client → Host: register buttons the client owns.</summary>
internal sealed record RegisterActionsMsg(
    [property: JsonPropertyName("type")]    string Type,
    [property: JsonPropertyName("actions")] ActionEntry[] Actions);

/// <summary>One entry in an AssignmentUpdate payload.</summary>
internal sealed record AssignmentEntry(
    [property: JsonPropertyName("button_id")] string ButtonId,
    [property: JsonPropertyName("slot")]      int    Slot);

/// <summary>Host → Client: physical slot assignments for registered buttons.</summary>
internal sealed record AssignmentUpdateMsg(
    [property: JsonPropertyName("type")]        string           Type,
    [property: JsonPropertyName("assignments")] AssignmentEntry[] Assignments);

/// <summary>Host → Client: a physical key was pressed.</summary>
internal sealed record ActionTriggeredMsg(
    [property: JsonPropertyName("type")]      string Type,
    [property: JsonPropertyName("client_id")] string ClientId,
    [property: JsonPropertyName("button_id")] string ButtonId);

/// <summary>Client → Host: update the visual of a registered button.</summary>
internal sealed record StateUpdateMsg(
    [property: JsonPropertyName("type")]         string  Type,
    [property: JsonPropertyName("button_id")]    string  ButtonId,
    [property: JsonPropertyName("label")]        string? Label        = null,
    [property: JsonPropertyName("image_base64")] string? ImageBase64  = null);

/// <summary>Either direction: signals an error condition.</summary>
internal sealed record ErrorMsg(
    [property: JsonPropertyName("type")]    string Type,
    [property: JsonPropertyName("code")]    string Code,
    [property: JsonPropertyName("message")] string Message);

// ── Factory helpers ───────────────────────────────────────────────────────────

internal static class Msg
{
    public static string IdentifyAck(string status, string? message = null) =>
        JsonSerializer.Serialize(new IdentifyAckMsg("IdentifyAck", status, message));

    public static string AssignmentUpdate(AssignmentEntry[] assignments) =>
        JsonSerializer.Serialize(new AssignmentUpdateMsg("AssignmentUpdate", assignments));

    public static string ActionTriggered(string clientId, string buttonId) =>
        JsonSerializer.Serialize(new ActionTriggeredMsg("ActionTriggered", clientId, buttonId));

    public static string Error(string code, string message) =>
        JsonSerializer.Serialize(new ErrorMsg("Error", code, message));
}

// ── Parser ────────────────────────────────────────────────────────────────────

internal static class MessageParser
{
    private static readonly JsonSerializerOptions _opts = new()
    {
        PropertyNameCaseInsensitive = true
    };

    /// <summary>
    /// Parse a JSON string into the appropriate message record.
    /// Returns null if the type field is missing or unrecognised.
    /// </summary>
    public static object? Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("type", out var typeProp))
            return null;

        return typeProp.GetString() switch
        {
            "Identify"       => JsonSerializer.Deserialize<IdentifyMsg>(json, _opts),
            "RegisterActions"=> JsonSerializer.Deserialize<RegisterActionsMsg>(json, _opts),
            "StateUpdate"    => JsonSerializer.Deserialize<StateUpdateMsg>(json, _opts),
            _                => null
        };
    }
}
