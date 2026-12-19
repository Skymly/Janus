module Janus.App.Tests.ThreadLabelTests

open Xunit
open Janus.Ahp
open Janus.App.ThreadLabel

[<Fact>]
let threadLabelMarksMode () =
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
    let session = { Session.empty with Threads = [ coding; cowork ] }
    Assert.Equal("Alpha — coding", threadLabel session coding)
    Assert.Equal("Alpha — cowork", threadLabel session cowork)
    Assert.NotEqual<string>(threadLabel session coding, threadLabel session cowork)
    Assert.Equal("Alpha", coding.Title)
    Assert.Equal("Alpha", cowork.Title)

[<Fact>]
let threadLabelMarksQueuedThread () =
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
    let session = { Session.empty with Threads = [ queued ] }
    Assert.Equal("Alpha — coding (queued)", threadLabel session queued)
    Assert.Equal("Alpha — coding", threadLabel session { queued with QueuedText = [] })

[<Fact>]
let threadLabelUsesSourceIdWhenSourceThreadIsGone () =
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
    let session = { Session.empty with Threads = [ orphan ] }
    Assert.Equal("Alpha（Fork 自 missing） — coding", threadLabel session orphan)
    Assert.Equal("Alpha", orphan.Title)
