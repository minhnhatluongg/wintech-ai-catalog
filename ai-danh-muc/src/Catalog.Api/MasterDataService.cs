using Catalog.Connectors;
using Catalog.Core;
using Catalog.Storage;

namespace Catalog.Api;

/// <summary>
/// Dựng Master Data của 1 MST từ hóa đơn đã lưu trong PostgreSQL (không gọi WinInvoice / HĐĐV / AI) — docs/05_master-data.md.
/// HĐ đầu vào đọc lại từ chi tiết gốc đã lưu (aicat.invoice_raw) để có đủ field thuế; danh mục sản phẩm dùng để gắn mã / nhóm / loại hàng.
/// </summary>
public sealed class MasterDataService(PgInvoiceCache cache, PgMasterDataStore store, ICatalogStore catalogs)
{
    public PgMasterDataStore Store => store;

    /// <summary>
    /// Hóa đơn ĐÃ LƯU của MST trong [from, to] (không gọi nguồn): đầu ra từ aicat.invoice; đầu vào đọc lại từ chi tiết gốc HĐĐV (đủ field thuế).
    /// Dùng cho master data và cho "tạo / cập nhật danh mục từ kỳ đã lấy đủ".
    /// </summary>
    public async Task<(List<InvoiceHeader> outs, List<InvoiceHeader> ins, int remapped)> LoadStoredAsync(string mst, DateOnly? from, DateOnly? to, CancellationToken ct)
    {
        var f = from ?? new DateOnly(2000, 1, 1);
        var t = to ?? HddvClient.TodayVn();
        var outs = await cache.GetRangeAsync(mst, InvoiceSources.WinInvoice, f, t, ct);
        var ins = await cache.GetRangeAsync(mst, InvoiceSources.Hddv, f, t, ct);
        var raw = await cache.GetRawAsync(mst, InvoiceSources.HddvDetail, ins.Select(h => h.Key).ToList(), ct);
        int remapped = 0;
        for (int i = 0; i < ins.Count; i++)
        {
            if (!raw.TryGetValue(ins[i].Key, out var d)) continue;
            var m = HddvClient.MapDetail(d, mst);
            if (m.Key != ins[i].Key) continue;
            if (m.TotalVnd == 0) m.TotalVnd = ins[i].TotalVnd;
            ins[i] = m;
            remapped++;
        }
        return (outs, ins, remapped);
    }

    /// <summary>Đã từng dựng master data cho MST chưa (để biết có cần dựng lại sau khi danh mục đổi).</summary>
    public async Task<bool> ExistsAsync(string mst, CancellationToken ct) => await store.GetReportAsync(mst, ct) is not null;

    public async Task<MdBuildResult> BuildAsync(string mst, DateOnly? from, DateOnly? to, CancellationToken ct)
    {
        var (outs, ins, remapped) = await LoadStoredAsync(mst, from, to, ct);
        var catalog = await catalogs.LoadAsync(mst, ct);
        var all = outs.Select(h => (h, InvoiceSources.WinInvoice)).Concat(ins.Select(h => (h, InvoiceSources.Hddv))).ToList();
        var labels = await store.GetLabelsAsync(mst, ct);
        var fetched = new Dictionary<Direction, List<(DateOnly from, DateOnly to)>>
        {
            [Direction.Out] = await cache.GetFetchedRangesAsync(mst, InvoiceSources.WinInvoice, ct),
            [Direction.In] = await cache.GetFetchedRangesAsync(mst, InvoiceSources.Hddv, ct),
        };
        var r = MasterDataBuilder.Build(mst, all, catalog, labels, fetched);
        r.Report.Notes.Insert(0, $"HĐ đầu vào đọc lại từ chi tiết gốc đã lưu (đủ field thuế): {remapped}/{ins.Count}.");
        int oldOut = outs.Count(h => h.Lines.Count > 0 && h.Lines.All(l => l.VatVnd is null));
        if (oldOut > 0)
            r.Report.Notes.Insert(1, $"HĐ đầu ra lưu trước bản master data: {oldOut}/{outs.Count} HĐ chưa có tiền thuế từng dòng → thuế tính = tiền × thuế suất. " +
                                     "Lần lấy hóa đơn tiếp theo (Tạo danh mục / Cập nhật hóa đơn mới) sẽ lấy lại đủ field.");
        if (catalog is null) r.Report.Notes.Add("MST chưa có danh mục sản phẩm → chưa gắn mã sản phẩm / loại hàng.");
        int pendingLabels = labels.Count(x => x.Status == "pending");
        r.Report.Notes.Add($"Nhãn nghiệp vụ: {labels.Count} nhãn ({labels.Count - pendingLabels} đã duyệt, {pendingLabels} chờ duyệt).");
        await store.SaveAsync(mst, r, ct);
        return r;
    }

