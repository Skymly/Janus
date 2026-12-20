module Janus.Ahp.Tests.ItemProjectionTests

open Xunit
open Janus.Ahp

[<Fact>]
let operationStatusesSurviveSnapshotAndActionRoundTrips () =
    for status in [ CommandStatus.Running; CommandStatus.Completed; CommandStatus.Failed
                    CommandStatus.Declined; CommandStatus.Aborted; CommandStatus.Unknown ] do
        for item in [ CommandExecution("c", "check", status, "detail")
                      ToolCall("t", "janus.tools", "RunCommand", "{}", status, "detail") ] do
            Assert.Equal(item, item |> Codec.itemToDto |> Codec.itemFromDto)
            let action = ItemUpserted("t", "u", item)
            Assert.Equal(action, action |> Codec.toDto |> Codec.ofDto)

[<Fact>]
let surfaceThenTextCoversEveryItemKind () =
    let user = UserMessage("u", "hi")
    Assert.True((Item.surface user).Role.IsUserText)
    Assert.Equal("User: hi", Item.text user)
    Assert.Equal("Agent: yo", Item.text (AgentMessage("a", "yo")))
    Assert.Equal("Reasoning: think", Item.text (Reasoning("r", "think")))
    Assert.Equal("Command [Completed]: echo" + System.Environment.NewLine + "out", Item.text (CommandExecution("c", "echo", CommandStatus.Completed, "out")))
    Assert.Equal("File [Applied]: README.md" + System.Environment.NewLine + "+x", Item.text (FileChange("f", "README.md", "+x", FileChangeStatus.Applied)))
    Assert.Equal("Approval [Pending] WriteFile: write", Item.text (Approval("ap", "ap1", "WriteFile", "write", ApprovalStatus.Pending)))
    Assert.Equal("Tool [Completed] env/echo hi" + System.Environment.NewLine + "ok", Item.text (ToolCall("t", "env", "echo", "hi", CommandStatus.Completed, "ok")))
    Assert.Equal("Compaction through turn1: sum", Item.text (Compaction("k", "sum", "turn1")))
    let plan = Plan("p", "Edit", [ PlanStep.create "s1" "Write" PlanStepStatus.Completed ])
    Assert.Equal("Plan: Edit — [Completed] Write", Item.text plan)
    Assert.True((Item.surface plan).Role.IsPlanView)
