module Janus.App.Tests.CustomizationsTests

open System
open System.IO
open Avalonia.Automation
open Avalonia.Controls
open Avalonia.FuncUI.VirtualDom
open Avalonia.Interactivity
open Avalonia.LogicalTree
open Avalonia.Threading
open Xunit
open Janus.App
open Janus.App.Shell
open Janus.App.ShellModel
open Janus.Host
open Janus.Runtime
open Janus.App.Tests.WalkthroughHarness

let private reload model =
    let pending, commands = update CustomizationsInvalidated model
    let completion = Threading.Tasks.TaskCompletionSource<Msg>()
    for command in commands do command (fun msg -> completion.TrySetResult(msg) |> ignore)
    let finished = completion.Task.WaitAsync(TimeSpan.FromSeconds(10.)).GetAwaiter().GetResult()
    fst (update finished pending)

let private row (model: Model) = model.Catalog.Customizations.Value.Definitions |> Seq.find (fun d -> d.Name = "desk")

let private click label model =
    let messages = ResizeArray<Msg>()
    Dispatcher.UIThread.Invoke(fun () ->
        let root = VirtualDom.create (view model messages.Add)
        let button =
            root.GetLogicalDescendants()
            |> Seq.choose (function :? Button as b -> Some b | _ -> None)
            |> Seq.find (fun b -> AutomationProperties.GetName(b) = label)
        button.RaiseEvent(RoutedEventArgs(Button.ClickEvent)))
    fst (update (Assert.Single messages) model)

let private texts model =
    Dispatcher.UIThread.Invoke(Func<string list>(fun () ->
        let root = VirtualDom.create (view model ignore)
        root.GetLogicalDescendants()
        |> Seq.choose (function :? TextBlock as block -> Option.ofObj block.Text | _ -> None)
        |> Seq.toList))

[<Fact>]
let settingsInstallsPluginsSwitchesAvailabilityAndShowsConflicts () =
    task {
        use harness = new Harness("janus-settings-plugins-", ScriptedTurnEngine())
        let source = Directory.CreateDirectory(Path.Combine(harness.Root, "package")).FullName
        let skill = Directory.CreateDirectory(Path.Combine(source, "skill")).FullName
        let standalone = Directory.CreateDirectory(Path.Combine(harness.Workspace, ".janus/skills/local")).FullName
        File.WriteAllText(Path.Combine(source, "plugin.json"), """{"schemaVersion":1,"id":"review-kit","version":"1.0.0","skills":["skill"]}""")
        File.WriteAllText(Path.Combine(skill, "SKILL.md"), "---\nname: check\ndescription: Packaged review\n---\nPRIVATE-PLUGIN-SKILL")
        File.WriteAllText(Path.Combine(standalone, "SKILL.md"), "---\nname: check\ndescription: Standalone review\n---\nStandalone body")
        let thread = harness.Host.CreateSession("Plugins", harness.Workspace)
        let openPanel client = fst (update (OpenSettings SettingsContract.Customizations) (fst (init client harness.Workspace)))
        let opened = openPanel harness.Host
        let installed = fst (update (InstallPluginFolder(thread, harness.Workspace, KnowledgeScope.Workspace, source)) opened)
        Assert.Equal(PluginAvailability.Disabled, Assert.Single(installed.Catalog.Plugins.Value.Plugins).Availability)
        Assert.Contains(texts installed, fun content -> content.Contains("同名 Skill · check") && content.Contains(".janus/skills/local"))
        Assert.Contains(texts installed, fun content -> content.Contains("1.0.0"))
        Assert.DoesNotContain(texts installed, fun content -> content.Contains("PRIVATE-PLUGIN-SKILL"))
        use observer = harness.Host.Subscribe()
        let other = openPanel observer
        let enabled = click "review-kit · 工作区 Plugin，已关闭" installed
        Assert.Equal(PluginAvailability.Ready, Assert.Single(enabled.Catalog.Plugins.Value.Plugins).Availability)
        Assert.Contains(enabled.Catalog.Knowledge.Value.Skills, fun entry -> entry.Id = "workspace/plugins/review-kit/skills/skill")
        Assert.Equal(PluginAvailability.Ready, Assert.Single((reload (other)).Catalog.Plugins.Value.Plugins).Availability)
        let disabled = click "review-kit · 工作区 Plugin，已开启" enabled
        Assert.Equal(PluginAvailability.Disabled, Assert.Single(disabled.Catalog.Plugins.Value.Plugins).Availability)
        Assert.Equal("workspace/local", Assert.Single(disabled.Catalog.Knowledge.Value.Skills).Id)
    }

