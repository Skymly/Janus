using System.Diagnostics;
using System.Text;
using Janus.Runtime;

namespace Janus.Protocols.Acp;

internal static class AcpProcess
{
    internal static Task<AcpClient> ConnectAsync(string command, string? arguments, string workspace, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var executable = ResolveExecutable(command);
        if (executable is null) throw new InvalidOperationException("Could not find the configured External ACP executable.");
        var utf8 = new UTF8Encoding(false);
        var start = new ProcessStartInfo
        {
            FileName = executable,
            WorkingDirectory = workspace,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = utf8,
            StandardOutputEncoding = utf8
        };
        McpArguments.Apply(start, arguments);
        CustomizationProcessEnvironment.CopyStandardVariables(start);

        Process process;
        try { process = Process.Start(start) ?? throw new InvalidOperationException(); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or ArgumentException)
        {
            throw new InvalidOperationException("Could not start the configured External ACP agent.");
        }

        var drain = DrainAsync(process.StandardError.BaseStream);
        return Task.FromResult(new AcpClient(process.StandardOutput.BaseStream, process.StandardInput.BaseStream, async () =>
        {
            try
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
                await drain.WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or TimeoutException) { }
            finally
            {
                process.StandardOutput.BaseStream.Dispose();
                process.StandardInput.BaseStream.Dispose();
                process.StandardError.BaseStream.Dispose();
                process.Dispose();
            }
        }));
    }

    private static string? ResolveExecutable(string command)
    {
        if (OperatingSystem.IsWindows() && !Path.HasExtension(command)) command += ".exe";
        if (Path.IsPathFullyQualified(command)) return File.Exists(command) ? command : null;
        if (Path.IsPathRooted(command) || command.IndexOfAny(['/', '\\']) >= 0) return null;
        return CustomizationProcessEnvironment.FindOnPath(command);
    }

    private static async Task DrainAsync(Stream stream)
    {
        try { await stream.CopyToAsync(Stream.Null).ConfigureAwait(false); }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
    }
}
