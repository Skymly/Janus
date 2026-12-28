# 0011. Keep execution identity and capabilities separate from AHP

Accepted. Extends ADR-0010.

The Gateway dispatches a versioned, allowlisted start value with a logical
workspace reference. A TurnRequest is never a wire object. Credentials, client
factories, live MCP leases and callbacks stay with their owner. AHP clients do
not speak the private execution protocol or choose a Worker identity.

Bind each execution to Session, Turn and generation. Compare that binding under
the same gate as projection before accepting an event. Register an approval
against its operation before publication. Only the first valid response wins;
a parent grant never expands a child's write scope. A disconnected client
cannot authorize work. Control and cancellation must not wait behind model
output. Bounded Steer admission is distinct from consumption acknowledgement.

All executors use the same path write leases and background/scan reservations
as workspace review. A lease is not proof that an external editor did not save:
recheck after approval. Check trust on every MCP invocation, not just discovery.
Read-only evidence is never a management capability. Record a tool claim
before execution; loss of completion evidence means Unknown, not permission to
retry. Only the Gateway projects events and appends rollout records.

This adds coordination and failure handling instead of handing each execution
a copy of mutable Host state. The initial adapter runs in-process so interface
errors can be distinguished from transport failures.
