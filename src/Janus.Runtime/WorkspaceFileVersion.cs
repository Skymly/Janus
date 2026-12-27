using System.Text;

namespace Janus.Runtime;

/// <summary>The exact input to an approved text change. No file is held exclusively while asking.</summary>
internal sealed class WorkspaceFileVersion : IDisposable
{
    private readonly byte[] _bytes;
    private readonly Encoding _encoding;
    private readonly WorkspaceFileIdentity _identity;
    private readonly string? _parent;
    private readonly FileStream? _pin;
    internal string? WrittenDigest { get; private set; }
    internal string? Text { get; }
    internal bool HasAliases => _identity.Links != 1;

    private WorkspaceFileVersion(byte[]? bytes, WorkspaceFileIdentity identity, string? parent = null, FileStream? pin = null)
    {
        _pin = pin;
        _parent = parent;
        _identity = identity;
        _bytes = bytes ?? [];
        _encoding = WorkspaceText.DetectEncoding(_bytes);
        Text = bytes is null ? null : _encoding.GetString(bytes.AsSpan(_encoding.Preamble.Length));
    }

    public void Dispose() => _pin?.Dispose();

    internal static async Task<WorkspaceFileVersion> ReadAsync(string full, CancellationToken token)
    {
        FileStream? source = null;
        try
        {
            source = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read, 1, true);
            var identity = WorkspaceFileIdentity.Read(source.SafeFileHandle);
            var bytes = new byte[checked((int)source.Length)];
            await source.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
            if (OperatingSystem.IsWindows()) return new(bytes, identity);
            WorkspaceFileIdentity.LockUnix(source.SafeFileHandle, exclusive: false);
            var snapshot = new WorkspaceFileVersion(bytes, identity, pin: source);
            source = null;
            return snapshot;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            var parent = Path.GetDirectoryName(full);
            while (parent != null && !Directory.Exists(parent)) parent = Path.GetDirectoryName(parent);
            if (parent == null) throw;
            return new(null, WorkspaceFileIdentity.DirectoryId(parent), parent);
        }
        finally { source?.Dispose(); }
    }

    internal async Task<bool> TryCommitAsync(TurnRequest request, string path, string full, string after, CancellationToken token)
    {
        bool StillAllowed() =>
            WorkspacePath.Resolve(request.Workspace, path) == full &&
            WorkspacePath.IsAllowedWritePath(request.Workspace, full, request.AllowedWritePaths);

        token.ThrowIfCancellationRequested();
        if (!StillAllowed()) return false;
        var output = new byte[_encoding.Preamble.Length + _encoding.GetByteCount(after)];
        _encoding.Preamble.CopyTo(output);
        _encoding.GetBytes(after, output.AsSpan(_encoding.Preamble.Length));
        WrittenDigest=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(output));
        if (Text is null)
        {
            // Bind the nearest existing directory, even for a nested new path.
            using var anchor = WorkspaceFileIdentity.PinDirectory(_parent!);
            if (WorkspaceFileIdentity.DirectoryId(_parent!) != _identity) return false;
            var directory = Path.GetDirectoryName(full)!;
            Directory.CreateDirectory(directory);
            using var parent = directory == _parent ? null : WorkspaceFileIdentity.PinDirectory(directory);
            if (!StillAllowed()) return false;
            token.ThrowIfCancellationRequested();
            if (!OperatingSystem.IsWindows())
            {
                // An unlink by public name can delete a concurrent replacement.
                // Flush a private sibling first, then link it without overwriting.
                var staged = Path.Combine(directory, $".janus-{Guid.NewGuid():N}.tmp");
                WorkspaceFileIdentity id;
                using (var file = File.OpenHandle(staged, FileMode.CreateNew, FileAccess.Write, FileShare.None, FileOptions.DeleteOnClose))
                {
                    id = WorkspaceFileIdentity.Read(file);
                    RandomAccess.Write(file, output, 0);
                    RandomAccess.FlushToDisk(file);
                    if (!id.StillNamed(staged) || !StillAllowed() ||
                        WorkspaceFileIdentity.DirectoryId(_parent!) != _identity) return false;
                    token.ThrowIfCancellationRequested();
                    WorkspaceFileIdentity.PublishNewUnix(staged, full);
                }
                return id.StillNamed(full);
            }
            using var created = WorkspaceFileIdentity.CreateNewWindows(full);
            bool success = false;
            try
            {
                var id = WorkspaceFileIdentity.Read(created);
                if (id.Links != 1 || !StillAllowed() ||
                    WorkspaceFileIdentity.DirectoryId(_parent!) != _identity) return false;
                RandomAccess.Write(created, output, 0);
                RandomAccess.FlushToDisk(created);
                success = true;
                return true;
            }
            finally
            {
                if (!success) WorkspaceFileIdentity.DiscardNewWindows(created);
            }
        }

        // Never reopen by name or truncate before validation. On Windows the sharing
        // mode excludes writers and replacement until this handle closes.
        await using var target = new FileStream(full, FileMode.Open, FileAccess.ReadWrite, FileShare.None, 1, true);
        WorkspaceFileIdentity.LockUnix(target.SafeFileHandle, exclusive: true);
        if (HasAliases || WorkspaceFileIdentity.Read(target.SafeFileHandle) != _identity ||
            !await MatchesAsync(target, _bytes, token).ConfigureAwait(false)) return false;
        if (!StillAllowed() || !_identity.StillNamed(full) ||
            WorkspaceFileIdentity.Read(target.SafeFileHandle) != _identity) return false;
        token.ThrowIfCancellationRequested();
        if (Text == after) return true;

        // Cancellation stops at the commit point. On Unix flock is advisory;
        // a failed write may have raced an unrelated writer ignoring the lock.
        await OverwriteAsync(target, _bytes, output, mandatoryLock: OperatingSystem.IsWindows()).ConfigureAwait(false);
        return _identity.StillNamed(full) && (OperatingSystem.IsWindows() ||
            await MatchesAsync(target, output, CancellationToken.None).ConfigureAwait(false));
    }

    internal static async Task OverwriteAsync(FileStream target, byte[] original, byte[] output, bool mandatoryLock)
    {
        async Task Write(byte[] bytes)
        {
            target.Position = 0;
            await target.WriteAsync(bytes, CancellationToken.None).ConfigureAwait(false);
            target.SetLength(bytes.Length);
            target.Flush(flushToDisk: true);
        }
        try
        {
            await Write(output).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (mandatoryLock || await CanRestoreAsync(target, original, output).ConfigureAwait(false))
                await Write(original).ConfigureAwait(false);
            throw;
        }
    }

    private static Task<bool> CanRestoreAsync(FileStream target, byte[] original, byte[] output)
    {
        // A short write leaves a prefix of the new bytes over the old file.
        // Growth extends that prefix; shrinkage happens only after a full write.
        // Do not roll back an unrelated save made despite the advisory lock.
        var length = target.Length;
        if (length == original.Length)
            return MatchesAsync(target, original, CancellationToken.None, possiblePrefix: output);
        if (length > output.Length || length < original.Length && length != output.Length)
            return Task.FromResult(false);
        return MatchesAsync(target, output.AsMemory(0, (int)length), CancellationToken.None);
    }

    internal static async Task<bool> MatchesAsync(FileStream file, ReadOnlyMemory<byte> expected, CancellationToken token,
        ReadOnlyMemory<byte> possiblePrefix = default)
    {
        if (file.Length != expected.Length) return false;
        file.Position = 0;
        var buffer = new byte[Math.Min(64 * 1024, expected.Length)];
        for (var offset = 0; offset < expected.Length;)
        {
            var size = Math.Min(buffer.Length, expected.Length - offset);
            await file.ReadExactlyAsync(buffer.AsMemory(0, size), token).ConfigureAwait(false);
            var prefix = buffer.AsSpan(0, size).CommonPrefixLength(possiblePrefix.Span);
            possiblePrefix = prefix == size ? possiblePrefix[prefix..] : default;
            if (!buffer.AsSpan(prefix, size - prefix).SequenceEqual(expected.Span.Slice(offset + prefix, size - prefix)))
                return false;
            offset += size;
        }
        return true;
    }
}
