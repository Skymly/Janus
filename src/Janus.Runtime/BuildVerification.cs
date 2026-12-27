using System.Runtime.InteropServices;
using System.Text.Json;

namespace Janus.Runtime;

internal sealed record ArtifactUse(string BuildRun,string Path,InputStamp Output);

internal sealed record BuildEvidence(string Executable,string[] Arguments,string Project,string Configuration,
    string? Artifact=null,InputStamp? Output=null,int? ExitCode=null,bool CreatedHere=false)
{
    internal const string Example="""{"executable":"dotnet","arguments":["build","App.csproj","-c","Release"],"build":true,"checkId":"compile","scope":"release","checkPaths":["src"]}""";
    internal const string Help=" Direct build: "+Example+
        ". Optional artifact=relative DLL/EXE, reuseBuild=true only for confirmed unchanged output. For tests run that file with explicit source/test checkPaths + checkRoles.";

    internal static string? Options(CheckDeclaration check,bool build,string? artifact,bool reuse)
    {
        if (!build)
        {
            if (artifact!=null || reuse) return "artifact/reuseBuild: require build=true. Example: "+Example;
            if (check.Progress is not { } progress) return check.Error;
            if (!progress.Valid || !CheckResult.Valid(progress.Case) || check.Count!=null || check.Expected!=null)
                return "Use progress with checkId + scope and no other assertion. "+CheckResult.ProgressHelp;
            return (check with { Count=1 }).Error;
        }
        var issue = check.Count!=null ? "build=true: omit expectedChecks" :
            check.Expected!=null ? "build=true: omit expectedStdout" :
            check.Baseline!=null ? "build=true: omit baseline" : check.Progress!=null ? "build=true: omit progress" :
            check.Id==null ? "checkId: required for build=true" : check.Scope==null ? "scope: required for build=true" :
            check.Inputs==null ? "checkPaths: list build source inputs" :
            reuse && artifact==null ? "reuseBuild: include artifact" : (check with { Count=1 }).Error;
        return issue==null ? null : issue+". Example: "+Example;
    }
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
    // Keep the last measured producer even after its verdict becomes stale. A
    // lookup restricted to current passes would let stale launches fall through.
    private readonly Dictionary<string,CheckResult> _producers = new(OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    private void TrackProducer(CheckResult result)
    {
        if (result.Build is not { Artifact: { } path }) return;
        // An incremental build may not rewrite a byte. Keep the old provenance,
        // never attribute the pre-existing DLL to the new invocation.
        if (result.Build is { ExitCode:0,Output:null } && result.Stamp!=null &&
            _producers.TryGetValue(path,out var old) && old.Stamp==result.Stamp && old.Probe==result.Probe) return;
        _producers[path]=result;
    }

    internal CheckResult? Producer(string path) => _producers.GetValueOrDefault(path);

    internal const string RemovedProject="已移除本轮新建目标";

    private bool Retirable(CheckResult run) =>
        run is { Build: { CreatedHere:true, ExitCode:0 }, Complete:true, Run:not null, Stamp:not null, Passed:["build"] } &&
        !_behaviors.Values.Any(b=>b.CheckId==run.Id && b.Scope==run.Scope) &&
        !_cases.Values.Any(e=>e.Result.Artifact?.BuildRun==run.Run || e.Result.Native?.BuildRun==run.Run);

    internal IEnumerable<CheckResult> NewTargets() => _cases.Values
        .Where(e=>e.State=="通过" && Retirable(e.Result)).Select(e=>e.Result).ToArray();

    internal bool Retire(InputDrift change)
    {
        foreach (var result in NewTargets())
        {
            if (result.Run!=change.BuildRun || result.Stamp!=change.Stamp) continue;
            _cases.Remove(new(result.Id,result.Scope,"build"));
            RememberResolution($"{RemovedProject} {result.Build!.Project}，原构建仅保留在历史，不计通过。");
            return true;
        }
        return false;
    }

    internal CheckResult? Build(string? run=null,string? probe=null) => _cases.Values
        .Where(x=>x.Result.Build is { ExitCode:0 } && !Pending(x) && x.Drift==null &&
            (run==null || x.Result.Run==run) && (probe==null || x.Result.Probe==probe))
        .Select(x=>x.Result).LastOrDefault();
}

public sealed partial class WorkspaceTools
{
    private string? DirectArtifact(string executable,string[] args)
    {
        var candidate=executable;
        if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet",StringComparison.OrdinalIgnoreCase))
        {
            candidate=args.FirstOrDefault()=="exec" ? args.ElementAtOrDefault(1) : args.FirstOrDefault();
            if (candidate==null || !candidate.EndsWith(".dll",StringComparison.OrdinalIgnoreCase)) return null;
        }
        else if (!Path.IsPathFullyQualified(executable)) return null; // PATH lookup
        try
        {
            var full=Path.GetFullPath(candidate,_request.Workspace);
            if (!WorkspacePath.IsInside(_request.Workspace,full)) return null;
            var path=Path.GetRelativePath(_request.Workspace,full).Replace('\\','/');
            return Checks.Producer(path)!=null || candidate!=executable ? path : null;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException) { return null; }
    }

    private static CheckDeclaration IncludeBuildInputs(CheckDeclaration check,CheckResult producer)
    {
        if (check.Inputs==null || producer.Inputs==null) return check;
        var missing=producer.Inputs.Where(p=>!CheckResult.Covers(check.Inputs,p)).ToArray();
        return check with { Inputs=[..check.Inputs,..missing], Roles=check.Roles==null ? null :
            [..check.Roles,..missing.Select(p=>p==producer.Build!.Project ? "config":"mixed")] };
    }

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
            return await RejectCommandAsync("RunProcess build","executable/arguments: use dotnet build + relative .csproj/.fsproj/.sln/.slnx, optional -c name, --nologo, --no-restore, --no-incremental, --disable-build-servers. artifact must be a relative DLL/EXE. "+BuildEvidence.Help);
        var paths=declaration.Inputs;
        if (!CheckResult.Covers(paths,build.Project))
        {
            paths=[..paths,build.Project];
            if (declaration.Roles!=null) declaration=declaration with { Roles=[..declaration.Roles,"config"] };
        }
        var full=Path.GetFullPath(build.Project,_request.Workspace);
        lock (_fileBaselineLock)
            if (_turnFileBaselines.TryGetValue(full,out var prior) && prior is (null,_,false))
                build=build with { CreatedHere=true };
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
