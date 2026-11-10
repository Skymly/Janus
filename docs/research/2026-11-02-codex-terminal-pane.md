# Codex integrated terminal pane

Date: 2026-11-02

Question: what is the current Codex bottom terminal as a user-visible surface: how the user opens and hides it, whether it is an interactive terminal, and how it relates to command output shown in the thread?

Scope: official product docs on `learn.chatgpt.com` and `developers.openai.com`, including pages those URLs redirect to, fetched on 2026-11-02. Not blogs, not the Codex CLI source tree, and not a Janus Command Item. These pages say "chat". That is their name for the conversation. This note uses Thread only when speaking about Janus. A command card is not a terminal.

## Answer

The current surface is the ChatGPT desktop app's integrated terminal. It is not a second rendering of command output in the chat.

Each chat has a terminal scoped to that chat's current project or worktree. The product illustration shows it as a drawer beneath the chat. Current settings still say the user chooses where terminal tabs open, but they do not name the choices. A June 2026 changelog item says those choices are the bottom panel and the right panel when the bottom panel is enabled. The bottom panel has its own toggle. The docs describe a shell the user focuses and types in. They do not call it a PTY, and they do not say the pane shows the command output that appears in the chat.

## What the surface is

Each chat in the ChatGPT desktop app includes a terminal scoped to its current project or worktree. The page caption is "Run commands and inspect output without leaving your chat." The illustration caption is "Integrated terminal drawer open beneath a ChatGPT chat."

Source: <https://learn.chatgpt.com/docs/integrated-terminal>

The user runs commands there: validate changes, run scripts, and do Git operations the app's Git controls do not expose. Named examples are `git status`, `git pull --rebase`, `pnpm test` or `npm test`, and `pnpm run lint`. A development server can be started there, or with a local-environment action, before opening the built-in browser.

Sources: <https://learn.chatgpt.com/docs/integrated-terminal>, <https://learn.chatgpt.com/docs/environments/local-environment>, <https://learn.chatgpt.com/docs/browser>

Local-environment actions appear in the top bar and run in this terminal. For a one-off, the user uses the terminal directly. On Windows, actions use the terminal's environment. Local setup scripts use the agent environment: WSL if the agent uses WSL, and PowerShell otherwise. The user configures the integrated terminal independently from the agent, and can keep the agent in WSL while the terminal stays in PowerShell.

Sources: <https://learn.chatgpt.com/docs/environments/local-environment>, <https://learn.chatgpt.com/docs/windows/windows-app>

ChatGPT can read the current terminal output, so it can check a running development server or refer to a failed build while it works with the user. The March 2026 product note says Codex learned to read the integrated terminal for the current chat, and could inspect a running development server or build output directly instead of asking the user to paste it. That is the agent reading the pane. The docs do not say the read is copied into the chat as command output.

Sources: <https://learn.chatgpt.com/docs/integrated-terminal>, <https://learn.chatgpt.com/docs/whats-new>

## How the user opens and hides it

Documented ways to open it:

- Select **New tab**, then **Terminal**.
- **Toggle terminal**, labeled Codex only. The chord is Control+backtick on macOS, Windows, and Linux.
- A Codex Micro Command Key can be assigned an action that opens the terminal. The page does not say that key hides it.

Sources: <https://learn.chatgpt.com/docs/integrated-terminal>, <https://learn.chatgpt.com/docs/reference/commands>, <https://learn.chatgpt.com/docs/features/codex-micro>

Hiding:

- The commands page names the chord **Toggle terminal**. Troubleshooting says to close the terminal panel and reopen it with Control+backtick. It does not name a close button, and it does not say that the toggle chord is that close control.
- **Toggle bottom panel** is a different command, also Codex only: Command+J on macOS, Control+J on Windows and Linux. No current page says this command hides the terminal.

The commands page says some shortcuts appear only when the corresponding feature or view is available. It does not say when the terminal view is unavailable.

Sources: <https://learn.chatgpt.com/docs/reference/commands>, <https://learn.chatgpt.com/docs/reference/troubleshooting>

Placement is not locked to the bottom by current settings prose. The 2026-06-01 changelog item "Terminal placement controls" says:

