# HostState and Session Domain Naming

**Status**: Accepted. Partially supersedes the naming in [ADR-0002](0002-thread-turn-item.md)
and the corresponding terminology constraints in ADR-0007 and ADR-0008.

`Thread` collided with CLR threads and made execution identity ambiguous. Keep the
hierarchy and identities, but call the authoritative aggregate `HostState` and a
persistent conversation `Session` (including a controlled child). A Session can
outlive a connection or process. It has at most one foreground Turn. Items retain
their chronological order; Changesets remain derived by Session and Turn.

| Domain | Existing external contract |
| --- | --- |
| `HostState.Id` | AHP `initialize.sessionId`, `session/subscribe` resource |
| `HostState.Sessions`, `FocusedSessionId` | snapshot `threads`, `focusedThreadId` |
| `Session.Id` | AHP `thread/*`, `threadId`, `ahp-chat:`; ACP `session/*`, `sessionId` |
| `SubagentRef.ParentSessionId` | `parentThreadId` |

Codec and transport DTOs keep historical spellings including `ThreadCreated`,
`SubagentThreadCreated`, `StreamDelta`, `ThreadGrant` and `AcceptForSession`.
No log rewrite or new identity allocation is needed. The .NET rename requires
recompiling source consumers; there is no second legacy domain model. Transport
lifetimes (`LocalAhpSession`) and running Turn handles (`TurnSession`) remain
separate from persistent identity. Desktop continues to display “对话”.
