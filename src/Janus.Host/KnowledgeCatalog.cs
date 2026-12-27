using System.Collections.Immutable;
using System.Text;
using Janus.Runtime;

namespace Janus.Host;

internal sealed class KnowledgeCatalog(string dataDirectory)
{
    private sealed record Skill(SkillInfo Info, string Root, string Directory, string Body, bool Packaged = false);
    private sealed record Memory(MemoryInfo Info, string Text);
    private sealed record Rule(PathRuleInfo Info, string Text);

    internal (KnowledgeDiscovery Discovery, CustomizationSnapshot Snapshot) Build(string workspace, string mode, string? workMode = null,
        IReadOnlyList<PluginPackage>? plugins = null)
    {
        var supported = mode is "coding" or "cowork";
        var skills = new List<Skill>();
        var memories = new List<Memory>();
        var rules = new List<Rule>();
        var diagnostics = new List<KnowledgeDiagnostic>();
        AddPlugins(KnowledgeScope.Global);
        Scan(dataDirectory, "customizations", KnowledgeScope.Global);
        AddPlugins(KnowledgeScope.Workspace);
        if (!string.IsNullOrWhiteSpace(workspace)) Scan(workspace, ".janus", KnowledgeScope.Workspace);
        var truncated = false;
        var index = supported ? Index(skills, memories, out truncated) : "";
        var discovery = new KnowledgeDiscovery(skills.Select(skill => skill.Info).ToImmutableArray(), memories.Select(memory => memory.Info).ToImmutableArray(),
            rules.Select(rule => rule.Info).ToImmutableArray(), diagnostics.ToImmutableArray()) { RuntimeSupported = supported, IndexTruncated = supported && truncated };
        var canWrite = supported && (mode != "coding" || WorkModes.Resolve(workMode).AllowWriteFile);
        var access = supported ? new Access(dataDirectory, workspace, canWrite, skills.Where(s => s.Info.Applicable), memories, rules.Where(r => r.Info.Applicable)) : null;
        return (discovery, access is null ? CustomizationSnapshot.Empty : new(index, access));

        void AddPlugins(KnowledgeScope scope)
        {
            foreach (var plugin in plugins ?? [])
            {
                if (plugin.Info.Scope != scope) continue;
                var idPrefix = "plugins/" + plugin.Info.Id;
                foreach (var skill in plugin.Skills.OrderBy(skill => skill.Path, StringComparer.Ordinal))
                {
                    var id = CustomizationFiles.ScopeId(scope, idPrefix + "/skills/" + Path.GetFileName(skill.Path));
                    var directory = plugin.Info.Location + "/" + skill.Path;
                    var info = new SkillInfo(id, skill.Metadata.Name!, skill.Metadata.Description!, scope, directory + "/SKILL.md",
                        skill.Version, supported && skill.Metadata.Applies(mode));
                    skills.Add(new(info, plugin.ScopeRoot, directory, skill.Metadata.Body, Packaged: true));
                }
                foreach (var rule in plugin.Rules.OrderBy(rule => rule.Path, StringComparer.Ordinal))
                {
                    if (rule.Metadata is not { } metadata) continue;
                    var id = CustomizationFiles.ScopeId(scope, idPrefix + "/rules/" + Path.GetFileName(rule.Path));
                    rules.Add(new(new(id, scope, plugin.Info.Location + "/" + rule.Path, CustomizationText.Hash(rule.Text),
                        metadata.Paths.ToImmutableArray(), supported && metadata.Applies(mode)), metadata.Body));
                }
            }
        }

        void Scan(string root, string prefix, KnowledgeScope scope)
        {
            foreach (var folder in Names(root, prefix + "/skills", scope, directories: true))
            {
                var location = prefix + "/skills/" + folder + "/SKILL.md";
                try
                {
                    if (!CustomizationFiles.ValidName(folder)) throw new InvalidDataException("Invalid Skill directory name.");
                    var directory = Janus.Runtime.WorkspacePath.Resolve(root, prefix + "/skills");
                    var package = Janus.Runtime.WorkspacePath.Resolve(directory, folder);
                    var text = CustomizationFiles.Read(package, "SKILL.md");
                    var metadata = CustomizationMarkdown.Parse(text, skill: true);
                    var info = new SkillInfo(CustomizationFiles.ScopeId(scope, folder), metadata.Name!, metadata.Description!, scope,
                        location, CustomizationText.Hash(text), supported && metadata.Applies(mode));
                    skills.Add(new(info, root, prefix + "/skills/" + folder, metadata.Body));
                }
                catch (Exception ex) when (CustomizationFiles.Unavailable(ex)) { diagnostics.Add(new(scope, location, "Skill is unreadable, invalid, oversized, or outside its scope.")); }
            }
            foreach (var file in Names(root, prefix + "/memory", scope, directories: false))
            {
                var location = prefix + "/memory/" + file;
                try
                {
                    var name = Path.GetFileNameWithoutExtension(file);
                    if (!CustomizationFiles.ValidName(name)) throw new InvalidDataException("Invalid Memory name.");
                    var directory = Janus.Runtime.WorkspacePath.Resolve(root, prefix + "/memory");
                    var text = CustomizationFiles.Read(directory, file);
                    var title = text.Split('\n').FirstOrDefault(line => line.StartsWith("# ", StringComparison.Ordinal))?.TrimStart('#', ' ', '\t').TrimEnd('\r') ?? name;
                    title = CustomizationText.Limit(title, 40, out _);
                    memories.Add(new(new(CustomizationFiles.ScopeId(scope, name), title, scope, location, CustomizationText.Hash(text)), text));
                }
                catch (Exception ex) when (CustomizationFiles.Unavailable(ex)) { diagnostics.Add(new(scope, location, "Memory is unreadable, oversized, or outside its scope.")); }
            }
            foreach (var file in Names(root, prefix + "/rules", scope, directories: false))
            {
                var location = prefix + "/rules/" + file;
                try
                {
                    var directory = Janus.Runtime.WorkspacePath.Resolve(root, prefix + "/rules");
                    var path = Janus.Runtime.WorkspacePath.Resolve(directory, file);
                    if (!CustomizationMarkdown.HasPaths(path)) continue;
                    var text = CustomizationFiles.Read(directory, file);
                    var metadata = CustomizationMarkdown.Parse(text, skill: false);
                    rules.Add(new(new(CustomizationFiles.ScopeId(scope, "rules/" + file), scope, location, CustomizationText.Hash(text),
                        metadata.Paths.ToImmutableArray(), supported && metadata.Applies(mode)), metadata.Body));
                }
                catch (Exception ex) when (CustomizationFiles.Unavailable(ex)) { diagnostics.Add(new(scope, location, "Dynamic Rule is unreadable, invalid, oversized, or outside its scope.")); }
            }
        }

        IReadOnlyList<string> Names(string root, string relative, KnowledgeScope scope, bool directories)
        {
            try
            {
                if (!Directory.Exists(root)) return [];
                var directory = Janus.Runtime.WorkspacePath.Resolve(root, relative);
                if (!Directory.Exists(directory)) return [];
                var paths = directories ? Directory.EnumerateDirectories(directory) : Directory.EnumerateFiles(directory);
                var names = paths.Select(Path.GetFileName).Where(name => name is not null && (directories || name.EndsWith(".md", StringComparison.Ordinal)))
                    .Take(CustomizationFiles.MaxEntries + 1).ToArray();
                if (names.Length > CustomizationFiles.MaxEntries)
                {
                    diagnostics.Add(new(scope, relative, "Customization directory exceeds 128 entries and was skipped."));
                    return [];
                }
                return names.Order(StringComparer.Ordinal).Select(name => name!).ToArray();
            }
            catch (Exception ex) when (CustomizationFiles.Unavailable(ex))
            {
                diagnostics.Add(new(scope, relative, "Customization directory is inaccessible or outside its scope."));
                return [];
            }
        }
    }

