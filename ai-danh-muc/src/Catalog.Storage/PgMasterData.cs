using System.Text.Encodings.Web;
using System.Text.Json;
using Catalog.Core;
using Npgsql;
using NpgsqlTypes;

namespace Catalog.Storage;

/// <summary>Bộ lọc khi xem dòng master data.</summary>
public sealed record MdLineFilter(string? Period = null, string? Direction = null, string? TaxCategory = null, string? Flag = null,
                                  string? Status = null, string? ProductCode = null, string? Q = null, int Skip = 0, int Take = 200);

/// <summary>Lưu / đọc Master Data (aicat.md_line, md_period, md_build). Dựng lại toàn bộ của 1 MST mỗi lần build.</summary>
public sealed class PgMasterDataStore(PgDatabase db)
{
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    const string Cols =
        "mst, direction, inv_key, line_no, source, inv_date, period_month, period_quarter, form, serial, number, tax_authority_code, issue_kind, signed_date, " +
        "inv_status, related_key, related_period, partner_mst, partner_name, partner_type, item_code, item_name, unit, quantity, unit_price_vnd, line_kind, " +
        "kind_from_source, tax_category, amount_vnd, vat_vnd, vat_source, reduced_vat_vnd, discount_vnd, payment_method, payment_kind, invoice_total_vnd, " +
        "product_code, product_name, category_path, item_type, has_detail, flags, invoice_type, " +
        "purpose, purpose_status, industry_group, industry_status, deductible, deductible_reason";

    public async Task SaveAsync(string mst, MdBuildResult r, CancellationToken ct)
    {
        await using var c = await db.OpenAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        foreach (var t in new[] { "md_line", "md_period" })
        {
            await using var del = new NpgsqlCommand($"DELETE FROM aicat.{t} WHERE mst = @m", c, tx);
            del.Parameters.AddWithValue("m", mst);
            await del.ExecuteNonQueryAsync(ct);
        }
        var ph = string.Join(",", Enumerable.Range(1, 49).Select(i => "$" + i));
        foreach (var chunk in r.Lines.Chunk(200))
        {
            await using var batch = new NpgsqlBatch(c, tx);
            foreach (var l in chunk)
            {
                var cmd = new NpgsqlBatchCommand($"INSERT INTO aicat.md_line ({Cols}) VALUES ({ph})");
                foreach (var v in new object?[]
                {
                    l.Mst, l.Direction, l.InvKey, l.LineNo, l.Source, l.InvDate, l.PeriodMonth, l.PeriodQuarter, l.Form, l.Serial, l.Number, l.TaxAuthorityCode, l.IssueKind, l.SignedDate,
                    l.InvStatus, l.RelatedKey, l.RelatedPeriod, l.PartnerMst, l.PartnerName, l.PartnerType, l.ItemCode, l.ItemName, l.Unit, l.Quantity, l.UnitPriceVnd, l.LineKind,
                    l.KindFromSource, l.TaxCategory, l.AmountVnd, l.VatVnd, l.VatSource, l.ReducedVatVnd, l.DiscountVnd, l.PaymentMethod, l.PaymentKind, l.InvoiceTotalVnd,
                    l.ProductCode, l.ProductName, l.CategoryPath, l.ItemType, l.HasDetail, l.Flags.ToArray(), l.InvoiceType,
                    l.Purpose, l.PurposeStatus, l.IndustryGroup, l.IndustryStatus, l.Deductible, l.DeductibleReason,
                })
                    cmd.Parameters.Add(v is null ? new NpgsqlParameter { Value = DBNull.Value } : new NpgsqlParameter { Value = v });
                batch.BatchCommands.Add(cmd);
            }
            await batch.ExecuteNonQueryAsync(ct);
        }
        foreach (var p in r.Periods)
        {
            await using var cmd = new NpgsqlCommand("INSERT INTO aicat.md_period (mst, kind, period, data) VALUES (@m, @k, @p, @d)", c, tx);
            cmd.Parameters.AddWithValue("m", mst);
            cmd.Parameters.AddWithValue("k", p.Kind);
            cmd.Parameters.AddWithValue("p", p.Period);
            cmd.Parameters.Add(new NpgsqlParameter("d", NpgsqlDbType.Jsonb) { Value = JsonSerializer.Serialize(p, Json) });
            await cmd.ExecuteNonQueryAsync(ct);
        }
        await using (var cmd = new NpgsqlCommand(
            "INSERT INTO aicat.md_build (mst, built_at, date_from, date_to, invoices, lines, report) VALUES (@m, now(), @f, @t, @i, @l, @r) " +
            "ON CONFLICT (mst) DO UPDATE SET built_at = now(), date_from = EXCLUDED.date_from, date_to = EXCLUDED.date_to, invoices = EXCLUDED.invoices, " +
            "lines = EXCLUDED.lines, report = EXCLUDED.report", c, tx))
        {
            cmd.Parameters.AddWithValue("m", mst);
            cmd.Parameters.Add(new NpgsqlParameter("f", NpgsqlDbType.Date) { Value = (object?)r.Report.From ?? DBNull.Value });
            cmd.Parameters.Add(new NpgsqlParameter("t", NpgsqlDbType.Date) { Value = (object?)r.Report.To ?? DBNull.Value });
            cmd.Parameters.AddWithValue("i", r.Report.Invoices);
            cmd.Parameters.AddWithValue("l", r.Report.Lines);
            cmd.Parameters.Add(new NpgsqlParameter("r", NpgsqlDbType.Jsonb) { Value = JsonSerializer.Serialize(r.Report, Json) });
            await cmd.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct);
    }

