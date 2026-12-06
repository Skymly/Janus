# Janus

General-purpose desktop agent: one Runtime, Coding and CoWork modes, AHP host, ACP adapters.

Design plans and milestone records live in [`docs/plans/`](docs/plans/).

## Run desktop

First instance becomes Host and binds `127.0.0.1` (`JANUS_AHP_PORT`, default 8741). It writes a random token to `%AppData%\Janus\ahp-token` and accepts that value for the process lifetime. A second App process, `janus acp`, and any other AHP client read that file and send it as `token` on `initialize`. A missing or wrong token is rejected. The file does not stop a process running as the same user. One rollout: `%AppData%\Janus\rollout.jsonl`.

Fake model (UI and approval flow):

```powershell
$env:JANUS_FAKE = "1"
dotnet run --project src/Janus.App -- C:\path\to\workspace
```

Open **设置** at the bottom of the rail (or press `Ctrl+,`) for General, Sidebar, Models, Providers, and Shortcuts. Theme, default mode for new Threads, and Enter-to-send behavior are saved in `%AppData%\Janus\ui-settings.json`; rail layout remains in `ui-rail.json`. With Enter-to-send off, Enter inserts a line, Ctrl+Enter sends or steers, and Ctrl+Shift+Enter queues the next Turn. Provider credentials are never written to the UI settings file.

Open **设置 → 提供商** to configure built-in providers (`OpenAI`, `DeepSeek`, `OpenCode Go`) or add an OpenAI-compatible provider from the preset gallery or manually. Each provider card in the list displays inline balance, remaining quota, and reset countdown alongside **检测连通性**, **配置用量查询** (DeepSeek balance, OpenCode Go subscription usage, OpenRouter credits, or custom read-only GET JSON Pointer endpoints), and **配置** / **编辑**. **获取模型列表** discovers all available chat models from the provider endpoint and opens the multi-select picker dialog with search, select all/none, and metadata autofill (context window and reasoning levels). Each supported model has a configurable set of thinking levels and default level, and a Thread can override it or return to **跟随模型默认**.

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

`JANUS_PROVIDER=lmstudio` selects that block even if `MiniMax` is set. Loopback (`127.0.0.1` / `localhost`) does not need a key. See [docs/testing-local.md](docs/testing-local.md).

## Static rules

For built-in Coding and CoWork Turns, the Host reads `%AppData%\Janus\customizations\rules\*.md`, then `AGENTS.md` at the Thread's workspace root, then `.janus/rules/*.md` there. Files in each rules directory are ordered by filename (ordinal); nested directories are not scanned. Edits take effect on the next Turn. The 16,384-character budget includes separators: if the combined text exceeds the budget, later rules keep priority and the model receives a truncation notice. Workspace links that resolve outside the workspace are skipped. Rules guide the model; they do not grant tools or change approvals, and are not forwarded to external ACP agents.

## MCP definition discovery

The Host's read-only `thread/mcp-discover` AHP query (`threadId`) lists definition metadata and diagnostics without starting or connecting servers. Janus chooses this file layout for discovery; it is not prescribed by an ADR. Global definitions are top-level `%AppData%/Janus/customizations/mcp/*.json` (relative to the Host data directory); workspace definitions are top-level `<workspace>/.janus/mcp/*.json`. For example:

```json
{"command":"node","args":["server.js"]}
```

Names are case-sensitive filenames without `.json`, and must not be blank or padded with whitespace. Files must be UTF-8 JSON objects at most 64 KiB, with a nonblank string `command` and optional `args` array of strings; unknown or duplicate properties are invalid. Invalid, oversized, unreadable, or out-of-scope paths produce redacted diagnostics while valid siblings remain visible. Files are plaintext: do not put secrets in them. No new credential store is provided.

All candidates remain visible, ordered by name and then precedence: Thread override, environment, workspace, global. The preferred candidate can be pending or missing and is not necessarily runnable or trusted; file definitions do not inherit Thread trust and discovery does not register or start them. Configured environment slots are `JANUS_MCP_COMMAND` / `JANUS_MCP_ARGS` (`env`) and `JANUS_MCP_COMMAND_2` / `JANUS_MCP_ARGS_2` (`env2`). Existing runtime launch paths remain unchanged.

