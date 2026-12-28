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
    InputProblem? Problem = null, string? BuildRun = null);

internal enum InputProblem { Unsafe, Bytes, Entries, Time, Depth, Private, Access, Changed, Background }

internal sealed record InputSample(InputStamp? Stamp, string? Workspace, InputProblem? Problem,
    InputStamp[]? Compared = null, Dictionary<string,string>? Parts = null, bool Missing = false);

/// <summary>One bounded sampling pass, shared by all dependencies at a checkpoint.</summary>
internal sealed class VerificationInputs(string workspace, CancellationToken token, Func<ValueTask>? blockRead = null)
{
    // Per-pass observation points. Neither callback supplies bytes or a verdict.
    internal Func<ValueTask>? WhileReading { get; init; }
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
        string? workspaceId = null;
        try
        {
            Budget();
            var root = Path.TrimEndingDirectorySeparator(WorkspacePath.CanonicalDirectory(workspace));
            if (root.StartsWith(@"\\",StringComparison.Ordinal) || root == Path.GetPathRoot(root) ||
                root == Environment.GetFolderPath(Environment.SpecialFolder.UserProfile))
                return _cache[key] = new(null,null,InputProblem.Unsafe);
            using var scan = WorkspaceCoordinator.Current.TryScan(root, this);
            if (scan == null) return new(null, null, InputProblem.Background);
            // A command may have run to completion between calls on this pass.
            if (!scan.ReuseCache) _cache.Clear();
            if (_cache.TryGetValue(key,out var cached))
                return scan.Finish() ? cached : new(null, null, InputProblem.Background);
            void CheckScan()
            {
                Budget();
                if (scan.Interrupted) throw new SamplingException(InputProblem.Background);
            }
            var rootId = WorkspaceFileIdentity.DirectoryId(root);
            workspaceId = Digest(FormattableString.Invariant($"{root}\0{rootId.Volume}:{rootId.File}:{rootId.High}"));
            using var content = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            using var docs = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            Dictionary<string,string> parts = new(StringComparer.Ordinal);
            using var part = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            void Add(IncrementalHash hash, string value) { Field(hash,value); Field(part,value); }
            var observed = new List<(string Path, bool Directory, WorkspaceFileIdentity.Observation Version)>();
            var missing = new List<string>();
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
                parts[path] = Convert.ToHexString(part.GetHashAndReset());
            }
            // A writer may have changed a file already visited while the next
            // dependency was being sampled. Revalidate names before publishing.
            foreach (var entry in observed)
            {
                CheckScan();
                if (!entry.Version.StillAtPath(entry.Path, entry.Directory))
                    throw new SamplingException(InputProblem.Changed);
            }
            foreach (var path in missing)
            {
                CheckScan();
                if (!StillMissing(root, path)) throw new SamplingException(InputProblem.Changed);
            }
            if (WorkspaceFileIdentity.DirectoryId(root) != rootId) return _cache[key] = new(null,null,InputProblem.Changed);
            CheckScan();
            var stamp = new InputStamp(workspaceId,Digest(key),
                Convert.ToHexString(content.GetHashAndReset()),Convert.ToHexString(docs.GetHashAndReset()));
            if (!scan.Finish()) return new(null, workspaceId, InputProblem.Background);
            return _cache[key] = new(stamp,workspaceId,null,Parts:parts,Missing:missing.Count!=0);

