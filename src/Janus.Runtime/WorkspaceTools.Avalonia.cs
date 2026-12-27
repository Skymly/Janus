using System.ComponentModel;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Janus.Runtime;

public sealed partial class WorkspaceTools
{
    // Ignore only literal coordinates in standalone helper calls, not the target,
    // surrounding test code, assertions, project or package versions.
    private static readonly Regex PointerCoordinates = new(
        @"^([ \t]*Click(?:Control)?\([ \t]*[\w.]+[ \t]*,)[ \t]*-?\d+(?:\.\d+)?[ \t]*,[ \t]*-?\d+(?:\.\d+)?[ \t]*(\);[ \t]*\r?)$",
        RegexOptions.Multiline | RegexOptions.NonBacktracking);

    internal const string AvaloniaHelp =
        "Choose C# body alone OR appType + windowType + actions (omit body). Only actions verify effects. " +
        DesktopAction.Example+" " +
        "Use unique Control.Name, optional PhysicalKey name instead of click, public window scalar property and independent invariant string expected; signal must transition to until. " +
        "Run a disposable C# interaction test against a workspace .csproj/.fsproj with .NET SDK 8+ and cached Avalonia.Skia + Headless. " +
        "Match framework (net8.0 etc.) and avaloniaVersion; optional headlessVersion. Body example: " +
        "Boot<My.App>(); var w=new My.MainWindow(); w.Show(); ClickControl(w.Start); After(\"first\",()=>w.Settled,()=>w.Count,1); w.Close(); " +
        "Use ClickControl(control[,localX,localY]) after layout (default center); don't cache window offsets. Click(window,x,y) takes window coordinates. " +
        "GridPoint(control,columns,rows,col,row[,firstX,firstY,stepX,stepY]) returns local Point from measured equal cells (0-based) or explicit first center and pitch. " +
        "PressControl(w.Mode,PhysicalKey.ArrowDown) sends a real key. Assert resulting mode AND subsequent behavior. VisibleInWindow(control) checks layout only. " +
        "PointCases(w.Pad,()=>(w.Id,w.Count),(\"center\",50,30,(3,1)),(\"left\",49,30,(3,2))) clicks local points and asserts observed state, one case per tuple. " +
        "Use null,null for control center. Test valid offsets, edges, neighbors, blank and moved layout against independent expectations. Fully qualify app types. " +
        "WaitUntil(Func<bool>, timeoutMs=5000) pumps UI callbacks. Check(name,bool) emits one manifest case. " +
        "After(\"stale\",()=>w.Settled,()=>(w.Count,w.Busy),(0,false),5000) waits for completion/discard then compares state (one case; null signal = unverified). " +
        "During(\"paused\",()=>w.Count==before,1200) pumps while sampling a predicate for 1-30000ms (one case); never block UI with Thread.Sleep. " +
        "Progress(name,end,index=>\"running 1\",maxIdle,minSamples,maxSamples) pumps UI callbacks before each sample. End done/cancelled/closed must be observed twice. " +
        "Gate work; click reset/cancel/mode while busy, release stale or reversed results, verify state and next input. " +
        "Include source/test files in checkPaths. expectedChecks must equal all emitted cases, including each PointCases tuple. Interaction cannot verify appearance.";

    // Keep the original positional method for callers, while the named wire
    // contract lets an actions-only request omit the script entirely.
    internal Task<string> RunAvaloniaToolAsync(string project,string framework,string avaloniaVersion,
        string checkId,string scope,int expectedChecks,string[] checkPaths,
        [Description("C# script only. Omit for actions; never supply appType or windowType with a script.")] string body="",
        string? headlessVersion=null,int? timeoutMs=null,string? baseline=null,string? appType=null,string? windowType=null,
        [Description("Controlled input only. Requires appType and windowType. One action per expected check.")] DesktopAction[]? actions=null) =>
        RunAvaloniaCheckAsync(project,framework,avaloniaVersion,body,checkId,scope,expectedChecks,checkPaths,
            headlessVersion,timeoutMs,baseline,appType,windowType,actions);

