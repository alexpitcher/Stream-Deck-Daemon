// Minimal Phase 1 test client — exercises text labels AND image rendering.
// Usage: dotnet run --project TestClient [host] [port]
// Token: read from SDHOST_PSK env var.

using System.Drawing;
using System.Drawing.Imaging;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

var host  = args.ElementAtOrDefault(0) ?? "localhost";
var port  = args.ElementAtOrDefault(1) ?? "8765";
var token = Environment.GetEnvironmentVariable("SDHOST_PSK") ?? "secret";
var url   = new Uri($"ws://{host}:{port}/");

Console.WriteLine("=== Stream Deck Test Client ===");
Console.WriteLine($"Connecting to {url} ...");

using var ws  = new ClientWebSocket();
using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

await ws.ConnectAsync(url, cts.Token);
Console.WriteLine("Connected.");

// ── helpers ──────────────────────────────────────────────────────────────────

async Task Send(object payload)
{
    var json  = JsonSerializer.Serialize(payload);
    var bytes = Encoding.UTF8.GetBytes(json);
    await ws.SendAsync(bytes, WebSocketMessageType.Text, true, cts.Token);
    // Truncate long messages (image payloads) in the log.
    Console.WriteLine(json.Length > 120 ? $"  → {json[..120]}…" : $"  → {json}");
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

// ── generate a test image (red recording dot on dark background) ──────────────

static string MakeRecImage()
{
    using var bmp = new Bitmap(72, 72);
    using var g   = Graphics.FromImage(bmp);
    g.Clear(Color.FromArgb(20, 30, 60));
    g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
    // Red recording dot
    g.FillEllipse(Brushes.Red, 16, 16, 40, 40);
    // White "REC" text below
    using var font   = new Font("Segoe UI", 9f, FontStyle.Bold, GraphicsUnit.Point);
    using var format = new StringFormat { Alignment = StringAlignment.Center };
    g.DrawString("REC", font, Brushes.White, new RectangleF(0, 56, 72, 14), format);

    using var ms = new MemoryStream();
    bmp.Save(ms, ImageFormat.Png);
    return Convert.ToBase64String(ms.ToArray());
}

var recImage = MakeRecImage();

// ── 1. Identify ───────────────────────────────────────────────────────────────

await Send(new { type = "Identify", client_id = "test-client-1", token });

// ── receive loop ──────────────────────────────────────────────────────────────

bool mutedOnce = false;

try
{
    while (!cts.Token.IsCancellationRequested)
    {
        var raw = await Receive();
        if (raw is null) { Console.WriteLine("Server closed connection."); break; }

        Console.WriteLine($"  ← {raw}");

        var doc  = JsonNode.Parse(raw);
        var type = doc?["type"]?.GetValue<string>();

        switch (type)
        {
            case "IdentifyAck":
                if (doc?["status"]?.GetValue<string>() == "ok")
                {
                    Console.WriteLine("Authenticated.");
                    // btn_mute and btn_stop use text labels; btn_rec uses an image.
                    await Send(new
                    {
                        type = "RegisterActions",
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
                    Console.WriteLine($"Auth failed: {doc?["message"]}");
                    return 1;
                }
                break;

            case "AssignmentUpdate":
                foreach (var a in doc?["assignments"]?.AsArray() ?? [])
                    Console.WriteLine($"  Assignment: {a?["button_id"]} → slot {a?["slot"]}");
                break;

            case "ActionTriggered":
                var buttonId = doc?["button_id"]?.GetValue<string>() ?? "";
                Console.WriteLine($"ActionTriggered: {buttonId}");

                if (buttonId == "btn_mute" && !mutedOnce)
                {
                    mutedOnce = true;
                    await Send(new { type = "StateUpdate", button_id = "btn_mute", label = "MUTED" });
                }
                break;

            case "Error":
                Console.WriteLine($"Error: {doc?["code"]} — {doc?["message"]}");
                break;
        }
    }
}
catch (OperationCanceledException) { }

Console.WriteLine("Disconnected.");
return 0;
