# Local live model tests

Janus real-model checks stay on the developer machine. They must not run in CI and must not persist keys.

## Custom providers

OpenCode-style / CC Switch-style named providers live in `%AppData%\Janus\providers.json` (`JANUS_PROVIDERS_PATH` overrides). Comments and trailing commas are allowed. `provider` is an alias for `providers`.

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

Resolution, first match:

1. `JANUS_PROVIDER` + catalog
2. Catalog `model` (`provider/model`) or `activeProvider`
3. `JANUS_API_KEY` / `OPENAI_API_KEY`
4. Loopback `JANUS_BASE_URL` (`127.0.0.1` / `localhost` only; dummy key `local`; model from `JANUS_MODEL` or `/v1/models`. LM Studio on port 1234 may also probe `/api/v0/models`)
5. `MiniMax` / `MINIMAX`
6. The only catalog provider

`JANUS_MODEL` and `JANUS_BASE_URL` override the selected provider. A selected remote provider with no key does not fall through to MiniMax.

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

`ChatClientFactory` picks `MiniMax` when that env var is set and no custom provider is selected. Use `--fake` to force the scripted engine.

## MCP fixture

Set `JANUS_MCP_COMMAND=echo` to attach the in-process echo tool. Local only.

## Local trust boundary

`ReadFile` resolves a path inside the accepted workspace and returns the contents. It does not ask for approval. `WriteFile` and shell commands do.

`providers.json` may store a plaintext `apiKey`. `{env:NAME}` is also accepted. The file is local user configuration (`%AppData%\Janus\providers.json`, or `JANUS_PROVIDERS_PATH`). It is not an encrypted secret store. Do not commit it.
