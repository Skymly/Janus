# Codex browser pane behavior

Date: 2026-11-02
Ticket: https://github.com/Skymly/Janus/issues/682

Question: what does the current Codex in-app browser show for a URL the user typed, versus a page the agent opened? Which of those facts are documented as visible in the pane?

This note records documented pane facts only. It does not define a protocol, and it does not decide the browser-pane contract.

## Sources

Fetched on 2026-11-02. Claims below come from the live page, not from a search snippet.

`https://developers.openai.com/codex/app/browser` and `https://developers.openai.com/codex/app/browser.md` return HTTP 308 to `https://learn.chatgpt.com/docs/browser?surface=app` and `https://learn.chatgpt.com/docs/browser.md?surface=app`. `https://developers.openai.com/codex/app/features` returns HTTP 308 to `https://learn.chatgpt.com/docs/features`. The current browser article is the Learn page.

A search index still shows an older "In-app browser" article at the developers URL, including a claim that the browser does not support authentication, signed-in pages, cookies, or existing tabs. That body is not what the URL serves now. It is not used here. The live page says the opposite about sign-in.

`https://help.openai.com/en/articles/20001277-using-the-built-in-browser-in-the-chatgpt-desktop-app` is a link from the extension page, not a redirect of an allowed page. It was not opened. Sentences that the Learn page itself states are cited from Learn.

Illustration images were not opened. A caption is cited only as a caption.

Official pages say "chat". In this repo that surface is a Thread. Quotations keep the official word.

## Conclusion

The current docs describe one desktop built-in browser, also called the in-app browser and, in managed configuration, the built-in browser pane. Codex is named as one operator of that browser. The docs do not describe a second pane, a different layout, or a visible label that distinguishes a URL the user typed from a page Codex opened.

What is documented as visible is the shared rendered page, the tab that holds it, and a small set of browser controls. Who opened the page, whether the address bar keeps showing the loaded URL, and whether an agent open creates or replaces a tab are not stated. Those stay unknown.

## One browser, not two presentations

The desktop built-in browser "gives you and ChatGPT a shared view of websites and local web apps inside a chat." The stated uses are to preview a page, leave visual feedback, or let ChatGPT interact with a site on the user's behalf.

Source: https://learn.chatgpt.com/docs/browser

The same page says Computer Use lets ChatGPT Work or Codex operate that built-in browser directly. The selected experience can open pages, click, type, inspect rendered state, take screenshots, and verify the result of its work in the page. Browser is included with the desktop app and installs automatically. The user asks Codex to use it, or names `@Browser`.

Source: https://learn.chatgpt.com/docs/browser

The glossary defines "Computer Use in the browser" as the capability that lets ChatGPT operate the built-in browser directly. It does not define a separate agent viewer.

Source: https://learn.chatgpt.com/docs/glossary

Managed configuration uses the name "built-in browser pane": `in_app_browser = false` disables that pane. The same docs treat Browser Use feature flags, the built-in browser pane, and native Computer Use as separate controls. Disabling the pane is an availability switch. It does not describe what the pane paints.

Sources: https://learn.chatgpt.com/docs/enterprise/managed-configuration#disable-codex-feature-surfaces and https://learn.chatgpt.com/docs/enterprise/chatgpt-work-local-security

Command tables mark file search, the file tree, and the review tab as Codex only. The browser shortcuts are not marked Codex only. They apply "when the built-in browser is available" or "when the built-in browser is focused." Whether the Codex surface hides any of the documented browser chrome is not stated.

Source: https://learn.chatgpt.com/docs/reference/commands

## A URL the user typed

Documented ways the user puts a destination into the built-in browser:

- Select **New tab**, then enter a URL. That opens the built-in browser.
- Open a URL from the chat. This sentence is grouped with the user's New tab action and the open-tab shortcut. It is not described as Codex opening a page.
- Press Cmd+T, or Ctrl+T on Windows and Linux, to open a browser tab. The shortcut is documented as opening a tab, not as prompting for a URL.
- Click a URL, or navigate manually, to open a local route, file-backed page, or public page.
- Type in the address bar. A history match can be selected to reopen that page. If no history result matches, a search term searches Google.

Sources: https://learn.chatgpt.com/docs/browser and https://learn.chatgpt.com/docs/reference/commands

