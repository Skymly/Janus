using System.Text;
using System.Text.Json;
using Janus.Host;
using Janus.Protocols.Acp;
using Janus.Runtime;

namespace Janus.Cli;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        var command = args.Length > 0 ? args[0] : "";
        if (args is ["gateway", "status"] or ["session", "list"] or ["worker", "logs"])
        {
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                var directory = Environment.GetEnvironmentVariable("JANUS_GATEWAY_DIRECTORY") ?? LocalAhp.DefaultDataDirectory;
                await using var attached = await LocalGateway.AttachExistingAsync(directory, LocalAhp.ResolvePort(), timeout.Token);
                var client = attached.Client;
                object result = command switch
                {
                    "gateway" => client.GetDiagnostics("", "gateway"),
                    "session" => client.Snapshot.Sessions.Select(s => new { s.Id, s.Mode, s.Pinned, s.Archived,
                        ParentId = s.ParentOrNull?.ParentSessionId, Turns = client.TurnCount(s.Id), Active = s.ActiveTurnOrNull != null }),
                    _ => client.ObserveAgents().Where(a => a.Worker != null)
                };
                Console.WriteLine(JsonSerializer.Serialize(result));
                return 0;
            }
            catch (Exception)
            {
                Console.WriteLine("Gateway unavailable. Run janus doctor.");
                return 2;
            }
        }
        if (args is ["doctor"])
        {
            var isolated = Environment.GetEnvironmentVariable("JANUS_GATEWAY_DIRECTORY");
            var directory = isolated ?? LocalAhp.DefaultDataDirectory;
            Console.WriteLine(Doctor.Inspect(directory, LocalAhp.ResolvePort(),
                isolated == null ? ProviderCatalog.ResolvePath() : Path.Combine(directory, "providers.json"),
                isolated == null ? PilotKeyStore.RootDirectory : Path.Combine(directory, "credentials")));
            return 0;
        }
        if (args is ["--version"])
        {
            var build = JanusBuildInfo.Current;
            Console.WriteLine($"{JanusProduct.Name} {build.Version}");
            Console.WriteLine($"Commit:        {(build.Commit.Length == 0 ? "unknown" : build.Commit)}");
            Console.WriteLine($"Branch:        {(build.Branch.Length == 0 ? "unknown" : build.Branch)}");
            Console.WriteLine($"Configuration: {build.Configuration}");
            Console.WriteLine($"Framework:     {build.TargetFramework}");
            return 0;
        }

        if (command == "compact-rollout" && args.Length == 3)
        {
            try
            {
                Host.RolloutArchive.Export(args[1], args[2]);
                Console.WriteLine("Verified compact copy created. The original was retained.");
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Rollout export failed ({ex.GetType().Name}). Check paths, permissions and input integrity.");
                return 1;
            }
        }
        var fake = args.Contains("--fake", StringComparer.OrdinalIgnoreCase)
            || Environment.GetEnvironmentVariable("JANUS_FAKE") == "1";
        if (string.Equals(command, "host", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var background = args.Contains("--background");
                var directory = background ? Environment.GetEnvironmentVariable("JANUS_GATEWAY_DIRECTORY") : null;
                if (background && string.IsNullOrWhiteSpace(directory)) return 1;
                await using var traces = LocalTraceExport.Start(Environment.GetEnvironmentVariable("JANUS_OTLP_ENDPOINT"));
                await using var session = await HostEngines.ListenAsync(fake, directory);
                using var cts = new CancellationTokenSource();
                Console.CancelKeyPress += (_, eventArgs) =>
                {
                    eventArgs.Cancel = true;
                    cts.Cancel();
                };
                if (!background)
                    await Console.Out.WriteLineAsync($"janus host listening on 127.0.0.1:{session.Port}");
                try
                {
                    await Task.Delay(Timeout.Infinite, cts.Token);
                }
                catch (OperationCanceledException)
                {
                }

                return 0;
            }
            catch (Exception ex)
            {
                await Console.Error.WriteLineAsync(ex.Message);
                return 1;
            }
        }

        if (!string.Equals(command, "acp", StringComparison.OrdinalIgnoreCase))
        {
            await Console.Error.WriteLineAsync("Usage: janus --version");
            await Console.Error.WriteLineAsync("       janus doctor");
            await Console.Error.WriteLineAsync("       janus gateway status | session list | worker logs");
            await Console.Error.WriteLineAsync("       janus host [--fake]");
            await Console.Error.WriteLineAsync("       janus acp [--fake]");
            await Console.Error.WriteLineAsync("       janus compact-rollout <source.jsonl> <new-copy.jsonl>");
            return 1;
        }

        Console.InputEncoding = new UTF8Encoding(false);
        Console.OutputEncoding = new UTF8Encoding(false);

        try
        {
            await using var session = await HostEngines.ListenOrAttachAsync(fake);
            using var agent = new AcpAgent(session.Client, message => Console.Error.WriteLine(message));
            using var acpCts = new CancellationTokenSource();
            Console.CancelKeyPress += (_, eventArgs) =>
            {
                eventArgs.Cancel = true;
                acpCts.Cancel();
            };

            await agent.RunAsync(Console.OpenStandardInput(), Console.OpenStandardOutput(), acpCts.Token);
            return 0;
        }
        catch (Exception ex)
        {
            await Console.Error.WriteLineAsync(ex.Message);
            return 1;
        }
    }
}
