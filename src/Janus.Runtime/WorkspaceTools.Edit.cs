using System.ComponentModel;

namespace Janus.Runtime;

public sealed partial class WorkspaceTools
{
    [Description("Edit an existing workspace file by replacing exact text (oldText -> newText). Fails if oldText is missing or ambiguous unless replaceAll is true. Emits a unified diff.")]
    public async Task<string> EditFileAsync(string path, string oldText, string newText, bool replaceAll = false)
    {
        if (_request.Mode.Name == "coding" && _request.WorkMode is { AllowWriteFile: false })
        {
            _toolOutcome = ToolOutcome.Skipped;
            return "File edits are unavailable in this work mode.";
        }

        if (string.IsNullOrEmpty(oldText))
        {
            _toolOutcome = ToolOutcome.Failed;
            return "oldText cannot be empty. Use WriteFile to create or overwrite a file.";
        }

        var full = WorkspacePath.Resolve(_request.Workspace, path);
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
            var targetOld = oldText;
            var targetNew = newText ?? string.Empty;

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
                _toolOutcome = ToolOutcome.Failed;
                return $"Edit failed: oldText was not found in {path}. Read the relevant line range first to verify exact text and whitespace.";
            }

            if (matchLines.Count > 1 && !replaceAll)
            {
                _toolOutcome = ToolOutcome.Failed;
                var lines = string.Join(", ", matchLines.Take(10));
                return $"Edit failed: oldText matched {matchLines.Count} occurrences in {path} (lines: {lines}). Include more surrounding lines for a unique match or pass replaceAll=true.";
            }

            string after;
            if (replaceAll)
            {
                after = before.Replace(targetOld, targetNew, StringComparison.Ordinal);
            }
            else
            {
                var index = before.IndexOf(targetOld, StringComparison.Ordinal);
                after = string.Concat(before.AsSpan(0, index), targetNew, before.AsSpan(index + targetOld.Length));
            }

            if (string.Equals(before, after, StringComparison.Ordinal))
            {
                _toolOutcome = ToolOutcome.Skipped;
                return $"No changes made to {path} (newText matches oldText).";
            }

            var diff = UnifiedDiff.Build(path, before, after);
            var approvalId = Guid.NewGuid().ToString("N");
            var ctx = new ApprovalContext(
                ApprovalKind.WriteFile,
                UnifiedDiff.SummaryLine("Edit", path, diff),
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

            await File.WriteAllTextAsync(full, after, _cancellationToken).ConfigureAwait(false);
            await _emit(new FileChangeEvent(
                _request.ThreadId, _request.TurnId, approvalId + ":file", path, diff.Patch, FileChangeStatus.Applied)).ConfigureAwait(false);
            return $"Edited {path} (+{diff.Added} -{diff.Removed})";
        }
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
