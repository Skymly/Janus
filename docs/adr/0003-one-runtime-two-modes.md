# Coding 与 CoWork 是同一 Runtime 上的 Mode

ChatGPT Work 与 Codex 共用一套 agentic 能力，差在体验、工具和策略。Janus 同样只做一套 Runtime：Mode 是策略包，只允许差 workspace 种类、工具目录、审批默认值和指令。不做成两个 Host，也不把 Codex 的 `ModeKind = Plan | Default` 当成 Janus Mode。

以后若加薄 Chat，也是同一个 Runtime 关掉工具，而不是第三条循环。
