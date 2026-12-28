using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Janus.Runtime;

namespace Janus.Host;

public static class LocalAhp
{
    public const int DefaultPort = 8741;

    public static string DefaultDataDirectory { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Janus");

    public static int ResolvePort()
    {
        var raw = Environment.GetEnvironmentVariable("JANUS_AHP_PORT");
        return int.TryParse(raw, out var port) && port is > 0 and <= 65535 ? port : DefaultPort;
    }

    public static Task<LocalAhpSession> ListenOrAttachAsync(
        string dataDirectory,
        ITurnEngine engine,
        int port,
        CancellationToken cancellationToken = default,
        Func<ProviderResolution>? providers = null)
    {
        if (TryBind(port, out var listener))
        {
            return HostAsync(dataDirectory, engine, listener, port, providers);
        }

        return AttachAsync(dataDirectory, port, cancellationToken, engine is CompositeTurnEngine { IsScripted: true });
    }

    public static Task<LocalAhpSession> ListenAsync(
        string dataDirectory,
        ITurnEngine engine,
        int port,
        CancellationToken cancellationToken = default,
        Func<ProviderResolution>? providers = null)
    {
        _ = cancellationToken;
        if (!TryBind(port, out var listener))
        {
            throw new InvalidOperationException(
                $"Could not bind 127.0.0.1:{port}. {DescribeOccupant(port)}");
        }

        return HostAsync(dataDirectory, engine, listener, port, providers);
    }

    internal static string DescribeOccupant(int port)
    {
        try
        {
            var start = new ProcessStartInfo("netstat", "-ano")
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var process = Process.Start(start);
            if (process is null)
            {
                return "Unknown occupant.";
            }

            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            var needle = ":" + port;
            foreach (var line in output.Split('\n'))
            {
                if (!line.Contains(needle, StringComparison.Ordinal)
                    || !line.Contains("LISTENING", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 0 || !int.TryParse(parts[^1], out var pid))
                {
                    continue;
                }

                try
                {
                    var occupant = Process.GetProcessById(pid);
                    return $"Occupied by {occupant.ProcessName} (pid {pid}).";
                }
                catch
                {
                    return $"Occupied by pid {pid}.";
                }
            }
        }
        catch
        {
        }

        return "Could not identify the process occupying the port.";
    }

    private static async Task<LocalAhpSession> HostAsync(
        string dataDirectory,
        ITurnEngine engine,
        Socket listener,
        int port,
        Func<ProviderResolution>? providers)
    {
        JanusHost? host = null;
        GatewayLease? lease = null;
        AhpWebSocketServer? server = null;
        try
        {
            dataDirectory = Path.GetFullPath(dataDirectory);
            lease = new GatewayLease(dataDirectory);
            host = new JanusHost(dataDirectory, engine, providers);
            var token = AhpToken.WriteNew(dataDirectory);
            server = new AhpWebSocketServer(host, listener, token, lease.InstanceId);
            await server.StartAsync().ConfigureAwait(false);
            lease.Publish(port, host.IsScripted);
            return new LocalAhpSession(host, host, ownsHost: true, server, port, lease);
        }
        catch
        {
            listener.Dispose();
            if (server != null) await server.DisposeAsync().ConfigureAwait(false);
            if (host != null) await host.DisposeAsync().ConfigureAwait(false);
            lease?.Dispose();
            throw;
        }
    }

    private static async Task<LocalAhpSession> AttachAsync(
        string dataDirectory,
        int port,
        CancellationToken cancellationToken,
        bool requireScripted)
    {
        const int attempts = 20;
        Exception? last = null;
        for (var attempt = 1; attempt <= attempts; attempt++)
        {
            try
            {
                var client = await WebSocketAhpClient.ConnectAsync(port, dataDirectory, cancellationToken, requireScripted)
                    .ConfigureAwait(false);
                return new LocalAhpSession(client, host: null, ownsHost: false, server: null, port);
            }
            catch (InvalidOperationException ex) when (IsTokenStartupFailure(ex) && attempt < attempts)
            {
                last = ex;
                await Task.Delay(50, cancellationToken).ConfigureAwait(false);
            }
            catch (InvalidOperationException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException(
                    $"Port {port} is in use and is not a Janus host. {DescribeOccupant(port)}",
                    ex);
            }
        }

        throw last ?? new InvalidOperationException("AHP token rejected.");
    }

    private static bool IsTokenStartupFailure(InvalidOperationException ex) =>
        ex.Message is "AHP token file is missing." or "AHP token file is empty." or "AHP token rejected.";

    private static bool TryBind(int port, out Socket listener)
    {
        listener = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            listener.ExclusiveAddressUse = true;
            listener.Bind(new IPEndPoint(IPAddress.Loopback, port));
            return true;
        }
        catch (SocketException)
        {
            listener.Dispose();
            return false;
        }
    }
}

public sealed class LocalAhpSession : IAsyncDisposable
{
    private readonly AhpWebSocketServer? _server;
    private readonly GatewayLease? _lease;
    private bool _disposed;

    internal LocalAhpSession(
        IAhpClient client,
        JanusHost? host,
        bool ownsHost,
        AhpWebSocketServer? server,
        int port,
        GatewayLease? lease = null)
    {
        Client = client;
        Host = host;
        OwnsHost = ownsHost;
        _server = server;
        _lease = lease;
        Port = port;
    }

    public IAhpClient Client { get; }

    public JanusHost? Host { get; }

    public bool OwnsHost { get; }

    public int Port { get; }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (OwnsHost && Host is not null)
        {
            try { await _server!.DisposeAsync().ConfigureAwait(false); }
            finally
            {
                try { await Host.DisposeAsync().ConfigureAwait(false); }
                finally { _lease!.Dispose(); }
            }
        }
        else if (Client is IAsyncDisposable disposable)
        {
            await disposable.DisposeAsync().ConfigureAwait(false);
        }
        else if (Client is IDisposable sync)
        {
            sync.Dispose();
        }
    }
}
