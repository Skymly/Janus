# Local-first Gateway

**Status**: Accepted. Changes process ownership, not the AHP resource model in ADR-0009.

Embedding the only writer in the first window made closing that window a
shutdown request for every other client. Desktop and ACP now discover or
launch `janus host` and attach over authenticated loopback AHP. The explicit
embedded entry points remain for tests. A local file lease, not a port or a
PID, owns the data directory from before replay until Host disposal. Discovery
metadata is advisory, published after readiness and contains no credentials.

An instance ID scopes sequence numbers and request receipts. Reconnection
reads the current token, checks build and engine mode and replaces the whole
snapshot. Never retry a mutation against another instance. Losing the final
connection does not approve, abort or restart ordinary work. Image submissions
retain their connection-bound source; disconnection cancels and releases them.
The UI PTY remains window-local. A stopped Gateway recovers from rollout, not
from an orphan process or an unconfirmed side effect.
