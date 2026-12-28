# Local Rules, Skills, Memory, MCP, Hooks, and Plugins

Phase 1 connects static Rules and global/workspace MCP files to Host trust decisions, enable switches, per-Session overrides, immutable Turn snapshots, independent protected credentials, a shared connection pool including legacy Session bindings, and Settings. The accepted scope and later phases are defined in [ADR-0006](adr/0006-customizations-declarative-plugins-and-primitives.md).

Phase 2 adds progressive Skill loading, global and workspace Markdown Memory, and path-dependent Rules. The Host owns discovery and filesystem capabilities; the built-in Runtime consumes a per-Turn snapshot. The desktop and attached AHP clients query metadata rather than scanning files or holding document bodies in shared state.

Phase 3 adds executable Hooks to the built-in MEAI Runtime and lets trusted `BeforeCompact` Hooks propose new Memory notes. It also connects remote MCP servers and forwards eligible MCP tools to External ACP agents.

Phase 4 packages Rules, Skills, MCP Servers, and Hooks as declarative Plugins. Janus manages each package's installation and activation in Settings under **Customizations → Plugins**.

## Skills and progressive disclosure

Use `<host-data>/customizations/skills/<folder>/SKILL.md` for global Skills and `<workspace>/.janus/skills/<folder>/SKILL.md` for workspace Skills. A package can contain optional `references/`, `scripts/`, and other text resources. Nothing in a Skill executes automatically.

```markdown
---
name: review
description: Review changes using this project's conventions
modes: [coding, cowork]
---
Read references/checklist.md, then inspect the relevant changes.
```

`name` and `description` are required. Names and package directory names begin with an ASCII letter/digit, contain only letters/digits, dots, dashes, or underscores, and have at most 80 characters. `modes` is optional and accepts `coding` and `cowork`. The bounded frontmatter subset supports plain/quoted scalars, string lists (inline or `-` entries), and folded/literal multiline descriptions. Unknown/duplicate fields, invalid UTF-8, invalid modes, missing metadata, oversized files, and scope escapes produce isolated diagnostics. This is a documented subset, not a general YAML loader.

At Turn start, the Host privately captures Skill bodies but gives the model only a bounded ID/name/description index. `LoadSkill(skill)` discloses the selected body; `ReadSkillResource(skill, path)` reads a bounded UTF-8 resource only after that Skill has been loaded. Resource paths must remain inside the package, including through symbolic links/junctions. Resources are read on demand from the filesystem and carry their own content hash. Reading a script returns text and grants no execution permission.

IDs use `global/<folder>` or `workspace/<folder>`. Both layers remain available. A plain Skill name prefers the workspace layer; duplicate names in that layer require a qualified ID. Use `/skill <id-or-name> [prompt]` to load one explicitly before the first model sample, or send it as Steer to load from the active Turn's snapshot before the next sample. An invalid selection is rejected before a Turn is started or a Steer is recorded. Composer suggestions and the Settings **使用 Skill** button insert this command while preserving an existing prompt. Metadata omitted from the model's index remains selectable by qualified ID.

## Two-layer Memory

Memory notes are transparent UTF-8 Markdown files at `<host-data>/customizations/memory/<name>.md` and `<workspace>/.janus/memory/<name>.md`. Both layers are additive: global preferences and workspace lessons can be read together across Sessions. A note's title comes from its first `# ` heading or filename; only ID/title metadata enters the initial index.

The Runtime exposes:

| Tool | Behavior |
| --- | --- |
| `ReadMemory(id)` | Read a qualified note ID and its version hash. |
| `SearchMemory(query, scope)` | Case-insensitive substring search in the current snapshot; `all`, `global`, or `workspace`; at most ten bounded excerpts. |
| `WriteMemory(scope, name, contents, expectedVersion?)` | Create or replace a note. `name` excludes `.md`; optional version protects a previously read note. |

