using System.Buffers.Binary;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace Janus.Runtime;

// Only digests travel with the check. A missing path is a measured state;
// failure to enumerate or open a path is not evidence of absence.
internal sealed record InputStamp(string Workspace, string Scope, string Content, string Documents)
{
    internal bool Valid => new[] { Workspace, Scope, Content, Documents }.All(s =>
        s is { Length: 64 } && s.All(char.IsAsciiHexDigit));
}

internal sealed record InputDrift(InputStamp Stamp, string Reason, string? CurrentContent = null,
    InputProblem? Problem = null);

internal enum InputProblem { Unsafe, Bytes, Entries, Time, Depth, Private, Access, Changed }

internal sealed record InputSample(InputStamp? Stamp, string? Workspace, InputProblem? Problem,
    InputStamp[]? Compared = null);

/// <summary>One bounded sampling pass, shared by all dependencies at a checkpoint.</summary>
internal sealed class VerificationInputs(string workspace, CancellationToken token)
{
    private readonly long _started = Stopwatch.GetTimestamp();
    private readonly Dictionary<string,InputSample> _cache = new(StringComparer.Ordinal);
    private int _entries = 4096;
    private long _bytes = 32 * 1024 * 1024;
    private readonly byte[] _buffer = new byte[65536];
    private sealed class SamplingException(InputProblem problem) : IOException
    {
        internal InputProblem Problem => problem;
    }

    private void Budget()
    {
        token.ThrowIfCancellationRequested();
        if (_entries < 0) throw new SamplingException(InputProblem.Entries);
        if (_bytes < 0) throw new SamplingException(InputProblem.Bytes);
        if (Stopwatch.GetElapsedTime(_started).TotalMilliseconds > 1500) throw new SamplingException(InputProblem.Time);
    }

