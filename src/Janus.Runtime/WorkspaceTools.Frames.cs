using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;

namespace Janus.Runtime;

internal sealed record FrameEvidence(string Target, string Scope, string CaseName, string Purpose, double Scale,
    int Width, int Height, string Digest, long CapturedUtcMs, string Local, string Inspection,
    string? ArtifactId = null, string? Retention = null,string? State=null,string? InputDigest=null,double? LayoutWidth=null,double? LayoutHeight=null)
{
    public string Source => "Avalonia.Headless";
    public LayoutReview? Layout { get; init; }
    internal string Capture => $"{Source} · {Target} · {Width}×{Height} · {Scale:G}x · {Scope}/{CaseName} · {Purpose}。" +
        $" {Local} 遮挡、原生窗口及未检查区域未知。" + (Retention == null ? "" : " " + Retention);
    internal string Summary => Capture + " " + Inspection;
}

public sealed partial class WorkspaceTools
{
    internal string FrameHelp => (_request.Vision==null ? "Vision unavailable. inspect=false (local only). " :
        "Omit inspect or use true for per-image vision consent. inspect=false for local only. ") +
        "Capture rendered Avalonia frame and layout risks. RunAvaloniaCheck project/framework/versions/checkPaths. " +
        "Fully qualified public appType/windowType with default constructors. target=unique Control.Name or $window. " +
        "width+height (1..4096), visible (1..8 unique names) or actions require stateId, yielding scope.stateId. " +
        "Stable visualCheck (1-57 ID chars), scope, purpose (one line 1-240). retain=true requests separate storage consent. " +
        "Link checkId=vision-<visualCheck>, scope and caseName=<visualCheck>.";

    private sealed record FrameRequest(string Target, string Check, string Scope, string Purpose, bool Inspect, bool Retain,string? State,string[]? Visible);
    private readonly List<string> _frames = [];
    internal IEnumerable<string> FrameSummaries => _frames.TakeLast(6);

    internal static string? CheckpointError(string? stateId,string scope,int? width,int? height,string[]? visible,
        string app,string type,DesktopAction[]? actions)
    {
        if (stateId==null && width==null && height==null && visible==null && actions==null) return null;
        if (!CheckResult.Valid(stateId) || !CheckResult.Valid(scope+"."+stateId))
            return "stateId: required with dimensions, visible or actions. Example: stateId=initial, width=800, height=600. scope.stateId max 64.";
        if ((width==null)!=(height==null) || width is <1 or >4096 || height is <1 or >4096)
            return "width/height: supply both (1..4096) or neither.";
        if (visible!=null && (visible.Length is <1 or >8 || visible.Any(n=>!CheckResult.Valid(n)) || visible.Distinct().Count()!=visible.Length))
            return "visible: provide 1..8 unique Control.Name values.";
        return actions==null ? null : DesktopAction.Error(app,type,actions);
    }

    internal static string? FrameError(string appType,string windowType,string target,string visualCheck,
        string scope,string purpose,string? stateId,int? width,int? height,string[]? visible,DesktopAction[]? actions)
    {
        return !DesktopAction.Identifier(appType) || !DesktopAction.Identifier(windowType) ?
            "appType/windowType: fully qualified public types" :
            target!="$window" && !CheckResult.Valid(target) ? "target: $window or a unique Control.Name" :
            !CheckResult.Valid(visualCheck) || visualCheck.Length>57 ? "visualCheck: ID up to 57 characters" :
            !CheckResult.Valid(scope) ? "scope: "+CheckResult.IdFormat :
            string.IsNullOrWhiteSpace(purpose) || purpose.Length>240 || purpose.Any(char.IsControl) ? "purpose: one nonblank line, max 240" :
            CheckpointError(stateId,scope,width,height,visible,appType,windowType,actions);
    }

