# Local live model tests

Janus real-model checks stay on the developer machine. They must not run in CI and must not persist keys.

## Offline reliability checks

From the repository root, run `dotnet test tests/Janus.Runtime.Tests --nologo --filter "FullyQualifiedName~NativeStartupTests" --logger "console;verbosity=detailed"`. On interactive Windows with the .NET 11 Windows Desktop targeting pack this builds and launches an isolated, nonactivating WinForms fixture. Verify the six scenario records, including clean shutdown and forced cleanup. Other environments exercise the unavailable-desktop result and the platform adapter only. No provider credentials are required.

The Windows background sampling tests use `pwsh.exe` (PowerShell 7 on `PATH`) for a child process that calls the three-argument `File.Move` and opens files with `FileShare.None`. Named events hold jobs open for the writer-first checks. The [Windows acceptance record](reliability-acceptance.md#windows-独占写入与覆盖式移动) includes the filters and controls.

The [acceptance record](reliability-acceptance.md) lists the offline gates, fixed-model journeys, required locally cached Avalonia packages and limits. Use disposable workspaces. Desktop project code is executable and requires normal command authorization. Image retention and per-image sharing are separate choices.

## Custom providers

OpenCode-style / CC Switch-style named providers live in `%AppData%\Janus\providers.json` (`JANUS_PROVIDERS_PATH` overrides). Comments and trailing commas are allowed. `provider` is an alias for `providers`.

The desktop provider editor writes formatted JSON when a configuration changes, which removes JSONC comments and trailing commas. Keys entered in the Windows editor are encrypted with DPAPI and bound to the API base address. The catalog stores a `localCredentialId` reference.

Set a model's `defaultThinkingLevel` to one of its supported levels. A Thread's explicit selection takes precedence. Defaults for supported built-in models live under the top-level `pilotThinkingDefaults` map, keyed by the qualified model ID. Built-in pilots (`openai`, `deepseek`, `opencode-go`) can also customize their active model list, display names, context windows, thinking levels, and default model under the top-level `pilotModels` map (keyed by pilot ID with `model` and `models`).

The editor recognizes the official DeepSeek, OpenCode Go, and OpenRouter usage APIs. OpenRouter credits use `OPENROUTER_MANAGEMENT_KEY` or a separately saved management key. A custom usage query can specify `{"kind":"custom","url":"https://llm.acme.example/usage","envName":"ACME_USAGE_KEY","fields":[{"label":"Remaining","path":"/data/remaining","unit":"USD"}]}` in a provider's `usage` field. The usage key is separate from the inference key. Set `"usage": {"kind":"disabled"}` to turn off automatic usage queries for an individual provider.

```json
{
  "model": "lmstudio/your-local-model",
  "providers": {
    "lmstudio": {
      "name": "LM Studio",
      "baseUrl": "http://127.0.0.1:1234/v1"
    },
    "acme": {
      "name": "Acme",
      "baseUrl": "https://llm.acme.example/v1",
      "env": ["ACME_API_KEY"],
      "models": {
        "qwen3-coder": { "name": "Qwen 3 Coder" }
      }
    }
  }
}
```

Also accepted: `activeProvider` / `model_provider`, `base_url` / `options.baseURL` / `settings.baseURL`, `env_key`, `{env:NAME}` in `apiKey`, and a providers array with `id`.

The Host uses the Thread's explicit model first, then the saved `modelRoutes.main`. An invalid pinned route fails instead of falling back. Neither of these catalog selections applies generic model or endpoint overrides. Before local evaluation, select the local model explicitly and check its endpoint.

With neither selection, automatic resolution uses the first match below.

1. `JANUS_PROVIDER` + catalog
2. Catalog `model` (`provider/model`) or `activeProvider`
3. `JANUS_API_KEY` / `OPENAI_API_KEY`
4. Loopback `JANUS_BASE_URL` (`127.0.0.1` / `localhost` only; dummy key `local`; model from `JANUS_MODEL` or `/v1/models`. LM Studio on port 1234 may also probe `/api/v0/models`)
5. `MiniMax` / `MINIMAX`
6. The only catalog provider

`JANUS_MODEL` and `JANUS_BASE_URL` can override automatically chosen custom providers. Built-in pilots keep their own endpoint and model selection. A selected remote provider with no key does not fall through to MiniMax.

### KiloGateway

Under **设置 → 提供商 → 添加提供商**, select **KiloGateway**. Create a [Kilo personal access token](https://app.kilo.ai/profile) with `kilo-gateway:inference` and enter it in the Windows editor or set `KILO_API_KEY` before starting the Host. Save the preset before selecting its models. Setting the variable alone does not register a provider.

The preset starts with `kilo-auto/efficient`, `openai/gpt-5.4-mini`, and `anthropic/claude-sonnet-4.6`. Keep the upstream prefix in the model field. For example, Janus sends `kilo-gateway/openai/gpt-6.3-astra` as `openai/gpt-6.3-astra`. The [Kilo model list](https://kilo.ai/docs/gateway/models-and-providers) is public. Fetching it checks reachability only. Sending a Turn can incur charges.

On the preset base URL `https://ai-gateway.kilo.ai/api/v1`, Janus sends `openai/gpt-5*` and `openai/gpt-6*` through `/responses` for compatibility with [Kilo's ChatGPT subscription connection](https://kilo.ai/docs/ai-providers/openai-chatgpt-plus-pro). Other models continue to use `/chat/completions`. Keep the base URL unchanged when switching models.

If **技术详情** shows `HTTP 403` with `account_restricted`, contact [Kilo support](https://kilo.ai/support) with the model ID, time and error code. Kilo has restricted the account. Janus recognizes that specific error on the Responses route and keeps the gateway's free-form message out of the session history. Other 403 responses can have different causes.

Janus keeps [Kilo Responses](https://kilo.ai/docs/gateway/api-reference#openai-responses-api) stateless. It uses [implicit prompt caching](https://developers.openai.com/api/docs/guides/prompt-caching/) at eligible message boundaries. A tool result can end a reusable prefix. Adding explicit markers to earlier user text would leave later tool results uncovered, so Janus keeps implicit writes enabled and sends no explicit-only mode or extra cache writes.

Within one Responses turn the runtime retains the outgoing progress observations and adds a snapshot only when progress changes. Compaction, a cleared board, a conflicting synthetic call ID or context pressure can reset this projection. Older observations are bounded separately from the latest snapshot. Replay and compaction use the original tool history. Other transports retain their single current observation.

The offline KiloResponsesTests compare consecutive SDK request bodies. WorkerReceivesResponsesCapabilityAndReportsAppendOnlyProgress checks the process boundary using an injected offline client. Inspect the request trace for the provider's actual cached input and the shared message count. A stable message prefix alone cannot guarantee a provider cache hit.

Kilo's [Responses endpoint](https://kilo.ai/docs/gateway/api-reference) is stateless. Janus sends `store: false` and replays tool results by `call_id`. To check routing, streaming and tool execution offline, run `dotnet test tests/Janus.Runtime.Tests --filter FullyQualifiedName~KiloResponsesTests`.

## First-party provider pilots

For built-in OpenCode Go, **获取模型列表** requests the [Go catalog](https://opencode.ai/docs/console/api/models/) using the configured key. **查看公开目录** requests the same endpoint without credentials. The public list can include models the workspace cannot call. Janus counts chat candidates separately from the raw records, which can include decision and embedding models. The picker also shows previously configured IDs missing from the selected catalog. Choose **应用** and then **保存** to change the models offered in the composer.

Three built-in pilots need no `providers.json`:

| ID | Model | Endpoint | Env var | Probe (GET, bearer) |
|---|---|---|---|---|
| `openai` | `gpt-5.4-mini` | `https://api.openai.com/v1` | `OPENAI_API_KEY` | `/v1/models/gpt-5.4-mini` |
| `deepseek` | `deepseek-flash` | `https://api.deepseek.com` | `DEEPSEEK_API_KEY` | `/user/balance` |
| `opencode-go` | `deepseek-v4.1-flash` | `https://opencode.ai/inference/go/openai/v1` | `OPENCODE_API_KEY` | `/inference/go/v1/usage` |

Desktop setup: rail bottom **模型提供商** or the composer model menu entry **管理提供商**. `验证并保存` runs one fixed permission probe against the registered probe URL and only writes the key after the probe passes. An empty input verifies the already-configured credential without writing anything. On Windows, keys are DPAPI-encrypted (CurrentUser scope, per-provider entropy) into `%LOCALAPPDATA%\Janus\credentials\<id>.bin` with atomic writes; elsewhere saving is refused and the env var is the only credential path. `移除本机密钥` deletes only the local slot and never touches the environment.

Notes:

- The probe checks permission only — it does not generate inference and does not prove quota. DeepSeek reports "authenticated but insufficient balance" when `is_available` is false; OpenCode Go parses `{"usage":{"rolling":...,"weekly":...,"monthly":...}}` and reports when any window is `rate-limited`.
- `opencode-go` is the Go **subscription** route (`/inference/go/...`) intended for coding use, not pay-as-you-go — but a subscription is not a guarantee of zero charges: disable **Extra Usage** in the OpenCode Console to avoid credit spillover. Chat requests carry `User-Agent: Janus/<product-version>` (without `+` build metadata) and a stable opaque per-Thread `x-opencode-session` header (SHA256 of the Thread ID; differs across Threads).
- DeepSeek Flash, V4 Flash, V4.1 Flash and V4 Pro on DeepSeek direct and OpenCode Go default to Off. Select the model menu → 思考级别 → Low, High or Max to enable thinking for a Thread. Reset with 跟随模型默认. The request sets `thinking.type` and sends `reasoning_effort` only when enabled. The client retains reasoning for tool replay in memory within the Turn. For a local wire check run `dotnet test tests/Janus.Runtime.Tests --filter FullyQualifiedName~ThinkingReplaysToolCalls` (simulated responses).
- `opencode-go` default vs explicit: when `JANUS_PROVIDER=opencode-go` selects the built-in provider, an unpinned Thread uses `deepseek-v4.1-flash`; saving a Go key alone does not change the global default; `opencode-go/hy3` stays in the catalog while a credential exists so Threads already pinned to it keep working — nothing rewrites the rollout. Note Go workspace policy may require Global region permission for some models; a `RegionError`/`DataPolicyError` 403 then means adjusting workspace policy, not the key.
- Redirects and cookies are disabled for pilot traffic, and non-success provider responses are sanitized before the SDK parses them, so provider bodies cannot leak keys or raw payloads into errors.
- A custom `providers.json` provider with the same ID (case-insensitive) shadows the whole pilot — catalog entry and credentials — so the saved key can never migrate to a custom base URL.
- `JANUS_PROVIDER=<pilot>` binds that pilot explicitly; without its own key it fails instead of falling back to generic or unrelated credentials.
- Go 403 troubleshooting: a passing `GET /inference/go/v1/usage` probe does **not** prove entitlement to call the model — inference is authorized separately per workspace, region and data policy. On a 403 Janus reports the provider's structured error type when it is one of the documented ones: `EntitlementError` (check the key's workspace Go subscription and account entitlement in the OpenCode Console), `RegionError` (inference rejected by region policy), `DataPolicyError` (rejected by workspace data/privacy settings). Anything else is reported as a generic Go refusal. Do not clear the saved key or rollout and do not switch to pay-as-you-go routes; none of those address an entitlement/policy refusal. If Visual Studio breaks on the SDK exception while debugging, press **F5 (Continue)** — do not terminate — so the Runtime can record the turn as `Failed` with the sanitized reason instead of leaving an in-progress turn behind. If you only see an old recovered turn (`Stopped — Host restarted before the turn finished`), start a fresh Coding Thread, select `opencode-go/deepseek-v4.1-flash` (or the legacy `opencode-go/hy3` if your workspace requires it), and retry one short prompt yourself (this counts as inference). When sharing diagnostics, share only the sanitized status/error type — never credentials, logs containing request details, or whole provider responses. Reference: [OpenCode Go docs](https://opencode.ai/docs/console/go/).
- Qualified model IDs appear in the Host catalog only while a credential exists: `openai/gpt-5.4-mini`, `deepseek/deepseek-flash`, `opencode-go/deepseek-v4.1-flash` (plus legacy `opencode-go/hy3`). Saving a key does not change any Thread; removing it makes the next Turn start fail with a credential error while the rollout keeps only the model reference.
- Identity and routing: the model picker uses the qualified selector (`opencode-go/deepseek-v4.1-flash`), while each Janus-local Turn carries the requested provider/model IDs in its system instructions so the assistant can answer identity questions from the routing it was actually given. Those instructions only record what Janus *requested* — they never verify what backend, developer, or client interface actually served the response, and a requested ID is not proof of either. Instructions are built per Turn; older Turns in the rollout are unchanged.


## MiniMax

| Item | Value |
|---|---|
| Env var | `MiniMax` (also accepts `MINIMAX`) |
| Endpoint | `https://api.minimaxi.com/v1` (China OpenAI-compatible; `api.minimax.io` rejected this key) |
| Model | `MiniMax-M3` |
| Code | `ChatClientFactory` + `tests/Janus.Runtime.Tests/MiniMaxLiveTests.cs` |

The key stays in the local environment. Never commit it, never put it in CI secrets for these tests.

```powershell
dotnet test tests/Janus.Runtime.Tests/Janus.Runtime.Tests.csproj --filter FullyQualifiedName~MiniMax
```

Without `MiniMax`, those facts are skipped (`Local MiniMax live test; not run in CI.`).

## LM Studio

| Item | Value |
|---|---|
| Endpoint | `http://127.0.0.1:1234/v1` |
| Model | first loaded non-embedding model (`/api/v0/models`, else `/v1/models`) |
| Code | `ProviderCatalog` + `tests/Janus.Runtime.Tests/LmStudioLiveTests.cs` |

Start the LM Studio local server, then:

```powershell
dotnet test tests/Janus.Runtime.Tests/Janus.Runtime.Tests.csproj --filter FullyQualifiedName~LmStudio
```

Without a server on `127.0.0.1:1234`, those facts are skipped. Desktop:

```powershell
$env:JANUS_PROVIDER = "lmstudio"
$env:JANUS_PROVIDERS_PATH = "$env:APPDATA\Janus\providers.json"
dotnet run --project src/Janus.App
```

`ChatClientFactory` picks `MiniMax` when that env var is set and no custom provider is selected. Use `--fake` for the scripted engine. Attachment requires confirmation of scripted mode by the existing Host. The demo can write README.md, so use an isolated test workspace.

## MCP fixture

Set `JANUS_MCP_COMMAND=echo` to attach the in-process echo tool. Local only.

## Local trust boundary

`ReadFile` resolves a path inside the accepted workspace and returns the contents. It does not ask for approval. `WriteFile` and shell commands do.

`providers.json` may store a plaintext `apiKey`. `{env:NAME}` is also accepted. The file is local user configuration (`%AppData%\Janus\providers.json`, or `JANUS_PROVIDERS_PATH`). It is not an encrypted secret store. Do not commit it.