    private static string Digest(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    private static void Field(IncrementalHash hash, string value)
    {
        var data = Encoding.UTF8.GetBytes(value);
        Span<byte> length = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(length, data.Length);
        hash.AppendData(length);
        hash.AppendData(data);
    }

    internal async Task<InputStamp?> CaptureAsync(string[]? inputs) => (await SampleAsync(inputs)).Stamp;

    internal async Task<InputSample> SampleAsync(string[]? inputs)
    {
        token.ThrowIfCancellationRequested();
        if (!CheckResult.ValidInputs(inputs)) return new(null,null,InputProblem.Unsafe);
        if (inputs?.Any(PrivatePath) == true) return new(null,null,InputProblem.Private);
        var paths = inputs?.Order(StringComparer.Ordinal).Distinct().ToArray() ?? [""];
        var key = string.Join('\0',paths);
        if (_cache.TryGetValue(key,out var cached)) return cached;
        string? workspaceId = null;
        try
        {
            Budget();
            var root = Path.TrimEndingDirectorySeparator(WorkspacePath.CanonicalDirectory(workspace));
            if (root.StartsWith(@"\\",StringComparison.Ordinal) || root == Path.GetPathRoot(root) ||
                root == Environment.GetFolderPath(Environment.SpecialFolder.UserProfile))
                return _cache[key] = new(null,null,InputProblem.Unsafe);
            var rootId = WorkspaceFileIdentity.DirectoryId(root);
            workspaceId = Digest(FormattableString.Invariant($"{root}\0{rootId.Volume}:{rootId.File}:{rootId.High}"));
            using var content = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            using var docs = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            foreach (var path in paths)
            {
                // Reject aliases, including symlinks in a parent of a declared file.
                if (path.Length > 0)
                {
                    var full = WorkspacePath.Resolve(root, path);
                    if (!string.Equals(full,Path.GetFullPath(path,root),StringComparison.Ordinal))
                        throw new IOException("Aliased input.");
                }
                await Walk(path,0).ConfigureAwait(false);
            }
            if (WorkspaceFileIdentity.DirectoryId(root) != rootId) return _cache[key] = new(null,null,InputProblem.Changed);
            Budget();
            var stamp = new InputStamp(workspaceId,Digest(key),
                Convert.ToHexString(content.GetHashAndReset()),Convert.ToHexString(docs.GetHashAndReset()));
            return _cache[key] = new(stamp,workspaceId,null);

            async Task Walk(string relative,int depth)
            {
                Budget();
                if (depth > 64) throw new SamplingException(InputProblem.Depth);
                var full = relative.Length == 0 ? root : Path.GetFullPath(relative,root);
                if (!WorkspacePath.IsInside(root,full) || relative.Length > 0 && WorkspacePath.Resolve(root,relative) != full)
                    throw new IOException("Invalid input.");
                if (PrivatePath(relative)) throw new SamplingException(InputProblem.Private);
                FileAttributes attributes;
                try { attributes = File.GetAttributes(full); }
                catch (IOException ex) when (depth==0 && relative.Length>0 && ex is FileNotFoundException or DirectoryNotFoundException)
                {
                    Field(content,relative);
                    Field(content,"missing");
                    return;
                }
                if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Device | FileAttributes.Offline)) != 0)
                    throw new IOException("Unsafe input.");
                var directory = attributes.HasFlag(FileAttributes.Directory);
                // A newly created parent directory belongs to the documentation
                // change. Its non-Markdown descendants are still code inputs.
                var document = directory
                    ? relative.Equals("docs",StringComparison.OrdinalIgnoreCase) || relative.StartsWith("docs/",StringComparison.OrdinalIgnoreCase)
                    : CheckResult.Documentation(relative);
                var hash = inputs == null && document ? docs : content;
                Field(hash,relative);
                if (directory)
                {
                    Field(hash,"dir");
                    using var pin = WorkspaceFileIdentity.PinDirectory(full);
                    var identity = WorkspaceFileIdentity.DirectoryId(full);
                    var names = new List<string>();
                    foreach (var entry in Directory.EnumerateFileSystemEntries(full))
                    {
                        --_entries;
                        Budget();
                        names.Add(Path.GetFileName(entry));
                    }
                    names.Sort(StringComparer.Ordinal);
                    foreach (var name in names)
                        await Walk(relative.Length==0 ? name : relative+"/"+name,depth+1).ConfigureAwait(false);
                    if (identity != WorkspaceFileIdentity.DirectoryId(full)) throw new SamplingException(InputProblem.Changed);
                    return;
                }
                Field(hash,"file");
                if (!WorkspaceFileIdentity.IsRegularFile(full)) throw new IOException("Special file.");
                await using var stream = new FileStream(full,FileMode.Open,FileAccess.Read,FileShare.Read,1,true);
                var id = WorkspaceFileIdentity.Read(stream.SafeFileHandle);
                if (id.Links != 1 || !stream.CanSeek || !id.StillNamed(full)) throw new IOException("Unsafe file.");
                var remaining = stream.Length;
                _bytes -= remaining;
                Budget();
                Field(hash,remaining.ToString(System.Globalization.CultureInfo.InvariantCulture));
                while (remaining > 0)
                {
                    var read = await stream.ReadAsync(_buffer.AsMemory(0,(int)Math.Min(remaining,_buffer.Length)),token).ConfigureAwait(false);
                    if (read == 0) throw new EndOfStreamException();
                    hash.AppendData(_buffer,0,read);
                    remaining -= read;
                    Budget();
                }
                if (stream.Length != stream.Position || WorkspaceFileIdentity.Read(stream.SafeFileHandle) != id ||
                    !id.StillNamed(full) || WorkspacePath.Resolve(root,relative) != full)
                    throw new SamplingException(InputProblem.Changed);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
            or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            var problem = ex switch
            {
                SamplingException limit => limit.Problem,
                UnauthorizedAccessException or System.Security.SecurityException => InputProblem.Access,
                _ => InputProblem.Unsafe
            };
            return _cache[key] = new(null,workspaceId,problem);
        }
    }

    internal static bool PrivatePath(string path) => path.Split('/').Any(PrivateName);

    internal static bool PrivateName(string name) =>
        name.ToLowerInvariant() is "providers.json" or "ahp-token" or "credentials.json" or "rollout.jsonl"
            or "secrets" or "credentials" or "id_rsa" or ".ssh" or ".aws" or ".env"
        || name.StartsWith(".env.",StringComparison.OrdinalIgnoreCase)
        || Path.GetExtension(name).ToLowerInvariant() is ".key" or ".pem" or ".pfx" or ".secret" or ".credentials";
}
