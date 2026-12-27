using System.Diagnostics;
using Xunit.Abstractions;

namespace Janus.Runtime.Tests;

public sealed class NativeStartupTests(ITestOutputHelper log)
{
    [Fact]
    public async Task OwnedWindowsOnlyReceiveBoundedQueriesAndClose()
    {
        var folder=Directory.CreateTempSubdirectory("janus-native-");
        try
        {
            var starts=new List<int>();
            using var tools=new WorkspaceTools(new("t","u",folder.FullName,"probe",new CodingLiteMode(),
                ApprovalPolicy:ApprovalPolicyKind.Bypass),new ApprovalGate(),_=>Task.CompletedTask,default)
                { StartProcess=start=> { var p=Process.Start(start)!;starts.Add(p.Id);return p; } };
            if (!WindowsProbe.Available)
            {
                Assert.Contains("桌面不可用",await tools.VerifyNativeWindowAsync("unknown","native","view"));
                Assert.Empty(starts);
                log.WriteLine("No interactive Windows desktop; verified limitation only.");
                return;
            }
            File.WriteAllText(Path.Combine(folder.FullName,"Probe.csproj"),"""
                <Project Sdk="Microsoft.NET.Sdk"><PropertyGroup>
                <TargetFramework>net11.0-windows</TargetFramework><OutputType>WinExe</OutputType>
                <UseWindowsForms>true</UseWindowsForms></PropertyGroup></Project>
                """);
            File.WriteAllText(Path.Combine(folder.FullName,"Probe.cs"),"""
                using System;
                using System.Threading;
                using System.Windows.Forms;
                class Target : Form {
                    bool hung;
                    protected override void WndProc(ref Message message) {
                        if(hung && message.Msg==0) Thread.Sleep(30000);
                        base.WndProc(ref message);
                    }
                    protected override bool ShowWithoutActivation => true;
                    [STAThread] static void Main(string[] args) {
                        var mode=args[0];
                        if(mode=="early") return;
                        if(mode=="absent") { Thread.Sleep(30000); return; }
                        if(mode=="delay") Thread.Sleep(250);
                        using var f=new Target { Text="Local fixture",ShowInTaskbar=false,StartPosition=FormStartPosition.Manual,
                            Left=-10000,Top=-10000 };
                        if(mode=="refuse") f.FormClosing+=(_,e)=>e.Cancel=true;
                        f.hung=mode=="hung";
                        Application.Run(f);
                    }
                }
                """);
            var raw=await tools.RunProcessAsync("dotnet",["build","Probe.csproj","--nologo"],build:true,
                checkId:"compile",scope:"debug",artifact:"bin/Debug/net11.0-windows/Probe.dll",checkPaths:["Probe.cs"]);
            var run=tools.Checks.Build();
            Assert.True(run?.Build?.Output!=null,raw);
            foreach (var mode in new[]{"normal","delay","early","absent","refuse","hung"})
            {
                var json=await tools.VerifyNativeWindowAsync(run.Run!,"native",mode,[mode],3000);
                using var doc=System.Text.Json.JsonDocument.Parse(json);
                var result=doc.RootElement.GetProperty("verification").GetString()!;
                log.WriteLine(mode+" "+result);
                var normal=mode is "normal" or "delay";
                Assert.Equal(normal,result.Contains("正常退出=True"));
                Assert.Equal(mode is "refuse" or "hung" or "absent",result.Contains("强制清理=True"));
                if (normal || mode=="refuse") Assert.Contains("查询响应=True",result);
                if (mode=="hung") Assert.Contains("自有窗口=True · 响应就绪=False",result);
                if (mode=="early" || mode=="absent") Assert.Contains("自有窗口=False",result);
                Assert.True(SpinWait.SpinUntil(()=>Exited(starts[^1]),2000),mode);
            }
            Assert.Equal(7,starts.Count);
            Assert.Equal(3,tools.Checks.CurrentPasses);
        }
        finally { folder.Delete(true); }

        static bool Exited(int id)
        {
            try { using var child=Process.GetProcessById(id); return child.HasExited; }
            catch (ArgumentException) { return true; }
        }
    }

    private sealed class ReusedHandle : IWindowProbe
    {
        private int reads;
        public nint Find(int pid)=>42;
        public bool Owned(nint handle,int pid)=>++reads<=2;
        public bool Responds(nint handle)=>true;
        public bool Query(nint handle)=>throw new InvalidOperationException("no longer ours");
        public bool Close(nint handle)=>throw new InvalidOperationException("no longer ours");
    }

