using System.Security.Cryptography;
using System.Text;
using Janus.Runtime;

namespace Janus.Host;

// A Host owns its data root. Only random, create-once PNGs live below this
// directory. No caller (including an attached client) supplies a file path.
internal sealed class FrameStore(string dataDirectory, long maxBytes = 128L * 1024 * 1024)
{
    private readonly string _root = Path.Combine(Path.GetFullPath(dataDirectory),"accepted-frames");
    private static readonly object Gate = new();
    private static string Key(string id) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id)));
    private static bool Safe(string path) => !File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);
    private static bool StorageError(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Security.SecurityException;

    internal string? Save(string session,string turn,byte[] bytes)
    {
        if (bytes.Length is 0 or > ImagePrompt.ByteLimit) return null;
        try
        {
            ImagePrompt.Validate(bytes);
            lock (Gate)
            {
                var folder = Path.Combine(_root,Key(session));
                var leaf = Path.Combine(folder,Key(turn));
                using var rootPin = Pin(_root,true);
                if (!HasCapacity(leaf,bytes.Length)) return null;
                using var sessionPin = Pin(folder,true);
                using var turnPin = Pin(leaf,true);
                var id = Guid.NewGuid().ToString("N");
                var name = Path.Combine(leaf,id+".png");
                var staged = Path.Combine(leaf,id+".partial");
                using (var stream = new FileStream(staged,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                {
                    stream.Write(bytes);
                    stream.Flush(true);
                    var identity = WorkspaceFileIdentity.Read(stream.SafeFileHandle);
                    if (identity.Links != 1 || !identity.StillNamed(staged) ||
                        !Safe(_root) || !Safe(folder) || !Safe(leaf)) return null;
                }
                File.Move(staged,name,overwrite:false);
                return id;
            }
        }
        catch (Exception ex) when (StorageError(ex)) { return null; }
    }

    private static IDisposable? Pin(string path,bool create)
    {
        if (create) Directory.CreateDirectory(path);
        if (!Safe(path)) throw new IOException();
        var pin = WorkspaceFileIdentity.PinDirectory(path);
        try
        {
            if (!Safe(path)) throw new IOException();
            return pin;
        }
        catch { pin?.Dispose(); throw; }
    }

    private bool HasCapacity(string turn,int size)
    {
        long total = size, local = size;
        int count = 0, inTurn = 0;
        var cutoff = DateTime.UtcNow.AddDays(-30);
        static IEnumerable<string> Children(string dir) => Directory.EnumerateDirectories(dir)
            .Where(d => Path.GetFileName(d) is { Length:64 } key && key.All(char.IsAsciiHexDigit));
        foreach (var session in Children(_root))
        {
            using var parent = Pin(session,false);
            foreach (var dir in Children(session))
            {
                using var pin = Pin(dir,false);
                foreach (var file in new DirectoryInfo(dir).EnumerateFiles())
                {
                    if (file.Extension is not (".png" or ".partial") ||
                        !Guid.TryParseExact(Path.GetFileNameWithoutExtension(file.Name),"N",out _) || !Safe(file.FullName))
                        continue;
                    if (file.LastWriteTimeUtc < cutoff)
                    {
                        file.Delete();
                        continue;
                    }
                    if (++count >= 512 || (total += file.Length) > maxBytes) return false;
                    if (dir == turn && (++inTurn >= 8 || (local += file.Length) > 8 * 1024 * 1024)) return false;
                }
            }
        }
        return true;
    }

    internal byte[]? Read(string session,string turn,FrameEvidence frame)
    {
        if (!Guid.TryParseExact(frame.ArtifactId,"N",out _) ||
            frame.CapturedUtcMs < DateTimeOffset.UtcNow.AddDays(-30).ToUnixTimeMilliseconds()) return null;
        try
        {
            var folder = Path.Combine(_root,Key(session));
            var leaf = Path.Combine(folder,Key(turn));
            using var rootPin = Pin(_root,false);
            using var sessionPin = Pin(folder,false);
            using var turnPin = Pin(leaf,false);
            var path = Path.Combine(leaf,frame.ArtifactId+".png");
            if (!Safe(path) || !WorkspaceFileIdentity.IsRegularFile(path)) return null;
            using var stream = new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
            var identity = WorkspaceFileIdentity.Read(stream.SafeFileHandle);
            if (identity.Links != 1 || stream.Length is <=0 or > ImagePrompt.ByteLimit) return null;
            var bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
            if (!identity.StillNamed(path) || !Safe(path) || !Safe(leaf) || !Safe(folder) || !Safe(_root) ||
                Convert.ToHexString(SHA256.HashData(bytes)) != frame.Digest) return null;
            var image = ImagePrompt.Validate(bytes);
            return frame.Width == image.Width && frame.Height == image.Height ? bytes : null;
        }
        catch (Exception ex) when (StorageError(ex)) { return null; }
    }
}
