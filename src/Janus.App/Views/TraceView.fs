module Janus.App.TraceView

open System
open System.Text.Json
open Avalonia
open Avalonia.Controls
open Avalonia.Controls.Primitives
open Avalonia.FuncUI.DSL
open Avalonia.FuncUI.Builder
open Avalonia.FuncUI.VirtualDom
open Avalonia.VisualTree
open Avalonia.Threading
open Avalonia.FuncUI.Types
open Avalonia.Layout
open Avalonia.Media
open Janus.Ahp
open Janus.App.Design.Controls
open Janus.App.ShellModel

let isCustomizationItem (item: Item) =
    match item with
    | ToolCall(_, server, _, _, _, _) ->
        String.Equals(server, "customizations", StringComparison.OrdinalIgnoreCase)
    | _ -> false

let isTraceItem (item: Item) =
    match item with
    | Reasoning _
    | CommandExecution _
    | FileChange _
    | ToolCall _
    | ModelAttempt _
    | Compaction _
    | Approval _ -> true
    | UserMessage _
    | AgentMessage _
    | Plan _ -> false

let matchesFilter (filter: TraceFilter) (item: Item) =
    if not (isTraceItem item) then
        false
    else
        match filter with
        | AllTrace -> true
        | ReasoningTrace ->
            match item with
            | Reasoning _ | Compaction _ | ModelAttempt _ -> true
            | _ -> false
        | CommandTrace ->
            match item with
            | CommandExecution _ -> true
            | _ -> false
        | FileTrace ->
            match item with
            | FileChange _ -> true
            | _ -> false
        | ToolTrace ->
            match item with
            | ToolCall _ -> true
            | _ -> false
        | ApprovalTrace ->
            match item with
            | Approval _ -> true
            | _ -> false
        | CustomizationTrace ->
            isCustomizationItem item

let filterDefinitions : (TraceFilter * string) list =
    [ AllTrace, "全部"
      ReasoningTrace, "推理"
      CommandTrace, "命令"
      FileTrace, "文件变更"
      ToolTrace, "工具 / MCP"
      ApprovalTrace, "审批"
      CustomizationTrace, "Customizations" ]

let filterCount (session: Session) (filter: TraceFilter) : int =
    session.Turns
    |> List.sumBy (fun turn ->
        turn.Items
        |> List.filter (matchesFilter filter)
        |> List.length)

let private categoryLabel (item: Item) =
    match item with
    | ModelAttempt _ -> "模型请求"
    | Reasoning _ -> "推理"
    | CommandExecution _ -> "命令"
    | FileChange _ -> "文件变更"
    | ToolCall _ when isCustomizationItem item -> "Customizations"
    | ToolCall _ -> "工具 / MCP"
    | Approval _ -> "审批"
    | Compaction _ -> "压缩上下文"
    | _ -> ""

let private categoryGlyph (item: Item) =
    match item with
    | Reasoning _ -> Icons.bolt
    | CommandExecution _ -> Icons.terminal
    | FileChange _ -> Icons.changes
    | ToolCall _ when isCustomizationItem item -> Icons.settings
    | ToolCall _ -> Icons.modeGlyph
    | Approval _ -> Icons.check
    | Compaction _ -> Icons.plan
    | _ -> Icons.ring

let private statusBrush (p: Theme.Palette) (status: string) : IBrush =
    match status with
    | "Running" | "InProgress" -> p.RunningDot :> IBrush
    | "Pending" | "Unverified" -> p.Warning :> IBrush
    | "Failed" | "Declined" -> p.Danger :> IBrush
    | "Completed" | "Applied" | "Accepted" | "AcceptedForSession" | "AcceptedForTurn" | "ThreadGrant" | "TurnGrant" | "ModeGrant" | "FullAccess" | "AutoApproved" | "AssistApproved" -> p.Success :> IBrush
    | _ -> p.Muted :> IBrush

