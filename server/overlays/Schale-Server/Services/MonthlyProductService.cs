using Microsoft.EntityFrameworkCore;
using Schale.Data;
using Schale.Data.GameModel;
using Schale.FlatData;
using Schale.MX.GameLogic.DBModel;
using Schale.MX.GameLogic.Parcel;
using Schale_Server.Core;
using BlueArchiveAPI.Services;
using Serilog;

namespace Schale_Server.Services;

/// <summary>Local, offline entitlement and reward handling for ProductMonthly packages (monthly/weekly passes).</summary>
public static class MonthlyProductService
{
    public static List<MonthlyProductPurchaseDB> Active(SchaleDataContext db, long accountId, DateTime now)
    {
        var rows = db.MonthlyProductPurchases.Where(x => x.AccountServerId == accountId).OrderBy(x => x.ServerId).ToList();
        return rows.Where(x => !x.RewardEndDate.HasValue || x.RewardEndDate.Value.Date >= now.Date).Select(Copy).ToList();
    }

    public static async Task<List<MonthlyProductPurchaseDB>> ActivatePurchasedAsync(
        SchaleDataContext db, AccountDBServer account, ExcelTableService excel,
        ParcelHandler parcelHandler, ProductExcelT product, DateTime now, ParcelResultDB parcelResult, List<ParcelInfo> applied)
    {
        var monthlyExcels = excel.GetTable<ProductMonthlyExcelT>();
        var ids = MonthlyIds(product, monthlyExcels, excel.GetTable<ItemExcelT>());
        var activated = new List<MonthlyProductPurchaseDB>();
        foreach (var monthlyId in ids)
        {
            if (db.MonthlyProductPurchases.Any(x => x.AccountServerId == account.ServerId && x.ProductId == monthlyId))
                continue;
            var monthly = monthlyExcels.FirstOrDefault(x => x.Id == monthlyId);
            if (monthly == null) continue;
            var entity = new MonthlyProductPurchaseDBServer
            {
                AccountServerId = account.ServerId,
                ProductId = monthlyId,
                PurchaseDate = now,
                LastDailyRewardDate = now.Date,
                RewardEndDate = now.Date.AddDays(Math.Max(1, monthly.MonthlyDays))
            };
            db.MonthlyProductPurchases.Add(entity);
            await db.SaveChangesAsync();
            var initial = BuildParcels(monthly.ParcelType, monthly.ParcelId, monthly.ParcelAmount);
            if (initial.Count > 0)
            {
                await parcelHandler.BuildParcel(db, account, initial, parcelResult);
                applied.AddRange(initial);
            }
            activated.Add(Copy(entity));
        }
        return activated;
    }

    /// <summary>Migrate legacy ImmediateUse monthly vouchers that an older build put in the item bag.</summary>
    public static async Task<int> MigrateLegacyItemsAsync(SchaleDataContext db, AccountDBServer account, ExcelTableService excel,
        ParcelHandler parcelHandler, DateTime now)
    {
        var products = excel.GetTable<ProductMonthlyExcelT>();
        var itemExcels = excel.GetTable<ItemExcelT>();
        var bagMonthly = db.Items.Where(x => x.AccountServerId == account.ServerId && x.StackCount > 0).ToList()
            .Select(item => new { Item = item, Excel = itemExcels.FirstOrDefault(x => x.Id == item.UniqueId) })
            .Where(x => x.Excel != null && x.Excel.ImmediateUse && x.Excel.UsingResultParcelType == ParcelType.ProductMonthly
                        && products.Any(m => m.Id == x.Excel.UsingResultId))
            .ToList();
        if (bagMonthly.Count == 0) return 0;
        var migrated = 0;
        foreach (var entry in bagMonthly)
        {
            var monthly = products.First(x => x.Id == entry.Excel!.UsingResultId);
            var count = Math.Max(1, entry.Item.StackCount);
            for (var i = 0; i < count; i++)
            {
                if (db.MonthlyProductPurchases.Any(x => x.AccountServerId == account.ServerId && x.ProductId == monthly.Id)) break;
                var entity = new MonthlyProductPurchaseDBServer
                {
                    AccountServerId = account.ServerId,
                    ProductId = monthly.Id,
                    PurchaseDate = now,
                    LastDailyRewardDate = now.Date,
                    RewardEndDate = now.Date.AddDays(Math.Max(1, monthly.MonthlyDays))
                };
                db.MonthlyProductPurchases.Add(entity);
                db.Items.Remove(entry.Item);
                await db.SaveChangesAsync();
                var initial = BuildParcels(monthly.ParcelType, monthly.ParcelId, monthly.ParcelAmount);
                var result = new ParcelResultDB();
                if (initial.Count > 0) await parcelHandler.BuildParcel(db, account, initial, result);
                migrated++;
                Log.Information("[MonthlyLocal] migrated legacy voucher Item:{Item} to active product {Product}; initial parcels {Parcels}", entry.Item.UniqueId, monthly.Id, string.Join(",", initial.Select(p => $"{p.Key.Type}:{p.Key.Id}x{p.Amount}")));
            }
        }
        return migrated;
    }

