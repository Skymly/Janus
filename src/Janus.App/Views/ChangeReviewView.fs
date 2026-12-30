module Janus.App.ChangeReviewView

open Avalonia
open Avalonia.Controls
open Avalonia.FuncUI.DSL
open Avalonia.FuncUI.Types
open Avalonia.Layout
open Avalonia.Media
open Janus.Ahp
open Janus.App.Design.Controls
open Janus.App.ShellModel

let private label (p:Theme.Palette) text =
    TextBlock.create [
        TextBlock.text text
        TextBlock.textWrapping TextWrapping.Wrap
        TextBlock.fontSize Theme.typeScaleCaption.Size
        TextBlock.foreground p.TextSecondary
    ] |> iview

let private action (text:string) (msg: Msg) dispatch =
    Button.create [
        Button.classes [ "btn-ghost" ]
        Button.content text
        Button.fontSize Theme.typeScaleCaption.Size
        Button.padding (Thickness(6.,3.))
        automationName<Button> text
        Button.onClick ((fun _ -> dispatch msg), SubPatchOptions.OnChangeOf msg)
    ] |> iview

let private fileCard (model: Model) (p: Theme.Palette) dispatch key path (stats: DiffView.DiffStats) details =
    let expanded = List.contains key model.Workbench.ExpandedPatches
    Border.create [
        Border.background p.SurfaceRaised
        Border.borderBrush p.BorderHairline
        Border.borderThickness (Thickness 1.)
        Border.cornerRadius Theme.RadiusMd
        Border.padding 8.
        Border.child (
            StackPanel.create [
                StackPanel.spacing 6.
                StackPanel.children (
                    [ Button.create [
                          Button.horizontalAlignment HorizontalAlignment.Stretch
                          Button.horizontalContentAlignment HorizontalAlignment.Stretch
                          Button.classes [ "btn-ghost" ]
                          Button.padding (Thickness(4., 3.))
                          automationName<Button> ("审阅 " + path)
                          Control.tip path
                          Button.onClick ((fun _ -> dispatch (TogglePatch key)), SubPatchOptions.OnChangeOf key)
                          Button.content (
                              Grid.create [
                                  Grid.columnDefinitions "*,Auto,Auto"
                                  Grid.children [
                                      TextBlock.create [
                                          Grid.column 0
                                          TextBlock.text path
                                          TextBlock.foreground p.Text
                                          TextBlock.fontFamily Theme.mono
                                          TextBlock.fontSize Theme.typeScaleCaption.Size
                                          TextBlock.textTrimming TextTrimming.CharacterEllipsis
                                          TextBlock.verticalAlignment VerticalAlignment.Center
                                      ]
                                      DiffView.badge p stats |> View.withAttrs [ Grid.column 1 ]
                                      Icons.viewSized 12. (if expanded then Icons.chevronDown else Icons.forward) |> View.withAttrs [ Grid.column 2 ]
                                  ]
                              ]
                          )
                      ] |> iview ] @ (if expanded then details() else []))
            ]
        )
    ] |> View.withKey key |> iview

