using Janus.Runtime;

namespace Janus.Host;

internal sealed record PluginFile(byte[] Contents, UnixFileMode ExecuteBits);

internal static class PluginPackageFiles
{
    private const int MaxEntries = 256;
    private const int MaxBytes = 8 * 1024 * 1024;
    private const FileAttributes UnsupportedAttributes = FileAttributes.ReparsePoint | FileAttributes.Device;

    internal static Dictionary<string, PluginFile> Read(string directory)
    {
        directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        if ((File.GetAttributes(directory) & UnsupportedAttributes) != 0)
            throw new InvalidDataException("Plugin packages cannot contain links or device files.");

        var files = new Dictionary<string, PluginFile>(StringComparer.Ordinal);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var remaining = MaxBytes;
        var pending = new Stack<string>();
        pending.Push(directory);
        while (pending.TryPop(out var parent))
        {
            foreach (var entry in new DirectoryInfo(parent).EnumerateFileSystemInfos())
            {
                var relative = Path.GetRelativePath(directory, entry.FullName).Replace(Path.DirectorySeparatorChar, '/');
                if (!ValidPath(relative) || !names.Add(relative))
                    throw new InvalidDataException("Plugin package paths must be portable and unique regardless of case.");
                if (names.Count > MaxEntries) throw new InvalidDataException("Plugin package exceeds 256 entries.");
                if ((entry.Attributes & UnsupportedAttributes) != 0)
                    throw new InvalidDataException("Plugin packages cannot contain links or device files.");
                if (entry is DirectoryInfo)
                {
                    pending.Push(entry.FullName);
                    continue;
                }

                using var stream = new FileStream(entry.FullName, FileMode.Open, FileAccess.Read, FileShare.Read);
                var length = stream.Length;
                if (length > remaining) throw new InvalidDataException("Plugin package exceeds 8 MiB.");
                var bytes = new byte[(int)length];
                stream.ReadExactly(bytes);
                if (stream.ReadByte() != -1) throw new InvalidDataException("Plugin file changed while reading.");
                var executeBits = OperatingSystem.IsWindows() ? 0 : File.GetUnixFileMode(entry.FullName) &
                    (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
                files.Add(relative, new(bytes, executeBits));
                remaining -= bytes.Length;
            }
        }
        return files;
    }

    internal static string ReadDocument(IReadOnlyDictionary<string, PluginFile> files, string path) =>
        files.TryGetValue(path, out var file) ? CustomizationFiles.Decode(file.Contents) : throw new InvalidDataException("A declared Plugin file is missing.");

    internal static string ResolveResource(string root, string package, string relativePath)
    {
        if (!ValidPath(relativePath)) throw new InvalidOperationException("Skill resource requires a relative package path.");
        var path = Path.GetFullPath(root);
        foreach (var part in (package + "/" + relativePath).Split('/'))
        {
            path = Path.Combine(path, part);
            if ((File.GetAttributes(path) & UnsupportedAttributes) != 0)
                throw new InvalidOperationException("Skill resources must remain inside the Plugin package.");
        }
        return path;
    }

    internal static bool ValidPath(string path) => path.Length is > 0 and <= 512 && path.Split('/').All(ValidPart);

    internal static bool ValidPart(string part)
    {
        if (part.Length == 0 || part.EndsWith('.') || part.EndsWith(' ') || part.Any(char.IsControl) || part.AsSpan().IndexOfAny("\\:<>\"|?*") >= 0)
            return false;

        var stem = part.Split('.')[0].TrimEnd().ToUpperInvariant();
        return stem is not ("CON" or "PRN" or "AUX" or "NUL") &&
            !(stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)) &&
                "0123456789¹²³".Contains(stem[3]));
    }
}
