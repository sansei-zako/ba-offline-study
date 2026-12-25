using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Schale.Data;
using Schale.FlatData;
using BlueArchiveAPI.Services;
using Schale_Server.Services;
using Serilog;

namespace Schale_Server.Controllers;

// Private plain-text surface for the patched Android client's embedded local bridge.
// The bridge deliberately does not perform any Google Play / Nexon / Yostar network
// payment call: it only asks this single-player server for a local balance hold.
[ApiController]
[Route("api/local-billing")]
public class LocalBillingController : ControllerBase
{
    private const string BridgeToken = "CHANGE_ME_LOCAL_BRIDGE_TOKEN_32_BYTES";
    private readonly ExcelTableService _excel;
    private readonly IDbContextFactory<SchaleDataContext> _dbFactory;

    public LocalBillingController(ExcelTableService excel, IDbContextFactory<SchaleDataContext> dbFactory)
    {
        _excel = excel;
        _dbFactory = dbFactory;
    }

    private static ContentResult Text(int status, string body) => new()
    {
        StatusCode = status,
        Content = body,
        ContentType = "text/plain; charset=utf-8"
    };

    private bool BridgeHeaderIsValid()
    {
        var provided = Request.Headers["X-Schale-Local-Billing"].ToString();
        if (string.IsNullOrEmpty(provided)) return false;
        var a = Encoding.UTF8.GetBytes(provided);
        var b = Encoding.UTF8.GetBytes(BridgeToken);
        return a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
    }

    [HttpGet("catalog")]
    public IActionResult Catalog()
    {
        if (!BridgeHeaderIsValid())
            return Text(403, "error=invalid_local_bridge\n");
        var products = _excel.GetTable<ProductExcelT>().GroupBy(p => p.Id)
            .ToDictionary(g => g.Key, g => g.First());
        var sb = new StringBuilder();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var cash in _excel.GetTable<ShopCashExcelT>().GroupBy(s => s.Id)
                     .Select(g => g.First()).OrderBy(s => s.DisplayOrder).ThenBy(s => s.Id))
        {
            if (!products.TryGetValue(cash.CashProductId, out var p) || p.Price <= 0 || string.IsNullOrWhiteSpace(p.ProductId))
                continue;
            if (!seen.Add(p.ProductId)) continue;
            sb.Append(p.ProductId).Append('|').Append(p.Price.ToString(CultureInfo.InvariantCulture)).Append('\n');
        }
        return Text(200, sb.ToString());
    }

    // The patched client skips Nexon's remote Stamp status service for the
    // special offline stamp. A delivery may only be reported as finished while
    // a real, unexpired hold created by this local ledger is still open.
    [HttpGet("stamp/status")]
    public IActionResult StampStatus([FromQuery] string? stampId)
    {
        if (!BridgeHeaderIsValid())
            return Text(403, "error=invalid_local_bridge\n");
        if (!string.Equals(stampId, "local-offline-stamp", StringComparison.Ordinal))
            return Text(404, "error=unknown_local_stamp\n");
        var now = DateTimeOffset.Now;
        var hold = LocalPurchaseLedger.Snapshot().Pending
            .Where(a => (a.Status == "authorized" || a.Status == "redeeming") && a.ExpiresAt > now)
            .OrderByDescending(a => a.CreatedAt)
            .FirstOrDefault();
        if (hold == null)
            return Text(409, "status=rejected\nerror=no_open_local_hold\n");
        Log.Information("[LocalBilling] stamp finished for {OrderId} account {Account} SKU {ProductId}; local simulated payment only",
            hold.OrderId, hold.AccountServerId, hold.ProductId);
        var sb = new StringBuilder();
        sb.Append("status=finished\n");
        sb.Append("txStatus=50\n");
        sb.Append("stampId=").Append(stampId).Append('\n');
        sb.Append("orderId=").Append(hold.OrderId).Append('\n');
        return Text(200, sb.ToString());
    }

    [HttpPost("purchase")]
    public async Task<IActionResult> Purchase()
    {
        if (!BridgeHeaderIsValid())
            return Text(403, "error=invalid_local_bridge\n");
        if (!Request.HasFormContentType)
            return Text(400, "error=form_required\n");
        string productId, quantityRaw, uidRaw;
        try
        {
            var form = await Request.ReadFormAsync();
            productId = form["productId"].ToString();
            quantityRaw = form["quantity"].ToString();
            uidRaw = form["accountUid"].ToString();
        }
        catch
        {
            return Text(400, "error=invalid_form\n");
        }
        if (!int.TryParse(quantityRaw, NumberStyles.None, CultureInfo.InvariantCulture, out var quantity) || quantity != 1)
            return Text(400, "error=invalid_quantity\n");
        if (!long.TryParse(uidRaw, NumberStyles.None, CultureInfo.InvariantCulture, out var accountUid) || accountUid <= 0)
            return Text(400, "error=invalid_account\n");
        if (string.IsNullOrWhiteSpace(productId) || productId.Length > 128)
            return Text(400, "error=invalid_product\n");

        await using var db = await _dbFactory.CreateDbContextAsync();
        var accountExists = await db.Accounts.AnyAsync(a => a.ServerId == accountUid);
        if (!accountExists)
            return Text(404, "error=unknown_local_account\n");
        var product = _excel.GetTable<ProductExcelT>().FirstOrDefault(p =>
            string.Equals(p.ProductId, productId, StringComparison.Ordinal) && p.Price > 0);
        if (product == null)
            return Text(404, "error=not_a_paid_catalog_product\n");
        var mapped = _excel.GetTable<ShopCashExcelT>().Any(s => s.CashProductId == product.Id);
        if (!mapped)
            return Text(404, "error=product_not_in_cash_shop\n");
        try
        {
            var auth = LocalPurchaseLedger.Authorize(accountUid, product.ProductId, product.Price);
            var sb = new StringBuilder();
            sb.Append("status=authorized\n");
            sb.Append("orderId=").Append(auth.OrderId).Append('\n');
            sb.Append("token=").Append(auth.Token).Append('\n');
            sb.Append("productId=").Append(auth.ProductId).Append('\n');
            sb.Append("priceMinor=").Append(auth.ListedPriceMinorUnits.ToString(CultureInfo.InvariantCulture)).Append('\n');
            sb.Append("amount=").Append(auth.Amount.ToString("0.00", CultureInfo.InvariantCulture)).Append('\n');
            sb.Append("currency=").Append(auth.Currency).Append('\n');
            sb.Append("expiresAt=").Append(auth.ExpiresAt.ToString("O", CultureInfo.InvariantCulture)).Append('\n');
            Log.Information("[LocalBilling] authorized hold {OrderId} for account {Account} SKU {ProductId} at {Amount} {Currency}; no real payment",
                auth.OrderId, auth.AccountServerId, auth.ProductId, auth.Amount, auth.Currency);
            return Text(200, sb.ToString());
        }
        catch (LocalPurchaseLedger.LocalBillingException ex)
        {
            Log.Warning("[LocalBilling] hold rejected for account {Account} SKU {ProductId}: {Code}", accountUid, product.ProductId, ex.Message);
            return Text(ex.StatusCode, "error=" + ex.Message + "\n");
        }
    }
}
