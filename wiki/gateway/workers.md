# 对话执行进程与只读诊断
> Worker | current-worker | TURN_FAILED | GetDiagnostics | 无响应

活动主对话独占执行进程，浏览历史不会启动进程。TURN_FAILED 表示本轮没有正常完成，不代表所有操作都失败。

## 当前状态

WaitingApproval 表示等待用户决策，WaitingChildren 表示正在等待子任务。心跳过期只说明缺少新样本；只有进程退出证据才能确认退出。完成后进程可能短暂保温，复用时重新核对权限。

## 查看证据

GetDiagnostics 只返回受限的当前状态，不能执行命令、授信或修复。Gateway 不可用时运行 janus doctor，查看本机版本、端口、配置与凭据格式。未知不代表未启用。工具结果为 Unknown 时先核对磁盘与外部系统，避免重复副作用。
