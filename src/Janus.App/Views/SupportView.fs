module Janus.App.SupportView

open System
open Avalonia
open Avalonia.Controls
open Avalonia.FuncUI.DSL
open Avalonia.FuncUI.Types
open Avalonia.Layout
open Avalonia.Media
open Janus.Ahp
open Janus.Host
open Janus.Runtime
open Janus.App.Design.Controls
open Janus.App.Support

let private text (brush: IBrush) (value: string) =
    TextBlock.create [
        TextBlock.text value
        TextBlock.foreground brush
        TextBlock.textWrapping TextWrapping.Wrap
        TextBlock.fontSize Theme.typeScaleControl.Size
    ] |> iview

let private heading (p: Theme.Palette) label =
    TextBlock.create [
        TextBlock.text (label: string)
        TextBlock.foreground p.Text
        TextBlock.fontWeight FontWeight.SemiBold
        TextBlock.margin (Thickness(0., 14., 0., 4.))
    ] |> iview

let private button dispatch label (action: Support.Action) =
    subtleButton label [
        Button.content label
        Button.fontSize Theme.typeScaleCaption.Size
        Button.onClick ((fun _ -> dispatch action), SubPatchOptions.OnChangeOf action)
    ] |> iview

let private group (views: IView list) =
    WrapPanel.create [
        WrapPanel.orientation Orientation.Horizontal
        WrapPanel.itemSpacing 8.
        WrapPanel.lineSpacing 6.
        WrapPanel.children views
    ] |> iview

let private sectionCard (p: Theme.Palette) (title: string) (rows: IView list) =
    Border.create [
        Border.background p.SurfaceRaised
        Border.borderBrush p.BorderHairline
        Border.borderThickness 1.
        Border.cornerRadius Theme.cardRadius
        Border.padding (Thickness(16., 12., 16., 14.))
        Border.margin (Thickness(0., 0., 0., 12.))
        Border.child (
            StackPanel.create [
                StackPanel.spacing 6.
                StackPanel.children (
                    (TextBlock.create [
                        TextBlock.text title
                        TextBlock.foreground p.TextSecondary
                        TextBlock.fontSize 12.
                        TextBlock.fontWeight FontWeight.SemiBold
                        TextBlock.margin (Thickness(0., 0., 0., 2.))
                    ] |> iview)
                    :: rows)
            ])
    ] |> iview

let private name (directory: HostState) id =
    directory.TrySession id |> Option.map (fun s -> Strings.displaySessionTitle s.Title) |> Option.defaultValue id

