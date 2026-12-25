# 环境与目录约定

## 最小工具集

| 环节 | 建议工具 | 说明 |
|---|---|---|
| 手机控制 | adb、手机开发者选项/无线调试 | USB 更稳。测试前检查 `adb devices`、当前前台是游戏还是聊天/桌面。实验设备为 arm64 Android，系统偶有触控兼容问题，不要求同型号。 |
| JDK / smali / DEX | JDK 17+、javac、d8、apktool、zipalign、apksigner | `d8` 来自 Android Build Tools；只使用自己生成/自己的密钥签名。 |
| 反编译 | jadx 1.5.x、apktool、IL2CPP dump 工具 | 对混淆的 Kotlin suspend 代码，jadx CLI 要加 `--show-bad-code`，否则方法体缺失或不可读。 |
| 原生补丁 | Python 3.11+、Capstone、Keystone | `requirements.txt`。只对匹配版本的 `libil2cpp.so` 使用固定字节前置校验。 |
| 服务端 | .NET 10 SDK、SQLite 客户端 | EF Core/SQLite 由上游工程还原 NuGet。 |
| 手机端辅助 | 可选文本编辑器/截图工具 | 不要依赖鼠标键盘 GUI 做核心修改，脚本可审计。 |

公开可安装来源：

- .NET：<https://dotnet.microsoft.com/download/dotnet/10.0>
- jadx：<https://github.com/skylot/jadx/releases>
- apktool：<https://apktool.org/> 或 <https://github.com/iBotPeaches/Apktool>
- Android SDK Build Tools：Android Studio SDK Manager
- Python：<https://www.python.org/downloads/>
- Schale：<https://github.com/jhon1466/Schale>

## 推荐目录（无个人信息）

下面路径都是占位符，比如 `WORK_ROOT` 可以是 `D:\lab`。**不要把脚本绑定到作者机器路径。**

```text
WORK_ROOT/
├─ backups/            只留本地，不进 Git
├─ downloads/          自己取得的客户端/构建工具
├─ keys/              自己的签名密钥，绝不公开
├─ patch-build/
│  ├─ origin-decoded/  内层 origin.apk 的 apktool 输出
│  ├─ bridge-src/      本仓库 client/bridge-src 拷贝
│  ├─ bridge-dex/      d8 产物
│  ├─ native/          本仓库 patch_realtime.py + 自己的原始/打补丁 SO
│  ├─ jadx-store-bad/  jadx --show-bad-code 输出，不公开整份
│  └─ live/            本地验收截图/日志，不进 Git
├─ server/             部署目录，数据库与 Config 不进 Git
├─ source/Schale/      上游源码工作副本
├─ upstream/           上游干净副本，给 overlays 合并/生成 diff
└─ tools/              本仓库 tools 的拷贝
```

## Python 依赖

```powershell
python -m pip install -r requirements.txt
```

如果 Keystone 在你平台的 Python 版本没有 wheel，可换 Python 3.12 独立环境，不要因此关闭 `ORIGINAL_WORDS` 校验。

## 客户端校验原则

- APK、SO、DEX 必须来自你自己手机的同版本备份；每个阶段记录 SHA-256，但哈希不算隐私。
- 第一次任何改动前先离线复制备份；手机上保留可回退包。不要卸载重下，不要清数据作为试错。
- 真实局域网地址通过手机上的代理/修补配置指向电脑，**不能用 localhost/127.0.0.1 代替手机要访问的电脑地址**。
