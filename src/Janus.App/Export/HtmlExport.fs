module Janus.App.HtmlExport

open System
open System.Net
open System.Text
open Janus.Ahp
open Janus.App.ExportProjection
open Janus.App.ExportDocument

let private encode (text: string) = WebUtility.HtmlEncode text

let private caption events =
    let labels = groups events
    let primary =
        labels |> List.tryFind _.Failed
        |> Option.orElseWith (fun () -> labels |> List.tryFind (fun a -> a.Label.StartsWith("已编辑 ")))
        |> Option.defaultValue labels.Head
    let more = if labels.Length > 1 then $"（共 {events.Length} 项活动）" else ""
    primary.Label + more, primary.Failed

let render (d: Export) =
    let output = StringBuilder()
    let line (text: string) = output.Append(text).Append('\n') |> ignore
    let code lang text = line $"<pre><code class=\"language-{lang}\">{encode text}</code></pre>"
    let turns = d.Session.Turns
    let title = encode d.Title
    let nonce = Convert.ToBase64String(Security.Cryptography.RandomNumberGenerator.GetBytes 18)
    let lastReply =
        turns |> List.tryFindIndexBack (fun t -> t.Items |> List.exists (function AgentMessage _ -> true | _ -> false))
    line "<!doctype html><html lang=\"zh-CN\"><head><meta charset=\"utf-8\">"
    line $"<meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; base-uri 'none'; form-action 'none'; style-src 'nonce-{nonce}'; script-src 'nonce-{nonce}'\">"
    line "<meta name=\"viewport\" content=\"width=device-width,initial-scale=1\"><meta name=\"referrer\" content=\"no-referrer\">"
    line $"<title>{title} · Janus</title><style nonce=\"{nonce}\">{HtmlTemplate.style}</style></head><body id=\"top\">"
    line """<nav><a class="brand" href="#top">Janus<i> ・</i></a><div>"""
    line """<select id="turn" aria-label="跳转到轮次"><option value="top">目录</option>"""
    for i in 1..turns.Length do line $"<option value=\"t{i}\">第 {i} 轮</option>"
    line "</select>"
    if lastReply.IsSome then line """<a href="#reply">最后回复</a>"""
    if d.Options.Summary || d.Options.Tools || d.Options.Telemetry || d.Options.Reasoning then
        line """<button id="trace" aria-pressed="false">展开轨迹</button>"""
    line """<select id="theme" aria-label="外观"><option value="">跟随系统</option><option value="light">浅色</option><option value="dark">深色</option></select></div></nav>"""
    line $"<main><header><span class=\"badge\">对话记录</span>{turns.Length} 轮"
    if d.Options.Information then
        line (encode (SessionRail.modeLabel d.Session.Mode))
        if not d.Options.Share then line $"<a href=\"{SessionLink.create d.Session.Id}\">在 Janus 中打开 ↗</a>"
    line $"</header><h1>{title}</h1>"
    let meta = metadata d
    if not meta.IsEmpty then
        line """<details class="meta"><summary>对话信息与统计</summary><dl>"""
        for label,value in meta do line $"<dt>{label}</dt><dd>{encode value}</dd>"
        line "</dl></details>"
    let patches = ResizeArray<int * string * string>()
    for i,turn in List.indexed turns do
        let state = turnSummary d.Options turn
        let tone = if state.Contains("待") || state.Contains("失败") then "warn" else ""
        line $"<div id=\"t{i+1}\" class=\"bar\"><h2>第 {i+1} 轮</h2><span class=\"{tone}\">{encode state}</span></div>"
        let mutable remaining = turn.Items |> List.sumBy (function AgentMessage _ -> 1 | _ -> 0)
        for part in parts d turn do
            match part with
            | Message(user,text) ->
                let cls = if user then "user" else "agent"
                if not user then remaining <- remaining - 1
                let anchor =
                    if not user && remaining = 0 && lastReply = Some i then " id=\"reply\"" else ""
                line $"<article class=\"{cls}\"{anchor}><h3>{role user}</h3>{htmlMessage text}</article>"
            | Tasks(name,steps) ->
                line $"<section class=\"plan\"><h3>计划 · {encode name}</h3>"
                for step in steps do
                    let mark =
                        match step.Status with
                        | PlanStepStatus.Completed -> "<b class=\"done\">✓</b>"
                        | PlanStepStatus.Failed -> "<b class=\"bad\">×</b>"
                        | PlanStepStatus.Pending -> "<b>○</b>"
                        | _ -> "<b class=\"warn\">◷</b>"
                    line $"<div>{mark}{encode (taskLabel step)}</div>"
                line "</section>"
            | Activities events ->
                let label, failed = caption events
                let tone = if failed then "bad" else ""
                let rows = groups events
                if rows.Length = 1 && rows.Head.Details.IsEmpty then
                    line $"<div class=\"beat {tone}\">{encode label}</div>"
                else
                    line $"<details class=\"beat\"><summary class=\"{tone}\">{encode label}</summary>"
                    for row in rows do
                        let cls = if row.Failed then "bad" else ""
                        if not row.Details.IsEmpty && rows.Length > 1 then
                            line $"<details><summary class=\"{cls}\">{encode row.Label}</summary>"
                            row.Details |> List.iter (fun (lang,detail) -> code lang detail)
                            line "</details>"
                        elif row.Details.IsEmpty then line $"<section class=\"{cls}\">{encode row.Label}</section>"
                        else row.Details |> List.iter (fun (lang,detail) -> code lang detail)
                    line "</details>"
            | Failure text ->
                line """<h3 class="bad">错误</h3>"""
                code "text" text
        for path,patch in appendix d turn do patches.Add(i+1,path,patch)
    if patches.Count > 0 then
        line "<h2>文件变更附录</h2>"
        for n,path,patch in patches do
            line $"<details><summary>第 {n} 轮 · {encode path}</summary>"
            code "diff" patch
            line "</details>"
    line """<footer><span>Janus · 离线对话记录</span><a href="#top">回到顶部 ↑</a></footer></main>"""
    line $"<script nonce=\"{nonce}\">{HtmlTemplate.script}</script></body></html>"
    output.ToString().ReplaceLineEndings("\n")
