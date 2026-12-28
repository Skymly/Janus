# 命令行入口
> cli|janus acp|--version|compact-rollout|gateway status|session list|worker logs|doctor

janus --version 显示版本和构建信息，janus host 运行本地 Gateway，janus acp 提供编辑器协议。

## 只读管理

janus gateway status 查询本机 Gateway 是否响应。janus session list 列出对话标识、模式、父子关系、轮次和活动状态，不输出正文。janus worker logs 返回进程最近的受限运行记录，不是原始日志流。

这三个入口只附加已运行的 Gateway，不启动服务或任务。退出码 2 表示无法确认连接；请运行 janus doctor 查看离线检查结果。不要通过分享令牌来排障。

## 编辑器

用标准输入输出连接 janus acp。诊断输出与协议消息分离，不能在标准输出插入普通说明。新对话和恢复对话都使用编辑器的 sessionId。

## 导出

compact-rollout 接受源日志与新的目标路径。使用已停止写入的副本，检查导出是否成功和历史是否完整。保留原件，不把导出文件当作第二个权威写入源。
