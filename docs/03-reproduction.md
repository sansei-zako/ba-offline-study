# 从零复现：建议顺序与检查点

> 面向已有逆向/Android/.NET 基础的复现者。**不是一键脚本**：源码中刻意不包含官方二进制，固定地址必须在你自己的同版本样本上核验。先完整读 [架构](02-architecture.md) 和 [未解决问题](05-unresolved.md)。

## 阶段 0：保全与证据基线

1. 用自己拥有/备份的安装包和同签名环境；保留原始外层、内层 APK、SO、数据库副本。记录版本、ABI、SHA-256。不要卸载客户端或清应用数据。
2. 确认手机能访问电脑局域网地址；先用服务端健康/时间同步观察手机确实到了本地端口。检查前台窗口，不要操作聊天应用。
3. 保留一个能用的可回退安装包与服务器二进制/数据库。每次只改一层并留下证据。

**检查点**：不改任何东西时手机能进游戏大厅、已有本地账号与语言正常。

## 阶段 1：拆开客户端两层壳

LSPatch 的外层 APK 里有 `assets/lspatch/origin.apk`。真正的 `AndroidManifest.xml`、`classes*.dex`、`lib/arm64-v8a/libil2cpp.so` 在内层载荷；只反编译外层会看不到实际 Billing 代码。

```powershell
# 路径均为占位，按自己目录替换；所有输出只放本地
python -c "import zipfile; z=zipfile.ZipFile(r'<outer.apk>'); open(r'<origin.apk>','wb').write(z.read('assets/lspatch/origin.apk'))"
apktool d -f -o <origin-decoded> <origin.apk>
```

可用 `jadx-gui` 打开内层；CLI 反编译 Kotlin suspend 时要加 `--show-bad-code`：

```powershell
jadx --show-bad-code -d <jadx-dir> <origin.apk>
```

关注：`com/nexon/platform/ui/store/vendor/google/NUIGoogleStoreVendorManager`、同包 `client/GoogleStoreBillingClientHelper`、`NUIStoreClientImpl`。它们是混淆名，RVA/方法后缀随版本变化，不要未经核验照抄。

**检查点**：能指出 `initialize`、`requestProducts`、`purchaseProduct` 如何相互调用，找出全部会被调用的 Billing 方法。

## 阶段 2：服务端先能工作

1. 获取上游 Schale 源码/可运行程序及兼容的本地客户端环境；在 `server/overlays/` 查看我们改过的文件。上游大文件与你版本不一致时，逐方法移植我们说明的语义，而不是盲目覆盖。
2. 生成一个自己的随机桥接令牌，同时填到 `LocalBillingController` 与本地桥常量；**不要用占位字符串部署到不可信网络**。
3. 配置自己的 `PublicAddress`、端口、数据目录、日志目录与桥接令牌。上线前查访问控制，监听地址不要暴露公网。
4. 构建并部署，**结束旧进程后启动新构建**，验证进程/端口实际是新的。保留可重启的回退备份。

**检查点**：API 能查本地账本，服务端冒烟成功；用本地合成请求测试不会重复扣费/发货。桥接控制器是实验接口，不是官方支付服务器。

## 阶段 3：本地计费桥源码与 DEX

源文件在 `client/bridge-src/.../LocalBillingBridge.java`。发布版已删掉真实令牌与 LAN IP，编译前替换：

- `BASE = http://YOUR_LAN_HOST:5000`：手机可达的电脑地址；
- `BRIDGE_TOKEN`：与你的服务端相同的高熵随机值；
- `ACCOUNT_UID`：你的测试账号本地 UID。

用 Android Build Tools 的 `javac`（目标 Java 8 左右，按原 DEX 兼容性）和 `d8` 生成独立 `classes4.dex`。若原客户端已有 `classes4.dex`，选择空槽或像脚本一样明确替换自己的内层 DEX。不要公开发布编译出的桥 DEX，因为它可能含你的配置。

**检查点**：`dexdump`/jadx 可看到桥类；不要在此时直接安装，尚未重写原 helper。

## 阶段 4：重写 smali helper 并重打包内层

1. 从自己原始未修改的内层 `apktool` 输出复制一份原始 `GoogleStoreBillingClientHelper.smali` 作为 `--original`。
2. 运行：

```powershell
python client/scripts/patch_local_billing_helper.py --original <original-helper.smali> --helper <origin-decoded>/smali_classes2/.../GoogleStoreBillingClientHelper.smali
python client/scripts/add_bridge_dex.py <apktool-built-unsigned.apk> <your-bridge.dex> <with-bridge.apk>
# 或当 APK 已有 classes4.dex：
python client/scripts/update_bridge_dex.py <apk-with-bridge> <new-bridge.dex>
```

3. `patch_local_billing_helper.py` 里的方法签名是针对实验版本的；你的版本不同就重新从反编译/IL2CPP dump 确认。脚本检查所有预期方法都恰好命中，否则失败而不是半改。
4. 用 apktool 构建内层；APK 要保留原始资源、原生库、已配置的代理/装载信息。用 `zipalign` 对齐。
5. 用**自己的密钥** `apksigner sign` 签内层。如果手机当前客户端用别的签名，不能靠换签名保留数据；实验时由你控制同一签名链。