let private approvalDecisionDetail (status: ApprovalStatus) =
    match status with
    | ApprovalStatus.Pending -> "待审批 (Pending)"
    | ApprovalStatus.Accepted -> "已允许一次 (Accepted)"
    | ApprovalStatus.AcceptedForTurn -> "本轮已允许同类操作"
    | ApprovalStatus.SessionGrant -> "复用对话授权"
    | ApprovalStatus.TurnGrant -> "复用本轮授权"
    | ApprovalStatus.ModeGrant -> "模式默认授权"
    | ApprovalStatus.FullAccess -> "完全访问"
    | ApprovalStatus.AcceptedForSession -> "已在此对话中允许 (AcceptedForSession)"
    | ApprovalStatus.AutoApproved -> "自动审批策略放行 (AutoApproved)"
    | ApprovalStatus.AssistApproved -> "辅助审批放行 (AssistApproved)"
    | ApprovalStatus.Declined -> "已拒绝 (Declined)"

let private copyPayload (item: Item) =
    match item with
    | CommandExecution(_, command, _, output) ->
        if String.IsNullOrWhiteSpace output then command else command + "\n" + output
    | ModelAttempt(_,_,data,_,summary) -> summary + "\n" + data
    | ToolCall(_, server, name, arguments, _, output) ->
        let header = server + "/" + name
        let parts =
            [ yield header
              if not (String.IsNullOrWhiteSpace arguments) then yield arguments
              if not (String.IsNullOrWhiteSpace output) then yield output ]
        String.concat "\n" parts
    | FileChange(_, path, patch, _) ->
        if String.IsNullOrWhiteSpace patch then path else patch
    | Reasoning(_, text) -> text
    | Approval(_, _, kind, summary, status) ->
        sprintf "[%s] %s · %s" kind (approvalDecisionDetail status) summary
    | Compaction(_, summary, _) -> summary
    | _ -> Item.text item

let private monoBlock (p: Theme.Palette) (label: string option) (text: string) (maxH: float) =
    Border.create [
        Border.background p.CodeBg
        Border.borderBrush p.BorderHairline
        Border.borderThickness (Thickness 1.)
        Border.cornerRadius Theme.RadiusSm
        Border.padding (Thickness(10., 8.))
        Border.child (
            StackPanel.create [
                StackPanel.spacing 4.
                StackPanel.children [
                    match label with
                    | Some lbl ->
                        TextBlock.create [
                            TextBlock.text lbl
                            TextBlock.foreground p.Muted
                            TextBlock.fontSize Theme.typeScaleMicro.Size
                            TextBlock.fontWeight FontWeight.Medium
                        ]
                        |> iview
                    | None -> ()
                    ScrollViewer.create [
                        ScrollViewer.maxHeight maxH
                        ScrollViewer.horizontalScrollBarVisibility ScrollBarVisibility.Auto
                        ScrollViewer.verticalScrollBarVisibility ScrollBarVisibility.Auto
                        ScrollViewer.content (
                            SelectableTextBlock.create [
                                SelectableTextBlock.text text
                                SelectableTextBlock.fontFamily Theme.mono
                                SelectableTextBlock.fontSize Theme.typeScaleMono.Size
                                SelectableTextBlock.foreground p.TextSecondary
                            ]
                        )
                    ]
                    |> iview
                ]
            ]
        )
    ]
    |> iview

