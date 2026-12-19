using System.Text;

namespace Janus.Runtime;

public sealed record TextSlice(string Text, bool Binary, bool Truncated);

/// <summary>Bounded text reads. Sniff the opened handle, accept Unicode BOMs and never decode with replacement.</summary>
public static class WorkspaceText
{
    private static readonly Encoding[] Encodings =
    [
        new UTF32Encoding(false, true, true), new UTF32Encoding(true, true, true),
        new UnicodeEncoding(false, true, true), new UnicodeEncoding(true, true, true), new UTF8Encoding(true, true)
    ];
    private static readonly Encoding Utf8 = new UTF8Encoding(false, true);

    internal static Encoding DetectEncoding(ReadOnlySpan<byte> bytes)
    {
        foreach (var candidate in Encodings)
            if (bytes.StartsWith(candidate.Preamble)) return candidate;
        return Utf8;
    }

    public static string? MediaType(ReadOnlySpan<byte> data)
    {
        if (data.StartsWith(new byte[] {137,80,78,71,13,10,26,10})) return "image/png";
        if (data.StartsWith(new byte[] {255,216,255})) return "image/jpeg";
        if (data.StartsWith("GIF89a"u8) || data.StartsWith("GIF87a"u8)) return "image/gif";
        if (data.StartsWith("RIFF"u8) && data.Length >= 12 && data[8..].StartsWith("WEBP"u8)) return "image/webp";
        if (data.StartsWith("%PDF-"u8)) return "application/pdf";
        if (data.StartsWith("PK\x03\x04"u8)) return "application/zip";
        if (data.StartsWith("MZ"u8) && data.Contains((byte)0)) return "application/x-msdownload";
        return null;
    }

    public static TextSlice Read(string full, int limit, int? startLine = null, int? endLine = null,
        int startChar = 0, CancellationToken token = default)
    {
        using var stream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        Span<byte> header = stackalloc byte[512];
        var bytes = header[..stream.ReadAtLeast(header, header.Length, false)];
        var media = MediaType(bytes);
        TextSlice Binary() => new($"(binary: {media ?? "unknown type or invalid encoding"}, {stream.Length} bytes. " +
            (media?.StartsWith("image/", StringComparison.Ordinal) == true ? "Use GetImageInfo or ViewImage." : "Use a format-specific tool.") + ")", true, false);
        if (media is not null) return Binary();
        var encoding = DetectEncoding(bytes);
        stream.Position = encoding.Preamble.Length;
        using var reader = new StreamReader(stream, encoding, detectEncodingFromByteOrderMarks: false);
        var range = startLine.HasValue || endLine.HasValue;
        int first = Math.Max(1, startLine ?? 1), last = Math.Max(first, endLine ?? int.MaxValue);
        var text = new StringBuilder(Math.Min(limit, 8192));
        int line = 1, offset = 0, shown = 0;
        bool atStart = true, priorCr = false;
        try
        {
            Span<char> buffer = stackalloc char[4096];
            int n;
            while ((n = reader.Read(buffer)) > 0)
            {
                token.ThrowIfCancellationRequested();
                foreach (var c in buffer[..n])
                {
                    if (char.IsControl(c) && !char.IsWhiteSpace(c)) return Binary();
                    if (!range)
                    {
                        if (offset++ < startChar) continue;
                        if (text.Length >= limit) return Limited();
                        text.Append(c);
                        continue;
                    }
                    bool paired = priorCr && c == '\n';
                    priorCr = c == '\r';
                    if (paired) continue;
                    bool newline = c is '\n' or '\r';
                    if (line >= first && line <= last)
                    {
                        if (atStart) text.Append(line).Append('|');
                        if (text.Length >= limit) return Limited();
                        text.Append(newline ? '\n' : c);
                        shown = line;
                    }
                    if (newline) line++;
                    atStart = newline;
                }
            }
        }
        catch (DecoderFallbackException) { return Binary(); }

        if (!range) return new(text.ToString(), false, false);
        int total = atStart ? line - 1 : line;
        if (total == 0) return new("(empty file)", false, false);
        if (first > total) return new($"(startLine {first} exceeds file length of {total} lines)", false, false);
        if (text.Length > 0 && text[^1] != '\n') text.Append('\n');
        return new(text.Append($"(showing lines {first}-{shown} of {total})").ToString(), false, false);

        TextSlice Limited()
        {
            if (text.Length > 0 && char.IsHighSurrogate(text[^1])) text.Length--;
            var next = range ? $"line {line}, use startChar for long lines" : $"startChar={startChar + text.Length}";
            return new(text.Append($"\n(truncated; {next})").ToString(), false, true);
        }
    }
}
