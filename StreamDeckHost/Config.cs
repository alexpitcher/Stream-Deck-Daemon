namespace StreamDeckHost;

/// <summary>
/// Runtime configuration. Env vars take priority; host-settings.json fills any unset values.
/// </summary>
internal sealed class Config
{
    /// <summary>Pre-shared token clients must present in Identify.</summary>
    public string Psk { get; }

    /// <summary>TCP port the WebSocket server listens on. Default: 8765.</summary>
    public int Port { get; }

    /// <summary>Seconds before a tombstoned client's slots are released. Default: 30.</summary>
    public int TombstoneTimeoutSeconds { get; init; } = 30;

    /// <summary>Seconds between WebSocket Ping frames. Default: 10.</summary>
    public int PingIntervalSeconds { get; init; } = 10;

    /// <summary>Seconds to wait for a Pong before treating the client as abruptly disconnected. Default: 5.</summary>
    public int PingTimeoutSeconds { get; init; } = 5;

    private Config(string psk, int port)
    {
        Psk  = psk;
        Port = port;
    }

    /// <summary>
    /// Load config from environment variables.
    /// Exits the process with a clear message if required values are missing.
    /// </summary>
    public static Config Load()
    {
        var psk = Environment.GetEnvironmentVariable("SDHOST_PSK");
        if (string.IsNullOrWhiteSpace(psk))
        {
            Console.Error.WriteLine("ERROR: SDHOST_PSK environment variable is not set.");
            Console.Error.WriteLine("  Set it to a secret token shared with your client.");
            Console.Error.WriteLine("  Example: set SDHOST_PSK=mysecret  (Windows)");
            Console.Error.WriteLine("           export SDHOST_PSK=mysecret  (bash)");
            Environment.Exit(1);
        }

        var portStr = Environment.GetEnvironmentVariable("SDHOST_PORT");
        int port = 8765;
        if (!string.IsNullOrEmpty(portStr) && !int.TryParse(portStr, out port))
        {
            Console.Error.WriteLine($"ERROR: SDHOST_PORT value '{portStr}' is not a valid integer.");
            Environment.Exit(1);
        }

        return new Config(psk!.Trim(), port);
    }

    /// <summary>
    /// Apply values from <paramref name="settings"/> for any field not already overridden by env vars.
    /// Returns a new Config with the merged values.
    /// </summary>
    public Config MergeSettings(Persistence.Models.HostSettings settings)
    {
        return new Config(Psk, Port)
        {
            TombstoneTimeoutSeconds = settings.TombstoneTimeoutSeconds,
            PingIntervalSeconds     = settings.PingIntervalSeconds,
            PingTimeoutSeconds      = settings.PingTimeoutSeconds,
        };
    }
}
