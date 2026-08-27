using System.Text;
using Janus.Protocols.Acp;

namespace Janus.Cli;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        var command = args.Length > 0 ? args[0] : "";
        var fake = args.Contains("--fake", StringComparer.OrdinalIgnoreCase)
            || Environment.GetEnvironmentVariable("JANUS_FAKE") == "1";
        if (string.Equals(command, "host", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                await using var session = await HostEngines.ListenAsync(fake);
                using var cts = new CancellationTokenSource();
                Console.CancelKeyPress += (_, eventArgs) =>
                {
                    eventArgs.Cancel = true;
                    cts.Cancel();
                };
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
            await Console.Error.WriteLineAsync("Usage: janus host [--fake]");
            await Console.Error.WriteLineAsync("       janus acp [--fake]");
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
