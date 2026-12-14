module Janus.App.Tests.TurnRowTests

open Xunit
open Janus.Ahp
open Janus.App.TurnRow

[<Fact>]
let turnRowShowsInterrupted () =
    let turn =
        { Id = "t1"
          Status = Aborted
          Items = []
          Error = Some "interrupted"
          Origin = None
          Usage = None }
    Assert.Equal("Turn t1 (Aborted) interrupted", text turn)

[<Fact>]
let turnRowShowsLeftover () =
    let turn =
        { Id = "t1"
          Status = Aborted
          Items = []
          Error = Some "leftover"
          Origin = None
          Usage = None }
    Assert.Equal("Turn t1 (Aborted) leftover", text turn)
    Assert.Equal("Stopped — Host restarted before the turn finished", headline turn)
    Assert.Equal("Failed — HTTP 403 forbidden", headline { turn with Status = Failed; Error = Some "HTTP 403 forbidden" })

[<Fact>]
let turnRowHeadlineUsesReadableStatus () =
    let aborted =
        { Id = "t1"
          Status = Aborted
          Items = []
          Error = Some "interrupted"
          Origin = None
          Usage = None }
    Assert.Equal("Stopped — interrupted", headline aborted)
    Assert.Equal("Completed", headline { aborted with Status = Completed; Error = None })
