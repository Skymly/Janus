using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Janus.Runtime;

namespace Janus.Host;

internal static class CustomizationFiles
{
    internal const int MaxEntries = 128;
    internal const int MaxHeaderChars = 8192;
    private static readonly UTF8Encoding Utf8 = new(false, true);

    internal static string Read(string root, string relativePath)
    {
        var path = Janus.Runtime.WorkspacePath.Resolve(root, relativePath);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length > CustomizationText.MaxDocumentBytes) throw new InvalidDataException("Customization document exceeds 64 KiB.");
        var bytes = new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1) throw new InvalidDataException("Customization document changed while reading.");
        return Decode(bytes);
    }

    internal static string Decode(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length > CustomizationText.MaxDocumentBytes) throw new InvalidDataException("Customization document exceeds 64 KiB.");
        return Utf8.GetString(bytes).TrimStart('\uFEFF');
    }

    internal static bool Unavailable(Exception ex) => ex is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException or
        ArgumentException or NotSupportedException or DecoderFallbackException;

    internal static bool ValidName(string name) => name.Length is > 0 and <= 80 && char.IsAsciiLetterOrDigit(name[0]) &&
        name.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' or '.');

    internal static string ScopeId(KnowledgeScope scope, string name) => (scope == KnowledgeScope.Global ? "global/" : "workspace/") + name;
}

internal sealed record CustomizationMetadata(string? Name, string? Description, string[] Modes, string[] Paths, string Body)
{
    internal bool Applies(string mode) => Modes.Length == 0 || Modes.Contains(mode, StringComparer.Ordinal);
}

/// <summary>A bounded metadata subset: scalars, quoted strings, folded descriptions and string lists.</summary>
internal static class CustomizationMarkdown
{
    internal static bool HasPaths(string path)
    {
        using var reader = new StreamReader(path);
        var buffer = new char[CustomizationFiles.MaxHeaderChars];
        var count = reader.ReadBlock(buffer, 0, buffer.Length);
        return HasPathsInText(new string(buffer, 0, count));
    }

    internal static bool HasPathsInText(string text)
    {
        var prefix = text[..Math.Min(text.Length, CustomizationFiles.MaxHeaderChars)].TrimStart('\uFEFF').Replace("\r\n", "\n");
        if (!prefix.StartsWith("---\n", StringComparison.Ordinal)) return false;
        var end = prefix.IndexOf("\n---", 4, StringComparison.Ordinal);
        var header = end < 0 ? prefix : prefix[..end];
        return end < 0 || header.Split('\n').Any(line => line.TrimStart().StartsWith("paths:", StringComparison.Ordinal));
    }

