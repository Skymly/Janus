using System.ComponentModel;

namespace Janus.Runtime;

public sealed record FileEditReplacement(string OldText, string NewText, bool ReplaceAll = false);

public sealed partial class WorkspaceTools
{
    [Description("Edit an existing workspace file by replacing exact text (oldText -> newText). Fails if oldText is missing or ambiguous unless replaceAll is true. Emits a unified diff.")]
    public async Task<string> EditFileAsync(string path, string oldText, string newText, bool replaceAll = false)
    {
        if (string.IsNullOrEmpty(oldText))
        {
            _toolOutcome = ToolOutcome.Failed;
            return "oldText cannot be empty. Use WriteFile to create or overwrite a file.";
        }

        return await ApplyFileEditsAsync(path, [new FileEditReplacement(oldText, newText ?? string.Empty, replaceAll)], isBatch: false).ConfigureAwait(false);
    }

    [Description("Apply multiple sequential exact-text edits to a single existing workspace file atomically in one call. Prefer this over repeated EditFile calls on the same file.")]
    public async Task<string> MultiEditFileAsync(string path, FileEditReplacement[] edits)
    {
        if (edits is null || edits.Length == 0)
        {
            _toolOutcome = ToolOutcome.Failed;
            return "MultiEditFile requires at least one edit entry.";
        }

        for (var i = 0; i < edits.Length; i++)
        {
            if (edits[i] is null || string.IsNullOrEmpty(edits[i].OldText))
            {
                _toolOutcome = ToolOutcome.Failed;
                return $"Edit #{i + 1} has empty oldText. Use WriteFile to create or overwrite a file.";
            }
        }

        return await ApplyFileEditsAsync(path, edits, isBatch: edits.Length > 1).ConfigureAwait(false);
    }

    private async Task<string> ApplyFileEditsAsync(string path, IReadOnlyList<FileEditReplacement> edits, bool isBatch)
    {
        if (_request.Mode.Name == "coding" && _request.WorkMode is { AllowWriteFile: false })
        {
            _toolOutcome = ToolOutcome.Skipped;
            return "File edits are unavailable in this work mode.";
        }

        var full = WorkspacePath.Resolve(_request.Workspace, path);
        if (!WorkspacePath.IsAllowedWritePath(_request.Workspace, full, _request.AllowedWritePaths))
        {
            _toolOutcome = ToolOutcome.Failed;
            var allowed = string.Join(", ", WorkspacePath.FormatRelativePaths(_request.Workspace,
                WorkspacePath.NormalizeAllowedPaths(_request.Workspace, _request.AllowedWritePaths)));
            return $"Edit denied: '{path}' is outside the allowed writable paths ({allowed}).";
        }
        if (Directory.Exists(full))
        {
            _toolOutcome = ToolOutcome.Skipped;
            return "(is a directory: " + path + ")";
        }

        if (!File.Exists(full))
        {
            _toolOutcome = ToolOutcome.Skipped;
            return "(missing file: " + path + ")";
        }

        var rules = await ApplyPathRulesAsync(path).ConfigureAwait(false);
        if (rules.Added)
        {
            _toolOutcome = ToolOutcome.Skipped;
            return "Path Rules were loaded. Review them before retrying EditFile; no file was modified.\n" + rules.Text;
        }

        using (await WorkspacePathLock.AcquireAsync(full, _cancellationToken).ConfigureAwait(false))
        {
            var before = await File.ReadAllTextAsync(full, _cancellationToken).ConfigureAwait(false);
            var current = before;
            for (var i = 0; i < edits.Count; i++)
            {
                var edit = edits[i];
                if (!TryApplySingleReplacement(current, path, edit.OldText, edit.NewText ?? string.Empty, edit.ReplaceAll, out var next, out var error))
                {
                    _toolOutcome = ToolOutcome.Failed;
                    return isBatch
                        ? $"MultiEdit failed at edit #{i + 1}/{edits.Count} (no changes written to {path}): {error}"
                        : error!;
                }

                current = next;
            }

            if (string.Equals(before, current, StringComparison.Ordinal))
            {
                _toolOutcome = ToolOutcome.Skipped;
                return $"No changes made to {path} (newText matches oldText).";
            }

            var diff = UnifiedDiff.Build(path, before, current);
            var approvalId = Guid.NewGuid().ToString("N");
            var verb = isBatch ? $"MultiEdit ({edits.Count})" : "Edit";
            var ctx = new ApprovalContext(
                ApprovalKind.WriteFile,
                UnifiedDiff.SummaryLine(verb, path, diff),
                _request.Workspace,
                Path: path);
            var (allowed, denial) = await ApproveAsync(ctx, approvalId).ConfigureAwait(false);
            if (!allowed)
            {
                _toolOutcome = ToolOutcome.Declined;
                await _emit(new FileChangeEvent(
                    _request.ThreadId, _request.TurnId, approvalId + ":file", path, diff.Patch, FileChangeStatus.Declined)).ConfigureAwait(false);
                return denial ?? "User declined the edit.";
            }

            await File.WriteAllTextAsync(full, current, _cancellationToken).ConfigureAwait(false);
            TrackEdit(path, before, current);
            var baseline = RecordFileBaseline(full, before);
            var netDiff = UnifiedDiff.Build(path, baseline, current);
            await _emit(new FileChangeEvent(
                _request.ThreadId, _request.TurnId, approvalId + ":file", path, netDiff.Patch, FileChangeStatus.Applied)).ConfigureAwait(false);
            return isBatch
                ? $"Edited {path} ({edits.Count} edits, +{diff.Added} -{diff.Removed})"
                : $"Edited {path} (+{diff.Added} -{diff.Removed})";
        }
    }

