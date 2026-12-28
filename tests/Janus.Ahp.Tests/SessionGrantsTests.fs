module Janus.Ahp.Tests.SessionGrantsTests

open Xunit
open Janus.Ahp

let private thread turns forgotten : Session =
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
    let granted = thread [ turn items ] SessionGrants.empty
    Assert.Equal<string list>([ "WriteFile" ], SessionGrants.live granted)
    Assert.Empty(SessionGrants.live (thread [ turn items ] [ "WriteFile" ]))

[<Fact>]
let forgetAppendsKindOnce () =
    let once = SessionGrants.forget SessionGrants.empty "WriteFile"
    Assert.Equal<string list>([ "WriteFile" ], once)
    Assert.Equal<string list>([ "WriteFile" ], SessionGrants.forget once "WriteFile")
    Assert.Equal<string list>([ "WriteFile" ], SessionGrants.forget once "")

[<Fact>]
let rememberRemovesKindSoRegrantWorks () =
    let forgotten = SessionGrants.forget SessionGrants.empty "WriteFile"
    Assert.Empty(SessionGrants.remember forgotten "WriteFile")
    Assert.Equal<string list>([ "WriteFile" ], SessionGrants.remember forgotten "RunCommand")
