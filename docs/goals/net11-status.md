# net11 status

Upgrade evidence for the unattended net11 goal. Vertical slices below are frozen. Replace one only if it violates an ADR. Do not append.

## Upgrade

- SDK: `11.0.100`. `dotnet --version` is `11.0.100`.
- Effective TFM is `net11.0` from `Directory.Build.props` only. Project files no longer repeat `TargetFramework`.
- `LangVersion` is unset. The net11.0 SDK defaults are C# 15 and F# 11. No `latest`, no `preview`, no runtime-async, no C# memory-safety preview.
- `AGENTS.md` and `.github/workflows/ci.yml` say `net11.0` / `11.0.x`. CI pins the installed `dotnet --version` in a job-local `global.json` with `rollForward=disable`. There is no repo `global.json`.
- Historical `docs/plans/*.md` still mention `net10.0`. That is history, not the effective TFM. Project files, `AGENTS.md`, and CI do not contain `net10.0`.
- README shipped version remains `v0.87.0`. Current target remains `none`. README was not edited.

### Packages

Same version in every project that references the package. `dotnet list Janus.slnx package --outdated` on 2026-11-13 reported no newer stable version for any project.

| Package | Version | Note |
|---|---|---|
| Avalonia, Avalonia.Desktop, Avalonia.Fonts.Inter, Avalonia.Themes.Fluent | 12.1.6 | one Avalonia version |
| Avalonia.FuncUI, Avalonia.FuncUI.Elmish | 2.0.0 | latest stable; depends on Avalonia >= 12.1.0 |
| Elmish | 5.0.2 | kept with FuncUI |
| Microsoft.Agents.AI, Microsoft.Agents.AI.Harness | 1.28.0 | latest stable that compiles with this stack; depends on MEAI >= 10.11.0 |
| Microsoft.Extensions.AI, Abstractions, OpenAI adapter | 11.0.0 | direct references compile with Agents.AI 1.28.0 |
| OpenAI | 2.15.0 | |
| FSharp.Core | 11.0.101 | explicit on the two C# test projects; F# SDK pulls the same |
| xunit | 2.9.3 | stays v2 |
| xunit.runner.visualstudio | 4.0.1 | runs v2 |
| Microsoft.NET.Test.Sdk | 18.12.0 | |
| coverlet.collector | 10.1.0 | |

Outdated list: empty. No remainder.

### Syntax

No worthwhile call site. C# 15 unions would not replace an F# discriminated union or move domain state out of F#. Collection-expression arguments, extension indexers, and labeled break/continue do not remove real noise here. F# record spread is for cross-type field reuse; same-type copy-and-update is already used. Files changed for syntax adoption: none.

### Filtered suite before slices

Command:

```
dotnet test Janus.slnx --nologo --filter "FullyQualifiedName!~MiniMax&FullyQualifiedName!~LmStudio"
```

- SDK `11.0.100`
- `dotnet --version` `11.0.100`
- Exit code 0 on 2026-11-13
- Ahp 71, Runtime 83, App 67, Host 114, Acp 60. Failed 0.

## Frozen slices

Written after the green run above, before slice code.

1. Pin and Archive. A Pin only moves a Thread in this Client's sidebar. An Archive leaves the default sidebar and is not Delete. Neither is a Project, neither adds Turn context, and neither is appended to rollout. Marks are Client view state. A rail toggle returns to archived Threads. `Ctrl+Alt+P` toggles Pin on the selected Thread. Plan: `docs/plans/0.88.md`.
2. `Ctrl+Tab` / `Ctrl+Shift+Tab` follow the visible sidebar rows, including filter, pin order, and the archived view. Plan: `docs/plans/0.89.md`.
3. Rename the selected Thread with `Ctrl+Alt+R` and a command-menu item. Both dispatch the existing `StartRename`. No new Host method. Plan: `docs/plans/0.90.md`.
4. Chinese shells already defined for Thread, Steer, and Mode: workspace Thread tab 「对话」, Steer button 「追加」, Mode label 「模式」. Coding / CoWork / External stay English. Send stays Send. Plan: `docs/plans/0.91.md`.

Not in this goal: tokenizer, PTY, MCP marketplace, computer-use, model catalog, ChatGPT login, Guardian, remote Host, per-client focus, ACP in-progress queue, mid-turn Mode change, Ctrl+P file search, file tree, Review pane, browser, settings window, custom shortcut editor, `/bin/sh`.

## Slice evidence

1. Pin and Archive. Plan: docs/plans/0.88.md. Tests: pinSortsSidebarAndArchiveLeavesTheDefaultRows, pinAndArchiveStayOnThisWindowAndDoNotTouchRollout.
2. Sidebar cycling. Plan: docs/plans/0.89.md. Tests: sidebarNeighborFollowsFilterPinAndArchive, nextAndPrevThreadFollowVisibleSidebarRows.
3. Rename. Plan: docs/plans/0.90.md. Tests: renameCommandUsesStartRenameAndDoesNotCallHost. The command-menu filter expects Rename thread.
4. Chinese shells. Plan: docs/plans/0.91.md. Tests: chineseShellsKeepCodingNamesInEnglish, composerPrimaryIsSteerDuringTurnAndQueueNeedsBusyComposer. CONTEXT.md shell sentences are in that commit only.

## Suite fix

Not a fifth slice. The first post-slice filtered run failed once in externalModeWalksAcpLoopback: the Turn completed without the agent message janus-0.6. ExternalAcpTurnEngine abandoned a consuming notification read when the prompt task won WhenAny, so a queued session update could be dropped. The wait no longer consumes. Queued session updates are drained after the prompt result. Test: ExternalAgentMessageIsNotDroppedWhenThePromptResultWins.

## Filtered suite after slices

Same command as above, after the four slices and the suite fix.

- SDK 11.0.100
- dotnet --version 11.0.100
- Exit code 0 on 2026-11-13
- Ahp 71, Runtime 83, App 73, Host 115, Acp 60. Failed 0.

## Bounds

No push. No pull request. No tag. `v0.88.0` is not marked released.
