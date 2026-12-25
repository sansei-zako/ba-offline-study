using AutoMapper;
using Schale.Data.GameModel;
using BlueArchiveAPI.Services;
using Schale.Data;
using Schale.MX.GameLogic.DBModel;
using Schale.MX.GameLogic.Parcel;
using Schale.MX.NetworkProtocol;
using Schale.FlatData;
using Serilog;
using Schale_Server.Core;
using Schale_Server.Services;

namespace Schale_Server.Core.NetworkProtocol.Handlers;

public class BillingHandler : ProtocolHandlerBase
{
    private readonly ISessionKeyService _sessionService;
    private readonly ExcelTableService _excelTableService;
    private readonly ParcelHandler _parcelHandler;
    private readonly BattlePassService _battlePassService;
    private readonly IMapper _mapper;

    // Active step-up campaign from ExcelDB ShopCashStepup/ShopCash.
    // Each entry is one step, in order; each step lists all regional ShopCash ids
    // that fulfil it (only the Android/TW id is normally sold by this client).
    private static readonly long[][] ActiveStepupSteps =
    [
        [900910000],
        [91742, 95742, 98742, 93742, 81742],
        [900910001],
        [91743, 95743, 98743, 93743, 81743],
        [900910002],
        [91744, 95744, 98744, 93744, 81744],
        [900910003],
        [91745, 95745, 98745, 93745, 81745],
        [900910004],
        [91746, 95746, 98746, 93746, 81746],
        [900910005],
        [91747, 95747, 98747, 93747, 81747],
        [900910006],
    ];
    private const long ActiveStepupGroupId = 1;

    /// <summary>Number of consecutive completed tiers in the active stair-step campaign.</summary>
    private static int CompletedStepupCount(SchaleDataContext db, AccountDBServer account)
    {
        var owned = db.ShopPurchaseHistories
            .Where(x => x.AccountServerId == account.ServerId && x.ShopUniqueId < 0 && x.PurchaseCount > 0)
            .Select(x => -x.ShopUniqueId)
            .ToHashSet();
        var completed = 0;
        foreach (var stepIds in ActiveStepupSteps)
        {
            if (!stepIds.Any(id => owned.Contains(id)))
                break;
            completed++;
        }
        return completed;
    }

    /// <summary>
    /// Wire value is the number of completed tiers. The client derives the next
    /// eligible tier from it (0 -> STEP 1, 4 -> STEP 5). Captured client traffic
    /// on 2026-12-25 confirms this: after STEP 5 was recorded the server sent
    /// CurrentStep=5 and the shop displayed STEP 6 as the purchasable tier.
    /// </summary>
    public static List<ProductStepupPackageDB> CurrentStepupPackages(SchaleDataContext db, AccountDBServer account)
    {
        var completed = CompletedStepupCount(db, account);
        return [new ProductStepupPackageDB
        {
            Id = ActiveStepupGroupId,
            CurrentStep = Math.Min(completed, ActiveStepupSteps.Length)
        }];
    }

    private static int StepupStepOf(long shopCashId)
    {
        for (var i = 0; i < ActiveStepupSteps.Length; i++)
            if (ActiveStepupSteps[i].Contains(shopCashId))
                return i + 1;
        return 0;
    }

    private static bool IsNextStepupShopCash(SchaleDataContext db, AccountDBServer account, long shopCashId)
    {
        var step = StepupStepOf(shopCashId);
        return step > 0 && CurrentStepupPackages(db, account)[0].CurrentStep + 1 == step;
    }

    private static ProductStepupPackageDB? StepupStateForShopCash(SchaleDataContext db, AccountDBServer account, long shopCashId)
        => StepupStepOf(shopCashId) > 0 ? CurrentStepupPackages(db, account)[0] : null;