    internal Task<string> CaptureAvaloniaAsync(string project, string framework, string avaloniaVersion,
        string appType, string windowType, string target, string visualCheck, string scope, string purpose,
        string[] checkPaths, bool retain = false, bool? inspect = null, string? headlessVersion = null, int? timeoutMs = null,
        string? stateId=null,int? width=null,int? height=null,string[]? visible=null,DesktopAction[]? actions=null)
    {
        if (FrameError(appType,windowType,target,visualCheck,scope,purpose,stateId,width,height,visible,actions) is { } invalid)
            return RejectCommandAsync("CaptureAvalonia",invalid);
        if (stateId!=null) scope+="."+stateId;
        var resize=width==null ? "" : $"window.Width={width};window.Height={height};";
        var steps=actions==null ? "" : string.Join("\n",actions.Select(a=>a.Invoke("window")+
            $" if (result.ToString().Trim()!=\"PASS {a.Case}\") throw new InvalidOperationException(\"Action {a.Case} incomplete\"); result.GetStringBuilder().Clear();"));
        var names=string.Join(",",(visible??[]).Select(n=>JsonSerializer.Serialize(n)));
        // No model body, file name or arbitrary expression participates in a frame receipt.
        // The project itself still runs as approved user code, not in a sandbox.
        var body = $$"""
            Boot<global::{{appType}}>();
            var window = new global::{{windowType}}();
            {{resize}}
            window.Show();
            ReadyWindow(window);
            var sink=manifest;
            using var result=new StringWriter();
            manifest=result;
            {{steps}}
            manifest=sink;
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
            var risks = new List<string>();
            var visibility = new List<string>();
            if ({{(stateId==null ? "false" : "true")}})
                risks.Add(FormattableString.Invariant($"size:{window.ClientSize.Width:R}:{window.ClientSize.Height:R}"));
            var declared=new string[]{ {{names}} };
            foreach (var id in declared)
            {
                var matches=target.GetVisualDescendants().OfType<Control>().Prepend(target).Take(1024).Where(c=>c.Name==id).Take(2).ToArray();
                if (matches.Length!=1) { risks.Add(id+":missing"); continue; }
                var child=matches[0];
                var cause=LayoutIssue(child,window,target);
                if (cause is "outside" or "partial" or "clipped" &&
                    child.GetVisualAncestors().OfType<ScrollViewer>().Any()) cause="scroll";
                if (cause is "outside" or "partial" && child.TransformToVisual(window) is { } matrix)
                {
                    var bounds=new Rect(child.Bounds.Size).TransformToAABB(matrix);
                    cause=bounds.Bottom>window.ClientSize.Height ? "bottom" : bounds.Top<0 ? "top" :
                        bounds.Right>window.ClientSize.Width ? "right" : "left";
                }
                risks.Add(id+":"+(cause=="" ? "visible" : cause));
            }
            int seen=0;
            var observations = new List<string>();
            foreach (var child in target.GetVisualDescendants().OfType<Control>())
            {
                if (++seen>1024) break;
                if (declared.Contains(child.Name)) continue;
                var cause=LayoutIssue(child,window,target);
                // Limit automatic review to application content. Template parts, decoration and
                // scrollable descendants routinely extend beyond the viewport by design.
                if (target == window && cause is "" or "outside" or "partial" &&
                    child.TemplatedParent == null && (child.Focusable || child is TextBlock or ItemsControl) &&
                    !child.GetVisualAncestors().OfType<ScrollViewer>().Any() &&
                    !child.GetVisualAncestors().Any(a=>a.Opacity<=0 || a.Clip!=null))
                {
                    var name=child.Name;
                    if (string.IsNullOrEmpty(name)) name=child.GetType().Name+"-"+seen;
                    if (name.Length<=64 && name.All(c=>char.IsLetterOrDigit(c) || c is '.' or '-' or '_'))
                        observations.Add((cause=="" ? "in=" : "out=")+name);
                }
                if (cause.Length==0) continue;
                // Hidden template parts should not crowd a clipped label out of the receipt.
                var group=cause is "hidden" or "empty" or "unknown" ? visibility : risks;
                if (group.Count>12) continue;
                var id=child.Name;
                if (string.IsNullOrEmpty(id)) id=child.GetType().Name+"-"+seen;
                if (id.Length>64 || !id.All(c=>char.IsLetterOrDigit(c) || c is '.' or '-' or '_')) id="control-"+seen;
                group.Add(id+":"+cause);
            }
            risks.AddRange(visibility);
            if (seen>1024 || risks.Count>12) risks=risks.Take(12).Append("scan:limited").ToList();
            risks.AddRange(observations);
            manifest.WriteLine(FormattableString.Invariant($"{window.RenderScaling:R} {hash}")+
                (risks.Count==0 ? "" : " "+string.Join(" ",risks)));
            window.Close();
            """;
        var requestInspection = inspect ?? (_request.Vision != null && !Checks.VisionDeclined);
        return RunDesktopAsync(project,framework,avaloniaVersion,body,visualCheck,scope,0,checkPaths,
            headlessVersion,timeoutMs,null,new(target,visualCheck,scope,purpose,requestInspection,retain,stateId,visible));
    }

