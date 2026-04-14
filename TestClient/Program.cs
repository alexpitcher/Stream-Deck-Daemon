// Minimal Phase 2A test client — exercises the canonical envelope format.
// Usage: dotnet run --project TestClient [host] [port]
// Token: read from SDHOST_PSK env var.

using System.Drawing;
using System.Drawing.Imaging;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

var host     = args.ElementAtOrDefault(0) ?? "localhost";
var port     = args.ElementAtOrDefault(1) ?? "8765";
var token    = Environment.GetEnvironmentVariable("SDHOST_PSK") ?? "secret";
var clientId = "test-client-1";
var url      = new Uri($"ws://{host}:{port}/");

Console.WriteLine("=== Stream Deck Test Client ===");
Console.WriteLine($"Connecting to {url} ...");

using var ws  = new ClientWebSocket();
using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

await ws.ConnectAsync(url, cts.Token);
Console.WriteLine("Connected.");

// ── helpers ──────────────────────────────────────────────────────────────────

// Send a message using the canonical envelope:
//   { "v":1, "type":"...", "client_id":"...", "payload":{} }
async Task Send(string type, object payload, string? reqId = null)
{
    var envelope = new
    {
        v         = 1,
        type,
        client_id = clientId,
        req_id    = reqId,
        payload,
    };
    var json  = JsonSerializer.Serialize(envelope);
    var bytes = Encoding.UTF8.GetBytes(json);
    await ws.SendAsync(bytes, WebSocketMessageType.Text, true, cts.Token);
    Console.WriteLine(json.Length > 140 ? $"  → {json[..140]}…" : $"  → {json}");
}

async Task<string?> Receive()
{
    var buf = new byte[64 * 1024];
    using var ms = new MemoryStream();
    WebSocketReceiveResult result;
    do
    {
        result = await ws.ReceiveAsync(buf, cts.Token);
        if (result.MessageType == WebSocketMessageType.Close) return null;
        if (result.MessageType == WebSocketMessageType.Text)
            ms.Write(buf, 0, result.Count);
    }
    while (!result.EndOfMessage);
    return ms.Length == 0 ? null : Encoding.UTF8.GetString(ms.ToArray());
}

// ── generate a test image (red recording dot) ─────────────────────────────────

static string MakeRecImage()
{
    using var bmp = new Bitmap(72, 72);
    using var g   = Graphics.FromImage(bmp);
    g.Clear(Color.FromArgb(20, 30, 60));
    g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
    g.FillEllipse(Brushes.Red, 16, 16, 40, 40);
    using var font   = new Font("Segoe UI", 9f, FontStyle.Bold, GraphicsUnit.Point);
    using var format = new StringFormat { Alignment = StringAlignment.Center };
    g.DrawString("REC", font, Brushes.White, new RectangleF(0, 56, 72, 14), format);
    using var ms = new MemoryStream();
    bmp.Save(ms, ImageFormat.Png);
    return Convert.ToBase64String(ms.ToArray());
}

var recImage = MakeRecImage();

// ── 1. Identify ───────────────────────────────────────────────────────────────

await Send("Identify", new { token });

// ── receive loop ──────────────────────────────────────────────────────────────

bool mutedOnce = false;

try
{
    while (!cts.Token.IsCancellationRequested)
    {
        var raw = await Receive();
        if (raw is null) { Console.WriteLine("Server closed connection."); break; }

        Console.WriteLine($"  ← {raw}");

        var doc     = JsonNode.Parse(raw);
        var msgType = doc?["type"]?.GetValue<string>();
        var payload = doc?["payload"];

        switch (msgType)
        {
            case "IdentifyAck":
                if (payload?["status"]?.GetValue<string>() == "ok")
                {
                    var keyCount = payload?["deck"]?["key_count"];
                    var model    = payload?["deck"]?["model"];
                    Console.WriteLine($"Authenticated. Hardware: {model} ({keyCount} keys)");

                    await Send("RegisterActions", new
                    {
                        actions = new object[]
                        {
                            new { button_id = "btn_mute", label = "Mute" },
                            new { button_id = "btn_rec",  label = "Rec", image_base64 = recImage },
                            new { button_id = "btn_stop", label = "Stop" },
                        }
                    });
                }
                else
                {
                    Console.WriteLine($"Auth failed: {payload?["message"]}");
                    return 1;
                }
                break;

            case "AssignmentUpdate":
                foreach (var a in payload?["assignments"]?.AsArray() ?? [])
                    Console.WriteLine($"  Assignment: {a?["button_id"]} → slot {a?["slot"]}");
                break;

            case "ActionTriggered":
                var buttonId = payload?["button_id"]?.GetValue<string>() ?? "";
                Console.WriteLine($"ActionTriggered: {buttonId}");

                if (buttonId == "btn_mute" && !mutedOnce)
                {
                    mutedOnce = true;
                    await Send("StateUpdate", new { button_id = "btn_mute", label = "MUTED" });
                }
                break;

            case "Error":
                Console.WriteLine($"Error: {payload?["code"]} — {payload?["message"]}");
                if (payload?["code"]?.GetValue<string>() == "superseded")
                    return 1;
                break;
        }
    }
}
catch (OperationCanceledException) { }

Console.WriteLine("Disconnected.");
return 0;