    internal static CustomizationMetadata Parse(string text, bool skill)
    {
        text = text.Replace("\r\n", "\n");
        if (!text.StartsWith("---\n", StringComparison.Ordinal))
        {
            if (skill) throw new InvalidDataException("Skill requires name and description metadata.");
            return new(null, null, [], [], text);
        }
        var end = text.IndexOf("\n---\n", 4, StringComparison.Ordinal);
        if (end < 0 && text.EndsWith("\n---", StringComparison.Ordinal)) end = text.Length - 4;
        if (end < 0 || end > CustomizationFiles.MaxHeaderChars) throw new InvalidDataException("Invalid or oversized customization metadata.");
        var lines = text[4..end].Split('\n');
        var fields = new Dictionary<string, string[]>(StringComparer.Ordinal);
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (string.IsNullOrWhiteSpace(line) || line.TrimStart().StartsWith('#')) continue;
            var colon = line.IndexOf(':');
            if (colon < 1 || char.IsWhiteSpace(line[0])) throw new InvalidDataException("Invalid customization metadata.");
            var key = line[..colon];
            if (key is not ("name" or "description" or "modes" or "paths") || fields.ContainsKey(key))
                throw new InvalidDataException("Unknown or duplicate customization metadata field.");
            var value = line[(colon + 1)..].Trim();
            var list = new List<string>();
            if (value is ">" or "|" or ">-" or "|-")
            {
                if (key != "description") throw new InvalidDataException("Only descriptions support multiline metadata.");
                var folded = new List<string>();
                while (i + 1 < lines.Length && (lines[i + 1].Length == 0 || char.IsWhiteSpace(lines[i + 1][0]))) folded.Add(lines[++i].Trim());
                list.Add(string.Join(value[0] == '>' ? " " : "\n", folded).Trim());
            }
            else if (value.Length == 0)
            {
                while (i + 1 < lines.Length && lines[i + 1].TrimStart().StartsWith("- ", StringComparison.Ordinal))
                    list.Add(Scalar(lines[++i].Trim()[2..]));
            }
            else if (value.StartsWith('['))
            {
                try { list.AddRange(JsonSerializer.Deserialize<string[]>(value) ?? throw new JsonException()); }
                catch (JsonException)
                {
                    if (!value.EndsWith(']')) throw new InvalidDataException("Invalid metadata list.");
                    list.AddRange(value[1..^1].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(Scalar));
                }
            }
            else list.Add(Scalar(value));
            if (list.Count > 32 || list.Any(item => item is null || item.Length > 2048 || item.Contains('\0')))
                throw new InvalidDataException("Customization metadata limit exceeded.");
            fields.Add(key, list.ToArray());
        }
        string? One(string key)
        {
            if (!fields.TryGetValue(key, out var values)) return null;
            if (values.Length != 1 || string.IsNullOrWhiteSpace(values[0])) throw new InvalidDataException("Invalid metadata scalar.");
            return values[0];
        }
        var name = One("name");
        var description = One("description");
        if (skill && (name is null || !CustomizationFiles.ValidName(name) || description is null)) throw new InvalidDataException("Skill requires a valid name and description.");
        var modes = fields.GetValueOrDefault("modes") ?? [];
        if (modes.Any(mode => mode is not ("coding" or "cowork"))) throw new InvalidDataException("Invalid customization mode.");
        var paths = fields.GetValueOrDefault("paths") ?? [];
        foreach (var path in paths) PathGlob.Validate(path);
        if (!skill && paths.Length == 0) throw new InvalidDataException("Dynamic Rule requires at least one path pattern.");
        return new(name, description, modes, paths, text[Math.Min(text.Length, end + 5)..]);
    }

    private static string Scalar(string value)
    {
        value = value.Trim();
        if (value.StartsWith('"'))
        {
            try { return JsonSerializer.Deserialize<string>(value) ?? throw new JsonException(); }
            catch (JsonException) { throw new InvalidDataException("Invalid quoted metadata string."); }
        }
        if (value.StartsWith('\''))
        {
            if (value.Length < 2 || !value.EndsWith('\'')) throw new InvalidDataException("Invalid quoted metadata string.");
            return value[1..^1].Replace("''", "'");
        }
        return value;
    }
}

internal static class PathGlob
{
    internal static void Validate(string pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern) || pattern.Length > 256 || Path.IsPathRooted(pattern) || pattern.StartsWith('\\') || pattern.Contains(':') ||
            pattern.Contains('\0') || pattern.Replace('\\', '/').Split('/').Any(part => part == "..") ||
            pattern.IndexOfAny(['[', ']', '{', '}', '!']) >= 0) throw new InvalidDataException("Invalid path pattern.");
    }

    internal static bool Matches(string pattern, string path)
    {
        pattern = pattern.Replace('\\', '/');
        var regex = new StringBuilder("\\A");
        for (var i = 0; i < pattern.Length; i++)
        {
            if (pattern[i] == '*' && i + 1 < pattern.Length && pattern[i + 1] == '*')
            {
                i++;
                if (i + 1 < pattern.Length && pattern[i + 1] == '/') { i++; regex.Append("(?:.*/)?"); }
                else regex.Append(".*");
            }
            else regex.Append(pattern[i] switch { '*' => "[^/]*", '?' => "[^/]", _ => Regex.Escape(pattern[i].ToString()) });
        }
        regex.Append("\\z");
        var options = RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;
        if (OperatingSystem.IsWindows()) options |= RegexOptions.IgnoreCase;
        return Regex.IsMatch(path.Replace('\\', '/'), regex.ToString(), options);
    }
}
