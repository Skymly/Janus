# Janus

General-purpose desktop agent: one Runtime, Coding and CoWork modes, AHP host, ACP adapters.

Current target: [0.1](docs/plans/0.1.md).

## Run 0.1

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

Also accepts `OPENAI_API_KEY`. Session data: `%AppData%\Janus\rollout.jsonl`.

## Test

```powershell
dotnet test Janus.slnx
```

## Local live model

Real-model checks use a MiniMax Token Plan key in the MiniMax env var. Local only, not CI. See [docs/testing-local.md](docs/testing-local.md).