    private static string Index(IReadOnlyList<Skill> skills, IReadOnlyList<Memory> memories, out bool truncated)
    {
        var omitted = false;
        var sections = new List<string>();
        Add("Available Skills (load with LoadSkill; /skill <id> selects one explicitly):", skills.Where(s => s.Info.Applicable)
            .Select(s => (s.Info.Scope, s.Info.Id, Line(s.Info.Id + " | " + s.Info.Name + " | " + s.Info.Description))));
        Add("Available Memory (read with ReadMemory; global and workspace notes are additive):", memories.Select(m => (m.Info.Scope, m.Info.Id, Line(m.Info.Id + " | " + m.Info.Title))));
        truncated = omitted;
        return string.Join("\n\n", sections) + (omitted ? "\n[Some customization index entries were omitted to fit the token budget.]" : "");

        string Line(string text)
        {
            var line = CustomizationText.Limit(string.Join(" ", text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)), 160, out var clipped);
            omitted |= clipped;
            return line;
        }
        void Add(string heading, IEnumerable<(KnowledgeScope Scope, string Id, string Text)> entries)
        {
            var rows = new List<(KnowledgeScope Scope, string Id, string Text)>();
            var budget = CustomizationText.IndexTokens / 2 - CustomizationText.Tokens(heading) - 20;
            foreach (var entry in entries.OrderByDescending(entry => entry.Scope).ThenBy(entry => entry.Id, StringComparer.Ordinal))
            {
                var cost = CustomizationText.Tokens(entry.Text + "\n");
                if (cost > budget) { omitted = true; continue; }
                budget -= cost;
                rows.Add(entry);
            }
            if (rows.Count > 0) sections.Add(heading + "\n" + string.Join("\n", rows.OrderBy(row => row.Scope).ThenBy(row => row.Id, StringComparer.Ordinal).Select(row => row.Text)));
        }
    }

    private sealed class Access(string dataDirectory, string workspace, bool canWrite, IEnumerable<Skill> skills,
        IEnumerable<Memory> memories, IEnumerable<Rule> rules) : ICustomizationAccess
    {
        private readonly object _gate = new();
        private readonly Skill[] _skills = skills.ToArray();
        private readonly Dictionary<string, Memory> _memory = memories.ToDictionary(memory => memory.Info.Id, StringComparer.Ordinal);
        private readonly Rule[] _rules = rules.ToArray();
        private readonly HashSet<string> _loadedSkills = new(StringComparer.Ordinal);

        private Skill Skill(string id)
        {
            var exact = _skills.FirstOrDefault(skill => skill.Info.Id == id);
            if (exact is not null) return exact;
            var matches = _skills.Where(skill => skill.Info.Name == id).OrderByDescending(skill => skill.Info.Scope).ToArray();
            if (matches.Length == 0) throw new InvalidOperationException("Skill is missing or not applicable; use an indexed Skill ID.");
            if (matches.Count(skill => skill.Info.Scope == matches[0].Info.Scope) > 1) throw new InvalidOperationException("Skill name is ambiguous; use its qualified ID.");
            return matches[0];
        }

        public KnowledgeDocument LoadSkill(string id)
        {
            var skill = Skill(id);
            lock (_gate) _loadedSkills.Add(skill.Info.Id);
            return new(skill.Info.Id, skill.Info.Scope, skill.Info.Version, skill.Body);
        }

        public KnowledgeDocument ReadSkillResource(string id, string relativePath)
        {
            var skill = Skill(id);
            lock (_gate)
                if (!_loadedSkills.Contains(skill.Info.Id)) throw new InvalidOperationException("Load the Skill before reading its resources.");
            if (relativePath.Length is 0 or > 512 || Path.IsPathRooted(relativePath)) throw new InvalidOperationException("Skill resource path must be relative and at most 512 characters.");
            if (skill.Packaged)
            {
                var resource = PluginPackageFiles.ResolveResource(skill.Root, skill.Directory, relativePath);
                var body = CustomizationFiles.Read(Path.GetDirectoryName(resource)!, Path.GetFileName(resource));
                return new(skill.Info.Id + "/" + relativePath, skill.Info.Scope, CustomizationText.Hash(body), body);
            }
            var packages = Janus.Runtime.WorkspacePath.Resolve(skill.Root, Path.GetDirectoryName(skill.Directory)!);
            var directory = Janus.Runtime.WorkspacePath.Resolve(packages, Path.GetFileName(skill.Directory));
            var path = Janus.Runtime.WorkspacePath.Resolve(directory, relativePath);
            var text = CustomizationFiles.Read(directory, relativePath);
            var normalized = Path.GetRelativePath(Janus.Runtime.WorkspacePath.CanonicalDirectory(directory), path).Replace('\\', '/');
            return new(skill.Info.Id + "/" + normalized, skill.Info.Scope, CustomizationText.Hash(text), text);
        }

        public KnowledgeDocument ReadMemory(string id)
        {
            lock (_gate)
            {
                if (!_memory.TryGetValue(id, out var memory)) throw new InvalidOperationException("Memory is missing; use an indexed qualified ID.");
                return new(id, memory.Info.Scope, memory.Info.Version, memory.Text);
            }
        }

        public IReadOnlyList<MemoryMatch> SearchMemory(string query, string scope)
        {
            if (string.IsNullOrWhiteSpace(query) || query.Length > 256) throw new InvalidOperationException("Memory query must contain 1–256 characters.");
            if (scope is not ("all" or "global" or "workspace")) throw new InvalidOperationException("Memory scope must be global, workspace, or all.");
            lock (_gate) return _memory.Values.OrderBy(memory => memory.Info.Scope).ThenBy(memory => memory.Info.Id, StringComparer.Ordinal)
                .Where(memory => scope == "all" || memory.Info.Scope == (scope == "global" ? KnowledgeScope.Global : KnowledgeScope.Workspace))
                .Select(memory => (memory, index: memory.Text.IndexOf(query, StringComparison.OrdinalIgnoreCase)))
                .Where(match => match.index >= 0).Take(10).Select(match => new MemoryMatch(match.memory.Info.Id, match.memory.Info.Title, match.memory.Info.Scope,
                    match.memory.Info.Version, CustomizationText.Limit(match.memory.Text[Math.Max(0, match.index - 40)..], 80, out _))).ToArray();
        }

        public MemoryWriteResult WriteMemory(string scope, string name, string text, string? expectedVersion, CancellationToken cancellationToken)
        {
            if (!canWrite) throw new InvalidOperationException("Memory writes are unavailable in this mode.");
            if (scope is not ("global" or "workspace")) throw new InvalidOperationException("Memory scope must be global or workspace.");
            if (!CustomizationText.ValidMemoryName(name)) throw new InvalidOperationException("Memory name must be a simple name without .md.");
            var layer = scope == "global" ? KnowledgeScope.Global : KnowledgeScope.Workspace;
            var id = CustomizationFiles.ScopeId(layer, name);
            lock (_gate)
            {
                var version = expectedVersion ?? _memory.GetValueOrDefault(id)?.Info.Version;
                var result = MemoryFiles.Write(dataDirectory, workspace, layer, name, text, version, cancellationToken);
                _memory[id] = new(new(id, name, layer, (layer == KnowledgeScope.Global ? "customizations" : ".janus") + "/memory/" + name + ".md", result.Version), text);
                return result;
            }
        }

        public IReadOnlyList<KnowledgeDocument> PathRules(string relativePath)
        {
            var path = Janus.Runtime.WorkspacePath.Resolve(workspace, relativePath);
            var relative = Path.GetRelativePath(Janus.Runtime.WorkspacePath.CanonicalDirectory(workspace), path).Replace('\\', '/');
            return _rules.Where(rule => rule.Info.Paths.Any(pattern => PathGlob.Matches(pattern, relative)))
                .Select(rule => new KnowledgeDocument(rule.Info.Id, rule.Info.Scope, rule.Info.Version, rule.Text)).ToArray();
        }
    }
}

