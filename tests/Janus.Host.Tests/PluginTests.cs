using System.Text.Json;
using Janus.Ahp;
using Janus.Host;
using Janus.Runtime;

namespace Janus.Host.Tests;

public class PluginTests
{
    [Fact]
    public async Task InstallationAndActivationFeedAllFourPrimitivesIntoOnlyTheNewTurn()
    {
        using var files = new KnowledgeFixture();
        var source = CreatePackage(files.Root, "review-source", """
            {"schemaVersion":1,"id":"review-kit","version":"1.0.0","rules":["rules/review.md","rules/source.md"],
             "skills":["skills/review"],"mcpServers":["mcp/plugin-tools.json"],"hooks":["hooks/plugin-check.json"]}
            """);
        Write(source, "rules/review.md", "PLUGIN-STATIC-RULE");
        Write(source, "rules/source.md", "---\npaths: [\"src/**/*.cs\"]\n---\nPLUGIN-PATH-RULE");
        Write(source, "skills/review/SKILL.md", KnowledgeCatalogTests.Skill("review", "Review package", "PLUGIN-SKILL-BODY"));
        Write(source, "skills/review/references/checklist.md", "PLUGIN-SKILL-RESOURCE");
        Write(source, "mcp/plugin-tools.json", """{"command":"package-tools","args":["PRIVATE-PACKAGE-ARG"]}""");
        Write(source, "hooks/plugin-check.json", JsonSerializer.Serialize(new { @event = "BeforeTurnStart", command = HookTestFiles.PowerShell }));
        Write(source, "rules/unlisted.md", "UNDECLARED-RULE");
        Write(source, "memory/personal.md", "UNDECLARED-MEMORY");
        files.Local("rules/base.md", "WORKSPACE-RULE");

        var engine = new KnowledgeTurnTests.CapturingEngine(hold: true);
        var started = 0;
        var mcp = new LeaseProbe();
        await using var host = new JanusHost(files.Data, engine, null, (_, _, _) => { Interlocked.Increment(ref started); return mcp; });
        var thread = host.CreateSession("Plugin turn", files.Workspace);
        Assert.True(host.InstallPlugin(thread, KnowledgeScope.Workspace, source, out var error), error);
        var installed = Assert.Single(Discover(host, thread).Plugins);
        Assert.Equal(PluginAvailability.Disabled, installed.Availability);
        Assert.Equal(5, installed.Members.Length);
        Assert.False(host.InstallPlugin(thread, installed.Scope, source, out error));
        Assert.Contains("already exists", error);
        Assert.Empty(Knowledge(host, thread).Skills);
        Assert.Empty(Knowledge(host, thread).Hooks.Definitions);
        Assert.DoesNotContain(Mcp(host, thread).Definitions, definition => definition.Name == "plugin-tools");
        Assert.False(host.TryStartTurn(thread, "/skill review", out _));

        Enable(host, thread, installed);
        var skill = Assert.Single(Knowledge(host, thread).Skills);
        Assert.Equal("workspace/plugins/review-kit/skills/review", skill.Id);
        Assert.Empty(Knowledge(host, thread).Memories);
        var hook = Assert.Single(Knowledge(host, thread).Hooks.Definitions);
        var server = Mcp(host, thread).Definitions.Single(row => row.Name == "plugin-tools");
        Assert.Equal(HookAvailability.TrustRequired, hook.Availability);
        Assert.Equal(McpAvailability.TrustRequired, server.Reason);
        Assert.True(host.SetHookTrust(thread, hook.DefinitionId, hook.ConfigHash, true, out error), error);
        Assert.True(host.SetMcpDefinitionTrust(thread, server.DefinitionId, server.ConfigHash, true, out error), error);
        Assert.Equal(0, Volatile.Read(ref started));

        Assert.True(host.TryStartTurn(thread, "/skill review", out error), error);
        await HostTurns.WaitFor(() => engine.Requests.Count == 1);
        var first = engine.Requests.Single();
        Assert.Equal("PLUGIN-STATIC-RULE\n\nWORKSPACE-RULE", first.Rules.Text);
        Assert.Equal(first.Rules.Text.Length, Mcp(host, thread).RuleCharacters);
        Assert.Equal(skill.Id, first.Customizations.RequestedSkill);
        Assert.Equal("PLUGIN-SKILL-BODY", first.Customizations.Access!.LoadSkill(skill.Id).Text);
        Assert.Equal("PLUGIN-SKILL-RESOURCE", first.Customizations.Access.ReadSkillResource(skill.Id, "references/checklist.md").Text);
        Assert.Equal("PLUGIN-PATH-RULE", Assert.Single(first.Customizations.Access.PathRules("src/lib/check.cs")).Text);
        Assert.Throws<InvalidOperationException>(() => first.Customizations.Access.ReadSkillResource(skill.Id, "../review/SKILL.md"));
        var lease = Assert.Single(first.Extra, client => client.ServerName == "plugin-tools");
        Assert.Single(await lease.ListToolsAsync(CancellationToken.None));
        Assert.Equal(1, Volatile.Read(ref started));

        Assert.True(host.QueueTurn(thread, "next turn", out error), error);
        Enable(host, thread, installed, enabled: false);
        Assert.False(host.SetMcpOverride(thread, "plugin-tools", McpOverride.Enable, out _));
        Assert.False(host.SetHookOverride(thread, "plugin-check", HookOverride.Enable, out _));
        Assert.False(mcp.Disposed);
        Assert.Single(await lease.ListToolsAsync(CancellationToken.None));
        engine.Release.SetResult();
        await HostTurns.WaitFor(() => engine.Requests.Count == 2 && !host.IsTurnActive(thread) && mcp.Disposed);

        var second = engine.Requests.Last();
        Assert.Equal("WORKSPACE-RULE", second.Rules.Text);
        Assert.DoesNotContain("review-kit", second.Customizations.IndexText);
        Assert.Empty(second.Customizations.Access!.PathRules("src/lib/check.cs"));
        Assert.DoesNotContain(second.Extra, client => client.ServerName == "plugin-tools");
        Assert.Empty(Knowledge(host, thread).Hooks.Definitions);
        Assert.DoesNotContain("PRIVATE-PACKAGE-ARG", File.ReadAllText(Path.Combine(files.Data, "rollout.jsonl")));
    }

