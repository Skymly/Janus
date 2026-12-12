module Janus.App.FeedbackState

open System
type FeedbackTone = Info | Success | Warning | Error

type FeedbackNotice =
    { Id: Guid
      Tone: FeedbackTone
      Message: string
      Persistent: bool }

type State =
    { Last: FeedbackNotice option
      Visible: FeedbackNotice list }

let empty =
    { Last = None
      Visible = [] }

let private publishWithPersistence persistent tone message state =
    let notice =
        { Id = Guid.NewGuid()
          Tone = tone
          Message = message
          Persistent = persistent }
    let visible =
        if notice.Persistent then
            state.Visible @ [ notice ]
        else
            (state.Visible |> List.filter (fun item -> item.Persistent)) @ [ notice ]
    { Last = Some notice
      Visible = visible }

let publish tone message state =
    publishWithPersistence (tone = Error) tone message state

let publishPersistent tone message state =
    publishWithPersistence true tone message state

let expire id state =
    { state with
        Visible =
            state.Visible
            |> List.filter (fun notice -> notice.Id <> id || notice.Persistent) }

let dismiss id state =
    { state with
        Visible = state.Visible |> List.filter (fun notice -> notice.Id <> id) }

let activeTransient state =
    state.Visible |> List.tryFindBack (fun notice -> not notice.Persistent)