**检查点**：内层签名验证通过；DEX 中 helper 方法只剩桥调用；未动 libil2cpp 之前可以先验证目录/授权/回执链路，看到“付款成功”但 UI 可能暂不刷新。

## 阶段 5：原生实时同步补丁

对匹配版本自己备份的原始 `libil2cpp.so`：

```powershell
python client/native/patch_realtime.py --input <original-libil2cpp.so> --output <patched-libil2cpp.so> --report <local-report.json>
```

脚本固定 `SITE/CAVE/GET_INSTANCE/SYNC/ORIGINAL_WORDS` 与目标协议 `0x714B`。换客户端必须重新用 IDA/Ghidra/IL2CPP dump 找 `MXAccount` 的 `SyncParcelResultDB`、获取实例、调用约定和空代码洞；不要关闭原始字验证。`--report` 的本地路径不回仓库。

**检查点**：报告只改站点和代码洞，分支目标可反汇编；加载补丁库后游戏不崩。首次购买如果服务端入账但顶栏不变，先定位到是否调用了 Sync、参数是否稳定，而不是伪造本地余额。

## 阶段 6：外层 LSPatch 重打包与同签名覆盖

`repack_realtime_outer.py` 只替换外层 base 中的 `assets/lspatch/origin.apk` 与 `lib/arm64-v8a/libil2cpp.so`，流式保留其他项并去掉旧签名：

```powershell
python client/scripts/repack_realtime_outer.py --base <outer-base.apk> --origin <signed-origin.apk> --lib <patched-libil2cpp.so> --output <outer-unsigned.apk>
zipalign -f -p 4 <outer-unsigned.apk> <outer-aligned.apk>
apksigner sign --ks <your-keystore> --out <final.apk> <outer-aligned.apk>
apksigner verify --verbose --print-certs <final.apk>
```

`replace_embedded_origin.py` 是另一个简化脚本（只替换内层）；对已内嵌 libil2cpp 的壳优先用完整 `repack_realtime_outer.py`。**签名密钥只在本地**；上云备份也需谨慎。

**检查点**：签名的证书指纹和手机当前包一致再覆盖安装；应用数据还在。先开标题，确认代理配置/语言/资源没丢。用 adb 截屏时用二进制安全方式保存。

## 阶段 7：真机验收矩阵（不要跳）

1. 离线计费：开商城没有 Play 登录阻断；本地目录显示 `LOCAL`；点击购买前账本余额/累计不变，购买后出现本地账本条目。
2. 实时刷新：服务端账本 + 数据库 + 游戏顶栏三者同时核对；看奖励弹窗与背包/邮箱。不要只看 HTTP 200。
3. 消费/重启：退出重进，余额保持；账本不重复；不调用真实 Play Billing（从离线桥日志和网络路径可见）。
4. 月卡：新购第一笔立即给首日权益；跨天给下一日；不能同一天重复发。旧误发凭证迁移只给一次。
5. 阶段：从已完阶段 n 连续买下一档、领邮箱、确认下一档变可买；验证精确的 `CurrentStep` 语义与邮件历史计数。完成最终验收前维持“未解决”。
6. 重置：只有账号完整备份后才试；必须走命名、开场、抽卡、教程战斗、首次各模块。教程的随机结果应多样，不能每次一样。
7. 失败/回退：保留可覆盖回退的同签名包。不能覆盖时不要卸载当试错；先修好签名链或转用备份机。

## 用到的脚本速查

| 脚本 | 作用 | 是否已脱敏/参数化 |
|---|---|---|
| `patch_local_billing_helper.py` | 从原始 smali 重写 helper 方法体调桥 | 是；`--original --helper` |
| `add_bridge_dex.py` | 给无桥 APK 加 `classes4.dex` | 是，只需参数 |
| `update_bridge_dex.py` | 替换已有桥 DEX，保留其他项 | 是，去默认本地路径 |
| `repack_realtime_outer.py` | 外层同时替换内层 APK 与原生库 | 是，本来即 argparse |
| `replace_embedded_origin.py` | 仅替换外层里的内层 APK | 是，改成三参数 |
| `native/patch_realtime.py` | 原始字节校验的 ARM64 Sync 补丁 | 是，无私人路径 |
| `tools/excelpeek` | 读原始扁平表/字段调试工具 | 是；csproj 支持 `-p:SchaleBinDir=` |
| `tools/ops/event_rotation.py` | 本地多周活动轮换（7天开/2天间隔/第11天商店关） | 是；`EXCELDB_KEY` 环境变量，无密钥 |
| `tools/ops/daily_supply.ps1` | 本地服务端每日补给邮件 | 是；状态目录/账号/API 参数化 |
| `tools/audit_public_release.py` | 发版前隐私/敏感材料扫描 | 是；仅通用规则 |

这些脚本保留实验阶段的形态，不是完整产品 CLI。应用前先阅读源码；不理解的补丁不要打进真实设备。
