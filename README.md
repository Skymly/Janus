# Janus

General-purpose desktop agent: one Runtime, Coding and CoWork modes, AHP host, ACP adapters.

Current target: [0.3](docs/plans/0.3.md). 0.2 shipped as `v0.2.0` — see [docs/plans/0.2.md](docs/plans/0.2.md). 0.1 is [docs/plans/0.1.md](docs/plans/0.1.md).

## Run 0.1 / desktop

Fake model (UI and approval flow):

```powershell
$env:JANUS_FAKE = "1"
dotnet run --project src/Janus.App -- C:\path\to\workspace
```

Real model (your acceptance):

```powershell
$env:JANUS_API_KEY = "<key>"
$env:JANUS_MODEL = "gpt-4.1-mini"
$env:JANUS_BASE_URL = "https://api.openai.com/v1"
dotnet run --project src/Janus.App -- C:\path\to\workspace
```

Also accepts `OPENAI_API_KEY`. Desktop session data: `%AppData%\Janus\rollout.jsonl`.

## Run ACP agent

`janus acp` is a separate process with its own Host. It does not share rollout with the desktop App.

```powershell
dotnet run --project src/Janus.Cli -- acp
```

Fake model:

```powershell
$env:JANUS_FAKE = "1"
dotnet run --project src/Janus.Cli -- acp --fake
```

ACP session data: `%AppData%\Janus\acp\rollout.jsonl`.

## Test

```powershell
dotnet test Janus.slnx
```

## Local live model

Real-model checks use a MiniMax Token Plan key in the MiniMax env var. Local only, not CI. See [docs/testing-local.md](docs/testing-local.md).
