using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Janus.Runtime;

internal interface IWindowProbe
{
    nint Find(int pid);
    bool Owned(nint handle,int pid);
    bool Responds(nint handle);
    bool Query(nint handle);
    bool Close(nint handle);
}

internal sealed class WindowsProbe : IWindowProbe
{
    internal static bool Available=>OperatingSystem.IsWindows() && Environment.UserInteractive && GetDesktopWindow()!=0;
    private delegate bool Visitor(nint handle,nint data);
    [DllImport("user32.dll")] private static extern nint GetDesktopWindow();
    [DllImport("user32.dll")] private static extern bool EnumWindows(Visitor visitor,nint data);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd,out uint pid);
    [DllImport("user32.dll")] private static extern nint SendMessageTimeoutW(nint hwnd,uint message,nint w,nint l,uint flags,uint timeout,out nint result);
    [DllImport("user32.dll")] private static extern bool PostMessageW(nint hwnd,uint message,nint w,nint l);
    public nint Find(int pid)
    {
        nint result=0;
        EnumWindows((hwnd,_)=>{
            if (!Owned(hwnd,pid)) return true;
            result=hwnd;
            return false;
        },0);
        return result;
    }
    public bool Owned(nint hwnd,int pid) => GetWindowThreadProcessId(hwnd,out var owner)!=0 && owner==pid && IsWindowVisible(hwnd);
    public bool Responds(nint hwnd)=>SendMessageTimeoutW(hwnd,0,0,0,2,150,out _)!=0;
    // A synchronous WM_GETTEXTLENGTH is a minimal request/response. No title
    // is read or retained. It is not an application-specific action.
    public bool Query(nint hwnd)=>SendMessageTimeoutW(hwnd,0x000E,0,0,2,150,out _)!=0;
    public bool Close(nint hwnd)=>PostMessageW(hwnd,0x0010,0,0);
}

internal sealed record NativeEvidence(string BuildRun,bool Started=false,bool Window=false,bool Ready=false,
    bool Answered=false,bool CloseRequested=false,bool Exited=false,bool Forced=false)
{
    internal bool Passed=>Started && Window && Ready && Answered && CloseRequested && Exited && !Forced;
    internal string Summary=>$"原生入口 · 进程启动={Started} · 自有窗口={Window} · 响应就绪={Ready} · 查询响应={Answered} · 请求关闭={CloseRequested} · 正常退出={Passed} · 强制清理={Forced} · 已退出={Exited}";
}

internal sealed class NativeProbe(CheckResult build,IWindowProbe adapter)
{
    internal CheckResult Build => build;
    internal NativeEvidence Result {get;private set;} = new(build.Run!);
    internal async Task ObserveAsync(Process child,CancellationToken token)
    {
        Result=Result with { Started=true };
        while (!child.HasExited)
        {
            token.ThrowIfCancellationRequested();
            var window=adapter.Find(child.Id);
            bool Owned()=>!child.HasExited && adapter.Owned(window,child.Id);
            if (window!=0 && Owned())
            {
                Result=Result with { Window=true };
                if (Owned() && adapter.Responds(window))
                {
                    Result=Result with { Ready=true };
                    token.ThrowIfCancellationRequested();
                    if (!Owned() || !adapter.Query(window)) return;
                    Result=Result with { Answered=true };
                    token.ThrowIfCancellationRequested();
                    if (Owned() && adapter.Close(window)) Result=Result with { CloseRequested=true };
                    return;
                }
            }
            await Task.Delay(30,token);
        }
    }
    internal void Finish(bool forced,bool exited) => Result=Result with { Forced=forced,Exited=exited };
}

public sealed partial class WorkspaceTools
{
    internal IWindowProbe PlatformWindows { get; init; }=new WindowsProbe();

    internal async Task<string> VerifyNativeWindowAsync(string buildRun,string checkId,string scope,string[]? arguments=null,int timeoutMs=10000)
    {
        if (PlatformWindows is WindowsProbe && !WindowsProbe.Available)
            return await RejectCommandAsync("VerifyNativeWindow","Windows 交互桌面不可用，原生窗口未核实。");
        if (Checks.Build(buildRun) is not { Build:{ Artifact:not null } output,Inputs:not null } run ||
            !await CurrentBuildAsync(run) || arguments?.Any(a=>a==null)==true)
            return await RejectCommandAsync("VerifyNativeWindow","Require a fresh confirmed buildRun and unchanged artifact.");
        var file=WorkspacePath.Resolve(_request.Workspace,output.Artifact);
        var start=ProcessStart(file.EndsWith(".dll",StringComparison.OrdinalIgnoreCase)?BuildEvidence.Dotnet:file);
        if (start.FileName!=file) start.ArgumentList.Add(file);
        foreach (var argument in arguments??[]) start.ArgumentList.Add(argument);
        var display="VerifyNativeWindow "+JsonSerializer.Serialize(new {start.FileName,arguments=start.ArgumentList,
            output.Project,output.Configuration})+" · query response, request close, force stop owned instance on timeout";
        var declaration=new CheckDeclaration(null,checkId,scope,1,null,[..run.Inputs,output.Artifact],
            Native:new NativeProbe(run,PlatformWindows));
        return await ExecuteAsync(display,timeoutMs,start,true,declaration);
    }
}