    public async Task<JsonElement?> GetReportAsync(string mst, CancellationToken ct)
    {
        await using var c = await db.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand("SELECT report::text FROM aicat.md_build WHERE mst = @m", c);
        cmd.Parameters.AddWithValue("m", mst);
        return await cmd.ExecuteScalarAsync(ct) is string s ? JsonDocument.Parse(s).RootElement.Clone() : null;
    }

    public async Task<List<JsonElement>> GetPeriodsAsync(string mst, string kind, CancellationToken ct)
    {
        var res = new List<JsonElement>();
        await using var c = await db.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand("SELECT data::text FROM aicat.md_period WHERE mst = @m AND kind = @k ORDER BY period", c);
        cmd.Parameters.AddWithValue("m", mst);
        cmd.Parameters.AddWithValue("k", kind);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) res.Add(JsonDocument.Parse(r.GetString(0)).RootElement.Clone());
        return res;
    }

    public async Task<(int total, List<MdLine> items)> GetLinesAsync(string mst, MdLineFilter f, CancellationToken ct)
    {
        var where = new List<string> { "mst = @m" };
        var prm = new List<NpgsqlParameter> { new("m", mst) };
        void Eq(string col, string? val, string name)
        {
            if (string.IsNullOrWhiteSpace(val)) return;
            where.Add($"{col} = @{name}");
            prm.Add(new NpgsqlParameter(name, val.Trim()));
        }
        if (!string.IsNullOrWhiteSpace(f.Period))
        {
            where.Add(f.Period.Contains('Q') ? "period_quarter = @p" : "period_month = @p");
            prm.Add(new NpgsqlParameter("p", f.Period.Trim()));
        }
        Eq("direction", f.Direction, "d");
        Eq("tax_category", f.TaxCategory, "tc");
        Eq("inv_status", f.Status, "st");
        Eq("product_code", f.ProductCode, "pc");
        if (!string.IsNullOrWhiteSpace(f.Flag)) { where.Add("@fl = ANY(flags)"); prm.Add(new NpgsqlParameter("fl", f.Flag.Trim())); }
        if (!string.IsNullOrWhiteSpace(f.Q))
        {
            where.Add("(item_name ILIKE @q OR partner_name ILIKE @q OR partner_mst ILIKE @q OR number ILIKE @q)");
            prm.Add(new NpgsqlParameter("q", "%" + f.Q.Trim() + "%"));
        }
        var sqlWhere = string.Join(" AND ", where);
        await using var c = await db.OpenAsync(ct);
        int total;
        await using (var cnt = new NpgsqlCommand($"SELECT count(*) FROM aicat.md_line WHERE {sqlWhere}", c))
        {
            foreach (var p in prm) cnt.Parameters.Add(p.Clone());
            total = Convert.ToInt32(await cnt.ExecuteScalarAsync(ct));
        }
        var items = new List<MdLine>();
        await using var cmd = new NpgsqlCommand(
            $"SELECT {Cols} FROM aicat.md_line WHERE {sqlWhere} ORDER BY inv_date, direction, inv_key, line_no OFFSET @skip LIMIT @take", c);
        foreach (var p in prm) cmd.Parameters.Add(p.Clone());
        cmd.Parameters.AddWithValue("skip", Math.Max(0, f.Skip));
        cmd.Parameters.AddWithValue("take", Math.Clamp(f.Take, 1, 2000));
        await using var r = await cmd.ExecuteReaderAsync(ct);
        string S(int i) => r.IsDBNull(i) ? "" : r.GetString(i);
        string? N(int i) => r.IsDBNull(i) ? null : r.GetString(i);
        decimal D(int i) => r.IsDBNull(i) ? 0 : r.GetDecimal(i);
        while (await r.ReadAsync(ct))
            items.Add(new MdLine
            {
                Mst = S(0), Direction = S(1), InvKey = S(2), LineNo = r.GetInt32(3), Source = S(4), InvDate = r.GetFieldValue<DateOnly>(5),
                PeriodMonth = S(6), PeriodQuarter = S(7), Form = S(8), Serial = S(9), Number = S(10), TaxAuthorityCode = S(11), IssueKind = S(12),
                SignedDate = r.IsDBNull(13) ? null : r.GetFieldValue<DateOnly>(13), InvStatus = S(14), RelatedKey = N(15), RelatedPeriod = N(16),
                PartnerMst = S(17), PartnerName = S(18), PartnerType = S(19), ItemCode = S(20), ItemName = S(21), Unit = S(22), Quantity = D(23),
                UnitPriceVnd = D(24), LineKind = S(25), KindFromSource = r.GetBoolean(26), TaxCategory = S(27), AmountVnd = D(28), VatVnd = D(29),
                VatSource = S(30), ReducedVatVnd = D(31), DiscountVnd = r.IsDBNull(32) ? null : r.GetDecimal(32), PaymentMethod = S(33), PaymentKind = S(34),
                InvoiceTotalVnd = D(35), ProductCode = N(36), ProductName = N(37), CategoryPath = N(38), ItemType = N(39), HasDetail = r.GetBoolean(40),
                Flags = r.IsDBNull(41) ? new() : r.GetFieldValue<string[]>(41).ToList(), InvoiceType = S(42),
                Purpose = S(43), PurposeStatus = S(44), IndustryGroup = S(45), IndustryStatus = S(46), Deductible = S(47), DeductibleReason = S(48),
            });
        return (total, items);
    }

    // ---------------------------------------------------------------- Nhãn nghiệp vụ (aicat.md_label)
    const string LabelCols = "id, mst, kind, key, name, direction, value, reason, confidence, source, status, decided_by, decided_at, amount_vnd, invoices";

    public async Task<List<MdLabel>> GetLabelsAsync(string mst, CancellationToken ct, string? status = null, string? kind = null, IReadOnlyCollection<string>? ids = null)
    {
        var res = new List<MdLabel>();
        await using var c = await db.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(
            $"SELECT {LabelCols} FROM aicat.md_label WHERE mst = @m AND (@s::text IS NULL OR status = @s) AND (@k::text IS NULL OR kind = @k) " +
            "AND (@ids::text[] IS NULL OR id = ANY(@ids)) ORDER BY abs(coalesce(amount_vnd, 0)) DESC, key", c);
        cmd.Parameters.AddWithValue("m", mst);
        cmd.Parameters.Add(new NpgsqlParameter("s", NpgsqlDbType.Text) { Value = (object?)status ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("k", NpgsqlDbType.Text) { Value = (object?)kind ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("ids", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = (object?)ids?.ToArray() ?? DBNull.Value });
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            res.Add(new MdLabel
            {
                Id = r.GetString(0), Mst = r.GetString(1), Kind = r.GetString(2), Key = r.GetString(3), Name = r.IsDBNull(4) ? "" : r.GetString(4),
                Direction = r.IsDBNull(5) ? "" : r.GetString(5), Value = r.GetString(6), Reason = r.IsDBNull(7) ? "" : r.GetString(7),
                Confidence = r.IsDBNull(8) ? 0 : r.GetFloat(8), Source = r.GetString(9), Status = r.GetString(10),
                DecidedBy = r.IsDBNull(11) ? null : r.GetString(11), DecidedAt = r.IsDBNull(12) ? null : r.GetDateTime(12),
                AmountVnd = r.IsDBNull(13) ? 0 : r.GetDecimal(13), Invoices = r.IsDBNull(14) ? 0 : r.GetInt32(14),
            });
        return res;
    }

    /// <summary>Thêm nhãn gợi ý mới. Nhãn đã có (cùng MST + loại + khóa) giữ nguyên — AI không ghi đè nhãn cũ / đã duyệt.</summary>
    public async Task<int> InsertLabelsAsync(IReadOnlyList<MdLabel> labels, CancellationToken ct)
    {
        if (labels.Count == 0) return 0;
        int n = 0;
        await using var c = await db.OpenAsync(ct);
        foreach (var chunk in labels.Chunk(200))
        {
            await using var batch = new NpgsqlBatch(c);
            foreach (var x in chunk)
            {
                var cmd = new NpgsqlBatchCommand($"INSERT INTO aicat.md_label ({LabelCols}) VALUES ($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,$12,$13,$14,$15) " +
                                                 "ON CONFLICT (mst, kind, key) DO NOTHING");
                foreach (var v in new object?[] { x.Id, x.Mst, x.Kind, x.Key, x.Name, x.Direction, x.Value, x.Reason, (float)x.Confidence, x.Source, x.Status,
                                                   x.DecidedBy, x.DecidedAt, x.AmountVnd, x.Invoices })
                    cmd.Parameters.Add(new NpgsqlParameter { Value = v ?? DBNull.Value });
                batch.BatchCommands.Add(cmd);
            }
            n += await batch.ExecuteNonQueryAsync(ct);
        }
        return n;
    }

    /// <summary>Kế toán duyệt: value = null → đồng ý giữ nhãn; có value → sửa nhãn (nguồn = user). Cả hai → status accepted.</summary>
    public async Task<int> DecideLabelsAsync(string mst, IReadOnlyCollection<string> ids, string? value, string? user, CancellationToken ct)
    {
        await using var c = await db.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(
            "UPDATE aicat.md_label SET status = 'accepted', decided_by = @u, decided_at = now(), updated_at = now(), " +
            "value = coalesce(@v, value), source = CASE WHEN @v::text IS NOT NULL AND @v <> value THEN 'user' ELSE source END, " +
            "reason = CASE WHEN @v::text IS NOT NULL AND @v <> value THEN 'Kế toán sửa' ELSE reason END " +
            "WHERE mst = @m AND id = ANY(@ids)", c);
        cmd.Parameters.AddWithValue("m", mst);
        cmd.Parameters.AddWithValue("ids", ids.ToArray());
        cmd.Parameters.Add(new NpgsqlParameter("v", NpgsqlDbType.Text) { Value = (object?)value ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("u", NpgsqlDbType.Text) { Value = (object?)user ?? DBNull.Value });
        return await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <summary>Xóa nhãn đang chờ duyệt (để AI gợi ý lại); nhãn đã duyệt giữ nguyên.</summary>
    public async Task<int> DeletePendingLabelsAsync(string mst, CancellationToken ct)
    {
        await using var c = await db.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand("DELETE FROM aicat.md_label WHERE mst = @m AND status = 'pending'", c);
        cmd.Parameters.AddWithValue("m", mst);
        return await cmd.ExecuteNonQueryAsync(ct);
    }
}
