using System.Diagnostics;

namespace Janus.Tests.Shared;

internal static class McpTestDirectory
{
    private const int SharingViolation = unchecked((int)0x80070020);

    internal static async Task DeleteAsync(string path)
    {
        var started = Stopwatch.GetTimestamp();
        while (Directory.Exists(path))
        {
            try
            {
                Directory.Delete(path, recursive: true);
                return;
            }
            catch (IOException ex) when (OperatingSystem.IsWindows() && ex.HResult == SharingViolation &&
                Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(2))
            {
                await Task.Delay(50);
            }
        }
    }
}
