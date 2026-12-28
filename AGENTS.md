# Janus

General-purpose desktop agent (`net11.0`, F# + C#, `Janus.slnx`) supporting Coding and CoWork modes over bidirectional ACP and an AHP host.

## Build & Verify

```powershell
# CI-equivalent test command (excludes local live-model suites):
dotnet test Janus.slnx --nologo --filter "FullyQualifiedName!~MiniMaxLiveTests&FullyQualifiedName!~LmStudioLiveTests"
```

- Live `MiniMax` and `LmStudio` tests stay on the developer machine; never run them in CI (`windows-latest`).

## Architecture & Invariants

- **Runtime & AHP host**: `JANUS_FAKE=1` forces the scripted engine. The host binds `127.0.0.1` with `JANUS_AHP_PORT` defaulting to `8741`.
- **Local state & auth**: Rollout state, `providers.json`, and `ahp-token` live under `%AppData%\Janus`. Attach clients must send that token on AHP `initialize`; missing or invalid tokens are rejected.
- **Desktop UI & Design System**: Any changes to `src/Janus.App/` must follow [ADR-0007](docs/adr/0007-ui-ux-architecture-and-design-system.md) and [`docs/ui-architecture.md`](docs/ui-architecture.md) — neutral charcoal/paper surface hierarchy with restrained blue accent, single unified sidebar, chronological interleaved `Turn.Items` with `对话 | 轨迹` dual projection (no second transcript), bottom PTY terminal (`Ctrl+J`), 4-tab right workbench (`Changes`/`Files`/`Plan`/`Browser`), borderless composer controls, centralized `Design/` tokens/styles (no inline pseudo-class overrides or hardcoded hex), and modular F# views (do not grow `Shell.fs`).
- **Terminology**: Follow [`CONTEXT.md`](CONTEXT.md): `HostState` is the subscribed aggregate; `Session` is one persistent conversation (对话). Never conflate their IDs. For AHP, ACP or Rollout mappings see [ADR-0009](docs/adr/0009-hoststate-and-session-domain-naming.md).
- **Secrets**: Never commit secrets or provider credentials.

## Docs & Agent Config

- Domain glossary: [`CONTEXT.md`](CONTEXT.md)
- Desktop UI architecture & roadmap: [`docs/ui-architecture.md`](docs/ui-architecture.md), [`docs/plans/ui-redesign-roadmap.md`](docs/plans/ui-redesign-roadmap.md)
- ADRs & issue routing: [`docs/adr/`](docs/adr/), [`docs/agents/`](docs/agents/)

## Conventions

- Commit messages, issues, and PR text: **English**.
- Do not commit or push unless explicitly requested.