    [Fact]
    public async Task PackagedHooksUseTheExistingTrustApprovalAndWorkModeGates()
    {
        using var files = new KnowledgeFixture();
        HookTestFiles.Add(files, "packaged", HookStage.BeforeTurnStart, "");
        var original = Path.Combine(files.Workspace, ".janus/hooks/packaged.json");
        var source = CreatePackage(files.Root, "source", """{"schemaVersion":1,"id":"script","version":"1","hooks":["packaged.json"]}""");
        File.Move(original, Path.Combine(source, "packaged.json"));
        await using var host = new JanusHost(files.Data, new CodingLiteTurnEngine(new HookTurnTests.HookModel()));
        var thread = host.CreateSession("Plugin Hook", files.Workspace);
        Assert.True(host.InstallPlugin(thread, KnowledgeScope.Global, source, out var error), error);
        Enable(host, thread, Assert.Single(Discover(host, thread).Plugins));
        Assert.True(host.TryStartTurn(thread, "untrusted", out error), error);
        await HostTurns.WaitFor(() => !host.IsTurnActive(thread));
        var marker = Path.Combine(files.Workspace, "packaged.input.json");
        Assert.False(File.Exists(marker));

        var launch = Assert.Single(HookTestFiles.TrustAll(host, thread));
        Assert.True(host.SetSessionApprovalPolicy(thread, "auto", out error), error);
        Assert.True(host.TryStartTurn(thread, "trusted", out error), error);
        await HostTurns.WaitFor(() => HostTurns.HasKind(host, thread, "RunHook"));
        Assert.False(File.Exists(marker));
        Assert.True(host.ResolveApproval(thread, HostTurns.FindKind(host, thread, "RunHook"), accept: true));
        await HostTurns.WaitFor(() => !host.IsTurnActive(thread));
        Assert.True(File.Exists(marker));
        Assert.Equal("Completed", HookTurnTests.Outcome(Assert.Single(HookTurnTests.HookItems(host.FindSession(thread)!.Turns.Last()))));

        File.Delete(marker);
        Assert.True(host.SetHookOverride(thread, launch.Name, HookOverride.Enable, out error), error);
        Assert.True(host.SetSessionWorkMode(thread, "ask", out error), error);
        Assert.True(host.TryStartTurn(thread, "read-only", out error), error);
        await HostTurns.WaitFor(() => !host.IsTurnActive(thread));
        Assert.False(File.Exists(marker));
        Assert.Equal(HookAvailability.ReadOnlyWorkMode, Assert.Single(Knowledge(host, thread).Hooks.Definitions).Availability);
    }