Memory writes use the separate `WriteMemory` approval kind, so a `WriteFile` grant (including CoWork's default grant) does not authorize them. Auto policy asks for Memory approval; other policies and explicit grants follow the existing approval system. Ask and Plan expose only reading/searching and reject direct Memory writes at both Runtime and Host boundaries. The model is instructed to persist a preference or lesson only when the user asks to remember it. Configured `BeforeCompact` Hooks can propose notes through the same write path.

Writes reject recognized credential material, sensitive JSON fields, credential assignments, active provider keys, and known MCP credentials. Memory is not a credential store. Writes use a same-directory temporary file and atomic replacement, check cancellation before committing, serialize Janus writers with a per-note lock, and reject external changes since the Turn snapshot. A write updates its own Turn's readable snapshot; other Turns see it when they start. Plain Markdown files remain editable outside Janus. Lock files are local coordination artifacts and never enter the note index.

## Path-dependent Rules

Add `paths` frontmatter to a top-level `rules/*.md` file in either scope:

```markdown
---
paths:
  - "src/**/*.fs"
  - "tests/**/*.fs"
modes: [coding]
---
Follow the existing F# indentation and domain terminology.
```

Path patterns are anchored to the workspace root, support `*`, `?`, `**`, and `**/`, and use platform path case rules. Rooted paths, traversal, negation, brace expansion, and character classes are rejected. Dynamic Rules are excluded from static injection, including malformed/oversized path metadata. Root `AGENTS.md` remains a static Rule.

`ReadFile` loads matching Rules with the file content. `WriteFile` first loads any newly applicable Rules and returns without writing or requesting write approval; the model must review them and retry. `LoadPathRules(path)` lets the model load Rules before commands accessing known files. Janus does not infer arbitrary shell command file accesses. Loaded Rules stay in the Turn context, apply in global-then-workspace/ordinal filename order, and cannot change tool permissions.

## Snapshots, budgets, and observability

Skill bodies, Memory notes, and dynamic Rules are frozen at Turn start; queued Turns build their own snapshot when execution begins. Resource files are read on demand as described above. Editing configuration or reloading Settings affects future Turns. Skills, Memory, Rules and Hooks apply to the built-in Runtime, and their metadata can be inspected in Settings from an External Session. Existing inbound editor ACP uses the Host's built-in Turn path.

Each category in each scope accepts at most 128 entries; a larger category is skipped with a diagnostic. Each text document is limited to 64 KiB and metadata to 8,192 characters. Context budgets use an explicit approximation of UTF-8 bytes divided by four, rounded up:

| Content | Approximate token budget |
| --- | ---: |
| Initial Skills + Memory index | 2,048, split evenly |
| One Skill body/resource | 4,096 |
| Loaded Skills/resources per Turn | 8,192 |
| One Memory note | 2,048 |
| Loaded Memory per Turn | 4,096 |
| Active dynamic Rules per Turn | 2,048 |

Workspace entries have priority in the initial index and dynamic Rules budgets. On-demand Skill/Memory loads consume their category budget in request order. Truncation respects Unicode code points and is reported to the model/UI. Already loaded versions do not duplicate content. Loaded context is retained in Turn instructions and counted again before every model sample, so in-loop compaction cannot silently discard it. These content caps are estimates rather than a guarantee that all possible model context windows can hold the maximum combined budget.

Knowledge operations emit `CustomizationEvent` through the Runtime/Host boundary into lightweight AHP `ToolCall` Items under server `customizations`. These contain operation, ID, scope, version, status, and bounded counts; Skill/Memory/Rule bodies and search queries are not copied into those Items or `rollout.jsonl`. A completed Memory write is observable even if cancellation immediately follows the filesystem commit. Model-authored replies retain their existing behavior.

## Lifecycle Hooks

Define a Hook in `<host-data>/customizations/hooks/<name>.json` or `<workspace>/.janus/hooks/<name>.json`. Review its launch definition in Settings under Customizations and confirm trust for that configuration hash. For example, this Hook checks Git status after a `WriteFile` invocation.

```json
{
  "event": "PostToolUse",
  "tool": "WriteFile",
  "command": "git",
  "args": ["status", "--short"],
  "modes": ["coding"],
  "timeoutMs": 3000,
  "outputChars": 4096
}
```

The Hook name comes from the filename. A workspace definition takes precedence over a global definition of the same name. Hooks at each stage run in ordinal name order. `enabled` defaults to `true`, and `modes` defaults to both Coding and CoWork. `tool` is an optional exact function name for `PreToolUse` or `PostToolUse`. The Session override in Settings selects `Inherit`, `Disable`, or `Enable`. A Fork copies the override. Ordinary edits and enable changes take effect on the next Turn. Changing the launch configuration requires new trust. Revoking trust immediately prevents further launches from snapshots that already captured the definition.

The Host starts each command directly in the Turn workspace using the argument array. Executable names resolve against absolute `PATH` entries. Absolute executable paths and paths relative to the definition's scope root are also supported. Scripts can use an interpreter as their command. The child environment contains standard process variables and resolved credential bindings. It preserves `PSModulePath` when set so PowerShell Hooks can discover modules. The `credentials` object uses the same `local` and `env` references as MCP. Windows local Hook credentials use their own protected storage under `credentials/hook` and bind to the reviewed configuration. Ask, Plan, and External disable local Hook execution.

| Stage | Trigger |
| --- | --- |
| `BeforeTurnStart` | Before Skill loading, MCP discovery, and the first model sample. |
| `PreToolUse` | Before invoking a recognized, parsed model tool call. |
| `PostToolUse` | After an invoked tool returns or fails. The payload reports `Completed`, `Skipped`, `Declined`, or `Failed`. |
| `BeforeCompact` | Before applying successful history compaction or discarding messages during in-loop compaction. |
| `AfterTurnComplete` | After a successful model loop and before AHP closes the Turn. |

Each invocation takes one UTF-8 JSON object on standard input. The payload includes `stage`, an eligible `tool` name, and a scoped `path` for file tools when available. `PostToolUse` adds `outcome`. Tool contents, arbitrary command arguments, and tool results stay inside the Runtime. An exit code of `2` blocks the operation at `BeforeTurnStart` or `PreToolUse`. A blocked tool returns a result to the model and skips `PostToolUse`. Other nonzero exits, declined approvals, timeouts, and output limit violations are reported and the pipeline continues.

Hook launches have a separate `RunHook` approval kind. Auto and Assist request manual approval, and Bypass or an existing `RunHook` grant can satisfy the per-call gate. The default deadline is five seconds. `timeoutMs` and `outputChars` can tighten the ceilings supplied by `WorkspaceToolLimits` (`JANUS_COMMAND_TIMEOUT_MS` and `JANUS_COMMAND_OUTPUT_CHARS`). Standard output and standard error share one character budget. Timeout, output overflow, and Turn interruption stop the process tree when possible. AHP and rollout Items keep the Hook ID, stage, outcome, and safe metadata. Command arguments, credential values, and process streams stay out of those Items. The ACP adapter reports Hook progress with the same tool-call ID. [ACP Tool Calls](https://agentclientprotocol.com/protocol/v1/tool-calls#updating)

### Memory extraction during compaction

`BeforeCompact` receives `compaction` (`history` or `loop`) and a `messages` array with bounded user and assistant text from the portion being discarded. Credential-bearing text, reasoning, tool payloads, and the active prompt are excluded. The extractor runs only when compaction will be applied. A successful Hook can print one JSON object on standard output.

```json
{
  "memories": [
    {"scope": "workspace", "name": "build-convention", "contents": "Use the slnx file for local regression tests."}
  ]
}
```

Empty output proposes no notes. A compaction accepts up to four proposals. The Runtime validates names, scope, size, and credential material, then applies the existing `WriteMemory` approval and atomic, version-checked write. Existing notes keep their contents, and repeats of identical notes skip the write. The saved Markdown is available to subsequent Turns. The AHP Item carries safe write metadata and the source Hook ID.

## Configuration and lifetime

Definitions live in `customizations/mcp/<name>.json` under the Host data directory and `.janus/mcp/<name>.json` under the workspace. Each file supplies a stdio `command` and optional `args`, or an HTTP/SSE `transport` and `url`. All transports accept `enabled`, `modes`, and `credentials`. See the [README](../README.md#mcp-definitions-and-customizations) for the format and precedence.

The Host persists trust hashes, source enable decisions, and Session overrides in `customizations/mcp-state.json`; it keeps commands and arguments out of that state file, AHP action notifications, and new rollout records. Full launch previews are explicit point-to-point requests. Trust for a workspace definition is independent of another workspace's definition. A global trust decision applies to that global definition, while executable connections are isolated by workspace.

The Host acquires a connection lease for each selected MCP definition at Turn start. The configuration and resolved credential values are immutable for that lease, including for a connection that has not started yet. File and environment connections open when the built-in Runtime or External relay lists or calls tools. Session bindings preserve their explicit-confirmation startup behavior, and all subsequent Turn use flows through the same pool. Untrusted, disabled, shadowed, unsupported-mode, Ask, Plan, and missing-credential definitions are excluded before connection acquisition. Source disable and ordinary configuration changes retire old connections after existing leases and calls finish. Explicit trust revocation invalidates every handle for that definition immediately, including leases retired by an earlier configuration update.

Session binding pool identity includes the owning Session and server name, so identical legacy definition IDs in different Sessions cannot share trust or revoke each other. Replacement, detach, and clear are ordinary configuration changes; they preserve existing Turn leases. Explicit trust revocation reaches every generation of the logical Session binding. Host recovery, Fork, and ACP load/resume leave historical bindings pending. ACP reconciliation and workspace changes revoke old Session handles. The old immediate-disposal client map and `RevocableMcpClient` have been removed.

The Host manages environment definitions through the same snapshot path. `TurnRequest.HostManagesMcp` prevents `ModelTurnEngine` from separately instantiating environment servers. Explicit standalone Runtime callers retain their existing environment-client behavior.

The configuration parser remains bounded to 64 KiB per file and validates scope boundaries. Malformed files and startup/tool-discovery failures are isolated from valid siblings. The Settings projection contains only metadata, diagnostics, and rule character/truncation counts. Rules contents continue to go directly from the Host into Runtime snapshots.

## Remote MCP transports

Use `http` for a Streamable HTTP MCP endpoint. To connect to a legacy SSE server, set `transport` to `sse` and use its SSE URL.

```json
{
  "transport": "http",
  "url": "https://tools.example.com/mcp",
  "modes": ["coding", "cowork", "external"],
  "credentials": {
    "Authorization": { "local": "account", "env": "ACME_MCP_AUTHORIZATION" }
  }
}
```

Use an absolute HTTP or HTTPS URL without user information or a fragment. Put credential values in the referenced store or environment variable. For `Authorization`, supply the full header value, such as `Bearer <token>`. Values for remote headers use printable ASCII. Redirects are disabled and legacy SSE POSTs stay within the reviewed endpoint's origin. Changing transport, URL, modes, or references changes the trust hash. Review and authorize the definition in Customizations before the next Turn.

Streamable HTTP accepts JSON and SSE responses and propagates the negotiated protocol version and server-issued session ID. Remote discovery follows tool-list pagination and preserves object schemas. When a connection closes or its session expires, the next operation opens a new one. A failed tool call is never automatically replayed. The remote transports use the [official MCP C# SDK](https://github.com/modelcontextprotocol/csharp-sdk/releases/tag/v2.4.1).

## External ACP MCP forwarding

Set `JANUS_ACP_CLIENT_COMMAND` and optional `JANUS_ACP_CLIENT_ARGS` in the Host's environment before launching Janus. Use an absolute executable path or a name on `PATH`. The Host runs the ACP executable over stdio in the Turn's workspace. The agent uses its own credential configuration and receives standard process environment variables. With no command or in fake mode, Janus uses the scripted ACP loopback.

```powershell
$env:JANUS_ACP_CLIENT_COMMAND = 'C:\Tools\my-acp-agent.exe'
$env:JANUS_ACP_CLIENT_ARGS = '["--stdio"]'
```

Janus reads `mcpCapabilities` during ACP `initialize`. It prefers Streamable HTTP and uses legacy SSE with SSE-only agents. When an Agent advertises neither, `session/new` carries an empty `mcpServers` list. The `janus` relay binds an ephemeral port on `127.0.0.1` and uses a per-Turn bearer token. `session/new` carries that URL and temporary token. Upstream commands, endpoints, and credentials stay on the Host side. Framework-dependent runs need the ASP.NET Core 11 runtime supplied with the .NET 11 SDK.

The relay exposes the Turn's eligible stdio, HTTP, and SSE tools. The Agent can discover tools during `session/new` and call them during `session/prompt`. Janus applies its `McpTool` approval policy and projects results to the same AHP Items as built-in tool calls. Tool results retain content and structured data subject to credential redaction. Trust revocation prevents new calls from an existing lease, including calls waiting for approval. Completing or interrupting the Turn closes its relay. ACP transport negotiation is described in the [ACP session setup specification](https://agentclientprotocol.com/protocol/v1/session-setup#checking-transport-support).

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

There may be up to 32 bindings per definition. Stdio variable names and `env` references use ASCII letters, digits, and underscores, beginning with a letter or underscore. Remote targets use HTTP header names. Janus reserves transport headers such as `Host`, `Accept`, `Content-Type`, and `Mcp-Session-Id`. Target names are unique without regard to case. A `local` reference is a 1–64 character name beginning with an ASCII letter/digit and then containing letters, digits, dots, dashes, or underscores. References cannot contain secret literals or path traversal.

The Host first tries the referenced local credential on Windows, then the declared `env` fallback. Local credentials are encrypted with `PilotKeyStore.TrySaveProtected` using a separate `Janus.McpCredential/v1` entropy domain and files under `<host-data>/credentials/mcp/`. Entropy binds the definition ID, configuration hash, target variable, and local reference. Ciphertext copied to another definition or variable cannot be decrypted there; provider-key ciphertext is incompatible. The shared encryption primitive retains provider-key validation by default; MCP values have their own nonempty, 16,384-character, no-NUL validation and may contain Unicode or newlines. Non-Windows Hosts do not save plaintext credentials.

The Host injects resolved values into the MCP subprocess environment or the remote MCP request headers. Connections are keyed by configuration, workspace, owner/trust scope, and a private credential fingerprint. Rotation starts a new connection for the next Turn and preserves the old Turn's values. Removing a credential takes effect on the next Turn. Trust revocation disconnects immediately. A changed reference invalidates trust, and a changed executable configuration also invalidates the protected value's entropy binding. Existing stdio definitions retain their configuration hashes.

Known resolved values are removed from tool argument projections, approval summaries, outputs, and errors, including JSON escapes and unlabeled occurrences. Raw arguments still reach the server. The UI uses a password input outside Shell state, disables undo history, clears it on save/failure/cancel/close, and never reads a stored secret back from the Host. AHP has no credential export method. Saving a credential does not grant trust.

## Declarative Plugins

Create a folder with a UTF-8 `plugin.json` at its root. The manifest declares package-relative member paths with `/` separators. For Skills, list the directory containing `SKILL.md`. For Rules, MCP Servers, and Hooks, list the definition file and use the formats described above.

```json
{
  "schemaVersion": 1,
  "id": "repo-review",
  "version": "1.0.0",
  "name": "Repository review",
  "description": "Review conventions and tooling for this repository",
  "rules": ["rules/review.md"],
  "skills": ["skills/review"],
  "mcpServers": ["mcp/review.json"],
  "hooks": ["hooks/check.json"]
}
```

`schemaVersion`, `id`, and `version` are required. `id` is a lowercase name of up to 80 characters using ASCII letters, digits, dots, dashes, and underscores, starting with a letter or digit. `version` is a label of up to 80 ASCII characters and also permits `+`. `name`, `description`, and the four lists are optional, with one to 128 members total. Definition names within a member kind must have distinct file or folder names without regard to case. Plugin files and directories must use portable path segments. Absolute paths, traversal, symbolic links, junctions, and device files are rejected. A package can contain up to 256 filesystem entries and 8 MiB of files. The 64 KiB document limit applies to the manifest and each declared definition. Additional files can support declared members, such as a Skill's references. Only the declared members enter the customization catalogs.

Use **安装全局 Plugin** or **安装工作区 Plugin** and select the source folder. The Host validates the package, copies the files, and publishes the completed directory in `<host-data>/customizations/plugins/<id>` or `<workspace>/.janus/plugins/<id>`. Installation rejects an existing ID in the selected scope. You can also place a package directly in either directory under its exact manifest ID and reload Customizations. Invalid packages report diagnostics independently of other configurations.

Packages start disabled. The Host stores activation under its local data directory, including for workspace packages. Turning on a Plugin makes its members eligible at the next Turn start. Existing Turns retain their snapshots. Turning off a Plugin retires its MCP connections once their current Turn leases finish. Changing a package file, including an accompanying resource, requires enabling the new revision. MCP and Hook trust is reviewed independently for the new revision, and the existing credential, Mode, WorkMode, and approval rules govern execution.

Settings lists ID and member-name collisions for installed packages, including disabled packages. When both copies of a Plugin ID are enabled, the workspace package supplies all of its members in that workspace. For MCP Servers and Hooks, the usual scope priority applies. At the same scope a standalone definition wins, followed by packages in ordinal Plugin ID order. Rules are additive, with package Rules ordered by Plugin ID and member path before standalone Rules in the same scope. Skills retain their existing workspace preference and require a qualified ID when a name is ambiguous within a scope. A packaged Skill's ID uses `global/plugins/<id>/skills/<folder>` or `workspace/plugins/<id>/skills/<folder>`.

## AHP management

All methods require the existing authenticated AHP connection and a current `threadId`.

| Method | Additional arguments | Result / effect |
| --- | --- | --- |
| `thread/mcp-discover` | None | Source, stable definition ID, configuration hash, trust, enabled/override state, availability reason, connection state, rules budget, directories, diagnostics. No startup. |
| `customizations/knowledge` | None | Skill, Memory, path Rule, and Hook metadata, applicability, versions, and diagnostics. |
| `customizations/plugins` | None | Package revisions, activation state, declared member metadata, conflicts, and diagnostics for the current workspace. |
| `customizations/plugin-install` | `scope` (`Global` or `Workspace`), absolute `sourceDirectory` on the Host | Validate and install a local folder as disabled. |
| `customizations/plugin-set-enabled` | `scope`, `id`, `revision`, boolean `enabled` | Store the activation decision for the exact package revision. Future Turns use the decision. |
| `customizations/mcp-describe` | `definitionId`, `configHash` | Launch preview for exactly the reviewed configuration. No startup. |
| `customizations/mcp-set-trust` | `definitionId`, `configHash`, boolean `trusted` | Persist a trust grant or revoke all handles for the definition. A stale grant is rejected. |
| `customizations/mcp-set-enabled` | `definitionId`, `configHash`, boolean `enabled` | Persist source enable state; next Turn. |
| `customizations/mcp-credential-save` | `definitionId`, `configHash`, `variable`, `secret` | Point-to-point secret input; save encrypted on Windows. No secret in result or notification. |
| `customizations/mcp-credential-forget` | `definitionId`, `configHash`, `variable` | Remove the local value; next Turn. |
| `customizations/mcp-set-override` | `name`, `value`: `Inherit`, `Disable`, or `Enable` | Persist the current Session's override; next Turn. Fork copies these overrides. |
| `customizations/hook-describe` | `definitionId`, `configHash` | Point-to-point launch preview for the exact Hook configuration. |
| `customizations/hook-set-trust` | `definitionId`, `configHash`, boolean `trusted` | Persist exact-configuration trust or revoke further launches. |
| `customizations/hook-set-override` | `name`, `value` (`Inherit`, `Disable`, `Enable`) | Set the Hook override for the current Session starting next Turn. |
| `customizations/hook-credential-save` | `definitionId`, `configHash`, `variable`, `secret` | Save the scoped credential with Windows protection. |
| `customizations/hook-credential-forget` | `definitionId`, `configHash`, `variable` | Remove the scoped credential for future Turns. |
| `customizations/reload` | None | Read definitions and refresh all connected clients. No startup. |
| `customizations/directory` | boolean `workspace` | Safely create/resolve the selected scope's `mcp`, `rules`, `skills`, `memory`, `hooks`, and `plugins` directories for opening by the desktop client. |

`CustomizationsChanged` is a lightweight AHP notification action with no executable configuration. The pure Reducer leaves Session state unchanged; clients re-query the Host view. Durable decisions live in the Host state file, and the notification is not appended to the rollout. Existing Session binding method signatures and legacy pending-trust recovery remain compatible.

## Verification

`PluginTests` covers installation, invalid-package isolation, path containment, persisted activation, revision changes, deterministic conflict handling, and the four member types' Turn integration. The WebSocket and desktop Settings tests exercise installation and activation through the normal client entry points and check that other clients can refresh their views.

`ScopedMcpTests` covers precedence, inert discovery/reload/trust, exact configuration review, persisted decisions, workspace isolation, cross-Session reuse, deferred retirement, revocation of captured/retired/lazy handles, pending tool approvals, source enable switches, three-state overrides, modes, and error redaction. `ScopedMcpStdioTests` runs a real local stdio fixture through `CodingLiteTurnEngine` and MEAI with nested JSON Schema, approvals, tool failures, and process cleanup.

`RemoteMcpTests` exercises JSON and SSE Streamable HTTP responses, legacy SSE, connection reuse, credentials, session expiry, origin checks, and revocation. `ExternalAcpMcpTests` covers negotiated forwarding, empty MCP lists for unsupported agents, approval, decline, interruption, revocation, result redaction, relay cleanup, and a separate ACP process calling a stdio MCP tool.

`LocalAhpWebSocketTests` exercises the authenticated control plane and client notifications. `CustomizationsTests` mounts the Settings view and drives its review/trust/revoke buttons, source switch, override picker, reload action, stale-preview rejection, and support/empty states. It also patches an already-mounted view after a definition edit to verify that the source switch uses the new configuration hash. Environment-mutating Host test classes are isolated from other tests because each Host now resolves environment MCP definitions for its Turns.

`McpCredentialsTests` checks encryption domain/scope binding, Unicode and multiline values, environment fallback, immutable rotation/removal, schema validation, missing-value isolation, and redaction of arguments/approvals/results/errors/history. `McpCredentialStdioTests` verifies actual process environment injection and revocation before a pending approval is accepted. `ThreadMcpPoolTests` covers replacement/detach/clear during active Turns, in-flight disposal, independent trust scopes, stale-generation revocation, and Ask/Plan filtering. Settings tests also exercise the password form and its failure/cancel/close clearing paths.

`KnowledgeCatalogTests` covers discovery, duplicate names, metadata validation, Unicode/size/index limits, symlink and junction containment, scoped search, version conflicts, atomic writes, readonly modes, and path patterns. `KnowledgeToolsTests` exercises the real MEAI tool loop, progressive disclosure, retained context under compaction, approval isolation, decline/cancellation, credential rejection, write preflight, and lightweight events. `KnowledgeTurnTests` verifies Host/queued snapshots, slash selection, cross-Session/restart persistence, scripted mode, and rollout privacy. WebSocket and mounted Settings/Composer tests cover the corresponding client entry points.

`HookRegistryTests` and `HookTurnTests` cover scope precedence, exact trust, overrides, revocation during approval, lifecycle order, blocking, process limits, and Memory extraction during both history and in-loop compaction. WebSocket, mounted Settings, and ACP pipe tests verify the corresponding client paths.

Run the complete local regression suite without live-model tests:

```powershell
dotnet test Janus.slnx --nologo --filter "FullyQualifiedName!~MiniMax&FullyQualifiedName!~LmStudio"
```
