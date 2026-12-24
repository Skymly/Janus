using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.Extensions.AI;

namespace Janus.Runtime.Tests;

public sealed class ArtifactTurnTests : IDisposable
{
    private readonly DirectoryInfo _workspace = Directory.CreateTempSubdirectory("janus-artifact-");
    private TurnRequest Request => new("thread", "turn", _workspace.FullName, "draw", new CodingLiteMode(),
        ApprovalPolicy: ApprovalPolicyKind.Bypass);
    private string FileName(string name) => Path.Combine(_workspace.FullName, name);
    public void Dispose() => _workspace.Delete(true);

    [Theory]
    [InlineData(0, "纯色")]
    [InlineData(73, "底部可能裁切")]
    [InlineData(15, "未发现明显单边裁切")]
    public async Task OfflineImageInspectionDetectsBlankAndOffsetPreviewsWithoutClaimingVision(int top, string expected)
    {
        var height = top == 73 ? 540 : 540 - 2 * top;
        File.WriteAllText(FileName("offset.svg"), $"""
            <svg width="540" height="540" xmlns="http://www.w3.org/2000/svg">
              <rect x="{(top == 0 ? 0 : 5)}" y="{top}" width="{(top == 0 ? 540 : 530)}" height="{height}" fill="red"/>
            </svg>
            """);
        var events = new List<RuntimeEvent>();
        using var tools = new WorkspaceTools(Request, new ApprovalGate(), e => { events.Add(e); return Task.CompletedTask; }, default);
        var result = await tools.ViewImageAsync("offset.svg", "layout", "board", "check clipping");
        Assert.Contains(expected, result);
        Assert.Contains("尚未核实", VerificationReply.Evidence(tools));
        Assert.DoesNotContain(events, e => e is ApprovalRequestedEvent or ToolCallEvent { Name: "Verification" });
        Assert.Equal(0, tools.Checks.CurrentPasses);
    }

    [Theory]
    [InlineData(null, null, false, "图像输入")]
    [InlineData("board", "window", false, "modelRoutes.vision")]
    [InlineData("check the board", "window", true, "visualCheck")]
    [InlineData("board", "window 955x737", true, "scope")]
    [InlineData("board", "window/crop", false, "scope")]
    public async Task UnavailableInspectionKeepsDeliveryWithoutRetriesOrInventedVerdicts(
        string? check, string? scope, bool route, string reason)
    {
        File.WriteAllText(FileName("board.svg"), """<svg width="32" height="32" xmlns="http://www.w3.org/2000/svg"><rect width="4" height="4"/></svg>""");
        var args = new Dictionary<string, object?> { ["path"] = "board.svg" };
        if (check != null)
        {
            args["visualCheck"] = check;
            args["scope"] = scope;
            args["purpose"] = "check layout";
        }
        var model = new Model(i => i == 1 ? [new FunctionCallContent("v", "ViewImage", args)] :
            [new TextContent("实现了三档难度。\n运行：dotnet run --project src/Game。界面外观尚未核实。")]);
        var events = await Run(model, Request with
        {
            Vision = route ? new VisionRoute("fake/eyes", () => throw new InvalidOperationException()) : null
        });
        Assert.Equal(2, model.Calls.Count);
        Assert.Empty(events.OfType<ApprovalRequestedEvent>());
        Assert.DoesNotContain(events.OfType<ToolCallEvent>(), e => e.Name is "ReviewNeeded" or "Verification");
        var skipped = Assert.Single(events.OfType<ToolCallEvent>(), e => e.Name == "InspectionSkipped");
        Assert.Contains(reason, skipped.Output);
        var final = events.OfType<AgentMessageEvent>().Last().Text;
        Assert.Contains("三档难度", final);
        Assert.Contains("dotnet run --project src/Game", final);
        Assert.Contains(reason, final);
        Assert.Contains("尚未核实", final);
        Assert.Contains("visualCheck", model.ImageHelp);
        Assert.Contains("64", model.ImageHelp);
        Assert.Contains(route ? "available" : "disabled", model.ImageHelp);
    }