    public BillingHandler(
        IProtocolHandlerRegistry registry,
        ISessionKeyService sessionService,
        ExcelTableService excelTableService,
        ParcelHandler parcelHandler,
        IMapper mapper,
        BattlePassService? battlePassService = null) : base(registry)
    {
        _sessionService = sessionService;
        _excelTableService = excelTableService;
        _parcelHandler = parcelHandler;
        _mapper = mapper;
        _battlePassService = battlePassService ?? new BattlePassService(excelTableService);
    }

    [ProtocolHandler(Protocol.Billing_PurchaseListByNexon)]
    public async Task<BillingPurchaseListByNexonResponse> PurchaseListByNexon(
        SchaleDataContext db,
        BillingPurchaseListByNexonRequest request,
        BillingPurchaseListByNexonResponse response)
    {
        var account = await _sessionService.GetAuthenticatedUser(db, request.SessionKey);

        var counts = CurrentCashPurchases(db, account);
        foreach (var streakCount in DailyRecordAttendanceService.BuildPurchasedCountList(account))
        {
            if (!counts.Any(x => x.ShopCashId == streakCount.ShopCashId))
                counts.Add(streakCount);
        }
        response.CountList = counts;
        response.OrderList = [];
        var now = account.GameSettings.ServerDateTime();
        await MonthlyProductService.MigrateLegacyItemsAsync(db, account, _excelTableService, _parcelHandler, now);
        response.MonthlyProductList = MonthlyProductService.Active(db, account.ServerId, now);
        response.BlockedProductDBs = [];
        response.GachaTicketItemIdList = [];
        response.ProductMonthlyIdInMailList = [];
        // Official's standalone response carries this (as [] when empty) and has no IsTeenage key - that's a request-side field.
        response.DailyRecordIdInMailList = [];
        
        response.BattlePassProductList = _battlePassService.BuildPurchasedProductList(
            db, account.ServerId, account.GameSettings.ServerDateTime(), out var bpModified);
        if (bpModified)
            await db.SaveChangesAsync();
        response.BattlePassIdInMailList = [];

        return response;
    }

    [ProtocolHandler(Protocol.Billing_PurchaseListByYostar)]
    public async Task<BillingPurchaseListByYostarResponse> PurchaseListByYostar(
        SchaleDataContext db,
        BillingPurchaseListByYostarRequest request,
        BillingPurchaseListByYostarResponse response)
    {
        var account = await _sessionService.GetAuthenticatedUser(db, request.SessionKey);

        response.CountList = DailyRecordAttendanceService.BuildPurchasedCountList(account);
        response.OrderList = [];
        response.MonthlyProductList = [];
        response.BlockedProductDBs = [];

        response.BattlePassProductList = _battlePassService.BuildPurchasedProductList(
            db, account.ServerId, account.GameSettings.ServerDateTime(), out var bpModified);
        if (bpModified)
            await db.SaveChangesAsync();

        return response;
    }

    // there is no billing backend to hand the order to, so the ShopCashId doubles as the order id and TransactionEnd grants straight off it
    [ProtocolHandler(Protocol.Billing_TransactionStartByYostar)]
    public async Task<BillingTransactionStartByYostarResponse> TransactionStartByYostar(
        SchaleDataContext db,
        BillingTransactionStartByYostarRequest request,
        BillingTransactionStartByYostarResponse response)
    {
        await _sessionService.GetAuthenticatedUser(db, request.SessionKey);

        response.PurchaseCount = 1;
        response.PurchaseResetDate = DateTime.MinValue;
        response.PurchaseOrderId = request.ShopCashId;
        response.PurchaseServerTag = PurchaseServerTag.Production;

        return response;
    }