    [Fact]
    public async Task CollisionsAreReportedWhileDisabledAndResolveByScopeAndSource()
    {
        using var files = new KnowledgeFixture();
        var global = WriteCollisionPackage(files.Root, "global-kit", "kit");
        var workspace = WriteCollisionPackage(files.Root, "local-kit", "kit");
        var additional = WriteCollisionPackage(files.Root, "extra-kit", "toolkit");
        files.Local("mcp/shared.json", """{"command":"standalone"}""");
        files.Local("skills/manual/SKILL.md", KnowledgeCatalogTests.Skill("shared", "Standalone Skill", "manual"));
        var engine = new KnowledgeTurnTests.CapturingEngine();
        await using var host = new JanusHost(files.Data, engine);
        var thread = host.CreateSession("Conflicts", files.Workspace);
        Assert.True(host.InstallPlugin(thread, KnowledgeScope.Global, global, out var error), error);
        Assert.True(host.InstallPlugin(thread, KnowledgeScope.Workspace, workspace, out error), error);
        Assert.True(host.InstallPlugin(thread, KnowledgeScope.Workspace, additional, out error), error);
        var catalog = Discover(host, thread);
        Assert.All(catalog.Plugins, plugin => Assert.False(plugin.Enabled));
        Assert.Equal(new[] { "Hook", "McpServer", "Plugin", "Skill" }, catalog.Conflicts.Select(conflict => conflict.Kind));
        Assert.Equal(4, catalog.Conflicts.Single(conflict => conflict.Kind == "McpServer").Locations.Length);
        Assert.Contains(".janus/mcp/shared.json", catalog.Conflicts.Single(conflict => conflict.Kind == "McpServer").Locations);

        var globalKit = catalog.Plugins.Single(plugin => plugin.Scope == KnowledgeScope.Global);
        var workspaceKit = catalog.Plugins.Single(plugin => plugin.Scope == KnowledgeScope.Workspace && plugin.Id == "kit");
        Enable(host, thread, globalKit);
        Assert.Equal(PluginAvailability.Ready, Discover(host, thread).Plugins.Single(plugin => plugin.Scope == KnowledgeScope.Global).Availability);
        Enable(host, thread, workspaceKit);
        Enable(host, thread, catalog.Plugins.Single(plugin => plugin.Id == "toolkit"));
        Assert.Equal(PluginAvailability.Overridden, Discover(host, thread).Plugins.Single(plugin => plugin.Scope == KnowledgeScope.Global).Availability);
        var preferred = Mcp(host, thread).Definitions.Single(row => row.Name == "shared" && row.IsPreferred);
        Assert.Equal(".janus/mcp/shared.json", preferred.Location);
        var hooks = Knowledge(host, thread).Hooks.Definitions;
        Assert.Equal(".janus/plugins/kit/shared.json", hooks.Single(hook => hook.Availability != HookAvailability.Overridden).Location);
        Assert.False(host.TryStartTurn(thread, "/skill shared", out error));
        Assert.Contains("ambiguous", error);
        Assert.True(host.TryStartTurn(thread, "/skill workspace/plugins/toolkit/skills/skill", out error), error);
        await HostTurns.WaitFor(() => !host.IsTurnActive(thread));
        Assert.Equal("EXTRA-KIT", engine.Requests.Single().Customizations.Access!.LoadSkill("workspace/plugins/toolkit/skills/skill").Text);

        Enable(host, thread, workspaceKit, enabled: false);
        Assert.Equal(PluginAvailability.Ready, Discover(host, thread).Plugins.Single(plugin => plugin.Scope == KnowledgeScope.Global).Availability);
        var other = Directory.CreateDirectory(Path.Combine(files.Root, "elsewhere")).FullName;
        var otherSession = host.CreateSession("Other", other);
        Assert.Equal(KnowledgeScope.Global, Assert.Single(Discover(host, otherSession).Plugins).Scope);
        Assert.Empty(Discover(host, otherSession).Conflicts);
    }

