# 用 MAF 执行，用 F# 持有纯状态，不 fork Codex

执行面已经是 Microsoft Agent Framework（`IChatClient.AsHarnessAgent` → `HarnessAgent`）+ `IChatClient`，不是将要接入；`JANUS_FAKE=1` 仍走 ScriptedTurnEngine。不把 `openai/codex` 的 Rust harness 搬进仓库。C# 负责 IO、进程、MAF、ACP 线协议；F# 负责 AHP 类型与纯 reducer，以及 FuncUI + Elmish。Elmish Model 只能是 AHP 快照加一点点 view 状态，不能再建模第二份 transcript。

Codex 源码只作参考，放在仓库外的 `C:\Code\Skymly\ref\openai-codex`（fork：`Skymly/openai-codex`）。也不复用 AgentDesk 的 BFF + MAUI Blazor 架构——那是远程代理已有 agent，Janus 是本地优先 Host。
