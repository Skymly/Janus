using System.Text.Json;

namespace Janus.Runtime.Tests;

public sealed class ControlledDesktopTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("janus-controls-");
    public void Dispose()=>_root.Delete(true);
    private WorkspaceTools Fixture(string fault,string button="Execute")
    {
        File.WriteAllText(Path.Combine(_root.FullName,"Screen.csproj"),"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup>
              <ItemGroup><PackageReference Include="Avalonia.Themes.Fluent" Version="12.1.6" /></ItemGroup>
            </Project>
            """);
        File.WriteAllText(Path.Combine(_root.FullName,"Screen.cs"),$$"""
            using Avalonia;
            using Avalonia.Controls;
            using Avalonia.Themes.Fluent;
            using Avalonia.Threading;
            public class Sample : Application {
                public override void Initialize() => Styles.Add(new FluentTheme());
            }
            public class Screen : Window {
                public int Result {get; private set;}
                public int Done {get; private set;}
                public bool Mode {get; private set;}
                public void Direct()=>Result=17;
                public Screen() {
                    Width=340; Height=240;
                    var choice=new CheckBox { Name="Strategy",Content="Mode",Width=160,Height=50 };
                    choice.IsCheckedChanged+=(_,_)=>Mode=choice.IsChecked==true;
                    var action=new Button { Name="{{button}}",Content="Run",Width=180,Height=60 };
                    var panel=new StackPanel { Children={choice,action} };
                    if ("{{fault}}"=="scroll") {
                        panel.Children.Insert(0,new Border { Height=300 });
                        panel.Children.Add(new Border { Name="Options",IsVisible=false });
                        Content=new ScrollViewer { Content=panel };
                    }
                    else Content=panel;
                    if ("{{fault}}"=="ambiguous") panel.Children.Add(new Button { Name=action.Name });
                    if ("{{fault}}"!="disconnect") action.Click+=(_,_)=>Dispatcher.UIThread.Post(()=>{
                        Result=Mode && "{{fault}}"!="fixed" ? 29 : 17;
                        if ("{{fault}}"!="noSignal") Done++;
                        if ("{{fault}}"=="grow") panel.Children.Insert(0,new Border { Height=150 });
                    });
                }
            }
            """);
        return new(new("t","u",_root.FullName,"action",new CodingLiteMode(),ApprovalPolicy:ApprovalPolicyKind.Bypass),
            new ApprovalGate(),e=>Task.CompletedTask,default);
    }

    [Theory]
    [InlineData("disconnect","Execute",1)]
    [InlineData("fixed","Convert",2)]
    [InlineData("noSignal","Convert",1)]
    [InlineData("normal","Execute",3)]
    public async Task RealActionsRequireEffectAndCompletion(string fault,string target,int passes)
    {
        using var tools=Fixture(fault,target);
        var row=new Acceptance("action","interaction","run both","suite","view",null,null,["first","again"],"settled",target,"Result");
        Assert.True(tools.Checks.Declare(row));
        Assert.False(tools.Checks.Declare(row with { Evidence=null,Target=null,Observe=null,CaseNames=["first"] }));
        if (fault=="disconnect")
        {
            var weak=await tools.RunAvaloniaCheckAsync("Screen.csproj","net11.0","12.1.6",
                """Boot<Sample>();var s=new Screen();s.Show();s.Direct();Check("first",s.Result==17);Check("again",true);s.Close();""",
                "suite","view",2,["Screen.cs"]);
            Assert.Equal(2,tools.Checks.CurrentPasses);
            Assert.True(tools.Checks.MissingLinks,weak);
            Assert.NotNull(tools.Checks.TakeVerificationReminder());
            Assert.Null(tools.Checks.TakeVerificationReminder());
        }
        var report=await tools.RunAvaloniaCheckAsync("Screen.csproj","net11.0","12.1.6","","suite","view",3,["Screen.cs"],
            appType:"Sample",windowType:"Screen",actions:[
                new("first",target,"Result","17",Signal:"Done",Until:"1",TimeoutMs:250),
                new("mode","Strategy","Mode","True",Key:"Space"),
                new("again",target,"Result","29",Signal:"Done",Until:"2",TimeoutMs:250)]);
        Assert.True(tools.Checks.CurrentPasses==passes,JsonSerializer.Deserialize<JsonElement>(report).GetProperty("stderr").GetString());
        Assert.Equal(fault!="normal",tools.Checks.NeedsReview);
        Assert.Contains(fault switch { "normal"=>"回调后业务效果通过","fixed"=>"失败",_=>"未核实" },tools.Checks.Coverage);
    }

    [Fact]
    public void SameCaseObservingTwoPropertiesRetainsBothVerdictsAndCountsActions()
    {
        var ledger = new VerificationLedger();
        CheckResult Measure(string observe, string status, string? key = null)
        {
            var declaration = new CheckDeclaration(null, "ui", "interaction", 1, null, Desktop: true,
                Actions: [new("selected", "Difficulty", observe, "hard", Key: key, Signal: "Updated", Until: "true")]);
            return CheckResult.Read(JsonSerializer.Serialize(declaration.Evaluate(observe, 0, status + " selected", true)))!;
        }
        foreach (var observe in new[] { "StatusText", "RedText" })
        {
            Assert.True(ledger.Declare(new(observe, "interaction", observe, "ui", "interaction", "selected", null,
                Evidence: "settled", Target: "Difficulty", Observe: observe)));
            if (observe == "RedText")
            {
                Assert.Contains("Difficulty → StatusText",ledger.Review().Action);
                Assert.Contains("observe=RedText",ledger.Review().Action);
                Assert.DoesNotContain("更新 DeclareBehavior",ledger.Review().Action);
            }
            ledger.Record(Measure(observe, "PASS", observe == "RedText" ? "ArrowDown" : null));
        }
        Assert.False(ledger.MissingLinks, ledger.Coverage);
        Assert.Equal(2, ledger.CurrentPasses);
        Assert.Contains("指针 1、回调后状态 2", ledger.FinalSummary);
        ledger.Record(Measure("StatusText", "FAIL"));
        ledger.Record(Measure("RedText", "PASS", "ArrowDown"));
        Assert.Equal(1, ledger.CurrentPasses);
        Assert.Contains("StatusText → ui/interaction/selected · 失败", ledger.Coverage);
        Assert.Contains("RedText 回调后业务效果通过", ledger.Coverage);
        Assert.True(ledger.NeedsReview);
    }

    [Fact]
    public void LegacyControlledFailureCanOnlyBeReboundByTheOriginalProbe()
    {
        var ledger = new VerificationLedger();
        var stamp = new InputStamp(new('A',64), new('B',64), new('C',64), new('D',64));
        var legacy = new CheckResult("ui","options",0,[],["selected"],true,
            Stamp:stamp, Probe:CheckResult.ProbeId("status",null)) { Actions=[], Observed=["selected"] };
        ledger.Record(legacy, replay:true);
        ledger.Edited("Screen.cs");
        CheckResult Pass(string property) => legacy with
        {
            Passed=["selected"], Failed=[], Version=1, Probe=CheckResult.ProbeId(property,null),
            Stamp=stamp with { Content=new('E',64) },
            Actions=[new("selected","Choice","click",property,null)]
        };
        ledger.Record(Pass("other"));
        Assert.True(ledger.NeedsReview);
        ledger.Record(Pass("status"));
        Assert.False(ledger.NeedsReview, ledger.FinalSummary);
        Assert.Equal(2, ledger.CurrentPasses);
    }

    [Fact]
    public async Task CloseAndPumpRevealsLateUpdates()
    {
        using var tools=Fixture("normal");
        var output=await tools.RunAvaloniaCheckAsync("Screen.csproj","net11.0","12.1.6","""
            Boot<Sample>(); var s=new Screen(); s.Show(); s.Close();
            Progress("stable","closed",i=>"closed "+s.Result,1,2,3);
            Progress("late","closed",i=>{
                if(i==1) Dispatcher.UIThread.Post(()=>s.Direct());
                return "closed "+s.Result;
            },1,2,3);
            Progress("cycle","done",i=>"running "+Math.Min(5,i),1,2,50);
            ""","lifecycle","window",3,["Screen.cs"]);
        Assert.Equal(1,tools.Checks.CurrentPasses);
        Assert.Contains("late · 失败",tools.Checks.Summary);
        Assert.Contains("cycle · 失败",tools.Checks.Summary);
        Assert.Contains("first deviation=7",output);
    }

    [Fact]
    public async Task CaptureSeparatesInitialGrowthAndMinimumFromIndependentVision()
    {
        using var tools=Fixture("grow");
        Task<string> Grab(string state,int height,bool click) => tools.CaptureAvaloniaAsync(
            "Screen.csproj","net11.0","12.1.6","Sample","Screen","$window","panel","view","check layout",["Screen.cs"],
            stateId:state,width:340,height:height,visible:["Execute"],
            actions:click ? [new("run","Execute","Result","17",Signal:"Done",Until:"1")] : null);
        var initial=await Grab("initial",240,false);
        var grown=await Grab("grown",240,true);
        var minimum=await Grab("minimum",85,false);
        Assert.Contains("几何符合",initial);
        Assert.Contains("设置 → 模型",initial);
        Assert.Contains("Execute:底部",grown);
        Assert.Contains("Execute:底部",minimum);
        Assert.Contains("view.grown",tools.Checks.FinalSummary);
        Assert.Contains("view.minimum",tools.Checks.FinalSummary);
        Assert.Equal(1,tools.Checks.CurrentPasses);
        Assert.Equal(3,tools.FrameSummaries.Count());
        Assert.All(tools.FrameSummaries,frame=>Assert.Contains("外观未核实",frame));
        Assert.Contains("Invalid command",await Grab("bad",0,false));
    }

    [Fact]
    public async Task UndeclaredClippedControlRequiresRepairAndRecaptureAtTheSameSize()
    {
        using var tools = Fixture("normal");
        Task<string> Capture(int height) => tools.CaptureAvaloniaAsync("Screen.csproj", "net11.0", "12.1.6", "Sample",
            "Screen", "$window", "panel", "view", "layout", ["Screen.cs"], stateId: "minimum", width: 340, height: height);
        await Capture(85);
        Assert.True(tools.Checks.NeedsDeliveryReview, tools.Checks.FinalSummary);
        var reminder = tools.Checks.TakeVerificationReminder();
        Assert.Contains("Execute", reminder);
        Assert.Contains("CaptureAvalonia", reminder);
        Assert.Null(tools.Checks.TakeVerificationReminder());
        await Capture(240);
        Assert.True(tools.Checks.NeedsDeliveryReview);
        var file = Path.Combine(_root.FullName, "Screen.cs");
        await tools.WriteFileAsync("Screen.cs", File.ReadAllText(file).Replace("Height=60", "Height=25"));
        await Capture(85);
        Assert.False(tools.Checks.NeedsDeliveryReview, tools.Checks.FinalSummary);
    }

    [Fact]
    public async Task ScrollAndCollapsedDescendantsRequireReviewWithoutInventingClipping()
    {
        using var tools=Fixture("scroll");
        var result=await tools.CaptureAvaloniaAsync("Screen.csproj","net11.0","12.1.6","Sample","Screen",
            "$window","list","narrow","scrolling",["Screen.cs"],stateId:"minimum",width:340,height:160,visible:["Execute","Options"]);
        Assert.Contains("Execute:滚动区域待核对",result);
        Assert.Contains("Options:不可见",result);
        Assert.DoesNotContain(" · 失败 v",tools.Checks.Summary);
        Assert.True(tools.Checks.NeedsReview);
        Assert.Equal(0,tools.Checks.CurrentPasses);
    }

    [Fact]
    public async Task ConflictingModesAndIncompleteCheckpointsIdentifyTheFieldWithoutRunningTheProject()
    {
        using var tools=Fixture("normal");
        var result=await tools.RunAvaloniaCheckAsync("Screen.csproj","net11.0","12.1.6","private-body","ui","input",1,
            ["Screen.cs"],appType:"Sample",windowType:"Screen",actions:[new("first","Execute","Result","17")]);
        Assert.Contains("omit body",result);
        Assert.DoesNotContain("private-body",result);
        Assert.True(result.Length<512);
        var invalid=await tools.RunAvaloniaCheckAsync("Screen.csproj","net11.0","12.1.6","","ui","input",1,
            ["Screen.cs"],appType:"Sample",windowType:"Screen",actions:[new("one","Execute","Result","17",Signal:"Done")]);
        Assert.Contains("actions[0].until",invalid);
        var frame=await tools.CaptureAvaloniaAsync("Screen.csproj","net11.0","12.1.6","Sample","Screen","$window","first",
            "window","layout",["Screen.cs"],width:320,height:240);
        Assert.Contains("stateId: required",frame);
        Assert.False(tools.Checks.HasCases);
        Assert.False(tools.HasProcess);
    }

    [Fact]
    public async Task MissingOrAmbiguousControlsProduceNoEffectReceipt()
    {
        using var tools=Fixture("ambiguous");
        await tools.RunAvaloniaCheckAsync("Screen.csproj","net11.0","12.1.6","","suite","window",2,["Screen.cs"],
            appType:"Sample",windowType:"Screen",actions:[new("one","Execute","Result","17"),new("two","Missing","Result","17")]);
        Assert.Contains("window/one · 失败",tools.Checks.Summary);
        Assert.Contains("window/two · 失败",tools.Checks.Summary);
        Assert.Equal(0,tools.Checks.CurrentPasses);
    }
}
