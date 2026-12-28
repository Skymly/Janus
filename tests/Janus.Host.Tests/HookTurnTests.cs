using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Janus.Ahp;
using Janus.Host;
using Janus.Runtime;
using Microsoft.Extensions.AI;

namespace Janus.Host.Tests;

[CollectionDefinition("Hook processes", DisableParallelization = true)]
public sealed class HookProcessCollection { }

[Collection("Hook processes")]
public class HookTurnTests
{
    [Theory]
    [InlineData("exit 7",null,"Failed")]
    [InlineData("echo FAIL second",1,"Failed")]
    [InlineData("echo PASS first",2,"Unverified")]
    [InlineData("echo FAIL example",null,"Completed")]
    public async Task PostHookGetsOutcomeBeforeByteClipping(string command,int? expected,string outcome)
    {
        using var files = new KnowledgeFixture();
        HookTestFiles.Add(files,"report",HookStage.PostToolUse,"",tool:"RunCommand");
        var args = new Dictionary<string,object?> { ["command"]=command };
        if (expected.HasValue)
        {
            args["checkId"]="flow";
            args["scope"]="test";
            args["expectedChecks"]=expected.Value;
            args["checkPaths"]=new[]{"fixture"};
        }
        File.WriteAllText(Path.Combine(files.Workspace,"fixture"),"input");
        var model = new HookModel((round,_)=>round==0 ?
            [new FunctionCallContent("r","RunCommand",args)] : [new TextContent("done")]);
        await using var host = new JanusHost(files.Data,new CodingLiteTurnEngine(model,
            tools:WorkspaceToolLimits.Default with {ResultBytes=1}));
        var id=host.CreateSession("outcome",files.Workspace);
        HookTestFiles.TrustAll(host,id);
        Assert.True(host.SetSessionApprovalPolicy(id,"bypass",out var error),error);
        Assert.True(host.TryStartTurn(id,"check",out error),error);
        await HostTurns.WaitFor(()=>!host.IsTurnActive(id));
        var turn=host.FindSession(id)!.Turns.Single();
        Assert.True(turn.Status.IsCompleted);
        Assert.Equal(outcome,HookTestFiles.ReadInput(files,"report").GetProperty("outcome").GetString());
        var call=Assert.Single(turn.Items.OfType<Item.ToolCall>(),t=>t.name=="RunCommand");
        Assert.Equal(outcome=="Unverified"?"Unknown":outcome,call.status.ToString());
        Assert.Equal(command!="exit 7",Assert.Single(turn.Items.OfType<Item.CommandExecution>()).status.IsCompleted);
    }