> Added **Default terminal location** in General settings. When the bottom panel is enabled, choose whether the terminal shortcut and environment actions open terminal tabs in the bottom panel or the right panel.

The current Settings page's General section does not restate that control, its choices, or its default. The app section of Developer settings still says the user chooses where terminal tabs open by default, without naming the two panels. The integrated-terminal illustration still shows a drawer beneath the chat. That illustration is not a stated default.

Sources: <https://learn.chatgpt.com/docs/changelog/rss.xml> (item title "Terminal placement controls", link `https://developers.openai.com/codex/changelog/#codex-2026-06-01-app`), <https://learn.chatgpt.com/docs/whats-new>, <https://learn.chatgpt.com/docs/developer-settings>, <https://learn.chatgpt.com/docs/reference/settings>

`https://developers.openai.com/codex/changelog` returns 308 to `https://learn.chatgpt.com/docs/changelog`. The HTML fetched for that page on 2026-11-02 rendered July through October 2026 only, so the June anchor was not in that snapshot. The wording above is from the official RSS feed linked by the changelog page. `whats-new` still says the desktop app added terminal placement controls and links to the June changelog section.

Older instructions that the terminal icon, or Command+J, toggles the terminal are not on the current pages. `https://developers.openai.com/codex/app/features` returns 308 to `https://learn.chatgpt.com/docs/features`, and that page does not describe this pane. Current commands list Command+J / Control+J as **Toggle bottom panel**. Current troubleshooting reopens the terminal with Control+backtick, not Command+J.

## Whether it is interactive

The docs describe a terminal the user focuses and types in.

- **Clear terminal** applies when the terminal is focused: Control+L, or Command+K on macOS and Control+K on Windows and Linux. The integrated-terminal page also says Command+K opens the command palette and does not clear the terminal; use Control+L. Those statements conflict unless Command+K / Control+K depends on focus. The commands table states the focused case. The integrated-terminal page states the palette case and does not mention the focused exception.
- Troubleshooting tells the user to run `pwd` or `git status` again in the terminal, and to check its current directory and branch.
- On Windows, the user chooses the default integrated terminal. Named options, depending on what is installed, are PowerShell, Command Prompt, Git Bash, and WSL. The change applies only to new terminal sessions. An already open terminal keeps the previous shell until the app is restarted or a new chat is started. The Windows page also tells the user to paste install commands into the integrated terminal.
- The review pane, the integrated terminal, and other code in the app share the **Code font** setting.

That is a user-operated shell session. It is not a documented PTY. The docs do not say PTY, raw mode, alternate screen, job control, resize, or whether a prompt, pager, or full-screen program works there.

Sources: <https://learn.chatgpt.com/docs/reference/commands>, <https://learn.chatgpt.com/docs/integrated-terminal>, <https://learn.chatgpt.com/docs/reference/troubleshooting>, <https://learn.chatgpt.com/docs/windows/windows-app>

## How it relates to command output in the chat

The docs keep the pane and in-chat command output apart.

In the app section of Developer settings, one sentence lists two choices: how much command output appears in chats, and where terminal tabs open by default. It does not say they are the same surface, and it does not name the amount options or the default. The current Settings page does not restate either choice under General.

Sources: <https://learn.chatgpt.com/docs/developer-settings>, <https://learn.chatgpt.com/docs/reference/settings>

When a local chat runs commands in the desktop app, those agent commands run in the sandbox. On Windows, that agent environment is configured independently from the integrated terminal. Actions run in the terminal environment. Setup scripts run in the agent environment. The docs do not say agent commands are displayed in the terminal pane, or that the pane is a view of them.

Sources: <https://learn.chatgpt.com/docs/sandboxing>, <https://learn.chatgpt.com/docs/windows/windows-app>

A shared snapshot of a local Codex thread can include user-visible messages and file changes. It does not include the original thread's tool calls, shell commands, or tool input or output. Shell commands can therefore be thread content distinct from ordinary messages. The page does not identify that content with the integrated terminal.

Source: <https://learn.chatgpt.com/docs/use-chatgpt>