    [Fact]
    public void ConstrainedDeliveryKeepsInstructionsAndAcknowledgedLimitations()
    {
        const string instructions = "通过 `dotnet run` 启动。I have not verified the layout.\n已生成[截图](board.png)。\nRun `./bin/pass --help`.";
        Assert.Equal(instructions, VerificationReply.Delivery(instructions));
        Assert.Equal("运行：dotnet run", VerificationReply.Delivery("已看过截图，画面正常。运行：dotnet run"));
        Assert.Equal("运行：`demo`",VerificationReply.Delivery("运行：`demo` 全部通过。"));
        var text = VerificationReply.Compose("仍需人工确认。","未核实",instructions);
        Assert.Contains(instructions,text);
        Assert.Contains("仍需人工确认",text);
        Assert.DoesNotContain("passed", VerificationReply.Delivery("I have not verified the UI but all tests passed."));
    }

    [Fact]
    public async Task VerificationReminderCannotReplaceRunInstructionsWithABareVerdict()
    {
        const string delivery = "使用说明：[README](README.md)\n运行：`dotnet run --project src/Game`。";
        var checks = new VerificationLedger();
        checks.Record(new CheckResult("game", "windows", 0, [], ["board"], true));
        var model = new Model(i => [new TextContent(i == 1 ? delivery + "全部测试通过！" : "All checks passed.")]);
        var events = await Run(model, Request with { InitialChecks = checks });
        Assert.Equal(2, model.Calls.Count);
        var final = Assert.Single(events.OfType<AgentMessageEvent>()).Text;
        Assert.Contains(delivery, final);
        Assert.Contains("game/windows/board · 失败", final);
        Assert.DoesNotContain("全部测试通过", final);
        Assert.DoesNotContain("All checks passed", final);
    }

    [Fact]
    public async Task ShortFollowUpRetainsEarlierInstructionsAndLimitations()
    {
        const string command = "运行：`dotnet run --project app`。";
        const string limitation = "尚未验证键盘操作。";
        const string link = "[说明](README.md)";
        var checks = new VerificationLedger();
        checks.Record(new CheckResult("suite", "ui", 0, [], ["input"], true));
        var model = new Model(i => [new TextContent(i == 1 ? $"{link}\n{command}\n{limitation}" : $"{link}。全部通过。")]);
        var events = await Run(model, Request with { InitialChecks = checks });
        Assert.Equal(2, model.Calls.Count);
        var final = Assert.Single(events.OfType<AgentMessageEvent>()).Text;
        Assert.Contains("suite/ui/input · 失败", final);
        Assert.DoesNotContain("全部通过", final);
        Assert.Equal(2, final.Split(link).Length);
        Assert.Contains(command, final);
        Assert.Contains(limitation, final);
    }

    [Fact]
    public async Task ARealFailureSurvivesAFalseClaimAndKeepsRunInstructions()
    {
        var model = new Model(i => i == 1
            ? [new FunctionCallContent("check", "RunCommand", new Dictionary<string, object?>
            {
                ["command"] = "echo FAIL board", ["checkId"] = "game", ["scope"] = "windows", ["expectedChecks"] = 1
            })]
            : [new TextContent("运行：dotnet run --project src/Game。全部测试通过！\nAll checks passed.")]);
        var events = await Run(model);
        var final = events.OfType<AgentMessageEvent>().Last().Text;
        Assert.Contains("dotnet run --project src/Game", final);
        Assert.Contains("game/windows/board · 失败", final);
        Assert.Contains(events.OfType<ToolCallEvent>(), e => e.Name == "ReviewNeeded");
        Assert.DoesNotContain(events.OfType<AgentMessageEvent>(), e =>
            e.Text.Contains("全部测试通过") || e.Text.Contains("All checks passed"));
    }

    [Fact]
    public async Task DeclaredCheckPathsSurviveToolDispatchAndDifferentiateCodeAndDocs()
    {
        var model = new Model(i => i switch
        {
            1 => [new FunctionCallContent("build","RunCommand",new Dictionary<string,object?>
            {
                ["command"]="echo PASS compiled", ["checkId"]="build", ["scope"]="app",
                ["expectedChecks"]=1, ["checkPaths"]=new[] { "src", "project.props" }
            })],
            2 => [new FunctionCallContent("docs","WriteFile",new Dictionary<string,object?>
                { ["path"]="intro.txt", ["contents"]="run" })],
            _ => [new TextContent("运行：dotnet run")]
        });
        var events = await Run(model);
        var check = Assert.Single(events.OfType<ToolCallEvent>(), e => e.Name == "Verification");
        Assert.Equal(["src","project.props"], Assert.IsType<string[]>(CheckResult.Read(check.Arguments)?.Inputs));
        Assert.Equal(3,model.Calls.Count);
        Assert.DoesNotContain(events.OfType<ToolCallEvent>(), e => e.Name == "ReviewNeeded");
        Assert.Contains("未复测",events.OfType<AgentMessageEvent>().Last().Text);
    }

