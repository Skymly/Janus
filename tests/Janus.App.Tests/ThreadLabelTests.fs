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
          ForkedFrom = None
          Turns = []
          QueuedText = []
          McpName = ""
          McpCommand = ""
          McpArgs = "" }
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
          ForkedFrom = None
          Turns = []
          QueuedText = [ "next" ]
          McpName = ""
          McpCommand = ""
          McpArgs = "" }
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
          ForkedFrom = Some "missing"
          Turns = []
          QueuedText = []
          McpName = ""
          McpCommand = ""
          McpArgs = "" }
    let session = { Session.empty with Threads = [ orphan ] }
    Assert.Equal("Alpha (fork of missing) — coding", threadLabel session orphan)
    Assert.Equal("Alpha", orphan.Title)