    [Fact]
    public async Task ActivationPersistsAcrossRestartAndRequiresANewReviewAfterEditingAnyPackagedFile()
    {
        using var files = new KnowledgeFixture();
        var source = CreatePackage(files.Root, "kit-source", """
            {"schemaVersion":1,"id":"kit","version":"1","rules":["rule.md"],"mcpServers":["plugin-tools.json"]}
            """);
        Write(source, "rule.md", "Original Rule");
        Write(source, "plugin-tools.json", """{"command":"tools"}""");
        Write(source, "references/extra.md", "Original resource");
        string thread;
        PluginInfo original;
        McpDefinitionInfo trusted;
        await using (var host = new JanusHost(files.Data, new ScriptedTurnEngine()))
        {
            thread = host.CreateSession("Persistence", files.Workspace);
            Assert.True(host.InstallPlugin(thread, KnowledgeScope.Workspace, source, out var error), error);
            original = Assert.Single(Discover(host, thread).Plugins);
            Enable(host, thread, original);
            trusted = Mcp(host, thread).Definitions.Single(row => row.Name == "plugin-tools");
            Assert.True(host.SetMcpDefinitionTrust(thread, trusted.DefinitionId, trusted.ConfigHash, true, out error), error);
        }

        await using var reopened = new JanusHost(files.Data, new ScriptedTurnEngine());
        Assert.Equal(PluginAvailability.Ready, Assert.Single(Discover(reopened, thread).Plugins).Availability);
        Assert.True(Mcp(reopened, thread).Definitions.Single(row => row.Name == "plugin-tools").Trusted);
        files.Local("plugins/kit/references/extra.md", "Updated resource");
        Assert.True(reopened.ReloadCustomizations(thread, out var reloadError), reloadError);
        var edited = Assert.Single(Discover(reopened, thread).Plugins);
        Assert.Equal(PluginAvailability.Changed, edited.Availability);
        Assert.NotEqual(original.Revision, edited.Revision);
        Assert.DoesNotContain(Mcp(reopened, thread).Definitions, row => row.Name == "plugin-tools");
        Assert.False(reopened.SetPluginEnabled(thread, original.Scope, original.Id, original.Revision, true, out var staleError));
        Assert.Contains("changed", staleError);
        Enable(reopened, thread, edited);
        var revised = Mcp(reopened, thread).Definitions.Single(row => row.Name == "plugin-tools");
        Assert.Equal(trusted.DefinitionId, revised.DefinitionId);
        Assert.NotEqual(trusted.ConfigHash, revised.ConfigHash);
        Assert.Equal(McpAvailability.TrustRequired, revised.Reason);
        Assert.False(reopened.SetMcpDefinitionTrust(thread, trusted.DefinitionId, trusted.ConfigHash, true, out _));
    }

    [Theory]
    [InlineData("{\"schemaVersion\":2,\"id\":\"bad\",\"version\":\"1\",\"rules\":[\"rule.md\"]}")]
    [InlineData("{\"schemaVersion\":1,\"id\":\"bad\",\"id\":\"other\",\"version\":\"1\",\"rules\":[\"rule.md\"]}")]
    [InlineData("{\"schemaVersion\":1,\"id\":\"bad\",\"version\":\"1\",\"rules\":[\"../rule.md\"]}")]
    [InlineData("{\"schemaVersion\":1,\"id\":\"bad\",\"version\":\"1\",\"rules\":[\"C:/rule.md\"]}")]
    [InlineData("{\"schemaVersion\":1,\"id\":\"bad\",\"version\":\"1\",\"rules\":[\"rule.md\",\"alt/rule.md\"]}")]
    [InlineData("{\"schemaVersion\":1,\"id\":\"bad\",\"version\":\"1\",\"rules\":[\"missing.md\"]}")]
    [InlineData("{\"schemaVersion\":1,\"id\":\"bad\",\"version\":\"1\",\"skills\":[\"skill\"]}")]
    [InlineData("{\"schemaVersion\":1,\"id\":\"bad\",\"version\":\"1\",\"mcpServers\":[\"invalid.json\"]}")]
    [InlineData("{\"schemaVersion\":1,\"id\":\"bad\",\"version\":\"1\",\"hooks\":[\"invalid.json\"]}")]
    [InlineData("{\"schemaVersion\":1,\"id\":\"bad\",\"version\":\"1\",\"rules\":[\"rule.md\"],\"memory\":[\"notes.md\"]}")]
    public async Task InvalidPackagesFailInstallationAndManualDiscoveryIsIsolated(string manifest)
    {
        using var files = new KnowledgeFixture();
        var good = CreatePackage(files.Root, "good", """{"schemaVersion":1,"id":"good","version":"1","rules":["rule.md"]}""");
        Write(good, "rule.md", "VALID");
        var source = CreatePackage(files.Root, "bad", manifest);
        Write(source, "rule.md", "INVALID");
        Write(source, "alt/rule.md", "DUPLICATE");
        Write(source, "skill/SKILL.md", "Missing Skill frontmatter");
        Write(source, "invalid.json", "{}");
        await using var host = new JanusHost(files.Data, new ScriptedTurnEngine());
        var thread = host.CreateSession("Invalid package", files.Workspace);
        Assert.False(host.InstallPlugin(thread, KnowledgeScope.Workspace, source, out var error));
        Assert.False(string.IsNullOrWhiteSpace(error));
        Assert.False(Directory.Exists(Path.Combine(files.Workspace, ".janus/plugins/bad")));
        Assert.True(host.InstallPlugin(thread, KnowledgeScope.Workspace, good, out error), error);
        Directory.Move(source, Path.Combine(files.Workspace, ".janus/plugins/bad"));
        var discovered = Discover(host, thread);
        Assert.Equal("good", Assert.Single(discovered.Plugins).Id);
        Assert.Equal(".janus/plugins/bad", Assert.Single(discovered.Diagnostics).Location);
        Enable(host, thread, discovered.Plugins[0]);
        Assert.Equal("VALID".Length, Mcp(host, thread).RuleCharacters);
    }

