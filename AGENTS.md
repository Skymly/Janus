# Janus

General-purpose desktop agent (`net11.0`, F# + C#, `Janus.slnx`) supporting Coding and CoWork modes over bidirectional ACP and an AHP host.

## Build & Verify

```powershell
# CI-equivalent test command (excludes local live-model suites):
dotnet test Janus.slnx --nologo --filter "FullyQualifiedName!~MiniMax&FullyQualifiedName!~LmStudio"
```

- Live `MiniMax` and `LmStudio` tests stay on the developer machine; never run them in CI (`windows-latest`).

## Architecture & Invariants

- **Runtime & AHP host**: `JANUS_FAKE=1` forces the scripted engine. The host binds `127.0.0.1` with `JANUS_AHP_PORT` defaulting to `8741`.
- **Local state & auth**: Rollout state, `providers.json`, and `ahp-token` live under `%AppData%\Janus`. Attach clients must send that token on AHP `initialize`; missing or invalid tokens are rejected.
- **Terminology**: Strictly follow [`CONTEXT.md`](CONTEXT.md) — never call a `Thread` a `Session`.
- **Secrets**: Never commit secrets or provider credentials.

## Docs & Agent Config

- Domain glossary: [`CONTEXT.md`](CONTEXT.md)
- ADRs & issue routing: [`docs/adr/`](docs/adr/), [`docs/agents/`](docs/agents/)

## Conventions

- Commit messages, issues, and PR text: **English**.
- Do not commit or push unless explicitly requested.