[<Fact>]
let hooksRequireAReviewOfTheCurrentDefinitionAndRefreshTrustAcrossClients () =
    task {
        use harness = new Harness("janus-settings-hooks-", ScriptedTurnEngine())
        let directory = Path.Combine(harness.Workspace, ".janus", "hooks")
        Directory.CreateDirectory directory |> ignore
        let definition = Path.Combine(directory, "check.json")
        File.WriteAllText(definition, """{"event":"PreToolUse","tool":"WriteFile","command":"echo","args":["HOOK-LAUNCH-ORIGINAL"]}""")
        harness.Host.CreateSession("Hooks", harness.Workspace) |> ignore
        use other = harness.Host.Subscribe()
        let openPanel client = fst (update (OpenSettings SettingsContract.Customizations) (fst (init client harness.Workspace)))
        let row (model: Model) = Assert.Single(model.Catalog.Knowledge.Value.Hooks.Definitions)
        let opened = openPanel harness.Host
        let otherOpened = openPanel other
        Assert.Contains("Hooks", texts opened)
        Assert.Contains(texts opened, fun text -> text.Contains("PreToolUse") && text.Contains("WriteFile"))
        Assert.DoesNotContain(texts opened, fun text -> text.Contains("HOOK-LAUNCH-ORIGINAL"))
        let premature = fst (update (CustomizationAction(SettingsContract.TrustHook(row opened, true))) opened)
        Assert.False((row premature).Trusted)
        Assert.True(ShellQueries.customizationAlert opened.Catalog)
        let reviewed = click "查看 Hook 定义 · check" opened
        Assert.Contains("HOOK-LAUNCH-ORIGINAL", reviewed.Overlay.CustomizationReview.Value.Preview)
        File.WriteAllText(definition, """{"event":"PreToolUse","tool":"WriteFile","command":"echo","args":["HOOK-LAUNCH-CHANGED"]}""")
        let stale = fst (update (CustomizationAction(SettingsContract.TrustHook(row reviewed, true))) reviewed)
        Assert.False((row stale).Trusted)
        let trusted = click "信任此 Hook · check" (click "查看 Hook 定义 · check" stale)
        Assert.True((row trusted).Trusted)
        Assert.True((row (reload (otherOpened))).Trusted)
        let revoked = click "撤销 Hook 信任 · check" trusted
        Assert.False((row revoked).Trusted)
    }

[<Fact>]
let knowledgePanelShowsScopedMetadataAndSelectsSkillsWithoutExposingBodies () =
    task {
        use harness = new Harness("janus-settings-knowledge-", ScriptedTurnEngine())
        let write (path: string) (content: string) =
            match Path.GetDirectoryName path with
            | null -> invalidArg "path" "Expected a parent directory."
            | directory -> Directory.CreateDirectory directory |> ignore
            File.WriteAllText(path, content)
        write (Path.Combine(harness.Workspace, ".janus/skills/review/SKILL.md")) "---\nname: review\ndescription: Review project conventions\n---\nPRIVATE-SKILL-BODY"
        write (Path.Combine(harness.Root, "customizations/memory/preferences.md")) "# Personal preferences\nPRIVATE-MEMORY-BODY"
        write (Path.Combine(harness.Workspace, ".janus/memory/lesson.md")) "# Project lesson\nPRIVATE-LESSON-BODY"
        write (Path.Combine(harness.Workspace, ".janus/rules/source.md")) "---\npaths: [\"src/**/*.fs\"]\n---\nPRIVATE-PATH-RULE"
        write (Path.Combine(harness.Workspace, ".janus/skills/broken/SKILL.md")) "missing metadata"
        let thread = harness.Host.CreateSession("Knowledge", harness.Workspace)
        let opened = fst (update (OpenSettings SettingsContract.Customizations) (fst (init harness.Host harness.Workspace)))
        let visible = texts opened
        Assert.Contains("Skills", visible)
        Assert.Contains("Memory", visible)
        Assert.Contains("路径 Rules", visible)
        Assert.Contains(visible, fun text -> text.Contains("Review project conventions"))
        Assert.Contains(visible, fun text -> text.Contains("Personal preferences · 全局"))
        Assert.Contains(visible, fun text -> text.Contains("Project lesson · 工作区"))
        Assert.Contains(visible, fun text -> text.Contains("src/**/*.fs"))
        Assert.Contains(visible, fun text -> text.Contains("broken/SKILL.md"))
        Assert.DoesNotContain(visible, fun text -> text.Contains("PRIVATE-"))
        let selected = click "使用 Skill · workspace/review" opened
        Assert.False(selected.Overlay.SettingsOpen)
        Assert.Equal("/skill workspace/review\n", selected.Composer.Text)
        let withDraft = click "使用 Skill · workspace/review" { opened with Composer.Text = "Keep this unsent draft" }
        Assert.Equal("/skill workspace/review\nKeep this unsent draft", withDraft.Composer.Text)
        let mutable error = null
        Assert.True(harness.Host.SetSessionWorkMode(thread, "ask", &error), error)
        let ask = fst (update (OpenSettings SettingsContract.Customizations) selected)
        Assert.True(Assert.Single(ask.Catalog.Knowledge.Value.Skills).Applicable)
        Assert.Contains(texts ask, fun text -> text.Contains("Ask / Plan 只读"))
    }

