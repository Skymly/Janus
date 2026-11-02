# Codex pin, archive, and model picker

Date: 2026-11-02

Question: what current Codex docs say pin, archive, and the model picker do, and what they explicitly do not do. Persistence, whether pin adds context, where an archived chat returns, and whether the model picker changes one chat or the whole app.

This note does not decide Janus behavior. [Lock Pin and Archive on a Thread](https://github.com/Skymly/Janus/issues/687) and [Lock the Thread model field](https://github.com/Skymly/Janus/issues/679) already ask those decisions.

## Sources

Primary pages only, fetched 2026-11-02. `developers.openai.com/codex/...` answers 308 and lands on these `learn.chatgpt.com` pages. No blogs, changelog entries, or community posts are used as claims.

| Old URL | Lands on |
| --- | --- |
| `https://developers.openai.com/codex/projects` | `https://learn.chatgpt.com/docs/projects` |
| `https://developers.openai.com/codex/app/troubleshooting/` | `https://learn.chatgpt.com/docs/reference/troubleshooting` |
| `https://developers.openai.com/codex/models` | `https://learn.chatgpt.com/docs/models` |
| `https://developers.openai.com/codex/cli/slash-commands` | `https://learn.chatgpt.com/docs/developer-commands?surface=cli` |
| `https://developers.openai.com/codex/app-server/` | `https://learn.chatgpt.com/docs/app-server` |
| `https://developers.openai.com/codex/app/features` | `https://learn.chatgpt.com/docs/features` |

The current features page does not define pin, archive, or the model picker. Claims below come from the pages that do.

The projects, models, and command pages publish more than one surface in one file (`app`, `web`, `cli`, `ide`). A sentence is cited only for the surface that contains it.

Codex docs do not use one word for the object Janus calls a Thread. Desktop pages say "chat". CLI pages say "session". The app-server spec says "thread". Quotes keep the source word. This note does not rename those objects, and it does not introduce a Janus Project.

## Pin

### What the desktop and web docs say it does

On the desktop app surface of [Projects and chats](https://learn.chatgpt.com/docs/projects):

- Pin a project to keep it near the top of the sidebar. You can also pin it from the Projects view.
- Pin a chat when you return to it often, even if newer chats appear in the project.

The web surface of the same page repeats those two pin sentences. It does not add a different pin behavior.

[Commands](https://learn.chatgpt.com/docs/reference/commands) is the desktop app shortcut reference. Pin or unpin chat is `Cmd+Option+P` on macOS and `Ctrl+Alt+P` on Windows and Linux. The page says some shortcuts appear only when the corresponding feature or view is available. It does not describe what the shortcut changes beyond the action name. It does not mark pin as Codex-only. It also does not list a shortcut for pinning a project.

### What pin explicitly does not do

The desktop and web surfaces both say:

> Pinning doesn't add context or change what ChatGPT can access. It only changes where the project or chat appears in the sidebar.

That is the explicit negative. Pin is sidebar placement. It is not documented as adding the chat, its files, or a project instruction to what the model can access.

Two other uses of "pin" are different operations and are not this feature:

- `requirements.toml` can pin the Fast mode feature flag on or off for managed local Codex clients. That is not a sidebar pin. Source: [Workspace model availability](https://learn.chatgpt.com/docs/enterprise/workspace-model-availability).
- `codex --ref` pins a Git ref for a command. That is not a chat pin. Source: [Command line options](https://learn.chatgpt.com/docs/developer-commands?surface=cli).

### Persistence

The desktop and web project pages do not say whether pin survives restart, sync, or a device change. Unknown.

The app-server spec has a separate pin operation. [Codex App Server](https://learn.chatgpt.com/docs/app-server) says to pin a thread, move it to the built-in Pinned section returned by `threadSection/list`. `thread/list` pages through stored threads and can filter by `sectionId`. The spec does not say the ChatGPT desktop sidebar pin is that call. Do not treat the protocol section as the desktop implementation.

### Worktree side effect

[Worktrees](https://learn.chatgpt.com/docs/environments/git-worktrees) says the ChatGPT desktop app limits Codex-managed worktrees. A Codex-managed worktree is not deleted automatically if a pinned chat is tied to it, or if the chat is still in progress. [Troubleshooting](https://learn.chatgpt.com/docs/reference/troubleshooting) says the same thing for scheduled runs: archive runs you no longer need, and avoid pinning runs unless you intend to keep their worktrees.

The docs do not say this adds the worktree to model context. They also do not say a pin blocks the separate archive trigger below.

### CLI

The CLI command and slash-command pages do not document pinning a chat or a session. Unknown whether the CLI has the desktop pin action.

## Archive

Archive is not delete, on every surface that defines both.

### Desktop app

[Projects and chats](https://learn.chatgpt.com/docs/projects), app surface:

- Archive a chat when you finish the work.
- From a project's menu, **Archive chats** archives that project's chats together.
- Restore archived chats from **Settings > Archived chats**.

[Settings](https://learn.chatgpt.com/docs/reference/settings) has an **Archived chats** section. It lists archived chats with dates and project context. **Unarchive** restores a chat. The page does not define "project context" as model context. Do not read that phrase as "archive adds context".

[Troubleshooting](https://learn.chatgpt.com/docs/reference/troubleshooting):

> Archived chats can be found in Settings. When you unarchive a chat, it reappears in its original sidebar location.

The same page says that if a chat is missing from the sidebar after the chronological filter, check **Archived chats** in Settings. The heading anchors are `find-archived-threads` and `find-archived-tasks`; the visible heading is "Find archived chats".

The shortcut is Archive chat: `Cmd+Shift+A` on macOS, `Ctrl+Shift+A` on Windows and Linux. Source: [Commands](https://learn.chatgpt.com/docs/reference/commands). The shortcut page does not say what archive changes.

Where it returns: the troubleshooting page says the original sidebar location. Settings says Unarchive restores a chat, and does not restate the location. The projects page says the restore control is Settings > Archived chats. None of these pages say unarchive creates a new chat.

Persistence: the desktop pages do not say archive writes a file, and they do not say it deletes the chat. They do say the chat can be listed and unarchived, and that unarchive puts it back in its original sidebar location. The troubleshooting page also lists a log path, `$CODEX_HOME/archived_sessions` (default `~/.codex/archived_sessions`), under Feedback and logs. It does not say the Settings archive action moves a chat into that directory. That move is specified only for app-server, below.

The desktop pages do not say whether archive stops a running turn, or whether it archives spawned chats. Unknown.

### Web

The web surface of [Projects and chats](https://learn.chatgpt.com/docs/projects) says archive a chat when you finish the work. It does not mention a project-menu **Archive chats** action. Restore is **Settings > Data Controls > Archived chats**, not **Settings > Archived chats**. The web surface does not say where an unarchived chat returns. Unknown for web.

### CLI

[Slash commands](https://learn.chatgpt.com/docs/developer-commands?surface=cli):

- `/archive` archives the current session.
- The table says it removes the current session from active session lists without deleting its transcript.
- Confirming `/archive` while a turn is running stops that turn before archiving.
- With a local background server or a remote server, Codex returns to the command center. Without a shared server, Codex exits.
- The transcript is kept. Restore it with `codex unarchive <SESSION>`.

`codex archive <SESSION>` and `codex unarchive <SESSION>` archive or restore a saved interactive session by session ID or session name, to clean up the session picker without deleting the transcript. Session IDs take precedence over session names. Archive and restore also try to archive or restore spawned subagent sessions, including descendants.

`/delete` and `codex delete` are the permanent delete. The `/delete` table says to use it to remove the transcript and descendant sessions when archiving is not enough. `codex delete` says to use it only when you want to remove the transcript instead of hiding it from active session lists.

The CLI pages do not say unarchive returns a session to a sidebar location. They say it restores the saved session. Where that session appears in the picker after unarchive is not described. Unknown.

### App-server

[Codex App Server](https://learn.chatgpt.com/docs/app-server):

- `thread/archive` moves the persisted thread log, a JSONL file on disk, into the archived sessions directory.
- It also attempts to archive spawned descendant threads that are not already archived. If a descendant cannot be archived, the request can still succeed, and that descendant gets no `thread/archived` notification.
- Archived threads do not appear in later `thread/list` calls unless `archived` is `true`. `archived: false` or omitted lists non-archived threads.
- `thread/unarchive` moves the archived rollout back into the active sessions directory and emits `thread/unarchived`.
- `thread/delete` permanently deletes a persisted active or archived thread and its spawned descendants, and removes existing rollout files. Archive is not that operation.

The spec does not say unarchive restores a sidebar position, a Pinned section, or a desktop Settings row. Unknown.

### Worktree side effect

Archiving the associated chat deletes the Codex-managed worktree. That is separate from deleting the chat.

[Worktrees](https://learn.chatgpt.com/docs/environments/git-worktrees):

- Codex-managed worktrees are deleted automatically when you archive the associated chat, or when Codex needs to delete older worktrees to stay within the configured limit.
- Before that deletion, Codex saves a snapshot. Opening the chat after the worktree was deleted offers to restore it.
- Chats can remain in history even if the worktree directory is deleted.

The page does not say a pin prevents this archive-triggered deletion. Pin is only listed under the limit-based automatic cleanup. Whether pin blocks archive deletion is unknown.

## Model picker

The docs do not use one "model picker" for every surface. Scope is stated for some controls and not for others. Where a page does not say one chat versus the whole app, that scope stays unknown.

### Desktop composer control

[Models](https://learn.chatgpt.com/docs/models), app surface:

> In Work or Codex in the ChatGPT desktop app, use the model and reasoning control beneath the composer to choose an available model and adjust its reasoning effort.

The same app/web block says to start with the default Power setting available to the account, move toward Smarter or Faster, and open Advanced to choose a specific model, reasoning effort, or speed. Available options and defaults vary by plan, client, workspace settings, and rollout.

If a model supports Ultra but Ultra is missing from the desktop model slider, **Settings > Configuration** has **Ultra in model picker slider**. That toggle shows or hides a slider option. It is not documented as changing the selected model.

[Commands](https://learn.chatgpt.com/docs/reference/commands) lists Open model picker (`Ctrl+Shift+M` on Windows and Linux, `Control+Shift+M` on macOS) and Open recent models. It does not say what a selection writes.

These desktop pages do not say the composer control or the model-picker shortcut changes only the current chat, every open chat, or the app default. Unknown.

### Default model, which is not the picker

Two pages describe the configuration default. They do not say the composer control writes it.

[Models](https://learn.chatgpt.com/docs/models), on the app, CLI, and IDE surfaces:

> The ChatGPT desktop app, Codex CLI, and IDE extension use the same `config.toml` configuration file. To specify a model, add a `model` entry to your configuration file. If you don't specify a model, the ChatGPT desktop app, Codex CLI, or IDE extension uses a recommended model.

[Config basics](https://learn.chatgpt.com/docs/config-file/config-basic) says to choose the model Codex uses by default in the CLI and IDE, with `model = "gpt-6.1-sol"`. That sentence does not name the desktop app. The configuration reference describes the key as "Model to use", not as a per-chat override. Source: [Configuration reference](https://learn.chatgpt.com/docs/config-file/config-reference).

CLI flags and `--config` overrides rank above project, profile, user, system, and built-in settings. `--model` is documented as a one-run override, not as the picker. Source: [Config basics](https://learn.chatgpt.com/docs/config-file/config-basic) and [CLI settings](https://learn.chatgpt.com/docs/developer-settings?surface=cli).

### CLI `/model`

[Slash commands](https://learn.chatgpt.com/docs/developer-commands?surface=cli):

- `/model` chooses the active model, and reasoning effort when available.
- The picker only shows models available to the account and workspace.
- Codex confirms the new model in the transcript. `/status` verifies it.
- The inline form changes the current session: `/model [model] [--reasoning=<level>] [--speed=<tier>]`. The example `/model --reasoning=high` keeps the current model and sets reasoning effort for that session if the model supports it.

[CLI settings](https://learn.chatgpt.com/docs/developer-settings?surface=cli) lists `/model` as a TUI picker for session and display settings, with related keys `model` and `model_reasoning_effort`. It then says some commands apply only to the current session, while some pickers offer to save the choice, and that the configuration key is how you set a default for future sessions. It does not say which of those two `/model` is. Unknown whether the popup offers to save a future-session default.

Neighboring commands are more explicit, which is why `/model` cannot be filled in by analogy:

- `/daybreak` applies to the current chat and saves the selection as the default for future chats.
- `/fast` toggles the tier and saves the selection, without saying session versus future chats.

`/model` does not use either of those sentences.

### IDE

[Models](https://learn.chatgpt.com/docs/models), IDE surface: use the model switcher below the composer to choose an available model and reasoning effort. That sentence does not say current chat or app default. Unknown for the switcher.

[IDE slash commands](https://learn.chatgpt.com/docs/developer-commands?surface=ide) do scope the slash command:

- `/model` chooses the model for the current chat.
- `/reasoning` chooses the reasoning effort for the current chat.
- `/project` chooses a project for new chats.

The page does not say the composer switcher is `/model`, and it does not say `/model` writes `config.toml`. IDE Codex settings, including the model, are read from `config.toml`. Source: [IDE settings](https://learn.chatgpt.com/docs/developer-settings?surface=ide). Whether the switcher writes that file is unknown.

### App-server

[Codex App Server](https://learn.chatgpt.com/docs/app-server) says `model/list` populates a model picker with available models and reasoning efforts. By default it returns picker-visible models only. `hidden` means hidden from the default picker list. `includeHidden: true` returns the full list. The spec does not say a desktop or IDE selection calls `model/list`. It says a client uses it to populate a picker.

Model selection on a thread, in the same spec:

- `thread/start` accepts a `model`.
- A turn can override configuration settings, including model and effort. When specified, those settings become the defaults for later turns on the same thread. `outputSchema` is the field limited to the current turn. The spec does not say a turn override changes `config.toml` or other threads.
- If resume uses a different model than the one recorded in the rollout, Codex emits a warning and applies a one-time model-switch instruction on the next turn. The rollout records a model. The spec does not say the desktop picker is what writes that field.

### What a picker explicitly does not do

These negatives are stated. They are not a substitute for the missing desktop scope.

- A ChatGPT workspace model setting does not automatically apply to Codex in the desktop app, CLI, IDE extension, Codex cloud, or the API. Do not assume a ChatGPT model-picker setting has the same effect on those surfaces. Source: [Workspace model availability](https://learn.chatgpt.com/docs/enterprise/workspace-model-availability).
- Workspace starting defaults are defaults, not permissions. They do not grant access to unavailable models or override seat, role, identity, or enforced requirements. Choosing a model in local configuration does not grant access and does not override workspace controls.
- Codex cloud does not support changing its default model. The models page still has an anchor named `choose-a-model-for-cloud-tasks` and no section under it, so that page does not currently state the cloud rule.
- The CLI picker does not show models unavailable to the account and workspace.
- Default `model/list` does not include models marked `hidden`.

## Unknown, left unknown

- Whether the desktop pin survives restart, sync, or another device.
- Whether the desktop sidebar pin is the app-server Pinned section.
- Whether the CLI can pin a chat.
- Whether desktop or web archive stops a running turn, archives spawned chats, or keeps the transcript bytes. Desktop docs say the chat can be unarchived back to its original sidebar location. They do not describe the transcript.
- Whether web unarchive returns a chat to a previous sidebar location. The web restore path is **Settings > Data Controls > Archived chats**.
- Whether a pin stops archive from deleting the tied Codex-managed worktree.
- Whether the desktop composer control, or the Open model picker shortcut, changes one chat or the app default, and whether it writes `config.toml` or the rollout model.
- Whether the CLI `/model` popup saves a future-session default or only changes the current session. The inline form is current-session only.
- Whether the IDE composer switcher is scoped like `/model`, and whether it writes `config.toml`.
- Whether selecting a model in any picker changes an in-progress turn. The CLI says confirming `/archive` stops a running turn. It does not say that about `/model`.

## Not a Janus decision

Codex docs pin and archive a project as well as a chat. That is a Codex sidebar object. It is not a Janus Project, and this note does not add one.

For Janus, the desktop chat, the CLI session, and the app-server thread are the objects these pages describe. The domain name is Thread. Pin, as documented, adds no context. Archive, as documented, is not delete.
