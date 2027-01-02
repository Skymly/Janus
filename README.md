# Janus

General-purpose desktop agent: one Runtime, Coding and CoWork modes, AHP host, ACP adapters.

Design plans and milestone records live in [`docs/plans/`](docs/plans/).

For approval scopes, temporary verification files, check results, stream retries and optional image transfer, see [长轮次、工具预算和产物预览](docs/streaming-and-artifacts.md). The separate vision route defaults to off. Each image transfer requires explicit consent.

## Run desktop

Desktop and `janus acp` discover or launch an independent `janus host` Gateway on `127.0.0.1` (`JANUS_AHP_PORT`, default 8741). A data directory has one writer even if clients specify different ports. `gateway.json` describes the running instance; clients read `%AppData%\Janus\ahp-token` for authenticated AHP `initialize`. A missing or wrong token is rejected. These files do not stop a process running as the same user. One rollout: `%AppData%\Janus\rollout.jsonl`.

The same Kestrel listener serves `GET /ready` with bearer authentication. `Janus` publishes .NET activities and metrics without prompt, workspace or credential labels. For local development only, set `JANUS_OTLP_ENDPOINT=http://127.0.0.1:4318` before starting `janus host` to export trace timing via OTLP/HTTP JSON. Export is off by default and drops spans under pressure; no collector is required.

Fake model (UI and approval flow):

```powershell
dotnet run --project src/Janus.App -- --fake C:\path\to\disposable-workspace
```

Use a disposable folder and check the active Session workspace before sending a prompt. The demo writes to README.md when granted write access. A new CoWork Session can default to `%AppData%\Janus\cowork` and grants writes automatically. A client requesting fake mode refuses to attach unless the running Host confirms scripted mode. Close the demo Host and clear any persistent JANUS_FAKE override before a real run. Normal model requests fail when no model is configured.

Right-click a Session in the sidebar or open **⋯** on its row or in the title bar. **复制** copies the deep link, workspace path, Session ID or displayed title. **在文件资源管理器中打开** opens that Session’s workspace. These actions also work on an inactive row without switching Sessions.

Paste a `janus://session/<id>` link into sidebar search (`Ctrl+Shift+F`) and press Enter. On Windows, copying a deep link from `Janus.App.exe` also registers the protocol for the current user if available. Following the link opens a Janus window for the local Session. The link grants no access to another machine or user.

**导出** reads all retained turns without changing the active Session. Markdown and offline HTML default to **完整对话** with messages, plans, activity summaries, usage and verification status. HTML supports navigation, theme switching and expandable activities. JSON defaults to **完整轨迹**, including raw tool data, intermediate patches and model diagnostics. Drafts and queued messages are excluded.

Use **导出 → 自定义导出…** for a messages-only copy, an optional cumulative patch appendix or a different set of details. The dialog remembers preferences in `ui-export.json`. **适合分享** omits local identifiers, workspace metadata, deep links and raw traces, and masks common credentials and paths in text. Always review message text, code and filenames before sharing.

JSON exports now use `schemaVersion: "1.0"`. Session metadata lives under `session`. The ordered `turns[].items[]` array uses type-specific fields, structured plan steps and parsed JSON tool arguments. Consumers of the previous unversioned format need to update their field mappings.

Open **设置** at the bottom of the rail (or press `Ctrl+,`) for General, Sidebar, Models, Providers, Customizations, and Shortcuts. Theme, default mode for new Sessions, and Enter-to-send behavior are saved in `%AppData%\Janus\ui-settings.json`; rail layout remains in `ui-rail.json`. With Enter-to-send off, Enter inserts a line, Ctrl+Enter sends or steers, and Ctrl+Shift+Enter queues the next Turn. Provider credentials are never written to the UI settings file.

Above an empty composer, use the workspace picker to search for a folder or add one, then choose **Code**, **Ask**, **Plan**, or **CoWork**. After the first message the mode menu moves to the composer footer. The sidebar workspace header provides search, sorting and an add button that saves a folder without switching the current Session. Ask, Plan, and Code share the same Coding Session. Switching between Coding and CoWork keeps an empty standalone Session, and opens a new Session when the menu shows **新对话**. Your draft follows the selection. The default for future Sessions stays unchanged.

