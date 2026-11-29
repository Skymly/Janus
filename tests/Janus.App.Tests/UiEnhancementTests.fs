module Janus.App.Tests.UiEnhancementTests

open System
open Xunit
open Janus.Ahp
open Janus.App
open Janus.App.Shell
open Janus.App.Tests.WalkthroughHarness
open Janus.Runtime

let private makeThread id title workspace mode turns pinned =
    { Id = id
      Title = title
      Workspace = workspace
      Mode = mode
      Model = None
      Pinned = pinned
      Archived = false
      ForkedFrom = None
      Turns = turns
      QueuedText = []
      McpBindings = []
      ForgottenKinds = [] }

[<Fact>]
let markdownParserHandlesHeadingsListsCodeAndInlines () =
    let inlines = MarkdownView.parseInlines "Hello **world** and `code` with *italics* and [docs](https://example.com)"
    Assert.Equal<MarkdownView.InlineSpan list>(
        [ MarkdownView.Text "Hello "
          MarkdownView.Bold "world"
          MarkdownView.Text " and "
          MarkdownView.Code "code"
          MarkdownView.Text " with "
          MarkdownView.Italic "italics"
          MarkdownView.Text " and "
          MarkdownView.Link("docs", "https://example.com") ],
        inlines)

    let doc = """# Summary

Paragraph line one.

- First item
- Second item

1. Step one
2. Step two

> Quoted note

```fsharp
let x = 42
```

---"""
    let blocks = MarkdownView.parseBlocks doc
    Assert.True(blocks.Length >= 7)
    match blocks[0] with
    | MarkdownView.Heading(1, [ MarkdownView.Text "Summary" ]) -> ()
    | other -> failwithf "Unexpected heading: %A" other
    match blocks[2] with
    | MarkdownView.BulletList items -> Assert.Equal(2, items.Length)
    | other -> failwithf "Unexpected bullet list: %A" other
    match blocks[3] with
    | MarkdownView.OrderedList items -> Assert.Equal(2, items.Length)
    | other -> failwithf "Unexpected ordered list: %A" other
    match blocks[4] with
    | MarkdownView.BlockQuote [ MarkdownView.Text "Quoted note" ] -> ()
    | other -> failwithf "Unexpected blockquote: %A" other
    match blocks[5] with
    | MarkdownView.CodeBlock("fsharp", "let x = 42") -> ()
    | other -> failwithf "Unexpected code block: %A" other
    Assert.Equal(MarkdownView.Rule, blocks[6])

[<Fact>]
let markdownParserHandlesUnclosedStreamingFence () =
    let partial = "Intro\n```csharp\nConsole.WriteLine(1);"
    let blocks = MarkdownView.parseBlocks partial
    Assert.Equal(2, blocks.Length)
    match blocks[1] with
    | MarkdownView.CodeBlock("csharp", "Console.WriteLine(1);") -> ()
    | other -> failwithf "Unexpected streaming code block: %A" other

[<Fact>]
let diffParserCountsAdditionsAndRemovalsExcludingHeaders () =
    let patch = """--- a/README.md
+++ b/README.md
@@ -1,3 +1,4 @@
 line1
-old line
+new line 1
+new line 2"""
    let parsed = DiffView.parse patch
    Assert.Equal(7, parsed.Length)
    let stats = DiffView.stats patch
    Assert.Equal(2, stats.Added)
    Assert.Equal(1, stats.Removed)
    Assert.Equal("+2 -1", DiffView.formatStats stats)
    Assert.Equal("", DiffView.formatStats { Added = 0; Removed = 0 })