[<Fact>]
let composerDiscoversAndFiltersSkillSuggestionsThenInsertsAnExplicitSelection () =
    task {
        use harness = new Harness("janus-composer-skills-", ScriptedTurnEngine())
        let directory = Path.Combine(harness.Workspace, ".janus/skills/review")
        Directory.CreateDirectory directory |> ignore
        File.WriteAllText(Path.Combine(directory, "SKILL.md"), "---\nname: review\ndescription: Review project conventions\n---\nPRIVATE-BODY")
        harness.Host.CreateSession("Skills", harness.Workspace) |> ignore
        let initial = fst (init harness.Host harness.Workspace)
        let draft = "保留首行\n  第二行\n"
        let written = fst (update (ComposerChanged draft) initial)
        let choosing = fst (update OpenSkillMenu written)
        Assert.Equal(draft, choosing.Composer.Text)
        let cancelled = click "取消选择 Skill" choosing
        Assert.True(cancelled.Composer.Menu.IsNone)
        Assert.Equal(draft, cancelled.Composer.Text)
        let applied = click "选择 Skill · workspace/review" choosing
        Assert.True(applied.Composer.Menu.IsNone)
        Assert.Equal("/skill workspace/review\n" + draft, applied.Composer.Text)
        let typing = fst (update (ComposerChanged "/skill rev") initial)
        Assert.Equal("workspace/review", Assert.Single(ComposerBar.skillSuggestions typing.Composer.Text typing.Catalog.Knowledge).Id)
        let selected = click "选择 Skill · workspace/review" typing
        Assert.Equal("/skill workspace/review\n", selected.Composer.Text)
        let dollar = fst (update (ComposerChanged "检查改动 $rev") initial)
        let appliedDollar = click "选择 Skill · workspace/review" dollar
        Assert.Equal("/skill workspace/review\n检查改动 ", appliedDollar.Composer.Text)
        let replacing = fst (update (ComposerChanged "/skill global/old\n检查 $rev") initial)
        Assert.Equal("/skill workspace/review\n检查 ", (click "选择 Skill · workspace/review" replacing).Composer.Text)
        Assert.DoesNotContain(texts dollar, fun text -> text.Contains("PRIVATE-BODY"))
        Assert.True((ComposerBar.skillQuery selected.Composer.Text).IsNone)
        Assert.Empty(ComposerBar.skillSuggestions "/skill missing" typing.Catalog.Knowledge)
        Assert.Empty(ComposerBar.skillSuggestions "/skill review prompt" typing.Catalog.Knowledge)
        Assert.True((ComposerBar.skillQuery "/skills").IsNone)
        Assert.DoesNotContain(texts typing, fun text -> text.Contains("PRIVATE-BODY"))
        let externalSession = harness.Host.CreateSession("External", harness.Workspace, "external")
        let externalModel = fst (update (SelectSession externalSession) typing)
        Assert.Empty(ComposerBar.skillSuggestions externalModel.Composer.Text externalModel.Catalog.Knowledge)
    }

