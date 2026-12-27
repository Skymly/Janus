using System.Runtime.InteropServices;
using System.Text.Json;

namespace Janus.Runtime;

internal sealed record BuildEvidence(string Executable,string[] Arguments,string Project,string Configuration,
    string? Artifact=null,InputStamp? Output=null,int? ExitCode=null)
{
    internal const string Help="build=true requires executable=dotnet, arguments=[build,relative.csproj or .fsproj,-c,Release], checkId, scope and explicit source checkPaths. Optional artifact=relative DLL and reuseBuild=true. No other assertions.";
    internal string Summary => $"目标 {Project} ({Configuration}) · " +
        (ExitCode==0 ? "构建退出 0" : ExitCode==null ? "未取得构建终态" : $"构建退出 {ExitCode}") +
        " · 警告数未知 · " + (Output!=null ? $"本次产物 {Artifact} #{Output.Content[..12]}" : "本次产物未确认");

    internal static string Dotnet => Path.GetFullPath(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(),
        "..","..","..",OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet"));

    internal static BuildEvidence? Parse(string executable,string[] argv,string? artifact)
    {
        // Use the installed runtime's own muxer. A workspace executable with
        // the same basename, a response file or a target override cannot qualify.
        if (executable!="dotnet" && executable!=Dotnet || !File.Exists(Dotnet) || argv.Length<2 ||
            argv[0]!="build" || !CheckResult.ValidInputs([argv[1]]) || VerificationInputs.PrivatePath(argv[1]) ||
            argv[1][0] is '-' or '@' || Path.GetExtension(argv[1]) is not (".csproj" or ".fsproj" or ".sln" or ".slnx") ||
            artifact!=null && (!CheckResult.ValidInputs([artifact]) || VerificationInputs.PrivatePath(artifact) ||
                Path.GetExtension(artifact) is not (".dll" or ".exe"))) return null;
        string? config=null;
        for (int i=2;i<argv.Length;i++)
        {
            if (argv[i] is "--nologo" or "--no-restore" or "--no-incremental" or "--disable-build-servers") continue;
            if (argv[i] is "-c" or "--configuration" && config==null && ++i<argv.Length &&
                CheckResult.Valid(argv[i]) && argv[i][0]!='-') config=argv[i];
            else return null;
        }
        return new(Dotnet,argv,argv[1],config ?? "项目默认",artifact);
    }
}

internal sealed partial class VerificationLedger
{
    internal CheckResult? Build(string? run=null,string? probe=null) => _cases.Values
        .Where(x=>x.Result.Build is { ExitCode:0 } && !Pending(x) && x.Drift==null &&
            (run==null || x.Result.Run==run) && (probe==null || x.Result.Probe==probe))
        .Select(x=>x.Result).LastOrDefault();
}

public sealed partial class WorkspaceTools
{
    private async Task<bool> CurrentBuildAsync(CheckResult run)
    {
        if (run.Build is not { Artifact:not null,Output:not null } build || run.Stamp==null) return false;
        var sample=new VerificationInputs(_request.Workspace,_cancellationToken);
        return await sample.CaptureAsync(run.Inputs)==run.Stamp &&
            await sample.CaptureAsync([build.Artifact])==build.Output;
    }

    private async Task<string> BuildAsync(string executable,string[] argv,string display,CheckDeclaration declaration,
        string? artifact,bool reuse,int? timeout)
    {
        if (declaration is not { Id:not null,Scope:not null,Expected:null,Count:null,Inputs:not null,Baseline:null } ||
            !CheckResult.ValidInputs(declaration.Inputs) ||
            BuildEvidence.Parse(executable,argv,artifact) is not { } build)
            return await RejectCommandAsync("RunProcess build",BuildEvidence.Help);
        var paths=declaration.Inputs;
        if (!CheckResult.Covers(paths,build.Project))
        {
            paths=[..paths,build.Project];
            if (declaration.Roles!=null) declaration=declaration with { Roles=[..declaration.Roles,"config"] };
        }
        declaration=declaration with { Count=1,Inputs=paths,Build=build };
        display="RunProcess "+JsonSerializer.Serialize(new { executable=build.Executable,arguments=argv,artifact });
        if (reuse)
        {
            var prior=Checks.Build(probe:CheckResult.ProbeId(display,null));
            if (prior?.Id==declaration.Id && prior.Scope==declaration.Scope && prior.Inputs!.SequenceEqual(paths) &&
                await CurrentBuildAsync(prior)) return $"复用已核对构建 {prior.Run} · {prior.Build!.Summary}";
            _toolOutcome=ToolOutcome.Unverified;
            return "No identical current build with a confirmed artifact. Omit reuseBuild to run explicitly.";
        }
        var start=ProcessStart(build.Executable);
        foreach (var arg in argv) start.ArgumentList.Add(arg);
        return await ExecuteAsync(display,timeout,start,true,declaration);
    }
}
