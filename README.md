# Janus

General-purpose desktop agent: one Runtime, Coding and CoWork modes, AHP host, ACP adapters.

0.87 shipped as `v0.87.0` — see [docs/plans/0.87.md](docs/plans/0.87.md). Current target: none. 0.86 is [docs/plans/0.86.md](docs/plans/0.86.md).

## Run desktop

First instance becomes Host and binds `127.0.0.1` (`JANUS_AHP_PORT`, default 8741). It writes a random token to `%AppData%\Janus\ahp-token` and accepts that value for the process lifetime. A second App process, `janus acp`, and any other AHP client read that file and send it as `token` on `initialize`. A missing or wrong token is rejected. The file does not stop a process running as the same user. One rollout: `%AppData%\Janus\rollout.jsonl`.

Fake model (UI and approval flow):

```powershell
$env:JANUS_FAKE = "1"
dotnet run --project src/Janus.App -- C:\path\to\workspace
```

Custom OpenAI-compatible provider (OpenCode / CC Switch style). `%AppData%\Janus\providers.json`, or `JANUS_PROVIDERS_PATH`. A plaintext `apiKey` there is local configuration, not an encrypted store. See [docs/testing-local.md](docs/testing-local.md).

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




