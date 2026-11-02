# Janus

## Build and test

The projects target `net10.0`. The tree contains both F# and C# projects.

```powershell
dotnet test Janus.slnx --nologo --filter "FullyQualifiedName!~MiniMax&FullyQualifiedName!~LmStudio"
```

Live MiniMax and LmStudio tests stay on the developer machine. Do not run them in CI. CI runs the filtered command above on `windows-latest`.

`JANUS_FAKE=1` forces the scripted engine. The Host binds `127.0.0.1`. `JANUS_AHP_PORT` defaults to 8741. The rollout, `providers.json`, and `ahp-token` live under `%AppData%\Janus`. Attach clients send that token on AHP `initialize`. A missing or wrong token is rejected.

## Conventions

Issues, pull requests, and commits are English. Domain terms follow `CONTEXT.md`; do not call a Thread a Session. Do not commit secrets.

## Agent skills

### Issue tracker

Issues live in this repo's GitHub Issues via `gh`. See `docs/agents/issue-tracker.md`.

### Triage labels

Default five-role vocabulary, label string equals role name. See `docs/agents/triage-labels.md`.

### Domain docs

Single-context: root `CONTEXT.md` and `docs/adr/`. See `docs/agents/domain.md`.
