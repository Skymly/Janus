using System.Diagnostics;

namespace Janus.Tests.Shared;

public static class McpHangCommand
{
    private const int SharingViolation = unchecked((int)0x80070020);

    public static (string Command, string Args, string PidFile) Create()
    {
        var (command, argList, pidFile) = CreateWithArgList();
        return (command, string.Join(" ", argList.Select(QuoteIfNeeded)), pidFile);
    }

    public static (string Command, string[] ArgList, string PidFile) CreateWithArgList()
    {
        var pidFile = Path.Combine(Path.GetTempPath(), "janus-mcp-pid-" + Guid.NewGuid().ToString("N"));
        if (OperatingSystem.IsWindows())
        {
            var script = Path.Combine(AppContext.BaseDirectory, "McpHangFixture.ps1");
            if (!File.Exists(script))
            {
                throw new FileNotFoundException("Missing hang fixture: " + script);
            }

            var powershell = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.System),
                "WindowsPowerShell",
                "v1.0",
                "powershell.exe");
            return (powershell, ["-NoProfile", "-NonInteractive", "-File", script, pidFile], pidFile);
        }

        var py = Path.Combine(AppContext.BaseDirectory, "McpHangFixture.py");
        if (!File.Exists(py))
        {
            throw new FileNotFoundException("Missing hang fixture: " + py);
        }

        return ("python3", [py, pidFile], pidFile);
    }

    public static async Task<int> WaitForPidAsync(string pidFile)
    {
        var start = DateTime.UtcNow;
        while (DateTime.UtcNow - start < TimeSpan.FromSeconds(5))
        {
            if (File.Exists(pidFile))
            {
                try
                {
                    var text = (await File.ReadAllTextAsync(pidFile).ConfigureAwait(false)).Trim();
                    if (int.TryParse(text, out var pid) && pid > 0)
                    {
                        return pid;
                    }
                }
                catch (IOException ex) when (ex.HResult == SharingViolation)
                {
                    // The fixture may have created the file but not closed its writer yet.
                }
            }

            await Task.Delay(20).ConfigureAwait(false);
        }

        throw new TimeoutException("PID file not written: " + pidFile);
    }

    // On Windows GetProcessById can open a fresh handle on every query.
    // Pin the original process before teardown, while its owner still holds it.
    public static Process Observe(int pid)
    {
        var child = Process.GetProcessById(pid);
        try
        {
            if (OperatingSystem.IsWindows()) _ = child.SafeHandle;
            return child;
        }
        catch
        {
            child.Dispose();
            throw;
        }
    }

    public static bool IsAlive(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private static string QuoteIfNeeded(string value) =>
        value.Contains(' ', StringComparison.Ordinal) ? "\"" + value + "\"" : value;
}