let private renderTraceItem (p: Theme.Palette) dispatch actionable frame (item: Item) =
    let surface = Item.surface item
    let payload = copyPayload item
    let status = if ItemView.approvalExpired item actionable then "Not active" else TurnActivity.displayStatus surface
    let statusLabel = ItemView.statusText status
    let titleText =
        match item with
        | CommandExecution(_, cmd, _, _) -> cmd
        | FileChange(_, path, _, _) -> path
        | ModelAttempt(_, _, _, _, summary) -> summary
        | ToolCall(_, server, name, _, _, _) -> server + "/" + name
        | Approval(_, _, kind, summary, _) ->
            if String.IsNullOrWhiteSpace kind then summary else kind + " · " + summary
        | Reasoning _ -> "模型推理"
        | Compaction(_, _, throughTurnId) ->
            if String.IsNullOrWhiteSpace throughTurnId then "上下文压缩"
            else "上下文压缩（截至 " + throughTurnId + "）"
        | _ -> surface.Title

    let bodyViews : IView list =
        match item with
        | CommandExecution(_, _, _, output) ->
            if String.IsNullOrWhiteSpace output then []
            else [ monoBlock p (Some "输出") output 260. ]
        | ModelAttempt(_,_,data,_,_) ->
            let cache = TurnActivity.cacheDetail data
            [ if not (String.IsNullOrEmpty cache) then
                  yield TextBlock.create [
                      TextBlock.text cache
                      TextBlock.textWrapping TextWrapping.Wrap
                      TextBlock.foreground p.TextSecondary
                      TextBlock.fontSize Theme.typeScaleCaption.Size
                  ] |> iview
              yield monoBlock p (Some "尝试与用量") data 180. ]
        | ToolCall(_, _, _, arguments, _, output) ->
            [ if not (String.IsNullOrWhiteSpace arguments) then
                  yield monoBlock p (Some "参数 (JSON)") arguments 180.
              if not (String.IsNullOrWhiteSpace output) then
                  yield monoBlock p (Some "输出") output 260. ]
        | FileChange(_, _, patch, _) ->
            [ DiffView.render p patch ]
        | Approval(_, approvalId, kind, summary, status) ->
            [ StackPanel.create [
                  StackPanel.spacing 4.
                  StackPanel.children [
                      TextBlock.create [
                          TextBlock.text (if ItemView.approvalExpired item actionable then "已失效" else approvalDecisionDetail status)
                          TextBlock.foreground (statusBrush p (if ItemView.approvalExpired item actionable then "Not active" else string status))
                          TextBlock.fontSize Theme.typeScaleCaption.Size
                          TextBlock.fontWeight FontWeight.Medium
                      ]
                      if not (String.IsNullOrWhiteSpace summary) then
                          SelectableTextBlock.create [
                              SelectableTextBlock.text summary
                              SelectableTextBlock.foreground p.TextSecondary
                              SelectableTextBlock.fontSize Theme.typeScaleCaption.Size
                              SelectableTextBlock.textWrapping TextWrapping.Wrap
                          ]
                      TextBlock.create [
                          TextBlock.text (sprintf "审批 ID：%s · 类型：%s" approvalId kind)
                          TextBlock.foreground p.Muted
                          TextBlock.fontFamily Theme.mono
                          TextBlock.fontSize Theme.typeScaleMicro.Size
                      ]
                  ]
              ]
              |> iview ]
        | Reasoning(_, text)
        | Compaction(_, text, _) ->
            if String.IsNullOrWhiteSpace text then []
            else
                [ Border.create [
                      Border.borderBrush p.LineStrong
                      Border.borderThickness (Thickness(2., 0., 0., 0.))
                      Border.padding (Thickness(10., 2., 0., 2.))
                      Border.child (
                          SelectableTextBlock.create [
                              SelectableTextBlock.text text
                              SelectableTextBlock.foreground p.TextSecondary
                              SelectableTextBlock.fontSize Theme.typeScaleCaption.Size
                              SelectableTextBlock.lineHeight 18.
                              SelectableTextBlock.textWrapping TextWrapping.Wrap
                          ]
                      )
                  ]
                  |> iview ]
        | _ -> []

    Border.create [
        Border.background p.SurfaceRaised
        Border.borderBrush p.BorderHairline
        Border.borderThickness (Thickness 1.)
        Border.cornerRadius Theme.RadiusMd
        Border.padding (Thickness(12., 10.))
        Border.child (
            StackPanel.create [
                StackPanel.spacing 8.
                StackPanel.children (
                    [ DockPanel.create [
                          DockPanel.children [
                              Button.create [
                                  DockPanel.dock Dock.Right
                                  Button.classes [ "btn-ghost" ]
                                  Button.content "复制"
                                  Button.fontSize Theme.typeScaleMicro.Size
                                  Button.padding (Thickness(7., 2.))
                                  Design.Controls.automationName<Button> ("复制轨迹输出 · " + surface.Id)
                                  Button.onClick ((fun _ -> dispatch (CopyText payload)), SubPatchOptions.OnChangeOf payload)
                              ]
                              match frame with
                              | Some (OpenFrame(_,_,id) as action) ->
                                  Button.create [
                                      DockPanel.dock Dock.Right
                                      Button.classes [ "btn-ghost" ]
                                      Button.content "查看验收原图"
                                      Design.Controls.automationName<Button> ("查看验收原图 · " + id)
                                      Button.onClick ((fun _ -> dispatch action), SubPatchOptions.OnChangeOf action)
                                  ]
                              | _ -> ()
                              if statusLabel <> "" then
                                  TextBlock.create [
                                      DockPanel.dock Dock.Right
                                      TextBlock.text statusLabel
                                      TextBlock.foreground (statusBrush p status)
                                      TextBlock.fontSize Theme.typeScaleMicro.Size
                                      TextBlock.fontWeight FontWeight.Medium
                                      TextBlock.margin (Thickness(8., 0., 8., 0.))
                                      TextBlock.verticalAlignment VerticalAlignment.Center
                                  ]
                              match item with
                              | FileChange(_, _, patch, _) ->
                                  DiffView.badge p (DiffView.stats patch)
                                  |> View.withAttrs [ DockPanel.dock Dock.Right ]
                              | _ -> ()
                              Grid.create [
                                  Grid.columnDefinitions "Auto,Auto,*"
                                  Grid.columnSpacing 6.
                                  Grid.verticalAlignment VerticalAlignment.Center
                                  Grid.children [
                                      Icons.viewSemanticSized 13. (categoryGlyph item) (statusBrush p status)
                                      TextBlock.create [
                                          Grid.column 1
                                          TextBlock.text (categoryLabel item)
                                          TextBlock.foreground p.Muted
                                          TextBlock.fontSize Theme.typeScaleMicro.Size
                                          TextBlock.fontWeight FontWeight.SemiBold
                                          TextBlock.verticalAlignment VerticalAlignment.Center
                                      ]
                                      SelectableTextBlock.create [
                                          Grid.column 2
                                          SelectableTextBlock.text titleText
                                          SelectableTextBlock.foreground p.Text
                                          SelectableTextBlock.fontFamily (
                                              match item with
                                              | CommandExecution _ | FileChange _ | ToolCall _ -> Theme.mono
                                              | _ -> Theme.ui)
                                          SelectableTextBlock.fontSize Theme.typeScaleCaption.Size
                                          SelectableTextBlock.fontWeight FontWeight.Medium
                                          SelectableTextBlock.textWrapping TextWrapping.Wrap
                                          SelectableTextBlock.verticalAlignment VerticalAlignment.Center
                                      ]
                                  ]
                              ]
                          ]
                      ]
                      |> iview ]
                    @ bodyViews)
            ]
        )
    ]
    |> View.withKey ("trace:" + surface.Id)
    |> iview

