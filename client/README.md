# 客户端修改说明

这里的文件只是复现资料，不包含可直接安装的 APK/DEX/SO。请先读 [复现步骤](../docs/03-reproduction.md)。

## LocalBillingBridge.java

- 位置固定成原 helper 同包，便于 smali 直接静态调用：`com.nexon.platform.ui.store.vendor.google.client.LocalBillingBridge`。
- 纯 Java，HTTP 请求放到工作线程/Handler 回调，避免在主线程做网络。
- 模拟商品、receipt/orderId、stamp 状态必须与你的本地控制器/服务端实现匹配；**不能连接官方计费服务器或生成真实收据**。
- 发布版本中两个常量是占位：
  - `YOUR_LAN_HOST`：手机能访问到的电脑测试服务地址；
  - `CHANGE_ME_LOCAL_BRIDGE_TOKEN_32_BYTES`：自己生成、与 `LocalBillingController` 一样；
  - `ACCOUNT_UID` 是可换的本地测试账号示例，不是作者的真实账号标识。

编译到自己的 `classes4.dex` 的例子（命令名随系统安装方式变化）：

```powershell
javac -source 8 -target 8 -encoding UTF-8 -d <classes-dir> <patched-java>
d8 --release --min-api 24 --lib <android.jar> --output <dex-dir> <classes-dir>
```

只发布源文件；**不要把你编译出来含有个人地址/令牌的 DEX 上传仓库**。

## scripts/

- `patch_local_billing_helper.py --original <已反编译原始helper.smali> --helper <待改副本>`：只改白名单里的方法体，保留其余类声明/字段。若版本不同则方法匹配失败，这是安全闸。
- `add_bridge_dex.py <unsigned.apk> <bridge.dex> <output.apk>`：增加 `classes4.dex`；若已有该槽就不要用，改用 `update_bridge_dex.py`。
- `update_bridge_dex.py <origin-apk-with-bridge> <new-bridge.dex>`：只替换自己的桥 DEX，流式保留其他项。
- `repack_realtime_outer.py --base --origin --lib --output`：外层 LSPatch 壳替换内层签名 APK + 已打原生补丁的 arm64 库；输出未签名，之后 `zipalign`、`apksigner`。
- `replace_embedded_origin.py <baseline-outer.apk> <signed-origin.apk> <output.apk>`：仅替换内嵌 origin 的轻量脚本，不替换外层 libil2cpp 时用。

脚本不管理签名密钥，也不会替你生成密钥。签名/对齐验证后再装；保留你的原始备份。

## native/

`patch_realtime.py` 是原始字节校验的极小代码洞补丁；输入必须是你自己的匹配版本原始 arm64 `libil2cpp.so`。`--report` 会含输入输出路径与哈希，建议只留本地或把路径脱敏后再公开。不要发布修改后的 SO。

## 已知不完整

客户端稳定性、触摸失响、限购实时计数与新购月卡完整界面验收见 [未解决事项](../docs/05-unresolved.md)。原生/桥日志很多，公开前逐行去标识化，不要整段复制带账号/IP/订单原文的日志。
