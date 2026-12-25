# 配置模板与占位符

本目录只说明必须由复现者提供哪些本地配置，不包含任何真实值。

| 配置 | 用途 | 示例占位 |
|---|---|---|
| 桥 `BASE` | 手机访问电脑的局域网基地址 | `http://YOUR_LAN_HOST:5000` |
| 桥 `BRIDGE_TOKEN` 与 `LocalBillingController.BridgeToken` | 区分本地实验请求的共享随机令牌 | `CHANGE_ME_LOCAL_BRIDGE_TOKEN_32_BYTES` |
| 桥 `ACCOUNT_UID` | 专用本地测试账号 UID | 仅测试环境的整数 |
| 服务端 `PublicAddress` / 绑定地址 | 本地客户端连接的主机 | 你自己的电脑 LAN 地址；不要用回环地址给手机 |
| `EXCELDB_KEY` | `excelpeek` / 活动轮换读写自己解出的本地数据表 | 仅运行时环境变量，不写文件/仓库 |
| `EXCELDB_PATH` | 这份本地表副本的路径 | 你的工作目录 |
| `StateDir` / `ServerDir` / `SchaleBinDir` | 工具运行目录 | 你的工作目录 |

建议单独生成随机令牌，例如用你的密码管理器或安全的本地随机源；不要将真实令牌、私钥、数据库、APK、服务器原始日志纳入 Git。如果在聊天/日志/截图暴露过令牌，立即换新本地值；公开仓库只保留占位符。