let private renderTurnGroup (p: Theme.Palette) dispatch frame (index: int) (turn: Turn) (items: Item list) =
    let promptPreview =
        Conversation.firstUserText turn
        |> Option.map (fun s ->
            let single = s.Replace("\r", "").Replace("\n", " ").Trim()
            if single.Length > 72 then single.Substring(0, 72) + "…" else single)
        |> Option.defaultValue ""
    let turnStatusLabel =
        match turn.Status with
        | InProgress -> "执行中"
        | Completed -> "已完成"
        | Failed -> "失败"
        | Aborted -> "已停止"
    let usageTag =
        match turn.Usage with
        | Some u ->
            let totalTok = u.InputTokens + u.OutputTokens
            let parts =
                [ if u.Iterations > 0 then yield sprintf "%d 步" u.Iterations
                  let attempts = TurnActivity.attempts turn
                  if not attempts.IsEmpty then yield sprintf "%d 次尝试" attempts.Length
                  if totalTok > 0L then yield TaskBoardCard.formatTokens totalTok + " tok"
                  if u.ElapsedMs >= 1000L then yield TaskBoardCard.formatElapsed u.ElapsedMs ]
            String.concat " · " parts
        | None -> ""
    StackPanel.create [
        StackPanel.spacing 8.
        StackPanel.margin (Thickness(0., 0., 0., 14.))
        StackPanel.children (
            [ DockPanel.create [
                  DockPanel.margin (Thickness(2., 0., 2., 2.))
                  DockPanel.children [
                      TextBlock.create [
                          DockPanel.dock Dock.Right
                          TextBlock.text (if usageTag = "" then turnStatusLabel else usageTag + " · " + turnStatusLabel)
                          TextBlock.foreground p.Muted
                          TextBlock.fontSize Theme.typeScaleMicro.Size
                          TextBlock.verticalAlignment VerticalAlignment.Center
                      ]
                      Grid.create [
                          Grid.columnDefinitions "Auto,*"
                          Grid.columnSpacing 8.
                          Grid.verticalAlignment VerticalAlignment.Center
                          Grid.children [
                              TextBlock.create [
                                  TextBlock.text (sprintf "第 %d 轮" (index + 1))
                                  TextBlock.foreground p.TextSecondary
                                  TextBlock.fontSize Theme.typeScaleCaption.Size
                                  TextBlock.fontWeight FontWeight.SemiBold
                                  TextBlock.verticalAlignment VerticalAlignment.Center
                              ]
                              if promptPreview <> "" then
                                  TextBlock.create [
                                      Grid.column 1
                                      TextBlock.text promptPreview
                                      TextBlock.foreground p.Muted
                                      TextBlock.fontSize Theme.typeScaleCaption.Size
                                      TextBlock.maxLines 1
                                      TextBlock.textTrimming TextTrimming.CharacterEllipsis
                                      TextBlock.verticalAlignment VerticalAlignment.Center
                                  ]
                          ]
                      ]
                  ]
              ]
              |> iview
              match turn.Usage |> Option.bind TaskBoard.timingDetail with
              | Some detail ->
                  TextBlock.create [
                      TextBlock.text detail
                      TextBlock.textWrapping TextWrapping.Wrap
                      TextBlock.foreground p.Muted
                      TextBlock.fontSize Theme.typeScaleMicro.Size
                  ] |> iview
              | None -> () ]
            @ (items |> List.map (renderTraceItem p dispatch (turn.Status = InProgress) frame)))
    ]
    |> View.withKey ("trace-turn:" + turn.Id)
    |> iview

