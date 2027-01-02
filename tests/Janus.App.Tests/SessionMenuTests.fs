module Janus.App.Tests.SessionMenuTests

open System
open System.Text.Json
open Avalonia.Automation
open Avalonia.Controls
open Avalonia.FuncUI.VirtualDom
open Avalonia.Interactivity
open Avalonia.LogicalTree
open Avalonia.Threading
open Xunit
open Janus.Runtime
open Janus.Ahp
open Janus.App
open Janus.App.ExportOptions
open Janus.App.ShellModel
open Janus.App.Tests.WalkthroughHarness

[<Fact>]
let linksRoundTripOneIdAndRejectUnexpectedArguments () =
    let id = "分支 1/a?b#c"
    let link = SessionLink.create id
    Assert.StartsWith("janus://session/", link)
    Assert.Equal(Some id, SessionLink.tryParse link)
    Assert.Equal(ProgramArgs.LinkedSession id, ProgramArgs.sessionTarget [| "--fake"; "--open-session"; link |])
    Assert.Equal(ProgramArgs.LinkedSession id, ProgramArgs.sessionTarget [| link |])
    Assert.Equal(ProgramArgs.Default, ProgramArgs.sessionTarget [| "--fake"; "folder" |])
    Assert.Equal(ProgramArgs.InvalidLink, ProgramArgs.sessionTarget [| "--open-session"; link; "folder" |])
    for invalid in [ "file:///tmp"; "janus://session/"; "janus://session/a/b"; "janus://session/a?cmd=b"
                     "janus://session/.."; "janus://session/%00"; "janus://other/id" ] do
        Assert.Equal(ProgramArgs.InvalidLink, ProgramArgs.sessionTarget [| "--open-session"; invalid |])

[<Fact>]
let linksSelectTheRequestedSessionAtStartupAndInSearch () =
    task {
        use h = new Harness("janus-links-", ScriptedTurnEngine())
        let id = h.Host.CreateSession("Alpha", h.Workspace)
        let current = h.Host.CreateSession("Beta", h.Workspace)
        let startup target =
            ShellInit.initWithTarget (Some target) h.Host h.Workspace RailState.defaults None UserPreferences.defaults None |> fst
        let linked = startup id
        Assert.Equal(Some id, linked.SelectedSessionId)
        Assert.Equal("Alpha", linked.RailUi.TitleDraft)
        Assert.Equal(Strings.sessionUnavailable, feedbackMessage (startup "missing"))
        let other, _ = Shell.update (SelectSession current) linked
        let search, _ = Shell.update (RailFilterChanged (SessionLink.create id)) other
        Assert.Contains(id, search.RailUi.HistoryMatches)
        let selected, _ = Shell.update (OpenSessionLink id) search
        Assert.Equal(Some id, selected.SelectedSessionId)
        Assert.Equal("", selected.RailUi.RailFilter)
        let missing, _ = Shell.update (OpenSessionLink "missing") selected
        Assert.Equal(Some id, missing.SelectedSessionId)
        Assert.Equal(Strings.sessionUnavailable, feedbackMessage missing)
    }

[<Fact>]
let everyMenuTargetsItsOwnSessionIncludingAnInactiveRailRow () =
    task {
        use h = new Harness("janus-menu-", ScriptedTurnEngine())
        let first = h.Host.CreateSession("Alpha", h.Workspace)
        let second = h.Host.CreateSession("Beta", h.Root)
        let model, _ = Shell.init h.Host h.Workspace
        let active, _ = Shell.update (SelectSession second) model
        Dispatcher.UIThread.Invoke(fun () ->
            let messages = ResizeArray<Msg>()
            let root = VirtualDom.create (Shell.view active messages.Add)
            let button label =
                root.GetLogicalDescendants()
                |> Seq.pick (function :? Button as b when AutomationProperties.GetName b = label -> Some b | _ -> None)
            let item label (items: seq<obj | null>) =
                items |> Seq.pick (function :? MenuItem as m when AutomationProperties.GetName m = label -> Some m | _ -> None)
            let click (entry: MenuItem) expected =
                messages.Clear()
                entry.RaiseEvent(RoutedEventArgs(MenuItem.ClickEvent))
                Assert.Equal<Msg>(expected, Assert.Single messages)
            let check items id title workspace =
                let copy = (item Strings.menuCopy items).Items
                click (item Strings.copyLink copy) (CopySessionLink id)
                click (item Strings.copyWorkspace copy) (CopyText workspace)
                click (item Strings.copySessionId copy) (CopyText id)
                click (item Strings.copyTitle copy) (CopyText title)
                let export = (item Strings.menuExport items).Items
                click (item Strings.exportCustom export) (CustomizeExport id)
                for format in SessionExport.formats do
                    let name, _ = SessionExport.description format
                    click (item (Strings.exportAs name) export) (ExportSession(id, format))
                click (item Strings.openWorkspace items) (OpenSessionWorkspace id)
            let flyout label = Assert.IsType<MenuFlyout>((button label).Flyout).Items
            check (flyout "对话操作") second "Beta" h.Root
            check (flyout "对话操作 · Alpha") first "Alpha" h.Workspace
            let context = Assert.IsType<ContextMenu>((button "对话 · Alpha").ContextMenu)
            check context.Items first "Alpha" h.Workspace)
    }

