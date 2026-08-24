# AHP 做 Host 缝，ACP 做编辑器缝

Janus 需要多窗口同步，也要进 Zed / JetBrains / VS Code，并宿主外部 coding agent。我们决定：Host 对外是 AHP server（snapshot + 有序 action + 纯 reducer）；ACP 只做 adapter（Janus 同时当 ACP Agent 和 ACP Client）；权限、文件系统、终端的唯一 owner 是 Host。不实现 Codex `app-server-protocol` 当 UI 协议——那是第一方事件流，既对不上 AHP 的多 client 真相，也对不上 ACP 的编辑器互操作。

**Considered Options**

- 复刻 Codex app-server（`thread/start` / `item/*`）当唯一产品协议：第一方体验快，但锁死在非标准 JSON-RPC 上。
- 只做 ACP：能进编辑器，但没有权威状态树，第二个窗口会分叉。
- 只做 AHP：多窗口同步对，但进不了现有 ACP 编辑器生态。

**Consequences**

FuncUI / CLI / 第二窗口都是 AHP client。Runtime 的 `EventMsg` 必须先被 Host reduce 成 AHP action，再分别投影到 ACP `session/update`。第一期锁 ACP v1。
