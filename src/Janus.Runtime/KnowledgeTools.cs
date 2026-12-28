using System.ComponentModel;
using System.Text.Json;

namespace Janus.Runtime;

public sealed partial class WorkspaceTools
{
    private sealed record LoadedDocument(KnowledgeDocument Document, string Text, bool Truncated)
    {
        internal string Rendered => "### " + Document.Id + "\n" + Text + (Truncated ? "\n[Content truncated to fit the customization token budget.]" : "");
    }
    private readonly object _knowledgeLock = new();
    private readonly Dictionary<string, LoadedDocument> _loadedSkills = new(StringComparer.Ordinal);
    private readonly Dictionary<string, LoadedDocument> _loadedMemory = new(StringComparer.Ordinal);
    private readonly Dictionary<string, KnowledgeDocument> _pathRules = new(StringComparer.Ordinal);

    internal string ActiveCustomizationText
    {
        get
        {
            lock (_knowledgeLock)
            {
                return string.Join("\n\n", new[]
                {
                    Render(_loadedSkills, "Loaded Skills (task knowledge; no additional tool permissions):"),
                    Render(_loadedMemory, "Loaded Memory (context only; no additional tool permissions):"),
                    DynamicRulesTextLocked()
                }.Where(text => text.Length > 0));
            }
        }
    }

    private ICustomizationAccess Access => _request.Customizations.Access ?? throw new InvalidOperationException("Local customizations are unavailable in this mode.");

    internal CustomizationSnapshot SafeCustomizations => _request.Customizations with { IndexText = Safe(_request.Customizations.IndexText) };

    [Description("Load the body of an indexed Skill. Skill scripts are knowledge only; they are never executed by this tool.")]
    public Task<string> LoadSkillAsync(string skill) => LoadDocumentAsync("LoadSkill", skill, () => Access.LoadSkill(skill), _loadedSkills, CustomizationText.SkillTokens, CustomizationText.LoadedSkillTokens);

    [Description("Read a bounded text resource inside an already loaded Skill package. Use a relative path; this never executes scripts.")]
    public Task<string> ReadSkillResourceAsync(string skill, string path) => LoadDocumentAsync("ReadSkillResource", skill,
        () => Access.ReadSkillResource(skill, path), _loadedSkills, CustomizationText.SkillTokens, CustomizationText.LoadedSkillTokens);

    [Description("Read a global/<name> or workspace/<name> Memory note, including its version for safe replacement.")]
    public Task<string> ReadMemoryAsync(string id) => LoadDocumentAsync("ReadMemory", id, () => Access.ReadMemory(id), _loadedMemory, CustomizationText.MemoryTokens, CustomizationText.LoadedMemoryTokens);

