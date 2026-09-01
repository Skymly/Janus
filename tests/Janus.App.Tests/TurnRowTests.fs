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
          Error = Some "interrupted" }
    Assert.Equal("Turn t1 (Aborted) interrupted", text turn)

[<Fact>]
let turnRowShowsLeftover () =
    let turn =
        { Id = "t1"
          Status = Aborted
          Items = []
          Error = Some "leftover" }
    Assert.Equal("Turn t1 (Aborted) leftover", text turn)

[<Fact>]
let turnRowHeadlineUsesReadableStatus () =
    let aborted =
        { Id = "t1"
          Status = Aborted
          Items = []
          Error = Some "interrupted" }
    Assert.Equal("Stopped — interrupted", headline aborted)
    Assert.Equal("Completed", headline { aborted with Status = Completed; Error = None })