    [ProtocolHandler(Protocol.Billing_TransactionEndByYostar)]
    public async Task<BillingTransactionEndByYostarResponse> TransactionEndByYostar(
        SchaleDataContext db,
        BillingTransactionEndByYostarRequest request,
        BillingTransactionEndByYostarResponse response)
    {
        var account = await _sessionService.GetAuthenticatedUser(db, request.SessionKey);

        response.CountList = DailyRecordAttendanceService.BuildPurchasedCountList(account);
        response.MonthlyProductList = [];
        response.BattlePassProductList = [];

        if (request.EndType != BillingTransactionEndType.Success)
            return response;

        var shopCash = _excelTableService.GetTable<ShopCashExcelT>().FirstOrDefault(x => x.Id == request.PurchaseOrderId);
        if (shopCash == null)
            return response;

        var product = _excelTableService.GetTable<ProductExcelT>().FirstOrDefault(x => x.Id == shopCash.CashProductId);
        if (product == null || product.Price <= 0)
        {
            Log.Warning("[LocalBilling] rejected non-paid/unknown Yostar product for account {Account} ShopCash {ShopCash}", account.ServerId, shopCash.Id);
            return response;
        }
        var authorization = LocalPurchaseLedger.TryReserveRedemption(account.ServerId, product.ProductId, shopCash.Id);
        if (authorization == null)
        {
            Log.Warning("[LocalBilling] rejected unauthorized Billing_TransactionEndByYostar for account {Account} SKU {ProductId} ShopCash {ShopCash}; no goods delivered", account.ServerId, product.ProductId, shopCash.Id);
            return response;
        }
        try
        {
            var now = account.GameSettings.ServerDateTime();
            var bpPurchase = await _battlePassService.TryApplyCashShopPurchaseAsync(db, account.ServerId, shopCash, now);
            if (bpPurchase != null)
            {
                var bpParcelResult = new ParcelResultDB();
                if (bpPurchase.BonusParcels.Count > 0)
                    await _parcelHandler.BuildParcel(db, account, bpPurchase.BonusParcels, bpParcelResult);

                await db.SaveChangesAsync();

                response.ParcelResult = bpParcelResult;
                response.BattlePassInfo = BattlePassService.ToInfoDB(bpPurchase.BattlePass);
                response.BattlePassProductList = [bpPurchase.ProductPurchase];
                response.PurchaseCount = 1;
                response.CountList = [new PurchaseCountDB
                {
                    ShopCashId = shopCash.Id,
                    PurchaseCount = 1,
                    ResetDate = DateTime.MinValue,
                    PurchaseDate = now,
                    ManualResetDate = null
                }];
                LocalPurchaseLedger.CompleteAuthorized(authorization.OrderId, "Billing_TransactionEndByYostar/battlepass", shopCash, product, bpPurchase.BonusParcels);
                return response;
            }

            var parcelTypes = product.ParcelType ?? [];
            var parcelIds = product.ParcelId ?? [];
            var parcelAmounts = product.ParcelAmount ?? [];

            var parcels = new List<ParcelInfo>();
            for (int i = 0; i < parcelTypes.Count; i++)
            {
                parcels.Add(new ParcelInfo
                {
                    Key = new ParcelKeyPair { Type = parcelTypes[i], Id = parcelIds[i] },
                    Amount = parcelAmounts[i]
                });
            }

            var parcelResultDB = new ParcelResultDB();
            await _parcelHandler.BuildParcel(db, account, parcels, parcelResultDB);
            // Commit delivery to the game database before debiting the local wallet.
            await db.SaveChangesAsync();

            response.ParcelResult = parcelResultDB;
            response.PurchaseCount = 1;
            response.CountList = [new PurchaseCountDB
            {
                ShopCashId = shopCash.Id,
                PurchaseCount = 1,
                ResetDate = DateTime.MinValue,
                PurchaseDate = now,
                ManualResetDate = null
            }];
            LocalPurchaseLedger.CompleteAuthorized(authorization.OrderId, "Billing_TransactionEndByYostar", shopCash, product, parcels);
            return response;
        }
        catch
        {
            LocalPurchaseLedger.ReleaseRedemption(authorization.OrderId);
            throw;
        }
    }

