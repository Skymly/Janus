# Codex desktop settings and shortcut editor

Date: 2026-11-02

Primary sources are the ChatGPT docs on `learn.chatgpt.com`, fetched that day. `https://developers.openai.com/codex/app/settings` and `https://developers.openai.com/codex/app/commands` return `308` to `https://learn.chatgpt.com/docs/reference/settings` and `https://learn.chatgpt.com/docs/reference/commands`. Those learn pages own the claims. CLI `/keymap`, IDE keybindings, and web-only settings are out of scope except where a page uses them as a contrast.

The current desktop product is the ChatGPT desktop app. Codex is a surface in that window, not a second app. The app requires a ChatGPT sign-in. After sign-in you choose ChatGPT or Codex; inside ChatGPT a composer toggle selects Chat or Work. That Chat / Work / Codex choice is a product-surface switch. It is not Janus Mode. Janus Mode remains Coding or CoWork.

The docs say "chat". In Janus that is a Thread. Quotes below keep the official label. Official Steer is the same word Janus uses. Official Queue is the other follow-up behavior, not a Mode.

## How Settings opens

Open Settings from the app menu, `codex://settings`, or `Cmd+,` on macOS / `Ctrl+,` on Windows. The commands reference also lists `Ctrl+,` on Linux. The settings page itself does not mention the Linux binding.