    [Fact]
    public async Task OwnershipIsRecheckedBeforeEachMessage()
    {
        using var process=Process.GetCurrentProcess();
        var probe=new NativeProbe(new("b","s",0,["build"],[],true){Run="owned"},new ReusedHandle());
        await probe.ObserveAsync(process,default);
        Assert.True(probe.Result.Ready);
        Assert.False(probe.Result.Answered);
        Assert.False(probe.Result.CloseRequested);
        Assert.False(probe.Result.Passed);
    }

    private sealed class WindowAdapter(int owner,CancellationTokenSource? cancel=null) : IWindowProbe
    {
        public int Queries,Closes;
        public nint Find(int pid)=>123;
        public bool Owned(nint handle,int pid)=>pid==owner && handle==123;
        public bool Responds(nint handle) { cancel?.Cancel();return true; }
        public bool Query(nint handle) { Queries++;return true; }
        public bool Close(nint handle) { Closes++;return true; }
    }

    [Fact]
    public async Task ConcurrentAdaptersIgnoreOtherInstancesAndRespectCancellation()
    {
        using var child=Process.GetCurrentProcess(); // All messages go to the adapter only.
        var build=new CheckResult("compile","app",0,["build"],[],true){Run=Guid.NewGuid().ToString("N")};
        using var stop=new CancellationTokenSource();
        var cancelled=new WindowAdapter(child.Id,stop);
        var rejected=new NativeProbe(build,cancelled);
        var ready=new WindowAdapter(child.Id);
        var allowed=new NativeProbe(build,ready);
        await Task.WhenAll(allowed.ObserveAsync(child,default),Assert.ThrowsAnyAsync<OperationCanceledException>(
            ()=>rejected.ObserveAsync(child,stop.Token)));
        allowed.Finish(false,true);
        Assert.True(allowed.Result.Passed);
        Assert.Equal((1,1),(ready.Queries,ready.Closes));
        Assert.Equal((0,0),(cancelled.Queries,cancelled.Closes));
        Assert.False(rejected.Result.Passed);
        var foreign=new WindowAdapter(-1);
        var notOurs=new NativeProbe(build,foreign);
        using var budget=new CancellationTokenSource(120);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>notOurs.ObserveAsync(child,budget.Token));
        Assert.False(notOurs.Result.Window);
        Assert.Equal((0,0),(foreign.Queries,foreign.Closes));
    }

    [Fact]
    public async Task DeclinesAndOutputReplacementDuringApprovalCannotStartTheArtifact()
    {
        var folder=Directory.CreateTempSubdirectory("janus-approval-");
        try
        {
            const string artifact="bin/Debug/net11.0/Tool.dll";
            var gate=new ApprovalGate();
            int prompt=0,launched=0;
            var events=new List<RuntimeEvent>();
            using var tools=new WorkspaceTools(new("t","u",folder.FullName,"verify",new CodingLiteMode()),gate,e=>{
                events.Add(e);
                if (e is ApprovalRequestedEvent a)
                {
                    if (++prompt==4) File.WriteAllText(Path.Combine(folder.FullName,artifact),"external");
                    Assert.True(gate.TryResolve(a.ApprovalId,prompt is 2 or 4));
                }
                return Task.CompletedTask;
            },default){ PlatformWindows=new WindowAdapter(-1),
                StartProcess=start=>{Assert.Equal(1,++launched);return Process.Start(start);} };
            File.WriteAllText(Path.Combine(folder.FullName,"Tool.csproj"),
                """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup></Project>""");
            File.WriteAllText(Path.Combine(folder.FullName,"Main.cs"),"public class Tool {}");
            Task<string> Build()=>tools.RunProcessAsync("dotnet",["build","Tool.csproj"],build:true,
                checkId:"compile",scope:"debug",artifact:artifact,checkPaths:["Main.cs"]);
            await Build();
            Assert.Null(tools.Checks.Build());
            Assert.Equal(0,launched);
            await Build();
            var run=tools.Checks.Build()!;
            Assert.NotNull(run?.Build?.Output);
            await tools.VerifyNativeWindowAsync(run.Run!,"entry","native");
            var response=await tools.VerifyNativeWindowAsync(run.Run!,"entry","native");
            Assert.Contains("Build changed during approval",response);
            Assert.Equal(4,prompt);
            Assert.Equal(1,launched);
            Assert.Equal(2,events.OfType<CommandExecutionEvent>().Count(e=>e.Status==CommandExecutionStatus.Declined));
            Assert.DoesNotContain(events.OfType<ToolCallEvent>(),e=>e.Name=="Verification" &&
                CheckResult.Read(e.Arguments)?.Native?.Started==true);
            await tools.RecheckAsync();
            Assert.Null(tools.Checks.Build());
        }
        finally { folder.Delete(true); }
    }
}