    [ProtocolHandler(Protocol.Billing_PurchaseFreeProduct)]
    public async Task<BillingPurchaseFreeProductResponse> PurchaseFreeProduct(
        SchaleDataContext db,
        BillingPurchaseFreeProductRequest request,
        BillingPurchaseFreeProductResponse response)
    {
        var account = await _sessionService.GetAuthenticatedUser(db, request.SessionKey);

        var shopCashExcels = _excelTableService.GetTable<ShopCashExcelT>();
        var productExcels = _excelTableService.GetTable<ProductExcelT>();

        var shopCash = shopCashExcels.FirstOrDefault(x => x.Id == request.ShopCashId);
        if (shopCash == null)
        {
            response.PurchaseProduct = new();
            response.ParcelResult = new();
            return response;
        }

        var product = productExcels.FirstOrDefault(x => x.Id == shopCash.CashProductId);
        if (product == null)
        {
            response.PurchaseProduct = new();
            response.ParcelResult = new();
            return response;
        }
        if (product.Price > 0)
        {
            Log.Warning("[LocalBilling] rejected paid SKU {ProductId} on the free-product route for account {Account}", product.ProductId, account.ServerId);
            response.PurchaseProduct = new();
            response.ParcelResult = new();
            return response;
        }
        if (StepupStepOf(request.ShopCashId) > 0 && !IsNextStepupShopCash(db, account, request.ShopCashId))
        {
            Log.Warning("[LocalBilling] rejected out-of-order step-up free SKU {ShopCash} for account {Account}", request.ShopCashId, account.ServerId);
            response.PurchaseProduct = new();
            response.ParcelResult = new();
            return response;
        }

        // Free cash-shop products (the "Free Daily Pack") are limited per day/week/month; the count was never stored,
        // so every server restart offered the pack again. Kept in ShopPurchaseHistories under the negated ShopCashId.
        var now = account.GameSettings.ServerDateTime();
        var periodStart = ShopManager.PeriodStart(ToResetType(product.PurchasePeriodType), now);
        var history = db.ShopPurchaseHistories.FirstOrDefault(x => x.AccountServerId == account.ServerId && x.ShopUniqueId == -request.ShopCashId);
        if (history != null && history.PeriodStart != periodStart)
        {
            history.PeriodStart = periodStart;
            history.PurchaseCount = 0;
        }
        if (product.PurchasePeriodLimit > 0 && history != null && history.PurchaseCount >= product.PurchasePeriodLimit)
        {
            response.PurchaseProduct = ToCountDB(history, product, now);
            response.ParcelResult = new();
            return response;
        }
        if (history == null)
        {
            history = new ShopPurchaseHistoryDBServer { AccountServerId = account.ServerId, ShopUniqueId = -request.ShopCashId, PeriodStart = periodStart };
            db.ShopPurchaseHistories.Add(history);
        }
        history.PurchaseCount++;

        var parcelTypes = product.ParcelType ?? [];
        var parcelIds = product.ParcelId ?? [];
        var parcelAmounts = product.ParcelAmount ?? [];

        var parcels = new List<ParcelInfo>();
        for (int i = 0; i < parcelTypes.Count; i++)
        {
            parcels.Add(new ParcelInfo
            {
                Key = new ParcelKeyPair { Type = parcelTypes[i], Id = parcelIds[i] },
                Amount = parcelAmounts[i]
            });
        }

        var parcelResultDB = new ParcelResultDB();
        var parcelResult = await _parcelHandler.BuildParcel(db, account, parcels, parcelResultDB);

        response.ParcelResult = parcelResultDB;
        await db.SaveChangesAsync();
        response.PurchaseProduct = ToCountDB(history, product, now);
        response.StepupPackageDB = StepupStateForShopCash(db, account, request.ShopCashId);
        LocalPurchaseLedger.Record(account.ServerId, "Billing_PurchaseFreeProduct", shopCash, product, parcels, 0m);

        return response;
    }