    [Fact]
    public async Task HookCanLoadAModuleFromTheInheritedPowerShellModulePath()
    {
        await using var files = new KnowledgeFixture();
        var moduleRoot = Path.Combine(files.Root, "PowerShell Modules");
        var moduleName = "JanusHookTest" + Guid.NewGuid().ToString("N");
        var moduleDirectory = Path.Combine(moduleRoot, moduleName);
        Directory.CreateDirectory(moduleDirectory);
        File.WriteAllText(Path.Combine(moduleDirectory, moduleName + ".psm1"),
            "function Get-JanusHookFixtureMarker { 'MODULE-LOADED' }");
        HookTestFiles.Add(files, "module", HookStage.BeforeTurnStart,
            $"Import-Module {moduleName}; [IO.File]::WriteAllText('hook-module.txt', (Get-JanusHookFixtureMarker))");

        const string variable = "PSModulePath";
        var original = Environment.GetEnvironmentVariable(variable);
        var modulePath = original;
        if (string.IsNullOrEmpty(modulePath) && OperatingSystem.IsWindows())
            modulePath = Path.Combine(Path.GetDirectoryName(HookTestFiles.PowerShell)!, "Modules");
        modulePath = string.IsNullOrEmpty(modulePath) ? moduleRoot : moduleRoot + Path.PathSeparator + modulePath;
        Environment.SetEnvironmentVariable(variable, modulePath);
        try
        {
            await using var host = new JanusHost(files.Data, new CodingLiteTurnEngine(new HookModel()));
            var thread = host.CreateSession("PowerShell module", files.Workspace);
            HookTestFiles.TrustAll(host, thread);
            Assert.True(host.SetSessionApprovalPolicy(thread, "bypass", out var error), error);
            Assert.True(host.TryStartTurn(thread, "load a Hook module", out error), error);
            await HostTurns.WaitFor(() => !host.IsTurnActive(thread));
            Assert.Equal("Completed", Outcome(Assert.Single(HookItems(host.FindSession(thread)!.Turns.Single()))));
            Assert.Equal("MODULE-LOADED", File.ReadAllText(Path.Combine(files.Workspace, "hook-module.txt")));
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, original);
        }
    }

    [Fact]
    public async Task LifecycleWrapsModelAndToolCallsAndProjectsSafeItems()
    {
        using var files = new KnowledgeFixture();
        HookTestFiles.Add(files, "start", HookStage.BeforeTurnStart, "[Console]::Out.Write('PRIVATE-HOOK-OUTPUT')", "PRIVATE-LAUNCH-ARG");
        HookTestFiles.Add(files, "pre", HookStage.PreToolUse, "if (Test-Path note.txt) { exit 3 }", tool: "WriteFile");
        HookTestFiles.Add(files, "post", HookStage.PostToolUse, "if ((Get-Content note.txt -Raw) -ne 'tool content') { exit 4 }", tool: "WriteFile");
        HookTestFiles.Add(files, "unmatched", HookStage.PreToolUse, "exit 2", tool: "ReadFile");
        HookTestFiles.Add(files, "after", HookStage.AfterTurnComplete, "");
        var client = new HookModel((round, _) =>
        {
            Assert.True(File.Exists(Path.Combine(files.Workspace, "start.input.json")));
            Assert.False(File.Exists(Path.Combine(files.Workspace, "after.input.json")));
            return round == 0 ? [Call("WriteFile", "note.txt", "tool content")] : [new TextContent("done")];
        });
        var actions = new ConcurrentQueue<Janus.Ahp.Action>();
        string thread;
        await using (var host = new JanusHost(files.Data, new CodingLiteTurnEngine(client)))
        {
            host.ActionApplied += (_, action) => actions.Enqueue(action);
            using var other = host.Subscribe();
            thread = host.CreateSession("Lifecycle", files.Workspace);
            HookTestFiles.TrustAll(host, thread);
            Assert.False(File.Exists(Path.Combine(files.Workspace, "start.input.json")));
            Assert.True(host.SetSessionApprovalPolicy(thread, "bypass", out var error), error);
            Assert.True(host.TryStartTurn(thread, "exercise Hooks", out error), error);
            await HostTurns.WaitFor(() => !host.IsTurnActive(thread) && !other.IsTurnActive(thread));

            var turn = host.FindSession(thread)!.Turns.Single();
            Assert.True(turn.Status.IsCompleted);
            var items = HookItems(turn).ToArray();
            Assert.Equal(new[] { "start", "pre", "post", "after" }, items.Select(item => item.name));
            Assert.All(items, item => Assert.Equal("Completed", Outcome(item)));
            Assert.Equal(items.Select(item => item.id), HookItems(other.FindSession(thread)!.Turns.Single()).Select(item => item.id));
            Assert.Collection(actions.OfType<Janus.Ahp.Action.ItemUpserted>().Where(action => action.item is Item.ToolCall call && call.id == items[0].id),
                action => Assert.Equal("Running", Outcome(Assert.IsType<Item.ToolCall>(action.item))),
                action => Assert.Equal("Completed", Outcome(Assert.IsType<Item.ToolCall>(action.item))));
            var payload = HookTestFiles.ReadInput(files, "post");
            Assert.Equal("WriteFile", payload.GetProperty("tool").GetString());
            Assert.Equal("note.txt", payload.GetProperty("path").GetString());
            Assert.Equal("Completed", payload.GetProperty("outcome").GetString());
            Assert.DoesNotContain("tool content", payload.GetRawText());
            Assert.False(File.Exists(Path.Combine(files.Workspace, "unmatched.input.json")));
            Assert.DoesNotContain("PRIVATE-", JsonSerializer.Serialize(Codec.hostStateToDto(other.Snapshot)));
        }

        Assert.DoesNotContain("PRIVATE-", File.ReadAllText(Path.Combine(files.Data, "rollout.jsonl")));
        await using var recovered = new JanusHost(files.Data, new ScriptedTurnEngine());
        Assert.All(HookItems(recovered.FindSession(thread)!.Turns.Single()), item => Assert.Equal("Completed", Outcome(item)));
        Assert.Equal(4, HookItems(recovered.FindSession(thread)!.Turns.Single()).Count());
    }

    [Theory]
    [InlineData(HookStage.BeforeTurnStart, 0)]
    [InlineData(HookStage.PreToolUse, 2)]
    public async Task ExplicitHookBlockStopsTheInterceptedOperation(HookStage stage, int samples)
    {
        using var files = new KnowledgeFixture();
        HookTestFiles.Add(files, "block", stage, "[Console]::Error.Write('PRIVATE-ERROR'); exit 2");
        HookTestFiles.Add(files, "post", HookStage.PostToolUse, "");
        var model = new HookModel((round, messages) =>
        {
            if (round == 0) return [Call("WriteFile", "note.txt", "unexpected")];
            var result = Assert.Single(messages.SelectMany(message => message.Contents.OfType<FunctionResultContent>()));
            Assert.Contains("blocked by a PreToolUse Hook", Assert.IsType<string>(result.Result));
            return [new TextContent("done")];
        });
        await using var host = new JanusHost(files.Data, new CodingLiteTurnEngine(model));
        var thread = host.CreateSession("Blocked", files.Workspace);
        HookTestFiles.TrustAll(host, thread);
        Assert.True(host.SetSessionApprovalPolicy(thread, "bypass", out var error), error);
        Assert.True(host.TryStartTurn(thread, "try", out error), error);
        await HostTurns.WaitFor(() => !host.IsTurnActive(thread));
        var turn = host.FindSession(thread)!.Turns.Single();
        Assert.Equal(stage == HookStage.BeforeTurnStart, turn.Status.IsFailed);
        Assert.Equal(samples, model.Samples);
        Assert.Equal("Blocked", Outcome(Assert.Single(HookItems(turn))));
        Assert.False(File.Exists(Path.Combine(files.Workspace, "note.txt")));
        Assert.False(File.Exists(Path.Combine(files.Workspace, "post.input.json")));
        Assert.DoesNotContain("PRIVATE-ERROR", File.ReadAllText(Path.Combine(files.Data, "rollout.jsonl")));
    }

    [Fact]
    public async Task ExplicitHookBlockDoesNotEndorseAnUnexecutedCommand()
    {
        using var files = new KnowledgeFixture();
        HookTestFiles.Add(files, "block", HookStage.PreToolUse, "exit 2", tool: "RunCommand");
        var model = new HookModel((round, _) => round == 0
            ? [new FunctionCallContent("r", "RunCommand", new Dictionary<string,object?> { ["command"] = "echo ok" })]
            : [new TextContent("全部通过。运行：`demo`")]);
        await using var host = new JanusHost(files.Data, new CodingLiteTurnEngine(model));
        var id = host.CreateSession("blocked", files.Workspace);
        HookTestFiles.TrustAll(host, id);
        Assert.True(host.SetSessionApprovalPolicy(id, "bypass", out var error), error);
        Assert.True(host.TryStartTurn(id, "check", out error), error);
        await HostTurns.WaitFor(() => !host.IsTurnActive(id));
        var turn = host.FindSession(id)!.Turns.Single();
        Assert.True(turn.Status.IsCompleted);
        Assert.Empty(turn.Items.OfType<Item.CommandExecution>());
        Assert.True(Assert.Single(turn.Items.OfType<Item.ToolCall>(), t => t.name == "RunCommand").status.IsDeclined);
        Assert.Equal("Blocked", Outcome(Assert.Single(HookItems(turn))));
        var reply = Assert.Single(turn.Items.OfType<Item.AgentMessage>()).text;
        Assert.Contains("Hook 拦截 × 1", reply);
        Assert.Contains("功能未核实", reply);
        Assert.DoesNotContain("全部通过", reply);
        Assert.Contains("`demo`", reply);
    }

    [Fact]
    public async Task BlockedManifestExplainsWhyTheMappingWasNotEvaluated()
    {
        using var files=new KnowledgeFixture();
        HookTestFiles.Add(files,"block",HookStage.PreToolUse,"exit 2",tool:"RunCommand");
        var model=new HookModel((round,_)=>round==0 ?
            [new FunctionCallContent("b","DeclareBehavior",new Dictionary<string,object?> {
                ["id"]="sample",["kind"]="other",["behavior"]="Read input",["checkId"]="probe",["scope"]="read",["caseName"]="row" }),
             new FunctionCallContent("r","RunCommand",new Dictionary<string,object?> {
                ["command"]="echo PASS row",["checkId"]="probe",["scope"]="read",["expectedChecks"]=1 })]
            : [new TextContent("全部通过。")]);
        await using var host=new JanusHost(files.Data,new CodingLiteTurnEngine(model));
        var id=host.CreateSession("probe",files.Workspace);
        HookTestFiles.TrustAll(host,id);
        Assert.True(host.SetSessionApprovalPolicy(id,"bypass",out var error),error);
        Assert.True(host.TryStartTurn(id,"read",out error),error);
        await HostTurns.WaitFor(()=>!host.IsTurnActive(id));
        var turn=host.FindSession(id)!.Turns.Single();
        Assert.Empty(turn.Items.OfType<Item.CommandExecution>());
        var reply=Assert.Single(turn.Items.OfType<Item.AgentMessage>()).text;
        Assert.Contains("probe/read · Hook 拦截，未执行",reply);
        Assert.DoesNotContain("未找到断言",reply);
        Assert.DoesNotContain("全部通过",reply);
        Assert.Single(HookItems(turn));
    }

    [Fact]
    public async Task PostToolReceivesDeclinedOutcomeAndHookApprovalIsIndependent()
    {
        using var files = new KnowledgeFixture();
        HookTestFiles.Add(files, "post", HookStage.PostToolUse, "", tool: "WriteFile");
        var model = new HookModel((round, _) => round == 0 ? [Call("WriteFile", "note.txt", "unexpected")] : [new TextContent("done")]);
        await using var host = new JanusHost(files.Data, new CodingLiteTurnEngine(model));
        var thread = host.CreateSession("Approvals", files.Workspace);
        HookTestFiles.TrustAll(host, thread);
        Assert.True(host.TryStartTurn(thread, "try", out var error), error);
        await HostTurns.WaitFor(() => HostTurns.HasKind(host, thread, "WriteFile"));
        Assert.True(host.ResolveApproval(thread, HostTurns.FindKind(host, thread, "WriteFile"), false));
        await HostTurns.WaitFor(() => HostTurns.HasKind(host, thread, "RunHook"));
        Assert.False(File.Exists(Path.Combine(files.Workspace, "post.input.json")));
        Assert.True(host.ResolveApproval(thread, HostTurns.FindKind(host, thread, "RunHook"), true));
        await HostTurns.WaitFor(() => !host.IsTurnActive(thread));
        Assert.Equal("Declined", HookTestFiles.ReadInput(files, "post").GetProperty("outcome").GetString());
        Assert.False(File.Exists(Path.Combine(files.Workspace, "note.txt")));
    }

    [Theory]
    [InlineData(HookOutcome.TimedOut)]
    [InlineData(HookOutcome.OutputLimitExceeded)]
    [InlineData(HookOutcome.Cancelled)]
    public async Task HookStopsForTimeoutCombinedOutputBudgetOrInterruption(HookOutcome outcome)
    {
        await using var files = new KnowledgeFixture();
        var pidPath = Path.Combine(files.Workspace, "hook.pid");
        var script = "[IO.File]::WriteAllText((Join-Path (Get-Location).Path 'hook.pid'), [string]$PID);\n";
        if (outcome == HookOutcome.OutputLimitExceeded)
            script += "[Console]::Out.Write('o' * 200); [Console]::Error.Write('e' * 200);\n";
        HookTestFiles.Add(files, "bounded", HookStage.BeforeTurnStart, script + "Start-Sleep -Seconds 30", timeoutMs: 20_000, outputChars: 4_096);
        var limit = outcome == HookOutcome.TimedOut ? 2_500 : 6_000;
        var model = new HookModel();
        await using var host = new JanusHost(files.Data, new CodingLiteTurnEngine(model, tools: new WorkspaceToolLimits(limit, 256, 22_000)));
        var thread = host.CreateSession("Bounded", files.Workspace);
        HookTestFiles.TrustAll(host, thread);
        Assert.True(host.SetSessionApprovalPolicy(thread, "bypass", out var error), error);
        Assert.True(host.TryStartTurn(thread, "try", out error), error);
        if (outcome == HookOutcome.Cancelled)
        {
            await HostTurns.WaitFor(() => File.Exists(pidPath));
            Assert.True(host.Interrupt(thread, out error), error);
        }
        await HostTurns.WaitFor(() => !host.IsTurnActive(thread));
        var turn = host.FindSession(thread)!.Turns.Single();
        Assert.Equal(outcome.ToString(), Outcome(Assert.Single(HookItems(turn))));
        Assert.Equal(outcome != HookOutcome.Cancelled, turn.Status.IsCompleted);
        Assert.Equal(outcome == HookOutcome.Cancelled ? 0 : 1, model.Samples);
        var pid = int.Parse(File.ReadAllText(pidPath), System.Globalization.CultureInfo.InvariantCulture);
        await HostTurns.WaitFor(() => !IsProcessAlive(pid));
    }

    [Fact]
    public async Task RevocationDuringApprovalInvalidatesTheCapturedLaunchEvenAfterTrustIsRestored()
    {
        using var files = new KnowledgeFixture();
        HookTestFiles.Add(files, "start", HookStage.BeforeTurnStart, "");
        await using var host = new JanusHost(files.Data, new CodingLiteTurnEngine(new HookModel()));
        var thread = host.CreateSession("Revocation", files.Workspace);
        var hook = Assert.Single(HookTestFiles.TrustAll(host, thread));
        Assert.True(host.SetSessionApprovalPolicy(thread, "auto", out var error), error);
        Assert.True(host.TryStartTurn(thread, "try", out error), error);
        await HostTurns.WaitFor(() => HostTurns.HasKind(host, thread, "RunHook"));
        Assert.True(host.SetHookTrust(thread, hook.DefinitionId, hook.ConfigHash, false, out error), error);
        Assert.True(host.SetHookTrust(thread, hook.DefinitionId, hook.ConfigHash, true, out error), error);
        Assert.True(host.ResolveApproval(thread, HostTurns.FindKind(host, thread, "RunHook"), true));
        await HostTurns.WaitFor(() => !host.IsTurnActive(thread));
        Assert.Equal("Revoked", Outcome(Assert.Single(HookItems(host.FindSession(thread)!.Turns.Last()))));
        Assert.False(File.Exists(Path.Combine(files.Workspace, "start.input.json")));

        Assert.True(host.SetSessionApprovalPolicy(thread, "bypass", out error), error);
        Assert.True(host.TryStartTurn(thread, "try again", out error), error);
        await HostTurns.WaitFor(() => !host.IsTurnActive(thread));
        Assert.Equal("Completed", Outcome(Assert.Single(HookItems(host.FindSession(thread)!.Turns.Last()))));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BeforeCompactExtractsApprovedNewMemoryAndLeavesExistingOrSecretNotesAlone(bool accept)
    {
        using var files = new KnowledgeFixture();
        files.Local("memory/existing.md", "Existing project Memory");
        const string output = """{"memories":[{"scope":"workspace","name":"existing","contents":"replacement"},{"scope":"global","name":"credential","contents":"api_key=reject-this"},{"scope":"workspace","name":"lesson","contents":"PRIVATE-EXTRACTED-LESSON"}]}""";
        HookTestFiles.Add(files, "extract", HookStage.BeforeCompact, $"[Console]::Out.Write('{output}')");
        var client = new HookModel();
        await using var host = new JanusHost(files.Data, new CodingLiteTurnEngine(client, compact: new CompactSettings(1_000_000, "safe summary")));
        var thread = host.CreateSession("BeforeCompact", files.Workspace);
        HookTestFiles.TrustAll(host, thread);
        Assert.True(host.TryStartTurn(thread, "Use the team's project conventions", out var error), error);
        await HostTurns.WaitFor(() => !host.IsTurnActive(thread));
        Assert.False(File.Exists(Path.Combine(files.Workspace, "extract.input.json")));

        Assert.True(host.CompactSession(thread, out error), error);
        await HostTurns.WaitFor(() => HostTurns.HasKind(host, thread, "RunHook"));
        Assert.True(host.ResolveApproval(thread, HostTurns.FindKind(host, thread, "RunHook"), true));
        await HostTurns.WaitFor(() => HostTurns.HasKind(host, thread, "WriteMemory"));
        Assert.DoesNotContain(host.FindActiveTurn(thread)!.Items, item => item.IsCompaction);
        Assert.True(host.ResolveApproval(thread, HostTurns.FindKind(host, thread, "WriteMemory"), accept));
        await HostTurns.WaitFor(() => !host.IsTurnActive(thread));

        var turn = host.FindSession(thread)!.Turns.Last();
        Assert.True(turn.Status.IsCompleted);
        Assert.Contains(turn.Items, item => item.IsCompaction);
        var allItems = turn.Items.ToArray();
        var hookItem = Assert.Single(HookItems(turn));
        Assert.True(Array.IndexOf(allItems, hookItem) < Array.FindIndex(allItems, item => item.IsCompaction));
        var writes = allItems.OfType<Item.ToolCall>().Where(item => item.name == "WriteMemory").ToArray();
        Assert.Equal(3, writes.Length);
        Assert.Equal(2, writes.Count(item => item.status.IsFailed));
        Assert.Contains(writes, item => item.arguments.Contains("sourceHook") && (accept ? item.status.IsCompleted : item.status.IsDeclined));
        var input = HookTestFiles.ReadInput(files, "extract");
        Assert.Equal("history", input.GetProperty("compaction").GetString());
        Assert.Equal("Use the team's project conventions", input.GetProperty("messages")[0].GetProperty("text").GetString());
        Assert.Equal("Existing project Memory", File.ReadAllText(Path.Combine(files.Workspace, ".janus/memory/existing.md")));
        Assert.False(File.Exists(Path.Combine(files.Data, "customizations/memory/credential.md")));
        var stored = Path.Combine(files.Workspace, ".janus/memory/lesson.md");
        Assert.Equal(accept, File.Exists(stored));
        if (accept) Assert.Equal("PRIVATE-EXTRACTED-LESSON", File.ReadAllText(stored));
        var rollout = File.ReadAllText(Path.Combine(files.Data, "rollout.jsonl"));
        Assert.DoesNotContain("PRIVATE-EXTRACTED-LESSON", rollout);
        Assert.DoesNotContain("reject-this", rollout);
    }

    [Fact]
    public async Task LoopCompactionRunsHookBeforeTrimmingAndSharesOnlyDiscardedDialogue()
    {
        using var files = new KnowledgeFixture();
        HookTestFiles.Add(files, "extract", HookStage.BeforeCompact, "");
        File.WriteAllText(Path.Combine(files.Workspace, "big.txt"), "PRIVATE-TOOL-RESULT" + new string('a', 24_000));
        var model = new HookModel((round, messages) =>
        {
            if (round == 0) return [new TextContent("Assistant lesson"), Call("ReadFile", "big.txt")];
            Assert.DoesNotContain(messages, message => message.Role == ChatRole.Tool);
            Assert.Contains(messages, message => message.Text == "Active prompt");
            Assert.True(File.Exists(Path.Combine(files.Workspace, "extract.input.json")));
            return [new TextContent("done")];
        });
        await using var host = new JanusHost(files.Data, new CodingLiteTurnEngine(model, harness: new HarnessRuntimeSettings(8, 4_000, 200)));
        var thread = host.CreateSession("Loop compact", files.Workspace);
        HookTestFiles.TrustAll(host, thread);
        Assert.True(host.SetSessionApprovalPolicy(thread, "bypass", out var error), error);
        Assert.True(host.TryStartTurn(thread, "Active prompt", out error), error);
        await HostTurns.WaitFor(() => !host.IsTurnActive(thread));
        var turn = host.FindSession(thread)!.Turns.Single();
        Assert.True(turn.Status.IsCompleted);
        Assert.Contains(turn.Items, item => item.IsCompaction);
        var input = HookTestFiles.ReadInput(files, "extract");
        Assert.Equal("loop", input.GetProperty("compaction").GetString());
        Assert.Equal("Assistant lesson", Assert.Single(input.GetProperty("messages").EnumerateArray()).GetProperty("text").GetString());
        Assert.DoesNotContain("PRIVATE-TOOL-RESULT", input.GetRawText());
        Assert.DoesNotContain("Active prompt", input.GetRawText());
    }

    private static FunctionCallContent Call(string name, string path, string? contents = null)
    {
        var args = new Dictionary<string, object?> { ["path"] = path };
        if (contents is not null) args["contents"] = contents;
        return new FunctionCallContent(Guid.NewGuid().ToString("N"), name, args);
    }

    internal static IEnumerable<Item.ToolCall> HookItems(Turn turn) => turn.Items.OfType<Item.ToolCall>().Where(item => item.server == "hooks");

    internal static string? Outcome(Item.ToolCall item)
    {
        using var arguments = JsonDocument.Parse(item.arguments);
        return arguments.RootElement.GetProperty("outcome").GetString();
    }

    private static bool IsProcessAlive(int pid)
    {
        try { using var process = Process.GetProcessById(pid); return !process.HasExited; }
        catch (ArgumentException) { return false; }
    }

    internal sealed class HookModel(Func<int, IReadOnlyList<ChatMessage>, AIContent[]>? reply = null) : IChatClient
    {
        internal int Samples { get; private set; }

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var round = Samples++;
            yield return new(ChatRole.Assistant, reply?.Invoke(round, messages.ToArray()) ?? [new TextContent("done")]);
            await Task.CompletedTask;
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }
}