[<Fact>]
let selectingSkillBeforeExistingDraftPreservesEntirePrompt () =
    task {
        use harness = new Harness("janus-skill-draft-", ScriptedTurnEngine())
        let dir = Directory.CreateDirectory(Path.Combine(harness.Workspace, ".janus/skills/review"))
        File.WriteAllText(Path.Combine(dir.FullName, "SKILL.md"), "---\nname: review\ndescription: Review changes\n---\nReview")
        harness.Host.CreateSession("Skills", harness.Workspace) |> ignore
        let initial = fst (init harness.Host harness.Workspace)
        let apply model = fst (update (AcceptCompletion (ComposerMenu.UseSkill "workspace/review")) model)
        for draft in [ "修复崩溃并保留日志"; "Keep this draft\n  and indentation"; "\n  code\n"; "ill typed" ] do
            let written = fst (update (ComposerChanged draft) initial)
            let command =
                [ "/"; "/s"; "/sk" ]
                |> List.fold (fun model prefix -> fst (update (ComposerEdited(prefix + draft, prefix.Length)) model)) written
            let choosing = fst (update (AcceptCompletion ComposerMenu.PickSkill) command)
            Assert.Equal("/skill workspace/review\n" + draft, (apply choosing).Composer.Text)
            let filtered = fst (update (ComposerEdited(choosing.Composer.Text.Insert(7, "rev"), 10)) choosing)
            Assert.Equal("/skill workspace/review\n" + draft, (apply filtered).Composer.Text)
        let mid = fst (update (ComposerEdited("检查 $review，继续", 7)) initial)
        Assert.Equal("/skill workspace/review\n检查 ，继续", (apply mid).Composer.Text)
        let english = fst (update (ComposerChanged "Keep this") initial)
        let dollar = fst (update (ComposerEdited("$revKeep this", 4)) english)
        Assert.Equal("/skill workspace/review\nKeep this", (apply dollar).Composer.Text)
    }

[<Fact>]
let completionReplacesTheWholeTokenAndKeepsFollowingText () =
    task {
        use harness = new Harness("janus-completion-span-", ScriptedTurnEngine())
        harness.Host.CreateSession("Input", harness.Workspace) |> ignore
        let initial = fst (init harness.Host harness.Workspace)
        let command = fst (update (ComposerEdited("/files", 4)) initial)
        let ran = fst (update (AcceptCompletion (ComposerMenu.Run "open-files")) command)
        Assert.Empty(ran.Composer.Text)
        for text, caret, path, expected in
            [ "看@README.md 然后继续", 6, "README.md", "看@README.md 然后继续"
              "看@README.md，继续", 6, "README.md", "看@README.md，继续"
              "查看@目录/说明.md 继续", 4, "目录/说明.md", "查看@目录/说明.md 继续"
              "看@\"src/two words.fs\" 继续", 13, "src/two words.fs", "看@\"src/two words.fs\" 继续" ] do
            let opening = fst (update (ComposerEdited(text, caret)) initial)
            let menu = opening.Composer.Menu.Value
            Assert.True(path.Contains(menu.Query.Term, StringComparison.OrdinalIgnoreCase))
            let result, _ = ComposerMenu.replace text menu.Query (if path.Contains(' ') then "@\"" + path + "\"" else "@" + path)
            Assert.Equal(expected, result)
    }

[<Fact>]
let truncatedMentionsOfferFolderSearchAndDiscardObsoleteResults () =
    task {
        use harness = new Harness("janus-mention-limit-", ScriptedTurnEngine())
        harness.Host.CreateSession("Files", harness.Workspace) |> ignore
        let initial = fst (init harness.Host harness.Workspace)
        let opening = fst (update (ComposerChanged "@") initial)
        let request model =
            match model.Composer.Menu.Value.Files with
            | ComposerMenu.Loading (token, directory) -> token, directory
            | _ -> failwith "Expected pending file scan"
        let token, _ = request opening
        let partialFiles = ComposerMenu.Available (MentionFileList([| "a.fs" |], true), "")
        let message = MentionFilesLoaded (token, partialFiles)
        let partialMenu = fst (update message opening)
        let missing = fst (update (ComposerChanged "@missing") partialMenu)
        Assert.Contains(texts missing, fun text -> text.Contains("仅搜索了部分文件"))
        Assert.DoesNotContain("没有匹配的文件或对话", texts missing)
        let narrowed = fst (update (ComposerChanged "@src/") missing)
        let nextToken, directory = request narrowed
        Assert.Equal("src", directory)
        Assert.NotEqual(token, nextToken)
        let typing = fst (update (ComposerChanged "@src/ta") narrowed)
        Assert.Equal(nextToken, fst (request (fst (update message typing))))
        Assert.Empty(ComposerActions.fileSubscriptions (fst (update CloseComposerMenu typing)))
        let results = ComposerMenu.Available (MentionFileList([| "src/target.fs" |], false), directory)
        let ready = fst (update (MentionFilesLoaded (nextToken, results)) typing)
        Assert.Contains("src/target.fs", texts ready)
        Assert.Empty(ComposerActions.fileSubscriptions ready)
        let noMatch = fst (update (ComposerChanged "@src/does-not-exist") ready)
        let _, selection = ComposerMenuView.view noMatch (Theme.palette Theme.Dark) ignore
        Assert.Equal(ComposerMenuView.NoMatch, selection)
        for key in [ Avalonia.Input.Key.Enter; Avalonia.Input.Key.Tab ] do
            Assert.Equal(Some CloseComposerMenu, ComposerMenuView.keyAction selection key Avalonia.Input.KeyModifiers.None)
    }