    internal static string? ModeError(string? body,string? app,string? type,DesktopAction[]? actions,int count)
    {
        if (actions==null)
            return app!=null || type!=null || string.IsNullOrWhiteSpace(body)
                ? "body: provide a C# script without appType/windowType, or omit body and supply actions. Mode example: "+DesktopAction.Example : null;
        var issue=!string.IsNullOrEmpty(body) ? "actions: omit body; arbitrary C# cannot verify controlled effects" :
            actions.Length!=count ? $"expectedChecks: must equal actions.length ({actions.Length})" : DesktopAction.Error(app,type,actions);
        return issue==null ? null : issue+". Mode example: "+DesktopAction.Example;
    }

    internal Task<string> RunAvaloniaCheckAsync(string project, string framework, string avaloniaVersion,
        string body, string checkId, string scope, int expectedChecks, string[] checkPaths,
        string? headlessVersion = null, int? timeoutMs = null, string? baseline = null,
        string? appType=null,string? windowType=null,DesktopAction[]? actions=null)
    {
        if (ModeError(body,appType,windowType,actions,expectedChecks) is { } error)
            return RejectCommandAsync("RunAvaloniaCheck",error);
        if (actions!=null) body=DesktopAction.Program(appType,windowType,actions)!;
        return RunDesktopAsync(project, framework, avaloniaVersion, body, checkId, scope, expectedChecks, checkPaths,
            headlessVersion, timeoutMs, baseline, null,actions);
    }

    internal static string? DesktopError(string project,string framework,string avaloniaVersion,
        string? headlessVersion,string[]? checkPaths,string? body)
    {
        static bool Release(string value) => Version.TryParse(value, out var v) && v.Build >= 0 && v.ToString() == value;
        return !CheckResult.ValidInputs([project]) || VerificationInputs.PrivatePath(project) ||
            Path.GetExtension(project) is not (".csproj" or ".fsproj") ? "project: workspace-relative .csproj or .fsproj" :
            framework is not { Length: >= 6 } || !framework.StartsWith("net", StringComparison.Ordinal) ||
            !Version.TryParse(framework[3..], out var target) || target.Major < 8 || target.ToString(2) != framework[3..]
                ? "framework: match project, e.g. net8.0 or later" :
            !Release(avaloniaVersion) || !Release(headlessVersion ?? avaloniaVersion) ? "avaloniaVersion/headlessVersion: use cached release x.y.z" :
            body!=null && Encoding.UTF8.GetByteCount(body)>65536 ? "body: max 65536 UTF-8 bytes; split large checks" :
            checkPaths==null || !CheckResult.ValidInputs(checkPaths) || checkPaths.Length==16 && !CheckResult.Covers(checkPaths,project)
                ? "checkPaths: 1..16 workspace-relative inputs including the project, no globs" : null;
    }