    private static PurchaseCountResetType ToResetType(PurchasePeriodType period) => period switch
    {
        PurchasePeriodType.Day => PurchaseCountResetType.Day,
        PurchasePeriodType.Week => PurchaseCountResetType.Week,
        PurchasePeriodType.Month => PurchaseCountResetType.Month,
        _ => PurchaseCountResetType.None,
    };

    // ResetDate is when the count clears (04:00 of the next game day / Monday / 1st); MinValue for never-resetting products.
    private static DateTime NextReset(PurchasePeriodType period, DateTime periodStart) => period switch
    {
        PurchasePeriodType.Day => periodStart.AddDays(1).AddHours(4),
        PurchasePeriodType.Week => periodStart.AddDays(7).AddHours(4),
        PurchasePeriodType.Month => periodStart.AddMonths(1).AddHours(4),
        _ => DateTime.MinValue,
    };

    private static PurchaseCountDB ToCountDB(ShopPurchaseHistoryDBServer history, ProductExcelT product, DateTime now) => new()
    {
        ShopCashId = -history.ShopUniqueId,
        PurchaseCount = (int)history.PurchaseCount,
        ResetDate = NextReset(product.PurchasePeriodType, history.PeriodStart),
        PurchaseDate = now,
        ManualResetDate = null
    };

    private List<PurchaseCountDB> CurrentCashPurchases(SchaleDataContext db, AccountDBServer account)
    {
        var now = account.GameSettings.ServerDateTime();
        var shopCash = _excelTableService.GetTable<ShopCashExcelT>().GroupBy(x => x.Id).ToDictionary(g => g.Key, g => g.First());
        var products = _excelTableService.GetTable<ProductExcelT>().GroupBy(x => x.Id).ToDictionary(g => g.Key, g => g.First());
        var result = new List<PurchaseCountDB>();
        foreach (var h in db.ShopPurchaseHistories.Where(x => x.AccountServerId == account.ServerId && x.ShopUniqueId < 0).ToList())
        {
            if (!shopCash.TryGetValue(-h.ShopUniqueId, out var cash) || !products.TryGetValue(cash.CashProductId, out var product))
                continue;
            if (h.PeriodStart != ShopManager.PeriodStart(ToResetType(product.PurchasePeriodType), now) || h.PurchaseCount <= 0)
                continue;
            result.Add(ToCountDB(h, product, now));
        }
        return result;
    }

    // Paid cash-shop products use the same per-account counter as free products.  The
    // negative ShopUniqueId is an internal storage detail; the wire DTO always carries
    // the positive ShopCashId.  PurchasePeriodType.None (paid one-shot / limited packs)
    // has a MinValue period start and therefore never rolls over.
    private ShopPurchaseHistoryDBServer GetPaidCashPurchaseHistory(
        SchaleDataContext db, AccountDBServer account, ShopCashExcelT shopCash, ProductExcelT product, DateTime now)
    {
        var periodStart = ShopManager.PeriodStart(ToResetType(product.PurchasePeriodType), now);
        var shopUniqueId = -shopCash.Id;
        var history = db.ShopPurchaseHistories.FirstOrDefault(
            x => x.AccountServerId == account.ServerId && x.ShopUniqueId == shopUniqueId);
        if (history == null)
        {
            history = new ShopPurchaseHistoryDBServer
            {
                AccountServerId = account.ServerId,
                ShopUniqueId = shopUniqueId,
                PurchaseCount = 0,
                PeriodStart = periodStart
            };
            db.ShopPurchaseHistories.Add(history);
        }
        else if (history.PeriodStart != periodStart)
        {
            history.PeriodStart = periodStart;
            history.PurchaseCount = 0;
        }

        if (product.PurchasePeriodLimit > 0 && history.PurchaseCount >= product.PurchasePeriodLimit)
        {
            throw new WebAPIException(WebAPIErrorCode.ShopExceedPurchaseCountLimit,
                $"Cash shop {shopCash.Id} ({product.ProductId}): purchase count {history.PurchaseCount} reached limit {product.PurchasePeriodLimit}");
        }
        return history;
    }

