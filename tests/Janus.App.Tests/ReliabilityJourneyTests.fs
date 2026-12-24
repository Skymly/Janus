module Janus.App.Tests.ReliabilityJourneyTests

open System
open System.IO
open System.Collections.Generic
open System.Threading.Channels
open System.Threading.Tasks
open Microsoft.Extensions.AI
open Xunit
open Janus.Runtime
open Janus.Host
open Janus.Ahp
open Janus.App

type private Model(script: int -> AIContent list) =
    let mutable step = 0
    interface IChatClient with
        member _.Dispose() = ()
        member _.GetService(_,_) = null
        member _.GetResponseAsync(_,_,_) = Task.FromResult(ChatResponse(ChatMessage(ChatRole.Assistant,"summary")))
        member _.GetStreamingResponseAsync(_,_,ct) =
            step <- step+1
            let channel = Channel.CreateUnbounded<ChatResponseUpdate>()
            for part in script step do
                channel.Writer.TryWrite(ChatResponseUpdate(Nullable ChatRole.Assistant, ResizeArray<AIContent>([part]))) |> ignore
            channel.Writer.Complete()
            channel.Reader.ReadAllAsync(ct)

let private call id name pairs =
    let args = Dictionary<string,obj | null>()
    for key,value in pairs do args[key] <- value
    FunctionCallContent(id,name,args) :> AIContent

let private write = call "w" "WriteFile" ["path",box "src/input.txt";"contents",box "good"]
let private check =
    call "r" "RunCommand"
        ["command", box (if OperatingSystem.IsWindows() then @"type src\input.txt" else "cat src/input.txt")
         "checkId",box "file"; "scope",box "read"; "expectedStdout",box "good"; "checkPaths",box [|"src/input.txt"|]]
let private claim () : AIContent list =
    [ TextContent("[文件](src/input.txt)\n运行：`demo`。全部"); TextContent("通过。") ]

let private host data script =
    new JanusHost(data,new CodingLiteTurnEngine(new Model(script)))

let private start (client: InProcessAhpClient) workspace =
    let id = client.CreateThread("local",workspace,"coding")
    let mutable error = null
    Assert.True(client.SetThreadApprovalPolicy(id,"bypass",&error),error)
    Assert.True(client.TryStartTurn(id,"deliver",&error),error)
    id

let private observe (client: InProcessAhpClient) id canContinue =
    task {
        do! WalkthroughHarness.waitFor (TimeSpan.FromSeconds 30.) (fun () -> not (client.IsTurnActive id))
        // Also exercise the wire snapshot; the UI receives only AHP Items.
        let snapshot = client.Snapshot |> Codec.sessionToDto |> Codec.sessionFromDto
        let thread = snapshot.TryThread(id) |> Option.get
        let turn = List.last thread.Turns
        Assert.Equal(TurnStatus.Completed,turn.Status)
        Assert.Equal(canContinue,JanusHost.CanContinue thread)
        Assert.Equal(canContinue,(Conversation.section thread turn).CanContinue)
        return thread,turn,Conversation.lastAgentText turn |> Option.get
    }

