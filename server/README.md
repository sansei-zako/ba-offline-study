# 服务端移植参考

本目录不含可以单独运行的完整服务端，也不含原始或修改后的数据库、配置、日志、构建产物。请先克隆/取得上游 [Schale](https://github.com/jhon1466/Schale)，实验基线是 `5d21537` 快照；新版本可能已改协议或模型，应重新适配。

## 如何用 overlays

1. 在自带上游干净工作副本中先构建成功。
2. 按 `overlays/` 相同相对路径逐个对照/合并；**不要覆盖整个工程或上游数据库**，先比对协议模型是否一致。
3. 所有 `CHANGE_ME_LOCAL_BRIDGE_TOKEN_32_BYTES` 都改成自己的高熵随机令牌。发布版故意不能直接运行，也不会携带原实验令牌。
4. 在 `Config` 中设自己的局域网地址、端口、数据/日志目录、本地账本路径；桥只用于测试账号。不要把服务暴露到公网。
5. 生成迁移后的新数据库/确保 EF 模型能创建新表；备份数据库与二进制。停止旧进程再启动新构建，检查日志确实是新 PID。

## overlays 文件作用

| 相对路径 | 作用 |
|---|---|
| `Schale-Server/Controllers/LocalBillingController.cs` | 本地 HTTP 目录/购买/stamp 接口，校验自定义请求头令牌 |
| `Schale-Server/Controllers/LocalWalletController.cs` | 查询本地模拟钱包/账本 |
| `Schale-Server/Controllers/LocalAccountMaintenanceController.cs` | 有访问保护的本地测试账号维护辅助 |
| `Schale-Server/Services/LocalPurchaseLedger.cs` | 本地模拟授权、完成、结余的 JSONL 账本 |
| `Schale-Server/Core/NetworkProtocol/Handlers/BillingHandler.cs` | 购物/月卡/阶段回包与发货的主要改动；`CurrentStep` 必须等于已完成数，不含 awaitClaim |
| `Schale-Server/Services/MonthlyProductService.cs` | 月卡权益表、旧凭证迁移、首日/每日奖励 |
| `Schale-Server/Core/NetworkProtocol/Handlers/MailHandler.cs` | 阶段专属邮件/普通邮箱可见性、领取与半永久分离 |
| `Schale-Server/Core/NetworkProtocol/Handlers/ShopHandler.cs` | 招募/自选等返回更新余额等修复 |
| `Schale-Server/Core/NetworkProtocol/Handlers/CampaignHandler.cs`、`Services/ConcentrateCampaignManager.cs` | 新手教程/合练等进度修复的参考 |
| `Schale-Server/Core/NetworkProtocol/Handlers/AccountHandler.cs`、`Services/AccountService.cs` | 重登同步/账号服务集成（具体函数名见源码） |
| `Schale/Data/...`、`Schale/MX/GameLogic/DBModel/...` | 新表/模型的部分改动 |

## 仍需在上游适配

- 上游其他大文件里的协议字段/DB 模型生成改动没有整份收录，必须按你的上游版本补齐。
- `overlays` 保留实验代码原貌：未完成/可能不正确的限购、阶段连续购买、离线总力战/考试等不能因为文件存在就视作已实现。
- `LocalAccountMaintenanceController` 属高风险维护接口；上线前审查鉴权、绑定地址与限制。不要用它清真实账号。
- 没有上游明确许可证文件时，请勿把整个服务端或其衍生 overlays 重新标成 MIT；见 [THIRD_PARTY_NOTICES.md](../THIRD_PARTY_NOTICES.md)。

## 运行检查

```powershell
dotnet build <your-Schale>/Schale-Server/Schale-Server.csproj -c Release --nologo -v minimal
```

验证顺序：新 PID/端口 → 管理员账本查询 → 手机重新登录 → 本地目录/购买 → 账本与 SQLite → 游戏顶栏/邮箱/背包 → 重启复验。不要把旧进程回包当新版本。
