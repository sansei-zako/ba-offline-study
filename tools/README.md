# 辅助工具

## excelpeek

自己写的只读调试小工具，用于查看本地学习服务端依赖的扁平表/原生日志。**不含任何游戏表数据或密钥。**

- 先设置 `EXCELDB_KEY`（仅本地环境变量）和 `EXCELDB_PATH`（自己的本地解出表路径）。
- .csproj 引用你已构建好的 Schale 输出目录：`dotnet run --project tools/excelpeek -c Release -p:SchaleBinDir=<你的上游/Release/net10.0>`。
- 例：`--characters 10001`、`--item 90000107`、`--monthly`、`--product`、`--monthly-props`、`--event-stages 801`。`--apply-event-plan` 会写数据库，先在副本上验证。
- 输出的是调试辅助，不代替游戏内验收；不要公开自己导出的商业表内容。

## ops

- `event_rotation.py --db <本地副本> --plan <无个人信息的计划.json> --weeks 24 --start "YYYY-MM-DD HH:MM:SS"`：普通活动随机轮换，7天活动、2天间隔、第11天商店关闭；在本地表副本上写日期。要设置 `EXCELDB_KEY`，本仓库不携带数据密钥。先在副本上 dry-run/备份，后续上游修复后优先用上游原生活动调度。
- `daily_supply.ps1 -StateDir <本地状态目录> -AccountId <测试账号本地UID> -ApiBase <本地API> -LanPattern <你的网段模式>`：每天最多给一次本地每日补给邮件。原本设计是计划任务每几分钟运行，只有在线且当天未发时发送；不应用于商业/公网运营。
- `start_server_hidden.ps1 -ServerDir <你的部署目录>`：若进程不在，用隐藏窗口运行。仅方便本地开发，需自己审查日志与安全。

工具路径、测试账号、活动日期计划都与具体实验相关；不要带着自己的状态/日志/真实令牌提交到仓库。
