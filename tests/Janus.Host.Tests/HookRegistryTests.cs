using Janus.Host;
using Janus.Runtime;

namespace Janus.Host.Tests;

[Collection("Hook processes")]
public class HookRegistryTests
{
    [Fact]
    public async Task WorkspaceShadowsGlobalAndOnlyExactReviewedDefinitionCanRun()
    {
        using var files = new KnowledgeFixture();
        HookTestFiles.Add(files, "check", HookStage.BeforeTurnStart, "", "global-arg", global: true);
        const string script = "[IO.File]::WriteAllText((Join-Path (Get-Location).Path 'launch-arg.txt'), [string]$args[0])";
        HookTestFiles.Add(files, "check", HookStage.BeforeTurnStart, script, "original-arg", enabled: false);
        files.Local("hooks/broken.json", """{"event":"BeforeTurnStart","command":"pwsh","command":"other"}""");
        files.Local("hooks/escape.json", """{"event":"BeforeTurnStart","command":"../outside"}""");
        await using var host = new JanusHost(files.Data, new CodingLiteTurnEngine(new HookTurnTests.HookModel()));
        var thread = host.CreateSession("Hooks", files.Workspace);

        var initial = Discover(host, thread);
        Assert.Equal(2, initial.Diagnostics.Length);
        var local = Assert.Single(initial.Definitions, hook => hook.Scope == KnowledgeScope.Workspace);
        var global = Assert.Single(initial.Definitions, hook => hook.Scope == KnowledgeScope.Global);
        Assert.Equal(HookAvailability.Overridden, global.Availability);
        Assert.Equal(HookAvailability.Disabled, local.Availability);
        Assert.True(host.SetHookTrust(thread, global.DefinitionId, global.ConfigHash, true, out var error), error);
        Assert.True(host.SetHookOverride(thread, "check", HookOverride.Enable, out error), error);
        Assert.Equal(HookAvailability.TrustRequired, Discover(host, thread).Definitions[0].Availability);
        Assert.True(host.TryDescribeHook(thread, local.DefinitionId, local.ConfigHash, out var preview, out error), error);
        Assert.Contains("original-arg", preview);
        Assert.True(host.SetHookTrust(thread, local.DefinitionId, local.ConfigHash, true, out error), error);
        Assert.True(host.TryStartTurn(thread, "check", out error), error);
        await HostTurns.WaitFor(() => HostTurns.HasKind(host, thread, "RunHook"));
        Assert.False(File.Exists(Path.Combine(files.Workspace, "check.input.json")));

        HookTestFiles.Add(files, "check", HookStage.BeforeTurnStart, script, "changed-arg", enabled: false);
        var changed = Discover(host, thread).Definitions[0];
        Assert.Equal(local.DefinitionId, changed.DefinitionId);
        Assert.NotEqual(local.ConfigHash, changed.ConfigHash);
        Assert.Equal(HookAvailability.TrustRequired, changed.Availability);
        Assert.False(host.SetHookTrust(thread, local.DefinitionId, local.ConfigHash, true, out _));
        Assert.True(host.ResolveApproval(thread, HostTurns.FindKind(host, thread, "RunHook"), true));
        await HostTurns.WaitFor(() => !host.IsTurnActive(thread));
        Assert.Equal("original-arg", File.ReadAllText(Path.Combine(files.Workspace, "launch-arg.txt")));
        Assert.True(host.SetSessionApprovalPolicy(thread, "bypass", out error), error);
        Assert.True(host.TryStartTurn(thread, "check again", out error), error);
        await HostTurns.WaitFor(() => !host.IsTurnActive(thread));
        Assert.Empty(HookTurnTests.HookItems(host.FindSession(thread)!.Turns.Last()));
        Assert.True(host.SetHookOverride(thread, "check", HookOverride.Inherit, out error), error);
        Assert.Equal(HookAvailability.Disabled, Discover(host, thread).Definitions[0].Availability);
    }

    [Theory]
    [InlineData("coding", "ask", HookAvailability.ReadOnlyWorkMode)]
    [InlineData("coding", "plan", HookAvailability.ReadOnlyWorkMode)]
    [InlineData("cowork", null, HookAvailability.ModeExcluded)]
    [InlineData("external", null, HookAvailability.UnsupportedRuntime)]
    public async Task ModeAndWorkModeRemainIndependentOfTrustAndOverride(string mode, string? workMode, HookAvailability unavailable)
    {
        using var files = new KnowledgeFixture();
        HookTestFiles.Add(files, "only-code", HookStage.BeforeTurnStart, "exit 2", global: true, modes: ["coding"]);
        await using var host = new JanusHost(files.Data, new CodingLiteTurnEngine(new HookTurnTests.HookModel()));
        var thread = host.CreateSession("Mode", files.Workspace, mode);
        if (workMode is not null) Assert.True(host.SetSessionWorkMode(thread, workMode, out _));
        HookTestFiles.TrustAll(host, thread);
        Assert.True(host.SetHookOverride(thread, "only-code", HookOverride.Enable, out var error), error);
        Assert.Equal(unavailable, Assert.Single(Discover(host, thread).Definitions).Availability);
        if (mode != "external") Assert.True(host.SetSessionApprovalPolicy(thread, "bypass", out error), error);
        Assert.True(host.TryStartTurn(thread, "check", out error), error);
        await HostTurns.WaitFor(() => !host.IsTurnActive(thread));
        Assert.Empty(HookTurnTests.HookItems(host.FindSession(thread)!.Turns.Last()));
    }

    [Fact]
    public async Task TrustAndSessionOverridesPersistAndForkCopiesTheOverride()
    {
        using var files = new KnowledgeFixture();
        HookTestFiles.Add(files, "check", HookStage.BeforeTurnStart, "", "ARG-FOR-PREVIEW");
        string thread;
        string fork;
        await using (var host = new JanusHost(files.Data, new ScriptedTurnEngine()))
        {
            thread = host.CreateSession("Source", files.Workspace);
            HookTestFiles.TrustAll(host, thread);
            Assert.True(host.SetHookOverride(thread, "check", HookOverride.Disable, out var error), error);
            Assert.True(host.SetSessionWorkMode(thread, "ask", out error), error);
            Assert.True(host.TryStartTurn(thread, "inspect", out error), error);
            await HostTurns.WaitFor(() => !host.IsTurnActive(thread));
            var turn = Assert.Single(host.FindSession(thread)!.Turns);
            fork = host.ForkSession(thread, turn.Id, out error)!;
            Assert.False(string.IsNullOrEmpty(fork), error);
            Assert.Equal(HookOverride.Disable, Assert.Single(Discover(host, fork).Definitions).Override);
            Assert.True(host.SetSessionWorkMode(thread, "code", out error), error);
        }

        await using var reopened = new JanusHost(files.Data, new ScriptedTurnEngine());
        var after = Assert.Single(Discover(reopened, thread).Definitions);
        Assert.True(after.Trusted);
        Assert.Equal(HookAvailability.Disabled, after.Availability);
        Assert.Equal(HookOverride.Disable, Assert.Single(Discover(reopened, fork).Definitions).Override);
        Assert.DoesNotContain("ARG-FOR-PREVIEW", File.ReadAllText(Path.Combine(files.Data, "customizations/hooks-state.json")));
        Assert.DoesNotContain("ARG-FOR-PREVIEW", File.ReadAllText(Path.Combine(files.Data, "rollout.jsonl")));
    }

    private static HookDiscovery Discover(IAhpClient host, string thread)
    {
        Assert.True(host.TryDiscoverKnowledge(thread, out var discovery, out var error), error);
        return discovery.Hooks;
    }
}
