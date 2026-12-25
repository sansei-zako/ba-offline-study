using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Schale.FlatData;
using Schale.MX.GameLogic.Parcel;
using Serilog;

namespace Schale_Server.Services;

// Local-only bookkeeping for the single-player server. No real payment provider is
// contacted and no money is moved. Prices come from the client's ProductExcel and
// are converted from minor units (e.g. 9900 -> 99.00 local accounting units).
public static class LocalPurchaseLedger
{
    private static readonly object Gate = new();
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };
    private static LocalWalletState? _state;

    public sealed class LocalPurchaseEntry
    {
        public string LedgerId { get; set; } = "";
        public DateTimeOffset Timestamp { get; set; }
        public long AccountServerId { get; set; }
        public string Channel { get; set; } = "";
        public string AuthorizationId { get; set; } = "";
        public long ShopCashId { get; set; }
        public long ProductExcelId { get; set; }
        public string ProductId { get; set; } = "";
        public string IconPath { get; set; } = "";
        public long ListedPriceMinorUnits { get; set; }
        public decimal Amount { get; set; }
        public string Currency { get; set; } = "LOCAL";
        public decimal CumulativeSpent { get; set; }
        public decimal BalanceAfter { get; set; }
        public string Fulfillment { get; set; } = "delivered";
        public List<string> Parcels { get; set; } = [];
        public bool RealPaymentUsed { get; set; } = false;
    }

    // A bridge authorization is only a hold. The balance is charged and the entry is
    // created in CompleteAuthorized, after the real in-game delivery has been prepared.
    public sealed class LocalAuthorization
    {
        public string OrderId { get; set; } = "";
        public string Token { get; set; } = "";
        public long AccountServerId { get; set; }
        public string ProductId { get; set; } = "";
        public long ListedPriceMinorUnits { get; set; }
        public decimal Amount { get; set; }
        public string Currency { get; set; } = "LOCAL";
        public DateTimeOffset CreatedAt { get; set; }
        public DateTimeOffset ExpiresAt { get; set; }
        public string Status { get; set; } = "authorized";
        public long? ShopCashId { get; set; }
        public string? Channel { get; set; }
        public DateTimeOffset? BoundAt { get; set; }
    }

    public sealed class LocalWalletState
    {
        public decimal OpeningBalance { get; set; }
        public decimal TotalSpent { get; set; }
        public decimal Balance { get; set; }
        public string Currency { get; set; } = "LOCAL";
        public int TransactionCount { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public List<LocalPurchaseEntry> Entries { get; set; } = [];
        public List<LocalAuthorization> Pending { get; set; } = [];
    }

    public sealed class LocalBillingException : Exception
    {
        public int StatusCode { get; }
        public LocalBillingException(int statusCode, string code) : base(code) => StatusCode = statusCode;
    }

    private static string DataDirectory
    {
        get
        {
            var configured = Environment.GetEnvironmentVariable("BAPS_LOCAL_WALLET_DIR");
            var root = string.IsNullOrWhiteSpace(configured)
                ? Path.Combine(AppContext.BaseDirectory, "Data", "local-wallet")
                : configured;
            Directory.CreateDirectory(root);
            return root;
        }
    }

    private static string StatePath => Path.Combine(DataDirectory, "ledger.json");
    private static string LogPath => Path.Combine(DataDirectory, "purchases.jsonl");

    private static LocalWalletState LoadLocked()
    {
        if (_state != null)
        {
            _state.Pending ??= [];
            _state.Entries ??= [];
            return _state;
        }
        if (File.Exists(StatePath))
        {
            _state = JsonSerializer.Deserialize<LocalWalletState>(File.ReadAllText(StatePath), JsonOptions);
            if (_state != null)
            {
                _state.Pending ??= [];
                _state.Entries ??= [];
                return _state;
            }
        }
        var opening = 50000.00m;
        var configuredOpening = Environment.GetEnvironmentVariable("BAPS_LOCAL_WALLET_OPENING");
        if (!string.IsNullOrWhiteSpace(configuredOpening) &&
            decimal.TryParse(configuredOpening, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed))
            opening = parsed;
        _state = new LocalWalletState
        {
            OpeningBalance = opening,
            Balance = opening,
            TotalSpent = 0m,
            Currency = "LOCAL",
            UpdatedAt = DateTimeOffset.Now
        };
        return _state;
    }

    private static void PersistLocked(LocalWalletState state)
    {
        state.UpdatedAt = DateTimeOffset.Now;
        var tmp = StatePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(state, JsonOptions));
        File.Move(tmp, StatePath, true);
    }

    private static LocalAuthorization Copy(LocalAuthorization a) => new()
    {
        OrderId = a.OrderId, Token = a.Token, AccountServerId = a.AccountServerId,
        ProductId = a.ProductId, ListedPriceMinorUnits = a.ListedPriceMinorUnits,
        Amount = a.Amount, Currency = a.Currency, CreatedAt = a.CreatedAt,
        ExpiresAt = a.ExpiresAt, Status = a.Status, ShopCashId = a.ShopCashId,
        Channel = a.Channel, BoundAt = a.BoundAt
    };

    private static void ExpireLocked(LocalWalletState state, DateTimeOffset now)
    {
        // "redeeming" is deliberately never expired automatically: a crash in that
        // tiny window must not silently make the same hold spendable a second time.
        var changed = state.Pending.RemoveAll(a => a.Status == "authorized" && a.ExpiresAt <= now) > 0;
        if (changed)
            PersistLocked(state);
    }

    private static decimal ReservedLocked(LocalWalletState state) =>
        state.Pending.Where(a => a.Status == "authorized" || a.Status == "redeeming").Sum(a => a.Amount);

    public static LocalWalletState Snapshot()
    {
        lock (Gate)
            return LoadLocked();
    }

    public static decimal OpeningBalanceOrDefault()
    {
        lock (Gate)
            return LoadLocked().OpeningBalance;
    }

    // Called by the local bridge when the player taps a real-money catalogue entry.
    // It creates a persisted, short-lived hold. Nothing is charged or delivered yet.
    public static LocalAuthorization Authorize(long accountServerId, string productId, long listedPriceMinorUnits)
    {
        if (accountServerId <= 0 || string.IsNullOrWhiteSpace(productId) || listedPriceMinorUnits <= 0)
            throw new LocalBillingException(400, "invalid_billing_product");
        lock (Gate)
        {
            var state = LoadLocked();
            var now = DateTimeOffset.Now;
            ExpireLocked(state, now);
            var amount = listedPriceMinorUnits / 100.00m;
            if (string.Equals(state.Currency, "LOCAL", StringComparison.OrdinalIgnoreCase) == false)
                throw new LocalBillingException(409, "local_currency_mismatch");
            if (state.Balance - ReservedLocked(state) < amount)
                throw new LocalBillingException(409, "insufficient_local_balance");
            var auth = new LocalAuthorization
            {
                OrderId = $"LOCAL-{now:yyyyMMddHHmmssfff}-{RandomNumberGenerator.GetHexString(6)}",
                Token = "local." + RandomNumberGenerator.GetHexString(40),
                AccountServerId = accountServerId,
                ProductId = productId,
                ListedPriceMinorUnits = listedPriceMinorUnits,
                Amount = amount,
                Currency = "LOCAL",
                CreatedAt = now,
                ExpiresAt = now.AddMinutes(10),
                Status = "authorized"
            };
            state.Pending.Add(auth);
            try { PersistLocked(state); }
            catch { state.Pending.Remove(auth); throw; }
            return Copy(auth);
        }
    }

    // An authorized hold must be bound to the concrete ShopCash row and product SKU
    // by the game protocol that is about to deliver goods. Only one request can win.
    public static LocalAuthorization? TryReserveRedemption(long accountServerId, string productId, long shopCashId)
    {
        lock (Gate)
        {
            var state = LoadLocked();
            var now = DateTimeOffset.Now;
            ExpireLocked(state, now);
            var auth = state.Pending
                .Where(a => a.Status == "authorized" && a.AccountServerId == accountServerId &&
                            string.Equals(a.ProductId, productId, StringComparison.Ordinal) && a.ExpiresAt > now)
                .OrderBy(a => a.CreatedAt).FirstOrDefault();
            if (auth == null) return null;
            auth.Status = "redeeming";
            auth.ShopCashId = shopCashId;
            auth.BoundAt = now;
            try { PersistLocked(state); }
            catch { auth.Status = "authorized"; auth.ShopCashId = null; auth.BoundAt = null; throw; }
            return Copy(auth);
        }
    }

    public static void ReleaseRedemption(string orderId)
    {
        if (string.IsNullOrWhiteSpace(orderId)) return;
        lock (Gate)
        {
            var state = LoadLocked();
            var auth = state.Pending.FirstOrDefault(a => a.OrderId == orderId && a.Status == "redeeming");
            if (auth == null) return;
            auth.Status = "authorized";
            auth.ShopCashId = null;
            auth.BoundAt = null;
            try { PersistLocked(state); }
            catch (Exception ex) { Log.Error(ex, "[LocalWallet] Failed to release authorization {OrderId}", orderId); }
        }
    }

    public static LocalPurchaseEntry CompleteAuthorized(
        string orderId, string channel, ShopCashExcelT shopCash, ProductExcelT product, IEnumerable<ParcelInfo>? parcels = null)
    {
        lock (Gate)
        {
            var state = LoadLocked();
            var auth = state.Pending.FirstOrDefault(a => a.OrderId == orderId && a.Status == "redeeming")
                ?? throw new LocalBillingException(409, "billing_authorization_not_reserved");
            var rawPrice = product.Price;
            if (rawPrice <= 0 || auth.AccountServerId <= 0 || auth.ListedPriceMinorUnits != rawPrice ||
                !string.Equals(auth.ProductId, product.ProductId, StringComparison.Ordinal) ||
                auth.ShopCashId != shopCash.Id || !string.Equals(auth.Currency, "LOCAL", StringComparison.Ordinal))
                throw new LocalBillingException(409, "billing_authorization_mismatch");
            var amount = rawPrice / 100.00m;
            if (amount != auth.Amount || state.TotalSpent < 0m)
                throw new LocalBillingException(409, "billing_authorization_amount_mismatch");
            var now = DateTimeOffset.Now;
            var entry = new LocalPurchaseEntry
            {
                LedgerId = $"LP-{now:yyyyMMddHHmmssfff}-{state.Entries.Count + 1:D5}",
                Timestamp = now,
                AccountServerId = auth.AccountServerId,
                AuthorizationId = auth.OrderId,
                Channel = channel,
                ShopCashId = shopCash.Id,
                ProductExcelId = product.Id,
                ProductId = product.ProductId ?? "",
                IconPath = shopCash.IconPath ?? "",
                ListedPriceMinorUnits = rawPrice,
                Amount = amount,
                Currency = "LOCAL",
                Fulfillment = "delivered",
                RealPaymentUsed = false
            };
            if (parcels != null)
            {
                foreach (var p in parcels)
                    entry.Parcels.Add($"{p.Key.Type}:{p.Key.Id}x{p.Amount}");
            }
            state.TotalSpent += amount;
            state.Balance -= amount;
            state.TransactionCount = state.Entries.Count + 1;
            entry.CumulativeSpent = state.TotalSpent;
            entry.BalanceAfter = state.Balance;
            var line = JsonSerializer.Serialize(entry, new JsonSerializerOptions(JsonOptions) { WriteIndented = false }) + Environment.NewLine;
            long logOffset = File.Exists(LogPath) ? new FileInfo(LogPath).Length : 0;
            try
            {
                File.AppendAllText(LogPath, line);
                state.Entries.Add(entry);
                state.Pending.Remove(auth);
                PersistLocked(state);
                return entry;
            }
            catch (Exception ex)
            {
                state.Entries.Remove(entry);
                state.TotalSpent -= amount;
                state.Balance += amount;
                state.TransactionCount = state.Entries.Count;
                try { if (File.Exists(LogPath) && new FileInfo(LogPath).Length > logOffset) using (var fs = new FileStream(LogPath, FileMode.Open, FileAccess.Write, FileShare.Read)) fs.SetLength(logOffset); } catch { }
                Log.Error(ex, "[LocalWallet] Failed to persist authorized purchase {OrderId}", orderId);
                throw new LocalBillingException(500, "local_ledger_persist_failed");
            }
        }
    }

    // Legacy generic recorder retained for free products (amountOverride=0). Paid
    // products must go through Authorize -> TryReserveRedemption -> CompleteAuthorized.
    public static LocalPurchaseEntry Record(
        long accountServerId,
        string channel,
        ShopCashExcelT shopCash,
        ProductExcelT? product,
        IEnumerable<ParcelInfo>? parcels = null,
        decimal? amountOverride = null,
        string? currencyOverride = null)
    {
        lock (Gate)
        {
            var state = LoadLocked();
            var rawPrice = product?.Price ?? 0L;
            var amount = amountOverride ?? (rawPrice / 100.00m);
            var now = DateTimeOffset.Now;
            var entry = new LocalPurchaseEntry
            {
                LedgerId = $"LP-{now:yyyyMMddHHmmssfff}-{state.Entries.Count + 1:D5}",
                Timestamp = now,
                AccountServerId = accountServerId,
                Channel = channel,
                AuthorizationId = "",
                ShopCashId = shopCash.Id,
                ProductExcelId = product?.Id ?? 0,
                ProductId = product?.ProductId ?? "",
                IconPath = shopCash.IconPath ?? "",
                ListedPriceMinorUnits = rawPrice,
                Amount = amount,
                Currency = string.IsNullOrWhiteSpace(currencyOverride) ? "LOCAL" : currencyOverride!,
                Fulfillment = "delivered",
                RealPaymentUsed = false
            };
            if (parcels != null)
            {
                foreach (var p in parcels)
                    entry.Parcels.Add($"{p.Key.Type}:{p.Key.Id}x{p.Amount}");
            }
            state.TotalSpent += amount;
            state.Balance -= amount;
            state.TransactionCount = state.Entries.Count + 1;
            entry.CumulativeSpent = state.TotalSpent;
            entry.BalanceAfter = state.Balance;
            state.Entries.Add(entry);
            try
            {
                File.AppendAllText(LogPath, JsonSerializer.Serialize(entry, new JsonSerializerOptions(JsonOptions) { WriteIndented = false }) + Environment.NewLine);
                PersistLocked(state);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "[LocalWallet] Failed to persist ledger entry {LedgerId}", entry.LedgerId);
                throw;
            }
            return entry;
        }
    }
}
