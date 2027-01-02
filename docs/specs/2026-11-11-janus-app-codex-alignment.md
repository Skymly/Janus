# Janus.App Codex alignment — handoff spec

> **Historical design proposal, November 2026.** This handoff preserves the terminology and UI decisions discussed at the time. For current implementation work, follow [ADR-0007](../adr/0007-ui-ux-architecture-and-design-system.md), the [desktop UI specification](../ui-architecture.md), and [ADR-0009](../adr/0009-hoststate-and-session-domain-naming.md) for the distinction between HostState and Session.

Date: 2026-11-11. Map: [Janus.App Codex alignment spec](https://github.com/Skymly/Janus/issues/676).

This is the handoff spec the map promised: a dark Codex-desktop visual language at density-and-chrome level (not a pixel clone), Chinese chrome with fixed glosses, and all eight surfaces — what the user sees, what is refused, and where the data comes from. A later implementer can build the App, plus exactly the Host facts listed in §9, without asking another product question.

Decisions that already live on a closed ticket are pointed at by name, not restated. Where the spec adds a concrete value the tickets left open, the value is labeled **Janus choice**. Where Codex docs were silent and the tickets said so, this spec says *unspecified* rather than guessing.

Domain language follows root `CONTEXT.md`. Issues, PRs, and commits stay English; the rendered chrome is Chinese.

## 1. Scope

Build Janus.App only. Do not implement the Host beyond the facts in §9; those facts are listed here so the App contract is complete, not as a work order. ACP editor chrome and the ACP protocol are out. The Codex desktop shell is not forked and `docs/research/2026-09-02-codex-ui-layout.md` is prior art only.

## 2. Chrome and copy

Copy is locked by the string table in [Lock Chinese copy for the existing App chrome](https://github.com/Skymly/Janus/issues/677): Thread = 对话, Steer = 追加, Mode = 模式; Turn = 轮, Queue = 队列, Fork = 分叉, Rollback = 回退, Compact = 压缩, Approval = 审批, Grant = 授权, Changes = 改动, Plan = 计划, Workspace = 工作区, Reasoning = 推理, Composer = 输入框; Coding / CoWork / Janus / MCP stay English; External = 外部. The right-rail tab that inspects the selected Thread is 详情, never 对话. Strings for surfaces that do not exist yet — Settings and the new right-rail tabs — are deferred (see §11); only the English command/catalog names in this spec are normative until then.

## 3. Visual language

Commitment level per [Lock the dark visual tokens the spec commits to](https://github.com/Skymly/Janus/issues/688): color roles, type, spacing, radius, control height, sidebar row density, composer shape. Dark only — no light theme, no theme picker. Codex documented only that appearance colors, UI/code fonts, and font-zoom commands exist; every value below is a **Janus choice** filling a documented gap.

### 3.1 Color roles

Baseline is the palette the App already ships (`src/Janus.App/Theme.fs`), kept and named as roles:

| Role | Value | Used for |
| --- | --- | --- |
| `background` | `#101216` | Window base |
| `panel` | `#161A20` | Rail, right-rail tabs, bottom slot, cards' parent |
| `card` | `#1E242C` | Item cards, inputs |
| `selected` | `#243044` | Selected thread row, active tab |
| `line` | `#343B45` | Borders, splitters |
| `text` | `#F2F5F8` | Primary text |
| `muted` | `#9AA3AE` | Secondary text, placeholders |
| `accent` | `#7EC2FF` | Focus rings, links, active indicators |
| `user` / `agent` / `thought` / `command` / `file` / `tool` / `plan` / `compact` | `#1C3F66` `#222830` `#2A2436` `#332E1C` `#173328` `#17333A` `#182A3A` `#262626` | Per-Item card tint |
| `approval` / `approvalMuted` / `approvalLine` | `#3D2A14` `#2E261C` `#E0A050` | Pending approval card + accent edge |
| `danger` / `ok` | `#E98989` `#86C98A` | Destructive, failure text / success |

### 3.2 Type

- UI font: system default sans (the running platform's UI family). Size 13px base; font-zoom commands scale it.
- Code font: one shared mono for the transcript's code, Git Review, the PTY, file paths — matching the documented single **Code font** idea. Chain: `Cascadia Code, Consolas, Menlo, monospace`. The Settings window exposes this one font choice.

### 3.3 Shape and density

**Janus choices**, uniform across all eight surfaces:

- Spacing scale: 4px base unit; paddings/margins are 4, 8, 12, 16.
- Radius: 6px cards and inputs; 8px floating overlays (command palette); 0px on rails/panels (flush).
- Control height: 28px buttons/inputs; 34px composer input minimum growing with content.
- Sidebar row density: 32px thread rows, title single-line ellipsized, badge second-line 11px muted.
- Composer shape: rounded-rect card (6px) docked full-width at conversation bottom; primary action bottom-right; secondary actions (Queue, Stop) in a trailing group.
- Splitters: 4px hit target, 1px painted `line`.

No prototype: the dark-chrome research produced no Codex values to validate against, and the choices above are verified by building the real chrome — the map's prototype fog resolves to *not needed*.

## 4. Shell layout

Three regions plus a bottom slot; no fourth column.

```
┌─────────┬──────────────────────────────┬─────────────┐
│  Thread │  Header (title · 模式 · 工作区) │ Right rail  │
│  rail   ├──────────────────────────────┤ tabs:       │
│ (对话)  │  Conversation                 │ 改动→Git    │
│ 260px   │                              │ Review,计划 │
│ min 180 │                              │ 详情,文件,  │
│         │                              │ 浏览器      │
│         ├──────────────────────────────┤ min 200     │
│         │  Composer + status line      │             │
├─────────┴──────────────────────────────┴─────────────┤
│  Bottom slot: PTY (toggle, hidden by default)         │
└──────────────────────────────────────────────────────┘
```

- Thread rail: pin group then recency group, filter box, New thread, mode picker for new threads. Toggle `Ctrl+B`.
- Center: header, conversation, composer, status line. Plan stays — as the right-rail **计划** tab and Plan Items in the transcript, unchanged.
- Right rail tabs: **Git Review** (replaces the old Changes tab), **计划**, **详情** (the existing inspector: workspace, MCP, grants), **文件**, **浏览器**. Toggle `Ctrl+Alt+B`.
- Bottom slot: the PTY. Toggle `Ctrl+J`; hidden is chrome state, never kills the shell.
- Settings: a separate window, never a column. §8.
- Command palette (`Ctrl+K` / `Ctrl+Shift+P` existing): unchanged, plus entries for the new toggles. Chinese copy for new commands is deferred copy, not a new decision.

Existing gestures stay: `Ctrl+N` new thread, `Ctrl+B` rail, `Ctrl+Alt+B` workspace panel, `Ctrl+J` bottom slot, `Ctrl+1-9` thread jump. Pane chords are modifier chords by convention; printable text always reaches the focused Composer (conflict rule in [Lock settings and the shortcut editor](https://github.com/Skymly/Janus/issues/692)).

## 5. Conversation and transcript

Contract: [Research Codex transcript rendering](https://github.com/Skymly/Janus/issues/686). The transcript renders Thread Turns and their Items; per-Item card chrome and Chinese titles are already locked (#677).

- `UserMessage`/`AgentMessage` text renders as **Markdown** (dialect: CommonMark + GFM tables/strikethrough — **Janus choice**; Codex publishes only that it renders Markdown and Mermaid). Fenced code uses the shared Code font; Mermaid diagrams are refused for this spec (a rendering pipeline, not chrome).
- In-progress `AgentMessage` streams: the App renders each received delta live inside the open card — unterminated constructs display best-effort (an unclosed fence renders as an open code block), and the card settles when the Item completes. **Janus choice** for the paint mechanics; the documented fact is only that the view updates live while streaming.
- `Reasoning`, `CommandExecution`, `FileChange`, `ToolCall`, `Plan`, `Compaction`, `Approval` cards keep their current roles and the locked Chinese titles. The PTY never renders CommandExecution content, and command cards never render PTY content — the two are deliberately separate ([Lock the bottom-slot PTY contract](https://github.com/Skymly/Janus/issues/691)).

## 6. The eight surfaces

### 6.1 Thread rail — 对话

Contract: [Lock Pin and Archive on a Thread](https://github.com/Skymly/Janus/issues/687) + [Lock Chinese copy](https://github.com/Skymly/Janus/issues/677).

Shows: pinned group above recency group (both most-recent-activity first), mode/workspace header info, running/queued badges, filter box matching visible (non-archived) titles only, Rename/Delete per-thread menu. Host facts: `Thread.Pinned`, `Thread.Archived` (§9). Refuses: archived titles in rail results, window-local pin/archive, cascading to Forks.

### 6.2 Composer — 输入框

Contract: [Lock the Thread model field](https://github.com/Skymly/Janus/issues/679) + #677.

Shows: prompt input, Send/追加 primary by Turn state, Queue/Stop secondary, queued banner (已排队：…, 移除下一条 / 清空队列), approval cards' actions (批准 / 拒绝 / 本对话内均批准), and the **model control**: a picker on the Composer showing `Thread.Model` — the stored catalog id, "默认" when `None`, the id marked unavailable when it leaves the catalog. Next-Turn semantics only; an in-progress Turn is never re-modeled. Host facts: `Thread.Model` + a set-model method (§9). Refuses: effort tiers, providers.json writes, per-window choice.

### 6.3 Git Review — replaces the Changes tab

Contract: [Lock the Git Review contract that replaces Changes](https://github.com/Skymly/Janus/issues/689).

Five views (Unstaged default, Staged, Commit, Branch, Last turn — no repo selector), header actions + per-file + per-hunk stage/unstage/revert, hover-**+** line comments that fold into the next prompt and never start a Turn, file-open via configured editor (Ctrl+click line — Janus choice), added/removed counts, shared Code font. Host facts: `thread/review` view read + `thread/review-action` mutations (§9). Refuses: PR plugin surfaces, in-pane commit/push (they live in the PTY), browser comments, CLI /review scopes, untracked-file promises.

### 6.4 File tree — 文件

Contract: [Lock the client-local file tree boundary](https://github.com/Skymly/Janus/issues/678).

Client-local listing rooted at the selected Thread's Workspace, directories-first, dotfiles shown (`.git` listed, never descended), out-of-root links as marked leaves, substring path search, refresh on open/explicit. Refuses: Host index, full-text search, git decoration, file ops, cross-client sync, and treating the listing as authority — a disagreeing second window is still correct.

### 6.5 Browser — 浏览器

Contract: [Lock the browser pane contract](https://github.com/Skymly/Janus/issues/690).

Address bar (typed URL → page; no history match → web search), tab strip, shared rendered page, back/forward/reload/copy-URL. Typed-URL history and tab set are client-local; Turn-opened pages come from `Thread.BrowserPages` (§9) and appear in the same strip — no painted user/agent split required. Refuses: site tools, annotate/adjust, DevTools, profiles/sign-in, upload automation, a second pane.

### 6.6 Bottom slot — PTY

Contract: [Lock the bottom-slot PTY contract](https://github.com/Skymly/Janus/issues/691).

Interactive PTY per Thread at the Workspace — real terminal semantics (interactive programs, resize, alternate screen) as a labeled Janus choice past the docs. Terminal tabs per Thread allowed. Shared across Clients; hide ≠ kill; dead-state shown after Host restart, re-created on next input. Shell = Host platform default (PowerShell→cmd on Windows). Host facts: Terminal entity + AHP I/O channel (§9). Refuses: Item-backed output, agent scrollback reads (fog), shell picker UI this round.

### 6.7 Thread details — 详情

The existing inspector stays: Workspace row + 设置工作区, MCP bindings (添加/移除/清空 MCP), 忘记授权, archived/grant states. Chinese table locked (#677). It inspects the selected Thread; it must never read as the Thread itself.

### 6.8 Settings — separate window

Contract: [Lock settings and the shortcut editor](https://github.com/Skymly/Janus/issues/692).

Sections: General (Enter-to-send, default follow-up 追加/Queue), Notifications (completion tri-state + approval/question toggles), Appearance (UI font + shared Code font + font-zoom echo; no colors), Keyboard Shortcuts (the editor: rebind only commands the App has, name+keystroke search, per-command and reset-all, client-local storage), Archived chats (dates + 取消归档/restore), Workspace (default workspace for new threads). Chinese copy for this window is deferred (§11). Everything in that ticket's refused list stays refused — no account, no Chat/Work switch, no plugin market section, no invented controls.

## 7. What every surface reads

| Surface | Host facts (snapshot unless noted) | Client-local facts |
| --- | --- | --- |
| Rail | Threads (+Pinned, Archived, Model indirectly), Session.FocusedThreadId | filter text, rail width/open |
| Conversation | Turns, Items | scroll, collapse |
| Composer | ActiveTurn, QueuedText, Model, catalog (via Host) | draft text |
| Git Review | `thread/review` view + counts; mutations via `thread/review-action` | view selection, expanded files, comment drafts |
| File tree | Thread.Workspace only | the listing itself |
| Browser | Thread.BrowserPages | typed-URL history, tab set, page state |
| PTY | Terminal entity; I/O via AHP terminal channel | panel open/height |
| Settings | archived Threads (list + unarchive) | shortcut bindings, all settings toggles |

The App reads the AHP snapshot plus marked client-local facts. It does not subscribe to Runtime events; the PTY stream is an AHP channel, not a Runtime subscription.

## 8. Implementation order

**Janus choice** (the map's fog item, resolved here): ordered so no surface waits on a later fact.

1. Thread facts: `Pinned`, `Archived`, `Model` on the snapshot + their writer methods.
2. Rail reorder + archived list basics (feeds Settings later).
3. Conversation markdown + streaming paint (no new Host facts).
4. Composer model control.
5. File tree tab (no new Host facts).
6. Git Review (`thread/review` read first, actions second).
7. Bottom PTY (Terminal entity, then the I/O channel).
8. Browser tab (`BrowserPages` fact is small; engine embedding is the long pole).
9. Settings window + shortcut editor (Archived chats depends on #2).

Plan and 详情 ride along with whichever step touches the right-rail tab strip first (step 5 or 6).

## 9. Host facts this spec requires (complete list)

Exactly these; nothing more is granted.

| Fact | Shape | Writer |
| --- | --- | --- |
| `Thread.Pinned`, `Thread.Archived` | bool flags, snapshot, persisted | `thread/set-pinned`, `thread/set-archived`-style methods; unarchive = same method |
| `Thread.Model` | catalog id or `None`, snapshot, persisted | `thread/set-model`; read at Turn start only |
| `Thread.BrowserPages` | list of `{ url, turnId }`, snapshot, persisted | Runtime/Host records when a Turn opens a page |
| `Terminal` entity | `{ id, threadId, cwd, shell, alive }` on Session | `terminal/create`, `terminal/kill`; output/input via AHP terminal notifications and `terminal/input`/`terminal/resize` |
| `thread/review` | method: threadId + view → files, added/removed counts, hunks | read-only |
| `thread/review-action` | method: threadId + view + scope (diff/file/hunk) + stage/unstage/revert | mutates the Workspace |

`Session.Terminals` already exists as an `{ Id }` stub; this spec gives it the semantics above.

## 10. Refusals index (spec-level)

Fourth column; light theme; pixel clone/copied icons/motion; ACP chrome; Project entity; Host file index; full-text search; window-local Pin/Archive/Model; providers.json writes from the App; in-progress-Turn model switch; command-card-as-terminal; terminal-output-as-Item; PR plugin, DevTools, annotations, site tools, browser profiles; plugin market, account, Chat/Work switch, pets/voice/import/computer-use surfaces in Settings; Mermaid; editor-choice UI beyond a single configured-editor fact; agent reads of PTY scrollback.

## 11. Remaining fog (not blocking)

- Chinese strings for Settings and for surfaces that do not exist yet — deferred copy, locks nothing structural.
- Agent/Runtime read access to PTY scrollback — a capability question, not chrome.
- Site tools / annotate / a user-vs-agent page marker — future Browser work.
- Settings-window Chinese string table graduates with that window's first implementation ticket.

## Related research

- [Desktop appearance](../research/2026-11-02-codex-dark-chrome.md)
- [Pinning, archiving, and model selection](../research/2026-11-02-codex-rail-model.md)
- [Transcript rendering](../research/2026-11-11-codex-transcript-rendering.md)
- [Review pane](../research/2026-11-02-codex-review-pane.md)
- [Terminal pane](../research/2026-11-02-codex-terminal-pane.md)
- [Browser pane](../research/2026-11-02-codex-browser-pane.md)
- [Settings and shortcuts](../research/2026-11-02-codex-settings-shortcuts.md)