type Entry =
    { Key: string
      Header: (int * Turn) option
      Actionable: bool
      Frame: Msg option
      Item: Item }

let private frameAction session turn = function
    | ToolCall(id,"janus.checks","Frame",data,CommandStatus.Completed,_) when id.EndsWith(":frame",StringComparison.Ordinal) ->
        try
            use json = JsonDocument.Parse data
            match json.RootElement.TryGetProperty("ArtifactId") with
            | true, value when value.ValueKind = JsonValueKind.String ->
                let key = nonNull (value.GetString())
                if fst (Guid.TryParseExact(key,"N")) then Some(OpenFrame(session,turn,key)) else None
            | _ -> None
        with
        | :? InvalidOperationException | :? JsonException -> None
    | _ -> None

let entries (session: Session) activeFilter =
    [| for index,turn in List.indexed session.Turns do
           let mutable first = true
           for item in turn.Items do
               if matchesFilter activeFilter item then
                   yield { Key = turn.Id + ":" + Item.id item
                           Header = if first then Some(index,turn) else None
                           Actionable = turn.Status = InProgress
                           Frame = frameAction session.Id turn.Id item
                           Item = item }
                   first <- false |]

let private template p dispatch =
    Templates.FuncDataTemplate<Entry>(fun entry _ ->
        // A recycled container briefly has null content before it gets its new row.
        if isNull (box entry) then null
        else
            match entry.Header with
            | Some(index,turn) -> renderTurnGroup p dispatch entry.Frame index turn [entry.Item] |> VirtualDom.create
            | None -> renderTraceItem p dispatch entry.Actionable entry.Frame entry.Item |> VirtualDom.create)