internal static class MemoryFiles
{
    internal static MemoryWriteResult Write(string dataDirectory, string workspace, KnowledgeScope scope, string name, string text,
        string? expectedVersion, CancellationToken cancellationToken)
    {
        if (!CustomizationText.MayStoreMemory(text)) throw new InvalidOperationException("Memory text exceeds its limit or contains credential material.");
        var root = scope == KnowledgeScope.Global ? dataDirectory : workspace;
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) throw new InvalidOperationException("Memory scope directory is unavailable.");
        var relative = (scope == KnowledgeScope.Global ? "customizations" : ".janus") + "/memory";
        var directory = Janus.Runtime.WorkspacePath.Resolve(root, relative);
        Directory.CreateDirectory(directory);
        directory = Janus.Runtime.WorkspacePath.Resolve(root, relative);
        var filename = name + ".md";
        var target = Janus.Runtime.WorkspacePath.Resolve(directory, filename);
        // Capacity is shared by all names. Serialize the count and rename across writers.
        var lockPath = Janus.Runtime.WorkspacePath.Resolve(directory, ".memory.lock");
        using var writeLock = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var current = File.Exists(target) ? CustomizationText.Hash(CustomizationFiles.Read(directory, filename)) : null;
        if (current != expectedVersion) throw new InvalidOperationException("Memory changed since this Turn's snapshot; read the latest version in a new Turn before replacing it.");
        if (current is null && Directory.EnumerateFiles(directory)
            .Where(path => path.EndsWith(".md", StringComparison.Ordinal))
            .Skip(CustomizationFiles.MaxEntries - 1).Any())
            throw new InvalidOperationException($"Memory directory is full ({CustomizationFiles.MaxEntries} entries). Update an existing note.");
        var temporary = Janus.Runtime.WorkspacePath.Resolve(directory, "." + name + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            File.WriteAllText(temporary, text, new UTF8Encoding(false));
            cancellationToken.ThrowIfCancellationRequested();
            var freshTarget = Janus.Runtime.WorkspacePath.Resolve(directory, filename);
            if (freshTarget != target || (File.Exists(target) ? CustomizationText.Hash(CustomizationFiles.Read(directory, filename)) : null) != current)
                throw new InvalidOperationException("Memory changed while preparing its write; retry from a new Turn.");
            File.Move(temporary, target, overwrite: true);
        }
        finally { try { File.Delete(temporary); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
        return new(CustomizationFiles.ScopeId(scope, name), scope, CustomizationText.Hash(text), text.Length);
    }
}
