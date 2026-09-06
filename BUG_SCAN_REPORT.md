# Janus bug and security scan

Scan of Skymly/Janus (AHP host, ACP adapters, Coding/CoWork runtime). High-confidence issues were fixed in this PR. Medium/low items below were not changed.

## Fixed (high confidence)

### 1. High — workspace path prefix bypass

- **Location:** `src/Janus.Runtime/WorkspacePath.cs`
- **Impact:** `StartsWith(root)` treated sibling directories as inside the workspace. Workspace `…/ws` allowed `…/ws-evil/secret.txt` via `../ws-evil/secret.txt`. Combined with unapproved `ReadFile` and CoWork’s default write grant, this is a sandbox escape.
- **Fix:** Require a directory-separator boundary (or an exact root match).

### 2. High — AHP WebSocket CSWSH (browser Origin)

- **Location:** `src/Janus.Host/AhpWebSocketServer.cs`
- **Impact:** Handshake did not check `Origin`. A web page could open `ws://127.0.0.1:8741` and call `thread/mcp-attach` (arbitrary local process) or `turn/start` / `approval/resolve`. Native `.NET` `ClientWebSocket` does not send `Origin`; browsers always do.
- **Fix:** Reject non-loopback `Origin`. Missing `Origin` still allowed for the desktop/CLI client.

### 3. High — ACP permission cancel left the Turn hung

- **Location:** `src/Janus.Protocols.Acp/AcpAgent.cs` (`RequestPermissionAsync`)
- **Impact:** Editor `cancelled` (or a 10-minute timeout) returned without `ResolveApproval`. The Host approval waiter never completed.
- **Fix:** Treat non-`selected` outcomes and timeouts as `Decline`.

### 4. High — AHP fan-out blocked the Host lock

- **Location:** `src/Janus.Host/AhpWebSocketServer.cs` (`OnActionApplied`)
- **Impact:** `SendAsync(…).GetResult()` ran while `JanusHost.Apply` held `_gate`. A stalled TCP window froze turns, approvals, and every other client.
- **Fix:** Send notices asynchronously; per-connection `SemaphoreSlim` still preserves order.

### 5. High — Fork copied MCP bindings but not live clients

- **Location:** `src/Janus.Host/JanusHost.cs`, `src/Janus.Host/ThreadMcp.cs`
- **Impact:** Reducer copied `McpBindings` on fork; `_threadMcp` did not. Same-process turns on the fork had no MCP until Host resume rehydrated from jsonl.
- **Fix:** Rehydrate MCP for the new thread after a successful fork.

### 6. High — corrupt `rollout.jsonl` crashed Host startup

- **Location:** `src/Janus.Host/RolloutStore.cs`
- **Impact:** `Codec.ofDto` / JSON parse threw on an unknown or malformed line, so the App/Host would not start.
- **Fix:** Skip unreadable lines and continue replay.

### 7. High — `RunCommandAsync` hardcoded `cmd.exe`

- **Location:** `src/Janus.Runtime/WorkspaceTools.cs`
- **Impact:** On Linux/macOS the tool threw `Win32Exception` (no `cmd.exe`) instead of running the approved command.
- **Fix:** `cmd.exe /c` on Windows, `/bin/sh -c` elsewhere.

## Also fixed (robustness)

- **AHP Handle exceptions:** `ReadLoopAsync` now returns `ok: false` instead of dropping the connection on `GetValue` / dispatch throws.
- **AHP inbound message cap:** 4 MiB per WebSocket frame assembly (unbounded `ArrayBufferWriter` was a local DoS).
- **ApprovalGate:** dispose `CancellationToken.Register` by awaiting the wait (callback leak on long-lived tokens).
- **MCP JSON-RPC errors:** `error` responses fail the pending call instead of looking like an empty success.
- **External ACP approvals:** unique id per permission request (`turnId:ext:{guid}`) so sequential permissions in one Turn do not collide.

## Not changed (medium / low)

| Severity | Item | Why not patched |
| --- | --- | --- |
| Medium | AHP loopback has no auth token. Any **local process** (Node, another app) can still attach without `Origin` and spawn MCP. | Second-window attach is the product. A token file would need an attach-path redesign. Origin check stops the browser case. |
| Medium | `thread/create` does not call `WorkspacePath.TryAccept` (unlike `thread/set-workspace`). Coding + empty workspace can make `Path.GetFullPath("")` throw in tools. | Changing `CreateThread` to fail would be an AHP API break; App/ACP already pass a cwd. |
| Medium | `ReadFile` has no approval. Inside a valid workspace this is by design; it was dangerous only with the prefix bypass. | Policy, not a defect after the path fix. |
| Low | `providers.json` may store plaintext `apiKey` under `%AppData%\Janus`. | Documented local config; `{env:NAME}` expansion exists. |
| Low | Junction/symlink reparse points are not resolved (`GetFullPath` ≠ final path). | OS-specific; no simple portable fix. |
| Low | `QueueAlreadyPending` exists on `ReduceError` but the reducer no longer uses it. | Dead code after 0.23 queue-list change. |

## Checked and not treated as bugs

- Loopback bind (`127.0.0.1`) for AHP; second process attach.
- CoWork default `WriteFile` grant (Mode policy).
- ACP `session/new` `mcpServers` spawning processes (editor-trusted stdin/stdout).
- Approval `AcceptForSession` persistence via rollout + `ThreadGrants`.
- MCP process kill-on-dispose (existing leak tests).