let view (model: Model) (p: Theme.Palette) dispatch (session: Session) =
    let snapshot = model.Client.Snapshot
    let rows = Inspector.files snapshot session.Id
    let groups = rows |> List.groupBy _.Path
    let historyKey path = session.Id + ":history:" + path
    let turns =
        snapshot.ContributorsFor session.Id
        |> List.collect (fun owner ->
            let prefix = if owner.Id = session.Id then "" else "子代理 " + owner.Title + " · "
            owner.Turns |> List.mapi (fun i t -> (owner.Id,t.Id), prefix + sprintf "第 %d 轮" (i+1)))
        |> Map.ofList
    let historical =
        groups |> List.map (fun (path, files) ->
            fileCard model p dispatch (historyKey path) path (Inspector.diffTotals files) (fun () ->
                files |> List.collect (fun f ->
                    let origin = Map.tryFind (f.SessionId,f.TurnId) turns |> Option.defaultValue "历史"
                    [ label p (sprintf "%s · FileChange · 已应用  %s" origin (DiffView.formatStats (DiffView.stats f.Patch)))
                      DiffView.render p f.Patch ])))
    let net =
        match WorkbenchActions.currentReview model session.Id with
        | Some review ->
            [ if review.ExistingRecorded.HasValue then
                  label p (sprintf "历史路径中现存 %d 个" review.ExistingRecorded.Value)
              if review.SnapshotPending then
                  label p "起点仅保存在内存中。请检查本地数据目录是否可写，恢复后重新核对以保存起点。"
              if not review.BaselineKnown then
                  label p (Inspector.workspaceReviewIssue review.Issue)
              else
                  label p (sprintf "相对首轮开始前 · %d 个路径有净变化 · 来源未归因" review.Changes.Length)
                  if review.Partial then label p "仅显示可核对的文本范围，部分文件或补丁已省略。"
                  for file in review.Changes do
                      let kind = match file.Kind with "added" -> "新增" | "deleted" -> "删除" | _ -> "修改"
                      let name = kind + " · " + file.Path
                      if System.String.IsNullOrEmpty file.Patch then
                          label p (name + " · 无完整补丁，行数未知")
                      else
                          let stats : DiffView.DiffStats = { Added=file.Added; Removed=file.Removed; Partial=false }
                          fileCard model p dispatch (session.Id+":net:"+file.Path) name stats
                              (fun () -> [ DiffView.render p file.Patch ]) ]
        | _ ->
            match Inspector.finalReview session with
            | Some summary -> [label p ("本轮收尾时 · " + summary)]
            | None -> [label p "尚未核对磁盘。缺少起点时仅核对历史路径是否存在。"]
    let netSummary =
        Border.create [
            Border.background p.SurfaceRaised
            Border.borderBrush p.BorderHairline
            Border.borderThickness (Thickness 1.)
            Border.cornerRadius Theme.RadiusMd
            Border.padding (Thickness(10., 8.))
            Border.child (
                StackPanel.create [
                    StackPanel.spacing 6.
                    StackPanel.children (
                        [ if model.Workbench.Reviewing |> Option.exists (fun (scope,_) -> scope.SessionId = session.Id) then
                              label p "正在核对工作区…"
                          else
                              subtleButton "核对工作区" [
                                  Button.content (Icons.labelSized 12. Icons.refresh "核对工作区")
                                  Button.fontSize Theme.typeScaleCaption.Size
                                  Button.horizontalAlignment HorizontalAlignment.Left
                                  Button.padding (Thickness(10., 4.))
                                  Button.onClick ((fun _ -> dispatch (RefreshWorkspaceReview session.Id)), SubPatchOptions.OnChangeOf session.Id)
                              ] |> iview ]
                        @ net)
                ])
        ] |> iview
    [ netSummary
      let source = if rows |> List.exists (fun f -> f.SessionId <> session.Id) then "历史（含子代理）" else "历史"
      DockPanel.create [
          DockPanel.margin (Thickness(2., 4., 2., 0.))
          DockPanel.children [
              if not rows.IsEmpty then
                  StackPanel.create [
                      DockPanel.dock Dock.Right
                      StackPanel.orientation Orientation.Horizontal
                      StackPanel.spacing 4.
                      StackPanel.children [
                          action "全部展开" (ExpandAllPatches (groups |> List.map (fst >> historyKey))) dispatch
                          action "收起" CollapseAllPatches dispatch
                      ]
                  ] |> iview
              TextBlock.create [
                  TextBlock.text (sprintf "%s涉及 %d 个路径 · %d 条逐轮记录" source groups.Length rows.Length)
                  TextBlock.textWrapping TextWrapping.Wrap
                  TextBlock.fontSize Theme.typeScaleCaption.Size
                  TextBlock.foreground p.TextSecondary
                  TextBlock.verticalAlignment VerticalAlignment.Center
              ] |> iview
          ]
      ] |> iview
      if not rows.IsEmpty then
          label p ("历史补丁合计 " + DiffView.formatStats (Inspector.diffTotals rows) + " · 旧记录可能仅含末次编辑")
          label p "脚本和外部保存可能改变同一路径。历史补丁与当前净差异分开核对，路径相同也无法确认作者。"
      yield! historical ]
