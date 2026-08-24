using System.Text;
using Janus.Host;
using Janus.Protocols.Acp;
using Janus.Runtime;

namespace Janus.Cli;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        if (args.Length == 0 || !string.Equals(args[0], "acp", StringComparison.OrdinalIgnoreCase))
        {
            await Console.Error.WriteLineAsync("Usage: janus acp [--fake]");
            return 1;
        }

        var fake = args.Contains("--fake", StringComparer.OrdinalIgnoreCase)
            || Environment.GetEnvironmentVariable("JANUS_FAKE") == "1";
        var dataDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Janus",
            "acp");

        Console.InputEncoding = new UTF8Encoding(false);
        Console.OutputEncoding = new UTF8Encoding(false);

        await using var host = new JanusHost(dataDirectory, ChatClientFactory.CreateEngine(fake));
        using var agent = new AcpAgent(host, message => Console.Error.WriteLine(message));
        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            cts.Cancel();
        };

        await agent.RunAsync(Console.OpenStandardInput(), Console.OpenStandardOutput(), cts.Token);
        return 0;
    }
}