[<Fact>]
let exportsPreserveInterleavedHistoryEscapeHtmlAndExcludeQueuedDrafts () =
    task {
        use h = new Harness("janus-export-", ScriptedTurnEngine())
        let id = h.Host.CreateSession("Alpha", h.Workspace)
        let session = requireSession id h.Host
        let turn: Turn =
            { Id = "t1"; Status = TurnStatus.Completed; Error = None; Usage = None; Origin = None
              Items = [ UserMessage("u", "你好 <script>alert(1)</script>")
                        AgentMessage("a", "before-action")
                        CommandExecution("c", "example", CommandStatus.Completed, "output ~~~ <img>")
                        AgentMessage("b", "after-action") ] }
        let target =
            { session with Title = "A/B: <title>"; QueuedText = [ "unsent" ]
                           Turns = [ turn; { turn with Id = "t2"; Status = TurnStatus.Failed
                                                       Items = []; Error = Some "failure <script>" } ] }
        for format in [ SessionExport.Markdown; SessionExport.Html ] do
            let text = SessionExport.render format target
            Assert.Contains("你好", text)
            Assert.Contains("failure", text)
            Assert.DoesNotContain("unsent", text)
            Assert.DoesNotContain("output ~~~", text)
            Assert.True(text.IndexOf("before-action") < text.IndexOf("example"))
            Assert.True(text.IndexOf("example") < text.IndexOf("after-action"))
        let html = SessionExport.render SessionExport.Html target
        Assert.DoesNotContain("<script>", html)
        Assert.DoesNotContain("<img>", html)
        Assert.Contains("&lt;script&gt;", html)
        Assert.Contains("~~~~text", SessionExport.renderAt DateTimeOffset.Now (preset Format.Markdown Scope.Trace) target)
        let json = SessionExport.render SessionExport.Json target
        Assert.DoesNotContain("unsent", json)
        use doc = JsonDocument.Parse json
        let turns = doc.RootElement.GetProperty("turns")
        Assert.Equal(id, doc.RootElement.GetProperty("session").GetProperty("id").GetString())
        Assert.Equal(2, turns.GetArrayLength())
        Assert.Equal("output ~~~ <img>", turns[0].GetProperty("items").[2].GetProperty("output").GetString())
        Assert.Equal("failure <script>", turns[1].GetProperty("error").GetString())
        Assert.Equal("Janus - 2026-12-01 - A_B_ _title.md", fileName (defaults Format.Markdown) (DateTimeOffset(2026,12,1,0,0,0,TimeSpan.Zero)) target.Title)
    }

let private sample (h: Harness) =
    let id = h.Host.CreateSession("发布记录", h.Workspace)
    let session = requireSession id h.Host
    let turn: Turn =
        { Id = "t1"; Status = TurnStatus.Completed; Error = None; Usage = None; Origin = None
          Items = [
              UserMessage("u", "请测试")
              Plan("p", "检查", [PlanStep.create "step" "启动" PlanStepStatus.Completed; PlanStep.create "next" "复核" PlanStepStatus.InProgress])
              ModelAttempt("a","Completed","{\"Step\":1}",CommandStatus.Completed,"telemetry-only")
              Reasoning("r","reasoning-only")
              FileChange("f1","file.txt","--- /dev/null\n+++ b/file.txt\n@@\n+first-patch",FileChangeStatus.Applied)
              FileChange("f2","file.txt","--- /dev/null\n+++ b/file.txt\n@@\n+second-patch",FileChangeStatus.Applied)
              ToolCall("tc","tools","search","{\"query\":\"internal-only\"}",CommandStatus.Completed,"private-output")
              ToolCall("t1:review","janus.checks","ReviewNeeded","visual-pending",CommandStatus.Completed,"review")
              AgentMessage("end", "### 完成\r\n\r\n**重点**\n\n~~~bash\n# comment\n~~~") ] }
    { session with Turns = [turn] }

[<Fact>]
let defaultDocumentsAndOptionalAppendixKeepTheCorrectFileVersions () =
    task {
        use h = new Harness("janus-document-", ScriptedTurnEngine())
        let s = sample h
        let md = SessionExport.render Format.Markdown s
        Assert.Contains("#### 完成\n", md)
        Assert.Contains("~~~bash\n# comment\n~~~", md)
        Assert.DoesNotContain("\r", md)
        Assert.Contains("- [x] 启动", md)
        Assert.Contains("- [ ] 复核（进行中）", md)
        Assert.Contains("计划 1/2", md)
        Assert.Contains("待复核 · 视觉待验收", md)
        Assert.Contains(SessionLink.create s.Id, md)
        for format in [Format.Markdown;Format.Html] do
            let normal = SessionExport.render format s
            Assert.DoesNotContain("telemetry-only", normal)
            Assert.DoesNotContain("private-output", normal)
            Assert.DoesNotContain("second-patch", normal)
            let appendix = SessionExport.renderAt DateTimeOffset.Now { defaults format with Patches = true } s
            Assert.DoesNotContain("first-patch", appendix)
            Assert.Contains("second-patch", appendix)
            let full = SessionExport.renderAt DateTimeOffset.Now (preset format Scope.Trace) s
            Assert.Contains("first-patch", full)
            Assert.Contains("second-patch", full)
            Assert.Contains("telemetry-only", full)
            let minimal = SessionExport.renderAt DateTimeOffset.Now (preset format Scope.Messages) s
            Assert.DoesNotContain("file.txt", minimal)
            Assert.DoesNotContain("telemetry-only", minimal)
            Assert.Contains("完成", minimal)
    }

