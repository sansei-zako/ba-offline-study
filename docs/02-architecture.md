# 架构：一个模拟购买如何走到余额变化

```text
游戏现金商城 UI
  └─ NUIGoogleStoreVendorManager
       └─ GoogleStoreBillingClientHelper (原本走 Google Play Billing)
            │  smali 方法体被改成直接调用本地桥
            ▼
LocalBillingBridge.java (DEX classes4.dex，纯 Java，无 BillingClient 监听器)
  ├─ GET  /api/local-billing/catalog       商品目录：本地 SKU、LOCAL 价格、标题/类型等
  ├─ POST /api/local-billing/stamp/...     本地模拟订单/回执状态
  └─ POST /api/local-billing/purchase      本地模拟购买请求
            ▼
Schale 本地 HTTP 控制器 (LocalBillingController / LocalWalletController)
  ├─ LocalPurchaseLedger   JSONL 账本：项目、模拟金额、时间、累计支出、结余、状态
  ├─ 固定测试账号 UID（桥里 ACCOUNT_UID 与本地测试库一致）
  └─ 本地 CashShop 货架/模拟 SKU → 发送游戏内邮箱或直接入账
            ▼
游戏原协议 Billing_PurchaseCashShopVerifyByNexon / 邮箱 / 背包
  返回 ParcelResultDB + 最新 AccountCurrencyDB 等
            ▼
游戏客户端处理响应
  └─ 原生 libil2cpp.so：原购买回包 handler 末尾被 BL 到代码洞
       └─ MXAccount.SyncParcelResultDB(ParcelResultDB, protocol=0x714B, ...)
            ▼
  IL2CPP 管理的本地货币缓存刷新 → 顶栏余额/奖励弹窗即时变化
```

## 为什么只改 `isReady()` 不够

最初尝试让 `initialize/isReady` 返回成功，但现金商品点击仍失败。原因是链上有多层状态：

1. `mo234initializegIAlus` 返回就绪对象，但购买前 UI 的现金目录来自 `mo237requestProductsgIAlus` → helper `queryProductDetails`；离线时没有 Play 商品详情。
2. 可购买商品必须经过 `NUIGoogleStoreProduct`/`SubscriptionProduct` 包装，并进入 `purchasableProductDetailsCache`。
3. `mo235purchaseProducthUnOzRk` 找不到缓存会直接 vendor not available，找到了才调 `initiatePurchaseFlow`。
4. Play Billing `acknowledgePurchase`、`consume`、`queryPurchases` 仍会被调用；购买成功还要正确的本地 receipt/orderId 和消费确认，否则游戏回滚或报 `invalid_stamp_id(24004)`、`Internal error. Unknown error.(100104)`。
5. 客户端返回购买成功，不代表顶栏实时更新。客户端原生购买 handler 只处理货架/响应，不自动调用货币 Sync；服务端写入 SQLite 与 UI 缓存是两套状态。

所以桥接必须共同替换：`startServiceConnection`、`isReady`、`queryProductDetails`、`initiatePurchaseFlow`、`acknowledgePurchase`、`consume`、`queryPurchases` 两个重载、`destroy` 等（见 `client/scripts/patch_local_billing_helper.py`）。这不是完整 Google Billing 模拟器，只是研究链路需要的最小封闭集合。

## 服务端进程与数据

- 上游 `Schale` 是 ASP.NET Core/.NET 10 + EF Core + SQLite；通常同时起主游戏端口与聊天等端口，配置文件指向自己电脑的局域网地址。
- **部署必须是重启后的新进程**。仅替换输出目录 DLL 而旧进程还占端口，客户端仍在和旧逻辑通信，会产生“代码明明改了却还失败”的假象。
- 数据在本地 SQLite：账号进度、货币、背包、邮件、阶段购买历史等。具体表/字段随上游版本变化，以运行时模型和实际数据库为准。
- 账本为本地 JSONL，另有管理 API 查询；它是审计记录不是真实支付凭证。正常测试的累计支出/结余只描述本地模拟账。

## 原创服务端逻辑摘要

`server/overlays/` 是脱敏参考实现，完整设计以实际源码为准：

- **LocalPurchaseLedger / Controllers**：创建本地模拟购买授权，记录项目、价格、时间、状态；完成/取消有明确状态迁移；控制器仅绑定本地或可信局域网。
- **BillingHandler**：本地计费替代 Play 回执验证；付款成功后构造邮箱/直发 Parcel；返回新余额、商品状态、月卡列表、阶段状态。
- **MonthlyProductService**：把“月卡”当权益而非永久的背包凭证。`MonthlyProductPurchases` 保存账号、商品 ID、购买日、最后发奖日、截止日；购买或迁移时发首次奖励；后续按自然日补发每日奖励至今天/截止日。
- **阶段 Step Up**：配置里交替免费/付费；历史表中对应唯一负 ID 的拥有记录决定已完成档；付费档邮件 Type 15 含附件；每档只能一次；服务器必须返回客户端期望的“下一档/已完成数”。
- **MailHandler**：阶段附件从专属/普通邮箱可见并可领取；领取只清邮件并发一次奖励。
- **ShopManager / ShopHandler / AccountService / CampaignHandler**：新手重置后的招募随机池、教程回合、确认教程关卡、抽卡货币返回修复。它们展示“服务端已响应 200 不等于游戏能继续”的典型问题。

## 原生补丁边界

`client/native/patch_realtime.py` 对某个匹配版本库做极小可控修改：在购买回包 handler 的固定位置验证原始机器码，用 `BL` 跳到空闲代码洞，保存 x29/x30 和被调用者保存寄存器后调用已有 `GetInstance` 与 `Sync` 函数，再按原路径返回。它拒绝写入非空代码洞、拒绝原始字节不匹配的库。

这个补丁的地址/原始码是**版本特定**的；换国际服版本、不同 ABI 或重新混淆的库不能套用。普通 `libil2cpp.so` 或修改后的库不随仓库发布。
