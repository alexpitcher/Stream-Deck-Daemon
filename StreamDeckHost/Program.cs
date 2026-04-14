using System.Diagnostics;
using StreamDeckHost;
using StreamDeckHost.Hardware;
using StreamDeckHost.Layout;
using StreamDeckHost.Persistence;
using StreamDeckHost.Rendering;
using StreamDeckHost.Server;
using StreamDeckHost.Sessions;
using StreamDeckHost.State;

// ── Logging ───────────────────────────────────────────────────────────────────
var logPath   = Path.Combine(AppContext.BaseDirectory, "sdhost.log");
var logWriter = new StreamWriter(logPath, append: true, System.Text.Encoding.UTF8) { AutoFlush = true };
var tee       = new TeeWriter(Console.Out, logWriter);
Console.SetOut(tee);
Console.SetError(tee);

Console.WriteLine($"=== Stream Deck Host started {DateTime.Now:yyyy-MM-dd HH:mm:ss} ===");
Console.WriteLine();

// ── Config ────────────────────────────────────────────────────────────────────
var config = Config.Load();

// ── Persistence ───────────────────────────────────────────────────────────────
var persistence = new PersistenceManager(AppContext.BaseDirectory);
var settings    = persistence.LoadHostSettings();
config          = config.MergeSettings(settings);

Console.WriteLine($"PSK loaded. Port: {config.Port}  TombstoneTimeout: {config.TombstoneTimeoutSeconds}s  Ping: {config.PingIntervalSeconds}s");
Console.WriteLine();

// ── Firewall ──────────────────────────────────────────────────────────────────
EnsureFirewallRule(config.Port);

// ── Hardware ──────────────────────────────────────────────────────────────────
using var hw = new HardwareAdapter();
Console.WriteLine();

// ── State & layout ────────────────────────────────────────────────────────────
var stateStore = new StateStore();
var manifest   = persistence.LoadLayoutManifest();
var layout     = new LayoutEngine(persistence, stateStore);

// ── Rendering ─────────────────────────────────────────────────────────────────
var renderPipeline = new RenderPipeline(hw);

// ── Session management ────────────────────────────────────────────────────────
using var sessions = new SessionManager(
    config, hw, stateStore, layout, renderPipeline, persistence, manifest);

// ── Cancellation ──────────────────────────────────────────────────────────────
var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    Console.WriteLine("\nShutting down...");
    cts.Cancel();
};

// ── Server ────────────────────────────────────────────────────────────────────
var server = new HostServer(config, sessions);

try
{
    await server.RunAsync(cts.Token);
}
catch (OperationCanceledException) { }

Console.WriteLine("Goodbye.");
await logWriter.DisposeAsync();
return 0;

// ── Firewall helper ───────────────────────────────────────────────────────────
static void EnsureFirewallRule(int port)
{
    const string name = "Stream Deck Daemon";
    Run("netsh", $"advfirewall firewall delete rule name=\"{name}\"");
    var result = Run("netsh", $"advfirewall firewall add rule name=\"{name}\" dir=in action=allow protocol=TCP localport={port} profile=any");
    Console.WriteLine(result == 0
        ? $"Firewall rule '{name}' set for port {port}."
        : $"WARN: Could not set firewall rule (exit {result}). You may need to allow port {port} manually.");
    Console.WriteLine();
}

static int Run(string exe, string args)
{
    var p = Process.Start(new ProcessStartInfo(exe, args)
    {
        CreateNoWindow         = true,
        UseShellExecute        = false,
        RedirectStandardOutput = true,
        RedirectStandardError  = true,
    });
    p?.WaitForExit();
    return p?.ExitCode ?? -1;
}

// ── TeeWriter ─────────────────────────────────────────────────────────────────
sealed class TeeWriter(TextWriter a, TextWriter b) : TextWriter
{
    public override System.Text.Encoding Encoding => a.Encoding;
    public override void Write(char value)          { a.Write(value);     b.Write(value); }
    public override void Write(string? value)       { a.Write(value);     b.Write(value); }
    public override void WriteLine(string? value)   { a.WriteLine(value); b.WriteLine(value); }
    public override void WriteLine()                { a.WriteLine();      b.WriteLine(); }
    public override void Flush()                    { a.Flush();          b.Flush(); }
    protected override void Dispose(bool disposing) { if (disposing) { a.Dispose(); b.Dispose(); } base.Dispose(disposing); }
}