    private static bool TryApplySingleReplacement(
        string before,
        string path,
        string oldText,
        string newText,
        bool replaceAll,
        out string after,
        out string? error)
    {
        var targetOld = oldText;
        var targetNew = newText;

        // Match CRLF files seamlessly when the model supplies LF newlines.
        if (!before.Contains(targetOld, StringComparison.Ordinal)
            && before.Contains("\r\n", StringComparison.Ordinal)
            && !targetOld.Contains("\r\n", StringComparison.Ordinal)
            && targetOld.Contains('\n'))
        {
            var crlfOld = targetOld.Replace("\n", "\r\n", StringComparison.Ordinal);
            if (before.Contains(crlfOld, StringComparison.Ordinal))
            {
                targetOld = crlfOld;
                targetNew = targetNew.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\n", "\r\n", StringComparison.Ordinal);
            }
        }

        var matchLines = FindMatchLines(before, targetOld);
        if (matchLines.Count == 0)
        {
            after = before;
            error = $"Edit failed: oldText was not found in {path}. Read the relevant line range first to verify exact text and whitespace.";
            return false;
        }

        if (matchLines.Count > 1 && !replaceAll)
        {
            after = before;
            var lines = string.Join(", ", matchLines.Take(10));
            error = $"Edit failed: oldText matched {matchLines.Count} occurrences in {path} (lines: {lines}). Include more surrounding lines for a unique match or pass replaceAll=true.";
            return false;
        }

        if (replaceAll)
        {
            after = before.Replace(targetOld, targetNew, StringComparison.Ordinal);
        }
        else
        {
            var index = before.IndexOf(targetOld, StringComparison.Ordinal);
            after = string.Concat(before.AsSpan(0, index), targetNew, before.AsSpan(index + targetOld.Length));
        }

        error = null;
        return true;
    }

    private static List<int> FindMatchLines(string content, string needle)
    {
        var lines = new List<int>();
        var idx = 0;
        var currentLine = 1;
        var lastScanned = 0;

        while ((idx = content.IndexOf(needle, idx, StringComparison.Ordinal)) >= 0)
        {
            for (var i = lastScanned; i < idx; i++)
            {
                if (content[i] == '\n') currentLine++;
            }

            lines.Add(currentLine);
            lastScanned = idx;
            idx += needle.Length;
        }

        return lines;
    }
}