    /// <summary>Grants one daily parcel set for each elapsed calendar day. Called on login/auth paths.</summary>
    public static async Task<List<ParcelInfo>> GrantDailyAsync(SchaleDataContext db, AccountDBServer account, ExcelTableService excel,
        ParcelHandler parcelHandler, DateTime now)
    {
        var products = excel.GetTable<ProductMonthlyExcelT>();
        var granted = new List<ParcelInfo>();
        var rows = db.MonthlyProductPurchases.Where(x => x.AccountServerId == account.ServerId).ToList();
        foreach (var row in rows)
        {
            var monthly = products.FirstOrDefault(x => x.Id == row.ProductId);
            if (monthly == null || !row.RewardEndDate.HasValue) continue;
            var end = row.RewardEndDate.Value.Date;
            var last = (row.LastDailyRewardDate ?? row.PurchaseDate.AddDays(-1)).Date;
            var cursor = last.AddDays(1);
            var changed = false;
            var daily = BuildParcels(monthly.DailyParcelType, monthly.DailyParcelId, monthly.DailyParcelAmount);
            while (cursor <= now.Date && cursor <= end && daily.Count > 0)
            {
                var result = new ParcelResultDB();
                await parcelHandler.BuildParcel(db, account, daily, result);
                granted.AddRange(daily);
                row.LastDailyRewardDate = cursor;
                cursor = cursor.AddDays(1);
                changed = true;
            }
            if (changed)
            {
                Log.Information("[MonthlyLocal] daily reward granted through {Date} for product {Product}", row.LastDailyRewardDate, row.ProductId);
                await db.SaveChangesAsync();
            }
        }
        return granted;
    }

    private static List<long> MonthlyIds(ProductExcelT product, IEnumerable<ProductMonthlyExcelT> monthly, IEnumerable<ItemExcelT> items)
    {
        var ids = new List<long>();
        var types = product.ParcelType ?? new List<ParcelType>();
        var parcels = product.ParcelId ?? new List<long>();
        for (var i = 0; i < types.Count && i < parcels.Count; i++)
        {
            if (monthly.Any(x => x.Id == parcels[i])) ids.Add(parcels[i]);
            if (types[i] == ParcelType.Item)
            {
                var item = items.FirstOrDefault(x => x.Id == parcels[i]);
                if (item != null && item.ImmediateUse && item.UsingResultParcelType == ParcelType.ProductMonthly && monthly.Any(x => x.Id == item.UsingResultId))
                    ids.Add(item.UsingResultId);
            }
        }
        return ids.Distinct().ToList();
    }

    private static List<ParcelInfo> BuildParcels(List<ParcelType>? types, List<long>? ids, List<long>? amounts)
    {
        var result = new List<ParcelInfo>();
        if (types == null || ids == null || amounts == null) return result;
        for (var i = 0; i < types.Count && i < ids.Count && i < amounts.Count; i++)
            result.Add(new ParcelInfo { Key = new ParcelKeyPair { Type = types[i], Id = ids[i] }, Amount = amounts[i] });
        return result;
    }

    private static MonthlyProductPurchaseDB Copy(MonthlyProductPurchaseDBServer x) => new()
    {
        ProductId = x.ProductId, PurchaseDate = x.PurchaseDate,
        LastDailyRewardDate = x.LastDailyRewardDate, RewardEndDate = x.RewardEndDate
    };
}