[<Fact>]
let jsonHasTypedPlansToolsModelAttemptsAndUnicode () =
    task {
        use h = new Harness("janus-structured-", ScriptedTurnEngine())
        let s = sample h
        let json = SessionExport.render Format.Json s
        Assert.Contains("请测试", json)
        use document = JsonDocument.Parse json
        let root = document.RootElement
        Assert.Equal("1.0",root.GetProperty("schemaVersion").GetString())
        let items = root.GetProperty("turns").[0].GetProperty("items")
        Assert.Equal(s.Turns.Head.Items.Length,items.GetArrayLength())
        Assert.Equal(3, items[0].EnumerateObject() |> Seq.length)
        Assert.Equal("in_progress",items[1].GetProperty("steps").[1].GetProperty("status").GetString())
        Assert.Equal("model_attempt",items[2].GetProperty("type").GetString())
        Assert.Equal(1,items[2].GetProperty("metadata").GetProperty("Step").GetInt32())
        Assert.Equal("internal-only",items[6].GetProperty("arguments").GetProperty("query").GetString())
    }

[<Fact>]
let sharingOverridesRawContentAndScrubsBodyAndFilenameInEveryFormat () =
    task {
        use h = new Harness("janus-sharing-", ScriptedTurnEngine())
        let s = sample h
        let turn = s.Turns.Head
        let body = s.Workspace + "\n" + SessionLink.create s.Id + "\napi_key=example-sensitive-value\nBearer example-sensitive-value"
        let target = { s with Title = "password=example-sensitive-value"; Turns = [{turn with Items = UserMessage("secret",body)::turn.Items}] }
        for fmt in formats do
            let options = { preset fmt Scope.Trace with Share = true }
            let text = SessionExport.renderAt DateTimeOffset.Now options target
            for secret in [ "example-sensitive-value"; "internal-only"; "private-output"; "first-patch"; "telemetry-only"
                            "reasoning-only"; "janus-sharing-"; s.Id; "janus://"; "file.txt" ] do
                Assert.DoesNotContain(secret,text)
            Assert.Contains("请测试",text)
            Assert.DoesNotContain("example-sensitive-value",fileName options DateTimeOffset.Now target.Title)
    }

[<Fact>]
let htmlRendersMarkdownButNeverExecutesMessageMarkup () =
    let html = ExportDocument.htmlMessage """### Heading

**Bold** ~~strike~~ [safe](https://example.com)

| Name | Value |
| ---- | ----- |
| A    |    1  |

- [x] Test

<script>alert("x")</script>

[unsafe](javascript:alert(1)) ![image](https://example.com/tracker)
"""
    for mark in ["<h4>"; "<strong>"; "<del>"; "<table>"; "checkbox"; "href=\"https://example.com/\""; "&lt;script&gt;"] do
        Assert.Contains(mark,html)
    for unsafe in ["<script"; "javascript:"; "<img"; "/tracker"] do Assert.DoesNotContain(unsafe,html)

[<Fact>]
let customDialogAppliesPresetsAndPrivacyAndRemembersOnlyOptions () =
    let path = IO.Path.GetTempFileName()
    try
        let settings = { preset Format.Html Scope.Trace with Share = true }
        remember path settings
        Assert.Equal(settings,load path)
        Dispatcher.UIThread.Invoke(fun () ->
            let dialog = ExportDialog.create "Sample" settings
            try
                let find label =
                    dialog.GetLogicalDescendants()
                    |> Seq.pick (function :? Control as c when AutomationProperties.GetName c = label -> Some c | _ -> None)
                let share = Assert.IsType<CheckBox>(find Strings.exportShare)
                let tools = Assert.IsType<CheckBox>(find Strings.exportTools)
                let scope = Assert.IsType<ComboBox>(find Strings.exportScope)
                Assert.False(tools.IsEffectivelyEnabled)
                share.IsChecked <- Nullable false
                Assert.True(tools.IsEffectivelyEnabled)
                Assert.True(tools.IsChecked.GetValueOrDefault())
                scope.SelectedIndex <- int Scope.Messages
                Assert.False(tools.IsChecked.GetValueOrDefault())
            finally dialog.Close())
    finally IO.File.Delete path