    private async Task<string> RunDesktopAsync(string project, string framework, string avaloniaVersion,
        string body, string checkId, string scope, int expectedChecks, string[] checkPaths,
        string? headlessVersion, int? timeoutMs, string? baseline, FrameRequest? frame,DesktopAction[]? actions=null)
    {
        var tool = frame == null ? "RunAvaloniaCheck" : "CaptureAvalonia";
        if (_request.WorkMode is { AllowWriteFile: false } or { AllowRunCommand: false } ||
            _request.AllowedWritePaths is { Count: > 0 })
        {
            _toolOutcome = ToolOutcome.Declined;
            return "Turn scratch checks unavailable in this mode.";
        }

        headlessVersion ??= avaloniaVersion;
        if (DesktopError(project,framework,avaloniaVersion,headlessVersion,checkPaths,body) is { } invalid)
            return await RejectCommandAsync(tool,invalid);

        var file = WorkspacePath.Resolve(_request.Workspace, project);
        // A project reference is an MSBuild expression as well as an XML attribute.
        if (!File.Exists(file) || file.IndexOfAny(['$', '@', '%', ';', '*', '?']) >= 0 ||
            file != Path.GetFullPath(project, WorkspacePath.CanonicalDirectory(_request.Workspace)))
            return await RejectCommandAsync(tool, "Use a plain, existing workspace project path.");
        if (!CheckResult.Covers(checkPaths, project)) checkPaths = [.. checkPaths,project];
        var declaration = frame == null ? new CheckDeclaration(null, checkId, scope, expectedChecks, baseline, checkPaths, Desktop:true, Actions:actions) : default;
        if (declaration.Error is { } error) return await RejectCommandAsync(tool,error);
        var rules = await ApplyPathRulesAsync(project);
        if (rules.Added)
        {
            _toolOutcome = ToolOutcome.Unverified;
            return "Review applicable path Rules before retrying:\n" + rules.Text;
        }

        // Separate from the user's project, the Janus process and other Turn scripts.
        using var temp = new TurnDirectory();
        var display = $"{tool} · dotnet build + run · {project} · {framework} · Skia {avaloniaVersion} · Headless {headlessVersion}\n{body}";
        var normalized = PointerCoordinates.Replace(display, "$1<coordinates>$2");
        if (normalized != display)
            declaration = declaration with { PointerProbe = CheckResult.ProbeId(normalized, null) };
        var permission = await ApproveAsync(new ApprovalContext(ApprovalKind.WriteFile,
            $"Write temporary Avalonia check for {project} (JanusCheck.csproj, Program.cs)", temp.Root,
            Path:"Program.cs"), Guid.NewGuid().ToString("N"));
        if (!permission.Allowed)
        {
            _toolOutcome = ToolOutcome.Declined;
            await RecordCheckAsync(OperationId, declaration.Evaluate(display,Checks.Version) is { } denied ? denied with { Execution="未获授权" } : null);
            return permission.DenialMessage ?? "Declined.";
        }

        var csproj = new XElement("Project", new XAttribute("Sdk","Microsoft.NET.Sdk"),
            new XElement("PropertyGroup",
                new XElement("TargetFramework",framework), new XElement("OutputType","Exe"),
                new XElement("ImplicitUsings","enable")),
            new XElement("ItemGroup",
                new XElement("ProjectReference", new XAttribute("Include",file)),
                new XElement("PackageReference", new XAttribute("Include","Avalonia.Headless"), new XAttribute("Version",headlessVersion)),
                new XElement("PackageReference", new XAttribute("Include","Avalonia.Skia"), new XAttribute("Version",avaloniaVersion))));
        async Task Create(string name,string contents)
        {
            await using var stream = new FileStream(temp.Resolve(name),FileMode.CreateNew,FileAccess.Write,FileShare.None);
            await stream.WriteAsync(Encoding.UTF8.GetBytes(contents),_cancellationToken);
        }
        await Create("JanusCheck.csproj",csproj.ToString());
        using (var source=new StreamReader(typeof(WorkspaceTools).Assembly.GetManifestResourceStream("ProgressContract.cs")!))
            await Create("ProgressContract.cs",await source.ReadToEndAsync(_cancellationToken));
        await Create("Program.cs",AvaloniaHarness + "\n" + body);

        // Fixed launcher. Only the generated C# file contains the test body.
        // Keep build diagnostics off the manifest channel and preserve both exit codes.
        var windows = OperatingSystem.IsWindows();
        var start = ProcessStart(windows ? "cmd.exe" : "/bin/sh");
        start.Environment["JANUS_CHECK"] = temp.Root;
        start.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        if (windows)
            start.Arguments = """
                /d /v:off /c dotnet build "%JANUS_CHECK%\JanusCheck.csproj" -v:q --nologo --disable-build-servers --artifacts-path "%JANUS_CHECK%\build" -o "%JANUS_CHECK%\run" "-p:RestoreSources=%JANUS_CHECK%" -p:NuGetAudit=false -p:UsedAvaloniaProducts= 1>&2 && dotnet "%JANUS_CHECK%\run\JanusCheck.dll"
                """;
        else
        {
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add("""
                dotnet build "$JANUS_CHECK/JanusCheck.csproj" -v:q --nologo --disable-build-servers --artifacts-path "$JANUS_CHECK/build" -o "$JANUS_CHECK/run" "-p:RestoreSources=$JANUS_CHECK" -p:NuGetAudit=false -p:UsedAvaloniaProducts= >&2 && exec dotnet "$JANUS_CHECK/run/JanusCheck.dll"
                """);
        }
        if (frame == null) return await ExecuteAsync(display, timeoutMs, start, true, declaration);
        var before = await SampleAsync(checkPaths,VisualId(checkId),scope);
        string? receipt = null;
        var report = await ExecuteAsync(display,timeoutMs,start,true,completedOutput: output => receipt = output);
        return await InspectFrameAsync(frame, temp, display, checkPaths!, before, receipt, report);
    }