Chat hides technical details such as Git or shell commands. Codex shows developer details, including diff and review views. That comparison does not mention the integrated terminal.

Source: <https://learn.chatgpt.com/docs/use-chatgpt>

Remote review on a phone can include "terminal output" beside outputs, diffs, test results, and screenshots. The page does not define that phrase as this pane.

Source: <https://learn.chatgpt.com/docs/remote-connections>

The documented relationship is narrow. The agent can read the terminal the user is using. A separate setting controls how much command output appears in the chat. Nothing says this pane renders that chat output, or that hiding the terminal hides it.

## Surfaces that are not this pane

- The Codex CLI terminal UI, `/tui`, `/ps` background terminals, and `codex exec` output. The glossary entry "Terminal" means that CLI client, not this drawer.
  - <https://learn.chatgpt.com/docs/glossary>
  - <https://learn.chatgpt.com/docs/developer-commands>
  - <https://learn.chatgpt.com/docs/cli-customization>
- The "integrated terminals" in the WSL guide's VS Code section. That section is about VS Code, not this pane.
  - <https://learn.chatgpt.com/docs/windows/wsl>
- A Janus Command Item. A command card in a Janus Thread is not this terminal, and these docs do not describe that card.

## What the docs do not specify

- Whether the pane is a PTY, and whether it supports resize, signals, job control, an alternate screen, or a pager.
- Whether hiding the panel ends the session, or whether a running command continues while the pane is hidden.
- Whether **Toggle terminal** and **New tab > Terminal** create a tab, focus an existing tab, or only show a panel. The 2026-06-01 item says the terminal shortcut opens terminal tabs. The current shortcut name is Toggle terminal. The two descriptions are not reconciled.
- Where the **New tab** menu sits.
- The default panel, bottom or right, and what happens when the bottom panel is disabled. The June control applies "when the bottom panel is enabled."
- Whether **Toggle bottom panel** hides a terminal open in the right panel, or hides terminal tabs at all.
- A close button, a tab limit, tab titles, or whether **Close current tab** closes a terminal tab.
- Whether the terminal exists for Chat, Work, or a cloud chat. The shortcuts are labeled Codex only. The integrated-terminal page says each desktop chat. Those statements are not reconciled.
- A macOS or Linux shell picker. The named shell list is on the Windows page only.
- Which shell is the Windows default.
- Whether an open terminal follows a worktree change in the same chat. Scope is "current project or worktree." The update rule is not stated.
- How much of the terminal ChatGPT reads, when it reads it, or whether that text appears in the chat.
- The control name, options, and default for how much command output appears in chats.
- Whether agent sandbox commands, approval prompts, or in-chat command output are rendered in this pane.
- Whether "terminal output" in the remote-review list is this pane.
- Pixel size, splitter behavior, or any font detail beyond the shared **Code font**.

## Changelog facts that current settings do not restate

These are first-party changelog items. They are not restated as current settings controls.

- 2026-03-11: "Codex can now read the integrated terminal for the current thread." The current integrated-terminal page still says ChatGPT can read the current terminal output. `whats-new` says "current chat", not "current thread".
- 2026-03-05: copy and paste shortcuts in the integrated terminal on Windows were fixed. Current docs do not list those shortcuts.
- 2026-04-12: "Added terminal tabs per thread, a selected-text Ask Codex overlay, and a Help menu feedback entry." Current docs mention terminal tabs. They do not describe the overlay.
- 2026-06-01: **Default terminal location**, quoted above. Current Settings prose does not restate it.

The RSS links those items to anchors on `https://developers.openai.com/codex/changelog`, which returns 308 to `https://learn.chatgpt.com/docs/changelog`:

- `https://developers.openai.com/codex/changelog/#codex-2026-03-11-app`
- `https://developers.openai.com/codex/changelog/#codex-2026-03-05-app`
- `https://developers.openai.com/codex/changelog/#codex-2026-04-12-app`
- `https://developers.openai.com/codex/changelog/#codex-2026-06-01-app`

The RSS body is the source for those four wordings. The 2026-11-02 HTML snapshot of the changelog page did not include them.