[<Fact>]
let desktopCheckInjectsPointerEventsAndWaitsForCallbacksInASeparateProcess () =
    task {
        let root = Directory.CreateTempSubdirectory("janus-desktop-")
        let work = root.CreateSubdirectory("app").FullName
        let data = root.CreateSubdirectory("state").FullName
        try
            let project = """<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup>
  <ItemGroup><PackageReference Include="Avalonia.Themes.Fluent" Version="12.1.6" /></ItemGroup>
</Project>"""
            let window = """
using Avalonia;
using Avalonia.Controls;
using Avalonia.Themes.Fluent;
public class ExampleApp : Application {
    public override void Initialize() => Styles.Add(new FluentTheme());
}
public class Example : Window {
    public int Count {get; private set;}
    public Example() {
        Width = 300; Height = 200;
        var action = new Button { Content = "Next", Width = 150, Height = 100,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center };
        action.Click += async (_,_) => {
            action.IsEnabled = false;
            await System.Threading.Tasks.Task.Delay(25);
            Count++;
            action.IsEnabled = true;
        };
        Content = action;
    }
}
"""
            let body = """
Boot<ExampleApp>();
var w = new Example();
w.Show();
Click(w,150,100);
Check("first",WaitUntil(()=>w.Count == 1));
Click(w,150,100);
Check("second",WaitUntil(()=>w.Count == 2));
Click(w,10,10);
Check("outside",WaitUntil(()=>w.Count == 3,150));
var target = new Border { Width=40, Height=32, Background=Avalonia.Media.Brushes.Red };
var panel = new Canvas { Children = { target } };
w.Content = panel;
Canvas.SetLeft(target, 50);
Canvas.SetTop(target, 100);
w.UpdateLayout();
int hits = 0;
target.PointerPressed += (_,_) => hits++;
Dispatcher.UIThread.Post(() => Canvas.SetTop(target,38));
WaitUntil(()=>target.Bounds.Width==40);
var point = target.TranslatePoint(new Point(20,16),w).Value;
Click(w,point.X,point.Y);
Check("first-layout",hits==1);
Dispatcher.UIThread.Post(() => Canvas.SetTop(target,100));
ClickControl(target,20,16);
Check("moved",hits==2);
using (var crop = CaptureControl(target)) crop.Save("target.png");
w.Close();
"""
            File.WriteAllText(Path.Combine(work,"Example.csproj"), project)
            File.WriteAllText(Path.Combine(work,"Example.cs"), window)
            let probe =
                call "ui" "RunAvaloniaCheck"
                    ["project",box "Example.csproj";"framework",box "net11.0";"avaloniaVersion",box "12.1.6"
                     "body",box body;"checkId",box "desktop";"scope",box "pointer"
                     "expectedChecks",box 5;"checkPaths",box [|"Example.cs"|]]
            let behavior =
                call "b" "DeclareBehavior"
                    ["id",box "repeat";"kind",box "interaction";"behavior",box "异步回调后第二次点击"
                     "checkId",box "desktop";"scope",box "pointer";"caseName",box "second"]
            use owner = host data (function 1 -> [behavior;probe] | _ -> [TextContent("全部通过。")])
            use client = owner.Subscribe()
            let id = start client work
            do! WalkthroughHarness.waitFor (TimeSpan.FromSeconds 90.) (fun () -> not (client.IsTurnActive id))
            let! _,turn,text = observe client id true
            let output = turn.Items |> List.map (Item.surface >> _.Detail) |> String.concat "\n"
            Assert.True(output.Contains("PASS first") && output.Contains("PASS second") && output.Contains("FAIL outside"),output)
            Assert.Contains("PASS first-layout",output)
            Assert.Contains("PASS moved",output)
            use image = SkiaSharp.SKBitmap.Decode(Path.Combine(work,"target.png"))
            Assert.Equal(40,image.Width)
            Assert.Equal(32,image.Height)
            Assert.Equal(SkiaSharp.SKColors.Red,image.GetPixel(20,31))
            Assert.Equal(SkiaSharp.SKColors.Red,image.GetPixel(20,0))
            Assert.Contains("当前版本通过 4 项，未解决 1 项",text)
            Assert.Contains("desktop/pointer/outside · 失败",text)
            Assert.Contains("异步回调后第二次点击 → desktop/pointer/second · 关联断言通过",text)
            Assert.Contains("视觉：未关联行为",text)
            Assert.DoesNotContain("全部通过",text)
            Assert.Empty(Directory.GetDirectories work)
            Assert.Equal(3, (Directory.GetFiles work).Length)
        finally root.Delete(true)
    }

