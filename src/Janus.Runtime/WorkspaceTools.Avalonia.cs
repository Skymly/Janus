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
        "Run a disposable C# interaction test against a workspace .csproj/.fsproj with .NET SDK 8+ and cached Avalonia.Skia + Headless. " +
        "Match framework (net8.0 etc.) and avaloniaVersion; optional headlessVersion. Body example: " +
        "Boot<My.App>(); var w=new My.MainWindow(); w.Show(); ClickControl(w.Board,50,30); Check(\"first\",WaitUntil(()=>w.Title==\"Ready\")); w.Close(); " +
        "Use ClickControl(control[,localX,localY]) after layout (default center); don't cache window offsets. Click(window,x,y) takes window coordinates. " +
        "CaptureControl(control).Save(path) crops the rendered window, unlike Render(control). Fully qualify app types. " +
        "WaitUntil(Func<bool>, timeoutMs=5000) pumps UI callbacks. Check(name,bool) emits one manifest case. " +
        "Include source/test files in checkPaths. Same checks as RunCommand. Interaction alone cannot verify appearance.";

    internal async Task<string> RunAvaloniaCheckAsync(string project, string framework, string avaloniaVersion,
        string body, string checkId, string scope, int expectedChecks, string[] checkPaths,
        string? headlessVersion = null, int? timeoutMs = null, string? baseline = null)
    {
        if (_request.WorkMode is { AllowWriteFile: false } or { AllowRunCommand: false } ||
            _request.AllowedWritePaths is { Count: > 0 })
        {
            _toolOutcome = ToolOutcome.Declined;
            return "Turn scratch checks unavailable in this mode.";
        }

        headlessVersion ??= avaloniaVersion;
        static bool Release(string value) => Version.TryParse(value, out var v) && v.Build >= 0 && v.ToString() == value;
        if (!CheckResult.ValidInputs([project]) || VerificationInputs.PrivatePath(project) ||
            Path.GetExtension(project) is not (".csproj" or ".fsproj") ||
            framework is not { Length: >= 6 } || !framework.StartsWith("net", StringComparison.Ordinal) ||
            !Version.TryParse(framework[3..], out var target) || target.Major < 8 || target.ToString(2) != framework[3..] ||
            !Release(avaloniaVersion) || !Release(headlessVersion) ||
            string.IsNullOrWhiteSpace(body) || Encoding.UTF8.GetByteCount(body) > 65536 ||
            checkPaths == null || !CheckResult.ValidInputs(checkPaths))
            return await RejectCommandAsync("RunAvaloniaCheck", AvaloniaHelp);

        var file = WorkspacePath.Resolve(_request.Workspace, project);
        // A project reference is an MSBuild expression as well as an XML attribute.
        if (!File.Exists(file) || file.IndexOfAny(['$', '@', '%', ';', '*', '?']) >= 0 ||
            file != Path.GetFullPath(project, WorkspacePath.CanonicalDirectory(_request.Workspace)))
            return await RejectCommandAsync("RunAvaloniaCheck", "Use a plain, existing workspace project path.");
        if (!CheckResult.Covers(checkPaths, project)) checkPaths = [.. checkPaths,project];
        var declaration = new CheckDeclaration(null, checkId, scope, expectedChecks, baseline, checkPaths);
        if (declaration.Error is { } error) return await RejectCommandAsync("RunAvaloniaCheck",error);
        var rules = await ApplyPathRulesAsync(project);
        if (rules.Added)
        {
            _toolOutcome = ToolOutcome.Unverified;
            return "Review applicable path Rules before retrying:\n" + rules.Text;
        }

        // Separate from the user's project, the Janus process and other Turn scripts.
        using var temp = new TurnDirectory();
        var display = $"RunAvaloniaCheck · dotnet build + run · {project} · {framework} · Skia {avaloniaVersion} · Headless {headlessVersion}\n{body}";
        var normalized = PointerCoordinates.Replace(display, "$1<coordinates>$2");
        if (normalized != display)
            declaration = declaration with { PointerProbe = CheckResult.ProbeId(normalized, null) };
        var permission = await ApproveAsync(new ApprovalContext(ApprovalKind.WriteFile,
            $"Write temporary Avalonia check for {project} (JanusCheck.csproj, Program.cs)", temp.Root,
            Path:"Program.cs"), Guid.NewGuid().ToString("N"));
        if (!permission.Allowed)
        {
            _toolOutcome = ToolOutcome.Declined;
            await RecordCheckAsync(OperationId, declaration.Evaluate(display,Checks.Version));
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
        return await ExecuteAsync(display, timeoutMs, start, true, declaration);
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
            SendClick(window,point);
        }
        Avalonia.Media.Imaging.RenderTargetBitmap CaptureControl(Control control)
        {
            var window = ReadyWindow(control);
            using var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("No rendered frame.");
            var transform = control.TransformToVisual(window) ?? throw new InvalidOperationException("No window transform.");
            var rect = new Rect(control.Bounds.Size).TransformToAABB(transform);
            if (!new Rect(window.ClientSize).Contains(rect))
                throw new InvalidOperationException("Control extends outside the window.");
            var sx = frame.Size.Width / window.ClientSize.Width;
            var sy = frame.Size.Height / window.ClientSize.Height;
            var source = new Rect(rect.X*sx,rect.Y*sy,rect.Width*sx,rect.Height*sy);
            var crop = new Avalonia.Media.Imaging.RenderTargetBitmap(PixelSize.FromSize(rect.Size,window.RenderScaling));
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
        """;
}
