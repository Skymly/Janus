using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace Janus.Host;

public static class LocalGateway
{
    public static async Task<LocalAhpSession> AttachExistingAsync(string directory, int port, CancellationToken token)
    {
        var info = GatewayLease.Read(directory) ?? throw new InvalidOperationException("No Gateway.");
        Validate(info, port, info.Scripted);
        try
        {
            using var unlocked = File.Open(Path.Combine(directory, "gateway.lock"), FileMode.Open, FileAccess.Read, FileShare.None);
            throw new InvalidOperationException("Stale Gateway.");
        }
        catch (IOException ex) when ((ex.HResult & 0xffff) is 32 or 11 or 35) { }
        var client = await WebSocketAhpClient.ConnectAsync(port, directory, token, info.Scripted, info,
            paged: true, reconnect: false).ConfigureAwait(false);
        return new LocalAhpSession(client, null, false, null, port);
    }

    public static async Task<LocalAhpSession> ConnectAsync(string directory, int port, bool scripted,
        CancellationToken cancellationToken = default, bool paged = false)
    {
        directory = Path.GetFullPath(directory);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            var info = await DiscoverOrStartAsync(directory, port, scripted, timeout.Token).ConfigureAwait(false);
            var client = await WebSocketAhpClient.ConnectAsync(port, directory, timeout.Token, scripted, info, paged)
                .ConfigureAwait(false);
            return new LocalAhpSession(client, null, false, null, port);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"Gateway did not become ready on 127.0.0.1:{port}.");
        }
    }

    internal static GatewayInfo Validate(GatewayInfo info, int port, bool scripted)
    {
        if (info.Port != port)
            throw new InvalidOperationException($"Gateway already owns this directory on port {info.Port}, not {port}.");
        if (info.Scripted != scripted)
            throw new InvalidOperationException("Gateway scripted mode mismatch. Check --fake and JANUS_FAKE.");
        if (info.Version != JanusBuildInfo.Current.Version)
            throw new InvalidOperationException("Gateway version mismatch. Restart the Gateway before attaching.");
        return info;
    }

    private static async Task<GatewayInfo> DiscoverOrStartAsync(string directory, int port, bool scripted, CancellationToken token)
    {
        // Serialize launchers separately: the child must acquire the writer lease itself.
        FileStream? launch;
        while ((launch = GatewayLease.TryLock(directory, "gateway.launch")) == null)
            await Task.Delay(50, token).ConfigureAwait(false);
        using (launch)
        {
            Process? child = null;
            try
            {
                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    using (var probe = GatewayLease.TryLock(directory, "gateway.lock"))
                    {
                        if (probe == null)
                        {
                            if (GatewayLease.Read(directory) is { } info)
                                return Validate(info, port, scripted);
                        }
                        else if (child == null)
                        {
                            using var portProbe = new TcpListener(IPAddress.Loopback, port) { ExclusiveAddressUse = true };
                            try { portProbe.Start(); }
                            catch (SocketException)
                            {
                                throw new InvalidOperationException($"Port {port} is occupied without a matching Gateway.");
                            }
                            portProbe.Stop();
                            probe.Dispose();
                            child = Start(directory, port, scripted);
                        }
                        else if (child.HasExited)
                            throw new InvalidOperationException($"Gateway exited before readiness on port {port} (exit {child.ExitCode}).");
                    }
                    await Task.Delay(50, token).ConfigureAwait(false);
                }
            }
            finally { child?.Dispose(); }
        }
    }

    private static Process Start(string directory, int port, bool scripted)
    {
        var executable = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "janus.exe" : "janus");
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = AppContext.BaseDirectory,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            ArgumentList = { "host", "--background" }
        };
        if (scripted)
        {
            foreach (var key in start.Environment.Keys.ToArray())
                if (key.StartsWith("JANUS_", StringComparison.OrdinalIgnoreCase) ||
                    key.EndsWith("_API_KEY", StringComparison.OrdinalIgnoreCase) ||
                    key.EndsWith("_TOKEN", StringComparison.OrdinalIgnoreCase))
                    start.Environment.Remove(key);
        }
        start.Environment["JANUS_GATEWAY_DIRECTORY"] = directory;
        start.Environment["JANUS_AHP_PORT"] = port.ToString();
        start.Environment["JANUS_FAKE"] = scripted ? "1" : "0";
        return Process.Start(start) ?? throw new InvalidOperationException("Could not launch janus host.");
    }
}
