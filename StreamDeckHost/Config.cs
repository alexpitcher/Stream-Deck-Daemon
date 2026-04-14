namespace StreamDeckHost;

/// <summary>
/// Runtime configuration read from environment variables at startup.
/// </summary>
internal sealed class Config
{
    /// <summary>Pre-shared token clients must present in Identify.</summary>
    public string Psk { get; }

    /// <summary>TCP port the WebSocket server listens on. Default: 8765.</summary>
    public int Port { get; }

    private Config(string psk, int port)
    {
        Psk = psk;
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
}
