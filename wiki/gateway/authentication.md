# AHP 令牌被拒绝
> AHP_TOKEN_REJECTED|令牌被拒绝|token rejected|authentication failed

AHP_TOKEN_REJECTED 表示初始化认证未通过，不代表模型提供商的认证失败。

## 只读定位

核对客户端和 Gateway 使用同一系统用户、数据目录和端口。只看 ahp-token 是否存在和可读，不打开、粘贴或上传其内容。

## 重新附加

Gateway 重启会轮换令牌。让客户端重新读取并连接，不要复用旧值。若来源不明先停止连接，核对本机运行实例后再试。