Source: [Settings](https://learn.chatgpt.com/docs/reference/settings), [Commands](https://learn.chatgpt.com/docs/reference/commands).

## What the settings reference page lists

The rendered settings page's headings match its Markdown twin: General, Profile, Keyboard Shortcuts, Notifications, Appearance, Pets, Browser, Computer Use, Personalization, Suggested prompts, Memories, Archived chats, and "Keep a chat near your work".

Other docs name more Settings pages than that list. A deep link that is not a supported `codex://settings/...` path opens the main Settings page.

### General

- Whether **Enter** sends, or `Cmd+Enter` (macOS) / `Ctrl+Enter` (Windows and Linux) is required for multiline prompts or for every prompt. Control labels beyond that sentence are not given.
- **Prevent sleep while running**, so local chats continue while you step away. Documented for macOS and Linux only. Not documented on Windows General.
- **Follow-up behavior**: a message sent while ChatGPT works either steers the current run or waits for the next run. The prompting guide names those **Steer** and **Queue**, and says the desktop default is **Settings > General > Follow-up behavior**. Queued messages appear above the composer and can be edited, reordered, sent, or deleted. The setting also shows the shortcut that uses the other behavior for one message. That shortcut's keys are not named. The IDE extension's `Cmd/Ctrl+Shift+Enter` invert is an IDE setting, not this desktop shortcut.

None of these three General controls is documented as requiring a Chat/Work switch or a plugin market. They do not add an account form beyond the app sign-in. The one-message override shortcut is unknown.

Sources: [Settings](https://learn.chatgpt.com/docs/reference/settings), [Prompting](https://learn.chatgpt.com/docs/prompting#steering-and-queuing).

### Profile — account

Review activity insights, lifetime tokens, peak tokens, streaks, longest task, and token activity. Update picture, display name, and username. Save a profile card; sharing profile cards is on consumer ChatGPT plans. Eligible users send invitations from the profile menu: **Invite a friend** on an eligible personal plan, or **Invite a coworker** in an eligible Business workspace.

`/usage` opens usage and billing settings when that is available with ChatGPT sign-in. What that page contains is not described.

Presumes an account. Not a Chat/Work switch and not a plugin market.

Sources: [Settings](https://learn.chatgpt.com/docs/reference/settings), [Slash commands](https://learn.chatgpt.com/docs/reference/slash-commands).

### Keyboard shortcuts

See the editor section below. The editor itself is not documented as an account, Chat/Work, or plugin-market control. Some commands it can bind are.

### Notifications

Desktop Settings chooses whether turn-completion alerts appear never, only while ChatGPT is in the background, or always. Separate controls turn permission notifications and question notifications on or off. The operating system may ask for notification permission.

**Settings > Notifications** with push, email, or SMS is the web surface, not the desktop section.

Not a Chat/Work switch and not a plugin market. No extra account control is named; the OS permission prompt is local.

Source: [Notifications](https://learn.chatgpt.com/docs/notifications), [Settings](https://learn.chatgpt.com/docs/reference/settings).

### Appearance

Choose a base theme, adjust accent, background, and foreground colors, and change the UI and code fonts. Troubleshooting says the Settings pane label is **Code font**, and that font is used for the review pane, the integrated terminal, and other code in the app.

You can also share a custom theme with friends. Sharing presumes an account. The theme, color, and font controls are not documented as a Chat/Work switch or a plugin market.

Sources: [Settings](https://learn.chatgpt.com/docs/reference/settings), [Troubleshooting](https://learn.chatgpt.com/docs/reference/troubleshooting).

### Pets — workspace may disallow; account sentence is web

Desktop path is **Settings > Pets**, or the profile menu's **Pets** item. Choose a built-in or custom pet, or **Mini** to keep the chat controls without a pet. **Customize** adjusts **Pet size**; **Reset** restores the default. **Hide pet** is also in this section. **Create pet**, then **Refresh**, brings a custom pet back. Selection and position persist. A custom pet also appears in Profile. Custom pets created in the desktop app are stored on that computer and do not automatically sync to ChatGPT web. Pets respect the OS reduced-motion setting.

Floating pets are macOS and Windows. If the controls are unavailable, update the app and check whether the workspace allows pets.

The sentence "available for your account and workspace" is the web picker, **Settings > Personalization > Pet**. Do not treat that as the desktop page.

Desktop Pets are workspace-gated. They are not documented as the Chat/Work switch or the plugin directory. The account-and-workspace sentence is web-only.

The **Show pet** binding is edited in Keyboard Shortcuts, not here.

Source: [Pets](https://learn.chatgpt.com/docs/pets), [Settings](https://learn.chatgpt.com/docs/reference/settings).

### Browser — plugin, and organization can lock controls

The settings page says these settings install or enable the bundled Browser plugin, set up the browser extension, and manage browser permissions. Under **Agent permissions**, set defaults and per-site exceptions for **Browse**, **Download**, and **Upload**, with **Requires approval**, **Always allow**, and **Block**. Removing a site's custom permissions resets them to the defaults. The organization can restrict these controls.

The browser guide, for the desktop app, adds:

- Manage browser data and any profile-import features available on the device. The built-in browser profile is separate from the regular browser.
- Choose a download folder, reset it to the system Downloads folder, or turn on **Ask where to save downloads**.
- Search history, reopen a page, remove entries when the organization permits it, and **Clear browsing data** for a time range and data types.
- **Settings > Browser > Agent permissions** for browsing, downloads, and uploads. ChatGPT still asks before sensitive actions. It cannot automate file uploads in the built-in browser.
- Under **Developer mode**, **Enable full CDP access**. If the organization disabled it, it cannot be enabled locally. Admins can set `browser_use_full_cdp_access = false` under `[features]` in `requirements.toml`.

The same browser guide says the built-in browser is included and installs automatically. That does not cancel the settings page's "install or enable the bundled Browser plugin" sentence. Both stand.

**Settings > Cloud browser** is inside the web Work section, not the desktop Browser section.

Presumes a plugin install/enable step and an optional browser extension. Organization restriction is an account/workspace admin gate. Computer Use inside the browser is documented for ChatGPT Work or Codex, not as a setting that exists only behind the Chat/Work switch.

Sources: [Settings](https://learn.chatgpt.com/docs/reference/settings#browser-use), [Browser](https://learn.chatgpt.com/docs/browser), [Developer settings](https://learn.chatgpt.com/docs/developer-settings).

### Computer Use — plugin directory, Work or Codex

Setup is not only a Settings page. Select ChatGPT and switch to Work, or select Codex. Open **Plugins > Computer Use**, install or enable the plugin, turn on the server and skill toggles, then **Try now**. Then open **Settings > Computer use** to review app access. Connected browser controls show **Manage**. Approved apps appear under **Always-allowed apps**. **Always allow** can be revoked from **Settings > Computer Use > Always allow**.

On Windows, persistent allow decisions are also `always_allowed_app_ids` under `[computer_use.windows]` in `$CODEX_HOME/config.toml`. The Settings list is the revoke path. Admins can disable Computer Use with `[features].computer_use = false`.

**Locked use** is macOS only: **Settings > Computer Use**, enable locked use. Windows Computer Use stays in the foreground. Enabling locked use installs an Apple authorization plug-in.

macOS also needs Screen Recording and Accessibility. Revoke those in macOS Privacy & Security, not in the app. The Linux preview does not have Computer Use.

A Messages plugin example restores per-send approval from **Settings > Computer use**, **Manage** next to **Messages**, then remove the chat under **Always allowed to send**.

`codex://settings/computer-use/google-chrome` opens Google Chrome settings for computer use. Controls on that page, beyond the deep-link description and the **Manage** action, are unknown.

Presumes the plugin directory. The Work setup path uses the Chat/Work switch. The Codex path does not. Organization can restrict apps and whether approvals can be saved.

Sources: [Computer Use](https://learn.chatgpt.com/docs/computer-use), [Plugins](https://learn.chatgpt.com/docs/plugins), [Commands](https://learn.chatgpt.com/docs/reference/commands).

### Personalization, suggested prompts, memories

**Personalization** on the desktop settings page is edit personal instructions in `AGENTS.md` for the selected machine. Repository instructions can also apply. The prompting guide says cross-chat preferences go in **Settings > Personalization** as custom instructions.

**Base style and tone** and **Reference my writing style** are web settings. A prompting card says the desktop personalization anchor sets a default personality, but the desktop section does not name a personality control. Whether desktop Personalization has one is unknown.

**Suggested prompts**: context-aware suggestions for follow-ups and tasks when you start or return to ChatGPT. No on/off control is named. Whether this section is a toggle is unknown. No account, Chat/Work, or plugin-market presumption is stated.

**Memories**, in **Settings > Personalization**:

- **Enable Codex memories**, where available, for the selected machine.
- **Allow memories from tool-assisted chats**: whether chats that use MCP tools or web search can contribute.
- **Delete Codex memories**, which also clears Computer History on that machine when Computer History is available.

`/memories` is a per-chat control, not the Settings toggle. Local files live under `$CODEX_HOME/memories/` and `memories_v2/`. Web ChatGPT memory, including ChatGPT Work's account memory, is a different store.

The desktop memory toggles are machine-local. "Where available" is not given a plan name. They are not documented as a Chat/Work switch or a plugin market. Tool-assisted chats mention MCP tools, not the plugin directory.

Sources: [Settings](https://learn.chatgpt.com/docs/reference/settings), [Memories](https://learn.chatgpt.com/docs/customization/memories), [Personalize ChatGPT](https://learn.chatgpt.com/docs/personalize), [Prompting](https://learn.chatgpt.com/docs/prompting).

### Archived chats

Lists archived chats with dates and project context. **Unarchive** restores one. The desktop projects guide says the same path: **Settings > Archived chats**.

**Settings > Data Controls > Archived chats** is the web surface.

No account, Chat/Work, or plugin-market presumption is stated. "Project context" is a Codex project. Janus has no Project entity. That is a product-model mismatch, not one of those three gates.

Sources: [Settings](https://learn.chatgpt.com/docs/reference/settings#archived-tasks), [Projects](https://learn.chatgpt.com/docs/projects).

### Keep a chat near your work

The settings page documents popping an active chat into a separate window and turning on **Always on top**. It does not say those controls live inside the Settings panel. Whether they are Settings toggles is unknown.

Source: [Settings](https://learn.chatgpt.com/docs/reference/settings#keep-a-task-near-your-work).

## Settings pages outside that table of contents

### Git and code review — menu path disagrees

Developer settings, app surface: under **Settings > Git**, **Review delivery** is **Inline** (`/review` in the current chat when possible) or **Detached** (a separate review chat).

The code-review guide, app surface: reviews run in the current chat by default; under **Settings > General > Code review**, choose **Detached**. It links to the developer-settings paragraph that says **Settings > Git**.

Both pages are current. Which menu path the app shows is unknown. Do not pick one.

Other Git settings, without a repeated menu path: standardize branch naming, choose whether Codex uses force pushes, and set prompts for commit messages and pull request descriptions.

Review instructions are a third place: the gear next to **Review with Codex**, or **Settings > Code Review**. Instructions apply across repositories. Optional suggested instructions are **Comic book**, **Visualization**, or **PDF**. **Save** or **Run review**.

None of these is documented as an account form, a Chat/Work switch, or a plugin market.

Sources: [Developer settings](https://learn.chatgpt.com/docs/developer-settings), [Code review](https://learn.chatgpt.com/docs/code-review).

### Project and terminal behavior

Choose where files open, how much command output appears in chats, and where terminal tabs open by default. The menu path is not named.

On Windows, settings illustrations show a default **Open** app (Visual Studio, VS Code, or another editor) and an integrated-terminal choice. A per-project **Open** choice overrides the default. Terminal options, depending on what is installed: PowerShell, Command Prompt, Git Bash, WSL. The terminal change applies only to new terminal sessions.

The Windows page does not say these are the same controls as "where files open" and "where terminal tabs open". Treat that identity as unknown.

Windows Settings also has an agent selector: Windows native or WSL. Switching to WSL requires an app restart. The terminal choice is independent of the agent. The control's section name is not given.

Not an account form, Chat/Work switch, or plugin market.

Sources: [Developer settings](https://learn.chatgpt.com/docs/developer-settings), [Windows app](https://learn.chatgpt.com/docs/windows/windows-app).

### Configuration — one named toggle

If a model supports Ultra but Ultra is missing from the desktop model slider, **Settings > Configuration** has **Ultra in model picker slider**.

Other controls on that page are unknown. Developer settings say the app has unnamed in-app controls for common agent settings, and `config.toml` for advanced options. They do not list those controls. Opening `config.toml` from a gear menu is documented for the IDE extension, not for this desktop page.

The toggle is not a Chat/Work switch or a plugin market. Which models exist is plan-gated; the toggle only reveals Ultra in the slider.

Source: [Models](https://learn.chatgpt.com/docs/models).

### MCP servers

Desktop steps: **Settings**, then **MCP servers**, **Add server**, name, **STDIO** or **Streamable HTTP**, command or URL, **Save**, **Restart**. The list shows enabled servers and OAuth servers; **Authenticate** starts sign-in. `/mcp` in the composer lists connected servers.

Developer settings also say enable recommended servers or add your own, and that OAuth starts in the app. Recommended servers are not identified as the plugin directory. Whether they are a market is unknown.

Custom servers are not documented as the plugin market. OAuth is per server. The configuration is `config.toml`, shared with CLI and IDE.

Source: [MCP](https://learn.chatgpt.com/docs/extend/mcp), [Developer settings](https://learn.chatgpt.com/docs/developer-settings).

### Worktrees

**Settings > Worktrees** changes **Worktree root**. The default root is `$CODEX_HOME/worktrees`.

The desktop app also lets you change the cleanup limit or turn off automatic deletion "in settings". Default limit is the most recent 15 Codex-managed worktrees. The control names for the limit and the deletion switch are not given.

Not an account form, Chat/Work switch, or plugin market.

Source: [Worktrees](https://learn.chatgpt.com/docs/environments/git-worktrees).

### Appshots — separate hotkey, not the shortcut editor

macOS and Windows. Not documented for Linux.

Default capture: both Command keys on macOS, both Alt keys on Windows, or a custom hotkey. **Settings > Appshots** holds that global shortcut. The keyboard-shortcut editor does not. The macOS commands table also lists `Cmd+Cmd` as Take an Appshot. The Windows and Linux command tables do not list the Appshot keys.

**Appshot destination**: **Current chat**, **New chat**, or **Automatic**. Automatic starts a new chat unless you interacted with a chat in the last 60 seconds; consecutive Appshots stay in that chat.

The organization can disallow Appshots. That is an account/workspace gate on availability. The hotkey and destination controls are not a Chat/Work switch or a plugin market. After an Appshot is in a chat, Work or Codex may use a matching installed plugin; that is not the settings control.

Source: [Appshots](https://learn.chatgpt.com/docs/appshots), [Commands](https://learn.chatgpt.com/docs/reference/commands).

### Voice — account

**Settings > Voice > Voice chat hotkey** sets a shortcut. No default keys are given. This is not the Keyboard Shortcuts editor.

On macOS, **Screen context** in **Settings > Voice** lets a spoken request take an Appshot of the frontmost window. The organization can disable that.

ChatGPT Voice in the desktop app requires Plus, Pro, Business, Edu, or Enterprise, and depends on rollout and workspace settings. It is documented for Chat, Work, and Codex, so it does not exist only behind the Chat/Work switch. It is not a plugin market.

Dictation is a composer **Dictate** button. No dictation hotkey setting is documented.

Source: [ChatGPT Voice](https://learn.chatgpt.com/docs/features/voice).

### Connections — account

**Settings > Connections**:

- **Control this Mac or PC**: **Set up** or **Add**, approve remote access, complete verification. A QR code pairs a phone. Setup confirms the same ChatGPT account and workspace, plus MFA, SSO, or a passkey when required.
- Manage connected devices. Choose whether to keep the computer awake, enable Computer Use, or install the Chrome extension.
- **Control other devices**: add another host. A device can allow remote access and control another device at the same time. Documented on Mac or Windows where the feature is available.
- SSH: add or enable a host from `~/.ssh/config`, then choose a remote project folder. `codex://settings/connections/ssh/add?name=<ssh-config-host>` adds that alias, disables automatic connection, and opens SSH settings. A missing alias still opens SSH settings and shows an error.

Deep links also name `codex://settings/connections/computer` and `codex://settings/connections/devices`.

Presumes a ChatGPT account. Installing the Chrome extension from this page is an extension install, not documented as the plugin directory. Not a Chat/Work switch.

The Connections "keep awake" choice is not the General **Prevent sleep while running** toggle. General prevent-sleep is macOS and Linux. Whether Windows General has a sleep toggle is unknown.

Source: [Remote connections](https://learn.chatgpt.com/docs/remote-connections), [Commands](https://learn.chatgpt.com/docs/reference/commands).

### Import — can bring plugins

**Settings > Import**. If Import is not a section yet, **General** has **Import other agent setup**. Import from Claude Code, Claude Cowork, or Cursor. Choose items, then open an imported project or chat. Automatic updates and import history live in the same section. Imported plugins or connections that need authorization are finished in the app. Import does not change or delete the other agent's setup.

This is not documented as the plugin directory. It does import plugins. Not a Chat/Work switch. No extra account form is named.

Source: [Import](https://learn.chatgpt.com/docs/import).

### Computer History — account, macOS

Off by default. Business or Enterprise needs an administrator grant first; that grant does not opt you in. If the workspace role has no access, local settings cannot enable it. If the setting is missing, the plan or the admin enablement may be why.

Path: Settings, under **Integrations**, **Computer history**, then **Turn on**. It requires Memories. **Settings > Computer history > Permissions** has **Exclude these apps**, **Exclude these websites**, **Include only these apps**, and **Include only these websites**. **Settings > Computer history > History** is the timeline. Pause, resume, and turn off are in those settings or the macOS menu bar.

Presumes an account, plan, and possibly a workspace admin. macOS only. Not a Chat/Work switch or a plugin market.

Source: [Computer History](https://learn.chatgpt.com/docs/customization/computer-history).

### Codex Micro — account, device

After the desktop app detects a Micro, **Settings > Codex Micro** remains available. Open it from the device settings, or from the Micro icon beside the account name. A long dial press opens it unless a custom dial assignment replaces that shortcut.

Documented controls include what Agent Keys follow (most recent chats, pinned chats, priority chats, or custom assignments), Command Key actions, analog stick, dial mode, lighting, voice, and separate microphone keys. A Command Key can open the browser or terminal, manage chats, review changes, run Git and pull request actions, attach files, open plugins or scheduled tasks, change reasoning effort, run a skill, or assign another shortcut.

Presumes an account (the icon sits beside the account name) and the device. One assignable action opens plugins; the page is not the plugin directory. Not a Chat/Work switch.

Source: [Codex Micro](https://learn.chatgpt.com/docs/features/codex-micro).

## Not Settings controls

These are easy to mistake for the settings window.

- Permission mode sits under the composer: **Ask for approval**, **Approve for me**, and **Full access** when available. Managed requirements can restrict **Ask for approval**. Not a Settings page.
- **IDE context** is turned on from the app composer, not from a Settings section.
- The **Plugins** tab browses and installs the universal plugin directory. That is the plugin market. It is a tab, not a Settings page. After install, plugins can be used in Chat or Work, or in Codex. Workspace settings can limit which plugins a user can install; that limit is not described as a user control in the desktop Settings window.
- Activity view filters can include **Work**, **Chat**, **Pinned**, and **Scheduled**. That is the view's options, not a Settings page. It does presume the Chat/Work surfaces when those options are shown.
- Slash commands, including `/plan` and `/goal`, are composer commands. `/usage` is the exception that opens a settings surface, noted under Profile.

Sources: [Permissions](https://learn.chatgpt.com/docs/permission-modes), [Developer settings](https://learn.chatgpt.com/docs/developer-settings), [Plugins](https://learn.chatgpt.com/docs/plugins), [Notifications](https://learn.chatgpt.com/docs/notifications).

## Shortcut editor

Documented behavior, and only this:

- Open with `Cmd+/` (macOS) or `Ctrl+/` (Windows and Linux), or open **Settings > Keyboard Shortcuts**.
- Review commands.
- Change bindings.
- Reset custom shortcuts to their defaults.
- Search by command name.
- Switch the search field to keystroke mode and press a combination to find the command that uses it.
- **Search chats** has no default. Assign one in this editor. When expanded matching is available, search can match chat content and Git branch names.
- **Show pet** is changed here. Defaults, while the desktop app is running: `Option+Space` on macOS, `Windows+Alt+P` on Windows. Pressing it again keeps the floating controls open and focuses Quick Chat. Linux has no documented Show pet default. Floating pets are macOS and Windows.
- Some shortcuts appear only when the corresponding feature or view is available.
- On Linux, experimental native Wayland can affect shortcut support. Floating windows, window positioning, focus, and keyboard shortcuts may not fully work. Native Wayland is a launch flag (`chatgpt --ozone-platform=wayland`), not a Settings toggle. The app otherwise uses XWayland when available.

Appshots and the voice-chat hotkey are separate settings, not this editor.

Not documented, so unknown:

- Whether every listed command can be rebound, or only some.
- Whether the editor lists only commands the running app already has. "Appear only when the feature or view is available" describes the shortcut tables, not the editor's catalog. Show pet is editable here and is absent from those tables, so the editor is not limited to the printed tables. That still does not say it can bind a command the app does not have.
- How a new binding is captured. Keystroke mode is documented for search, not for assignment.
- Conflict handling, unbinding, per-command reset versus reset-all, and whether mouse buttons (Mouse Back / Mouse Forward) are editable.
- Where custom bindings are stored, and whether they survive reinstall or follow `config.toml`. CLI `tui.keymap` is not this editor.
- Platform differences inside the editor. Only the default tables differ by platform.

Sources: [Settings](https://learn.chatgpt.com/docs/reference/settings), [Commands](https://learn.chatgpt.com/docs/reference/commands), [Pets](https://learn.chatgpt.com/docs/pets), [Linux app](https://learn.chatgpt.com/docs/linux/linux-app#wayland-support).

### Windows defaults

The commands page owns this table. "Chat" in the table is the official label. Janus calls that a Thread.

| Command | Default | Surface note |
| --- | --- | --- |
| Open command menu | Ctrl+Shift+P or Ctrl+K | |
| Open settings | Ctrl+, | |
| Open keyboard shortcuts | Ctrl+/ | |
| Open folder | Ctrl+O | Codex and Work only |
| Navigate back | Ctrl+[ or Mouse Back | |
| Navigate forward | Ctrl+] or Mouse Forward | |
| Increase font size | Ctrl++ or Ctrl+= or Ctrl+Numpad + | |
| Decrease font size | Ctrl+- or Ctrl+Numpad - | |
| Reset font size | Ctrl+0 or Ctrl+Numpad 0 | |
| Toggle sidebar | Ctrl+B or Ctrl+Shift+S | |
| Toggle bottom panel | Ctrl+J | Codex only |
| Toggle terminal | Ctrl+backtick | Codex only |
| Clear terminal | Ctrl+L or Ctrl+K | Terminal focused |
| Clear all unread indicators | Shift+Esc | Codex only |
| Undo last app action | Ctrl+Z | |
| Redo last app action | Ctrl+Y or Ctrl+Shift+Z | |
| Close current tab or window | Ctrl+W or Ctrl+F4 | |
| Reopen closed tab | Ctrl+Shift+T | |
| Close other tabs | Ctrl+Alt+W | |
| Toggle full screen | F11 | |
| Quit the app | Ctrl+Q | |
| New chat | Ctrl+N or Ctrl+Shift+O | |
| New standalone chat | Ctrl+Alt+O | Codex only |
| Quick chat | Ctrl+Alt+N | ChatGPT only |
| New temporary chat | Ctrl+Shift+N | ChatGPT only |
| Archive chat | Ctrl+Shift+A | |
| Mark chat as unread | Ctrl+Shift+U | |
| Pin or unpin chat | Ctrl+Alt+P | |
| Rename chat | Ctrl+Alt+R | |
| Open side chat | Ctrl+Alt+S | Codex only |
| Search chats | Not assigned | Assign in this editor |
| Find in chat | Ctrl+F | |
| Find next match | Ctrl+G | |
| Find previous match | Shift+F3 | |
| Previous chat or tab | Ctrl+Shift+Tab or Ctrl+Shift+[ or Ctrl+Page Up | |
| Next chat or tab | Ctrl+Tab or Ctrl+Shift+] or Ctrl+Page Down | |
| Next chat needing attention | Ctrl+Alt+A | Codex only |
| Open recent chat 1-6 | Ctrl+Alt+1-6 | |
| Go to chat 1-9 | Ctrl+1-9 | |
| Open model picker | Ctrl+Shift+M | |
| Open recent models | Alt+M | |
| Open project picker | Ctrl+Alt+Shift+O | |
| Restore previous composer prompt | Up | Composer empty |
| Approve request | Enter | Approval request open |
| Decline request | Esc | Approval request open |
| Switch to Chat, Work, or Codex | Alt+1, Alt+2, or Alt+3 | In the order shown. This command is the Chat/Work/Codex switch |
| Toggle Activity view | Ctrl+Alt+U | When Activity is available |
| Run environment action 1 | Win+Shift+D | When the environment defines a primary action |
| Search files | Ctrl+P | Codex only |
| Toggle file tree | Ctrl+Shift+E | Codex only |
| Open review tab | Ctrl+Shift+G | Codex only |
| Switch between chat and tabs | Ctrl+Alt+B | Full view; shows or hides tabs in split view |
| Open browser tab | Ctrl+T | Built-in browser available |
| Cycle workspace layout | Ctrl+Shift+B | Full, split, or hidden tabs |
| Enter or exit full view | Ctrl+Shift+F | |
| Go to line or focus browser address bar | Ctrl+L | Depends on the focused view |
| Browser back / forward | Alt+Left / Alt+Right | Browser focused |
| Reload browser page | Ctrl+R | Browser focused |
| Reload browser page without cache | Ctrl+Shift+R | Browser focused |
| Copy browser URL | Ctrl+Shift+C | Browser focused |
| Toggle browser browse or comment mode | Ctrl+Shift+. | Commenting available |
| Copy conversation path | Ctrl+Alt+Shift+C | Codex only |
| Copy chat deep link | Ctrl+Alt+L | |
| Copy working directory | Ctrl+Shift+C | Codex only |

The Windows table does not list Start voice chat, Take an Appshot, or Show pet. Those live elsewhere, as above.

Linux matches this table except **Run environment action 1** is `Super+Shift+D`. macOS uses Command/Option equivalents, adds **Start voice chat** (`Ctrl+Shift+V`, when available) and **Take an Appshot** (both Command keys), uses `Cmd+Shift+Z` alone for redo, `Cmd+Ctrl+F` for full screen, `Cmd+Q` to quit, and `Cmd+Shift+G` for find previous. macOS does not list `Ctrl+=` as a zoom-in alias. Copy browser URL and copy working directory are both `Cmd+Shift+C` on macOS, distinguished by focus, the same collision as Windows `Ctrl+Shift+C`.

Commands marked Codex and Work only, ChatGPT only, or "Switch to Chat, Work, or Codex" presume the product-surface switch. Codex-only commands presume the Codex surface, not the Chat/Work toggle. Browser commands presume the built-in browser, which the settings page ties to the Browser plugin.

Source: [Commands](https://learn.chatgpt.com/docs/reference/commands).

## Not this editor

- CLI `/keymap` inspects and writes `tui.keymap` in `config.toml`. An empty binding list unbinds a TUI action. That is not the desktop editor, and the desktop docs do not say unbind works the same way.
- IDE keybindings are VS Code **Preferences: Open Keyboard Shortcuts**, searched by command id such as `chatgpt.newChat`. Not the desktop editor.

Source: [Developer commands](https://learn.chatgpt.com/docs/developer-commands), [Config basics](https://learn.chatgpt.com/docs/config-file/config-basic).

## Presumption index

Janus has no account, no Chat/Work switch, and no plugin market. Settings that presume one of those:

| Presumes | Settings |
| --- | --- |
| Account | Profile identity, usage, invitations, and profile-card sharing. `/usage` billing settings. Share a custom theme. Voice, including the voice hotkey and macOS screen context. Connections pairing. Codex Micro beside the account name. Computer History plan and workspace grant. Organization locks on browser permissions, CDP, Computer Use, Appshots, and voice screen context. Desktop Pets are workspace-gated; the account-and-workspace pet picker is web-only. |
| Chat/Work switch | No Settings page is the switch. The switch is the composer control and the shortcut **Switch to Chat, Work, or Codex**. Commands marked ChatGPT only, or Codex and Work only, presume those surfaces. Computer Use setup tells you to switch to Work or select Codex before the plugin install; the Codex path does not need the Chat/Work toggle. Cloud-browser settings are web Work, not this desktop window. |
| Plugin market | The Plugins tab, which is not Settings. Computer Use install from **Plugins > Computer Use**, then the Computer Use settings page. Browser settings that install or enable the bundled Browser plugin and the browser extension. Import can bring plugins, but is not documented as the directory. Recommended MCP servers are not identified as the directory. A Codex Micro Command Key can open plugins; that page is not the directory. |

Settings with none of those three documented: Enter-to-send, macOS/Linux prevent-sleep, follow-up Steer/Queue, notification delivery and the two notification toggles, theme/colors/fonts apart from sharing, AGENTS.md personalization, archived-chat list and unarchive, Git branch/force-push/prompt settings, review instructions, project/terminal/Windows Open and terminal choices, Windows native versus WSL agent, worktree root, custom MCP add-server, Appshot hotkey and destination apart from an org availability lock, and the shortcut editor itself.

## Unknown, left unknown

- Follow-up one-message shortcut keys.
- Suggested prompts control type.
- Desktop personality control.
- Whether pop-out and **Always on top** are Settings controls.
- Which in-app agent controls exist besides **Ultra in model picker slider**.
- Whether Windows Open / terminal settings are the developer-settings project and terminal controls.
- Windows General prevent-sleep.
- Review delivery menu path: **Settings > Git** versus **Settings > General > Code review**.
- Names of the worktree cleanup limit and auto-delete controls.
- Controls on the Google Chrome computer-use settings page.
- Contents of usage and billing settings.
- Whether recommended MCP servers are a catalog or the plugin directory.
- Shortcut-editor scope, capture gesture, conflicts, unbind, reset granularity, mouse bindings, and persistence.
- Linux Show pet, Linux Appshots, and Linux Computer Use. Computer Use is explicitly absent from the Linux preview. The others are simply not documented.
