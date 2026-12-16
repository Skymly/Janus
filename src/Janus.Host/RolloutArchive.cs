using System.Text;

namespace Janus.Host;

/// <summary>Offline, opt-in export. No live Host, credential resolution or in-place rewrite.</summary>
public static class RolloutArchive
{
    public static void Export(string source, string destination)
    {
        var target = Path.GetFullPath(destination);
        if (File.Exists(target)) throw new IOException("The destination must be a new file.");
        using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);
        var utf8 = new UTF8Encoding(false, true);
        using var reader = new StreamReader(input, utf8, leaveOpen: true);
        var temporary = target + "." + Guid.NewGuid().ToString("N") + ".partial";
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                using (var writer = new StreamWriter(output, utf8, leaveOpen: true))
                    foreach (var _ in RolloutStore.Decode(reader, strict: true, export: writer)) { }
                output.Flush(flushToDisk: true);
                input.Position = output.Position = 0;
                using var original = new StreamReader(input, utf8, leaveOpen: true);
                using var copy = new StreamReader(output, utf8, leaveOpen: true);
                var before = HostResume.ReplayStamped(RolloutStore.Decode(original, strict: true, merge: false));
                var after = HostResume.ReplayStamped(RolloutStore.Decode(copy, strict: true, merge: false));
                if (!before.Equals(after)) throw new InvalidDataException("Compacted history differs from the source.");
            }
            File.Move(temporary, target);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