    [Fact]
    public async Task RedirectedPackageEntriesAreRejectedDuringInstallAndAfterManualCopy()
    {
        using var files = new KnowledgeFixture();
        var source = CreatePackage(files.Root, "redirected", """{"schemaVersion":1,"id":"redirected","version":"1","rules":["rule.md"]}""");
        Write(source, "rule.md", "Valid Rule");
        var outside = Directory.CreateDirectory(Path.Combine(files.Root, "outside")).FullName;
        Write(outside, "private.md", "PRIVATE-OUTSIDE");
        KnowledgeCatalogTests.Link(Path.Combine(source, "resources"), outside);
        await using var host = new JanusHost(files.Data, new ScriptedTurnEngine());
        var thread = host.CreateSession("Redirected", files.Workspace);
        try
        {
            Assert.False(host.InstallPlugin(thread, KnowledgeScope.Workspace, source, out var error));
            Assert.Contains("links", error);
            files.Local("plugins/redirected/plugin.json", File.ReadAllText(Path.Combine(source, "plugin.json")));
            files.Local("plugins/redirected/rule.md", "Valid Rule");
            var installedLink = Path.Combine(files.Workspace, ".janus/plugins/redirected/resources");
            KnowledgeCatalogTests.Link(installedLink, outside);
            try
            {
                var result = Discover(host, thread);
                Assert.Empty(result.Plugins);
                Assert.Contains("links", Assert.Single(result.Diagnostics).Message);
            }
            finally { Directory.Delete(installedLink); }
        }
        finally { Directory.Delete(Path.Combine(source, "resources")); }
    }

    private static string WriteCollisionPackage(string root, string folder, string id)
    {
        var source = CreatePackage(root, folder, JsonSerializer.Serialize(new
        {
            schemaVersion = 1, id, version = "1", skills = new[] { "skill" }, mcpServers = new[] { "mcp/shared.json" }, hooks = new[] { "shared.json" }
        }));
        Write(source, "skill/SKILL.md", KnowledgeCatalogTests.Skill("shared", "Packaged Skill", folder.ToUpperInvariant()));
        Write(source, "mcp/shared.json", """{"command":"packaged"}""");
        Write(source, "shared.json", """{"event":"BeforeTurnStart","command":"packaged"}""");
        return source;
    }

    internal static string CreatePackage(string root, string folder, string manifest)
    {
        var directory = Directory.CreateDirectory(Path.Combine(root, folder)).FullName;
        Write(directory, "plugin.json", manifest);
        return directory;
    }

    internal static void Write(string directory, string relative, string text)
    {
        var path = Path.Combine(directory, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private static PluginDiscovery Discover(IAhpClient host, string thread)
    {
        Assert.True(host.TryDiscoverPlugins(thread, out var discovery, out var error), error);
        return discovery;
    }

    private static KnowledgeDiscovery Knowledge(IAhpClient host, string thread)
    {
        Assert.True(host.TryDiscoverKnowledge(thread, out var discovery, out var error), error);
        return discovery;
    }

    private static McpDiscoveryResult Mcp(IAhpClient host, string thread)
    {
        Assert.True(host.TryDiscoverSessionMcp(thread, out var discovery, out var error), error);
        return discovery;
    }

    private static void Enable(IAhpClient host, string thread, PluginInfo plugin, bool enabled = true) =>
        Assert.True(host.SetPluginEnabled(thread, plugin.Scope, plugin.Id, plugin.Revision, enabled, out var error), error);

    private sealed class LeaseProbe : IMcpClient
    {
        private int _disposed;
        public string ServerName => "plugin-tools";
        internal bool Disposed => Volatile.Read(ref _disposed) != 0;
        public Task<IReadOnlyList<McpTool>> ListToolsAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<McpTool>>([new("echo", "Echo")]);
        public Task<string> CallAsync(string name, JsonElement arguments, CancellationToken cancellationToken) => throw new NotSupportedException();
        public ValueTask DisposeAsync() { Interlocked.Exchange(ref _disposed, 1); return ValueTask.CompletedTask; }
    }
}