[<Fact>]
let retryChecksDiskBeforeFirstModelCallAfterRestart () =
    task {
        let root = Directory.CreateTempSubdirectory("janus-retry-")
        let workspace = root.CreateSubdirectory("work").FullName
        let data = root.CreateSubdirectory("state").FullName
        try
            let! id,priorId = task {
                use owner = host data (function 1 -> [write;check] | _ -> claim())
                use client = owner.Subscribe()
                let id = start client workspace
                let! _,turn,text = observe client id false
                Assert.Contains("当前版本通过 1 项", text)
                return id,turn.Id
            }
            let path = Path.Combine(workspace,"src","input.txt")
            let original = File.GetLastWriteTimeUtc path
            File.WriteAllText(path,"baad")
            File.SetLastWriteTimeUtc(path,original)
            use owner = host data (fun _ -> claim())
            use client = owner.Subscribe()
            let mutable error = null
            Assert.True(client.TryRecoverTurn(id,priorId,true,&error),error)
            let! _,turn,text = observe client id true
            let drift = turn.Items |> List.findIndex (function ToolCall(_,"janus.checks","InputDrift",_,_,_) -> true | _ -> false)
            let attempt = turn.Items |> List.findIndex (function ModelAttempt _ -> true | _ -> false)
            Assert.True(drift < attempt)
            Assert.Contains("待复测",text)
            Assert.Contains("当前版本通过 0 项",text)
            Assert.DoesNotContain("全部通过",text)
            Assert.DoesNotContain(turn.Items,function CommandExecution _ | FileChange _ -> true | _ -> false)
            Assert.Equal("baad",File.ReadAllText path)
        finally root.Delete(true)
    }

[<Fact>]
let staleScriptEvidenceSurvivesRestartAndConvergesAfterRealRetest () =
    task {
        let root = Directory.CreateTempSubdirectory("janus-recovery-")
        let workspace = root.CreateSubdirectory("work").FullName
        let data = root.CreateSubdirectory("state").FullName
        let path = Path.Combine(workspace,"src","input.txt")
        let behavior =
            call "b" "DeclareBehavior"
                ["id",box "read"; "kind",box "other"; "behavior",box "读取预期内容"
                 "checkId",box "file"; "scope",box "read"; "caseName",box "literal"]
        let damage =
            call "s" "RunScript"
                ["shell",box (if OperatingSystem.IsWindows() then "powershell" else "sh")
                 "script",box (if OperatingSystem.IsWindows() then "Set-Content src/input.txt bad -NoNewline" else "printf bad > src/input.txt")]
        try
            let! id = task {
                use owner = host data (function
                    | 1 -> [write;behavior;check]
                    | 2 -> [damage]
                    | _ -> claim())
                use client = owner.Subscribe()
                let id = start client workspace
                let! thread,turn,text = observe client id true
                Assert.Equal("bad",File.ReadAllText path)
                Assert.Contains("待复测",text)
                Assert.Contains("读取预期内容 → file/read/literal · 旧版通过，待复测",text)
                Assert.DoesNotContain("全部通过",text)
                Assert.Contains("未解决 1 项",TaskBoard.telemetryDetails thread)
                Assert.Contains("运行：`demo`",text)
                Assert.Contains("[文件](src/input.txt)",text)
                Assert.Single(turn.Items |> List.filter (function FileChange(_,_,_,Applied) -> true | _ -> false)) |> ignore
                Assert.Contains(turn.Items,function ToolCall(_,"janus.checks","Verification",_,CommandStatus.Completed,_) -> true | _ -> false)
                Assert.Contains(turn.Items,function ToolCall(_,"janus.checks","InputDrift",_,_,_) -> true | _ -> false)
                let history = Inspector.files client.Snapshot id |> List.exactlyOne
                Assert.Contains("+good",history.Patch)
                let disk = client.ReviewWorkspace id
                let delta = Assert.Single(disk.Changes)
                Assert.Contains("+bad",delta.Patch)
                Assert.Equal("unattributed",delta.Attribution)
                return id
            }
            use resumed = host data (function
                | 1 -> [call "fix" "EditFile" ["path",box "src/input.txt"; "oldText",box "bad"; "newText",box "good"]]
                | 2 -> [check]
                | 3 -> claim()
                | _ -> [TextContent("ordinary answer")])
            use client = resumed.Subscribe()
            let! _,prior,priorText = observe client id true
            Assert.Contains("待复测",priorText)
            let mutable error = null
            Assert.True(client.TryRecoverTurn(id,prior.Id,false,&error),error)
            let! thread,turn,text = observe client id false
            Assert.Equal(2,thread.Turns.Length)
            Assert.Equal("good",File.ReadAllText path)
            Assert.Contains("当前版本通过 1 项",text)
            Assert.Contains("当前版本通过 1 项",TaskBoard.telemetryDetails thread)
            Assert.Contains("file/read",text)
            Assert.Contains("读取预期内容 → file/read/literal · 关联断言通过",text)
            Assert.DoesNotContain("待复测",text)
            Assert.False(client.TryRecoverTurn(id,turn.Id,false,&error))
            Assert.True(client.TryStartTurn(id,"another question",&error),error)
            let! _,_,fresh = observe client id false
            Assert.Equal("ordinary answer",fresh)
        finally root.Delete(true)
    }

