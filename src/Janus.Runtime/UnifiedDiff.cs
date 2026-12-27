using System.Text;

namespace Janus.Runtime;

internal static class UnifiedDiff
{
    private const int ContextLines = 3;
    private const int MaxLcsMatrixCells = 2_000_000;
    internal const int MaxPatchChars = 64 * 1024;

    private const string Truncation = "\n... (diff truncated)\n";
    internal sealed record DiffResult(string Patch, int Added, int Removed, bool Truncated = false);

    internal static DiffResult Build(string path, string? before, string after)
    {
        var normalizedPath = OperatingSystem.IsWindows() ? path.Replace('\\', '/') : path;
        var oldLines = before is null ? Array.Empty<string>() : SplitLines(before);
        var newLines = SplitLines(after);

        if (before is not null && string.Equals(before, after, StringComparison.Ordinal))
        {
            return new DiffResult(string.Empty, 0, 0);
        }

        var edits = ComputeEdits(oldLines, newLines);
        var added = 0;
        var removed = 0;
        foreach (var op in edits)
        {
            if (op.Kind == EditKind.Insert) added++;
            else if (op.Kind == EditKind.Delete) removed++;
        }

        var sb = new StringBuilder();
        DiffResult Truncate()
        {
            var length = Math.Min(sb.Length, MaxPatchChars - Truncation.Length);
            if (length > 0 && char.IsHighSurrogate(sb[length - 1])) length--;
            sb.Length = length;
            if (length > 0 && sb[length - 1] == '\n') sb.Length--;
            return new(sb.Append(Truncation).ToString(), added, removed, true);
        }

        sb.Append("--- ").Append(before is null ? "/dev/null" : "a/" + normalizedPath).Append('\n');
        sb.Append("+++ b/").Append(normalizedPath).Append('\n');

        var changeIndices = new List<int>();
        for (var i = 0; i < edits.Count; i++)
        {
            if (edits[i].Kind != EditKind.Equal)
            {
                changeIndices.Add(i);
            }
        }

        if (sb.Length > MaxPatchChars) return Truncate();
        if (before != null)
        {
            // Report physical endings separately even if normalized text changed too.
            var count = 0;
            foreach (var (i, line) in Endings(before).Zip(Endings(after)).Index())
            {
                if (line.First == line.Second) continue;
                if (count++ == 0) sb.Append("Line endings:\n");
                // Keep space for the text hunks in a mixed edit.
                if (changeIndices.Count > 0 && count > 16) continue;
                sb.Append(i + 1).Append(": ").Append(line.First).Append(" → ").Append(line.Second).Append('\n');
                if (sb.Length > MaxPatchChars) return Truncate();
            }
            if (changeIndices.Count > 0 && count > 16)
                sb.Append("... ").Append(count - 16).Append(" more line ending changes\n");
        }
        if (changeIndices.Count == 0) return new(sb.ToString().TrimEnd('\n'), 0, 0);

        var hunkRanges = new List<(int Start, int End)>();
        var currentStart = Math.Max(0, changeIndices[0] - ContextLines);
        var currentEnd = Math.Min(edits.Count - 1, changeIndices[0] + ContextLines);

        for (var i = 1; i < changeIndices.Count; i++)
        {
            var nextStart = Math.Max(0, changeIndices[i] - ContextLines);
            var nextEnd = Math.Min(edits.Count - 1, changeIndices[i] + ContextLines);
            if (nextStart <= currentEnd + 1)
            {
                currentEnd = Math.Max(currentEnd, nextEnd);
            }
            else
            {
                hunkRanges.Add((currentStart, currentEnd));
                currentStart = nextStart;
                currentEnd = nextEnd;
            }
        }

        hunkRanges.Add((currentStart, currentEnd));

        foreach (var (start, end) in hunkRanges)
        {
            var oldStart = 0;
            var oldCount = 0;
            var newStart = 0;
            var newCount = 0;

            for (var i = start; i <= end; i++)
            {
                var edit = edits[i];
                if (edit.Kind is EditKind.Equal or EditKind.Delete)
                {
                    if (oldCount == 0) oldStart = edit.OldLine;
                    oldCount++;
                }

                if (edit.Kind is EditKind.Equal or EditKind.Insert)
                {
                    if (newCount == 0) newStart = edit.NewLine;
                    newCount++;
                }
            }

            if (oldCount == 0)
            {
                oldStart = start > 0 ? edits[start - 1].OldLine : 0;
            }

            if (newCount == 0)
            {
                newStart = start > 0 ? edits[start - 1].NewLine : 0;
            }

            sb.Append("@@ -").Append(oldStart).Append(',').Append(oldCount)
              .Append(" +").Append(newStart).Append(',').Append(newCount).Append(" @@\n");

            for (var i = start; i <= end; i++)
            {
                var edit = edits[i];
                sb.Append(edit.Kind switch
                {
                    EditKind.Insert => '+',
                    EditKind.Delete => '-',
                    _ => ' '
                });
                var room = MaxPatchChars - sb.Length;
                if (edit.Line.Length > room)
                {
                    if (room > 0) sb.Append(edit.Line.AsSpan(0, room));
                    return Truncate();
                }
                sb.Append(edit.Line);
                if (!edit.Line.EndsWith('\n')) sb.Append("\n\\ No newline at end of file\n");

                if (sb.Length > MaxPatchChars) return Truncate();
            }
        }

        return new DiffResult(sb.ToString().TrimEnd('\n'), added, removed);
    }