    [Description("Search the current Turn's global and workspace Memory snapshots. Scope is all, global, or workspace; at most ten bounded excerpts are returned.")]
    public async Task<string> SearchMemoryAsync(string query, string scope = "all")
    {
        try
        {
            _cancellationToken.ThrowIfCancellationRequested();
            var matches = Access.SearchMemory(query, scope).Select(match => match with { Excerpt = Safe(match.Excerpt), Title = Safe(match.Title) }).ToArray();
            await Observe("SearchMemory", new { scope, count = matches.Length }, CommandExecutionStatus.Completed, $"Found {matches.Length} Memory notes.");
            return JsonSerializer.Serialize(matches);
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { return await Failure("SearchMemory", scope, ex); }
    }

    [Description("Persist a user-requested preference or project lesson as a Markdown Memory note. Scope is global or workspace. Requires separate approval; name excludes .md. Do not store credentials. Use the version returned by ReadMemory when replacing a note.")]
    public Task<string> WriteMemoryAsync(string scope, string name, string contents, string? expectedVersion = null) =>
        WriteMemoryCoreAsync(scope, name, contents, expectedVersion);

    private async Task<string> WriteMemoryCoreAsync(string scope, string name, string contents, string? expectedVersion, string? sourceHook = null)
    {
        try
        {
            if (_request.Mode.Name == "coding" && _request.WorkMode is { AllowWriteFile: false }) throw new InvalidOperationException("Memory writes are unavailable in this work mode.");
            _ = Access;
            if (scope is not ("global" or "workspace") || !CustomizationText.ValidMemoryName(name))
                throw new InvalidOperationException("Use global or workspace scope and a simple Memory name without .md.");
            if (Safe(name) != name || !MayStoreCustomizationText(name)) throw new InvalidOperationException("Memory names cannot contain credential material.");
            if (!MayStoreCustomizationText(contents))
                throw new InvalidOperationException("Memory text exceeds its limit or contains credential material.");
            if (sourceHook is not null && TryFindExistingMemory(scope + "/" + name) is { } existing)
            {
                if (existing.Text != contents) throw new InvalidOperationException("Extracted Memory cannot replace an existing note.");
                return JsonSerializer.Serialize(new { existing.Id, existing.Version, alreadyStored = true });
            }
            var approvalId = Guid.NewGuid().ToString("N");
            var hash = CustomizationText.Hash(contents);
            var metadata = new { scope, name, characters = contents.Length, version = hash, sourceHook };
            var approval = new ApprovalContext(ApprovalKind.WriteMemory,
                $"{(sourceHook is null ? "Write" : "Save BeforeCompact")} {scope} Memory '{Safe(name)}' ({contents.Length} characters; version {hash[..12]})", _request.Workspace,
                Path: Safe(scope + "/" + name), Arguments: Safe(JsonSerializer.Serialize(metadata)));
            var (allowed, denial) = await ApproveAsync(approval, approvalId);
            if (!allowed)
            {
                _toolOutcome = ToolOutcome.Declined;
                await Observe("WriteMemory", metadata, CommandExecutionStatus.Declined, "Memory write declined.");
                return CustomizationText.JsonError(Safe(denial ?? "Memory write declined."));
            }
            _cancellationToken.ThrowIfCancellationRequested();
            var result = Access.WriteMemory(scope, name, contents, expectedVersion, _cancellationToken);
            lock (_knowledgeLock) { _loadedMemory.Remove(result.Id); }
            await Observe("WriteMemory", new { result.Id, result.Scope, result.Version, result.Characters, sourceHook }, CommandExecutionStatus.Completed, "Wrote Memory " + result.Id + ".");
            return JsonSerializer.Serialize(result);
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { return await Failure("WriteMemory", scope is "global" or "workspace" ? scope : "", ex); }
    }

    private KnowledgeDocument? TryFindExistingMemory(string id)
    {
        try { return Access.ReadMemory(id); }
        catch (InvalidOperationException) { return null; }
    }

    [Description("Load Rules matching a workspace file before operating on it. ReadFile and WriteFile apply these automatically; use this before commands that access known files.")]
    public async Task<string> LoadPathRulesAsync(string path)
    {
        try
        {
            var result = await ApplyPathRulesAsync(path);
            return result.Text.Length == 0 ? "No path Rules apply." : result.Text;
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { return await Failure("LoadPathRules", path, ex); }
    }

    private async Task<string> LoadDocumentAsync(string operation, string target, Func<KnowledgeDocument> read,
        Dictionary<string, LoadedDocument> loaded, int documentTokens, int totalTokens)
    {
        try
        {
            _cancellationToken.ThrowIfCancellationRequested();
            var document = read();
            string text;
            bool truncated;
            lock (_knowledgeLock)
            {
                if (loaded.TryGetValue(document.Id, out var existing) && existing.Document.Version == document.Version)
                    return JsonSerializer.Serialize(new { document.Id, document.Version, alreadyLoaded = true });
                loaded.Remove(document.Id);
                var remaining = totalTokens - loaded.Values.Sum(value => CustomizationText.Tokens(value.Rendered + "\n\n")) - 80;
                if (remaining <= 0) throw new InvalidOperationException("The per-Turn customization content budget is exhausted.");
                text = CustomizationText.Limit(Safe(document.Text), Math.Min(remaining, documentTokens), out truncated);
                loaded[document.Id] = new(document, text, truncated);
            }
            await Observe(operation, new { document.Id, document.Scope, document.Version, characters = text.Length, truncated },
                CommandExecutionStatus.Completed, $"Loaded {document.Id} ({text.Length} characters{(truncated ? ", truncated" : "")}).");
            return JsonSerializer.Serialize(new { document.Id, document.Scope, document.Version, content = text, truncated });
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { return await Failure(operation, target, ex); }
    }

    private async Task<(bool Added, string Text)> ApplyPathRulesAsync(string path, string? target = null)
    {
        WorkspacePath.Resolve(_request.Workspace, path);
        if (_request.Customizations.Access is null) return (false, "");
        _cancellationToken.ThrowIfCancellationRequested();
        var newlyAdded = new List<KnowledgeDocument>();
        string dynamicText;
        lock (_knowledgeLock)
        {
            var rules = Access.PathRules(path);
            foreach (var rule in target == null || target == path ? rules : rules.Concat(Access.PathRules(target)))
            {
                if (_pathRules.TryAdd(rule.Id, rule))
                {
                    newlyAdded.Add(rule);
                }
            }

            dynamicText = DynamicRulesTextLocked();
        }

        foreach (var rule in newlyAdded)
        {
            await Observe("LoadPathRules", new { rule.Id, rule.Scope, rule.Version }, CommandExecutionStatus.Completed, "Loaded path Rule " + rule.Id + ".");
        }

        return (newlyAdded.Count > 0, dynamicText);
    }

    private string DynamicRulesTextLocked()
    {
        var parts = new Stack<string>();
        var budget = CustomizationText.RuleTokens - 60;
        var truncated = false;
        foreach (var rule in _pathRules.Values.OrderByDescending(rule => rule.Scope).ThenByDescending(rule => rule.Id, StringComparer.Ordinal))
        {
            var text = CustomizationText.Limit("### " + rule.Id + "\n" + Safe(rule.Text), Math.Max(0, budget), out var omitted);
            truncated |= omitted;
            if (text.Length == 0) continue;
            parts.Push(text);
            budget -= CustomizationText.Tokens(text + "\n\n");
        }
        return parts.Count == 0 ? "" : "Active path Rules (guidance only; tool permissions are unchanged):\n" + string.Join("\n\n", parts) +
            (truncated ? "\n[Some path Rules were omitted to fit the token budget.]" : "");
    }

    private static string Render(Dictionary<string, LoadedDocument> documents, string heading) => documents.Count == 0 ? "" : heading + "\n" +
        string.Join("\n\n", documents.Values.OrderBy(value => value.Document.Scope).ThenBy(value => value.Document.Id, StringComparer.Ordinal).Select(value => value.Rendered));

    private string Safe(string text)
    {
        text ??= "";
        foreach (var client in _mcp) text = client.Redact(text);
        if (_request.Model?.ApiKey is { Length: >= 8 } key) text = text.Replace(key, "[redacted]", StringComparison.Ordinal);
        return text;
    }

    private bool MayStoreCustomizationText(string text) => CustomizationText.MayStoreMemory(text) &&
        !_request.Customizations.Hooks.Any(hook => hook.ContainsSecret(text)) &&
        !_mcp.Any(client => client.ContainsSecret(text)) &&
        !(_request.Model?.ApiKey is { Length: >= 8 } key && text.Contains(key, StringComparison.Ordinal));

    private Task Observe(string operation, object metadata, CommandExecutionStatus status, string summary) =>
        EmitCustomizationAsync(new CustomizationEvent(
            _request.SessionId,
            _request.TurnId,
            Guid.NewGuid().ToString("N"),
            operation,
            Safe(JsonSerializer.Serialize(metadata)),
            status,
            Safe(summary)));

    private async Task<string> Failure(string operation, string target, Exception exception)
    {
        _toolOutcome = ToolOutcome.Failed;
        var message = exception is InvalidOperationException ? Safe(exception.Message) : "Customization is unavailable, invalid, or outside its scope.";
        await Observe(operation, new { target = CustomizationText.Limit(Safe(target), 80, out _) }, CommandExecutionStatus.Failed, message);
        return CustomizationText.JsonError(message);
    }
}