[<Fact>]
let mentionMenuInsertsAtCaretAndIgnoresLateWorkspaceResults () =
    task {
        use harness = new Harness("janus-mentions-", ScriptedTurnEngine())
        let other = harness.Host.CreateSession("设计讨论", harness.Workspace)
        let mutable error = null
        Assert.True(harness.Host.SetSessionWorkMode(other, "ask", &error), error)
        Assert.True(harness.Host.TryStartTurn(other, "沿用设计规范", &error), error)
        do! waitFor (TimeSpan.FromSeconds 8.) (fun () -> not (harness.Host.IsTurnActive other))
        let current = harness.Host.CreateSession("当前对话", harness.Workspace)
        Assert.True(harness.Host.SetSessionWorkMode(current, "ask", &error), error)
        let initial = fst (init harness.Host harness.Workspace) |> update (SelectSession current) |> fst
        let dir = Directory.CreateDirectory(Path.Combine(harness.Workspace, "src"))
        File.WriteAllText(Path.Combine(dir.FullName, "two words.fs"), "PRIVATE-FILE-BODY")
        let opening, _ = update (ComposerEdited("看@ 然后继续", 2)) initial
        let _, waiting = ComposerMenuView.view opening (Theme.palette Theme.Dark) ignore
        Assert.Equal(Some CloseComposerMenu, ComposerMenuView.keyAction waiting Avalonia.Input.Key.Enter Avalonia.Input.KeyModifiers.None)
        let completion = Threading.Tasks.TaskCompletionSource<Msg>()
        let _, subscribe = Assert.Single(ComposerActions.fileSubscriptions opening)
        use subscription = subscribe (fun msg -> completion.TrySetResult(msg) |> ignore)
        let! files = completion.Task.WaitAsync(TimeSpan.FromSeconds(10.))
        let visible = fst (update files opening)
        let candidates = texts visible
        Assert.Contains("src/two words.fs", candidates)
        Assert.DoesNotContain(candidates, fun text -> text.Contains("PRIVATE-FILE-BODY"))
        let picked = click "引用文件 · src/two words.fs" visible
        Assert.Equal("看@\"src/two words.fs\" 然后继续", picked.Composer.Text)
        Assert.True(picked.Composer.Menu.IsNone)
        let mentioned = click ("引用对话 · 设计讨论 · " + other) visible
        Assert.Equal(Some current, mentioned.SelectedSessionId)
        Assert.Contains(other, mentioned.Composer.Text)
        Assert.Contains("设计讨论", mentioned.Composer.Text)
        Assert.Contains("沿用设计规范", mentioned.Composer.Text)
        Assert.Contains("Ask mode (read-only)", mentioned.Composer.Text)
        let sent = fst (update Send mentioned)
        Assert.Empty(sent.Composer.Text)
        do! waitFor (TimeSpan.FromSeconds 8.) (fun () -> not (harness.Host.IsTurnActive current))
        let items = (requireSession current harness.Host).Turns.Head.Items
        Assert.Contains(items, function Janus.Ahp.UserMessage(_, text) -> text = mentioned.Composer.Text | _ -> false)
        let changed = fst (update (SelectSession other) opening)
        Assert.True((fst (update files changed)).Composer.Menu.IsNone)
        for text in [ "dev@example.com"; "https://example.com"; "a$b"; "$100"; "src/file"; "@readme " ] do
            Assert.True((fst (update (ComposerChanged text) initial)).Composer.Menu.IsNone, text)
    }

[<Fact>]
let reloadingKnowledgeUpdatesMetadataAndStaleSkillSelectionIsRejected () =
    task {
        use harness = new Harness("janus-settings-knowledge-reload-", ScriptedTurnEngine())
        let directory = Path.Combine(harness.Workspace, ".janus/skills/review")
        Directory.CreateDirectory directory |> ignore
        let path = Path.Combine(directory, "SKILL.md")
        File.WriteAllText(path, "---\nname: review\ndescription: Before\n---\nBODY")
        harness.Host.CreateSession("Skills", harness.Workspace) |> ignore
        let opened = fst (update (OpenSettings SettingsContract.Customizations) (fst (init harness.Host harness.Workspace)))
        File.WriteAllText(path, "---\nname: review\ndescription: After\n---\nBODY")
        let reloaded = click "重载 Customizations" opened
        Assert.Equal("After", Assert.Single(reloaded.Catalog.Knowledge.Value.Skills).Description)
        File.Delete path
        let stale = fst (update (CustomizationAction(SettingsContract.UseSkill "workspace/review")) reloaded)
        Assert.Contains("已不可用", feedbackMessage stale)
        Assert.Equal("", stale.Composer.Text)
        Assert.True(stale.Overlay.SettingsOpen)
    }

