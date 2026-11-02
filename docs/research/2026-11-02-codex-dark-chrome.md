# Codex desktop dark chrome

Date: 2026-11-02

## Question

What published facts describe the current Codex desktop dark chrome for color, type, spacing, radius, control height, sidebar row density, and composer shape?

## Method

Checked on 2026-11-02 against official docs only: `learn.chatgpt.com`, `developers.openai.com`, and pages those URLs redirect to.

`https://developers.openai.com/codex/app/settings` returns 308 to `https://learn.chatgpt.com/docs/reference/settings`. The Markdown twin follows through to `https://learn.chatgpt.com/docs/reference/settings.md`. `https://developers.openai.com/codex/llms.txt` returns 308 to `https://learn.chatgpt.com/docs/llms.txt`.

That index lists the desktop app, settings, commands, and the Windows app. It has no design-token page and no page whose title is about desktop chrome. `https://learn.chatgpt.com/docs/changelog.md` returned 404. The changelog is the HTML page `https://learn.chatgpt.com/docs/changelog`. The combined export `https://learn.chatgpt.com/docs/llms-full.txt` was searched for the appearance sentence, hex colors, radius, row height, and control height. The appearance sentence there is the same Settings paragraph. No desktop chrome measurement appears.

Not used as sources:

- `docs/research/2026-09-02-codex-ui-layout.md`. That note is prior art, not the source of truth.
- The closed-source desktop shell, local app state, and screenshots. A caption or diagram is not a spec, and this note does not read pixels out of one.
- Blogs.
- CSS classes on the documentation site itself (`dark:bg-black`, `h-16`, `rounded-2xl`, and the like). Those style the docs site, not the Codex desktop shell.
- Links that are not redirects. The plugin UI guidelines link to a Figma file and to `https://openai.github.io/apps-sdk-ui/`. The composer-predictions page links to Help Center articles. Those links were not followed.

OpenAI's desktop docs say "chat" for the surface Janus calls a Thread. Quoted sentences below keep the docs' words.

## Answer

Official pages do not publish a Codex desktop dark-chrome token spec. They name qualitative appearance controls and some chrome regions. They do not specify color values, type family, size, or weight, a spacing scale, radius, control height, sidebar row density, or composer shape.

The current desktop product is documented as the ChatGPT desktop app, with Codex as a surface in that window, not as a separately specified visual shell. Nothing on these pages says that the current default is a dark theme.

## Published facts

### Product frame

- Install and open the ChatGPT desktop app, then choose ChatGPT or Codex. In ChatGPT, a toggle above the composer selects Chat or Work. In Codex, start with New chat. Source: <https://learn.chatgpt.com/docs/app.md>
- In the ChatGPT desktop app, open the ChatGPT dropdown and select Codex. Source: <https://learn.chatgpt.com/docs/environments/modes.md>
- The desktop command reference includes "Switch to Chat, Work, or Codex (In the order shown)" on macOS, Windows, and Linux. Source: <https://learn.chatgpt.com/docs/reference/commands.md>

That is a surface switch, not a theme. The docs do not say whether Chat, Work, and Codex share one theme.

### Color

Settings, Appearance, says:

> In **Settings**, you can change the app appearance by choosing a base theme, adjusting accent, background, and foreground colors, and changing the UI and code fonts. You can also share your custom theme with friends.

The same page's caption is only: "Illustration: ChatGPT desktop app Appearance settings showing theme selection, color controls, and font options." Source: <https://learn.chatgpt.com/docs/reference/settings.md>

The changelog repeats that qualitative sentence under Codex app 26.312 (2026-03-12). The image alt text is "Codex app theme settings showing custom themes, color controls, and font settings." Source: <https://learn.chatgpt.com/docs/changelog#codex-2026-03-12-app>

Later changelog lines name features, not palettes:

- Codex app 26.324 (2026-03-25): "Added automation titles and icons in the sidebar, plus bundled Raycast themes." No theme names, no colors, and no statement that a Raycast theme is the dark default. <https://learn.chatgpt.com/docs/changelog#codex-2026-03-25-app>
- Codex app 26.417 (2026-04-20): "Added collapsible sidebar sections, tray usage-limit surfacing, and a command-palette theme switcher." No palette. <https://learn.chatgpt.com/docs/changelog#codex-2026-04-20-app>
- Codex app 26.609 (2026-06-11), under "Usage resets and Browser Developer mode": "Added customizable macOS Dock icons with light and dark Codex variants." Those are Dock icons, not window chrome. <https://learn.chatgpt.com/docs/changelog#codex-2026-06-11-app>

No page names a default theme, a dark theme, a hex value for the shell, or a custom-theme file schema.

### Type

- Settings names two font controls, "UI and code fonts." It does not name a family, size, weight, or line height. Source: <https://learn.chatgpt.com/docs/reference/settings.md>
- Troubleshooting says: "Codex uses the same font for the review pane, integrated terminal and any other code displayed inside the app. You can configure the font inside the Settings pane as **Code font**." No family, size, or weight. Source: <https://learn.chatgpt.com/docs/reference/troubleshooting.md>
- The desktop command reference documents Increase font size, Decrease font size, and Reset font size for macOS, Windows, and Linux. It does not give a default size, a step, or which text the shortcuts scale. Source: <https://learn.chatgpt.com/docs/reference/commands.md>

### Spacing, radius, and control height

No official desktop page publishes a spacing scale, a radius, or a control height. The font-size shortcuts are not a control-height spec. They do not say what grows.

Two nearby sentences are not shell tokens, and they still publish no desktop measurements:

- Codex app 26.519 (2026-05-21): "Advanced in-app browser annotations let you tweak styling such as font size, colors, and spacing directly using annotations." That is annotation styling inside the browser, not the desktop chrome, and it gives no values. <https://learn.chatgpt.com/docs/changelog#codex-2026-05-21>
- ChatGPT for iOS (2026-07-20), topic `codex-mobile`: "Fixed composer spacing, attachment menu padding, and duplicate transcription indicators." No values, and it is not the desktop shell. <https://learn.chatgpt.com/docs/changelog#codex-2026-07-20-mobile>

### Sidebar

- The command reference documents Toggle sidebar: macOS `⌘+B` or `⌘+⇧+S`; Windows and Linux `Ctrl+B` or `Ctrl+Shift+S`. No row height. Source: <https://learn.chatgpt.com/docs/reference/commands.md>
- The Windows page caption is only: "Illustration: ChatGPT desktop app for Windows showing a project sidebar, active chat, and review pane." Source: <https://learn.chatgpt.com/docs/windows/windows-app.md>
- Troubleshooting describes hover, the three dots, **Remove**, the filter icon next to **Chats**, and **Add new project** next to **Chats**. No padding or density. Source: <https://learn.chatgpt.com/docs/reference/troubleshooting.md>
- Changelog 26.417 adds "collapsible sidebar sections." No row height. Source: <https://learn.chatgpt.com/docs/changelog#codex-2026-04-20-app>

### Composer shape

The composer is a named control. Its shape is not specified.

- Modes page caption: "Illustration: Desktop composer with the Work in menu open to This computer and Cloud, and a separate Worktree option." Source: <https://learn.chatgpt.com/docs/environments/modes.md>
- On Windows, select **Ask for approval** beneath the composer. Source: <https://learn.chatgpt.com/docs/windows/windows-app.md>
- **Approve for me** is in the permissions control below the composer. Source: <https://learn.chatgpt.com/docs/reference/troubleshooting.md>
- "Restore previous composer prompt (When the composer is empty)" is the up arrow. Source: <https://learn.chatgpt.com/docs/reference/commands.md>
- Composer predictions put a suggestion in the message box. The toggle is **Show predictions** under **Settings → General → Composer**. No radius, height, or padding. Source: <https://learn.chatgpt.com/docs/features/composer-predictions.md>
- Codex app 26.320 (2026-03-20): "Added Floating Composer v2." No shape. Source: <https://learn.chatgpt.com/docs/changelog#codex-2026-03-20-app>

## What those sources do not specify

- Whether the current or default theme is dark, and the name of any base theme
- Whether a bundled Raycast theme, a command-palette theme, or a CLI theme is the desktop default
- Any color value for accent, background, foreground, or any other chrome role
- UI font and code font family, size, weight, and line height
- Which text the font-size shortcuts scale, and the step or reset size
- A spacing scale, padding, or gap for the shell
- Radius
- Control height
- Sidebar row height, padding, or density
- Composer radius, height, padding, or other shape
- Whether Chat, Work, and Codex share one theme
- The custom-theme share format
- Whether "Floating Composer v2" changed shape

## Numbers that are not desktop chrome

The combined docs export does contain numbers and hex values. Each one belongs to another surface. None is a Codex desktop chrome token.

- Browser Annotation API examples, for a website's own annotation controls, include a sample `--card-padding: 16px`, a sample `currentValue: "#f6f3ec"`, and a table that says a color control value is a hex color such as `"#2563eb"`. The page is about customizing selection and preview controls on a site, not about the desktop shell. Source: <https://learn.chatgpt.com/docs/annotations-extensibility.md>
- Skill UI metadata example: `brand_color: "#3B82F6"` in an `agents/openai.yaml` sample. That is optional skill metadata, not shell chrome. Source: <https://learn.chatgpt.com/docs/build-skills.md>
- Canvas snippets in the annotations guide use sample fill and stroke colors. Those are example drawing code.

## Adjacent surfaces

These are first-party, and they still do not measure the desktop shell.

### CLI terminal UI

- `/theme` previews a syntax-highlighting theme and saves it to `tui.theme`. Custom `.tmTheme` files go in `$CODEX_HOME/themes`. Source: <https://learn.chatgpt.com/docs/cli-customization.md>
- `tui.theme` is "Syntax-highlighting theme override (kebab-case theme name)." The reference does not document a default. Source: <https://learn.chatgpt.com/docs/config-file/config-reference.md>
- The sample config comments out `# theme = "catppuccin-mocha"`. That is a commented example, not a documented default. Source: <https://learn.chatgpt.com/docs/config-file/config-sample.md>

A GitHub pull-request title embedded in the changelog mentions bundled TUI themes. That title is not docs prose, it publishes no colors on the docs page, and it is not the desktop shell. It was not followed off the docs site.

### IDE extension

`chat.fontSize` and `chat.editor.fontSize` default to the editor default. They control Codex chat surfaces inside VS Code and compatible editors, including chat content and the composer in that sidebar. They publish no pixel size, and they are not the desktop app. Source: <https://learn.chatgpt.com/docs/developer-settings.md?surface=ide>

### Plugin UI in ChatGPT

`https://developers.openai.com/plugins/concepts/ui-guidelines.md` is indexed as "Guidelines for designing optional plugin UI in ChatGPT" (<https://developers.openai.com/plugins/llms.txt>). It says to use system colors, platform-native system fonts (SF Pro on iOS, a sans-serif font on Android), system grid spacing, and system-specified corner rounds. That page does not publish numeric tokens, and it does not describe the Codex desktop shell. Its component-library and Figma links were not followed.