type Projection =
    { Palette: Theme.Palette
      Dispatch: Msg -> unit
      Records: Entry array }

// Updating ItemsSource on every streamed token would reset the virtualizing panel's
// extent and realized range. Retain unchanged entries and mutate only affected rows.
type TraceList() =
    inherit ListBox()
    static let entriesProperty = AvaloniaProperty.Register<TraceList, Projection option>("Projection", None)
    let mutable previous = None
    static member EntriesProperty = entriesProperty
    override _.StyleKeyOverride = typeof<ListBox>
    override this.OnPropertyChanged(change) =
        base.OnPropertyChanged(change)
        match change.Property = entriesProperty, this.GetValue entriesProperty with
        | true, Some state ->
            // Replacing the template resets all ListBox containers, including the reading anchor.
            match previous with
            | Some (palette,send) when obj.ReferenceEquals(palette,state.Palette) && obj.ReferenceEquals(send,state.Dispatch) -> ()
            | _ ->
                this.ItemTemplate <- template state.Palette state.Dispatch
                previous <- Some(state.Palette,state.Dispatch)
            let next = state.Records
            let rows = this.Items
            for i in rows.Count-1 .. -1 .. next.Length do rows.RemoveAt i
            for i in 0 .. next.Length-1 do
                if i >= rows.Count then rows.Add next[i] |> ignore
                else
                    let old = nonNull rows[i] :?> Entry
                    if old <> next[i] then rows[i] <- next[i]
        | true, None -> this.Items.Clear()
        | _ -> ()

let private virtualRows key (p: Theme.Palette) dispatch (entries: Entry array) =
    let attach (table: ListBox) =
        let scroll = table.GetVisualDescendants() |> Seq.pick (function :? ScrollViewer as s -> Some s | _ -> None)
        let cache = ConversationViewport.positions table
        let rows () =
            table.GetRealizedContainers()
            |> Seq.choose (fun row ->
                match table.ItemFromContainer row with
                | :? Entry as entry -> Some(entry.Key,row)
                | _ -> None)
        let remember () =
            if scroll.Viewport.Height > 0. && scroll.IsEffectivelyVisible then
                cache[key] <- ConversationViewport.capture scroll (rows())
        let mutable restoring = false
        let restore () =
            match cache.TryGetValue key with
            | true, position when not restoring ->
                restoring <- true
                if not position.Following then
                    table.Items |> Seq.cast<Entry> |> Seq.tryFindIndex (fun e -> Some e.Key = position.Anchor)
                    |> Option.iter (fun i -> table.ScrollIntoView i)
                // ScrollIntoView realizes the anchor on the next arrange. Only then can
                // we restore the fraction of its (variable) height above the viewport.
                Dispatcher.UIThread.Post((fun () ->
                    if table.IsAttachedToVisualTree() then
                        ConversationViewport.restore scroll position (rows())
                    restoring <- false),DispatcherPriority.Loaded)
            | false, _ -> remember()
            | _ -> ()
        restore()
        table.PropertyChanged.Add(fun change ->
            if change.Property = TraceList.EntriesProperty && cache.ContainsKey key && cache[key].Following then restore())
        table.SizeChanged.Add(fun e ->
            if e.NewSize.Width <> e.PreviousSize.Width && table.IsEffectivelyVisible then restore())
        scroll.ScrollChanged.Add(fun e ->
            if scroll.IsEffectivelyVisible && not restoring then
                if e.ExtentDelta.Y <> 0. && e.OffsetDelta.Y = 0. && cache.ContainsKey key && cache[key].Following then
                    scroll.ScrollToEnd()
                else remember())
    ViewBuilder.Create<TraceList> [
        ListBox.background p.CanvasBg
        ListBox.borderThickness (Thickness 0.)
        ListBox.maxWidth 808.
        ListBox.horizontalAlignment HorizontalAlignment.Stretch
        AttrBuilder<TraceList>.CreateProperty(
            TraceList.EntriesProperty, Some { Palette=p; Dispatch=dispatch; Records=entries }, ValueNone)
        automationName<TraceList> "轨迹明细"
    ]
    |> View.withKey key
    |> View.withOutlet (fun list ->
        let mutable initialized = false
        list.Loaded.Add(fun _ ->
            if not initialized then
                initialized <- true
                attach list))
    |> iview

