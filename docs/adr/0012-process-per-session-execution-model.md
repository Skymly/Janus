# 0012. Run an active Session in an exclusive local Worker

Accepted. Extends ADR-0011. The executable Gateway uses a process adapter;
embedded callers that supply an ITurnEngine keep the in-process adapter.
Initially a controlled child runs in the Gateway. The parent reaches the same
orchestrator through a scoped capability, allowing independent child scheduling
without changing AHP.

Browsing, pinning and archiving allocate nothing. A slot owns at most one
process, retained briefly after completion. A fresh Turn replaces the execution
epoch, start data, approvals and capability set even when the PID is reused.
The process has no rollout writer. Its stdout is exclusively length-prefixed
versioned JSON. Model streaming, credentials, MCP, hooks, workspace leases,
review, frame storage and subagent operations are Gateway capabilities.
The private pipe and a fresh Worker ID provide association, not a sandbox
against arbitrary code running as the local user.

Backpressure is explicit: an event awaits projection acknowledgement; control
input uses a separate reader, bounded admission and generation checks. Missed
heartbeats trigger probing, not an invented exit. Cancellation escalates to
shutdown and tree termination. Only exit evidence is retained outside rollout.
Shutdown drains managed processes; reconnect never adopts an orphan.
