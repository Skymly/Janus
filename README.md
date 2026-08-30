# Janus

General-purpose desktop agent: one Runtime, Coding and CoWork modes, AHP host, ACP adapters.

Current target: [0.33](docs/plans/0.33.md). 0.32 shipped as `v0.32.0` — see [docs/plans/0.32.md](docs/plans/0.32.md). 0.31 is [docs/plans/0.31.md](docs/plans/0.31.md).

## Run desktop

First instance becomes Host and binds `127.0.0.1` (`JANUS_AHP_PORT`, default 8741). A second App process attaches as another AHP client. One rollout: `%AppData%\Janus\rollout.jsonl`.

Fake model (UI and approval flow):

```powershell
$env:JANUS_FAKE = "1"
dotnet run --project src/Janus.App -- C:\path\to\workspace
```

Real model (your acceptance). MiniMax Token Plan is picked up from the `MiniMax` env var automatically; see [docs/testing-local.md](docs/testing-local.md). Or set an OpenAI-compatible key:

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

Fake model: `$env:JANUS_FAKE = "1"` or `--fake`. `janus acp` attaches to the running Host when the port is taken; otherwise it starts Host in-process. It does not write `%AppData%\Janus\acp\`.

## Test

```powershell
dotnet test Janus.slnx
```

## Local live model

Real-model checks use a MiniMax Token Plan key in the MiniMax env var. Local only, not CI. See [docs/testing-local.md](docs/testing-local.md).