    public sealed record SuggestResult(int Items, int Suggested, int Inserted, Dictionary<string, int> ByValue, string Engine, int AiCalls, long Tokens, MdBuildResult Build);

    /// <summary>
    /// AI gợi ý nhãn cho sản phẩm / mặt hàng CHƯA có nhãn (mua vào → mục đích, bán ra → nhóm ngành), lưu "chờ duyệt", rồi dựng lại master data.
    /// redo = true: xóa nhãn đang chờ (nhãn đã duyệt giữ nguyên) và gợi ý lại.
    /// </summary>
    public async Task<SuggestResult> SuggestLabelsAsync(string mst, ITaxLabeler labeler, bool redo, AiContext ctx)
    {
        if (redo) await store.DeletePendingLabelsAsync(mst, ctx.Ct);
        var built = await BuildAsync(mst, null, null, ctx.Ct);
        var existing = await store.GetLabelsAsync(mst, ctx.Ct);
        var items = TaxLabels.CollectItems(built.Lines, existing);
        var catalog = await catalogs.LoadAsync(mst, ctx.Ct);
        bool hasKct = built.Lines.Any(l => l.Direction == "Out" && l.TaxCategory == TaxCategories.Kct && MasterDataBuilder.Counted(l));
        var summary = catalog?.BusinessSummary is { Length: > 0 } bs ? bs : catalog?.CompanyName ?? mst;
        var sugg = items.Count == 0 ? new List<TaxLabelSuggestion>() : await labeler.SuggestAsync(summary, hasKct, items, ctx);
        var byKey = items.ToDictionary(i => (i.Kind, i.Key));
        var labels = sugg.Where(s => byKey.ContainsKey((s.Kind, s.Key))).Select(s =>
        {
            var it = byKey[(s.Kind, s.Key)];
            return new MdLabel
            {
                Mst = mst, Kind = s.Kind, Key = s.Key, Name = it.Name, Direction = it.Direction, Value = s.Value, Reason = s.Reason,
                Confidence = s.Confidence, Source = labeler is HeuristicTaxLabeler ? "heuristic" : "ai", Status = "pending",
                AmountVnd = it.AmountVnd, Invoices = it.Invoices,
            };
        }).ToList();
        int inserted = await store.InsertLabelsAsync(labels, ctx.Ct);
        var rebuilt = await BuildAsync(mst, null, null, ctx.Ct);
        return new SuggestResult(items.Count, labels.Count, inserted, labels.GroupBy(x => x.Value).ToDictionary(g => g.Key, g => g.Count()),
                                 labeler.Name, ctx.Usage.Calls, ctx.Usage.PromptTokens + ctx.Usage.CompletionTokens, rebuilt);
    }

    /// <summary>Kế toán duyệt nhãn (value = null: đồng ý; có value: sửa) rồi dựng lại master data.</summary>
    public async Task<(int updated, string? error)> DecideLabelsAsync(string mst, IReadOnlyCollection<string> ids, string? value, string? user, CancellationToken ct)
    {
        if (ids.Count == 0) return (0, "Chưa chọn nhãn nào.");
        if (value != null)
        {
            var picked = await store.GetLabelsAsync(mst, ct, ids: ids);
            if (picked.Any(x => !TaxLabels.Valid(x.Kind, value)))
                return (0, $"Giá trị '{value}' không hợp lệ cho loại nhãn đã chọn (mục đích: {string.Join(", ", Purposes.All)}; ngành: {string.Join(", ", Industries.All)}).");
        }
        int n = await store.DecideLabelsAsync(mst, ids, value, user, ct);
        await BuildAsync(mst, null, null, ct);
        return (n, null);
    }
}
