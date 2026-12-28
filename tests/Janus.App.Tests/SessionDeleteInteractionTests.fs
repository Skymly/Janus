namespace Janus.App.Tests

open System
open System.IO
open System.Threading
open Avalonia.Controls
open Avalonia.LogicalTree
open Avalonia.Automation
open Avalonia.Interactivity
open Avalonia.FuncUI.Types
open Avalonia.FuncUI.VirtualDom
open Avalonia.Headless
open Avalonia.Threading
open Xunit
open Xunit.Abstractions
open Xunit.Sdk
open Janus.Ahp
open Janus.App
open Janus.App.Shell
open Janus.App.ShellModel
open Janus.App.Tests.WalkthroughHarness
open Janus.Host
open Janus.Runtime

type UiTestFramework(messageSink: IMessageSink) =
    inherit XunitTestFramework(messageSink)
    static do
        let ready = new ManualResetEventSlim(false)
        let thread =
            Thread(ThreadStart(fun () ->
                // Supply window and cursor services without installing a global Application for windowless tests.
                let platform = Avalonia.AppBuilder.Configure<Avalonia.Application>().UseHeadless(AvaloniaHeadlessPlatformOptions())
                platform.RuntimePlatformServicesInitializer.Invoke()
                platform.RenderingSubsystemInitializer.Invoke()
                platform.WindowingSubsystemInitializer.Invoke()
                platform.TextShapingSubsystemInitializer.Invoke()
                Dispatcher.UIThread.Post(fun () ->
                    // Geometry resources belong to the UI dispatcher. Theme tokens are immutable.
                    Janus.App.Icons.search.VerifyAccess()
                    ready.Set())
                Dispatcher.UIThread.MainLoop(CancellationToken.None)))
        thread.IsBackground <- true
        thread.Name <- "Janus.App.Tests.UI"
        thread.Start()
        if not (ready.Wait(TimeSpan.FromSeconds 10.0)) then
            failwith "Timed out waiting for Avalonia UI dispatcher thread."

[<assembly: TestFramework("Janus.App.Tests.UiTestFramework", "Janus.App.Tests")>]
do ()