let view (model: Model) (p: Theme.Palette) dispatch (selected: Session option) : IView =
    match selected with
    | None ->
        Border.create [
            Border.horizontalAlignment HorizontalAlignment.Center
            Border.verticalAlignment VerticalAlignment.Center
            Border.child (
                TextBlock.create [
                    TextBlock.text "尚未选择对话"
                    TextBlock.foreground p.Muted
                    TextBlock.fontSize Theme.typeScaleBody.Size
                ]
            )
        ]
        |> iview
    | Some session ->
        let activeFilter = model.Timeline.TraceFilter
        let filterBar =
            Border.create [
                DockPanel.dock Dock.Top
                Border.background p.CanvasBg
                Border.borderBrush p.BorderHairline
                Border.borderThickness (Thickness(0., 0., 0., 1.))
                Border.padding (Thickness(18., 8.))
                Border.child (
                    WrapPanel.create [
                        WrapPanel.orientation Orientation.Horizontal
                        WrapPanel.itemSpacing 6.
                        WrapPanel.lineSpacing 6.
                        WrapPanel.children [
                            for filter, label in filterDefinitions do
                                let count = filterCount session filter
                                let isActive = activeFilter = filter
                                let display = if count > 0 then sprintf "%s %d" label count else label
                                navRowButton isActive ("轨迹筛选 · " + label) [
                                    Button.content display
                                    Button.fontSize Theme.typeScaleCaption.Size
                                    Button.fontWeight (if isActive then FontWeight.SemiBold else FontWeight.Normal)
                                    Button.padding (Thickness(9., 4.))
                                    Button.cornerRadius Theme.RadiusSm
                                    Button.onClick ((fun _ -> dispatch (SetTraceFilter filter)), SubPatchOptions.OnChangeOf filter)
                                ]
                                |> iview
                        ]
                    ]
                )
            ]

        let records = entries session activeFilter
        let bodyContent =
            if records.Length = 0 then
                let emptyMessage =
                    if Inspector.traceCount session = 0 then "此对话尚无执行轨迹。"
                    else "当前筛选条件下没有匹配的轨迹记录。"
                Border.create [
                    Border.horizontalAlignment HorizontalAlignment.Center
                    Border.verticalAlignment VerticalAlignment.Center
                    Border.padding (Thickness(24., 40.))
                    Border.child (
                        StackPanel.create [
                            StackPanel.spacing 10.
                            StackPanel.horizontalAlignment HorizontalAlignment.Center
                            StackPanel.children [
                                TextBlock.create [
                                    TextBlock.text emptyMessage
                                    TextBlock.foreground p.Muted
                                    TextBlock.fontSize Theme.typeScaleBody.Size
                                    TextBlock.horizontalAlignment HorizontalAlignment.Center
                                ]
                                if activeFilter <> AllTrace && Inspector.traceCount session > 0 then
                                    subtleButton "查看全部轨迹" [
                                        Button.content "查看全部"
                                        Button.horizontalAlignment HorizontalAlignment.Center
                                        Button.padding (Thickness(12., 5.))
                                        Button.onClick (fun _ -> dispatch (SetTraceFilter AllTrace))
                                    ]
                                    |> iview
                            ]
                        ]
                    )
                ]
                |> iview
            else
                virtualRows (sprintf "trace:%s:%A" session.Id activeFilter) p dispatch records

        DockPanel.create [
            DockPanel.children [
                filterBar |> iview
                bodyContent
            ]
        ]
        |> iview
