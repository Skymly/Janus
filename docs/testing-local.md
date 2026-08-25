# Local live model tests

Janus 0.1's real-model check uses a **MiniMax Token Plan** key on the developer machine. These tests must not run in CI and must not persist the key.

## Provider

| Item | Value |
|---|---|
| Env var | `MiniMax` (also accepts `MINIMAX`) |
| Endpoint | `https://api.minimaxi.com/v1` (China OpenAI-compatible; `api.minimax.io` rejected this key) |
| Model | `MiniMax-M3` |
| Code | `ChatClientFactory` + `tests/Janus.Runtime.Tests/MiniMaxLiveTests.cs` |

The key stays in the local environment. Never commit it, never put it in CI secrets for these tests.

## Run locally

```powershell
# MiniMax must already be set in the user/process environment
dotnet test tests/Janus.Runtime.Tests/Janus.Runtime.Tests.csproj --filter FullyQualifiedName~MiniMax
```

Without `MiniMax`, those facts are skipped (`Local MiniMax live test; not run in CI.`). Default `dotnet test Janus.slnx` on CI therefore stays offline and uses the scripted engine only.

## Desktop

```powershell
dotnet run --project src/Janus.App
```

`ChatClientFactory` picks `MiniMax` automatically when that env var is set. Use `--fake` to force the scripted engine.

## MCP fixture

Set `JANUS_MCP_COMMAND=echo` to attach the in-process echo tool. Local only.