    internal static string SummaryLine(string verb, string path, DiffResult diff) =>
        $"{verb} {path} (+{diff.Added} -{diff.Removed})";

    private enum EditKind { Equal, Delete, Insert }

    private static IEnumerable<string> Endings(string text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n') yield return "LF";
            else if (text[i] == '\r')
            {
                if (i + 1 == text.Length || text[i + 1] != '\n') yield return "CR";
                else { i++; yield return "CRLF"; }
            }
        }
    }

    private readonly record struct EditOp(EditKind Kind, int OldLine, int NewLine, string Line);

    private static string[] SplitLines(string text)
    {
        if (text.Length == 0) return Array.Empty<string>();
        var lines = new List<string>();
        using var reader = new StringReader(text);
        while (reader.ReadLine() is { } line) lines.Add(line + "\n");
        if (text[^1] is not ('\n' or '\r')) lines[^1] = lines[^1][..^1];
        return lines.ToArray();
    }

    private static List<EditOp> ComputeEdits(string[] oldLines, string[] newLines)
    {
        var prefix = 0;
        while (prefix < oldLines.Length && prefix < newLines.Length
            && string.Equals(oldLines[prefix], newLines[prefix], StringComparison.Ordinal))
        {
            prefix++;
        }

        var oldEnd = oldLines.Length - 1;
        var newEnd = newLines.Length - 1;
        while (oldEnd >= prefix && newEnd >= prefix
            && string.Equals(oldLines[oldEnd], newLines[newEnd], StringComparison.Ordinal))
        {
            oldEnd--;
            newEnd--;
        }

        var ops = new List<EditOp>(oldLines.Length + newLines.Length);
        for (var i = 0; i < prefix; i++)
        {
            ops.Add(new EditOp(EditKind.Equal, i + 1, i + 1, oldLines[i]));
        }

        var midOldLen = oldEnd - prefix + 1;
        var midNewLen = newEnd - prefix + 1;

        if (midOldLen > 0 && midNewLen > 0 && (long)midOldLen * midNewLen <= MaxLcsMatrixCells)
        {
            var dp = new int[midOldLen + 1, midNewLen + 1];
            for (var i = midOldLen - 1; i >= 0; i--)
            {
                for (var j = midNewLen - 1; j >= 0; j--)
                {
                    if (string.Equals(oldLines[prefix + i], newLines[prefix + j], StringComparison.Ordinal))
                    {
                        dp[i, j] = dp[i + 1, j + 1] + 1;
                    }
                    else
                    {
                        dp[i, j] = dp[i + 1, j] >= dp[i, j + 1] ? dp[i + 1, j] : dp[i, j + 1];
                    }
                }
            }

            var oi = 0;
            var ni = 0;
            while (oi < midOldLen && ni < midNewLen)
            {
                if (string.Equals(oldLines[prefix + oi], newLines[prefix + ni], StringComparison.Ordinal))
                {
                    ops.Add(new EditOp(EditKind.Equal, prefix + oi + 1, prefix + ni + 1, oldLines[prefix + oi]));
                    oi++;
                    ni++;
                }
                else if (dp[oi + 1, ni] >= dp[oi, ni + 1])
                {
                    ops.Add(new EditOp(EditKind.Delete, prefix + oi + 1, prefix + ni, oldLines[prefix + oi]));
                    oi++;
                }
                else
                {
                    ops.Add(new EditOp(EditKind.Insert, prefix + oi, prefix + ni + 1, newLines[prefix + ni]));
                    ni++;
                }
            }

            while (oi < midOldLen)
            {
                ops.Add(new EditOp(EditKind.Delete, prefix + oi + 1, prefix + ni, oldLines[prefix + oi]));
                oi++;
            }

            while (ni < midNewLen)
            {
                ops.Add(new EditOp(EditKind.Insert, prefix + oi, prefix + ni + 1, newLines[prefix + ni]));
                ni++;
            }
        }
        else
        {
            for (var i = prefix; i <= oldEnd; i++)
            {
                ops.Add(new EditOp(EditKind.Delete, i + 1, prefix, oldLines[i]));
            }

            for (var j = prefix; j <= newEnd; j++)
            {
                ops.Add(new EditOp(EditKind.Insert, oldEnd + 1, j + 1, newLines[j]));
            }
        }

        var tailCount = oldLines.Length - (oldEnd + 1);
        for (var k = 0; k < tailCount; k++)
        {
            var oldIdx = oldEnd + 1 + k;
            var newIdx = newEnd + 1 + k;
            ops.Add(new EditOp(EditKind.Equal, oldIdx + 1, newIdx + 1, oldLines[oldIdx]));
        }

        return ops;
    }
}