What those actions are documented to show:

- A browser tab. Split view shows the chat and the tab side by side. Full view expands the current tab. The same shortcuts can hide the tabs. The user can select **Enter full view** or **Enter split view**.
- The rendered page. The preview steps say to review the rendered state. The shared-view sentence is the documented content of that tab. "Alongside the code diff" is an instruction to look at the review pane as well. The same page sends repository comments to the review pane, not into the browser pane.
- The address bar, as a control the user types into. **Site tools** is documented in that address bar when the page provides tools.
- **New tab**, as a control the user selects.

Sources: https://learn.chatgpt.com/docs/browser and https://learn.chatgpt.com/docs/webmcp

Not stated for a typed URL, so unknown:

- Whether the address bar keeps displaying the loaded URL, the typed string, or neither, after navigation. A focused-browser shortcut copies the browser URL. That shows a URL can be copied. It does not say the URL string is painted in the pane.
- The tab title, favicon, loading indicator, error page, certificate warning, or redirect chrome.
- Whether a Google search from the address bar renders its results in the tab or somewhere else. The documented action is "search Google."
- Whether a file-backed page uses different pane chrome from a normal page. The docs name file-backed pages as something the user can open. They do not describe a distinct viewer.
- Any label that the page was opened by typing.

## A page the agent opened

Documented agent behavior is operation of the same built-in browser, not a second surface:

- Codex can open a page there, click, type, inspect rendered state, take screenshots, and verify the result in the page.
- The example is to open `http://localhost:3000/settings` with the browser.
- After Codex finishes, the user is told to review the page again.
- If the page offers site tools, Codex can use them on the website the user is viewing. The site-tools page says the user and the agent can work with the same live page. **Site tools** in the address bar lists what that page provides. **Recently used** opens **Sources**. The docs do not say Sources is inside the browser pane.

Sources: https://learn.chatgpt.com/docs/browser and https://learn.chatgpt.com/docs/webmcp

The extension page says to use `@Browser` when ChatGPT should control its built-in browser, and that this browser supports sign-in and keeps browsing work inside ChatGPT without the regular browser profile. That repeats the shared browser. It does not add pane chrome.

Source: https://learn.chatgpt.com/docs/chrome-extension

Not stated for an agent-opened page, so unknown:

- Whether the open appears as a new tab, replaces the current tab, or is only a screenshot outside the pane.
- Whether the address bar changes to the agent-opened URL.
- Whether the user sees the agent's clicks, typing, or cursor in the pane. "Shared view" and "same live page" say both parties use one browser. They do not itemize a remote cursor, highlight, or status chip.
- Where screenshots are shown. Taking a screenshot is a documented capability. The pane is not documented as the place those screenshots appear.
- Whether console, network, or DOM output from Developer mode is shown in the pane. Developer mode is Chrome DevTools Protocol access, with an approval before use. The documented illustration is Browser settings, not the pane.

Source for the capability, not for pane chrome: https://learn.chatgpt.com/docs/browser

## What is documented as visible in the pane

These controls and contents are documented on the browser surface. None is documented as appearing only for a typed URL or only for an agent-opened page.

| Documented as visible | Source |
| --- | --- |
| Rendered website or local web app, as a shared view | https://learn.chatgpt.com/docs/browser |
| Current tab; tabs beside the chat in split view; full view of the current tab; tabs can be hidden | https://learn.chatgpt.com/docs/browser and https://learn.chatgpt.com/docs/reference/commands |
| **New tab** | https://learn.chatgpt.com/docs/browser |
| **Enter full view** and **Enter split view** | https://learn.chatgpt.com/docs/browser |
| Address bar. Typing searches this browser's history or, with no match, searches Google. | https://learn.chatgpt.com/docs/browser |
| **Site tools** in the address bar, then **Available site tools**, when the page provides tools | https://learn.chatgpt.com/docs/webmcp |
| Browser toolbar **Annotate**, which enters **Annotation mode** | https://learn.chatgpt.com/docs/browser |
| Click an element, or drag to select an area; write and save a comment | https://learn.chatgpt.com/docs/browser |
| **Adjust** beside the comment text input, for font, text, spacing, and color, with a preview on the page | https://learn.chatgpt.com/docs/browser |
| A browser comment on a local web app preview, as an illustration caption | https://learn.chatgpt.com/docs/browser |
| Annotation style controls, as an illustration caption | https://learn.chatgpt.com/docs/browser |
| A Site tools menu, as an illustration caption | https://learn.chatgpt.com/docs/webmcp |

