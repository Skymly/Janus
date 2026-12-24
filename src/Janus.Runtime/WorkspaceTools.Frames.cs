using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Janus.Runtime;

internal sealed record FrameEvidence(string Target, string Scope, string CaseName, string Purpose, double Scale,
    int Width, int Height, string Digest, long CapturedUtcMs, string Local, string Inspection,
    string? ArtifactId = null, string? Retention = null)
{
    public string Source => "Avalonia.Headless";
    internal string Capture => $"{Source} · {Target} · {Width}×{Height} · {Scale:G}x · {Scope}/{CaseName} · {Purpose}。" +
        $" {Local} 遮挡、原生窗口及未检查区域未知。" + (Retention == null ? "" : " " + Retention);
    internal string Summary => Capture + " " + Inspection;
}

public sealed partial class WorkspaceTools
{
    internal const string FrameHelp =
        "Capture the actual initial Avalonia rendered frame, not desktop pixels. Same project/framework/avaloniaVersion/checkPaths as RunAvaloniaCheck. " +
        "Use fully qualified public appType and windowType with default constructors, target=unique Control.Name or $window. " +
        "Stable visualCheck (1-57 ID chars) + scope, purpose (single line 1-240). Local inspection only by default. retain=true requests local history; inspect=true requests independent vision with separate per-image consent. " +
        "Link to checkId=vision-<visualCheck>, scope and caseName=<visualCheck>. No script or path.";

    private sealed record FrameRequest(string Target, string Check, string Scope, string Purpose, bool Inspect, bool Retain);
    private readonly List<string> _frames = [];
    internal IEnumerable<string> FrameSummaries => _frames.TakeLast(6);

    internal Task<string> CaptureAvaloniaAsync(string project, string framework, string avaloniaVersion,
        string appType, string windowType, string target, string visualCheck, string scope, string purpose,
        string[] checkPaths, bool retain = false, bool inspect = false, string? headlessVersion = null, int? timeoutMs = null)
    {
        static bool TypeName(string? s) => s is { Length: > 0 and <= 200 } &&
            Regex.IsMatch(s, @"\A[A-Za-z_]\w*(?:\.[A-Za-z_]\w*)*\z", RegexOptions.NonBacktracking);
        if (!TypeName(appType) || !TypeName(windowType) || target != "$window" && !CheckResult.Valid(target) ||
            !CheckResult.Valid(visualCheck) || visualCheck.Length>57 || !CheckResult.Valid(scope) ||
            string.IsNullOrWhiteSpace(purpose) || purpose.Length > 240 || purpose.Any(char.IsControl))
            return RejectCommandAsync("CaptureAvalonia", FrameHelp);

        // No model body, file name or arbitrary expression participates in a frame receipt.
        // The project itself still runs as approved user code, not in a sandbox.
        var body = $$"""
            Boot<global::{{appType}}>();
            var window = new global::{{windowType}}();
            window.Show();
            ReadyWindow(window);
            Control target = "{{target}}" == "$window" ? window :
                window.GetVisualDescendants().OfType<Control>().Single(c=>c.Name=="{{target}}");
            using var crop = CaptureControl(target);
            using var png = new MemoryStream();
            crop.Save(png);
            var bytes = png.ToArray();
            using (var output = new FileStream(Path.Combine(Environment.GetEnvironmentVariable("JANUS_CHECK"),"frame.png"),
                FileMode.CreateNew,FileAccess.Write,FileShare.None)) output.Write(bytes);
            var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
            manifest.WriteLine(FormattableString.Invariant($"{window.RenderScaling:R} {hash}"));
            window.Close();
            """;
        return RunDesktopAsync(project,framework,avaloniaVersion,body,visualCheck,scope,0,checkPaths,
            headlessVersion,timeoutMs,null,new(target,visualCheck,scope,purpose,inspect,retain));
    }

    private async Task<string> InspectFrameAsync(FrameRequest frame,TurnDirectory temp,string display,
        string[] inputs,InputSample before,string? receipt,string report)
    {
        PreviewImage image;
        FrameEvidence evidence;
        try
        {
            if (receipt?.Trim().Split(' ') is not [var scaleText,var digest] ||
                !double.TryParse(scaleText,NumberStyles.Float,CultureInfo.InvariantCulture,out var scale) ||
                !double.IsFinite(scale) || scale <= 0) throw new InvalidDataException();
            var file = temp.Resolve("frame.png");
            if (!WorkspaceFileIdentity.IsRegularFile(file)) throw new InvalidDataException();
            using var stream = new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read);
            if (WorkspaceFileIdentity.Read(stream.SafeFileHandle).Links != 1 || stream.Length is <=0 or > ImageByteLimit)
                throw new InvalidDataException();
            var bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
            if (Convert.ToHexString(SHA256.HashData(bytes)) != digest) throw new InvalidDataException();
            image = ImagePrompt.Validate(bytes);
            evidence = new(frame.Target,frame.Scope,frame.Check,frame.Purpose,scale,image.Width,image.Height,digest,
                _request.Clock.GetUtcNow().ToUnixTimeMilliseconds(),ArtifactPreview.InspectEdges(image,original:true),
                "未执行独立检查，外观未核实。");
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException)
        {
            PreviewUnavailable = true;
            if (_toolOutcome == ToolOutcome.Completed) _toolOutcome = ToolOutcome.Failed;
            var error = $"Avalonia · {frame.Target} 采集失败，外观未核实。检查目标、布局、进程及 PNG 限额。";
            _frames.Add(error);
            return error + "\n" + report;
        }
        if (frame.Retain)
        {
            string? id = null;
            var reason = "未留存：Host 不支持。";
            if (_request.SaveFrame != null)
            {
                var prompt = $"本地留存验收原图 {frame.Target}（{image.Width}×{image.Height}，{image.Png.Length} B，{evidence.Digest[..12]}）" +
                    " · 原对话轨迹可查看 30 天，不写工作区、不发送。";
                var consent = await ApproveAsync(new(ApprovalKind.WriteFile,prompt,_request.Workspace),
                    Guid.NewGuid().ToString("N"),explicitConsent:true);
                if (consent.Allowed)
                {
                    id = _request.SaveFrame(image.Png);
                    reason = id == null ? "未留存：存储不可用或超过配额。" : "已本地留存 30 天，可从原对话轨迹查看。";
                }
                else reason = "未获本地留存许可。";
            }
            evidence = evidence with { ArtifactId=id, Retention=reason };
        }
        async Task Publish() => await EmitToolCallAsync(new ToolCallEvent(_request.ThreadId,_request.TurnId,OperationId+":frame",
            CheckResult.Server,"Frame",JsonSerializer.Serialize(evidence),CommandExecutionStatus.Completed,evidence.Summary),settles:false);
        if (frame.Inspect)
        {
            if (evidence.ArtifactId != null) await Publish();
            await ObserveImage(image,"Avalonia:" + frame.Target,true,frame.Check,frame.Scope,frame.Purpose,inputs,before,
                display, status => evidence = evidence with { Inspection = status });
        }
        // The trace describes the capture at the time. Only the reconciled
        // ledger can report a verdict in the final reply after later edits.
        _frames.Add(frame.Inspect ? "采集时：" + evidence.Capture : evidence.Summary);
        await Publish();
        return evidence.Summary;
    }
}
