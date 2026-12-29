using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using SkiaSharp;

namespace Janus.Runtime.Tests;

public sealed class ArtifactTurnTests : IDisposable
{
    private readonly DirectoryInfo _workspace = Directory.CreateTempSubdirectory("janus-artifact-");
    private TurnRequest Request => new("thread", "turn", _workspace.FullName, "draw", new CodingLiteMode(),
        ApprovalPolicy: ApprovalPolicyKind.Bypass);
    private string FileName(string name) => Path.Combine(_workspace.FullName, name);
    public void Dispose() => _workspace.Delete(true);

    private sealed class Eyes(string verdict = "FAIL") : IChatClient
    {
        public byte[]? Pixels;
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            Pixels = Assert.Single(Assert.Single(messages).Contents.OfType<DataContent>()).Data.ToArray();
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant,verdict)));
        }
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public void Dispose() { }
    }

    [Fact]
    public async Task FullBackgroundHidesClippingButTheActualInspectedTargetAndDigestAgree()
    {
        const string project = """
            <Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup>
            <ItemGroup><PackageReference Include="Avalonia" Version="12.1.6"/></ItemGroup></Project>
            """;
        File.WriteAllText(FileName("Demo.csproj"),project);
        File.WriteAllText(FileName("Demo.cs"),"""
            using Avalonia;
            using Avalonia.Media;
            using Avalonia.Controls;
            public class App : Application {}
            public class Demo : Window {
                public Demo() {
                    Width=1500; Height=700;
                    var panel=new Canvas { Background=Brushes.Blue };
                    var view=new Canvas { Name="Clip", Width=1300, Height=400, Background=Brushes.White };
                    var ink=new Border { Width=1260,Height=320,Background=Brushes.Red };
                    Canvas.SetLeft(ink,20); Canvas.SetTop(ink,80); view.Children.Add(ink);
                    Canvas.SetLeft(view,100); Canvas.SetTop(view,150); panel.Children.Add(view);
                    var below=new Border { Name="Below", Width=20, Height=20 };
                    Canvas.SetTop(below,707); panel.Children.Add(below);
                    var clipped=new Canvas { Width=40, Height=40, ClipToBounds=true };
                    var child=new Border { Name="Partial", Width=50, Height=12 };
                    clipped.Children.Add(child); panel.Children.Add(clipped);
                    panel.Children.Add(new Border { Name="Invisible", Width=10, Height=10, Opacity=0 });
                    panel.Children.Add(new Border { Name="Hidden", IsVisible=false });
                    panel.Children.Add(new Border { Name="InBounds", Width=10, Height=10 });
                    Content=panel;
                }
            }
            """);
        var events = new List<RuntimeEvent>();
        var gate = new ApprovalGate();
        var eyes = new Eyes();
        using var tools = new WorkspaceTools(Request with { Vision = new("test/eyes",()=>eyes) },gate,e =>
        {
            events.Add(e);
            if (e is ApprovalRequestedEvent a)
            {
                Assert.Equal(ApprovalKind.SendImage,a.Kind);
                Assert.True(gate.TryResolve(a.ApprovalId,true));
            }
            return Task.CompletedTask;
        },default);
        var full = await tools.CaptureAvaloniaAsync("Demo.csproj","net11.0","12.1.6",
            "App","Demo","$window","paint","light","Is the content complete?",["Demo.cs"],inspect:false);
        Assert.True(full.Contains("未发现明显单边裁切"),full);
        Assert.Contains("Below:窗口外",full);
        Assert.Contains("Partial:祖先裁切",full);
        Assert.Contains("Invisible:不可见",full);
        Assert.Contains("Hidden:不可见",full);
        Assert.DoesNotContain("InBounds:",full);
        Assert.Contains("Below:窗口外",VerificationReply.Evidence(tools));
        Assert.Null(eyes.Pixels);
        Assert.False(tools.Checks.HasCases);
        var crop = await tools.CaptureAvaloniaAsync("Demo.csproj","net11.0","12.1.6",
            "App","Demo","Clip","paint","light","Is the content complete?",["Demo.cs"]);
        Assert.DoesNotContain("Below:",crop);
        Assert.True(crop.Contains("底部可能裁切"),crop);
        Assert.Contains("FAIL",crop);
        Assert.Single(events.OfType<ApprovalRequestedEvent>());
        Assert.NotNull(eyes.Pixels);
        using var image = SKBitmap.Decode(eyes.Pixels);
        Assert.Equal(1300,image.Width);
        Assert.Equal(400,image.Height);
        Assert.Equal(SKColors.White,image.GetPixel(0,0));
        Assert.Equal(SKColors.Red,image.GetPixel(30,399));
        var hash = Convert.ToHexString(SHA256.HashData(eyes.Pixels));
        var recorded = events.OfType<ToolCallEvent>().Last(t=>t.Name=="Frame");
        Assert.Equal(hash,JsonSerializer.Deserialize<FrameEvidence>(recorded.Arguments)!.Digest);
        var check = Assert.Single(events.OfType<ToolCallEvent>(),t=>t.Name=="Verification");
        Assert.Equal(hash,CheckResult.Read(check.Arguments)!.Visual!.Digest);
        Assert.True(tools.Checks.NeedsReview);
        Assert.Equal("visual-failure",tools.Checks.Review().Codes);
        Assert.True(tools.Checks.BlocksVerificationStep);
    }

    [Theory]
    [InlineData("header.svg","footer.svg")]
    [InlineData("footer.svg","header.svg")]
    public async Task SameCaseRetestResolvesOnlyTheInspectedImageEvenOnReplay(string first,string remaining)
    {
        const string svg = """<svg width="32" height="16" xmlns="http://www.w3.org/2000/svg"><rect width="32" height="16"/></svg>""";
        File.WriteAllText(FileName("header.svg"),svg);
        File.WriteAllText(FileName("footer.svg"),svg);
        var gate = new ApprovalGate();
        var checks = new List<CheckResult>();
        var verdict = "FAIL";
        using var tools = new WorkspaceTools(Request with { Vision=new("fake/eyes",()=>new Eyes(verdict)) },gate,e =>
        {
            if (e is ApprovalRequestedEvent ask) Assert.True(gate.TryResolve(ask.ApprovalId,true));
            if (e is ToolCallEvent { Name:"Verification" } result)
                checks.Add(Assert.IsType<CheckResult>(CheckResult.Read(result.Arguments)));
            return Task.CompletedTask;
        },default);
        Task<string> Inspect(string path) => tools.ViewImageAsync(path,"bounds","desktop","Full view?",[path]);
        Assert.Contains("FAIL",await Inspect("header.svg"));
        Assert.Contains("FAIL",await Inspect("footer.svg"));
        Assert.Contains("未解决 2 项",tools.Checks.FinalSummary);
        verdict = "PASS";
        File.WriteAllText(FileName(first),svg.Replace("32","24"));
        Assert.Contains("PASS",await Inspect(first));
        Assert.Equal(3,checks.Count);
        var recovered = new VerificationLedger();
        foreach (var check in checks) recovered.Record(check,replay:true);
        foreach (var ledger in new[] { tools.Checks, recovered })
        {
            Assert.True(ledger.NeedsReview,ledger.FinalSummary);
            Assert.Contains("未解决 1 项",ledger.FinalSummary);
            Assert.Contains("vision-bounds/desktop/bounds · 失败",ledger.FinalSummary);
            Assert.Contains(remaining,ledger.FinalSummary);
        }
        File.WriteAllText(FileName(remaining),svg.Replace("32","28"));
        Assert.Contains("PASS",await Inspect(remaining));
        Assert.Equal(4,checks.Count);
        recovered.Record(checks[^1],replay:true);
        Assert.False(tools.Checks.NeedsReview,tools.Checks.FinalSummary);
        Assert.Equal(tools.Checks.FinalSummary,recovered.FinalSummary);
    }

    [Fact]
    public async Task RetainingAFrameAndApprovingVisionAreIndependentEvenWithFullAccess()
    {
        File.WriteAllText(FileName("App.csproj"),"""
            <Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup>
            <ItemGroup><PackageReference Include="Avalonia" Version="12.1.6"/></ItemGroup></Project>
            """);
        File.WriteAllText(FileName("App.cs"),"""
            using Avalonia;
            using Avalonia.Media;
            using Avalonia.Controls;
            public class App : Application {}
            public class View : Window {
                public View() {
                    Width=400; Height=200;
                    Content=new Border { Name="Panel", Width=160, Height=80, Background=Brushes.Green,
                        Child=new Border { Margin=new Thickness(10), Background=Brushes.Red }};
                }
            }
            """);
        var eyes = new Eyes("PASS");
        byte[]? saved = null;
        var gate = new ApprovalGate();
        var events = new List<RuntimeEvent>();
        bool retain = true;
        using var tools = new WorkspaceTools(Request with { Vision=new("fake/eyes",()=>eyes),
            SaveFrame=png=>{ saved=png; return Guid.NewGuid().ToString("N"); } },gate,e=>
        {
            events.Add(e);
            if (e is ApprovalRequestedEvent ask)
            {
                Assert.False(gate.TryResolve(ask.ApprovalId,ApprovalDecision.AcceptForTurn));
                Assert.True(gate.TryResolve(ask.ApprovalId,ask.Kind==ApprovalKind.WriteFile ? retain : !retain));
            }
            return Task.CompletedTask;
        },default);
        Task<string> Grab() => tools.CaptureAvaloniaAsync("App.csproj","net11.0","12.1.6",
            "App","View","Panel","panel","light","Is the red center visible?",["App.cs"],retain:true,inspect:true);
        Assert.Contains("未获同意",await Grab());
        Assert.NotNull(saved);
        Assert.Null(eyes.Pixels);
        Assert.Equal(0,tools.Checks.CurrentPasses);
        var first = events.OfType<ToolCallEvent>().Last(e=>e.Name=="Frame");
        Assert.NotNull(JsonSerializer.Deserialize<FrameEvidence>(first.Arguments)!.ArtifactId);
        Assert.True(tools.Checks.Declare(new("look","visual","center","vision-panel","light","panel",null)));
        Assert.False(tools.Checks.BlocksVerificationStep);
        var local = await tools.CaptureAvaloniaAsync("App.csproj","net11.0","12.1.6",
            "App","View","Panel","panel","light","Is the red center visible?",["App.cs"]);
        Assert.Contains("未再次申请",local);
        Assert.Null(eyes.Pixels);
        Assert.Equal(2,events.OfType<ApprovalRequestedEvent>().Count());
        Assert.Equal("visual-pending",tools.Checks.Review().Codes);
        retain = false;
        var original = saved;
        saved = null;
        Assert.Contains("独立检查：PASS",await Grab());
        Assert.Null(saved);
        Assert.Equal(original,eyes.Pixels);
        Assert.Equal(4,events.OfType<ApprovalRequestedEvent>().Count());
        Assert.Null(JsonSerializer.Deserialize<FrameEvidence>(events.OfType<ToolCallEvent>().Last(e=>e.Name=="Frame").Arguments)!.ArtifactId);
        Assert.True(tools.Checks.Declare(new("look","visual","center","vision-panel","light","panel",null)));
        Assert.Contains("独立视觉通过",tools.Checks.Coverage);
        await tools.WriteFileAsync("App.cs","// replacement");
        Assert.Contains("旧版通过，待复测",tools.Checks.Coverage);
        var stale = VerificationReply.Evidence(tools);
        Assert.Contains("目标外观未核实",stale);
        Assert.DoesNotContain("独立检查：PASS",stale);
    }

    [Fact]
    public async Task TransparentPreviewNeverVerifiesAControl()
    {
        using var blank = new SKBitmap(64,64);
        blank.Erase(SKColors.Transparent);
        using var png = blank.Encode(SKEncodedImageFormat.Png,100);
        File.WriteAllBytes(FileName("control.png"),png.ToArray());
        using var tools = new WorkspaceTools(Request,new ApprovalGate(),_=>Task.CompletedTask,default);
        Assert.Contains("透明",await tools.ViewImageAsync("control.png"));
        Assert.Equal(0,tools.Checks.CurrentPasses);
    }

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
    public async Task MissingVisionRouteKeepsVisualReviewWithoutReopeningFunctionalTasksOrCallingAgain()
    {
        var checks = new VerificationLedger();
        checks.Record(new CheckResult("game","ui",0,["move"],[],true));
        Assert.True(checks.Declare(new("board","visual","appearance","vision-board","ui","board",null)));
        var model = new Model(_ => [new TextContent("运行：dotnet run")]);
        var events = await Run(model, Request with {
            InitialChecks=checks, InitialTasks=[new("v","验证交互",PlanStepStatus.Completed)] });
        Assert.Single(model.Calls);
        var review = Assert.Single(events.OfType<ToolCallEvent>(),e=>e.Name=="ReviewNeeded");
        Assert.Equal("visual-pending,environment",review.Arguments);
        Assert.Equal(CommandExecutionStatus.Completed,review.Status);
        Assert.Contains("设置 → 模型",review.Output);
        Assert.Contains("视觉待验收",events.OfType<AgentMessageEvent>().Last().Text);
        Assert.Equal("review",checks.DeliveryState);
        Assert.Empty(events.OfType<ApprovalRequestedEvent>());
    }

    [Fact]
    public async Task UnavailableVisionDoesNotMaskFailuresOrSpendExtraCallsOnTheVerificationPlan()
    {
        var checks=new VerificationLedger();
        checks.Record(new CheckResult("game","ui",0,[],["legal"],true));
        Assert.True(checks.Declare(new("board","visual","appearance","vision-board","ui","board",null)));
        var model=new Model(_=>[new TextContent("运行：dotnet run")]);
        var events=await Run(model,Request with { InitialChecks=checks,VisionMode=VisionSelection.Specified,
            InitialTasks=[new("v","验证对局",PlanStepStatus.Completed)] });
        Assert.Equal(2,model.Calls.Count);
        Assert.True(checks.BlocksVerificationStep);
        var review=Assert.Single(events.OfType<ToolCallEvent>(),e=>e.Name=="ReviewNeeded");
        Assert.Equal(CommandExecutionStatus.Failed,review.Status);
        Assert.Equal("functional-failure,visual-pending,environment",review.Arguments);
        Assert.Contains("game/ui/legal",review.Output);
        Assert.Contains("imageInput",review.Output);
        Assert.DoesNotContain("未配置",review.Output);
        Assert.Empty(events.OfType<ApprovalRequestedEvent>());
    }

    [Fact]
    public async Task SettledFunctionStepCanCloseWhenOnlyIndependentInspectionIsUnavailable()
    {
        using var tools=new WorkspaceTools(Request,new ApprovalGate(),_=>Task.CompletedTask,default);
        await tools.TaskCreateAsync("验证交互","v");
        tools.Checks.Record(new CheckResult("game","ui",0,["move"],[],true));
        await tools.DeclareBehaviorAsync(new("board","visual","appearance",null,null,null,"尚未验收"));
        Assert.Contains("视觉待验收",tools.NextCheck);
        await tools.TaskUpdateAsync("v","completed");
        await tools.ReconcileVerificationTaskAsync();
        Assert.Equal(PlanStepStatus.Completed,Assert.Single(tools.TaskBoardSnapshot).Status);
        Assert.Equal("review",tools.Checks.DeliveryState);
        tools.Checks.Edited("Board.cs");
        Assert.Contains("functional-pending",tools.Checks.Review().Codes);
        Assert.True(tools.Checks.BlocksVerificationStep);
    }

    [Fact]
    public async Task ConfiguredVisionOffersOneSpecificCaptureWhenOnlyTheMappingExists()
    {
        var checks = new VerificationLedger();
        checks.Record(new CheckResult("game","ui",0,["move"],[],true));
        Assert.True(checks.Declare(new("board","visual","appearance","vision-board","ui","board",null)));
        var model = new Model(_ => [new TextContent("运行：dotnet run")]);
        await Run(model, Request with { InitialChecks=checks, Vision=new("test/eyes",()=>new Eyes()) });
        Assert.Equal(2,model.Calls.Count);
        Assert.Contains(model.Calls[1], m => m.Text.Contains("CaptureAvalonia") && m.Text.Contains("visualCheck=board"));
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