let private show (n: Nullable<'T>) = if n.HasValue then string n.Value else "未知"

let private status = function
    | "Running" -> "运行中" | "Starting" -> "启动中" | "Queued" -> "排队中"
    | "WaitingApproval" -> "等待审批" | "WaitingChildren" -> "等待子任务"
    | "Warm" -> "保温" | "Dormant" -> "已回收" | "Faulted" | "Failed" -> "故障"
    | "Stopping" -> "停止中" | other -> other

let private agents (p: Theme.Palette) directory state dispatch =
    let children = state.Agents |> List.groupBy (fun a -> Option.ofObj a.ParentId) |> Map.ofList
    let rec branch depth (a: AgentObservation) =
        [ StackPanel.create [
              StackPanel.spacing 4.
              StackPanel.margin (Thickness(float depth * 14., 6., 0., 6.))
              StackPanel.children [
                  text p.Text (sprintf "%s%s  ·  %s" (if depth = 0 then "" else "↳ ") (name directory a.SessionId) (status a.State))
                  match a.Worker with
                  | null -> text p.Muted "进程信息未采集"
                  | w ->
                      let beat = if w.Heartbeat.HasValue then w.Heartbeat.Value.ToLocalTime().ToString("HH:mm:ss") else "未知"
                      text p.TextSecondary (sprintf "PID %d   ·   代次 %d   ·   CPU %d ms   ·   私有内存 %d MiB   ·   心跳 %s"
                          w.Pid w.Epoch w.CpuMs (w.PrivateBytes / 1048576L) beat)
                  text p.Muted (sprintf "耗时 %s ms   ·   Token %s   ·   后台 %d   ·   MCP 已连接 %s   ·   待审批 %d"
                      (show a.ElapsedMs) (show a.Tokens) a.Background (show a.Connected) a.Approvals)
                  group [
                      button dispatch "查看证据" (Inspect a.SessionId)
                      button dispatch (if a.Approvals > 0 then "去审批" else "打开对话") (Visit a.SessionId)
                      if a.Active then button dispatch "停止本轮" (Stop a.SessionId)
                  ]
              ]
          ] |> iview
          for child in Map.tryFind (Some a.SessionId) children |> Option.defaultValue [] do
              yield! branch (depth + 1) child ]
    let ids = state.Agents |> List.map _.SessionId |> Set.ofList
    [ match state.Sampled with
      | None -> text p.Warning "暂时无法获取监控数据"
      | Some stamp ->
          text p.Muted ("本机采样  ·  " + stamp.ToString("HH:mm:ss"))
          if state.Agents.IsEmpty then text p.TextSecondary "暂无活动进程或故障"
          for row in state.Agents do
              if Option.ofObj row.ParentId |> Option.forall (ids.Contains >> not) then yield! branch 0 row ]

let private evidence (p: Theme.Palette) directory state dispatch =
    let link id =
        let section =
            match id with
            | "gateway.workers" -> Some "查看证据"
            | _ when id.StartsWith("troubleshooting.", StringComparison.Ordinal) -> Some "只读检查"
            | _ -> None
        button dispatch ("Wiki · " + id) (OpenArticle(id, section))
    [ match state.Focus with
      | None -> text p.Muted "选择对话查看只读诊断。"
      | Some id ->
          group [ text p.Text (name directory id); button dispatch "刷新证据" (Inspect id) ]
          for snapshot in state.Evidence do
              let facts =
                  match snapshot.State with
                  | "not-collected" -> "未采集" | "denied" -> "无权访问或已限频"
                  | "query-failed" -> "查询失败" | "stale" -> "样本过期，无法确认"
                  | _ when snapshot.Facts.Length = 0 -> "暂无记录"
                  | _ -> String.concat " · " snapshot.Facts
              let label =
                  match snapshot.Area with
                  | "recent-errors" -> "近期错误" | "current-turn" -> "本轮" | "current-worker" -> "执行进程"
                  | "current-session" -> "对话" | "mcp" -> "MCP" | "provider" -> "提供商"
                  | "gateway" -> "Gateway" | _ -> "产品"
              text p.TextSecondary (sprintf "%s  %s  ·  %s" (snapshot.ObservedAt.ToLocalTime().ToString("HH:mm:ss")) label facts)
              match Option.ofObj snapshot.WikiId with
              | Some id -> link id
              | None -> ()
          match state.Result with
          | Some result -> text p.Text result
          | None -> ()
          match state.Proposal with
          | None ->
              for label, action, target in state.Targets do
                  button dispatch ("查看修复方案 · " + label) (Propose(action, target))
          | Some proposal ->
              heading p "确认单次修复"
              text p.Text (sprintf "%s · %s · 代次 %d" proposal.Action proposal.Target proposal.Epoch)
              text p.Muted ("版本：" + proposal.Version + " · 有效至 " + proposal.Expires.ToLocalTime().ToString("HH:mm:ss"))
              text p.TextSecondary ("依据：" + String.concat " · " proposal.Evidence.Facts)
              text p.Text proposal.Impact
              text p.TextSecondary ("替代方案：" + proposal.Alternative)
              text p.TextSecondary ("复查标准：" + proposal.Criterion)
              group [ button dispatch "拒绝" (Decide(proposal.Id, false))
                      button dispatch "仅批准此次操作" (Decide(proposal.Id, true)) ] ]

let private wiki (p: Theme.Palette) state dispatch =
    let edition = WikiCatalog.Current.Manifest
    [ text p.Muted (sprintf "本地版本 %s · %s" edition.ProductVersion edition.Language)
      TextBox.create [
          TextBox.classes [ "field-input" ]
          TextBox.placeHolderText "搜索用法、症状或错误码"
          automationName<TextBox> "搜索离线 Wiki"
          TextBox.text state.Query
          TextBox.onTextChanged (Search >> dispatch)
      ] |> iview
      if state.Query.Trim() <> "" && state.Hits.IsEmpty then text p.Muted "未找到匹配的文章"
      for hit in state.Hits do
          button dispatch hit.Title (OpenArticle(hit.Id, Option.ofObj hit.Section))
          text p.Muted hit.Summary
      match state.Article with
      | None -> ()
      | Some article ->
          heading p article.Title
          button dispatch "阅读全文" (OpenArticle(article.Id, None))
          for line in article.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries) do
              if line.StartsWith("## ") then heading p (line.Substring 3)
              elif not (line.StartsWith("# ") || line.StartsWith("> ")) then text p.TextSecondary line ]

let content p directory state dispatch =
    [ sectionCard p "活动进程与对话" (agents p directory state dispatch)
      sectionCard p "当前运行证据" (evidence p directory state dispatch)
      sectionCard p "官方 Wiki 说明" (wiki p state dispatch) ]