    [Fact]
    public async Task MalformedScopeRejectsTheCommandBeforeSideEffectsOrPlaceholderChecks()
    {
        var events = new List<RuntimeEvent>();
        using var tools = new WorkspaceTools(Request, new ApprovalGate(), e => { events.Add(e); return Task.CompletedTask; }, default);
        var error = await tools.RunCommandToolAsync("echo oops > ran.txt", checkId: "suite", scope: "a/b", expectedChecks: 1);
        Assert.Contains("scope", error);
        var paths = await tools.RunCommandToolAsync("echo oops > ran.txt", expectedStdout: "ok", checkPaths: ["../src"]);
        Assert.Contains("checkPaths", paths);
        Assert.False(File.Exists(FileName("ran.txt")));
        Assert.False(tools.Checks.Open);
        Assert.DoesNotContain(events.OfType<ToolCallEvent>(), e => e.Name == "Verification");
        Assert.Empty(events.OfType<ApprovalRequestedEvent>());
    }

    [Theory]
    [InlineData("BrowserScreenshot", CommandExecutionStatus.Failed)]
    [InlineData("ViewImage", CommandExecutionStatus.Failed)]
    [InlineData("RenderSvg", CommandExecutionStatus.Failed)]
    [InlineData("GetImageInfo", CommandExecutionStatus.Completed)]
    [InlineData("ValidateSvg", CommandExecutionStatus.Completed)]
    public async Task MetadataAndFailedPreviewsCannotConfirmAppearance(string tool, CommandExecutionStatus expected)
    {
        File.WriteAllText(FileName("safe.svg"), """<svg width="16" height="16" xmlns="http://www.w3.org/2000/svg"><rect width="2" height="2"/></svg>""");
        var args = tool == "BrowserScreenshot"
            ? new Dictionary<string,object?> { ["url"] = "file:///invalid" }
            : new Dictionary<string,object?> { ["path"] = tool switch
                {
                    "ViewImage" => "missing.svg",
                    "RenderSvg" => "../outside.svg",
                    _ => "safe.svg"
                } };
        var model = new Model(i => i == 1 ? [new FunctionCallContent("v", tool, args)]
            : [new TextContent("已看过截图。布局正常。请在本机打开 [示例](safe.svg)。")]);
        var events = await Run(model);
        Assert.Equal(2, model.Calls.Count);
        Assert.DoesNotContain(events, e => e is ApprovalRequestedEvent or CommandExecutionEvent
            or ToolCallEvent { Name: "ReviewNeeded" or "Verification" });
        Assert.Empty(model.Calls.SelectMany(c => c).SelectMany(m => m.Contents).OfType<DataContent>());
        Assert.Equal(expected, Assert.Single(events.OfType<ToolCallEvent>(), e => e.Name == tool).Status);
        var reply = Assert.Single(events.OfType<AgentMessageEvent>()).Text;
        Assert.Contains("[示例](safe.svg)", reply);
        Assert.DoesNotContain("已看过截图", reply);
        Assert.DoesNotContain("布局正常", reply);
        Assert.Contains("视觉效果尚未核实", reply);
    }