## Thread MCP trust

Register a Thread MCP definition, review its launch command and arguments, then explicitly trust it to start the server. Restored and Forked Threads, and editor load/resume, require confirmation again. Revocation immediately blocks new calls, including from an already running Turn; per-call approval still applies. New definitions are stored encrypted for the current Windows user; on other platforms they are memory-only and must be registered again after restart. Environment MCP configuration is unchanged.

MCP tools expose their full object input schemas, including nested values and empty objects; servers that omit a schema retain the legacy `text` argument. Tool and JSON-RPC failures are isolated to the call. Provider-safe tool names are deterministically disambiguated, with warnings for collisions and discovery failures. Approval and history projections mask recognizable credential fields and withhold argument summaries if a recognized credential is repeated elsewhere. All results and errors are withheld from history when inputs contain such fields, while successful results still reach the model. Servers remain responsible for validating arguments, and arbitrary unlabeled secrets cannot be reliably detected.

## First-party providers

Three curated providers are built in; no `providers.json` needed:

| ID | Model | Env var |
|---|---|---|
| `openai` | `gpt-5.4-mini` | `OPENAI_API_KEY` |
| `deepseek` | `deepseek-flash` | `DEEPSEEK_API_KEY` |
| `opencode-go` | `deepseek-v4.1-flash` | `OPENCODE_API_KEY` |

In the desktop app, open **模型提供商** (rail bottom, or the composer model menu) to verify and save a key. On Windows the key is encrypted with DPAPI (CurrentUser) into `%LOCALAPPDATA%\Janus\credentials\<id>.bin` — never `providers.json`, never the rollout, never sent over AHP. Other platforms use the environment variables above. Verification performs a single fixed GET probe (no chat is generated). Saving a key does not switch any Thread: pick `openai/gpt-5.4-mini` etc. in the composer model menu. Two same-user desktop processes share the saved store; the Host re-reads it for each model list and Turn.

Precedence: a custom `providers.json` entry with the same ID (case-insensitive) shadows the whole built-in pilot, including its catalog entry and authentication, so a paid key is never sent to a custom URL. Explicit `JANUS_PROVIDER=deepseek` binds that pilot only and never falls through to unrelated credentials. `opencode-go` defaults to `deepseek-v4.1-flash`; the legacy `hy3` remains selectable as `opencode-go/hy3` for explicitly pinned Threads (neither rewrites existing Threads). `opencode-go` targets the OpenCode **Go subscription** endpoint (`https://opencode.ai/inference/go/openai/v1`) intended for coding use, not pay-as-you-go; requests carry a stable per-Thread `x-opencode-session` header. A Go subscription is not a guarantee of zero charges: keep **Extra Usage** disabled in the OpenCode Console to avoid credit spillover. DeepSeek requests pin `"thinking":{"type":"disabled"}` on every chat completion. See [docs/testing-local.md](docs/testing-local.md) for details.

Real model (your acceptance). MiniMax Token Plan is picked up from the `MiniMax` env var automatically when no custom provider is selected. Or set an OpenAI-compatible key:

```powershell
$env:JANUS_API_KEY = "<key>"
$env:JANUS_MODEL = "gpt-4.1-mini"
$env:JANUS_BASE_URL = "https://api.openai.com/v1"
dotnet run --project src/Janus.App -- C:\path\to\workspace
```

Also accepts `OPENAI_API_KEY`.

## Run host / ACP

```powershell
dotnet run --project src/Janus.Cli -- host
dotnet run --project src/Janus.Cli -- acp
```

Fake model: `$env:JANUS_FAKE = "1"` or `--fake`. `janus acp` attaches to the running Host when the port is taken; otherwise it starts Host in-process. An attaching client reads `%AppData%\Janus\ahp-token` immediately before `initialize`. It does not write `%AppData%\Janus\acp\`.

## Test

```powershell
dotnet test Janus.slnx --filter "FullyQualifiedName!~MiniMax&FullyQualifiedName!~LmStudio"
```

## Local live model

Real-model checks use MiniMax (`MiniMax` env) or a local LM Studio server on `http://127.0.0.1:1234`. Local only, not CI. See [docs/testing-local.md](docs/testing-local.md).