[<Theory>]
[<InlineData(true)>]
[<InlineData(false)>]
let commandDetailsAndIndependentOperationsSurviveAHPAndRestart timeouts =
    task {
        let root = Directory.CreateTempSubdirectory("janus-operations-")
        let workspace = root.CreateSubdirectory("work").FullName
        let data = root.CreateSubdirectory("state").FullName
        if timeouts then File.WriteAllText(Path.Combine(workspace,"data"),String('z',30000))
        let launch i =
            let slow = if OperatingSystem.IsWindows() then "ping -n 8 127.0.0.1" else "sleep 8"
            let longOutput = if OperatingSystem.IsWindows() then "type data" else "cat data"
            let command = if i=1 then longOutput + " && " + slow else slow
            call "same" "RunCommand" ["command",box command; "timeoutMs",box 350; "expectedStdout",box "never"]
        let verify (thread: Janus.Ahp.Thread,turn: Turn,text:string) =
            if timeouts then
                let failed = turn.Items |> List.choose (function CommandExecution(id,_,CommandStatus.Failed,s) -> Some (id,s) | _ -> None)
                Assert.Equal(2,failed.Length)
                Assert.All(failed,fun (_,s) -> Assert.Contains("timed out",s))
                let calls = turn.Items |> List.choose (function ToolCall(id,"janus.tools","RunCommand",_,CommandStatus.Failed,s) -> Some (id,s) | _ -> None)
                Assert.Equal(2,calls.Length)
                Assert.Contains("truncated",snd calls[0])
                Assert.Contains("\"timedOut\":true",snd calls[1])
                for (tool,_),(cmd,_) in List.zip calls failed do
                    Assert.Equal(tool.Replace(":tool",":cmd"),cmd)
                Assert.Contains("命令或工具失败 2 次", TaskBoard.telemetryDetails thread)
                let blocks = (Conversation.section thread turn).Blocks
                Assert.Contains("2 项失败", ConversationTimeline.phases blocks |> ConversationTimeline.phaseHeadline)
            else
                Assert.Contains("仅有命令输出",text)
                Assert.Contains("功能未核实",text)
                Assert.Contains("功能未核实",TaskBoard.telemetryDetails thread)
                Assert.DoesNotContain("全部通过",text)
                Assert.Contains("[文件](src/input.txt)",text)
                Assert.DoesNotContain(turn.Items,function ToolCall(_,"janus.checks","Verification",_,_,_) -> true | _ -> false)
        try
            let! id = task {
                use owner = host data (fun i ->
                    if timeouts && i<=2 then [launch i]
                    elif not timeouts && i=1 then [write;call "log" "RunCommand" ["command",box "echo PASS file && echo DONE failures=0"]]
                    else claim())
                use client = owner.Subscribe()
                let id = start client workspace
                let! result = observe client id timeouts
                verify result
                return id
            }
            use restarted = host data (fun _ -> failwith "Unexpected model request")
            use client = restarted.Subscribe()
            let! result = observe client id timeouts
            verify result
        finally root.Delete(true)
    }
