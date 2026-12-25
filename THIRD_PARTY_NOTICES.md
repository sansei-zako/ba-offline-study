# 第三方来源与许可边界

本仓库只对**为本研究原创的文档、参数化脚本和桥接源码**适用根目录 MIT 许可。下列第三方项目、商标和游戏文件不属于 MIT 授权范围，也未随仓库分发。

| 名称 | 用途 | 来源 / 说明 |
|---|---|---|
| Schale | 本地学习服务端基座 | 上游公开仓库 <https://github.com/jhon1466/Schale>；实验基线目录标记 `Schale-2026.12.23-5d21537`，上游 README 自述为教育/保存目的的私人服务器并支持 Android。我们拿到的源码快照根部没有 `LICENSE`/`COPYING`/`NOTICE`，README 中自述的定位不等同于正式许可；第三方使用前应核对上游最新许可与授权。`server/overlays/` 是相对该快照的修改参考，版权归上游及其贡献者，本仓库不将其重新许可为 MIT，也不声称对上游有所有权。 |
| Blue Archive / 蔚蓝档案 | 被研究的客户端与协议 | NEXON / Nexon Games / Yostar 等权利人所有。没有提供官方二进制、数据表或资源。 |
| LSPatch / AnimeGamesProxy | 实验中的本地修补装载工具 | 各自作者所有；本仓库只描述在隔离测试设备上观察到的事实，不包含它们的二进制。 |
| jadx、apktool、Android Build Tools、JDK、.NET SDK、Python | 逆向/编译/运行 | 各自官方发行版与许可；从官方渠道安装，不随包分发。 
| Capstone / Keystone、SQLCipher 的 Python 绑定 | 原生指令汇编与本地加密数据表读取 | 通过 `requirements.txt` 安装二进制轮子；分别遵守其开源许可与导出合规要求。 |
| Microsoft.Data.Sqlite / SQLitePCLRaw / Google.FlatBuffers / Schale 程序集 | `tools/excelpeek` 读取数据库参考 | 不随包分发，用户自行从 .NET 构建输出引用。 |

## 关于游戏客户端代码

`server/overlays/` 中若干 C# 文件源自公开 Schale 仓库的修改版本，用于展示协议处理与本地业务逻辑；它们不包含账号数据或密钥。`client/` **没有**收录反编译出来的完整 smali、APK、libil2cpp 或受版权保护的游戏资源。`LocalBillingBridge.java` 和 `patch_realtime.py` 是独立的原创互操作实现。任何再分发者应自行评估其所在地区的逆向工程、访问绕过、软件许可与出口规定。

## 上游快照到本仓库的映射

上游基座不是完整复制进本仓库；以下文件被手工或半自动改动并在 `server/overlays/` 提供脱敏副本：

- Controllers：`LocalBillingController.cs`、`LocalWalletController.cs`、`LocalAccountMaintenanceController.cs`
- Services：`LocalPurchaseLedger.cs`、`MonthlyProductService.cs`、`AccountService.cs`、`ShopManager.cs`、`ConcentrateCampaignManager.cs`
- Handlers：`BillingHandler.cs`、`MailHandler.cs`、`ShopHandler.cs`、`CampaignHandler.cs`、`AccountHandler.cs`
- Data/model：`MonthlyProductPurchaseDBServer.cs`、`BeforehandGachaHistoryDBServer.cs`、`MailDB.cs`、`AccountDB.cs`、`SchaleDataContext.cs`、`ProductStepupPackageDB.cs`

`NetworkProtocol.cs`、`DBModel.cs` 等大文件含生成/协议壳改动，不适合整文件复制；请在上游生成管线里按需要补入字段定义，或把 `overlays` 当作代码旅行的起点。**overlays 不能单独编译**。
