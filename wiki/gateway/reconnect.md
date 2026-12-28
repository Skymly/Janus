# 断线重连与重新订阅
> AHP_ACTION_QUEUE_OVERFLOW|AHP_INSTANCE_MISMATCH|AHP_OUTCOME_UNKNOWN|connection lost|连接断开

AHP_ACTION_QUEUE_OVERFLOW 表示订阅消费落后，需要获取新的完整快照。

## 实例变化

AHP_INSTANCE_MISMATCH 表示实例身份不同。新实例的动作序号重新起算，不能把新消息当成旧重复项。重新认证后以新快照为准。

## 结果不明

AHP_OUTCOME_UNKNOWN 不能证明请求失败。先核对队列、已启动轮次、文件和外部系统的实际状态，再决定是否手动补做。不要自动重放写入或命令。