module SessionDeleteInteractionTests =

    let private onUiThread (action: unit -> 'T) : 'T =
        if Dispatcher.UIThread.CheckAccess() then
            action ()
        else
            Dispatcher.UIThread.Invoke(Func<'T>(action))

    let private childViews (view: IView) : IView list =
        view.Attrs
        |> List.collect (fun attr ->
            match attr.Content with
            | ValueSome content ->
                match content.Content with
                | ViewContent.Single(Some child) -> [ child ]
                | ViewContent.Multiple children -> children
                | ViewContent.Single None -> []
            | ValueNone -> [])

    let private propString (name: string) (view: IView) =
        view.Attrs
        |> List.tryPick (fun attr ->
            if attr.UniqueName = name then
                match attr.Property with
                | ValueSome prop ->
                    match prop.Value with
                    | :? string as text -> Some text
                    | _ -> None
                | ValueNone -> None
            else
                None)

    let rec private findAllViews (predicate: IView -> bool) (view: IView) : IView list =
        let here = if predicate view then [ view ] else []
        let nested = childViews view |> List.collect (findAllViews predicate)
        here @ nested

    let private tryFindMenuItem (header: string) (menuItems: seq<obj>) =
        menuItems
        |> Seq.tryPick (function
            | :? MenuItem as item ->
                match item.Header with
                | :? string as text when text = header -> Some item
                | _ -> None
            | _ -> None)

    let private hasMenuItemView (header: string) (view: IView) =
        findAllViews
            (fun node ->
                node.ViewType = typeof<MenuItem>
                && propString "Header" node = Some header)
            view
        |> List.isEmpty
        |> not

    let private automationNameOf (view: IView) =
        view.Attrs
        |> List.tryPick (fun attr ->
            if attr.UniqueName = "Name" || attr.UniqueName.EndsWith(".Name", StringComparison.Ordinal) then
                match attr.Property with
                | ValueSome prop ->
                    match prop.Value with
                    | :? string as text -> Some text
                    | _ -> None
                | ValueNone -> None
            else
                None)

    let private isRailRowsPanel (view: IView) =
        if view.ViewType <> typeof<StackPanel> then
            false
        else
            let children = childViews view
            let isHeaderActions =
                children
                |> List.exists (fun child ->
                    child.ViewType = typeof<Button>
                    && (automationNameOf child = Some "终端" || automationNameOf child = Some "对话操作"))
            not isHeaderActions
            && (children
                |> List.exists (fun child ->
                    (child.ViewType = typeof<Button> && hasMenuItemView Strings.menuDelete child)
                    || (child.ViewType = typeof<TextBlock>
                        && match propString "Text" child with
                           | Some "没有符合筛选条件的对话"
                           | Some "暂无可见对话"
                           | Some "暂无已归档对话" -> true
                           | _ -> false)))

    let private isHeaderActionsPanel (view: IView) =
        if view.ViewType <> typeof<StackPanel> then
            false
        else
            let children = childViews view
            let hasTerminal =
                children
                |> List.exists (fun child ->
                    child.ViewType = typeof<Button> && automationNameOf child = Some "终端")
            let hasMore =
                children
                |> List.exists (fun child ->
                    child.ViewType = typeof<Button> && automationNameOf child = Some "对话操作")
            hasTerminal && hasMore

    let private extractRailPanel (model: Model) dispatch =
        onUiThread (fun () ->
            let root = view model dispatch
            match findAllViews isRailRowsPanel root with
            | [ panel ] -> panel
            | found -> failwithf "Expected single rail rows StackPanel, found %d" found.Length)

    let private extractHeaderActionsPanel (model: Model) dispatch =
        onUiThread (fun () ->
            let root = view model dispatch
            match findAllViews isHeaderActionsPanel root with
            | [ panel ] -> panel
            | found -> failwithf "Expected single header actions StackPanel, found %d" found.Length)

    let private rowButtonTitle (btn: Button) =
        match btn.Content with
        | :? Grid as grid ->
            grid.Children
            |> Seq.tryPick (function
                | :? TextBlock as tb -> Option.ofObj tb.Text
                | _ -> None)
            |> Option.defaultValue ""
        | _ -> ""

    let private railDeleteEntries (panel: StackPanel) =
        panel.Children
        |> Seq.choose (function
            | :? Button as btn ->
                match btn.ContextMenu with
                | null -> None
                | menu ->
                    let items = menu.Items |> Seq.cast<obj>
                    match tryFindMenuItem Strings.menuDelete items with
                    | Some deleteItem -> Some(rowButtonTitle btn, btn, deleteItem)
                    | None -> None
            | _ -> None)
        |> Seq.toList

    let private headerActionsMoreButton (panel: StackPanel) =
        panel.Children
        |> Seq.pick (function
            | :? Button as btn ->
                match btn.Content with
                | :? string as text when text = "⋯" -> Some btn
                | _ -> None
            | _ -> None)

    let private headerDeleteMenuItem (panel: StackPanel) =
        let btn = headerActionsMoreButton panel
        match btn.Flyout with
        | :? MenuFlyout as flyout ->
            let items = flyout.Items |> Seq.cast<obj>
            match tryFindMenuItem Strings.menuDeleteSession items with
            | Some item -> item
            | None -> failwith "Delete thread menu item not found."
        | _ -> failwith "Expected MenuFlyout on header actions button."

    let private applyDispatched (dispatched: ResizeArray<Msg>) (model: Model) =
        let mutable current = model
        for msg in dispatched do
            current <- fst (update msg current)
        dispatched.Clear()
        current

    let private createMounted (viewNode: IView) =
        onUiThread (fun () -> VirtualDom.create viewNode :?> StackPanel)

    let private updateMounted (panel: StackPanel) (prevView: IView) (nextView: IView) =
        onUiThread (fun () -> VirtualDom.update (panel, prevView, nextView))

    let private deleteRailRowByTitle (title: string) (panel: StackPanel) =
        onUiThread (fun () ->
            let entries = railDeleteEntries panel
            let visibleTitle, _, deleteItem =
                entries
                |> List.find (fun (rowTitle, _, _) -> rowTitle = title)
            Assert.Equal(title, visibleTitle)
            Assert.True(deleteItem.IsEnabled, sprintf "Expected Delete menu item enabled for '%s'" title)
            deleteItem.RaiseEvent(RoutedEventArgs(MenuItem.ClickEvent)))

    let private deleteRailRowByIndex (index: int) (expectedTitle: string) (panel: StackPanel) =
        onUiThread (fun () ->
            let entries = railDeleteEntries panel
            let visibleTitle, _, deleteItem = entries[index]
            Assert.Equal(expectedTitle, visibleTitle)
            Assert.True(deleteItem.IsEnabled, sprintf "Expected Delete menu item enabled at index %d" index)
            deleteItem.RaiseEvent(RoutedEventArgs(MenuItem.ClickEvent)))

    let private sessionIds (host: JanusHost) =
        host.Snapshot.Sessions |> List.map (fun thread -> thread.Id)

    [<Fact>]
    let workspaceToggleIsLastVisibleHeaderAction () =
        task {
            use harness = new Harness("janus-header-order-", ScriptedTurnEngine())
            let model, _ = init harness.Host harness.Workspace
            let panel = createMounted (extractHeaderActionsPanel model ignore)
            onUiThread (fun () ->
                let names =
                    panel.Children |> Seq.choose (function
                        | :? Button as button when button.IsVisible -> Option.ofObj (Avalonia.Automation.AutomationProperties.GetName button)
                        | _ -> None) |> Seq.toList
                Assert.Equal<string list>([ "对话操作"; "终端"; "工作台" ], names))
        }

    [<Theory>]
    [<InlineData(true)>]
    [<InlineData(false)>]
    let composerFooterAndStatusOverlayUseSeparateContainers dark =
        task {
            use harness = new Harness("janus-composer-layout-", ScriptedTurnEngine())
            let initial, _ = init harness.Host harness.Workspace
            let created, _ = update NewSession initial
            let theme = if dark then Theme.Dark else Theme.Light
            onUiThread (fun () ->
                let root = VirtualDom.create (view { created with Preferences.ThemeMode = theme } ignore)
                let descendants = root.GetLogicalDescendants() |> Seq.toList
                let send =
                    descendants
                    |> Seq.choose (function :? Button as control when AutomationProperties.GetName(control) = "发送" -> Some control | _ -> None)
                    |> Seq.tryExactlyOne
                    |> Option.defaultWith (fun () -> failwith "Missing send button")
                let actions = Assert.IsType<StackPanel>(send.Parent)
                let footer = Assert.IsType<Grid>(actions.Parent)
                Assert.Equal(2, footer.ColumnDefinitions.Count)
                Assert.True(footer.ColumnDefinitions[0].Width.IsStar)
                Assert.True(footer.ColumnDefinitions[1].Width.IsAuto)
                let config = Assert.IsType<WrapPanel>(footer.Children[0])
                Assert.Equal(6., config.ItemSpacing)
                Assert.Equal(1, Grid.GetColumn actions)
                Assert.Equal(Avalonia.Layout.Orientation.Horizontal, actions.Orientation)

                let feedbackPanels =
                    descendants
                    |> Seq.choose (function :? StackPanel as panel when AutomationProperties.GetName(panel) = "反馈通知" -> Some panel | _ -> None)
                    |> Seq.toList
                let feedback = Assert.Single(feedbackPanels)
                let notices =
                    feedback.GetLogicalDescendants()
                    |> Seq.choose (function
                        | :? Border as border ->
                            match Option.ofObj (AutomationProperties.GetName(border)) with
                            | Some name when name.StartsWith("反馈 · ", StringComparison.Ordinal) -> Some border
                            | _ -> None
                        | _ -> None)
                    |> Seq.toList
                Assert.Single(notices) |> ignore
                Assert.DoesNotContain(feedback.GetLogicalDescendants(), fun control -> control :? TextBox)
                Assert.False(Object.ReferenceEquals(feedback, actions)))
        }

    [<Theory>]
    [<InlineData(true)>]
    [<InlineData(false)>]
    let railPropertyChangesUpdateVisibleRowText (compact: bool) =
        task {
            use harness = new Harness("janus-app-rail-properties-", ScriptedTurnEngine())
            harness.Host.CreateSession("Review", harness.Workspace) |> ignore
            let prefs =
                { RailState.defaults with CompactView = compact; GroupByWorkspace = false; VisibleProperties = Set.empty }
            let initial, _ = initWithRailState harness.Host harness.Workspace prefs None
            let mutable current = extractRailPanel initial ignore
            let panel = createMounted current
            let rowText () =
                onUiThread (fun () ->
                    let _, button, _ = railDeleteEntries panel |> List.exactlyOne
                    let content = Assert.IsType<Grid>(button.Content)
                    Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(content)
                    |> Seq.choose (function :? TextBlock as text when text.IsVisible -> Option.ofObj text.Text | _ -> None)
                    |> String.concat " ")
            let show properties =
                let next = fst (update (SetVisibleProperties (set properties)) initial)
                let nextView = extractRailPanel next ignore
                updateMounted panel current nextView
                current <- nextView
                rowText ()
            Assert.DoesNotContain("Coding", rowText ())
            Assert.Contains("Coding", show [ SessionRail.Mode ])
            let workspace = Path.GetFileName(harness.Workspace)
            let details = show [ SessionRail.Workspace; SessionRail.Status; SessionRail.Turns ]
            Assert.Contains(workspace, details)
            Assert.Contains("空闲", details)
            Assert.Contains("0 轮", details)
            Assert.DoesNotContain("Coding", details)
            Assert.DoesNotContain(workspace, show [])
        }

    [<Fact>]
    let railDeleteConsecutiveInSameWorkspaceGroupDeletesEachTarget () =
        task {
            use harness = new Harness("janus-app-del-seq-", ScriptedTurnEngine())
            let host = harness.Host
            let aId = host.CreateSession("Alpha", harness.Workspace)
            let bId = host.CreateSession("Beta", harness.Workspace)
            let cId = host.CreateSession("Keep", harness.Workspace)

            let dispatched = ResizeArray<Msg>()
            let dispatch msg = dispatched.Add msg
            let mutable model, _ = init host harness.Workspace
            Assert.True(model.RailUi.Rail.GroupByWorkspace)

            let mutable currentView = extractRailPanel model dispatch
            let rootPanel = createMounted currentView

            deleteRailRowByTitle "Alpha" rootPanel
            Assert.Equal<Msg list>([ Delete aId ], List.ofSeq dispatched)
            model <- applyDispatched dispatched model
            Assert.Null(host.FindSession aId)
            Assert.NotNull(host.FindSession bId)
            Assert.NotNull(host.FindSession cId)

            let nextView = extractRailPanel model dispatch
            updateMounted rootPanel currentView nextView
            currentView <- nextView

            deleteRailRowByTitle "Beta" rootPanel
            Assert.Equal<Msg list>([ Delete bId ], List.ofSeq dispatched)
            model <- applyDispatched dispatched model

            Assert.Equal<string list>([ cId ], sessionIds host)
            Assert.Null(host.FindSession bId)
            Assert.NotNull(host.FindSession cId)
        }

    [<Fact>]
    let railDeleteAfterPinReorderInFlatListDeletesPinnedNotDisplaced () =
        task {
            use harness = new Harness("janus-app-del-pin-", ScriptedTurnEngine())
            let host = harness.Host
            let aId = host.CreateSession("Alpha", harness.Workspace)
            let bId = host.CreateSession("Beta", harness.Workspace)

            let dispatched = ResizeArray<Msg>()
            let dispatch msg = dispatched.Add msg
            let mutable model, _ = init host harness.Workspace
            model <- fst (update ToggleGroupByWorkspace model)
            Assert.False(model.RailUi.Rail.GroupByWorkspace)

            let mutable currentView = extractRailPanel model dispatch
            let rootPanel = createMounted currentView
            let initialTitles = onUiThread (fun () -> railDeleteEntries rootPanel |> List.map (fun (t, _, _) -> t))
            Assert.Equal<string list>([ "Beta"; "Alpha" ], initialTitles)

            model <- fst (update (SetPinned(aId, true)) model)
            let nextView = extractRailPanel model dispatch
            updateMounted rootPanel currentView nextView
            currentView <- nextView

            let reorderedTitles = onUiThread (fun () -> railDeleteEntries rootPanel |> List.map (fun (t, _, _) -> t))
            Assert.Equal<string list>([ "Alpha"; "Beta" ], reorderedTitles)
            deleteRailRowByIndex 0 "Alpha" rootPanel
            Assert.Equal<Msg list>([ Delete aId ], List.ofSeq dispatched)
            model <- applyDispatched dispatched model

            Assert.Equal<string list>([ bId ], sessionIds host)
            Assert.NotNull(host.FindSession bId)
            Assert.Null(host.FindSession aId)
        }

    [<Fact>]
    let railDeleteAfterFilterAndWithDuplicateTitlesDeletesExactTargets () =
        task {
            use harness = new Harness("janus-app-del-filter-dup-", ScriptedTurnEngine())
            let host = harness.Host
            let aId = host.CreateSession("Alpha", harness.Workspace)
            let bId = host.CreateSession("Beta", harness.Workspace)

            let dispatched = ResizeArray<Msg>()
            let dispatch msg = dispatched.Add msg
            let mutable model, _ = init host harness.Workspace

            let mutable currentView = extractRailPanel model dispatch
            let rootPanel = createMounted currentView

            model <- fst (update (RailFilterChanged "Beta") model)
            let filteredView = extractRailPanel model dispatch
            updateMounted rootPanel currentView filteredView
            currentView <- filteredView

            deleteRailRowByIndex 0 "Beta" rootPanel
            Assert.Equal<Msg list>([ Delete bId ], List.ofSeq dispatched)
            model <- applyDispatched dispatched model
            Assert.Equal<string list>([ aId ], sessionIds host)
            Assert.NotNull(host.FindSession aId)

            model <- fst (update (RailFilterChanged "") model)
            let same1 = host.CreateSession("Same", harness.Workspace)
            let same2 = host.CreateSession("Same", harness.Workspace)
            let keepId = host.CreateSession("Keep", harness.Workspace)
            model <- fst (update Snapshot model)
            let dupView = extractRailPanel model dispatch
            updateMounted rootPanel currentView dupView
            currentView <- dupView

            let sameIndices =
                onUiThread (fun () ->
                    railDeleteEntries rootPanel
                    |> List.mapi (fun idx (title, _, _) -> idx, title)
                    |> List.filter (fun (_, title) -> title = "Same")
                    |> List.map fst)
            Assert.Equal(2, sameIndices.Length)

            deleteRailRowByIndex sameIndices.Head "Same" rootPanel
            Assert.Equal<Msg list>([ Delete same2 ], List.ofSeq dispatched)
            model <- applyDispatched dispatched model
            Assert.Null(host.FindSession same2)
            Assert.NotNull(host.FindSession same1)

            let afterFirstDupView = extractRailPanel model dispatch
            updateMounted rootPanel currentView afterFirstDupView
            currentView <- afterFirstDupView

            deleteRailRowByTitle "Same" rootPanel
            Assert.Equal<Msg list>([ Delete same1 ], List.ofSeq dispatched)
            model <- applyDispatched dispatched model

            Assert.Equal<string list>([ aId; keepId ], sessionIds host)
        }

    [<Fact>]
    let headerDeleteSessionAfterSwitchingSelectionDeletesCurrentOnly () =
        task {
            use harness = new Harness("janus-app-del-header-", ScriptedTurnEngine())
            let host = harness.Host
            let aId = host.CreateSession("Alpha", harness.Workspace)
            let bId = host.CreateSession("Beta", harness.Workspace)

            let dispatched = ResizeArray<Msg>()
            let dispatch msg = dispatched.Add msg
            let mutable model, _ = init host harness.Workspace
            model <- fst (update (SelectSession aId) model)

            let mutable currentView = extractHeaderActionsPanel model dispatch
            let rootPanel = createMounted currentView

            model <- fst (update (SelectSession bId) model)
            let switchedView = extractHeaderActionsPanel model dispatch
            updateMounted rootPanel currentView switchedView
            currentView <- switchedView

            let btnBeforeSnapshot = onUiThread (fun () -> headerActionsMoreButton rootPanel)
            model <- fst (update Snapshot model)
            let sameSessionView = extractHeaderActionsPanel model dispatch
            updateMounted rootPanel currentView sameSessionView
            currentView <- sameSessionView
            onUiThread (fun () ->
                let btnAfterSnapshot = headerActionsMoreButton rootPanel
                Assert.True(obj.ReferenceEquals(btnBeforeSnapshot, btnAfterSnapshot))

                let deleteItem = headerDeleteMenuItem rootPanel
                Assert.True(deleteItem.IsEnabled)
                deleteItem.RaiseEvent(RoutedEventArgs(MenuItem.ClickEvent)))

            Assert.Equal<Msg list>([ Delete bId ], List.ofSeq dispatched)
            model <- applyDispatched dispatched model

            Assert.Null(host.FindSession bId)
            Assert.NotNull(host.FindSession aId)
            Assert.Equal(Some aId, model.SelectedSessionId)
        }

    type private StaleSnapshotClient(inner: IAhpClient, staleSnapshot: HostState) =
        interface IAhpClient with
            member _.Snapshot = staleSnapshot
            member _.add_SnapshotChanged handler = inner.add_SnapshotChanged handler
            member _.remove_SnapshotChanged handler = inner.remove_SnapshotChanged handler
            member _.add_ActionApplied handler = inner.add_ActionApplied handler
            member _.remove_ActionApplied handler = inner.remove_ActionApplied handler
            member _.CreateSession(title, workspace, mode) = inner.CreateSession(title, workspace, mode)
            member _.TryCreateSession(title, workspace, mode, threadId, error) = inner.TryCreateSession(title, workspace, mode, &threadId, &error)
            member _.TryStartTurn(threadId, text, error) = inner.TryStartTurn(threadId, text, &error)
            member _.QueueTurn(threadId, text, error) = inner.QueueTurn(threadId, text, &error)
            member _.Steer(threadId, text, error) = inner.Steer(threadId, text, &error)
            member _.Interrupt(threadId, error) = inner.Interrupt(threadId, &error)
            member _.StopTurn(threadId, error) = inner.StopTurn(threadId, &error)
            member _.ClearQueue(threadId, error) = inner.ClearQueue(threadId, &error)
            member _.DropQueue(threadId, error) = inner.DropQueue(threadId, &error)
            member _.ResolveApproval(threadId, approvalId, (accept: bool)) = inner.ResolveApproval(threadId, approvalId, accept)
            member _.ResolveApproval(threadId, approvalId, (decision: Janus.Runtime.ApprovalDecision)) = inner.ResolveApproval(threadId, approvalId, decision)
            member _.ForkSession(threadId, turnId, error) = inner.ForkSession(threadId, turnId, &error)
            member _.RollbackSession(threadId, n, error) = inner.RollbackSession(threadId, n, &error)
            member _.SetSessionTitle(threadId, title, error) = inner.SetSessionTitle(threadId, title, &error)
            member _.TryListModels(modelIds, error) = inner.TryListModels(&modelIds, &error)
            member _.TryGetModelCatalog(catalog, error) = inner.TryGetModelCatalog(&catalog, &error)
            member _.SetModelRoute(role, id, error) = inner.SetModelRoute(role, id, &error)
            member _.TryListModelDescriptors(descriptors, error) = inner.TryListModelDescriptors(&descriptors, &error)
            member _.SetSessionModel(threadId, modelId, error) = inner.SetSessionModel(threadId, modelId, &error)
            member _.SetSessionModelOptions(threadId, thinkingLevel, contextWindowTokens, fastMode, error) = inner.SetSessionModelOptions(threadId, thinkingLevel, contextWindowTokens, fastMode, &error)
            member _.SwitchSessionMode(threadId, choice, workspace, title, error) =
                inner.SwitchSessionMode(threadId, choice, workspace, title, &error)
            member _.SetSessionWorkMode(threadId, workMode, error) = inner.SetSessionWorkMode(threadId, workMode, &error)
            member _.SetSessionApprovalPolicy(threadId, approvalPolicy, error) = inner.SetSessionApprovalPolicy(threadId, approvalPolicy, &error)
            member _.SetSessionPinned(threadId, pinned, error) = inner.SetSessionPinned(threadId, pinned, &error)
            member _.SetSessionArchived(threadId, archived, error) = inner.SetSessionArchived(threadId, archived, &error)
            member _.SetSessionWorkspace(threadId, workspace, error) = inner.SetSessionWorkspace(threadId, workspace, &error)
            member _.DeleteSession(threadId, error) = inner.DeleteSession(threadId, &error)
            member _.CloseSession(threadId, error) = inner.CloseSession(threadId, &error)
            member _.CompactSession(threadId, error) = inner.CompactSession(threadId, &error)
            member _.AttachSessionMcp(threadId, name, command, arguments, error) = inner.AttachSessionMcp(threadId, name, command, arguments, &error)
            member _.ReconcileSessionMcp(threadId, declarations, error) = inner.ReconcileSessionMcp(threadId, declarations, &error)
            member _.TryDescribeSessionMcp(threadId, name, definitionId, preview, error) = inner.TryDescribeSessionMcp(threadId, name, definitionId, &preview, &error)
            member _.TryDiscoverSessionMcp(threadId, discovery, error) = inner.TryDiscoverSessionMcp(threadId, &discovery, &error)
            member _.TryDiscoverKnowledge(threadId, discovery, error) = inner.TryDiscoverKnowledge(threadId, &discovery, &error)
            member _.TryDiscoverPlugins(threadId, discovery, error) = inner.TryDiscoverPlugins(threadId, &discovery, &error)
            member _.InstallPlugin(threadId, scope, sourceDirectory, error) = inner.InstallPlugin(threadId, scope, sourceDirectory, &error)
            member _.SetPluginEnabled(threadId, scope, id, revision, enabled, error) = inner.SetPluginEnabled(threadId, scope, id, revision, enabled, &error)
            member _.TryDescribeHook(threadId, definitionId, configHash, preview, error) = inner.TryDescribeHook(threadId, definitionId, configHash, &preview, &error)
            member _.SetHookTrust(threadId, definitionId, configHash, trusted, error) = inner.SetHookTrust(threadId, definitionId, configHash, trusted, &error)
            member _.SetHookOverride(threadId, name, value, error) = inner.SetHookOverride(threadId, name, value, &error)
            member _.ChangeHookCredential(threadId, definitionId, configHash, variable, secret, error) = inner.ChangeHookCredential(threadId, definitionId, configHash, variable, secret, &error)
            member _.TryDescribeMcpDefinition(threadId, definitionId, configHash, preview, error) = inner.TryDescribeMcpDefinition(threadId, definitionId, configHash, &preview, &error)
            member _.SetMcpDefinitionTrust(threadId, definitionId, configHash, trusted, error) = inner.SetMcpDefinitionTrust(threadId, definitionId, configHash, trusted, &error)
            member _.SetMcpDefinitionEnabled(threadId, definitionId, configHash, enabled, error) = inner.SetMcpDefinitionEnabled(threadId, definitionId, configHash, enabled, &error)
            member _.SaveMcpCredential(threadId, definitionId, configHash, variable, secret, error) = inner.SaveMcpCredential(threadId, definitionId, configHash, variable, secret, &error)
            member _.ForgetMcpCredential(threadId, definitionId, configHash, variable, error) = inner.ForgetMcpCredential(threadId, definitionId, configHash, variable, &error)
            member _.SetMcpOverride(threadId, name, value, error) = inner.SetMcpOverride(threadId, name, value, &error)
            member _.ReloadCustomizations(threadId, error) = inner.ReloadCustomizations(threadId, &error)
            member _.TryGetCustomizationsDirectory(threadId, workspace, path, error) = inner.TryGetCustomizationsDirectory(threadId, workspace, &path, &error)
            member _.SetSessionMcpTrust(threadId, name, definitionId, trusted, error) = inner.SetSessionMcpTrust(threadId, name, definitionId, trusted, &error)
            member _.ClearSessionMcp(threadId, error) = inner.ClearSessionMcp(threadId, &error)
            member _.DetachSessionMcp(threadId, name, error) = inner.DetachSessionMcp(threadId, name, &error)
            member _.ForgetSessionGrant(threadId, error) = inner.ForgetSessionGrant(threadId, &error)
            member _.IsTurnActive threadId = inner.IsTurnActive threadId
            member _.FindSession threadId = inner.FindSession threadId
            member _.FindActiveTurn threadId = inner.FindActiveTurn threadId

    [<Fact>]
    let deleteWindowStatePreservesReadingPositionAndHandlesFallbacks () =
        task {
            use harness = new Harness("janus-app-del-state-", ScriptedTurnEngine())
            let host = harness.Host
            let cId = host.CreateSession("Charlie", harness.Workspace)
            let bId = host.CreateSession("Beta", harness.Workspace)
            let aId = host.CreateSession("Alpha", harness.Workspace)

            // With no Host focus, a newly opened window would select the last Session (A), not C.
            let mutable model, _ = init host harness.Workspace
            Assert.Equal(Some aId, model.SelectedSessionId)
            model <- fst (update (SelectSession cId) model)
            model <- { model with RailUi.TitleDraft = "Draft C"; RailUi.EditingTitle = true; RailUi.RenamingId = Some cId }
            model <- fst (update (Delete bId) model)
            Assert.Equal("对话已删除", feedbackMessage model)
            Assert.Equal(Some cId, model.SelectedSessionId)
            Assert.Equal("Draft C", model.RailUi.TitleDraft)
            Assert.True(model.RailUi.EditingTitle)
            Assert.Equal(Some cId, model.RailUi.RenamingId)

            // 2. No selection (None): deleting background thread via rail keeps None.
            let dId = host.CreateSession("Delta", harness.Workspace)
            let dispatched = ResizeArray<Msg>()
            let noneModel = { model with SelectedSessionId = None; RailUi.TitleDraft = ""; RailUi.EditingTitle = false; RailUi.RenamingId = None }
            let railView = extractRailPanel noneModel dispatched.Add
            let railPanel = createMounted railView
            deleteRailRowByTitle "Delta" railPanel
            Assert.Equal<Msg list>([ Delete dId ], List.ofSeq dispatched)
            let afterNoneDelete = applyDispatched dispatched noneModel
            Assert.Equal("对话已删除", feedbackMessage afterNoneDelete)
            Assert.Equal<string option>(None, afterNoneDelete.SelectedSessionId)
            Assert.Equal("", afterNoneDelete.RailUi.TitleDraft)

            // 3. Failed delete (already deleted by another client): selection & draft unchanged.
            use otherClient = host.Subscribe()
            let mutable err = null
            Assert.True(otherClient.DeleteSession(aId, &err))
            let beforeFail = { model with SelectedSessionId = Some cId; RailUi.TitleDraft = "Keep Draft"; RailUi.EditingTitle = true; RailUi.RenamingId = Some cId }
            let afterFail = fst (update (Delete aId) beforeFail)
            Assert.Equal("未找到对话。", feedbackMessage afterFail)
            Assert.Equal(beforeFail.Revision, afterFail.Revision)
            Assert.Equal(Some cId, afterFail.SelectedSessionId)
            Assert.Equal("Keep Draft", afterFail.RailUi.TitleDraft)
            Assert.True(afterFail.RailUi.EditingTitle)
            Assert.Equal(Some cId, afterFail.RailUi.RenamingId)

            // 4. Stale-snapshot attach client when deleting currently selected thread:
            // must explicitly exclude deletedId so deletedId is never re-selected, and fall back to C.
            let eId = host.CreateSession("Echo", harness.Workspace)
            let staleSnapshot = { host.Snapshot with FocusedSessionId = Some eId }
            let staleClient = StaleSnapshotClient(host, staleSnapshot)
            let staleModel =
                { fst (init staleClient harness.Workspace) with
                    SelectedSessionId = Some eId
                    RailUi.TitleDraft = "Echo"
                    RailUi.EditingTitle = true
                    RailUi.RenamingId = Some eId }
            let afterStaleDelete = fst (update (Delete eId) staleModel)
            Assert.Equal("对话已删除", feedbackMessage afterStaleDelete)
            Assert.Equal(Some cId, afterStaleDelete.SelectedSessionId)
            Assert.Equal("Charlie", afterStaleDelete.RailUi.TitleDraft)
            Assert.False(afterStaleDelete.RailUi.EditingTitle)
            Assert.Equal<string option>(None, afterStaleDelete.RailUi.RenamingId)

            // 5. Deleting the last remaining thread transitions to empty state (None, "").
            let lastModel =
                { fst (init host harness.Workspace) with
                    SelectedSessionId = Some cId
                    RailUi.TitleDraft = "Charlie"
                    RailUi.EditingTitle = true
                    RailUi.RenamingId = Some cId }
            let emptyModel = fst (update (Delete cId) lastModel)
            Assert.Equal("对话已删除", feedbackMessage emptyModel)
            Assert.Equal<string option>(None, emptyModel.SelectedSessionId)
            Assert.Equal("", emptyModel.RailUi.TitleDraft)
            Assert.False(emptyModel.RailUi.EditingTitle)
            Assert.Equal<string option>(None, emptyModel.RailUi.RenamingId)
        }

    [<Fact>]
    let invalidWindowSelectionFallsBackToSurvivingHostFocusBeforeLastSession () =
        task {
            use harness = new Harness("janus-app-del-focus-", ScriptedTurnEngine())
            let host = harness.Host
            let focused = host.CreateSession("Focused", harness.Workspace)
            let target = host.CreateSession("Target", harness.Workspace)
            let last = host.CreateSession("Last", harness.Workspace)
            let lost = host.CreateSession("Open in this window", harness.Workspace)
            let model, _ = init host harness.Workspace
            Assert.Equal(Some lost, model.SelectedSessionId)
            use other = host.Subscribe()
            let mutable error = null
            Assert.True(other.DeleteSession(lost, &error))
            let snapshot = { host.Snapshot with FocusedSessionId = Some focused }
            let stale = { model with Client = StaleSnapshotClient(host, snapshot); RailUi.EditingTitle = true }
            let after, _ = update (Delete target) stale
            Assert.Equal(Some focused, after.SelectedSessionId)
            Assert.Equal("Focused", after.RailUi.TitleDraft)
            Assert.False(after.RailUi.EditingTitle)
            Assert.Equal<string list>([ focused; last ], sessionIds host)
        }

    [<Fact>]
    let railDeletePersistedOldSessionAcrossHostRestartsKeepsRemainingAndFiles () =
        task {
            let root = Path.Combine(Path.GetTempPath(), "janus-app-del-persist-" + Guid.NewGuid().ToString("N"))
            let workspace = Path.Combine(root, "ws")
            Directory.CreateDirectory workspace |> ignore
            let readmePath = Path.Combine(workspace, "README.md")
            File.WriteAllText(readmePath, "hello")

            let mutable oldId = ""
            let mutable keepId = ""
            do!
                task {
                    use host1 = new JanusHost(root, ScriptedTurnEngine())
                    oldId <- host1.CreateSession("Old", workspace)
                    keepId <- host1.CreateSession("Keep", workspace)
                }

            do!
                task {
                    use host2 = new JanusHost(root, ScriptedTurnEngine())
                    let dispatched = ResizeArray<Msg>()
                    let mutable model, _ = init host2 workspace
                    model <- fst (update (SelectSession keepId) model)

                    let railView = extractRailPanel model dispatched.Add
                    let railPanel = createMounted railView
                    deleteRailRowByTitle "Old" railPanel
                    Assert.Equal<Msg list>([ Delete oldId ], List.ofSeq dispatched)
                    model <- applyDispatched dispatched model

                    Assert.Equal("对话已删除", feedbackMessage model)
                    Assert.Equal(Some keepId, model.SelectedSessionId)
                    Assert.Null(host2.FindSession oldId)
                    Assert.NotNull(host2.FindSession keepId)
                }

            use host3 = new JanusHost(root, ScriptedTurnEngine())
            Assert.Null(host3.FindSession oldId)
            match host3.FindSession keepId with
            | null -> failwith "Expected kept thread to survive host restart."
            | kept -> Assert.Equal("Keep", kept.Title)
            Assert.Equal("hello", File.ReadAllText(readmePath))
        }

    [<Fact>]
    let busySessionDisablesDeleteMenusAndHostRejects () =
        task {
            use harness = new Harness("janus-app-del-busy-", ScriptedTurnEngine())
            let host = harness.Host
            let readmePath = Path.Combine(harness.Workspace, "README.md")
            let aId = host.CreateSession("Busy", harness.Workspace)

            let mutable model, _ = init host harness.Workspace
            model <- fst (update (SelectSession aId) model)
            model <- { model with Composer.Text = "Add janus-0.1 to README and show git diff." }
            model <- fst (update Send model)
            Assert.Equal("已开始新一轮", feedbackMessage model)
            do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "Write" aId host)

            let railPanel = createMounted (extractRailPanel model ignore)
            onUiThread (fun () ->
                let _, _, railDeleteItem =
                    railDeleteEntries railPanel
                    |> List.find (fun (title, _, _) -> title = "Busy")
                Assert.False(railDeleteItem.IsEnabled))

            let headerPanel = createMounted (extractHeaderActionsPanel model ignore)
            onUiThread (fun () ->
                let headerDeleteItem = headerDeleteMenuItem headerPanel
                Assert.False(headerDeleteItem.IsEnabled))

            let draftBefore = model.RailUi.TitleDraft
            let afterBusyDelete = fst (update (Delete aId) model)
            Assert.Contains("正在进行", feedbackMessage afterBusyDelete, StringComparison.OrdinalIgnoreCase)
            Assert.NotNull(host.FindSession aId)
            Assert.Equal(Some aId, afterBusyDelete.SelectedSessionId)
            Assert.Equal(draftBefore, afterBusyDelete.RailUi.TitleDraft)
            Assert.Equal("hello", File.ReadAllText(readmePath))

            model <- fst (update (Cancel aId) afterBusyDelete)
            do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> isNull (host.FindActiveTurn aId))
        }
