using Microsoft.AspNetCore.Mvc;
using BlueArchiveAPI.Services;
using Schale.FlatData;
using Schale_Server.Services;

namespace Schale_Server.Controllers;

// Read-only inspection surface for the local simulated wallet. It never calls a
// payment provider and exists only so the owner can audit the on-disk ledger.
[ApiController]
[Route("api/admin/local-wallet")]
[AdminAuth]
public class LocalWalletController : ControllerBase
{
    private readonly ExcelTableService _excel;

    public LocalWalletController(ExcelTableService excel)
    {
        _excel = excel;
    }

    [HttpGet("ledger")]
    public IActionResult Ledger() => Ok(LocalPurchaseLedger.Snapshot());

    [HttpGet("products")]
    public IActionResult Products([FromQuery] int take = 40)
    {
        var products = _excel.GetTable<ProductExcelT>()
            .GroupBy(p => p.Id).ToDictionary(g => g.Key, g => g.First());
        var rows = _excel.GetTable<ShopCashExcelT>()
            .GroupBy(s => s.Id).Select(g => g.First())
            .Where(s => products.ContainsKey(s.CashProductId))
            .OrderBy(s => s.DisplayOrder).ThenBy(s => s.Id)
            .Take(Math.Clamp(take, 1, 200))
            .Select(s =>
            {
                var p = products[s.CashProductId];
                return new
                {
                    shopCashId = s.Id,
                    productExcelId = p.Id,
                    cashProductId = s.CashProductId,
                    productId = p.ProductId,
                    iconPath = s.IconPath,
                    category = s.CategoryType.ToString(),
                    displayTag = s.DisplayTag.ToString(),
                    saleType = s.ProductSaleType.ToString(),
                    priceMinorUnits = p.Price,
                    price = p.Price / 100.00m,
                    localCurrency = "LOCAL"
                };
            }).ToList();
        return Ok(new { count = rows.Count, products = rows });
    }
}
