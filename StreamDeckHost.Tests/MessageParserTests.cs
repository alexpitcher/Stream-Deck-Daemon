using StreamDeckHost.Protocol;

namespace StreamDeckHost.Tests;

public class MessageParserTests
{
    // ── Identify ──────────────────────────────────────────────────────────────

    [Fact]
    public void Parse_Identify_ReturnsCorrectEnvelopeAndPayload()
    {
        var json   = """{"v":1,"type":"Identify","client_id":"test-1","payload":{"token":"secret"}}""";
        var result = MessageParser.Parse(json);

        Assert.NotNull(result);
        Assert.Equal("Identify", result.Type);
        Assert.Equal("test-1",   result.ClientId);
        Assert.Equal(1,          result.V);

        var payload = Assert.IsType<IdentifyPayload>(result.Payload);
        Assert.Equal("secret", payload.Token);
    }

    [Fact]
    public void Parse_Identify_ClientIdFromEnvelope_NotPayload()
    {
        // client_id is an envelope field, not inside payload.
        var json   = """{"type":"Identify","client_id":"mac-1","payload":{"token":"tok"}}""";
        var result = MessageParser.Parse(json);

        Assert.NotNull(result);
        Assert.Equal("mac-1", result.ClientId);
        var payload = Assert.IsType<IdentifyPayload>(result.Payload);
        Assert.Equal("tok", payload.Token);
    }

    // ── RegisterActions ───────────────────────────────────────────────────────

    [Fact]
    public void Parse_RegisterActions_ReturnsPayload()
    {
        var json = """
            {
              "v":1,"type":"RegisterActions","client_id":"c1",
              "payload":{"actions":[{"button_id":"btn_a","label":"A"}]}
            }
            """;
        var result = MessageParser.Parse(json);

        Assert.NotNull(result);
        var payload = Assert.IsType<RegisterActionsPayload>(result.Payload);
        Assert.Single(payload.Actions);
        Assert.Equal("btn_a", payload.Actions[0].ButtonId);
    }

    // ── StateUpdate ───────────────────────────────────────────────────────────

    [Fact]
    public void Parse_StateUpdate_ReturnsPayload()
    {
        var json   = """{"type":"StateUpdate","client_id":"c1","payload":{"button_id":"btn_a","label":"Active"}}""";
        var result = MessageParser.Parse(json);

        Assert.NotNull(result);
        var payload = Assert.IsType<StateUpdatePayload>(result.Payload);
        Assert.Equal("btn_a",  payload.ButtonId);
        Assert.Equal("Active", payload.Label);
    }

    // ── Edge cases ────────────────────────────────────────────────────────────

    [Fact]
    public void Parse_UnknownType_ReturnsNullPayload()
    {
        var json   = """{"v":1,"type":"SomeFutureMessage","client_id":"c1","payload":{"data":"x"}}""";
        var result = MessageParser.Parse(json);

        Assert.NotNull(result);
        Assert.Equal("SomeFutureMessage", result.Type);
        Assert.Null(result.Payload);   // unknown type → null payload
    }

    [Fact]
    public void Parse_MissingTypeField_ReturnsNull()
    {
        var json   = """{"client_id":"x","payload":{"token":"y"}}""";
        var result = MessageParser.Parse(json);
        Assert.Null(result);
    }

    [Fact]
    public void Parse_MissingPayload_ToleratesAndUsesEmptyObject()
    {
        // payload is technically required but we tolerate its absence.
        var json   = """{"type":"Identify","client_id":"c1"}""";
        var result = MessageParser.Parse(json);

        Assert.NotNull(result);
        // IdentifyPayload.Token will be null (empty payload), but no exception thrown.
    }

    [Fact]
    public void Parse_UnknownTopLevelFields_Ignored()
    {
        var json   = """{"v":1,"type":"Identify","client_id":"c1","req_id":"r1","extra":"ignored","payload":{"token":"t"}}""";
        var result = MessageParser.Parse(json);

        Assert.NotNull(result);
        Assert.Equal("c1", result.ClientId);
        Assert.Equal("r1", result.ReqId);
        var payload = Assert.IsType<IdentifyPayload>(result.Payload);
        Assert.Equal("t", payload.Token);
    }

    [Fact]
    public void Parse_ReqId_Preserved()
    {
        var json   = """{"type":"StateUpdate","client_id":"c1","req_id":"req-42","payload":{"button_id":"b"}}""";
        var result = MessageParser.Parse(json);

        Assert.NotNull(result);
        Assert.Equal("req-42", result.ReqId);
    }

    [Fact]
    public void Parse_InvalidJson_Throws()
    {
        Assert.ThrowsAny<System.Text.Json.JsonException>(() =>
            MessageParser.Parse("not-json"));
    }
}