[<Fact>]
let trustRequiresCurrentLaunchReviewAndSynchronizesWithAnotherClient () =
    task {
        use harness = new Harness("janus-settings-customizations-", ScriptedTurnEngine())
        let directory = Path.Combine(harness.Workspace, ".janus", "mcp")
        Directory.CreateDirectory directory |> ignore
        let path = Path.Combine(directory, "desk.json")
        File.WriteAllText(path, """{"command":"echo","args":["REVIEW-SECRET"]}""")
        File.WriteAllText(Path.Combine(directory, "broken.json"), """{"command":""}""")
        let thread = harness.Host.CreateSession("Customizations", harness.Workspace)
        use otherClient = harness.Host.Subscribe()
        let initial, _ = init harness.Host harness.Workspace
        let opened = fst (update (OpenSettings SettingsContract.Customizations) initial)
        let second = fst (update (OpenSettings SettingsContract.Customizations) (fst (init otherClient harness.Workspace)))
        let visible = texts opened
        Assert.True(ShellQueries.customizationAlert opened.Catalog)
        Assert.False((fst (update Snapshot opened)).Catalog.DiscoveryPending)
        let pending, _ = update CustomizationsInvalidated opened
        let combined, commands = update CustomizationsInvalidated pending
        Assert.True(combined.Catalog.DiscoveryPending && combined.Catalog.DiscoveryDirty)
        Assert.Empty(commands)
        Assert.Contains("desk · 工作区", visible)
        Assert.Contains(visible, fun text -> text.Contains("broken.json"))
        Assert.DoesNotContain(visible, fun text -> text.Contains("REVIEW-SECRET"))
        Assert.False((row opened).Trusted)
        let blocked = fst (update (CustomizationAction(SettingsContract.TrustMcp(row opened, true))) opened)
        Assert.Contains("请先查看", feedbackMessage blocked)
        Assert.False((row blocked).Trusted)
        let reviewed = click "查看启动定义 · desk" opened
        Assert.Contains("REVIEW-SECRET", reviewed.Overlay.CustomizationReview.Value.Preview)
        File.WriteAllText(path, """{"command":"echo","args":["CHANGED-SECRET"]}""")
        let refreshed = reload (reviewed)
        Assert.True(refreshed.Overlay.CustomizationReview.IsNone)
        let stale = fst (update (CustomizationAction(SettingsContract.TrustMcp(row reviewed, true))) refreshed)
        Assert.False((row stale).Trusted)
        Assert.Equal(FeedbackState.Error, stale.Feedback.Last.Value.Tone)
        Assert.True(stale.Feedback.Last.Value.Persistent)
        let trusted = click "信任此定义 · desk" (click "查看启动定义 · desk" refreshed)
        Assert.True((row trusted).Trusted)
        Assert.True(trusted.Overlay.CustomizationReview.IsNone)
        let second = reload (second)
        Assert.True((row second).Trusted)
        let revoked = click "撤销信任 · desk" second
        Assert.False((row revoked).Trusted)
        let firstAgain = reload (trusted)
        Assert.False((row firstAgain).Trusted)
        Assert.Equal(thread, initial.SelectedSessionId.Value)
        Assert.DoesNotContain("REVIEW-SECRET", File.ReadAllText(Path.Combine(harness.Root, "rollout.jsonl")))
        Assert.DoesNotContain("CHANGED-SECRET", File.ReadAllText(Path.Combine(harness.Root, "rollout.jsonl")))
    }

