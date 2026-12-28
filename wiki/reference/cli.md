# 命令行入口
> cli|janus acp|--version|compact-rollout

janus --version 显示版本和构建信息，janus host 运行本地 Gateway，janus acp 提供编辑器协议。

## 编辑器

用标准输入输出连接 janus acp。诊断输出与协议消息分离，不能在标准输出插入普通说明。新对话和恢复对话都使用编辑器的 sessionId。

## 导出

compact-rollout 接受源日志与新的目标路径。使用已停止写入的副本，检查导出是否成功和历史是否完整。保留原件，不把导出文件当作第二个权威写入源。