    [ProtocolHandler(Protocol.Billing_CheckConditionCashShopGoods)]
    public async Task<BillingCheckConditionCashGoodsResponse> CheckConditionCashShopGoods(
        SchaleDataContext db,
        BillingCheckConditionCashGoodsRequest request,
        BillingCheckConditionCashGoodsResponse response)
    {
        // Always allow
        response.result = true;
        return response;
    }

    [ProtocolHandler(Protocol.Billing_PurchaseCashShopVerifyByNexon)]
    public async Task<BillingPurchaseCashShopVerifyByNexonResponse> PurchaseCashShopVerifyByNexon(
        SchaleDataContext db,
        BillingPurchaseCashShopVerifyByNexonRequest request,
        BillingPurchaseCashShopVerifyByNexonResponse response)
    {
        var account = await _sessionService.GetAuthenticatedUser(db, request.SessionKey);

            // Android's offline stamp restore can issue this protocol with ShopCashId=0 and no StampToken.
            // This is not a purchase. In particular, ParcelResult={} is interpreted by the client as an
            // incomplete delivery and produces "Your product is on the way" on every lobby entry.
        if (request.ShopCashId <= 0)
        {
                // Keep every purchase-result field absent. Empty objects/lists still look like a started
                // delivery to the Android billing flow, despite there being no ShopCashId to fulfill.
                response.ParcelResult = null;
            response.MailDB = null;
                response.CountList = null;
            response.PurchaseCount = 0;
                response.MonthlyProductList = null;
                response.ProductMonthlyIdInMailList = null;
                response.GachaTicketItemIdList = null;
                response.shopId = null;
            response.itemPrice = 0;
                response.currency = null;
                response.stampId = null;
                response.BattlePassIdInMailList = null;
                response.DailyRecordIdInMailList = null;
            return response;
        }
        
        var shopCashExcels = _excelTableService.GetTable<ShopCashExcelT>();
        var productExcels = _excelTableService.GetTable<ProductExcelT>();

        var shopCash = shopCashExcels.FirstOrDefault(x => x.Id == request.ShopCashId);
        if (shopCash == null)
            return response;

        var product = productExcels.FirstOrDefault(x => x.Id == shopCash.CashProductId);
        if (product == null || product.Price <= 0)
        {
            response.ParcelResult = null;
            response.PurchaseCount = 0;
            response.shopId = null;
            Log.Warning("[LocalBilling] rejected non-paid/unknown Nexon product for account {Account} ShopCash {ShopCash}", account.ServerId, shopCash.Id);
            return response;
        }
        // Check the account's persisted purchase counter BEFORE consuming the local
        // authorization hold.  Over-limit requests never reach parcel delivery, the
        // ledger, or the paid-purchase increment below.
        var now = account.GameSettings.ServerDateTime();
        await MonthlyProductService.MigrateLegacyItemsAsync(db, account, _excelTableService, _parcelHandler, now);
        var history = GetPaidCashPurchaseHistory(db, account, shopCash, product, now);
        var authorization = LocalPurchaseLedger.TryReserveRedemption(account.ServerId, product.ProductId, shopCash.Id);
        if (authorization == null)
        {
            response.ParcelResult = null;
            response.PurchaseCount = 0;
            response.shopId = null;
            response.currency = null;
            response.itemPrice = 0;
            response.stampId = null;
            Log.Warning("[LocalBilling] rejected unauthorized Billing_PurchaseCashShopVerifyByNexon for account {Account} SKU {ProductId} ShopCash {ShopCash}; no goods delivered", account.ServerId, product.ProductId, shopCash.Id);
            return response;
        }
        try
        {
            if (StepupStepOf(shopCash.Id) > 0 && !IsNextStepupShopCash(db, account, shopCash.Id))
            {
                LocalPurchaseLedger.ReleaseRedemption(authorization.OrderId);
                response.ParcelResult = null;
                response.PurchaseCount = 0;
                response.shopId = null;
                Log.Warning("[LocalBilling] rejected out-of-order step-up SKU {ShopCash} for account {Account}", shopCash.Id, account.ServerId);
                return response;
            }
            // The counter is committed by the same SaveChangesAsync as the rewards.
            // If delivery fails, the request's change tracker is discarded and the hold
            // is released, so a retry can still be accepted.
            history.PurchaseCount++;
            var bpPurchase = await _battlePassService.TryApplyCashShopPurchaseAsync(db, account.ServerId, shopCash, now);
            if (bpPurchase != null)
            {
                var bpParcelResult = new ParcelResultDB();
                if (bpPurchase.BonusParcels.Count > 0)
                    await _parcelHandler.BuildParcel(db, account, bpPurchase.BonusParcels, bpParcelResult);

                await db.SaveChangesAsync();

                response.ParcelResult = bpParcelResult;
                response.PurchaseCount = 1;
                response.shopId = request.ShopCashId.ToString();
                response.currency = request.CurrencyCode ?? "LOCAL";
                response.itemPrice = request.CurrencyValue;
                response.CountList = CurrentCashPurchases(db, account);
                response.StepupPackageDB = StepupStateForShopCash(db, account, shopCash.Id);
                LocalPurchaseLedger.CompleteAuthorized(authorization.OrderId, "Billing_PurchaseCashShopVerifyByNexon/battlepass", shopCash, product, bpPurchase.BonusParcels);
                return response;
            }

            var parcelTypes = product.ParcelType ?? [];
            var parcelIds = product.ParcelId ?? [];
            var parcelAmounts = product.ParcelAmount ?? [];

            var parcels = new List<ParcelInfo>();
            for (int i = 0; i < parcelTypes.Count; i++)
            {
                parcels.Add(new ParcelInfo
                {
                    Key = new ParcelKeyPair { Type = parcelTypes[i], Id = parcelIds[i] },
                    Amount = parcelAmounts[i]
                });
            }

            var parcelResultDB = new ParcelResultDB();
            var voucherIds = _excelTableService.GetTable<ItemExcelT>()
                .Where(x => x.ImmediateUse && x.UsingResultParcelType == ParcelType.ProductMonthly)
                .Select(x => x.Id).ToHashSet();
            var appliedMonthlyParcels = new List<ParcelInfo>();
            var activatedMonthly = new List<MonthlyProductPurchaseDB>();
            if (parcels.Any(p => p.Key.Type == ParcelType.Item && voucherIds.Contains(p.Key.Id)))
            {
                activatedMonthly = await MonthlyProductService.ActivatePurchasedAsync(
                    db, account, _excelTableService, _parcelHandler, product, now, parcelResultDB, appliedMonthlyParcels);
                parcels.RemoveAll(p => p.Key.Type == ParcelType.Item && voucherIds.Contains(p.Key.Id));
            }

            // Currency is applied directly so the native receipt handler refreshes the top bar
            // immediately. Items, equipment, tickets and other goods follow the official cash-mail
            // path and are attached to an in-game Arona mail for the player to claim.
            var stagePurchase = StepupStepOf(shopCash.Id) > 0;
            // Step-up goods are completed only when their cash mail is claimed; keep every
            // parcel in that mail so the native claim handler advances the stage. Ordinary
            // purchases apply currency immediately and deliver all other goods by mail.
            var directCurrency = stagePurchase ? new List<ParcelInfo>() : parcels.Where(p => p.Key.Type == ParcelType.Currency).ToList();
            var mailParcels = stagePurchase ? parcels.ToList() : parcels.Where(p => p.Key.Type != ParcelType.Currency).ToList();
            if (directCurrency.Count > 0)
                await _parcelHandler.BuildParcel(db, account, directCurrency, parcelResultDB);
            response.ParcelResult = parcelResultDB;
            response.MailDB = null;
            if (mailParcels.Count > 0)
            {
                const string deliveryComment = "本地计费购买到账，请领取附件。";
                var deliveryMail = new MailDBServer
                {
                    AccountServerId = account.ServerId,
                    Type = stagePurchase ? MailType.CashShopBuy : MailType.System,
                    UniqueId = stagePurchase ? shopCash.Id : 0,
                    Sender = "Arona",
                    Comment = deliveryComment,
                    LocalizedComment = Enum.GetValues<Language>().ToDictionary(lang => lang, _ => deliveryComment),
                    SendDate = now,
                    ExpireDate = now.AddDays(30),
                    ParcelInfos = mailParcels,
                    RemainParcelInfos = new List<ParcelInfo>()
                };
                db.Mails.Add(deliveryMail);
                await db.SaveChangesAsync();
                MailNotificationService.MarkNewMail(account.ServerId);
                response.MailDB = _mapper.Map<MailDB>(deliveryMail);
            }
            response.PurchaseCount = 1;
            if (activatedMonthly.Count > 0)
            {
                response.MonthlyProductList = activatedMonthly;
                Log.Information("[MonthlyLocal] activated product(s) {Products} for account {Account}; initial parcels {Parcels}", string.Join(",", activatedMonthly.Select(x => x.ProductId)), account.ServerId, string.Join(",", appliedMonthlyParcels.Select(p => $"{p.Key.Type}:{p.Key.Id}x{p.Amount}")));
            }
            response.shopId = request.ShopCashId.ToString();
            response.currency = request.CurrencyCode ?? "LOCAL";
            response.itemPrice = request.CurrencyValue;
            response.CountList = CurrentCashPurchases(db, account);
            response.StepupPackageDB = StepupStateForShopCash(db, account, shopCash.Id);
            Log.Information("[LocalBilling] delivered local purchase for account {Account}, order {OrderId}, directCurrency={Direct}, mail={Mail}, all={Parcels}, mailId={MailId}, stage={Stage}", account.ServerId, authorization.OrderId, string.Join(",", directCurrency.Select(p => $"{p.Key.Id}x{p.Amount}")), string.Join(",", mailParcels.Select(p => $"{p.Key.Type}:{p.Key.Id}x{p.Amount}")), string.Join(",", parcels.Select(p => $"{p.Key.Type}:{p.Key.Id}x{p.Amount}")), response.MailDB?.ServerId, stagePurchase);
            Log.Information("[LocalBilling] purchase count for account {Account} ShopCash {ShopCash}: {Count}/{Limit}", account.ServerId, shopCash.Id, history.PurchaseCount, product.PurchasePeriodLimit);
            LocalPurchaseLedger.CompleteAuthorized(authorization.OrderId, "Billing_PurchaseCashShopVerifyByNexon", shopCash, product, appliedMonthlyParcels.Concat(parcels).ToList());
            return response;
        }
        catch
        {
            history.PurchaseCount--;
            LocalPurchaseLedger.ReleaseRedemption(authorization.OrderId);
            throw;
        }
    }

    // Nexon validate/finish run over the stamp web endpoints (the client's BillingValidateNexonResponse is that JSON), so this gateway pair is dead in the retail client.
    [ProtocolHandler(Protocol.Billing_ValidateByNexon)]
    public async Task<BillingValidateByNexonResponse> ValidateByNexon(
        SchaleDataContext db,
        BillingValidateByNexonRequest request,
        BillingValidateByNexonResponse response)
    {
        await _sessionService.GetAuthenticatedUser(db, request.SessionKey);
        return response;
    }

    [ProtocolHandler(Protocol.Billing_FinishByNexon)]
    public async Task<BillingFinishByNexonResponse> FinishByNexon(
        SchaleDataContext db,
        BillingFinishByNexonRequest request,
        BillingFinishByNexonResponse response)
    {
        await _sessionService.GetAuthenticatedUser(db, request.SessionKey);
        return response;
    }
}
