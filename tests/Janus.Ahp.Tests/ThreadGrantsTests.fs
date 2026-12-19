module Janus.Ahp.Tests.ThreadGrantsTests

open Xunit
open Janus.Ahp

let private thread turns forgotten : Thread =
    { Id = "t1"
      Title = "T"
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
      Turns = turns
      QueuedText = []
      Inputs = []
      McpBindings = []
      ForgottenKinds = forgotten }

let private turn items : Turn =
    { Id = "turn1"
      Status = TurnStatus.Completed
      Items = items
      Error = None
      Origin = None
      Usage = None }

[<Fact>]
let liveReadsAcceptedForSessionMinusForgotten () =
    let items =
        [ UserMessage("u", "hi")
          Approval("a", "ap1", "WriteFile", "write", ApprovalStatus.AcceptedForSession) ]
    let granted = thread [ turn items ] ThreadGrants.empty
    Assert.Equal<string list>([ "WriteFile" ], ThreadGrants.live granted)
    Assert.Empty(ThreadGrants.live (thread [ turn items ] [ "WriteFile" ]))

[<Fact>]
let forgetAppendsKindOnce () =
    let once = ThreadGrants.forget ThreadGrants.empty "WriteFile"
    Assert.Equal<string list>([ "WriteFile" ], once)
    Assert.Equal<string list>([ "WriteFile" ], ThreadGrants.forget once "WriteFile")
    Assert.Equal<string list>([ "WriteFile" ], ThreadGrants.forget once "")

[<Fact>]
let rememberRemovesKindSoRegrantWorks () =
    let forgotten = ThreadGrants.forget ThreadGrants.empty "WriteFile"
    Assert.Empty(ThreadGrants.remember forgotten "WriteFile")
    Assert.Equal<string list>([ "WriteFile" ], ThreadGrants.remember forgotten "RunCommand")
