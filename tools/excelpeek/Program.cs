using Microsoft.Data.Sqlite;
using SQLitePCL;
using Google.FlatBuffers;
using Schale.FlatData;
using System.Buffers.Binary;
using System.Text.Json;

// Secrets and private data paths are supplied by the local operator only.
var key = Environment.GetEnvironmentVariable("EXCELDB_KEY")
    ?? throw new InvalidOperationException("Set EXCELDB_KEY to the key of your own local table copy.");
var excelDbPath = Environment.GetEnvironmentVariable("EXCELDB_PATH")
    ?? throw new InvalidOperationException("Set EXCELDB_PATH to your own extracted ExcelDB.db.");
Batteries_V2.Init();
using var cn = new SqliteConnection($"Data Source={excelDbPath};Mode=ReadOnly");
cn.Open();
using (var k = cn.CreateCommand()) { k.CommandText = $"PRAGMA key = \"x'{key}'\";"; k.ExecuteNonQuery(); }
if (args.Length == 3 && args[0] == "--apply-event-plan")
{
    using var planDoc = JsonDocument.Parse(File.ReadAllText(args[2]));
    var windows = planDoc.RootElement.GetProperty("weeks").EnumerateArray().ToDictionary(
        w => w.GetProperty("event_id").GetInt64(),
        w => (Open: w.GetProperty("open").GetString()!, Close: w.GetProperty("close").GetString()!, ShopClose: w.GetProperty("shop_close").GetString()!));
    using var ec = new SqliteConnection($"Data Source={args[1]};Mode=ReadWrite");
    ec.Open();
    using (var k = ec.CreateCommand()) { k.CommandText = $"PRAGMA key = \"x'{key}'\";"; k.ExecuteNonQuery(); }
    var rows = new List<(long RowId, long EventId, byte[] Blob)>();
    using (var rq = ec.CreateCommand())
    {
        rq.CommandText = "SELECT rowid, EventContentId, Bytes FROM EventContentSeasonDBSchema ORDER BY rowid";
        using var rr = rq.ExecuteReader();
        while (rr.Read()) rows.Add((rr.GetInt64(0), rr.GetInt64(1), (byte[])rr.GetValue(2)));
    }
    static (byte[] Blob, Dictionary<int, int> At) DateSlots(byte[] blob)
    {
        var b = (byte[])blob.Clone();
        var pos = (int)BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(0, 4));
        var vt = pos - BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(pos, 4));
        var olen = BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(vt + 2, 2));
        var at = new Dictionary<int, int>();
        foreach (var slot in new[] { 16, 17, 19, 20 })
        {
            var off = BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(vt + 4 + 2 * slot, 2));
            if (off == 0 || off + 4 > olen) throw new InvalidDataException($"missing slot {slot}");
            var q = pos + off;
            var tq = q + (int)BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(q, 4));
            var len = (int)BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(tq, 4));
            if (len != 19 || tq + 4 + len > b.Length) throw new InvalidDataException($"slot {slot} len {len}");
            at[slot] = tq + 4;
        }
        return (b, at);
    }
    using var tx = ec.BeginTransaction();
    int changed = 0;
    foreach (var (rowid, eventId, blob) in rows)
    {
        var (b, at) = DateSlots(blob);
        var op = windows.TryGetValue(eventId, out var w) ? w : ("2000-01-01 00:00:00", "2000-01-01 00:00:01", "2000-01-01 00:00:01");
        foreach (var (slot, value) in new[] { (16, op.Item1), (17, op.Item1), (19, op.Item2), (20, op.Item3) })
            System.Text.Encoding.ASCII.GetBytes(value).CopyTo(b, at[slot]);
        if (!b.AsSpan().SequenceEqual(blob))
        {
            using var up = ec.CreateCommand();
            up.Transaction = tx;
            up.CommandText = "UPDATE EventContentSeasonDBSchema SET Bytes=$b WHERE rowid=$id";
            up.Parameters.AddWithValue("$b", b);
            up.Parameters.AddWithValue("$id", rowid);
            up.ExecuteNonQuery();
            changed++;
        }
    }
    tx.Commit();
    int bad = 0;
    using (var vq = ec.CreateCommand())
    {
        vq.CommandText = "SELECT rowid, EventContentId, Bytes FROM EventContentSeasonDBSchema ORDER BY rowid";
        using var vr = vq.ExecuteReader();
        while (vr.Read())
        {
            var (b, at) = DateSlots((byte[])vr.GetValue(2));
            var op = windows.TryGetValue(vr.GetInt64(1), out var w) ? w : ("2000-01-01 00:00:00", "2000-01-01 00:00:01", "2000-01-01 00:00:01");
            foreach (var (slot, value) in new[] { (16, op.Item1), (17, op.Item1), (19, op.Item2), (20, op.Item3) })
                if (System.Text.Encoding.ASCII.GetString(b, at[slot], 19) != value) bad++;
        }
    }
    Console.WriteLine($"event_rows={rows.Count} changed={changed} weeks={windows.Count} bad_fields={bad}");
    return;
}
if (args.Length >= 3 && args[0] == "--langstats")
{
    using var lc = new SqliteConnection($"Data Source={args[1]};Mode=ReadOnly");
    lc.Open();
    using (var k = lc.CreateCommand()) { k.CommandText = $"PRAGMA key = \"x'{key}'\";"; k.ExecuteNonQuery(); }
    using var lq = lc.CreateCommand();
    lq.CommandText = "SELECT Key, Bytes FROM LocalizeDBSchema";
    using var lr = lq.ExecuteReader();
    int total = 0, twCount = 0, cnCount = 0, shown = 0;
    while (lr.Read())
    {
        total++;
        try
        {
            var t = LocalizeExcel.GetRootAsLocalizeExcel(new ByteBuffer((byte[])lr.GetValue(1)));
            if (t.Tw != null) twCount++;
            if (shown++ < 6) Console.WriteLine($"KEY={lr.GetValue(0)} | Tw={t.Tw} | En={t.En}");
        }
        catch (Exception ex) { if (shown++ < 2) Console.WriteLine("ERRROW " + ex.Message); }
    }
    Console.WriteLine($"total={total} tw={twCount} cn={cnCount}");
    return;
}
if (args.Length >= 3 && args[0] == "--localize")
{
    using var lc = new SqliteConnection($"Data Source={args[1]};Mode=ReadOnly");
    lc.Open();
    using (var k = lc.CreateCommand()) { k.CommandText = $"PRAGMA key = \"x'{key}'\";"; k.ExecuteNonQuery(); }
    using var lq = lc.CreateCommand();
    lq.CommandText = "SELECT Key, Bytes FROM LocalizeDBSchema";
    using var lr = lq.ExecuteReader();
    int shown = 0, total = 0;
    while (lr.Read())
    {
        total++;
        var text = LocalizeExcel.GetRootAsLocalizeExcel(new ByteBuffer((byte[])lr.GetValue(1)));
        if (args.Length < 4 || text.Tw?.Contains(args[2], StringComparison.Ordinal) == true || text.En?.Contains(args[2], StringComparison.OrdinalIgnoreCase) == true)
        {
            Console.WriteLine($"{lr.GetValue(0)} | Tw={text.Tw} | En={text.En}");
            if (++shown >= 25) break;
        }
    }
    Console.Error.WriteLine($"rows={total} shown={shown}");
    return;
}
if (args.Length == 2 && args[0] == "--item")
{
    using var iq = cn.CreateCommand();
    iq.CommandText = "SELECT Id, Bytes FROM ItemDBSchema WHERE Id IN (6997,6998,23,100000,100001) OR Id = $id";
    iq.Parameters.AddWithValue("$id", long.Parse(args[1]));
    using var ir = iq.ExecuteReader();
    while (ir.Read())
    {
        var bytes = (byte[])ir.GetValue(1);
        var it = ItemExcel.GetRootAsItemExcel(new ByteBuffer(bytes));
        Console.WriteLine($"id={it.Id} group={it.GroupId} category={it.ItemCategory} sprite={it.SpriteName} immediate={it.ImmediateUse} useType={it.UsingResultParcelType} useId={it.UsingResultId} useAmount={it.UsingResultAmount} expiry={it.IsOverrideExpiration} gachaTicket={it.GachaTicket}");
        Console.WriteLine($"  shopCategories={string.Join(",", it.GetShopCategoryArray() ?? [])}");
    }
    return;
}
if (args.Length >= 2 && args[0] == "--characters")
{
    using var cq = cn.CreateCommand();
    cq.CommandText = "SELECT Id, Bytes FROM CharacterDBSchema WHERE Id = $id";
    var idParam = cq.Parameters.Add("$id", SqliteType.Integer);
    foreach (var raw in args.Skip(1))
    {
        idParam.Value = long.Parse(raw);
        using var cr = cq.ExecuteReader();
        while (cr.Read())
        {
            var ch = CharacterExcel.GetRootAsCharacterExcel(new ByteBuffer((byte[])cr.GetValue(1)));
            Console.WriteLine($"{raw}:star={ch.DefaultStarGrade}");
        }
        cr.Close();
    }
    return;
}
if (args.Length == 1 && args[0] == "--monthly-props")
{
    var sampleType = typeof(ProductMonthlyExcelT);
    foreach (var p in sampleType.GetProperties())
        Console.WriteLine($"{p.PropertyType.Name} {p.Name}");
    return;
}
if (args.Length == 1 && args[0] == "--item-props")
{
    foreach (var p in typeof(ItemExcelT).GetProperties().Where(p => p.Name.Contains("Using") || p.Name.Contains("Immediate") || p.Name.Contains("Parcel")))
        Console.WriteLine($"{p.PropertyType.Name} {p.Name}");
    return;
}
if (args.Length == 2 && args[0] == "--event-stages")
{
    var wantedEvent = long.Parse(args[1]);
    using var eq = cn.CreateCommand();
    eq.CommandText = "SELECT Id, Bytes FROM EventContentStageDBSchema ORDER BY Id";
    using var er = eq.ExecuteReader();
    while (er.Read())
    {
        var st = EventContentStageExcel.GetRootAsEventContentStageExcel(new ByteBuffer((byte[])er.GetValue(1)));
        if (st.EventContentId != wantedEvent) continue;
        var info = st.UnPack();
        Console.WriteLine($"id={info.Id} name={info.Name} number={info.StageNumber} prev={info.PrevStageId} diff={info.StageDifficulty} content={info.ContentType} cost={info.StageEnterCostType}:{info.StageEnterCostAmount} map={info.StrategyMap} ground={info.GroundID} reward={info.EventContentStageRewardId} instant={info.InstantClear} fixed={info.FixedEchelonId}");
    }
    return;
}
if (args.Length >= 1 && args[0] is "--monthly" or "--product" or "--shopcash")
{
    bool Filter(long id) => args.Length == 1 || args.Skip(1).Select(long.Parse).Contains(id);
    using var sq = cn.CreateCommand();
    sq.CommandText = args[0] switch
    {
        "--monthly" => "SELECT Id, Bytes FROM ProductMonthlyDBSchema ORDER BY Id",
        "--product" => "SELECT Id, Bytes FROM ProductDBSchema ORDER BY Id",
        _ => "SELECT Id, Bytes FROM ShopCashDBSchema ORDER BY Id",
    };
    using var sr = sq.ExecuteReader();
    while (sr.Read())
    {
        var id = sr.GetInt64(0);
        if (!Filter(id)) continue;
        var bb = new ByteBuffer((byte[])sr.GetValue(1));
        if (args[0] == "--monthly")
        {
            var m = ProductMonthlyExcel.GetRootAsProductMonthlyExcel(bb).UnPack();
            Console.WriteLine($"MONTHLY id={m.Id} productId={m.ProductId} tag={m.ProductTagType} days={m.MonthlyDays} price={m.Price} limit={m.PurchaseCountLimit} check={m.UseMonthlyProductCheck} parcels={string.Join(";", m.ParcelType.Select((t, i) => $"{t}:{m.ParcelId[i]}x{m.ParcelAmount[i]}"))} daily={string.Join(";", m.DailyParcelType.Select((t, i) => $"{t}:{m.DailyParcelId[i]}x{m.DailyParcelAmount[i]}"))} reduce={m.EnterCostReduceGroupId}");
        }
        else if (args[0] == "--product")
        {
            var p = ProductExcel.GetRootAsProductExcel(bb).UnPack();
            Console.WriteLine($"PRODUCT id={p.Id} productId={p.ProductId} price={p.Price} store={p.StoreType} period={p.PurchasePeriodType} limit={p.PurchasePeriodLimit} parcels={string.Join(";", p.ParcelType.Select((t, i) => $"{t}:{p.ParcelId[i]}x{p.ParcelAmount[i]}"))}");
        }
        else
        {
            var s = ShopCashExcel.GetRootAsShopCashExcel(bb).UnPack();
            if (args.Length > 1 || s.Id is 900000 or 90107 or 91742 or 900910000 or 900910001 or 91743 or 900910002)
                Console.WriteLine($"SHOPCASH id={s.Id} cashProductId={s.CashProductId} packageType={s.PackageType} category={s.CategoryType} icon={s.IconPath} sale={s.SalePeriodFrom}..{s.SalePeriodTo}");
        }
    }
    return;
}
using (var q = cn.CreateCommand())
{
    q.CommandText = args.Length > 0 ? args[0] : "SELECT name FROM sqlite_master WHERE type='table' AND name LIKE '%Item%'";
    using var r = q.ExecuteReader();
    for (int i = 0; i < r.FieldCount; i++) Console.Write((i > 0 ? " | " : "") + r.GetName(i));
    Console.WriteLine();
    while (r.Read())
    {
        for (int i = 0; i < r.FieldCount; i++) Console.Write((i > 0 ? " | " : "") + (r.IsDBNull(i) ? "" : r.GetValue(i)));
        Console.WriteLine();
    }
}