The commands page also documents, when the built-in browser is focused: back, forward, reload, reload without cache, copy browser URL, and toggle browse or comment mode. Those are shortcuts. Except for comment mode, which the browser page ties to the visible **Annotate** control, the docs do not say these actions have visible buttons.

Source: https://learn.chatgpt.com/docs/reference/commands

On Windows and Linux the browser shortcuts in that table are Ctrl+T to open a browser tab, Ctrl+Shift+B to cycle full view, split view, or hidden tabs, Ctrl+L to focus the address bar when that view is focused, Alt+Left and Alt+Right for back and forward, Ctrl+R and Ctrl+Shift+R to reload, Ctrl+Shift+C to copy the browser URL, and Ctrl+Shift+. to toggle browse or comment mode. macOS uses the Command-key equivalents, with Command+Left and Command+Right for back and forward. Some shortcuts appear only when the corresponding feature or view is available.

Source: https://learn.chatgpt.com/docs/reference/commands

## Unknown as pane chrome

- A visible distinction between a user-typed URL and a page Codex opened.
- The loaded URL as displayed text, tab title, favicon, loading state, error state, certificate state, or redirect state.
- Back, forward, and reload as buttons rather than shortcuts.
- An agent cursor, click highlight, or live action log.
- Screenshots inside the pane.
- Console, network, or DOM panels inside the pane.
- Whether **Sources**, opened from **Recently used**, is part of the browser pane.
- Whether Codex navigation creates a tab, reuses a tab, or never appears in the pane.
- Whether the Codex surface omits chrome that the shared desktop article documents.

## Nearby facts that are not the pane

Settings is a different surface. **Settings > Browser** manages browser data, profile import where available, download location, history, **Agent permissions**, **Developer mode**, and **Enable site tools**. Confirmation before sensitive actions is documented as something ChatGPT asks for. None of that is described as a widget in the pane.

Source: https://learn.chatgpt.com/docs/browser and https://learn.chatgpt.com/docs/webmcp

The desktop in-app browser uses a profile separate from the user's regular browser. It does not automatically share existing tabs or the regular browser session. The user can sign in directly in that profile when a task requires an account. The built-in browser cannot automate file uploads. These are session boundaries, not documented pane labels.

Sources: https://learn.chatgpt.com/docs/browser and https://learn.chatgpt.com/docs/enterprise/chatgpt-work-local-security

The Chrome, Edge, Brave, Opera, and Vivaldi extension, including side chat and tab mentions, is a different browser path. A hosted cloud browser is also separate. Native Computer Use can operate a browser as an approved app; Browser Use site policies do not apply to that path. None of those paths is documented as the built-in browser pane.

Sources: https://learn.chatgpt.com/docs/chrome-extension, https://learn.chatgpt.com/docs/computer-use, and https://learn.chatgpt.com/docs/enterprise/chatgpt-work-local-security

## Conflicts left as conflicts

The browser article says the browser is included and installs automatically, and its user entry points are **New tab**, a URL from the chat, and the open-tab shortcut. It does not mention a toolbar button.

A training walkthrough says to select ChatGPT, choose Work, install the Browser plugin, and open the built-in browser from the toolbar after installing the plugin. It also says the user can open a site ChatGPT is building and leave feedback on the page.

Sources: https://learn.chatgpt.com/docs/browser and https://learn.chatgpt.com/training/walkthroughs/using-your-computer-and-browser

Another walkthrough says to open a site in the in-app Browser and leave a comment on the part to change. Its "earlier app interface" note is attached to the Sites access UI, not to that browser sentence. The video was not used.

Source: https://learn.chatgpt.com/training/walkthroughs/building-a-shareable-site

These pages were not merged into one toolbar procedure. Whether a Codex Thread shows a toolbar button is not settled by the browser article.

## Not established

No cited page says the pane marks one half as user-entered and another half as opened by a Turn. No cited page gives a wire format, event, or snapshot field for either half. That split is not a documented Codex fact.
