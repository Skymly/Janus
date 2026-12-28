module Janus.App.Support

open System
open Janus.Host
open Janus.Runtime

type Action =
    | Refresh
    | Inspect of string
    | Search of string
    | OpenArticle of string * string option
    | Propose of string * string
    | Decide of Guid * bool
    | Visit of string
    | Stop of string

type State =
    { Agents: AgentObservation list
      Sampled: DateTimeOffset option
      Focus: string option
      Evidence: DiagnosticSnapshot list
      Targets: (string * string * string) list
      Proposal: RepairProposal option
      Result: string option
      Query: string
      Hits: WikiHit list
      Article: WikiArticle option }

let empty =
    { Agents = []; Sampled = None; Focus = None; Evidence = []; Targets = []
      Proposal = None; Result = None; Query = ""; Hits = []; Article = None }

let private refresh (client: IAhpClient) state =
    try
        { state with Agents = client.ObserveAgents() |> Array.toList; Sampled = Some DateTimeOffset.Now }
    with _ -> { state with Agents = []; Sampled = None }

let private inspect (client: IAhpClient) id state =
    let current = refresh client state
    let evidence =
        [ "recent-errors"; "current-turn"; "current-worker"; "provider"; "mcp"; "current-session"; "gateway"; "product" ]
        |> List.map (fun area -> client.GetDiagnostics(id, area))
    let targets =
        [ match current.Agents |> List.tryFind (fun a -> a.SessionId = id && not a.Active)
                               |> Option.bind (fun a -> Option.ofObj a.Worker) with
          | Some worker when worker.State = "Faulted" ->
              yield "重启故障进程", "restart-worker", worker.WorkerId.ToString("N")
          | _ -> ()
          let mutable discovery = Unchecked.defaultof<McpDiscoveryResult>
          let mutable error = null
          if client.TryDiscoverSessionMcp(id, &discovery, &error) then
              for item in discovery.Definitions do
                  if item.Effective && item.Trusted && item.Connection <> McpConnectionState.Connected then
                      yield "重连 " + item.Name, "reconnect-mcp", item.DefinitionId ]
    { current with Focus = Some id; Evidence = evidence; Targets = targets
                   Proposal = None; Result = None; Article = None }

let update (client: IAhpClient) action state =
    match action with
    | Refresh -> refresh client state
    | Inspect id -> inspect client id state
    | Search query ->
        { state with Query = query; Hits = WikiCatalog.Current.Search(query) |> Seq.toList; Article = None }
    | OpenArticle(id, section) ->
        let wiki = WikiCatalog.Current
        let article =
            wiki.Read(id, Option.toObj section) |> Option.ofObj
            |> Option.orElseWith (fun () -> wiki.Read(id) |> Option.ofObj)
        { state with Article = article; Hits = []; Query = "" }
    | Propose(action, target) ->
        let proposal = state.Focus |> Option.bind (fun id -> client.ProposeRepair(id, action, target) |> Option.ofObj)
        { state with Proposal = proposal; Result = if proposal.IsNone then Some "前置条件不满足，请刷新证据。" else None }
    | Decide(id, approve) ->
        match state.Proposal with
        | Some proposal when proposal.Id = id ->
            try
                let decision = client.DecideRepair(id, approve)
                let message =
                    match decision.Outcome with
                    | "resolved" -> "复查：已解决"
                    | "unresolved" -> "复查：仍异常"
                    | "declined" -> "已拒绝，未执行"
                    | "stale" -> "授权已失效或目标已变更，未执行"
                    | _ -> "复查：无法确认"
                let fresh = inspect client proposal.SessionId state
                { fresh with Result = Some message }
            with _ -> { state with Proposal = None; Result = Some "结果无法确认，请重新查看证据，勿重复执行。" }
        | _ -> state
    | Stop _ | Visit _ -> state
