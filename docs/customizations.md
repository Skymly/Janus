# Customizations: Phase 1 MCP management

Phase 1 connects static Rules and global/workspace MCP files to Host trust decisions, enable switches, per-Thread overrides, immutable Turn snapshots, independent protected credentials, a shared connection pool including legacy Thread bindings, and Settings. The accepted scope and later phases are defined in [ADR-0006](adr/0006-customizations-declarative-plugins-and-primitives.md).

## Configuration and lifetime

Definitions live in `customizations/mcp/<name>.json` under the Host data directory and `.janus/mcp/<name>.json` under the workspace. Each file supplies `command`, optional `args`, optional `enabled`, optional `modes`, and optional `credentials`. See the [README](../README.md#mcp-definitions-and-customizations) for the format and precedence.

The Host persists trust hashes, source enable decisions, and Thread overrides in `customizations/mcp-state.json`; it keeps commands and arguments out of that state file, AHP action notifications, and new rollout records. Full launch previews are explicit point-to-point requests. Trust for a workspace definition is independent of another workspace's definition. A global trust decision applies to that global definition, while executable connections are isolated by workspace.

The Host acquires a connection lease for each selected MCP definition at Turn start. The configuration and resolved credential values are immutable for that lease, including for a connection that has not started yet. File/environment connections start when the built-in Runtime lists or calls tools. Thread bindings preserve their explicit-confirmation startup behavior, and all subsequent Turn use flows through the same pool. Untrusted, disabled, shadowed, unsupported-mode, Ask, Plan, and missing-credential definitions are excluded before connection acquisition. Source disable and ordinary configuration changes retire old connections after existing leases and calls finish. Explicit trust revocation invalidates every handle for that definition immediately, including leases retired by an earlier configuration update.

Thread binding pool identity includes the owning Thread and server name, so identical legacy definition IDs in different Threads cannot share trust or revoke each other. Replacement, detach, and clear are ordinary configuration changes; they preserve existing Turn leases. Explicit trust revocation reaches every generation of the logical Thread binding. Host recovery, Fork, and ACP load/resume leave historical bindings pending. ACP reconciliation and workspace changes revoke old Thread handles. The old immediate-disposal client map and `RevocableMcpClient` have been removed.

The Host manages environment definitions through the same snapshot path. `TurnRequest.HostManagesMcp` prevents `ModelTurnEngine` from separately instantiating environment servers. Explicit standalone Runtime callers retain their existing environment-client behavior.

The configuration parser remains bounded to 64 KiB per file and validates scope boundaries. Malformed files and startup/tool-discovery failures are isolated from valid siblings. The Settings projection contains only metadata, diagnostics, and rule character/truncation counts. Rules contents continue to go directly from the Host into Runtime snapshots.

## Independent MCP credentials

```json
{
  "command": "node",
  "args": ["C:/tools/server.js"],
  "credentials": {
    "API_TOKEN": { "local": "account", "env": "ACME_TOKEN" },
    "SERVICE_PASSWORD": { "env": "ACME_PASSWORD" }
  }
}
```

There may be up to 32 bindings per definition. Target variable names and `env` references use ASCII letters, digits, and underscores, beginning with a letter or underscore. Target names must also be unique without regard to case, matching Windows process environment behavior. A `local` reference is a 1–64 character name beginning with an ASCII letter/digit and then containing letters, digits, dots, dashes, or underscores. References cannot contain secret literals or path traversal.

The Host first tries the referenced local credential on Windows, then the declared `env` fallback. Local credentials are encrypted with `PilotKeyStore.TrySaveProtected` using a separate `Janus.McpCredential/v1` entropy domain and files under `<host-data>/credentials/mcp/`. Entropy binds the definition ID, configuration hash, target variable, and local reference. Ciphertext copied to another definition or variable cannot be decrypted there; provider-key ciphertext is incompatible. The shared encryption primitive retains provider-key validation by default; MCP values have their own nonempty, 16,384-character, no-NUL validation and may contain Unicode or newlines. Non-Windows Hosts do not save plaintext credentials.

Resolved values are injected through the child process's environment dictionary without mutating Host environment variables. Connections are keyed by configuration, workspace, owner/trust scope, and a private credential fingerprint. Rotation starts a new connection for the next Turn and preserves the old Turn's values. The same rule applies to credential removal; use trust revocation when immediate disconnection is needed. A changed reference invalidates trust, and a changed executable configuration also invalidates the protected value's entropy binding. Definitions without references retain their previous configuration hashes.

Known resolved values are removed from tool argument projections, approval summaries, outputs, and errors, including JSON escapes and unlabeled occurrences. Raw arguments still reach the server. The UI uses a password input outside Shell state, disables undo history, clears it on save/failure/cancel/close, and never reads a stored secret back from the Host. AHP has no credential export method. Saving a credential does not grant trust.

## AHP management

All methods require the existing authenticated AHP connection and a current `threadId`.

| Method | Additional arguments | Result / effect |
| --- | --- | --- |
| `thread/mcp-discover` | None | Source, stable definition ID, configuration hash, trust, enabled/override state, availability reason, connection state, rules budget, directories, diagnostics. No startup. |
| `customizations/mcp-describe` | `definitionId`, `configHash` | Launch preview for exactly the reviewed configuration. No startup. |
| `customizations/mcp-set-trust` | `definitionId`, `configHash`, boolean `trusted` | Persist a trust grant or revoke all handles for the definition. A stale grant is rejected. |
| `customizations/mcp-set-enabled` | `definitionId`, `configHash`, boolean `enabled` | Persist source enable state; next Turn. |
| `customizations/mcp-credential-save` | `definitionId`, `configHash`, `variable`, `secret` | Point-to-point secret input; save encrypted on Windows. No secret in result or notification. |
| `customizations/mcp-credential-forget` | `definitionId`, `configHash`, `variable` | Remove the local value; next Turn. |
| `customizations/mcp-set-override` | `name`, `value`: `Inherit`, `Disable`, or `Enable` | Persist the current Thread's override; next Turn. Fork copies these overrides. |
| `customizations/reload` | None | Read definitions and refresh all connected clients. No startup. |
| `customizations/directory` | boolean `workspace` | Safely create/resolve the selected scope's `mcp` and `rules` directories for opening by the desktop client. |

`CustomizationsChanged` is a lightweight AHP notification action with no executable configuration. The pure Reducer leaves Session state unchanged; clients re-query the Host view. Durable decisions live in the Host state file, and the notification is not appended to the rollout. Existing Thread binding method signatures and legacy pending-trust recovery remain compatible.

## Verification

`ScopedMcpTests` covers precedence, inert discovery/reload/trust, exact configuration review, persisted decisions, workspace isolation, cross-Thread reuse, deferred retirement, revocation of captured/retired/lazy handles, pending tool approvals, source enable switches, three-state overrides, modes, and error redaction. `ScopedMcpStdioTests` runs a real local stdio fixture through `CodingLiteTurnEngine` and MEAI with nested JSON Schema, approvals, tool failures, and process cleanup.

`LocalAhpWebSocketTests` exercises the authenticated control plane and client notifications. `CustomizationsTests` mounts the Settings view and drives its review/trust/revoke buttons, source switch, override picker, reload action, stale-preview rejection, and support/empty states. It also patches an already-mounted view after a definition edit to verify that the source switch uses the new configuration hash. Environment-mutating Host test classes are isolated from other tests because each Host now resolves environment MCP definitions for its Turns.

`McpCredentialsTests` checks encryption domain/scope binding, Unicode and multiline values, environment fallback, immutable rotation/removal, schema validation, missing-value isolation, and redaction of arguments/approvals/results/errors/history. `McpCredentialStdioTests` verifies actual process environment injection and revocation before a pending approval is accepted. `ThreadMcpPoolTests` covers replacement/detach/clear during active Turns, in-flight disposal, independent trust scopes, stale-generation revocation, and Ask/Plan filtering. Settings tests also exercise the password form and its failure/cancel/close clearing paths.

Run the complete local regression suite without live-model tests:

```powershell
dotnet test Janus.slnx --nologo --filter "FullyQualifiedName!~MiniMax&FullyQualifiedName!~LmStudio"
```

Remote transports, external ACP forwarding, Skills, Memory, Hooks, and Plugins remain scheduled for later ADR phases. Phase 1 is limited to stdio, the built-in Runtime, and existing inbound editor ACP bindings.