[<Fact>]
let switchesAndOverridePickerChangeHostStateAndExplainReadOnlyModes () =
    task {
        use harness = new Harness("janus-settings-customizations-switch-", ScriptedTurnEngine())
        let directory = Path.Combine(harness.Workspace, ".janus", "mcp")
        Directory.CreateDirectory directory |> ignore
        File.WriteAllText(Path.Combine(directory, "desk.json"), """{"command":"echo"}""")
        let thread = harness.Host.CreateSession("Customizations", harness.Workspace)
        let opened = fst (update (OpenSettings SettingsContract.Customizations) (fst (init harness.Host harness.Workspace)))
        let trusted = click "信任此定义 · desk" (click "查看启动定义 · desk" opened)
        let disabled = click "desk · 工作区，已开启" trusted
        Assert.False((row disabled).Enabled)
        Assert.False((row disabled).Effective)
        let messages = ResizeArray<Msg>()
        Dispatcher.UIThread.Invoke(fun () ->
            let root = VirtualDom.create (view disabled messages.Add)
            let picker =
                root.GetLogicalDescendants()
                |> Seq.choose (function :? Button as b -> Some b | _ -> None)
                |> Seq.find (fun b -> AutomationProperties.GetName(b) = "desk · 当前对话：继承")
            let flyout = Assert.IsType<MenuFlyout>(picker.Flyout)
            let item = flyout.Items |> Seq.cast<MenuItem> |> Seq.find (fun item -> string item.Header = "启用")
            item.RaiseEvent(RoutedEventArgs(MenuItem.ClickEvent)))
        let overridden = fst (update (Assert.Single messages) disabled)
        Assert.Equal(McpOverride.Enable, (row overridden).Override)
        Assert.True((row overridden).Effective)
        let mutable error = null
        Assert.True(harness.Host.SetSessionWorkMode(thread, "ask", &error), error)
        let ask = reload (overridden)
        Assert.False((row ask).Effective)
        Assert.Contains(texts ask, fun text -> text.Contains("Turn 不会连接或调用 MCP"))
        let reloaded = click "重载 Customizations" ask
        Assert.Contains("已重载", feedbackMessage reloaded)
        let reviewed = click "查看启动定义 · desk" (click "撤销信任 · desk" reloaded)
        Assert.True(reviewed.Overlay.CustomizationReview.IsSome)
        let closed = fst (update CloseSettings reviewed)
        Assert.True(closed.Overlay.CustomizationReview.IsNone)
    }

[<Fact>]
let panelShowsEmptyAndExternalSupportBoundaries () =
    task {
        use harness = new Harness("janus-settings-customizations-empty-", ScriptedTurnEngine())
        let empty = fst (update (OpenSettings SettingsContract.Customizations) (fst (init harness.Host harness.Workspace)))
        Assert.Contains(texts empty, fun text -> text.Contains("选择一个对话"))
        harness.Host.CreateSession("External", harness.Workspace, "external") |> ignore
        let externalModel = fst (update (OpenSettings SettingsContract.Customizations) (fst (init harness.Host harness.Workspace)))
        let visible = texts externalModel
        Assert.Contains(visible, fun text -> text.Contains("向支持 HTTP 或 SSE 的 ACP Agent 转发"))
        Assert.Contains(visible, fun text -> text.Contains("HTTP / SSE 使用 transport 和 url"))
    }

[<Fact>]
let mountedSourceSwitchUsesTheReloadedDefinitionHash () =
    task {
        use harness = new Harness("janus-settings-customizations-mounted-", ScriptedTurnEngine())
        let directory = Path.Combine(harness.Workspace, ".janus", "mcp")
        Directory.CreateDirectory directory |> ignore
        let path = Path.Combine(directory, "desk.json")
        File.WriteAllText(path, """{"command":"echo","args":["before"]}""")
        harness.Host.CreateSession("Customizations", harness.Workspace) |> ignore
        let opened = fst (update (OpenSettings SettingsContract.Customizations) (fst (init harness.Host harness.Workspace)))
        let messages = ResizeArray<Msg>()
        let previous = Dispatcher.UIThread.Invoke(Func<_>(fun () -> view opened messages.Add))
        let root = Dispatcher.UIThread.Invoke(Func<Control>(fun () -> VirtualDom.create previous))
        File.WriteAllText(path, """{"command":"echo","args":["after"]}""")
        let refreshed = reload (opened)
        Assert.NotEqual((row opened).ConfigHash, (row refreshed).ConfigHash)
        Dispatcher.UIThread.Invoke(fun () ->
            VirtualDom.update (root, previous, view refreshed messages.Add)
            let sourceSwitch =
                root.GetLogicalDescendants()
                |> Seq.choose (function :? Button as button -> Some button | _ -> None)
                |> Seq.find (fun button -> AutomationProperties.GetName(button) = "desk · 工作区，已开启")
            sourceSwitch.RaiseEvent(RoutedEventArgs(Button.ClickEvent)))
        let changed = fst (update (Assert.Single messages) refreshed)
        Assert.False((row changed).Enabled, feedbackMessage changed)
        Assert.DoesNotContain("设置失败", feedbackMessage changed)
    }