internal static class HookTestFiles
{
    internal static string PowerShell => OperatingSystem.IsWindows()
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe") : "pwsh";

    internal static void Add(KnowledgeFixture files, string name, HookStage stage, string script, string? arg = null,
        string? tool = null, int? timeoutMs = null, int? outputChars = null, bool global = false, bool enabled = true,
        object? credentials = null, string[]? modes = null)
    {
        var scriptPath = Path.Combine(global ? files.Data : files.Workspace, name + ".ps1");
        File.WriteAllText(scriptPath, $"$ErrorActionPreference = 'Stop'\n[IO.File]::WriteAllText((Join-Path (Get-Location).Path '{name}.input.json'), [Console]::In.ReadToEnd())\n{script}\n");
        var args = new List<string> { "-NoProfile", "-NonInteractive", "-File", scriptPath };
        if (arg is not null) args.Add(arg);
        var config = JsonSerializer.Serialize(new { @event = stage.ToString(), command = PowerShell, args, tool, timeoutMs, outputChars, enabled,
            modes = modes ?? [], credentials = credentials ?? new object() });
        if (global) files.Global("hooks/" + name + ".json", config); else files.Local("hooks/" + name + ".json", config);
    }

    internal static HookInfo[] TrustAll(IAhpClient client, string thread)
    {
        Assert.True(client.TryDiscoverKnowledge(thread, out var discovery, out var error), error);
        foreach (var hook in discovery.Hooks.Definitions)
            Assert.True(client.SetHookTrust(thread, hook.DefinitionId, hook.ConfigHash, true, out error), error);
        return discovery.Hooks.Definitions.ToArray();
    }

    internal static JsonElement ReadInput(KnowledgeFixture files, string name)
    {
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(files.Workspace, name + ".input.json")));
        return json.RootElement.Clone();
    }
}
