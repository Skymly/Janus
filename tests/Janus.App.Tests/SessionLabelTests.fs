module Janus.App.Tests.SessionLabelTests

open Xunit
open Janus.Ahp
open Janus.App.SessionLabel

[<Fact>]
let sessionLabelMarksMode () =
    let coding =
        { Id = "c"
          Title = "Alpha"
          Workspace = "ws"
          Mode = "coding"
          WorkMode = None
          ApprovalPolicy = None
          Model = None
          ThinkingLevel = None
          ContextWindowTokens = None
          FastMode = None
          Pinned = false
          Archived = false
          ForkedFrom = None
          Parent = None
          CreatedAtUtc = None
          UpdatedAtUtc = None
          Turns = []
          QueuedText = []
          Inputs = []
          McpBindings = []
          ForgottenKinds = [] }
    let cowork = { coding with Id = "w"; Mode = "cowork" }
    let hostState = { HostState.empty with Sessions = [ coding; cowork ] }
    Assert.Equal("Alpha — coding", sessionLabel hostState coding)
    Assert.Equal("Alpha — cowork", sessionLabel hostState cowork)
    Assert.NotEqual<string>(sessionLabel hostState coding, sessionLabel hostState cowork)
    Assert.Equal("Alpha", coding.Title)
    Assert.Equal("Alpha", cowork.Title)

[<Fact>]
let sessionLabelMarksQueuedSession () =
    let queued =
        { Id = "t"
          Title = "Alpha"
          Workspace = "ws"
          Mode = "coding"
          WorkMode = None
          ApprovalPolicy = None
          Model = None
          ThinkingLevel = None
          ContextWindowTokens = None
          FastMode = None
          Pinned = false
          Archived = false
          ForkedFrom = None
          Parent = None
          CreatedAtUtc = None
          UpdatedAtUtc = None
          Turns = []
          QueuedText = [ "next" ]
          Inputs = []
          McpBindings = []
          ForgottenKinds = [] }
    let hostState = { HostState.empty with Sessions = [ queued ] }
    Assert.Equal("Alpha — coding (queued)", sessionLabel hostState queued)
    Assert.Equal("Alpha — coding", sessionLabel hostState { queued with QueuedText = [] })

[<Fact>]
let sessionLabelUsesSourceIdWhenSourceSessionIsGone () =
    let orphan =
        { Id = "fork"
          Title = "Alpha"
          Workspace = "ws"
          Mode = "coding"
          WorkMode = None
          ApprovalPolicy = None
          Model = None
          ThinkingLevel = None
          ContextWindowTokens = None
          FastMode = None
          Pinned = false
          Archived = false
          ForkedFrom = Some "missing"
          Parent = None
          CreatedAtUtc = None
          UpdatedAtUtc = None
          Turns = []
          QueuedText = []
          Inputs = []
          McpBindings = []
          ForgottenKinds = [] }
    let hostState = { HostState.empty with Sessions = [ orphan ] }
    Assert.Equal("Alpha（Fork 自 missing） — coding", sessionLabel hostState orphan)
    Assert.Equal("Alpha", orphan.Title)
