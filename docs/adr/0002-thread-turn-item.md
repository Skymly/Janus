# 对话本体是 Thread / Turn / Item

> 命名部分由 [ADR-0009](0009-hoststate-and-session-domain-naming.md) 取代。层级与协议映射不变。

对话不能是扁平消息列表。对内领域模型抄 Codex 的三元组：Thread 是一条对话，Turn 是一次做到停，Item 是可渲染可持久化的碎片（消息、推理、命令、补丁、plan、compaction）。上面再留 Session，装多个 Thread、终端和 changeset，以对接 AHP 的多 client 资源。不抄 Codex 的方法名和「事件流当唯一真相」。

线协议映射保持薄：Thread → AHP `ahp-chat:` / ACP `session/*`；Item → AHP ResponsePart / ACP `session/update`。对内禁止把一条对话叫 Session，也禁止再用 Chat。