[<Fact>]
let credentialPanelExposesReferencesAndCanForgetTheProtectedValue () =
    task {
        use harness = new Harness("janus-settings-mcp-credential-", ScriptedTurnEngine())
        let directory = Path.Combine(harness.Workspace, ".janus", "mcp")
        Directory.CreateDirectory directory |> ignore
        File.WriteAllText(Path.Combine(directory, "desk.json"), """{"command":"echo","credentials":{"API_TOKEN":{"local":"account"}}}""")
        let thread = harness.Host.CreateSession("Credentials", harness.Workspace)
        let opened = fst (update (OpenSettings SettingsContract.Customizations) (fst (init harness.Host harness.Workspace)))
        Assert.Contains(texts opened, fun text -> text.Contains("本机引用：account"))
        Assert.False((row opened).Credentials[0].Available)
        if OperatingSystem.IsWindows() then
            let mutable error = null
            let definition = row opened
            Assert.True(harness.Host.SaveMcpCredential(thread, definition.DefinitionId, definition.ConfigHash, "API_TOKEN", "private-ui-credential", &error), error)
            let refreshed = reload (opened)
            Assert.True((row refreshed).Credentials[0].Stored)
            Assert.DoesNotContain(texts refreshed, fun text -> text.Contains("private-ui-credential"))
            let forgotten = click "移除本机凭据 · API_TOKEN" refreshed
            Assert.False((row forgotten).Credentials[0].Stored)
            Assert.Contains("已移除", feedbackMessage forgotten)
    }

[<Fact>]
let passwordFormClearsInputOnSaveFailureAndCancelWithoutPuttingSecretInShellState () =
    task {
        use harness = new Harness("janus-settings-mcp-password-", ScriptedTurnEngine())
        let directory = Path.Combine(harness.Workspace, ".janus", "mcp")
        Directory.CreateDirectory directory |> ignore
        let path = Path.Combine(directory, "desk.json")
        File.WriteAllText(path, """{"command":"echo","credentials":{"API_TOKEN":{"local":"account"}}}""")
        let thread = harness.Host.CreateSession("Credentials", harness.Workspace)
        let opened = fst (update (OpenSettings SettingsContract.Customizations) (fst (init harness.Host harness.Workspace)))
        let mutable saved = 0
        let mutable closed = 0
        Dispatcher.UIThread.Invoke(fun () ->
            let form, clear = McpCredentialEditor.createForm harness.Host thread (row opened) "API_TOKEN" (fun () -> saved <- saved + 1) (fun () -> closed <- closed + 1)
            let controls = form.GetLogicalDescendants() |> Seq.toList
            let password = controls |> List.pick (function :? TextBox as box -> Some box | _ -> None)
            let save = controls |> List.pick (function :? Button as button when AutomationProperties.GetName(button) = "保存 MCP 凭据" -> Some button | _ -> None)
            Assert.Equal('*', password.PasswordChar)
            password.Text <- "form-private-credential"
            save.RaiseEvent(RoutedEventArgs(Button.ClickEvent))
            Assert.Equal("", password.Text)
            password.Undo()
            Assert.Equal("", password.Text)
            if OperatingSystem.IsWindows() then
                Assert.Equal(1, saved)
                Assert.Equal(1, closed)
            File.WriteAllText(path, """{"command":"changed","credentials":{"API_TOKEN":{"local":"account"}}}""")
            let successes, closes = saved, closed
            let labels () = controls |> List.choose (function :? TextBlock as t when t.IsVisible -> Some (string t.Text) | _ -> None)
            let before = labels ()
            password.Text <- "stale-private-credential"
            save.RaiseEvent(RoutedEventArgs(Button.ClickEvent))
            Assert.Equal("", password.Text)
            Assert.Equal(successes, saved)
            Assert.Equal(closes, closed)
            Assert.Contains(labels (), fun label -> not (String.IsNullOrWhiteSpace label) && not (List.contains label before))
            Assert.DoesNotContain(controls, fun control ->
                match control with
                | :? TextBlock as text -> (string text.Text).Contains("stale-private-credential")
                | _ -> false)
            password.Text <- "cancel-private-credential"
            let cancel = controls |> List.pick (function :? Button as button when string button.Content = "取消" -> Some button | _ -> None)
            cancel.RaiseEvent(RoutedEventArgs(Button.ClickEvent))
            Assert.Equal("", password.Text)
            password.Text <- "close-private-credential"
            clear ()
            password.Undo()
            Assert.Equal("", password.Text))
        Assert.DoesNotContain("form-private-credential", System.Text.Json.JsonSerializer.Serialize(Janus.Ahp.Codec.hostStateToDto(harness.Host.Snapshot)))
        Assert.True(opened.Overlay.CustomizationReview.IsNone)
    }