    [Fact]
    public async Task MetadataDoesNotUndoAConsentedPixelTransfer()
    {
        File.WriteAllText(FileName("safe.svg"), """<svg width="16" height="16" xmlns="http://www.w3.org/2000/svg"><rect width="2" height="2"/></svg>""");
        var args = new Dictionary<string, object?> { ["path"] = "safe.svg" };
        var model = new Model(i => i switch
        {
            1 => [new FunctionCallContent("before", "GetImageInfo", args)],
            2 => [new FunctionCallContent("view", "ViewImage", args)],
            3 => [new FunctionCallContent("after", "ValidateSvg", args)],
            _ => [new TextContent("已看图。")]
        });
        var caps = ModelCapabilityRegistry.Resolve("test", "local", new ModelCapabilityOverrides(ImageInput: true));
        var events = await Run(model, Request with { ModelCapabilities = caps });
        Assert.Single(events.OfType<ApprovalRequestedEvent>());
        Assert.Single(model.Calls.Last().SelectMany(m => m.Contents).OfType<DataContent>());
        Assert.Equal("已看图。", Assert.Single(events.OfType<AgentMessageEvent>()).Text);
        Assert.DoesNotContain(events, e => e is ToolCallEvent { Name: "Verification" or "ReviewNeeded" });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ImageToolsOnlySendPixelsWhenExplicitlySupported(bool vision)
    {
        File.WriteAllText(FileName("safe.svg"), """<svg width="64" height="32" xmlns="http://www.w3.org/2000/svg"><rect fill="green" width="64" height="32"/></svg>""");
        var model = new Model(i => i == 1 ? [new FunctionCallContent("v", "ViewImage",
            new Dictionary<string, object?> { ["path"] = "safe.svg" })] : [new TextContent("已看图")]);
        var caps = ModelCapabilityRegistry.Resolve("test", "local", new ModelCapabilityOverrides(ImageInput: vision));
        var events = await Run(model, Request with { ModelCapabilities = caps });
        var sent = model.Calls[1].SelectMany(m => m.Contents).ToArray();
        Assert.Equal(vision, events.OfType<ApprovalRequestedEvent>().Any());
        Assert.Equal(vision, sent.OfType<DataContent>().Any());
        Assert.Equal(!vision, events.OfType<AgentMessageEvent>().Any(e => e.Text.Contains("视觉效果尚未核实")));
        if (!vision) Assert.DoesNotContain(events.OfType<AgentMessageEvent>(), e => e.Text.Contains("已看图"));
        Assert.Contains("64", sent.OfType<FunctionResultContent>().Single().Result!.ToString());
        Assert.Contains(events.OfType<ToolCallEvent>(), e => e.Name == "ViewImage" && e.Status == CommandExecutionStatus.Completed);
        Assert.DoesNotContain("base64", string.Join(" ", events));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FastVariantRequiresItsOwnImageCapabilityAndConsent(bool supportsImages)
    {
        File.WriteAllText(FileName("fast.svg"), """<svg width="8" height="8" xmlns="http://www.w3.org/2000/svg"><rect width="4" height="4"/></svg>""");
        var model = new Model(i => i == 1 ? [new FunctionCallContent("v", "ViewImage",
            new Dictionary<string, object?> { ["path"] = "fast.svg" })] : [new TextContent("done")]);
        var caps = ModelCapabilityRegistry.Resolve("test", "main", new ModelCapabilityOverrides(
            FastSupported: true, FastWire: FastWireKind.ModelVariantSwap, FastModelId: "fast", ImageInput: true));
        var request = Request with { Model = new ModelSettings("test", "main", "https://example.invalid/v1", "test"),
            ModelCapabilities = caps, ModelOptions = new ModelOptions(FastMode: true),
            ImageInputVariant = supportsImages ? "fast" : null };
        Assert.Equal("fast", ModelCapabilityRegistry.ResolveEffective(request.ModelOptions, caps).FastModelId);
        var events = await Run(model, request);
        var pixels = model.Calls.SelectMany(list => list).SelectMany(m => m.Contents).OfType<DataContent>();
        if (supportsImages)
        {
            Assert.Contains("test/fast", Assert.Single(events.OfType<ApprovalRequestedEvent>()).Summary);
            Assert.Single(pixels);
        }
        else
        {
            Assert.Empty(events.OfType<ApprovalRequestedEvent>());
            Assert.Empty(pixels);
        }
    }

    [Fact]
    public async Task PelicanMainPixelsRequireExplicitConsentEvenInFullAccess()
    {
        File.WriteAllText(FileName("local.svg"),"""<svg width="32" height="32" xmlns="http://www.w3.org/2000/svg"><rect width="2" height="2"/></svg>""");
        var gate = new ApprovalGate();
        using var tools = new WorkspaceTools(Request, gate, e =>
        {
            if (e is ApprovalRequestedEvent ask) gate.TryResolve(ask.ApprovalId, false);
            return Task.CompletedTask;
        }, default) { ImageInput = true };
        Assert.Contains("metadata only", await tools.ViewImageAsync("local.svg"));
        var messages = new List<ChatMessage>();
        tools.AppendImages(messages);
        Assert.Empty(messages);
    }

    [Theory]
    [InlineData("<script>alert(1)</script>")]
    [InlineData("<image href='http://example.invalid/'/>")]
    [InlineData("<use href='#missing'/>")]
    [InlineData("<g id='loop'><use href='#loop'/></g>")]
    [InlineData("<rect fill='url(file:///out)'/>")]
    public void StaticRendererRefusesActiveOrBrokenSvg(string payload)
    {
        File.WriteAllText(FileName("unsafe.svg"), $"<svg width='10' height='10' xmlns='http://www.w3.org/2000/svg'>{payload}</svg>");
        Assert.Throws<InvalidDataException>(() => ArtifactPreview.Render(_workspace.FullName, "unsafe.svg"));
    }

    [Theory]
    [InlineData(8)]
    [InlineData(0)]
    public async Task PelicanTwelveChecksEightScratchWrites(int threshold)
    {
        var model = new Model(i => i == 1
            ? [new FunctionCallContent("w","WriteFile",new Dictionary<string,object?> { ["path"]="test.cs",["contents"]="test" })]
            : i <= 9
            ? [new FunctionCallContent($"w{i}","WriteTurnFile",new Dictionary<string,object?> { ["name"]=$"probe{i}.py",["contents"]="print(1)" })]
            : i <= 13
            ? [new FunctionCallContent($"r{i}","ReadTurnFile",new Dictionary<string,object?> { ["name"]="probe2.py" })]
            : [new TextContent("done")]);
        var events = await Run(model, settings: new HarnessRuntimeSettings(30,null,null,VerificationIterations: threshold));
        Assert.Equal(8, events.OfType<ToolCallEvent>().Count(e => e.Name == "WriteTurnFile" && e.Status == CommandExecutionStatus.Completed));
        Assert.Single(events.OfType<FileChangeEvent>(), e => e.Status == FileChangeStatus.Applied);
        Assert.Equal(threshold == 0 ? 0 : 1, model.Calls.Last().Count(m => m.Text.Contains("[Verification]")));
        if (threshold != 0) Assert.Equal(9, model.Calls.FindIndex(c => c.Any(m => m.Text.Contains("[Verification]"))));
    }

    [Fact]
    public async Task PelicanStalePlanNudgesOnlyOnceAndNeverChecksItselfOff()
    {
        var model = new Model(i => i < 7
            ? [new FunctionCallContent($"t{i}","TaskCreate",new Dictionary<string,object?> { ["label"]=$"item-{i}", ["title"]=$"item-{i}" })]
            : i < 24 ? [new FunctionCallContent($"l{i}","TaskList",new Dictionary<string,object?>())]
            : [new TextContent("done")]);
        var events = await Run(model, settings: new HarnessRuntimeSettings(30,null,null,MaxCompletionNudges:0));
        Assert.Equal(1, model.Calls.Last().Count(m => m.Text.Contains("[Plan Check]")));
        var clocks = events.OfType<ToolCallEvent>().Where(e => e.Server == "janus.plan").ToArray();
        Assert.Equal(7, clocks.Length);
        Assert.All(clocks, clock => Assert.Equal(Request.TurnId + ":plan-clock", clock.ItemId));
        Assert.Equal("Stale", clocks[^1].Name);
        Assert.Equal(clocks[^2].Arguments, clocks[^1].Arguments);
        var plan = events.OfType<PlanUpdatedEvent>().Last();
        Assert.Equal("任务", plan.Title);
        Assert.Equal(6, plan.Steps.Count);
        Assert.All(plan.Steps, s => Assert.Equal(PlanStepStatus.Pending, s.Status));
    }

    [Fact]
    public async Task PelicanRealEditRestartsVerificationWindow()
    {
        var model = new Model(i => i == 1 || i == 4
            ? [new FunctionCallContent($"w{i}", "WriteFile", new Dictionary<string,object?> { ["path"]="test.cs", ["contents"]="v"+i })]
            : i <= 7 ? [new FunctionCallContent($"s{i}", "WriteTurnFile",new Dictionary<string,object?> { ["name"]=$"s{i}",["contents"]="ok" })]
            : [new TextContent("done")]);
        await Run(model, settings: new HarnessRuntimeSettings(20,null,null,VerificationIterations:2));
        Assert.Equal(2,model.Calls.Last().Count(m => m.Text.Contains("[Verification]")));
    }

    [Fact]
    public async Task RepeatedVerificationOfUnchangedDeliverablePromptsWrapUp()
    {
        var model = new Model(i => i == 1
            ? [new FunctionCallContent("w", "WriteFile", new Dictionary<string, object?> { ["path"] = "bird.svg", ["contents"] = "<svg/>" })]
            : i < 11
            ? [new FunctionCallContent($"v{i}", i % 2 == 0 ? "RunCommand" : "WriteTurnFile", i % 2 == 0
                ? new Dictionary<string, object?> { ["command"] = $"echo sample-{i}" }
                : new Dictionary<string, object?> { ["name"] = $"inspect{i}.py", ["contents"] = $"print({i})" })]
            : [new TextContent("done")]);
        await Run(model);
        Assert.Contains(model.Calls.Last(), m => m.Text.Contains("[Verification]"));
    }

    [Fact]
    public async Task CmdCannotSilentlyRunOnlyTheFirstLine()
    {
        if (!OperatingSystem.IsWindows()) return;
        var events = new List<RuntimeEvent>();
        using var tools = new WorkspaceTools(Request, new ApprovalGate(), e => { events.Add(e); return Task.CompletedTask; }, default);
        var command = "echo first > partial.txt\necho second";
        Assert.Contains("RunScript", await tools.RunCommandAsync(command));
        Assert.Contains("RunScript", await tools.StartBackgroundCommandAsync(command));
        Assert.False(File.Exists(FileName("partial.txt")));
        Assert.All(events.OfType<CommandExecutionEvent>(), e => Assert.Equal(CommandExecutionStatus.Failed, e.Status));
    }

    [Fact]
    public async Task ScriptRunsBothLinesAndSeparatesExitAndError()
    {
        var model = new Model(i => i == 1 ? [new FunctionCallContent("s", "RunScript", new Dictionary<string, object?>
        {
            ["shell"] = OperatingSystem.IsWindows() ? "powershell" : "sh",
            ["script"] = OperatingSystem.IsWindows()
                ? "Write-Output 'FIRST'\n[Console]::Error.WriteLine('SECOND')\nexit 7"
                : "echo FIRST\necho SECOND >&2\nexit 7"
        })] : [new TextContent("done")]);
        var events = await Run(model);
        var report = model.Calls.Last().SelectMany(m => m.Contents).OfType<FunctionResultContent>().Single().Result!.ToString()!;
        using var result = System.Text.Json.JsonDocument.Parse(report);
        Assert.Equal(7, result.RootElement.GetProperty("exitCode").GetInt32());
        Assert.Contains("FIRST", result.RootElement.GetProperty("stdout").GetString());
        Assert.Contains("SECOND", result.RootElement.GetProperty("stderr").GetString());
        Assert.True(events.OfType<CommandExecutionEvent>().Last().Status == CommandExecutionStatus.Failed);
    }

    [Fact]
    public async Task PelicanExitZeroWithFailedCheckOutlivesUnrelatedSmoke()
    {
        var model = new Model(i => i <= 2
            ? [new FunctionCallContent($"check{i}", "RunCommand", new Dictionary<string, object?>
            {
                ["command"] = i == 1 ? "echo FAIL bell" : "echo PASS ready",
                ["checkId"] = "scene", ["scope"] = i == 1 ? "portrait" : "desktop", ["expectedChecks"] = 1
            })]
            : [new TextContent("all passed")]);
        var events = await Run(model);
        var final = events.OfType<AgentMessageEvent>().Last().Text;
        Assert.Contains("bell", final);
        Assert.Contains("portrait", final);
        Assert.DoesNotContain("all passed", final);
        Assert.InRange(model.Calls.Count, 4, 5);
        Assert.All(events.OfType<CommandExecutionEvent>().Where(e => e.Status != CommandExecutionStatus.Running),
            e => Assert.Equal(CommandExecutionStatus.Completed, e.Status));
    }

    [Fact]
    public async Task LongScriptOutputPreservesJsonAndChecksExpectedStdout()
    {
        var model = new Model(i => i == 1 ? [new FunctionCallContent("s", "RunScript", new Dictionary<string, object?>
        {
            ["shell"] = OperatingSystem.IsWindows() ? "powershell" : "sh",
            ["script"] = OperatingSystem.IsWindows() ? "Write-Output ('x' * 30000)" : "printf '%030000d' 1",
            ["expectedStdout"] = "MISSING-CHECK"
        })] : [new TextContent("done")]);
        var events = await Run(model);
        var report = model.Calls.Last().SelectMany(m => m.Contents).OfType<FunctionResultContent>().Single().Result!.ToString()!;
        Assert.InRange(Encoding.UTF8.GetByteCount(report), 1, 24576);
        using var parsed = System.Text.Json.JsonDocument.Parse(report);
        Assert.Equal(0, parsed.RootElement.GetProperty("exitCode").GetInt32());
        Assert.True(parsed.RootElement.GetProperty("truncated").GetBoolean());
        Assert.False(parsed.RootElement.GetProperty("assertionPassed").GetBoolean());
        Assert.Equal(CommandExecutionStatus.Failed, events.OfType<CommandExecutionEvent>().Last().Status);
    }

    [Fact]
    public async Task ScratchDirectoryBelongsToTheTurnAndNeverTouchesWorkspace()
    {
        string scratch;
        using (var tools = new WorkspaceTools(Request, new ApprovalGate(), _ => Task.CompletedTask, default))
        {
            var output = await tools.RunCommandAsync(OperatingSystem.IsWindows() ? "echo %JANUS_TURN_TEMP%" : "echo \"$JANUS_TURN_TEMP\"");
            scratch = output.Trim();
            Assert.True(Path.IsPathFullyQualified(scratch) && Directory.Exists(scratch));
            Assert.False(scratch.StartsWith(_workspace.FullName, StringComparison.OrdinalIgnoreCase));
            File.WriteAllText(Path.Combine(scratch, "only-mine.txt"), "temp");
        }
        Assert.False(Directory.Exists(scratch));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BudgetExhaustionStopsUnexecutedTools(bool time)
    {
        var model = new Model(_ => [new FunctionCallContent("s", "WriteFile",
            new Dictionary<string, object?> { ["path"]="never.txt", ["contents"]="never" }),
            new UsageContent(new UsageDetails { InputTokenCount = 400, OutputTokenCount = 90 })], time);
        await using var engine = new CodingLiteTurnEngine(model, harness: new HarnessRuntimeSettings(
            6, null, null, MaxTurnMs: time ? 100 : 0, MaxTurnOutputTokens: time ? 0 : 50));
        var events = new List<RuntimeEvent>();
        await foreach (var e in engine.RunAsync(Request, new ApprovalGate(), new SteerMailbox(), default)) events.Add(e);
        Assert.Contains(time ? "time budget" : "output budget", Assert.IsType<TurnFailedEvent>(events.Last()).Error);
        Assert.False(File.Exists(FileName("never.txt")));
        Assert.DoesNotContain(events, e => e is TurnCompletedEvent);
    }

    [Fact]
    public async Task ContextJumpAndReadOnlyStallAreVisibleWithoutToolPayloads()
    {
        var model = new Model(i => i < 3 ? [new FunctionCallContent("c" + i, "ListDir", new Dictionary<string, object?>()),
            new UsageContent(new UsageDetails { InputTokenCount = i == 1 ? 1000 : 80000 })] : [new TextContent("done")]);
        var events = await Run(model, settings: new HarnessRuntimeSettings(6, null, null, NoProgressIterations: 2));
        Assert.Contains(model.Calls.Last(), m => m.Text.Contains("[Loop Guard]"));
        Assert.Contains(model.Calls.Last(), m => m.Text.Contains("[Context]"));
        Assert.Equal(79000, events.OfType<TurnUsageEvent>().Last().Growth);
        Assert.Equal(2, events.OfType<TurnUsageEvent>().Last().GrowthStep);
    }

    [Fact]
    public async Task BurstStreamingKeepsFinalOrderedTextWithoutThousandsOfFullSnapshots()
    {
        var model = new Model(_ => [], burst: true);
        var events = await Run(model);
        var thoughts = events.OfType<ReasoningEvent>().ToList();
        var replies = events.OfType<AgentMessageEvent>().ToList();
        Assert.InRange(thoughts.Count, 2, 100);
        Assert.InRange(replies.Count, 2, 100);
        Assert.Equal(new string('x', 2000), thoughts.Last().Text);
        Assert.Equal(new string('y', 2000), replies.Last().Text);
        Assert.True(events.IndexOf(thoughts.Last()) < events.IndexOf(replies.First()));
    }

    private sealed class Model(Func<int, AIContent[]> respond, bool stall = false, bool burst = false) : IChatClient
    {
        public List<ChatMessage[]> Calls { get; } = [];
        public List<string[]> Tools { get; } = [];
        public string? ImageHelp { get; private set; }
        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            if (stall) await Task.Delay(5000, cancellationToken);
            Calls.Add(messages.ToArray());
            ImageHelp ??= options?.Tools?.OfType<AIFunction>().FirstOrDefault(f => f.Name == "ViewImage")?.Description;
            Tools.Add(options?.Tools?.OfType<AIFunction>().Select(f => f.Name).ToArray() ?? []);
            if (burst)
            {
                for (int i = 0; i < 2000; i++)
                    yield return new ChatResponseUpdate(ChatRole.Assistant, [new TextReasoningContent("x")]);
                for (int i = 0; i < 2000; i++)
                    yield return new ChatResponseUpdate(ChatRole.Assistant, "y");
                yield break;
            }
            yield return new ChatResponseUpdate(ChatRole.Assistant, respond(Calls.Count));
            await Task.CompletedTask;
        }
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }

    private async Task<List<RuntimeEvent>> Run(Model model, TurnRequest? request = null, HarnessRuntimeSettings? settings = null)
    {
        await using var engine = new CodingLiteTurnEngine(model, harness: settings);
        var events = new List<RuntimeEvent>();
        var approvals = new ApprovalGate();
        await foreach (var e in engine.RunAsync(request ?? Request, approvals, new SteerMailbox(), default))
        {
            if (e is ApprovalRequestedEvent ask)
            {
                Assert.Equal(ApprovalKind.SendImage, ask.Kind);
                Assert.True(ask.SingleUse);
                Assert.True(approvals.TryResolve(ask.ApprovalId, true));
            }
            events.Add(e);
        }
        Assert.IsType<TurnCompletedEvent>(events.Last());
        return events;
    }

    [Fact]
    public async Task BatchBudgetBoundsTheActualNextRequestAndTracesOnlyReadMetadata()
    {
        File.WriteAllText(FileName("long"), "PRIVATE-FILE-" + new string('中', 100_000));
        File.WriteAllBytes(FileName("image"), [137,80,78,71,13,10,26,10,0,0]);
        var model = new Model(i => i == 1
            ? Enumerable.Range(0, 6).Select(n => (AIContent)new FunctionCallContent($"c{n}", "ReadFile",
                new Dictionary<string, object?> { ["path"] = n == 5 ? "image" : "long" })).ToArray()
            : [new TextContent("done")]);
        var events = await Run(model);
        var sent = model.Calls[1].SelectMany(m => m.Contents).OfType<FunctionResultContent>().Select(c => c.Result!.ToString()!).ToArray();
        Assert.Equal(6, sent.Length);
        Assert.Contains("image/png", sent[5]);
        Assert.All(sent.Take(5), s => Assert.Contains("truncated; startChar=", s));
        Assert.True(sent.Sum(s => Encoding.UTF8.GetByteCount(s)) <= 48 * 1024);
        var reads = events.OfType<ToolCallEvent>().Where(e => e.Name == "ReadFile").ToArray();
        Assert.Equal(6, reads.Length);
        Assert.All(reads, e => Assert.DoesNotContain("PRIVATE-FILE-", e.ToString()));
    }

    [Fact]
    public async Task RenamedPngAndInvalidTextAreNotReturnedAsCode()
    {
        File.WriteAllBytes(FileName("picture.cs"), [137,80,78,71,13,10,26,10,0,0,0,0,65]);
        File.WriteAllBytes(FileName("bad"), [65,66,255,254]);
        File.WriteAllText(FileName("good"), "零\n中文", Encoding.Unicode);
        File.WriteAllText(FileName("long"), new string('x', 3_000_000));
        using var tools = new WorkspaceTools(Request, new ApprovalGate(), _ => Task.CompletedTask, default,
            limits: new WorkspaceToolLimits(1000, 500, 200));
        foreach (var result in new[] { tools.ReadFile("picture.cs"), await tools.ReadFileAsync("picture.cs", 1, 1) })
        {
            Assert.Contains("image/png", result);
            Assert.Contains("13 bytes", result);
            Assert.DoesNotContain('\uFFFD', result);
        }
        Assert.Contains("binary", tools.ReadFile("bad"), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("2|中文", await tools.ReadFileAsync("good", 2, 2));
        Assert.Contains("1|xxx", await tools.ReadFileAsync("long", 1, 1));
        Assert.Contains("truncated", await tools.ReadFileAsync("long", 1, 1));
    }
}