Open **设置 → 提供商** to configure built-in providers (`OpenAI`, `DeepSeek`, `OpenCode Go`). Choose **添加提供商** to search 80 presets or enter an OpenAI-compatible endpoint manually. For [KiloGateway](docs/testing-local.md#kilogateway), search for `KiloGateway` or `Kilo Code`, enter a Kilo token or set `KILO_API_KEY`, then select a model in the composer.

Provider cards offer **检测连通性**, **配置用量查询** (DeepSeek balance, OpenCode Go subscription usage, OpenRouter credits, or custom read-only GET JSON Pointer endpoints), and **配置** / **编辑**. **获取模型列表** opens a searchable multi-select picker with metadata autofill (context window and reasoning levels) when the provider exposes a model list. Otherwise, keep the preset models or enter model IDs manually. A Session can override the model's thinking level or return to **跟随模型默认**.

Provider settings live in `%AppData%\Janus\providers.json` or the path set by `JANUS_PROVIDERS_PATH`. Keys entered in the Windows editor use DPAPI and remain tied to the configured API address. Environment-variable credentials are also supported. See [docs/testing-local.md](docs/testing-local.md) for file examples.

```json
{
  "model": "lmstudio/your-local-model",
  "providers": {
    "lmstudio": {
      "name": "LM Studio",
      "baseUrl": "http://127.0.0.1:1234/v1"
    }
  }
}
```

A Session selection takes priority over the saved `modelRoutes.main`, which takes priority over automatic provider selection. Check the selected model and endpoint before sending local test data. In automatic selection, `JANUS_PROVIDER=lmstudio` selects that block even if `MiniMax` is set. Loopback (`127.0.0.1` / `localhost`) does not need a key. See [docs/testing-local.md](docs/testing-local.md).

## Static rules

For built-in Coding and CoWork Turns, the Host reads `%AppData%\Janus\customizations\rules\*.md`, then `AGENTS.md` at the Session's workspace root, then `.janus/rules/*.md` there. Files in each rules directory are ordered by filename (ordinal); nested directories are not scanned. Edits take effect on the next Turn. The 16,384-character budget includes separators: if the combined text exceeds the budget, later rules keep priority and the model receives a truncation notice. Workspace links that resolve outside the workspace are skipped. Rules guide the model; they do not grant tools or change approvals, and are not forwarded to external ACP agents.

## MCP definitions and Customizations

Open **设置 → Customizations** with a Session selected to inspect Skills, Memory, path Rules, the static Rules budget, MCP sources, precedence, trust, connection state, and diagnostics. The Host's read-only `thread/mcp-discover` and `customizations/knowledge` AHP queries (`threadId`) supply this view without starting or connecting servers. Global definitions are top-level `%AppData%/Janus/customizations/mcp/*.json` (relative to the Host data directory); workspace definitions are top-level `<workspace>/.janus/mcp/*.json`. For example:

```json
{"command":"node","args":["C:/tools/server.js"],"enabled":true,"modes":["coding","cowork"],"credentials":{"API_TOKEN":{"local":"account","env":"ACME_TOKEN"}}}
```

Names are case-sensitive filenames without `.json` and must not be blank or padded with whitespace. Files must be UTF-8 JSON objects at most 64 KiB. The default `stdio` transport takes a nonblank `command` and an optional `args` array. Set `transport` to `http` for Streamable HTTP or `sse` for legacy SSE and provide a `url`. `enabled` defaults to true. `modes` accepts `coding`, `cowork`, and `external` and defaults to all three. `credentials` maps a process variable or HTTP header to a `local` Windows protected credential, an `env` fallback, or both. Unknown or duplicate fields and invalid files produce diagnostics while valid siblings remain visible. See the [transport and credential examples](docs/customizations.md#remote-mcp-transports).

In **设置 → Customizations**, use **设置本机凭据** to save a referenced value on Windows. The Host encrypts it with DPAPI in `%AppData%/Janus/credentials/mcp/`, independently of provider credentials and bound to the definition, reviewed configuration, target variable, and reference. Non-Windows Hosts use `env` references without creating a plaintext store. Definition files, launch previews, AHP notifications, and rollout history contain references/status only. Changing the command, arguments, applicable modes, or references requires trust confirmation again; protected credentials for the previous configuration must also be saved again. Rotating a value or removing it takes effect on the next Turn and preserves in-flight calls. Missing references exclude that MCP while other tools remain available. Secrets can contain Unicode and newlines, are limited to 16,384 characters, and cannot contain NUL.

All candidates remain visible, ordered by name and then precedence: Session binding, environment, workspace, global. A preferred pending, disabled, or missing definition shadows lower-priority definitions of the same name. File definitions require explicit trust after reviewing their launch command; trust is bound to the source, scope, and configuration hash, and command/argument/mode changes require confirmation again. Configured environment slots are `JANUS_MCP_COMMAND` / `JANUS_MCP_ARGS` (`env`) and `JANUS_MCP_COMMAND_2` / `JANUS_MCP_ARGS_2` (`env2`); these user-authored environment definitions are initially trusted and can be disabled or have trust revoked through the same panel.

Source enable switches and the current Session's **继承 / 禁用 / 启用** overrides are persisted by the Host in `%AppData%/Janus/customizations/mcp-state.json`. An Enable override does not grant trust or bypass mode restrictions. Ordinary edits, reloads, and enable changes apply to the next Turn; the Host automatically reads definitions when each Turn starts. The existing Turn keeps its configuration and connection lease. A connection is started lazily when its tools are needed and reused across Sessions in the same workspace. Old configurations are retired after their last Turn and in-flight call finish. Revoking trust immediately blocks new calls from all captured handles, including older configurations, and disconnects their connections. Regranting trust creates new handles and does not reactivate revoked ones. Tool calls still pass through `ApprovalGate`.

The panel can reload definitions and open global/workspace configuration directories. Its state comes from Host AHP queries, and trust, enable, and override changes notify all connected clients. Ask and Plan exclude MCP tools. External mode exposes eligible tools through a temporary loopback endpoint when the ACP agent advertises HTTP or SSE. See [External ACP setup](docs/customizations.md#external-acp-mcp-forwarding).

Skills use `customizations/skills/<folder>/SKILL.md` globally or `.janus/skills/<folder>/SKILL.md` in a workspace, with required `name` and `description` frontmatter. The model receives a bounded index and loads bodies/resources on demand; type `/skill` in Composer or select **使用 Skill** in Settings to choose one explicitly. Global and workspace Memory notes live under the corresponding `memory/*.md` directories, are shared across Sessions, and are read/searched on demand. Persistent Memory writes have their own approval kind; Ask/Plan remain readonly. Add a `paths` list to `rules/*.md` frontmatter for Rules loaded when matching workspace files are accessed. Loaded knowledge survives in-loop compaction; operation Items record metadata rather than document bodies. See [docs/customizations.md](docs/customizations.md) for examples, budgets, control methods, and regression coverage.

## Session MCP trust

Register a Session MCP definition, review its launch command and arguments, then explicitly trust it to start the server. Restored and Forked Sessions, and editor load/resume, require confirmation again. Session bindings now use the Host connection pool with a separate trust scope for each Session. Ordinary replacement, detach, and clear preserve the running Turn's configuration and retire the old connection after its last lease and in-flight call end. Explicit revocation reaches all generations of that Session binding immediately, including older snapshots awaiting approval; per-call approval still applies. Reconciliation on ACP load/resume revokes old handles and restores pending trust. New definitions are stored encrypted for the current Windows user; on other platforms they are memory-only and must be registered again after restart.

MCP tools expose their full object input schemas, including nested values and empty objects; servers that omit a schema retain the legacy `text` argument. Tool and JSON-RPC failures are isolated to the call. Provider-safe tool names are deterministically disambiguated, with warnings for collisions and discovery failures. Approval and history projections mask recognizable credential fields and withhold argument summaries if a recognized credential is repeated elsewhere. Pooled clients also redact the resolved credential values from arguments, outputs, and errors, including unlabeled and JSON-escaped occurrences; raw tool arguments still reach the MCP server. Unknown unlabeled secrets cannot be reliably detected. Servers remain responsible for validating arguments.

## First-party providers

Three curated providers are built in; no `providers.json` needed:

| ID | Model | Env var |
|---|---|---|
| `openai` | `gpt-5.4-mini` | `OPENAI_API_KEY` |
| `deepseek` | `deepseek-flash` | `DEEPSEEK_API_KEY` |
| `opencode-go` | `deepseek-v4.1-flash` | `OPENCODE_API_KEY` |

In the desktop app, open **模型提供商** (rail bottom, or the composer model menu) to verify and save a key. On Windows the key is encrypted with DPAPI (CurrentUser) into `%LOCALAPPDATA%\Janus\credentials\<id>.bin` — never `providers.json`, never the rollout, never sent over AHP. Other platforms use the environment variables above. Verification performs a single fixed GET probe (no chat is generated). Saving a key does not switch any Session: pick `openai/gpt-5.4-mini` etc. in the composer model menu. Two same-user desktop processes share the saved store; the Host re-reads it for each model list and Turn.

Precedence: a custom `providers.json` entry with the same ID (case-insensitive) shadows the whole built-in pilot, including its catalog entry and authentication, so a paid key is never sent to a custom URL. During automatic selection, `JANUS_PROVIDER=deepseek` binds that pilot only and never falls through to unrelated credentials. `opencode-go` defaults to `deepseek-v4.1-flash`; the legacy `hy3` remains selectable as `opencode-go/hy3` for explicitly pinned Sessions (neither rewrites existing Sessions). `opencode-go` targets the OpenCode **Go subscription** endpoint (`https://opencode.ai/inference/go/openai/v1`) intended for coding use, not pay-as-you-go; requests carry a stable per-Session `x-opencode-session` header. A Go subscription is not a guarantee of zero charges: keep **Extra Usage** disabled in the OpenCode Console to avoid credit spillover. DeepSeek Flash and supported V4 routes default to thinking off. Choose a thinking level in the composer model menu to override it for the current Session. See [docs/testing-local.md](docs/testing-local.md) for details.

Real model (your acceptance). MiniMax Token Plan is picked up from the `MiniMax` env var automatically when no custom provider is selected. Or set an OpenAI-compatible key:

```powershell
Remove-Item Env:JANUS_FAKE -ErrorAction SilentlyContinue
$env:JANUS_API_KEY = "<key>"
$env:JANUS_MODEL = "gpt-4.1-mini"
$env:JANUS_BASE_URL = "https://api.openai.com/v1"
dotnet run --project src/Janus.App -- C:\path\to\workspace
```

Also accepts `OPENAI_API_KEY`.

## Run host / ACP

```powershell
dotnet run --project src/Janus.Cli -- --version
dotnet run --project src/Janus.Cli -- host
dotnet run --project src/Janus.Cli -- acp
```

`janus --version` reports the local build without starting or attaching to a Host. In **设置 → 常规 → 关于 Janus**, compare the client with the connected Host, copy either full Git commit, or copy both sets of build details. The Host reports `hostBuild` only after AHP authentication. Older Hosts show as unknown; a mismatch does not block a connection. Each Turn keeps its original Host build.

`Directory.Build.props` sets the default `VersionPrefix` to `1.0.0`. Override it for a release with e.g. `dotnet build Janus.slnx -c Release -p:Version=1.2.3-rc.1`. AssemblyMeta captures the version and Git information at build time. ACP and MCP implementation identifiers and Janus HTTP User-Agent headers use the product version without `+` build metadata. Protocol versions are independent.

Fake model: `$env:JANUS_FAKE = "1"` or `--fake`. All clients must match the Gateway's scripted mode and version. To run under explicit console control, start `janus host` first and stop it with Ctrl+C. Closing all windows leaves ordinary Turns running and pending approvals unresolved; image inputs are tied to their submitting connection. Reconnecting clients authenticate again and load a fresh snapshot.

## Test

```powershell
dotnet test Janus.slnx --filter "FullyQualifiedName!~MiniMaxLiveTests&FullyQualifiedName!~LmStudioLiveTests"
```

## Local live model

Real-model checks use MiniMax (`MiniMax` env) or a local LM Studio server on `http://127.0.0.1:1234`. Local only, not CI. See [docs/testing-local.md](docs/testing-local.md).
