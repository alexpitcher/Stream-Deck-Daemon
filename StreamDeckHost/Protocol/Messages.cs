using System.Text.Json;
using System.Text.Json.Serialization;

namespace StreamDeckHost.Protocol;

// ── Shared types ──────────────────────────────────────────────────────────────

/// <summary>Hardware facts included in IdentifyAck payload.</summary>
internal sealed record DeckInfo(
    [property: JsonPropertyName("key_count")] int    KeyCount,
    [property: JsonPropertyName("model")]     string Model);

/// <summary>One action entry in a RegisterActions payload.</summary>
internal sealed record ActionEntry(
    [property: JsonPropertyName("button_id")]      string  ButtonId,
    [property: JsonPropertyName("label")]          string  Label,
    [property: JsonPropertyName("image_base64")]   string? ImageBase64     = null,
    [property: JsonPropertyName("preferred_slot")] int?    PreferredSlot   = null);

/// <summary>One slot assignment entry in an AssignmentUpdate payload.</summary>
internal sealed record AssignmentEntry(
    [property: JsonPropertyName("button_id")] string ButtonId,
    [property: JsonPropertyName("slot")]      int    Slot,
    [property: JsonPropertyName("page")]      int    Page = 0);

// ── Inbound payload records ───────────────────────────────────────────────────

internal sealed record IdentifyPayload(
    [property: JsonPropertyName("token")] string Token);

internal sealed record RegisterActionsPayload(
    [property: JsonPropertyName("actions")] ActionEntry[] Actions);

internal sealed record StateUpdatePayload(
    [property: JsonPropertyName("button_id")]    string  ButtonId,
    [property: JsonPropertyName("label")]        string? Label       = null,
    [property: JsonPropertyName("image_base64")] string? ImageBase64 = null);

// ── Outbound payload records ──────────────────────────────────────────────────

internal sealed record IdentifyAckPayload(
    [property: JsonPropertyName("status")]             string    Status,
    [property: JsonPropertyName("hardware_connected")] bool      HardwareConnected,
    [property: JsonPropertyName("deck")]    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DeckInfo? Deck,
    [property: JsonPropertyName("message")][property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string?   Message = null);

internal sealed record AssignmentUpdatePayload(
    [property: JsonPropertyName("assignments")] AssignmentEntry[] Assignments);

internal sealed record ActionTriggeredPayload(
    [property: JsonPropertyName("button_id")] string ButtonId);

internal sealed record ErrorPayload(
    [property: JsonPropertyName("code")]    string Code,
    [property: JsonPropertyName("message")] string Message);

// ── Outbound envelope ─────────────────────────────────────────────────────────

/// <summary>
/// Canonical wire envelope for all host-sent messages:
/// { "v":1, "type":"...", "client_id":"...", "req_id":"...", "payload":{} }
/// </summary>
internal sealed record OutboundEnvelope<TPayload>(
    [property: JsonPropertyName("v")]       int      V,
    [property: JsonPropertyName("type")]    string   Type,
    [property: JsonPropertyName("client_id")][property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string?  ClientId,
    [property: JsonPropertyName("req_id")]  [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string?  ReqId,
    [property: JsonPropertyName("payload")] TPayload Payload);

// ── Parsed inbound message ────────────────────────────────────────────────────

/// <summary>
/// Result of parsing an inbound message.
/// Envelope fields (v, type, client_id, req_id) plus a typed Payload object.
/// Payload is null when type is unrecognised.
/// </summary>
internal sealed record ParsedMessage(
    int?    V,
    string  Type,
    string? ClientId,
    string? ReqId,
    object? Payload);

// ── Factory helpers ───────────────────────────────────────────────────────────

internal static class Msg
{
    public const string ErrAuthFailed      = "auth_failed";
    public const string ErrUnknownType     = "unknown_type";
    public const string ErrParseError      = "parse_error";
    public const string ErrSuperseded      = "superseded";
    public const string ErrInvalidRequest  = "invalid_request";

    public static string IdentifyAck(
        string  clientId,
        string  status,
        bool    hardwareConnected = false,
        int     keyCount          = 0,
        string  model             = "",
        string? message           = null) =>
        Wrap("IdentifyAck", clientId, null,
            new IdentifyAckPayload(
                status,
                hardwareConnected,
                status == "ok" ? new DeckInfo(keyCount, model) : null,
                message));

    public static string AssignmentUpdate(string clientId, AssignmentEntry[] assignments) =>
        Wrap("AssignmentUpdate", clientId, null, new AssignmentUpdatePayload(assignments));

    public static string ActionTriggered(string clientId, string buttonId) =>
        Wrap("ActionTriggered", clientId, null, new ActionTriggeredPayload(buttonId));

    /// <param name="clientId">May be null when client identity is not yet known (e.g. auth failure).</param>
    /// <param name="reqId">Echo the inbound req_id for correlation, or null.</param>
    public static string Error(string? clientId, string? reqId, string code, string message) =>
        Wrap("Error", clientId, reqId, new ErrorPayload(code, message));

    private static string Wrap<T>(string type, string? clientId, string? reqId, T payload) =>
        JsonSerializer.Serialize(new OutboundEnvelope<T>(1, type, clientId, reqId, payload));
}

// ── Parser ────────────────────────────────────────────────────────────────────

internal static class MessageParser
{
    private static readonly JsonSerializerOptions _opts = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    /// <summary>
    /// Parse the canonical envelope:
    ///   { "v":1, "type":"...", "client_id":"...", "req_id":"...", "payload":{} }
    ///
    /// Returns null if "type" is missing.
    /// Returns ParsedMessage with Payload=null if type is unrecognised.
    /// Throws on malformed JSON (caller sends parse_error).
    /// </summary>
    public static ParsedMessage? Parse(string json)
    {
        using var doc  = JsonDocument.Parse(json);
        var       root = doc.RootElement;

        if (!root.TryGetProperty("type", out var typeProp))
            return null;

        var type     = typeProp.GetString() ?? "";
        var clientId = root.TryGetProperty("client_id", out var cProp) ? cProp.GetString() : null;
        var reqId    = root.TryGetProperty("req_id",    out var rProp) ? rProp.GetString() : null;
        var v        = root.TryGetProperty("v",         out var vProp) && vProp.ValueKind == JsonValueKind.Number
                       ? (int?)vProp.GetInt32() : null;

        // payload is required per spec; tolerate absence (treat as {}) for resilience.
        var payloadJson = root.TryGetProperty("payload", out var pProp)
            ? pProp.GetRawText()
            : "{}";

        object? payload = type switch
        {
            "Identify"        => JsonSerializer.Deserialize<IdentifyPayload>(payloadJson, _opts),
            "RegisterActions" => JsonSerializer.Deserialize<RegisterActionsPayload>(payloadJson, _opts),
            "StateUpdate"     => JsonSerializer.Deserialize<StateUpdatePayload>(payloadJson, _opts),
            _                 => null,
        };

        return new ParsedMessage(v, type, clientId, reqId, payload);
    }
}
