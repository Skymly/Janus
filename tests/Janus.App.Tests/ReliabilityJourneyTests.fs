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

type private Model(script: int -> AIContent list, ?observeResults: string list -> unit) =
    let mutable step = 0
    interface IChatClient with
        member _.Dispose() = ()
        member _.GetService(_,_) = null
        member _.GetResponseAsync(_,_,_) = Task.FromResult(ChatResponse(ChatMessage(ChatRole.Assistant,"summary")))
        member _.GetStreamingResponseAsync(messages,_,ct) =
            match observeResults with
            | Some record ->
                messages |> Seq.collect _.Contents
                |> Seq.choose (function :? FunctionResultContent as r -> Some(string r.Result) | _ -> None)
                |> List.ofSeq |> record
            | None -> ()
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
    let id = client.CreateSession("local",workspace,"coding")
    let mutable error = null
    Assert.True(client.SetSessionApprovalPolicy(id,"bypass",&error),error)
    Assert.True(client.TryStartTurn(id,"deliver",&error),error)
    id

let private observe (client: InProcessAhpClient) id canContinue =
    task {
        do! WalkthroughHarness.waitFor (TimeSpan.FromSeconds 30.) (fun () -> not (client.IsTurnActive id))
        // Also exercise the wire snapshot; the UI receives only AHP Items.
        let snapshot = client.Snapshot |> Codec.hostStateToDto |> Codec.hostStateFromDto
        let thread = snapshot.TrySession(id) |> Option.get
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
            let! thread,turn,text = observe client id true
            let detail=TaskBoard.telemetryDetails thread
            Assert.Contains("审批等待 0 ms",detail)
            Assert.Contains("工具执行",detail)
            Assert.Contains("模型等待",detail)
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

let private fixture work guarded =
    File.WriteAllText(Path.Combine(work,"Pad.csproj"),"""<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup>
  <ItemGroup><PackageReference Include="Avalonia.Themes.Fluent" Version="12.1.6" /></ItemGroup>
</Project>""")
    let source = """
using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Themes.Fluent;

public class PadApp : Application {
    public override void Initialize() => Styles.Add(new FluentTheme());
}
public class Dots : Control {
    public int Selected, Changes;
    public override void Render(DrawingContext c) {
        c.FillRectangle(Brushes.White, new Rect(Bounds.Size));
        for (int i=-1;i<=1;i++)
            for (int j=-1;j<=1;j++)
                c.DrawEllipse(Brushes.Red,null,new Point(260+i*40.6,275.9+j*40.6),18.7,18.7);
    }
    public Dots() {
        Name="Surface"; Width=520; Height=430;
        PointerPressed += (_,e) => {
            var p=e.GetPosition(this);
            double x=p.X-260, y=p.Y-275.9;
            int Index(double d) => (int)(Pad.Guarded ? Math.Round(d/40.6) : Math.Floor(d/40.6));
            int i=Index(x), j=Index(y);
            if (Math.Abs(i)>1 || Math.Abs(j)>1) return;
            if (Pad.Guarded && Math.Pow(x-i*40.6,2)+Math.Pow(y-j*40.6,2)>18.7*18.7) return;
            Selected=5+i+3*j; Changes++;
        };
    }
}
public class Pad : Window {
    public static bool Guarded = GUARDED;
    public Dots Surface = new();
    public Button Mode=new(), Level=new(), Start=new(), Reset=new(), Cancel=new();
    public int Current, Difficulty, Requests, Value, Settled;
    public bool Busy;
    public TaskCompletionSource<int>[] Gates = {new(),new(),new()};
    int generation;
    public Pad() {
        Width=600; Height=560;
        var panel=new Canvas { Background=Brushes.Blue, Children={ Surface } };
        Content=panel; Canvas.SetLeft(Surface,30); Canvas.SetTop(Surface,60);
        int offset=0;
        foreach(var b in new[]{Mode,Level,Start,Reset,Cancel}) {
            b.Width=90; b.Height=40; panel.Children.Add(b); Canvas.SetLeft(b,offset); offset+=100;
        }
        void Clear(){ generation++; Busy=false; Value=0; }
        Reset.Click += (_,_)=>Clear(); Cancel.Click += (_,_)=>Clear();
        Mode.Click += (_,_)=>{ Current++; Clear(); };
        Level.Click += (_,_)=>Difficulty++;
        Start.Click += async (_,_)=>{
            if (Busy) return;
            Busy=true;
            var id=++generation;
            var result=await Gates[Requests++].Task;
            if (!Guarded || generation==id) { Value=result; Busy=false; }
            Settled++;
        };
    }
}
"""
    File.WriteAllText(Path.Combine(work,"Pad.cs"),source.Replace("GUARDED",if guarded then "true" else "false"))

let private padCheck body count =
    call "pad" "RunAvaloniaCheck"
        ["project",box "Pad.csproj"; "framework",box "net11.0"; "avaloniaVersion",box "12.1.6"
         "body",box body;"checkId",box "pad";"scope",box "inputs"
         "expectedChecks",box count;"checkPaths",box [|"Pad.cs"|]]

let private points = """
Boot<PadApp>(); var w=new Pad(); w.Show();
var s=w.Surface;
ClickControl(s,260,275.9);
Check("legacy-center",s.Selected==5 && s.Changes==1);
PointCases(s,()=>(s.Selected,s.Changes),
    ("left",259,275.9,(5,2)),("up",260,274.9,(5,3)),
    ("right",261,275.9,(5,4)),("down",260,276.9,(5,5)),
    ("inside",278,275.9,(5,6)),("outside",279,275.9,(5,6)),
    ("neighbor",300.6,275.9,(6,7)),("blank",12,12,(6,7)));
Dispatcher.UIThread.Post(()=>Canvas.SetTop(s,122));
PointCases(s,()=>(s.Selected,s.Changes),("moved",260,275.9,(5,8)));
PointCases(w.Mode,()=>w.Current,("mode",null,null,1));
PointCases(w.Level,()=>w.Difficulty,("difficulty",null,null,1));
w.Close();
"""

let private padRun guarded body count =
    task {
        let root = Directory.CreateTempSubdirectory("janus-pad-")
        let work = root.CreateSubdirectory("work").FullName
        try
            fixture work guarded
            use owner = host (root.CreateSubdirectory("state").FullName) (function 1 -> [padCheck body count] | _ -> claim())
            use client = owner.Subscribe()
            let id = start client work
            do! WalkthroughHarness.waitFor (TimeSpan.FromSeconds 90.) (fun () -> not (client.IsTurnActive id))
            let! _,turn,text = observe client id (not guarded)
            let output = turn.Items |> List.choose (function CommandExecution(_,_,_,s) -> Some s | _ -> None) |> String.concat "\n"
            Assert.DoesNotContain("全部通过",text)
            return output,text
        finally root.Delete(true)
    }

[<Theory>]
[<InlineData(true)>]
[<InlineData(false)>]
let pointerMatrixDetectsWrongTargetAndRecordsExactState guarded =
    task {
        let! output,text = padRun guarded points 12
        Assert.True(output.Contains("PASS legacy-center"),output)
        Assert.Contains("PASS mode",output)
        Assert.Contains("PASS difficulty",output)
        if guarded then
            Assert.Contains("当前版本通过 12 项，未解决 0 项",text)
            Assert.Contains("PASS moved",output)
        else
            Assert.Contains("FAIL left",output)
            Assert.Contains("FAIL up",output)
            Assert.Contains("left local=(259,275.9) expected=(5, 2) actual=(4, 2)",output)
            Assert.Contains("pad/inputs/up · 失败",text)
    }

[<Fact>]
let measuredPointsAndKeyboardExerciseControlsAndPumpPendingChanges () =
    task {
        let script = """
Boot<PadApp>(); var w=new Pad(); w.Show();
var p=GridPoint(w.Surface,3,3,1,1,219.4,235.3,40.6,40.6);
PointCases(w.Surface,()=>w.Surface.Selected,("hit",p.X-1,p.Y,5));
PressControl(w.Level,PhysicalKey.Space);
Check("level",w.Difficulty==1);
ClickControl(w.Start);
w.Gates[0].SetResult(7);
After("first",()=>w.Settled==1,()=>w.Value,7);
ClickControl(w.Start);
w.Gates[1].SetResult(9);
After("second",()=>w.Settled==2,()=>w.Value,9);
Check("visible",VisibleInWindow(w.Level));
During("idle",()=>w.Value==9,80);
var timer=new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(25) };
timer.Tick+=(_,_)=>{ timer.Stop(); w.Value=12; };
timer.Start();
During("unexpected-change",()=>w.Value==9,150);
w.Close();
"""
        let! output,text = padRun false script 7
        Assert.True(output.Contains("PASS level"),output)
        Assert.Contains("STATE:PASS second",output)
        Assert.Contains("PASS visible",output)
        Assert.Contains("PASS idle",output)
        Assert.Contains("FAIL unexpected-change",output)
        Assert.Contains("回调后状态 2",text)
        Assert.Contains("FAIL hit",output)
        Assert.Contains("当前版本通过 5 项，未解决 2 项",text)
    }

let private races = """
foreach (var branch in new[]{"reset","cancel","switch","reverse"}) {
    var r=new Pad(); r.Show();
    (int,int,int,bool) Read() => (r.Value,r.Requests,r.Current,r.Busy);
    PointCases(r.Start,Read,(branch+"-busy",null,null,(0,1,0,true)));
    int mode=branch=="switch"?1:0;
    var change=branch=="switch"?r.Mode:branch=="cancel"?r.Cancel:r.Reset;
    PointCases(change,Read,(branch+"-immediate",null,null,(0,1,mode,false)));
    bool reverse=branch=="reverse";
    if (reverse) {
        PointCases(r.Start,Read,("new-busy",null,null,(0,2,0,true)));
        r.Gates[1].SetResult(22);
        After("new-first",()=>r.Settled==1,Read,(22,2,0,false));
    }
    int n=reverse?2:1;
    r.Gates[0].SetResult(11);
    After(branch+"-old",()=>r.Settled==n,Read,(reverse?22:0,n,mode,false));
    ClickControl(r.Start);
    Check(branch+"-next",r.Requests==n+1 && r.Busy && r.Current==mode);
    r.Gates[n].SetResult(33);
    After(branch+"-done",()=>r.Settled==n+1,Read,(33,n+1,mode,false));
    r.Close();
}
"""

[<Theory>]
[<InlineData(false)>]
[<InlineData(true)>]
let gatedCallbacksMustSettleBeforeAssertingAndRepeating guarded =
    task {
        let! output,text = padRun guarded ("Boot<PadApp>();\n"+races) 22
        for name in ["reset";"cancel";"switch";"reverse"] do
            for step in ["busy";"immediate";"next";"done"] do
                Assert.True(output.Contains($"PASS {name}-{step}"),output)
            if guarded then Assert.Contains($"PASS {name}-old",output)
            else Assert.Contains($"pad/inputs/{name}-old · 失败",text)
        if guarded then Assert.Contains("当前版本通过 22 项，未解决 0 项",text)
        else
            Assert.Contains("actual=(11, 2, 0, False) assertion failed",output)
            Assert.Contains("当前版本通过 18 项，未解决 4 项",text)
    }

[<Fact>]
let missingSignalAndTimeoutNeverPassAnInstantaneouslyTrueState () =
    task {
        let body = """
Boot<PadApp>();
After("invisible",null,()=>1,1);
After("late",()=>false,()=>1,1,10);
After("wrong",()=>true,()=>2,1);
"""
        let! output,text = padRun false body 3
        Assert.True(output.Contains("invisible: no completion signal"),output)
        Assert.Contains("late: timeout",output)
        Assert.Contains("wrong settled expected=1 actual=2 assertion failed",output)
        Assert.Contains("pad/inputs/invisible · 未核实",text)
        Assert.Contains("pad/inputs/late · 未核实",text)
        Assert.Contains("pad/inputs/wrong · 失败",text)
    }

let private frame target retain inspect =
    call "frame" "CaptureAvalonia"
        ["project",box "Pad.csproj";"framework",box "net11.0";"avaloniaVersion",box "12.1.6"
         "appType",box "PadApp";"windowType",box "Pad";"target",box target
         "visualCheck",box "content"; "scope",box "surface"; "purpose",box "Is all content visible?"
         "checkPaths",box [|"Pad.cs"|];"retain",box retain;"inspect",box inspect]

[<Theory>]
[<InlineData("Surface")>]
[<InlineData("Absent")>]
let fixedRendererCapturesOnlySelectedSurfaceOrReportsFailure (target:string) =
    task {
        let root = Directory.CreateTempSubdirectory("janus-render-")
        let work = root.CreateSubdirectory("work").FullName
        try
            fixture work true
            use owner = host (root.CreateSubdirectory("state").FullName) (function 1 -> [frame target false true] | _ -> claim())
            use client = owner.Subscribe()
            let id = start client work
            do! WalkthroughHarness.waitFor (TimeSpan.FromSeconds 90.) (fun () -> not (client.IsTurnActive id))
            let! _,turn,text = observe client id false
            let output = turn.Items |> List.map (Item.surface >> _.Detail) |> String.concat "\n"
            Assert.True(text.Contains("外观未核实"),output)
            if target="Surface" then
                Assert.Contains("Surface · 520×430",text)
                Assert.Contains("本地检查",text)
                Assert.Contains("modelRoutes.vision",text)
                Assert.Contains("遮挡",text)
            else
                Assert.Contains("采集失败",text)
                Assert.DoesNotContain("本地检查",text)
            Assert.DoesNotContain("全部通过",text)
            Assert.Empty(Directory.GetDirectories work)
            Assert.Equal(2, (Directory.GetFiles work).Length)
        finally root.Delete(true)
    }

[<Fact>]
let failedInputKeepsVerificationOpenAndOriginalFrameSurvivesRepair () =
    task {
        let root = Directory.CreateTempSubdirectory("janus-journey-")
        let work = root.CreateSubdirectory("work").FullName
        let data = root.CreateSubdirectory("state").FullName
        let script = points.Replace("w.Close();","Check(\"rendered\",s.Bounds.Width>200 && s.Bounds.Height>200); w.Close();") + races
        let run = padCheck script 35
        let saved (thread:Janus.Ahp.Session) =
            TraceView.entries thread ShellModel.ToolTrace
            |> Array.choose (fun row ->
                match row.Frame with
                | Some(ShellModel.OpenFrame(t,u,key)) ->
                    Assert.Equal(thread.Id,t)
                    Some(u,key)
                | _ -> None)
        let drain (client: InProcessAhpClient) id =
            WalkthroughHarness.waitForDraining (TimeSpan.FromSeconds 90.) id client (fun () -> not (client.IsTurnActive id))
        try
            fixture work false
            let! id,first,key,bytes = task {
                use owner = host data (function
                    | 1 -> [call "task" "TaskCreate" ["id",box "test";"label",box "Verify"];run]
                    | 2 -> [frame "Surface" true true;call "done" "TaskUpdate" ["id",box "test";"status",box "completed"]]
                    | _ -> claim())
                use client = owner.Subscribe()
                let id = start client work
                do! drain client id
                let! thread,turn,text = observe client id true
                Assert.Contains("pad/inputs/left · 失败",text)
                Assert.Contains("pad/inputs/reset-old · 失败",text)
                Assert.Contains("外观未核实",text)
                Assert.Contains("`demo`",text)
                Assert.Contains("[文件](src/input.txt)",text)
                Assert.DoesNotContain("全部通过",text)
                Assert.Equal(0,(Inspector.latestPlan thread |> Option.get).CompletedCount)
                Assert.True(turn.Items |> List.exists (function CommandExecution(_,_,_,s) -> s.Contains("PASS rendered") | _ -> false))
                let u,key = saved thread |> Array.exactlyOne
                Assert.Equal(turn.Id,u)
                let bytes = client.ReadFrame(id,u,key) |> nonNull
                use image = SkiaSharp.SKBitmap.Decode(bytes)
                Assert.Equal(520,image.Width)
                Assert.Equal(SkiaSharp.SKColors.Red,image.GetPixel(260,275))
                return id,u,key,bytes
            }
            File.WriteAllText(Path.Combine(work,"frame.png"),"unrelated")
            let repaired = File.ReadAllText(Path.Combine(work,"Pad.cs")).Replace("Guarded = false","Guarded = true")
            do! task {
                use owner = host data (function
                    | 1 -> [call "fix" "WriteFile" ["path",box "Pad.cs";"contents",box repaired]]
                    | 2 -> [run;frame "Surface" true false]
                    | 3 -> [call "close" "TaskUpdate" ["id",box "test";"status",box "completed"]]
                    | _ -> claim())
                use client = owner.Subscribe()
                let! before,_,prior = observe client id true
                Assert.Contains("reset-old · 失败",prior)
                Assert.Contains("外观未核实",prior)
                Assert.Equal((first,key),saved before |> Array.exactlyOne)
                Assert.Equal<byte>(bytes,client.ReadFrame(id,first,key) |> nonNull)
                let mutable error = null
                Assert.True(client.TryRecoverTurn(id,first,false,&error),error)
                do! drain client id
                let! thread,turn,text = observe client id false
                Assert.Contains("当前版本通过 35 项，未解决 0 项",text)
                Assert.Equal(1,(Inspector.latestPlan thread |> Option.get).CompletedCount)
                Assert.Contains("外观未核实",text)
                Assert.Equal(2,(saved thread).Length)
                Assert.NotEqual(key,saved thread |> Array.last |> snd)
                Assert.Null(client.ReadFrame(id,turn.Id,key))
            }
            use again = host data (fun _ -> failwith "reading history must not run the model")
            use reader = again.Subscribe()
            let! thread,_,_ = observe reader id false
            Assert.Equal(2,(saved thread).Length)
            Assert.Equal<byte>(bytes,reader.ReadFrame(id,first,key) |> nonNull)
            Assert.DoesNotContain(Convert.ToBase64String bytes,File.ReadAllText(Path.Combine(data,"rollout.jsonl")))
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
                Assert.Contains("src/input.txt · 编辑后内容已变",text)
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
            Assert.Contains("编辑后内容已变",priorText)
            let mutable error = null
            Assert.True(client.TryRecoverTurn(id,prior.Id,false,&error),error)
            let! thread,turn,text = observe client id false
            Assert.Equal(2,thread.Turns.Length)
            Assert.Equal("good",File.ReadAllText path)
            Assert.Contains("当前版本通过 1 项",text)
            Assert.Contains("当前版本通过 1 项",TaskBoard.telemetryDetails thread)
            Assert.Contains("file/read",text)
            Assert.Contains("读取预期内容 → file/read/literal · 关联断言通过",text)
            Assert.Contains("src/input.txt · 与末次编辑一致",text)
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
        let verify (thread: Janus.Ahp.Session,turn: Turn,text:string) =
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

[<Theory>]
[<InlineData(true)>]
[<InlineData(false)>]
let measuredProjectSurvivesRevisionOrRepairAcrossHostRestart revision =
    task {
        let root=Directory.CreateTempSubdirectory("janus-verified-")
        let work=root.CreateSubdirectory("project").FullName
        let data=root.CreateSubdirectory("state").FullName
        let project="Metric.csproj"
        let dll="bin/Debug/net11.0/Metric.dll"
        let before="""
using System;
using System.IO;
var spec=File.ReadAllText("spec").Trim().Split(' ');
var measure=int.Parse(File.ReadAllText("input"))+1;
Console.WriteLine("PASS read");
Console.WriteLine((measure==int.Parse(spec[1])?"PASS ":"FAIL ")+spec[0]);
if(spec.Length>2) Console.WriteLine("summary");
"""
        let build = call "build" "RunProcess"
                        ["executable",box "dotnet"; "arguments",box [|"build";project;"--nologo"|]
                         "build",box true; "checkId",box "compile"; "scope",box "core"; "artifact",box dll
                         "checkPaths",box [|"Program.cs"|]]
        let run narrow =
            let dependencies=[| "Program.cs";dll;project;"spec";"input" |]
            let roles=[| "product";"product";"config";"test";"fixture" |]
            let length=if narrow then 4 else 5
            call (if narrow then "reduced" else "test") "RunProcess"
                ["executable",box "dotnet"; "arguments",box [|dll|]; "checkId",box "sample";"scope",box "batch"
                 "expectedChecks",box 2; "checkPaths",box (Array.take length dependencies)
                 "checkRoles",box (Array.take length roles)]
        let spec id value = call id "WriteFile" ["path",box "spec"; "contents",box value]
        let externalWrite =
            call "external" "RunScript"
                ["shell",box (if OperatingSystem.IsWindows() then "powershell" else "sh")
                 "script",box (if OperatingSystem.IsWindows() then "Set-Content spec 'changed 8 ' -NoNewline" else "printf 'changed 8 ' > spec")]
        let mutable last=""
        let record results=last <- results |> List.tryLast |> Option.defaultValue ""
        let mutable diagnostic=""
        let mutable reduced=""
        let first = function
            | 1 -> [spec "seed" (if revision then "old 9 extra" else "old 9");build;run false]
            | 2 when revision -> diagnostic<-last; [spec "replace" "changed 8";run true]
            | 3 when revision -> reduced<-last;[externalWrite]
            | _ -> claim()
        let owned script = new JanusHost(data,new CodingLiteTurnEngine(new Model(script,record)))
        try
            File.WriteAllText(Path.Combine(work,project),"""<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net11.0</TargetFramework><OutputType>Exe</OutputType></PropertyGroup></Project>""")
            File.WriteAllText(Path.Combine(work,"Program.cs"),before)
            File.WriteAllText(Path.Combine(work,"input"),"7")
            let! id,oldText = task {
                use owner=owned first
                use client=owner.Subscribe()
                let id=start client work
                let! thread,turn,text=observe client id true
                Assert.Contains("sample/batch/old",text)
                Assert.DoesNotContain("全部通过",text)
                let checks=turn.Items |> List.choose (function ToolCall(_,"janus.checks","Verification",_,_,output) -> Some output | _ -> None)
                Assert.Contains("构建退出 0",checks.Head)
                Assert.Contains("old",checks[1])
                if revision then
                    Assert.Contains("extra-output",diagnostic)
                    Assert.Contains("stderr",diagnostic)
                    use report=System.Text.Json.JsonDocument.Parse(reduced)
                    Assert.Contains("缺失依赖 input",report.RootElement.GetProperty("verification").GetString())
                    Assert.Contains("清单预期 2 项，stdout 实际 3 行，有效 2 项",checks[1])
                    Assert.Contains(turn.Items,function ToolCall(_,"janus.checks","InputDrift",_,_,_) -> true | _ -> false)
                    let disk=Inspector.finalReview thread |> Option.get
                    Assert.Contains("spec · 编辑后内容已变",disk)
                    Assert.Contains(disk,text)
                    Assert.Equal("changed 8 ",File.ReadAllText(Path.Combine(work,"spec")))
                return id,text
            }
            let mutable retest=""
            let again = function
                | 1 when revision -> [run false]
                | 1 -> [call "fix" "WriteFile" ["path",box "Program.cs";"contents",box (before.Replace("+1;","+2;"))];build;run false]
                | 2 when revision ->
                    retest<-last
                    let reference prefix = System.Text.RegularExpressions.Regex.Match(last,prefix+"([a-f0-9]{32})").Groups[1].Value
                    [call "link" "ConfirmCheckRevision"
                        ["checkId",box "sample";"scope",box "batch";"failure",box (reference "old@")
                         "oldCase",box "old";"retest",box (reference "retest=");"newCase",box "changed"
                         "reason",box "Adjusted expected offset using the independent sample."]]
                | _ -> claim()
            do! task {
                use owner=owned again
                use client=owner.Subscribe()
                let! _,prior,priorText=observe client id true
                Assert.Equal(oldText,priorText)
                let mutable error=null
                Assert.True(client.TryRecoverTurn(id,prior.Id,false,&error),error)
                let! thread,turn,text=observe client id false
                Assert.Contains("未解决 0 项",text)
                Assert.Contains("未解决 0 项",TaskBoard.telemetryDetails thread)
                if revision then
                    Assert.Contains("ConfirmCheckRevision",retest)
                    Assert.Contains("仅测试修订",text)
                    Assert.Contains("非产品修复证明",text)
                    Assert.Single(turn.Items |> List.filter (function ToolCall(_,"janus.checks","Revision",_,CommandStatus.Completed,_) -> true | _ -> false)) |> ignore
                else
                    Assert.Contains("仅声明的实现输入变化",text)
                    Assert.Contains("当前版本通过 3 项",text)
            }
            use reopened=host data (fun _ -> claim())
            use client=reopened.Subscribe()
            let! thread,_,text=observe client id false
            Assert.Equal(2,thread.Turns.Length)
            Assert.Contains("未解决 0 项",text)
        finally root.Delete(true)
    }

[<Fact>]
let controlledDeliveryRequiresRealEventsSettledEffectsAndGeometry () =
    task {
        let root=Directory.CreateTempSubdirectory("janus-checkpoint-")
        let work=root.CreateSubdirectory("project").FullName
        let data=root.CreateSubdirectory("data").FullName
        let code="""
using Avalonia;
using Avalonia.Controls;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
public class SurfaceApp : Application {
    public override void Initialize() => Styles.Add(new FluentTheme());
}
public class Desk : Window {
    bool repaired=false;
    public int Units { get; private set; }
    public int Sum { get; private set; }
    public int Epoch { get; private set; }
    public int Rows { get; private set; }
    public void Direct()=>Units=3;
    public Desk() {
        Width=320; Height=210;
        var source=new Button { Name="Pick",Content="Pick",Width=120,Height=42 };
        var compute=new Button { Name="Compute",Content="Apply",Width=120,Height=42 };
        var expand=new Button { Name="Expand",Content="Grow",Width=120,Height=42 };
        var panel=new StackPanel { Children={source,compute,expand} };
        Content=panel;
        if(repaired) source.Click+=(_,_)=>Direct();
        compute.Click+=(_,_)=>Dispatcher.UIThread.Post(()=>{Sum=12; if(repaired) Epoch++;});
        expand.Click+=(_,_)=>{Rows++; panel.Children.Insert(0,new Border {Height=repaired?20:120});};
    }
}
"""
        let common = ["project",box "Desk.csproj";"framework",box "net11.0";"avaloniaVersion",box "12.1.6";"checkPaths",box [|"Desk.cs"|]]
        let classes=["appType",box "SurfaceApp";"windowType",box "Desk"]
        let declare=call "requirement" "DeclareBehavior"
                        ["id",box "compute";"kind",box "interaction";"behavior",box "Complete asynchronously"
                         "checkId",box "inputs";"scope",box "panel";"caseName",box "sum";"evidence",box "settled"
                         "target",box "Compute";"observe",box "Sum"]
        let legacy=call "weak" "RunAvaloniaCheck" (common @
                        ["body",box """Boot<SurfaceApp>(); var w=new Desk();w.Show();w.Direct();Check("internal",w.Units==3);w.Close();"""
                         "checkId",box "methods";"scope",box "panel";"expectedChecks",box 1])
        let actions=[| box {| Case="pick";Target="Pick";Observe="Units";Expected="3" |}
                       box {| Case="sum";Target="Compute";Observe="Sum";Expected="12";Signal="Epoch";Until="1";TimeoutMs=300 |} |]
        let controlled=call "actual" "RunAvaloniaCheck" (common @ classes @
                          ["body",box "";"checkId",box "inputs";"scope",box "panel";"expectedChecks",box 2;"actions",box actions])
        let capture=call "frame" "CaptureAvalonia" (common @ classes @
                       ["target",box "$window";"visualCheck",box "layout";"scope",box "panel";"purpose",box "check dynamic growth"
                        "stateId",box "expanded";"width",box 320;"height",box 210;"visible",box [|"Expand"|]
                        "actions",box [| {| Case="grow";Target="Expand";Observe="Rows";Expected="1" |} |]])
        let drain id client =
            WalkthroughHarness.waitForDraining (TimeSpan.FromSeconds 90.) id client (fun () -> not (client.IsTurnActive id))
        try
            File.WriteAllText(Path.Combine(work,"Desk.csproj"),"""<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup><ItemGroup><PackageReference Include="Avalonia.Themes.Fluent" Version="12.1.6" /></ItemGroup></Project>""")
            File.WriteAllText(Path.Combine(work,"Desk.cs"),code)
            let! id,prior=task {
                use owner=host data (function
                    | 1 -> [call "task" "TaskCreate" ["id",box "update";"label",box "Review"];declare;legacy]
                    | 2 -> [controlled;capture;call "done" "TaskUpdate" ["id",box "update";"status",box "completed"]]
                    | _ -> claim())
                use client=owner.Subscribe()
                let id=start client work
                do! drain id client
                let! thread,turn,text=observe client id true
                Assert.Equal(1,(Inspector.latestPlan thread |> Option.get).CompletedCount)
                Assert.Contains("methods/panel（1 项）：internal",text)
                Assert.Contains("inputs/panel/pick · 失败",text)
                Assert.Contains("inputs/panel/sum · 未核实",text)
                Assert.Contains("Expand:底部越界",text)
                Assert.Contains("未解决 3 项",text)
                Assert.DoesNotContain("全部通过",text)
                Assert.DoesNotContain("业务效果通过",text)
                return id,turn.Id
            }
            use owner=host data (function
                | 1 -> [call "fix" "WriteFile" ["path",box "Desk.cs";"contents",box (code.Replace("repaired=false","repaired=true"))]]
                | 2 -> [legacy;controlled;capture]
                | _ -> claim())
            use client=owner.Subscribe()
            let mutable error=null
            Assert.True(client.TryRecoverTurn(id,prior,false,&error),error)
            do! drain id client
            let! _,turn,text=observe client id false
            Assert.Contains("当前版本通过 4 项，未解决 0 项",text)
            Assert.Contains("回调后业务效果通过",text)
            Assert.Contains("Expand:几何符合",text)
            Assert.Contains("启动：未关联行为",text)
            Assert.Contains("外观未核实",text)
            Assert.DoesNotContain(turn.Items,function ToolCall(_,"janus.checks","Verification",args,_,_) -> args.Contains("\"Native\":{") | _ -> false)
        finally root.Delete(true)
    }

[<Fact>]
let templateAndScriptBuildOnlyVerifyTheRealDiskBytes () =
    task {
        let root=Directory.CreateTempSubdirectory("janus-on-disk-")
        let work=root.CreateSubdirectory("work").FullName
        let data=root.CreateSubdirectory("state").FullName
        let script id powershell sh =
            let windows=OperatingSystem.IsWindows()
            call id "RunScript" ["shell",box (if windows then "powershell" else "sh");"script",box (if windows then powershell else sh)]
        let project="""<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup></Project>"""
        let seed=script "template" $"Set-Content Blank.csproj '{project}'\nSet-Content Main.cs 'public class Code {{}}'\nSet-Content extra 'template'"
                                  $"echo '{project}' > Blank.csproj\necho 'public class Code {{}}' > Main.cs\necho template > extra"
        let fix=script "generate" "Set-Content Main.cs 'public class Fixed {}' -NoNewline\nSet-Content generated 'result'\nRemove-Item -LiteralPath extra"
                               "printf 'public class Fixed {}' > Main.cs\necho result > generated\nrm extra"
        let build id=call id "RunProcess"
                        ["executable",box "dotnet"; "arguments",box [|"build";"Blank.csproj";"--nologo"|]
                         "build",box true; "checkId",box "compile"; "scope",box "core"; "checkPaths",box [|"Main.cs"|]]
        try
            use owner=host data (function
                | 1 -> [seed]
                | 2 -> [call "record" "WriteFile" ["path",box "Main.cs";"contents",box "public ???"]
                        call "temporary" "WriteFile" ["path",box "extra";"contents",box "changed"];build "fail"]
                | 3 -> [fix;build "pass"]
                | _ -> [TextContent("[Library](Main.cs)")])
            use client=owner.Subscribe()
            let id=start client work
            let! thread,turn,text=observe client id false
            let reports=turn.Items |> List.choose (function ToolCall(_,"janus.checks","Verification",_,status,_) -> Some status | _ -> None)
            Assert.Equal<CommandStatus list>([CommandStatus.Failed;CommandStatus.Completed],reports)
            let audit=Inspector.finalReview thread |> Option.get
            Assert.Contains(audit,text)
            Assert.Contains("Main.cs · 编辑后内容已变",audit)
            Assert.Contains("extra · 已删除",audit)
            Assert.Contains("generated · 仅磁盘发现",audit)
            Assert.Contains("当前版本通过 1 项，未解决 0 项",text)
            let files=Inspector.files client.Snapshot id
            Assert.Equal(2,files.Length)
            Assert.Contains(files,fun f -> f.Patch.Contains("+public ???"))
            let actual=File.ReadAllBytes(Path.Combine(work,"Main.cs"))
            let fingerprint=Convert.ToHexString(Security.Cryptography.SHA256.HashData(actual))
            let metadata=turn.Items |> List.choose (function ToolCall(_,"janus.checks","Workspace",args,_,_) -> Some args | _ -> None) |> List.exactlyOne
            Assert.Contains(fingerprint,metadata)
            Assert.DoesNotContain("public class Fixed",metadata)
        finally root.Delete(true)
    }
