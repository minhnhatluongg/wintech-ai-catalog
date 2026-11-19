using System.Text.Json;
using Catalog.Connectors;
using Catalog.Core;
using Npgsql;
using NpgsqlTypes;

namespace Catalog.Storage;

/// <summary>
/// Cache hóa đơn trong PostgreSQL: aicat.invoice + invoice_line (chuẩn hóa), aicat.fetch_window (cửa sổ đã lấy),
/// aicat.invoice_raw (dữ liệu gốc HĐĐV) — thay thư mục JSON App_Data/hddv_cache.
/// </summary>
public sealed class PgInvoiceCache(PgDatabase db) : IInvoiceCache
{
    public string Name => "postgres";

    public async Task<Dictionary<string, JsonElement>> GetRawAsync(string ownerMst, string source, IReadOnlyCollection<string> keys, CancellationToken ct)
    {
        var res = new Dictionary<string, JsonElement>();
        if (keys.Count == 0) return res;
        await using var c = await db.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand("SELECT inv_key, raw::text FROM aicat.invoice_raw WHERE owner_mst = @m AND source = @s AND inv_key = ANY(@k)", c);
        cmd.Parameters.AddWithValue("m", ownerMst);
        cmd.Parameters.AddWithValue("s", source);
        cmd.Parameters.AddWithValue("k", keys.ToArray());
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            using var doc = JsonDocument.Parse(r.GetString(1));
            res[r.GetString(0)] = doc.RootElement.Clone();
        }
        return res;
    }

    public async Task SaveRawAsync(string ownerMst, string source, string key, JsonElement raw, CancellationToken ct)
    {
        await using var c = await db.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(
            "INSERT INTO aicat.invoice_raw (owner_mst, source, inv_key, raw) VALUES (@m, @s, @k, @r) " +
            "ON CONFLICT (owner_mst, source, inv_key) DO UPDATE SET raw = EXCLUDED.raw, fetched_at = now()", c);
        cmd.Parameters.AddWithValue("m", ownerMst);
        cmd.Parameters.AddWithValue("s", source);
        cmd.Parameters.AddWithValue("k", key);
        cmd.Parameters.Add(new NpgsqlParameter("r", NpgsqlDbType.Jsonb) { Value = raw.GetRawText() });
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<List<InvoiceHeader>?> GetWindowAsync(string ownerMst, string source, DateOnly from, DateOnly to, CancellationToken ct)
    {
        await using var c = await db.OpenAsync(ct);
        await using (var chk = new NpgsqlCommand(
            // fmt >= 2: cửa sổ lưu từ v3 (đủ field thuế). Cửa sổ cũ hơn coi như chưa có → lấy lại 1 lần từ nguồn.
            $"SELECT 1 FROM aicat.fetch_window WHERE owner_mst = @m AND source = @s AND date_from = @f AND date_to = @t AND frozen AND fmt >= {WindowFormat}", c))
        {
            chk.Parameters.AddWithValue("m", ownerMst);
            chk.Parameters.AddWithValue("s", source);
            chk.Parameters.AddWithValue("f", from);
            chk.Parameters.AddWithValue("t", to);
            if (await chk.ExecuteScalarAsync(ct) is null) return null;
        }
        return await ReadAsync(c, ownerMst, source, "inv_date BETWEEN @f AND @t",
                               cmd => { cmd.Parameters.AddWithValue("f", from); cmd.Parameters.AddWithValue("t", to); }, ct);
    }

    public async Task<List<InvoiceHeader>> GetRecentAsync(string ownerMst, string source, DateOnly from, int limit, CancellationToken ct)
    {
        await using var c = await db.OpenAsync(ct);
        return await ReadAsync(c, ownerMst, source, "inv_date >= @f ORDER BY inv_date DESC, inv_key LIMIT @n",
                               cmd => { cmd.Parameters.AddWithValue("f", from); cmd.Parameters.AddWithValue("n", Math.Max(1, limit)); }, ct);
    }

    /// <summary>Mọi HĐ đã lưu của 1 nguồn trong khoảng ngày (kèm dòng hàng) — đầu vào dựng Master Data.</summary>
    public async Task<List<InvoiceHeader>> GetRangeAsync(string ownerMst, string source, DateOnly from, DateOnly to, CancellationToken ct)
    {
        await using var c = await db.OpenAsync(ct);
        return await ReadAsync(c, ownerMst, source, "inv_date BETWEEN @f AND @t ORDER BY inv_date, inv_key",
                               cmd => { cmd.Parameters.AddWithValue("f", from); cmd.Parameters.AddWithValue("t", to); }, ct);
    }

    /// <summary>Định dạng dữ liệu cửa sổ hiện tại (2 = từ v3: có field thuế / thanh toán).</summary>
    const int WindowFormat = 2;

    public async Task MarkFetchedAsync(string ownerMst, string source, DateOnly from, DateOnly to, int invoiceCount, CancellationToken ct)
    {
        await using var c = await db.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(
            $"INSERT INTO aicat.fetch_window (owner_mst, source, date_from, date_to, invoice_count, frozen, fmt) VALUES (@m, @s, @f, @t, @n, false, {WindowFormat}) " +
            "ON CONFLICT (owner_mst, source, date_from, date_to) DO UPDATE SET invoice_count = EXCLUDED.invoice_count, fetched_at = now()", c);
        cmd.Parameters.AddWithValue("m", ownerMst);
        cmd.Parameters.AddWithValue("s", source);
        cmd.Parameters.AddWithValue("f", from);
        cmd.Parameters.AddWithValue("t", to);
        cmd.Parameters.AddWithValue("n", invoiceCount);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <summary>Các đoạn ngày đã tra đủ HĐ của 1 nguồn (từ fetch_window) — độ phủ dữ liệu cho Master Data.</summary>
    public async Task<List<(DateOnly from, DateOnly to)>> GetFetchedRangesAsync(string ownerMst, string source, CancellationToken ct)
    {
        var res = new List<(DateOnly, DateOnly)>();
        await using var c = await db.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand("SELECT date_from, date_to FROM aicat.fetch_window WHERE owner_mst = @m AND source = @s ORDER BY date_from", c);
        cmd.Parameters.AddWithValue("m", ownerMst);
        cmd.Parameters.AddWithValue("s", source);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) res.Add((r.GetFieldValue<DateOnly>(0), r.GetFieldValue<DateOnly>(1)));
        return res;
    }

    /// <summary>Đọc HĐ + dòng hàng từ aicat.invoice / invoice_line theo điều kiện thêm (where).</summary>
    static async Task<List<InvoiceHeader>> ReadAsync(NpgsqlConnection c, string ownerMst, string source, string where, Action<NpgsqlCommand> bind, CancellationToken ct)
    {
        var map = new Dictionary<string, InvoiceHeader>();
        await using (var cmd = new NpgsqlCommand(
            "SELECT inv_key, direction, inv_date, form, serial, number, option, cancelled, replaces_key, partner_mst, partner_name, partner_address, " +
            "partner_individual, subtotal_vnd, total_vnd, source_ref, " +
            "vat_vnd, discount_vnd, payment_method, currency, exchange_rate, tax_authority_code, signed_date, issue_kind, related_key, related_date " +
            "FROM aicat.invoice WHERE owner_mst = @m AND source = @s AND " + where, c))
        {
            cmd.Parameters.AddWithValue("m", ownerMst);
            cmd.Parameters.AddWithValue("s", source);
            bind(cmd);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                var h = new InvoiceHeader
                {
                    Key = r.GetString(0), OwnerMst = ownerMst,
                    Direction = Enum.Parse<Direction>(r.GetString(1)),
                    Date = r.GetFieldValue<DateOnly>(2),
                    Form = r.IsDBNull(3) ? "" : r.GetString(3), Serial = r.IsDBNull(4) ? "" : r.GetString(4), Number = r.IsDBNull(5) ? "" : r.GetString(5),
                    Option = r.GetInt16(6), Cancelled = r.GetBoolean(7), ReplacesKey = r.IsDBNull(8) ? null : r.GetString(8),
                    PartnerMst = r.IsDBNull(9) ? "" : r.GetString(9), PartnerName = r.IsDBNull(10) ? "" : r.GetString(10),
                    PartnerAddress = r.IsDBNull(11) ? "" : r.GetString(11), PartnerIsIndividual = r.GetBoolean(12),
                    SubTotalVnd = r.IsDBNull(13) ? 0 : r.GetDecimal(13), TotalVnd = r.IsDBNull(14) ? 0 : r.GetDecimal(14),
                    SourceRef = r.IsDBNull(15) ? "" : r.GetString(15),
                    VatVnd = r.IsDBNull(16) ? null : r.GetDecimal(16), DiscountVnd = r.IsDBNull(17) ? null : r.GetDecimal(17),
                    PaymentMethod = r.IsDBNull(18) ? "" : r.GetString(18), Currency = r.IsDBNull(19) ? "" : r.GetString(19),
                    ExchangeRate = r.IsDBNull(20) ? 1 : r.GetDecimal(20), TaxAuthorityCode = r.IsDBNull(21) ? "" : r.GetString(21),
                    SignedDate = r.IsDBNull(22) ? null : r.GetFieldValue<DateOnly>(22), IssueKind = r.IsDBNull(23) ? "" : r.GetString(23),
                    RelatedKey = r.IsDBNull(24) ? null : r.GetString(24), RelatedDate = r.IsDBNull(25) ? null : r.GetFieldValue<DateOnly>(25),
                };
                map[h.Key] = h;
            }
        }
        if (map.Count > 0)
        {
            await using var cmd = new NpgsqlCommand(
                "SELECT inv_key, line_no, item_code, item_name, unit, quantity, unit_price_vnd, amount_vnd, vat_rate, kind, kind_from_source, tax_category, vat_vnd, discount_vnd " +
                "FROM aicat.invoice_line WHERE owner_mst = @m AND source = @s AND inv_key = ANY(@k) ORDER BY inv_key, line_no", c);
            cmd.Parameters.AddWithValue("m", ownerMst);
            cmd.Parameters.AddWithValue("s", source);
            cmd.Parameters.AddWithValue("k", map.Keys.ToArray());
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
                if (map.TryGetValue(r.GetString(0), out var h))
                    h.Lines.Add(new InvoiceLine
                    {
                        LineNo = r.GetInt32(1), ItemCode = r.IsDBNull(2) ? "" : r.GetString(2), ItemName = r.GetString(3), Unit = r.IsDBNull(4) ? "" : r.GetString(4),
                        Quantity = r.IsDBNull(5) ? 0 : r.GetDecimal(5), UnitPriceVnd = r.IsDBNull(6) ? 0 : r.GetDecimal(6), AmountVnd = r.IsDBNull(7) ? 0 : r.GetDecimal(7),
                        VatRate = r.IsDBNull(8) ? null : r.GetDecimal(8), Kind = Enum.Parse<LineKind>(r.GetString(9)), KindFromSource = r.GetBoolean(10),
                        // Dòng lưu trước v3 không có tax_category → suy từ thuế suất số.
                        TaxCategory = r.IsDBNull(11) ? TaxCategories.FromRate(r.IsDBNull(8) ? null : r.GetDecimal(8)) : r.GetString(11),
                        VatVnd = r.IsDBNull(12) ? null : r.GetDecimal(12), DiscountVnd = r.IsDBNull(13) ? null : r.GetDecimal(13),
                    });
        }
        return map.Values.ToList();
    }

    public async Task SaveWindowAsync(string ownerMst, string source, DateOnly from, DateOnly to, bool frozen, IReadOnlyList<InvoiceHeader> invoices, CancellationToken ct)
    {
        await using var c = await db.OpenAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        await UpsertAsync(c, tx, ownerMst, source, invoices, ct);
        await using (var cmd = new NpgsqlCommand(
            $"INSERT INTO aicat.fetch_window (owner_mst, source, date_from, date_to, invoice_count, frozen, fmt) VALUES (@m, @s, @f, @t, @n, @z, {WindowFormat}) " +
            "ON CONFLICT (owner_mst, source, date_from, date_to) DO UPDATE SET invoice_count = EXCLUDED.invoice_count, frozen = EXCLUDED.frozen, fmt = EXCLUDED.fmt, fetched_at = now()", c, tx))
        {
            cmd.Parameters.AddWithValue("m", ownerMst);
            cmd.Parameters.AddWithValue("s", source);
            cmd.Parameters.AddWithValue("f", from);
            cmd.Parameters.AddWithValue("t", to);
            cmd.Parameters.AddWithValue("n", invoices.Count);
            cmd.Parameters.AddWithValue("z", frozen);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct);
    }

    public async Task UpsertInvoicesAsync(string ownerMst, string source, IReadOnlyList<InvoiceHeader> invoices, CancellationToken ct)
    {
        if (invoices.Count == 0) return;
        await using var c = await db.OpenAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        await UpsertAsync(c, tx, ownerMst, source, invoices, ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>Thêm / cập nhật HĐ. Dòng hàng chỉ thay khi bản mới có dòng (HĐ đầu vào chưa lấy chi tiết không xóa dòng cũ).</summary>
    static async Task UpsertAsync(NpgsqlConnection c, NpgsqlTransaction tx, string ownerMst, string source, IReadOnlyList<InvoiceHeader> invoices, CancellationToken ct)
    {
        foreach (var chunk in invoices.Chunk(100))
        {
            await using var batch = new NpgsqlBatch(c, tx);
            foreach (var h in chunk)
            {
                var up = new NpgsqlBatchCommand(
                    "INSERT INTO aicat.invoice (owner_mst, source, inv_key, direction, inv_date, form, serial, number, option, cancelled, replaces_key, " +
                    "partner_mst, partner_name, partner_address, partner_individual, subtotal_vnd, total_vnd, source_ref, line_count, " +
                    "vat_vnd, discount_vnd, payment_method, currency, exchange_rate, tax_authority_code, signed_date, issue_kind, related_key, related_date) " +
                    "VALUES ($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,$12,$13,$14,$15,$16,$17,$18,$19,$20,$21,$22,$23,$24,$25,$26,$27,$28,$29) " +
                    "ON CONFLICT (owner_mst, source, inv_key) DO UPDATE SET direction = EXCLUDED.direction, inv_date = EXCLUDED.inv_date, option = EXCLUDED.option, " +
                    "cancelled = EXCLUDED.cancelled, replaces_key = EXCLUDED.replaces_key, partner_mst = EXCLUDED.partner_mst, partner_name = EXCLUDED.partner_name, " +
                    "partner_address = EXCLUDED.partner_address, partner_individual = EXCLUDED.partner_individual, subtotal_vnd = EXCLUDED.subtotal_vnd, " +
                    "total_vnd = EXCLUDED.total_vnd, source_ref = EXCLUDED.source_ref, " +
                    "line_count = CASE WHEN EXCLUDED.line_count > 0 THEN EXCLUDED.line_count ELSE aicat.invoice.line_count END, " +
                    "vat_vnd = coalesce(EXCLUDED.vat_vnd, aicat.invoice.vat_vnd), discount_vnd = coalesce(EXCLUDED.discount_vnd, aicat.invoice.discount_vnd), " +
                    "payment_method = coalesce(nullif(EXCLUDED.payment_method, ''), aicat.invoice.payment_method), currency = coalesce(nullif(EXCLUDED.currency, ''), aicat.invoice.currency), " +
                    "exchange_rate = EXCLUDED.exchange_rate, tax_authority_code = coalesce(nullif(EXCLUDED.tax_authority_code, ''), aicat.invoice.tax_authority_code), " +
                    "signed_date = coalesce(EXCLUDED.signed_date, aicat.invoice.signed_date), issue_kind = coalesce(nullif(EXCLUDED.issue_kind, ''), aicat.invoice.issue_kind), " +
                    "related_key = coalesce(EXCLUDED.related_key, aicat.invoice.related_key), related_date = coalesce(EXCLUDED.related_date, aicat.invoice.related_date), fetched_at = now()");
                foreach (var v in new object?[] { ownerMst, source, h.Key, h.Direction.ToString(), h.Date, h.Form, h.Serial, h.Number, (short)h.Option, h.Cancelled,
                                                   h.ReplacesKey, h.PartnerMst, h.PartnerName, h.PartnerAddress, h.PartnerIsIndividual, h.SubTotalVnd, h.TotalVnd, h.SourceRef, h.Lines.Count,
                                                   h.VatVnd, h.DiscountVnd, h.PaymentMethod, h.Currency, h.ExchangeRate, h.TaxAuthorityCode, h.SignedDate, h.IssueKind, h.RelatedKey, h.RelatedDate })
                    up.Parameters.Add(new NpgsqlParameter { Value = v ?? DBNull.Value });
                batch.BatchCommands.Add(up);
                if (h.Lines.Count == 0) continue;
                h.NormalizeLineNumbers();   // số dòng trùng → đánh lại, không để ON CONFLICT bỏ mất dòng
                var del = new NpgsqlBatchCommand("DELETE FROM aicat.invoice_line WHERE owner_mst = $1 AND source = $2 AND inv_key = $3");
                del.Parameters.Add(new NpgsqlParameter { Value = ownerMst });
                del.Parameters.Add(new NpgsqlParameter { Value = source });
                del.Parameters.Add(new NpgsqlParameter { Value = h.Key });
                batch.BatchCommands.Add(del);
                foreach (var l in h.Lines)
                {
                    var ins = new NpgsqlBatchCommand(
                        "INSERT INTO aicat.invoice_line (owner_mst, source, inv_key, line_no, item_code, item_name, unit, quantity, unit_price_vnd, amount_vnd, vat_rate, kind, kind_from_source, " +
                        "tax_category, vat_vnd, discount_vnd) VALUES ($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,$12,$13,$14,$15,$16) ON CONFLICT DO NOTHING");
                    foreach (var v in new object?[] { ownerMst, source, h.Key, l.LineNo, l.ItemCode, l.ItemName, l.Unit, l.Quantity, l.UnitPriceVnd, l.AmountVnd, l.VatRate, l.Kind.ToString(), l.KindFromSource,
                                                       l.TaxCategory, l.VatVnd, l.DiscountVnd })
                        ins.Parameters.Add(new NpgsqlParameter { Value = v ?? DBNull.Value });
                    batch.BatchCommands.Add(ins);
                }
            }
            await batch.ExecuteNonQueryAsync(ct);
        }
    }

    /// <summary>Nhập cache file JSON cũ (App_Data/hddv_cache/{mst}/*.json) vào aicat.invoice_raw — chạy 1 lần, trùng thì bỏ qua.</summary>
    public async Task<int> ImportFileCacheAsync(string dir, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return 0;
        int n = 0;
        await using var c = await db.OpenAsync(ct);
        foreach (var mstDir in Directory.GetDirectories(dir))
        {
            var mst = Path.GetFileName(mstDir);
            foreach (var f in Directory.GetFiles(mstDir, "*.json"))
            {
                JsonElement raw;
                try { using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(f, ct)); raw = doc.RootElement.Clone(); }
                catch (JsonException) { continue; }
                string S(string p) => raw.ValueKind == JsonValueKind.Object && raw.TryGetProperty(p, out var v) ? v.ToString() : "";
                var key = $"{S("nbmst")}|{S("khmshdon")}|{S("khhdon")}|{S("shdon")}";
                if (key.Replace("|", "").Length == 0) continue;
                await using var cmd = new NpgsqlCommand(
                    "INSERT INTO aicat.invoice_raw (owner_mst, source, inv_key, raw) VALUES (@m, @s, @k, @r) ON CONFLICT DO NOTHING", c);
                cmd.Parameters.AddWithValue("m", mst);
                cmd.Parameters.AddWithValue("s", InvoiceSources.HddvDetail);
                cmd.Parameters.AddWithValue("k", key);
                cmd.Parameters.Add(new NpgsqlParameter("r", NpgsqlDbType.Jsonb) { Value = raw.GetRawText() });
                n += await cmd.ExecuteNonQueryAsync(ct);
            }
        }
        return n;
    }
}