    private static string LayoutDetail(string[] risks)
    {
        if (risks.Length>13) throw new InvalidDataException();
        if (risks.Length==0) return "控件布局抽查未发现明显越界。";
        var notes=new List<string>();
        foreach (var risk in risks)
        {
            if (risk.Split(':') is not [var id,var reason] || !CheckResult.Valid(id)) throw new InvalidDataException();
            notes.Add(id+":"+(reason switch
            {
                "visible"=>"几何符合","missing"=>"缺失或同名","scroll"=>"滚动区域待核对",
                "bottom"=>"底部越界","top"=>"顶部越界","right"=>"右侧越界","left"=>"左侧越界",
                "outside"=>"窗口外", "partial"=>"窗口裁切", "clipped"=>"祖先裁切", "crop"=>"超出目标帧",
                "hidden"=>"不可见", "empty"=>"无尺寸", "unknown"=>"几何未知", "limited"=>"已达抽查上限",
                _=>throw new InvalidDataException()
            }));
        }
        return "控件布局提示（含可能有意隐藏、滚动的内容）：" + string.Join("、",notes) + "。";
    }

    private async Task<string> InspectFrameAsync(FrameRequest frame,TurnDirectory temp,string display,
        string[] inputs,InputSample before,string? receipt,string report)
    {
        PreviewImage image;
        FrameEvidence evidence;
        string[] geometry=[];
        try
        {
            if (receipt?.Trim().Split(' ') is not [var scaleText,var digest,.. var risks] ||
                !double.TryParse(scaleText,NumberStyles.Float,CultureInfo.InvariantCulture,out var scale) ||
                !double.IsFinite(scale) || scale <= 0) throw new InvalidDataException();
            double? w=null,h=null;
            var clipped = risks.Where(s=>s.StartsWith("out=",StringComparison.Ordinal)).Select(s=>s[4..]).ToArray();
            var visible = risks.Where(s=>s.StartsWith("in=",StringComparison.Ordinal)).Select(s=>s[3..]).ToArray();
            risks = risks.Where(s=>!s.Contains('=')).ToArray();
            if (frame.State!=null)
            {
                if (risks.Length==0 || risks[0].Split(':') is not ["size",var sw,var sh] ||
                    !double.TryParse(sw,NumberStyles.Float,CultureInfo.InvariantCulture,out var width) ||
                    !double.TryParse(sh,NumberStyles.Float,CultureInfo.InvariantCulture,out var height) ||
                    width is <=0 or >16384 || height is <=0 or >16384 || !double.IsFinite(width+height))
                    throw new InvalidDataException();
                w=width;h=height;
                risks=risks[1..];
                geometry=risks.Take(frame.Visible?.Length??0).ToArray();
                if (!geometry.Select(x=>x.Split(':')[0]).SequenceEqual(frame.Visible??[])) throw new InvalidDataException();
            }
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
                _request.Clock.GetUtcNow().ToUnixTimeMilliseconds(),ArtifactPreview.InspectEdges(image,original:true)+" "+LayoutDetail(risks),
                frame.Inspect ? "等待独立检查，外观未核实。" :
                (_request.Vision == null ? VisionUnavailable : Checks.VisionDeclined ? "本轮传图未获同意，未再次申请。" :
                    "本次指定 inspect=false，仅检查本地布局。") + " 外观未核实。",
                State:frame.State,InputDigest:before.Stamp?.Content,LayoutWidth:w,LayoutHeight:h);
            var probe = CheckResult.ProbeId(display, frame.Scope + "/" + frame.Check);
            if (clipped.Length > 0 || Checks.HasLayoutReview(probe))
            {
                var stable = before.Stamp != null && before.Stamp == (await SampleAsync(inputs,frame.Check,frame.Scope)).Stamp;
                var scan = new LayoutReview(probe, frame.Scope, frame.Check, image.Width, image.Height,
                    clipped, stable ? visible : []);
                if (!scan.Valid) throw new InvalidDataException();
                Checks.ReviewLayout(scan);
                evidence = evidence with { Layout = scan };
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException)
        {
            PreviewUnavailable = true;
            if (_toolOutcome == ToolOutcome.Completed) _toolOutcome = ToolOutcome.Failed;
            var error = $"Avalonia · {frame.Target} 采集失败，外观未核实。检查目标、布局、进程及 PNG 限额。";
            _frames.Add(error);
            return error + "\n" + report;
        }
        if (geometry.Length!=0)
        {
            var id="layout-"+CheckResult.ProbeId(frame.Target,frame.Check)[..20];
            var rows=geometry.Select(x=>x.Split(':')).Select(pair=>(pair[1] switch
            {
                "visible"=>"PASS ","unknown" or "scroll" or "hidden"=>"UNKNOWN ",_=>"FAIL "
            })+pair[0]);
            var measured=CheckResult.Parse(id,frame.Scope,geometry.Length,null,Checks.Version,null,
                string.Join("\n",rows),true,true)! with { Inputs=inputs, Probe=CheckResult.ProbeId(display,null) };
            await RecordCheckAsync(OperationId+":geometry",measured.Bind(before,await SampleAsync(inputs,id,frame.Scope)));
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
        async Task Publish() => await EmitToolCallAsync(new ToolCallEvent(_request.SessionId,_request.TurnId,OperationId+":frame",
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