    private const string AvaloniaHarness = """
        using Avalonia;
        using Avalonia.Controls;
        using Avalonia.Headless;
        using Avalonia.Input;
        using Avalonia.Threading;
        using Avalonia.VisualTree;

        var manifest = Console.Out;
        Console.SetOut(Console.Error);
        void Check(string name, bool passed) => manifest.WriteLine((passed ? "PASS " : "FAIL ") + name);
        void Boot<T>() where T : Application, new() =>
            AppBuilder.Configure<T>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions
                { UseHeadlessDrawing = false }).SetupWithoutStarting();
        void PumpLayout()
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
            Dispatcher.UIThread.RunJobs();
        }
        Window ReadyWindow(Control control)
        {
            PumpLayout();
            var window = TopLevel.GetTopLevel(control) as Window ?? throw new InvalidOperationException("Detached control.");
            window.UpdateLayout();
            if (!control.IsEffectivelyVisible || control.Bounds.Width <= 0 || control.Bounds.Height <= 0)
                throw new InvalidOperationException("Control is not visible or has no layout.");
            return window;
        }
        void SendClick(Window window, Point point)
        {
            window.MouseMove(point);
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
        }
        void Click(Window window, double x, double y)
        {
            PumpLayout();
            SendClick(window,new Point(x,y));
        }
        void ClickControl(Control control, double? localX = null, double? localY = null)
        {
            var window = ReadyWindow(control);
            var local = new Point(localX ?? control.Bounds.Width / 2, localY ?? control.Bounds.Height / 2);
            var point = control.TranslatePoint(local,window) ?? throw new InvalidOperationException("No window coordinates.");
            if (!new Rect(control.Bounds.Size).Contains(local) || !new Rect(window.ClientSize).Contains(point))
                throw new InvalidOperationException($"Point {local} outside control {control.Bounds.Size} or window {window.ClientSize}.");
            SendClick(window,point);
        }
        void Exercise(Window w,string id,string target,string observe,string expected,string key,double? x,double? y,
            string signal,string until,int timeout)
        {
            string Read(string member)
            {
                var property=w.GetType().GetProperty(member);
                if (property==null || property.DeclaringType==typeof(Window) || property.DeclaringType.IsAssignableFrom(typeof(Window)))
                    throw new InvalidOperationException("Expected application state on the window.");
                var value=property.GetValue(w);
                if (value is not (string or bool or int or long or double or decimal or Enum))
                    throw new InvalidOperationException("Expected scalar state.");
                return Convert.ToString(value,System.Globalization.CultureInfo.InvariantCulture);
            }
            try
            {
                PumpLayout();
                var control=w.GetVisualDescendants().OfType<Control>().Single(c=>c.Name==target);
                if (!control.IsEffectivelyEnabled || !VisibleInWindow(control)) throw new InvalidOperationException("Unavailable control.");
                var before=Read(observe);
                var initial=signal==null ? null : Read(signal);
                if (key==null) ClickControl(control,x,y);
                else PressControl(control,Enum.Parse<PhysicalKey>(key));
                PumpLayout();
                if (signal!=null && (initial==until || !WaitUntil(()=>Read(signal)==until,timeout)))
                {
                    Console.Error.WriteLine($"{id}: no completion transition for {signal}");
                    manifest.WriteLine("UNKNOWN "+id);
                    return;
                }
                var after=Read(observe);
                Console.Error.WriteLine($"{id}: {target} {key??"click"} {observe} {before} -> {after} expected={expected}");
                Check(id,before!=after && after==expected);
            }
            catch (Exception error) { Console.Error.WriteLine($"{id}: {error.Message}"); Check(id,false); }
        }
        Point GridPoint(Control control,int columns,int rows,int col,int row,
            double? firstX=null,double? firstY=null,double? stepX=null,double? stepY=null)
        {
            ReadyWindow(control);
            if (col<0 || col>=columns || row<0 || row>=rows) throw new ArgumentOutOfRangeException("Grid index");
            var dx=stepX ?? control.Bounds.Width/columns;
            var dy=stepY ?? control.Bounds.Height/rows;
            return new Point((firstX ?? dx/2)+col*dx,(firstY ?? dy/2)+row*dy);
        }
        void PressControl(Control control,PhysicalKey key)
        {
            var window=ReadyWindow(control);
            if (!VisibleInWindow(control) || !control.Focus())
                throw new InvalidOperationException("Cannot focus visible control.");
            window.KeyPressQwerty(key,RawInputModifiers.None);
            window.KeyReleaseQwerty(key,RawInputModifiers.None);
            PumpLayout();
        }
        string LayoutIssue(Control control,Window window,Control crop=null)
        {
            if (!control.IsEffectivelyVisible || control.Opacity<=0) return "hidden";
            if (control.Bounds.Width<=0 || control.Bounds.Height<=0) return "empty";
            if (control.TransformToVisual(window) is not { } transform) return "unknown";
            var rect=new Rect(control.Bounds.Size).TransformToAABB(transform);
            if (rect.Width<=0 || rect.Height<=0) return "empty";
            var viewport=new Rect(window.ClientSize);
            if (!viewport.Intersects(rect)) return "outside";
            if (!viewport.Contains(rect)) return "partial";
            if (crop!=null && crop!=window && crop.TransformToVisual(window) is { } targetMatrix &&
                !new Rect(crop.Bounds.Size).TransformToAABB(targetMatrix).Contains(rect)) return "crop";
            if (control.Clip!=null || transform.M12!=0 || transform.M21!=0) return "unknown";
            foreach (var ancestor in control.GetVisualAncestors())
            {
                if (ancestor.Opacity<=0) return "hidden";
                if (ancestor.Clip!=null) return "unknown";
                if (!ancestor.ClipToBounds) continue;
                if (ancestor.TransformToVisual(window) is not { } matrix || matrix.M12!=0 || matrix.M21!=0)
                    return "unknown";
                if (!new Rect(ancestor.Bounds.Size).TransformToAABB(matrix).Contains(rect)) return "clipped";
            }
            return "";
        }
        bool VisibleInWindow(Control control)
        {
            PumpLayout();
            return TopLevel.GetTopLevel(control) is Window window && LayoutIssue(control,window)=="";
        }
        void Compare<T>(string name,string step,T expected,T actual)
        {
            var equal = EqualityComparer<T>.Default.Equals(expected,actual);
            Console.Error.WriteLine($"{name} {step} expected={expected} actual={actual}" + (equal ? "" : " assertion failed"));
            manifest.WriteLine((step=="settled" ? "STATE:" : "POINT:") + (equal ? "PASS " : "FAIL ") + name);
        }
        void PointCases<T>(Control control, Func<T> read, params (string Name,double? X,double? Y,T Expected)[] cases)
        {
            foreach (var c in cases)
            {
                var step = FormattableString.Invariant($"local=({c.X},{c.Y})").Replace("(,)","(center)");
                try
                {
                    ClickControl(control,c.X,c.Y);
                    PumpLayout();
                    Compare(c.Name,step,c.Expected,read());
                }
                catch (Exception e)
                {
                    Console.Error.WriteLine($"{c.Name} {step} input/read failed: {e.Message}");
                    Check(c.Name,false);
                }
            }
        }
        Avalonia.Media.Imaging.RenderTargetBitmap CaptureControl(Control control)
        {
            var window = ReadyWindow(control);
            if (control.Opacity<=0 || control.Clip!=null)
                throw new InvalidOperationException("Cannot establish visible, unclipped target.");
            using var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("No rendered frame.");
            var transform = control.TransformToVisual(window) ?? throw new InvalidOperationException("No window transform.");
            if (transform.M12!=0 || transform.M21!=0)
                throw new InvalidOperationException("Cannot isolate a rotated or skewed target.");
            var rect = new Rect(control.Bounds.Size).TransformToAABB(transform);
            if (rect.Width<=0 || rect.Height<=0 || !new Rect(window.ClientSize).Contains(rect))
                throw new InvalidOperationException("Control extends outside the window.");
            foreach (var ancestor in control.GetVisualAncestors())
            {
                if (ancestor.Clip!=null || ancestor.Opacity<=0 ||
                    ancestor.ClipToBounds && (ancestor.TransformToVisual(window) is not { } toWindow ||
                    !new Rect(ancestor.Bounds.Size).TransformToAABB(toWindow).Contains(rect)))
                    throw new InvalidOperationException("Cannot establish unclipped target bounds.");
            }
            var sx = frame.Size.Width / window.ClientSize.Width;
            var sy = frame.Size.Height / window.ClientSize.Height;
            var source = new Rect(rect.X*sx,rect.Y*sy,rect.Width*sx,rect.Height*sy);
            var size = PixelSize.FromSize(rect.Size,window.RenderScaling);
            if ((long)size.Width*size.Height>16000000 || size.Width>16384 || size.Height>16384)
                throw new InvalidOperationException("Target too large.");
            var crop = new Avalonia.Media.Imaging.RenderTargetBitmap(size);
            using var drawing = crop.CreateDrawingContext();
            drawing.DrawImage(frame,source,new Rect(crop.Size));
            return crop;
        }
        bool WaitUntil(Func<bool> condition, int timeoutMs = 5000)
        {
            // A size predicate may already be true before the first arrange callback.
            PumpLayout();
            if (condition()) return true;
            using var stop = new CancellationTokenSource(Math.Clamp(timeoutMs,1,30000));
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(10) };
            timer.Tick += (_,_) => { if (condition()) stop.Cancel(); };
            timer.Start();
            try { Dispatcher.UIThread.MainLoop(stop.Token); }
            finally { timer.Stop(); }
            PumpLayout();
            return condition();
        }
        void After<T>(string name,Func<bool> settled,Func<T> read,T expected,int timeoutMs=5000)
        {
            if (settled==null || !WaitUntil(settled,timeoutMs))
            {
                var reason=settled==null ? "no completion signal" : $"timeout: condition not reached in {Math.Clamp(timeoutMs,1,30000)} ms";
                Console.Error.WriteLine($"{name}: {reason}; state unverified");
                manifest.WriteLine("UNKNOWN "+name);
                return;
            }
            Compare(name,"settled",expected,read());
        }
        void Progress(string name,string end,Func<int,string> sample,int maxIdle,int minSamples,int maxSamples)
        {
            var contract=new Janus.Runtime.ProgressContract(name,end,maxIdle,minSamples,maxSamples);
            if (!contract.Valid) throw new ArgumentException("Invalid progress window.");
            var outcome=contract.Evaluate(Enumerable.Range(1,maxSamples).Select(i=> { PumpLayout(); return sample(i); }));
            Console.Error.WriteLine($"{name}: first deviation={outcome.Deviation}, budget={maxSamples}");
            if (outcome.Pass is bool passed) Check(name,passed);
            else manifest.WriteLine("UNKNOWN "+name);
        }
        void During(string name,Func<bool> invariant,int durationMs)
        {
            if (durationMs is <1 or >30000) throw new ArgumentOutOfRangeException(nameof(durationMs));
            var changed=!invariant();
            var watch=System.Diagnostics.Stopwatch.StartNew();
            if (!changed) WaitUntil(()=>(changed |= !invariant()) || watch.ElapsedMilliseconds>=durationMs,durationMs+100);
            // A bounded sample is not an observed completion/discard signal.
            if (!changed && watch.ElapsedMilliseconds<durationMs) manifest.WriteLine("UNKNOWN "+name);
            else Check(name,!changed);
        }
        """;
}
