# 对话、轮次和历史
> Session|Turn|Item|HostState

一条对话可以跨窗口继续，窗口和执行进程都不是对话标识。

## 如何定位

在侧栏按标题与工作区选择对话。一次发送启动一轮，用户消息、工具结果与回答按发生顺序组成这一轮。切换到轨迹可查看审批和命令细节。

## 协议身份

AHP initialize 的 sessionId 标识整个 HostState，threadId 才是对话。编辑器 ACP 的 sessionId 则直接指向对话。不要把订阅资源 ID 用于加载对话。
