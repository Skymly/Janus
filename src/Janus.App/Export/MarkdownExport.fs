module Janus.App.MarkdownExport

open System
open System.Text
open Janus.Ahp
open Janus.App.ExportProjection
open Janus.App.ExportDocument

let private plain (text: string) =
    text.ReplaceLineEndings(" ").Replace("\\","\\\\").Replace("<","&lt;").Replace(">","&gt;")
        .Replace("[","\\[").Replace("]","\\]").Replace("*","\\*").Replace("`","\\`")

let private fenced language (text: string) =
    let mutable count, width = 0, 3
    for ch in text do
        count <- if ch = '~' then count + 1 else 0
        width <- max width (count + 1)
    let fence = String('~', width)
    fence + language + "\n" + text + "\n" + fence

let render (d: Export) =
    let output = StringBuilder()
    let line (text: string) = output.Append(text).Append('\n') |> ignore
    let block text = line text; line ""
    block ("# " + plain d.Title)
    let meta = metadata d
    if not meta.IsEmpty then
        block "## 对话信息"
        for label,value in meta do
            if label = "工作目录" && not (value.Contains('`')) then line $"- **{label}**　`{value}`"
            else line $"- **{label}**　{plain value}"
        if d.Options.Information && not d.Options.Share then
            line $"- [在 Janus 中打开对话]({SessionLink.create d.Session.Id})"
        line ""
    let patches = ResizeArray<int * string * string>()
    for index,turn in List.indexed d.Session.Turns do
        block $"## 第 {index + 1} 轮"
        block ("> " + turnSummary d.Options turn)
        for part in parts d turn do
            match part with
            | Message(user,text) ->
                block ("### " + role user)
                block (markdownMessage text)
            | Tasks(title,steps) ->
                block ("### 计划 · " + plain title)
                for step in steps do
                    let mark = if step.Status = PlanStepStatus.Completed then "x" else " "
                    line $"- [{mark}] {plain (taskLabel step)}"
                line ""
            | Activities events ->
                for a in groups events do
                    line ("> - " + (if a.Failed then "**" + plain a.Label + "**" else plain a.Label))
                    if not a.Details.IsEmpty then
                        line ""
                        for lang,detail in a.Details do block (fenced lang detail)
                line ""
            | Failure text -> block "### 错误"; block (fenced "text" text)
        for path,patch in appendix d turn do patches.Add(index+1,path,patch)
    if patches.Count > 0 then
        block "## 文件变更附录"
        for n,path,patch in patches do
            block $"### 第 {n} 轮 · {plain path}"
            block (fenced "diff" patch)
    output.ToString().ReplaceLineEndings("\n")