[<Fact>]
let threadRailGroupsByWorkspaceAndFiltersByMode () =
    Assert.Equal("Janus", ThreadRail.workspaceName @"C:\Code\Skymly\Janus\" "coding")
    Assert.Equal("CoWork", ThreadRail.workspaceName "" "cowork")
    Assert.Equal("Default", ThreadRail.workspaceName "" "coding")

    let t1 = makeThread "1" "Fix bug" @"C:\Code\Alpha" "coding" [] false
    let t2 = makeThread "2" "Pinned task" @"C:\Code\Beta" "cowork" [] true
    let t3 = makeThread "3" "Add test" @"C:\Code\Alpha\" "coding" [] false
    let session = { Session.empty with Threads = [ t1; t2; t3 ] }

    let allRows = ThreadRail.rows session (Some "1") "" false
    let pinned, groups = ThreadRail.groupByWorkspace allRows
    Assert.Single(pinned) |> ignore
    Assert.Equal("2", pinned.Head.Id)
    Assert.Single(groups) |> ignore
    Assert.Equal("Alpha", groups.Head.Name)
    Assert.Equal<string list>([ "1"; "3" ], groups.Head.Rows |> List.map (fun r -> r.Id))

    let coworkOnly = ThreadRail.filterByMode (Some "cowork") allRows
    Assert.Single(coworkOnly) |> ignore
    Assert.Equal("2", coworkOnly.Head.Id)

[<Fact>]
let inspectorPlanDetailsAndConsoleEntriesExtractTurnArtifacts () =
    let turn =
        { Id = "turn1"
          Status = Completed
          Error = None
          Items =
            [ CommandExecution("c1", "dotnet test", CommandStatus.Completed, "Passed 10")
              ToolCall("tc1", "fs", "read", "README.md", CommandStatus.Completed, "hello")
              Plan("p1", "Ship UI", [ { Id = "s1"; Label = "Theme"; Status = Janus.Ahp.PlanStepStatus.Completed }; { Id = "s2"; Label = "Tests"; Status = Janus.Ahp.PlanStepStatus.InProgress } ]) ] }
    let t = makeThread "1" "UI" @"C:\Code\Janus" "coding" [ turn ] false
    let plans = Inspector.planDetails t
    Assert.Single(plans) |> ignore
    Assert.Equal(1, plans.Head.CompletedCount)
    Assert.Equal(2, plans.Head.TotalCount)

    let console = Inspector.consoleEntries t
    Assert.Equal(2, console.Length)
    Assert.Equal("Command", console[0].Kind)
    Assert.Equal("Tool", console[1].Kind)

[<Fact>]
let shellEnhancementsRenderInDarkAndLightThemesWithoutWindow () =
    task {
        use harness = new Harness("janus-ui-", ScriptedTurnEngine())
        let mutable model, _ = init harness.Host harness.Workspace
        Assert.Equal(Theme.Dark, model.ThemeMode)
        Assert.True(model.GroupByWorkspace)

        model <- fst (update ToggleTheme model)
        Assert.Equal(Theme.Light, model.ThemeMode)
        model <- fst (update ToggleTheme model)
        Assert.Equal(Theme.Dark, model.ThemeMode)

        model <- fst (update NewThread model)
        let threadId = Option.get model.SelectedThreadId

        model <- { model with Composer = "Add janus-0.1 to README and show git diff." }
        model <- fst (update Send model)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "Write" threadId harness.Host)
        model <- fst (update (Approve(threadId, pendingId "Write" threadId harness.Host, true)) model)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> hasPending "RunCommand" threadId harness.Host)
        model <- fst (update (Approve(threadId, pendingId "RunCommand" threadId harness.Host, true)) model)
        do! waitFor (TimeSpan.FromSeconds 5.0) (fun () -> isNull (harness.Host.FindActiveTurn threadId))

        model <- fst (update ToggleWorkspace model)
        model <- fst (update ToggleBottom model)
        model <- fst (update ToggleCommandMenu model)
        model <- fst (update (MoveCommandSelection 2) model)
        Assert.Equal(2, model.CommandSelectedIndex)

        model <- fst (update (SelectWorkspaceTab Chrome.Changes) model)
        view model ignore |> ignore
        model <- fst (update (SelectWorkspaceTab Chrome.Plan) model)
        view model ignore |> ignore
        model <- fst (update (SelectWorkspaceTab Chrome.Thread) model)
        view model ignore |> ignore
        model <- fst (update ToggleTheme model)
        view model ignore |> ignore
    }