            async Task Walk(string relative,int depth)
            {
                CheckScan();
                if (depth > 64) throw new SamplingException(InputProblem.Depth);
                var full = relative.Length == 0 ? root : Path.GetFullPath(relative,root);
                if (!WorkspacePath.IsInside(root,full) || relative.Length > 0 && WorkspacePath.Resolve(root,relative) != full)
                    throw new IOException("Invalid input.");
                if (PrivatePath(relative)) throw new SamplingException(InputProblem.Private);
                FileAttributes attributes;
                try { attributes = File.GetAttributes(full); }
                catch (IOException ex) when (depth==0 && relative.Length>0 && ex is FileNotFoundException or DirectoryNotFoundException)
                {
                    Add(content,relative);
                    Add(content,"missing");
                    missing.Add(relative);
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
                Add(hash,relative);
                if (directory)
                {
                    Add(hash,"dir");
                    observed.Add((full, true, WorkspaceFileIdentity.ObservePath(full, directory: true)));
                    var names = new List<string>();
                    foreach (var entry in Directory.EnumerateFileSystemEntries(full))
                    {
                        --_entries;
                        CheckScan();
                        names.Add(Path.GetFileName(entry));
                    }
                    names.Sort(StringComparer.Ordinal);
                    foreach (var name in names)
                        await Walk(relative.Length==0 ? name : relative+"/"+name,depth+1).ConfigureAwait(false);
                    return;
                }
                Add(hash,"file");
                if (!WorkspaceFileIdentity.IsRegularFile(full)) throw new IOException("Special file.");
                var version = WorkspaceFileIdentity.ObservePath(full);
                if (version.Identity.Links != 1 || version.Size < 0) throw new IOException("Unsafe file.");
                observed.Add((full, false, version));
                _bytes -= version.Size;
                CheckScan();
                Add(hash,version.Size.ToString(System.Globalization.CultureInfo.InvariantCulture));
                long offset = 0;
                do
                {
                    int length = (int)Math.Min(version.Size - offset, _buffer.Length);
                    // In particular, a Windows rename-over can fail even with delete
                    // sharing. Release the data handle before hashing each block.
                    // Reject replacement by a link or special file before reopening.
                    if (offset > 0 && (!version.StillAtPath(full, directory: false) ||
                        WorkspacePath.Resolve(root, relative) != full))
                        throw new SamplingException(InputProblem.Changed);
                    await using (var stream = WorkspaceFileIdentity.OpenSample(full, asynchronous: true))
                    {
                        if (!stream.CanSeek || !version.StillOpenVersion(stream.SafeFileHandle))
                            throw new SamplingException(InputProblem.Changed);
                        stream.Position = offset;
                        await stream.ReadExactlyAsync(_buffer.AsMemory(0, length), token).ConfigureAwait(false);
                        if (WhileReading != null) await WhileReading().ConfigureAwait(false);
                        if (!version.StillOpenVersion(stream.SafeFileHandle))
                            throw new SamplingException(InputProblem.Changed);
                    }
                    hash.AppendData(_buffer, 0, length);
                    part.AppendData(_buffer, 0, length);
                    offset += length;
                    if (blockRead != null) await blockRead().ConfigureAwait(false);
                    CheckScan();
                } while (offset < version.Size);
                if (WorkspacePath.Resolve(root,relative) != full) throw new SamplingException(InputProblem.Changed);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
            or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            var problem = ex switch
            {
                SamplingException limit => limit.Problem,
                EndOfStreamException or FileNotFoundException or DirectoryNotFoundException => InputProblem.Changed,
                UnauthorizedAccessException or System.Security.SecurityException => InputProblem.Access,
                _ => InputProblem.Unsafe
            };
            return _cache[key] = new(null,workspaceId,problem);
        }
    }

    private static bool StillMissing(string root, string relative)
    {
        var full = Path.GetFullPath(relative, root);
        if (WorkspacePath.Resolve(root, relative) != full) return false;
        try { _ = File.GetAttributes(full); return false; }
        catch (IOException ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return true; }
    }

    internal static bool PrivatePath(string path) => path.Split('/').Any(PrivateName);

    internal static bool PrivateName(string name) =>
        name.ToLowerInvariant() is "providers.json" or "ahp-token" or "credentials.json" or "rollout.jsonl"
            or "secrets" or "credentials" or "id_rsa" or ".ssh" or ".aws" or ".env"
        || name.StartsWith(".env.",StringComparison.OrdinalIgnoreCase)
        || Path.GetExtension(name).ToLowerInvariant() is ".key" or ".pem" or ".pfx" or ".secret" or ".credentials";
}
