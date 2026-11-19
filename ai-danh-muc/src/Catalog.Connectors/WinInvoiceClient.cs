using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Catalog.Core;

namespace Catalog.Connectors;

public sealed class WinInvoiceOptions
{
    public string BaseUrl { get; set; } = "https://quanly.wininvoice.vn";
    /// <summary>get_signed_inv chỉ cho tối đa 15 ngày mỗi lần (đã kiểm chứng 16/11/2026).</summary>
    public int WindowDays { get; set; } = 15;
    /// <summary>Lùi tối đa bao nhiêu tháng khi gom đủ N tờ.</summary>
    public int MaxMonthsBack { get; set; } = 12;
    public int TimeoutSeconds { get; set; } = 60;
    /// <summary>
    /// Cửa sổ 15 ngày kết thúc trước hôm nay quá N ngày coi là "đã đóng": lấy 1 lần rồi đọc lại từ cache (PostgreSQL),
    /// không gọi lại WinInvoice. 0 = luôn gọi nguồn.
    /// </summary>
    public int CacheFreezeDays { get; set; } = 45;
}

public sealed class WinInvoiceAuth
{
    public string ClientId { get; set; } = "";
    public string ClientSecret { get; set; } = "";
    public string? BaseUrl { get; set; }
}

public sealed class WinInvoiceException(string message) : Exception(message);

/// <summary>
/// Hóa đơn ĐẦU RA từ WinInvoice: POST {base}/api/invoice/get_signed_inv {fromDate, toDate} (Basic ClientID:ClientSecret).
/// Gọi lùi từng cửa sổ 15 ngày đến khi đủ N hóa đơn hợp lệ. Bỏ dữ liệu cá nhân (email, điện thoại, fax, họ tên) ngay khi nhận.
/// </summary>
public sealed class WinInvoiceClient(HttpClient http, WinInvoiceOptions options, IInvoiceCache? cache = null)
{
    /// <summary>Mốc chia cửa sổ cố định (để cửa sổ ngày hôm nay và hôm sau trùng nhau → dùng lại được cache).</summary>
    static readonly DateOnly Epoch = new(2020, 1, 1);

    public async Task<List<InvoiceHeader>> GetRecentAsync(string ownerMst, WinInvoiceAuth auth, int limit, DateOnly today,
                                                          Action<string> log, Action<int>? progress, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(auth.ClientId) || string.IsNullOrWhiteSpace(auth.ClientSecret))
            throw new WinInvoiceException("Thiếu ClientID / Client Secret của WinInvoice.");
        var baseUrl = (string.IsNullOrWhiteSpace(auth.BaseUrl) ? options.BaseUrl : auth.BaseUrl!).TrimEnd('/');
        var token = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{auth.ClientId}:{auth.ClientSecret}"));

        var all = new Dictionary<string, InvoiceHeader>(StringComparer.OrdinalIgnoreCase);
        var stop = today.AddMonths(-options.MaxMonthsBack);
        // Cửa sổ cố định theo mốc Epoch (dài WindowDays ngày): [Epoch + k·W, Epoch + k·W + W − 1], cửa sổ đầu cắt ở hôm nay.
        int win = Math.Clamp(options.WindowDays, 1, 15);
        int k = (today.DayNumber - Epoch.DayNumber) / win;
        int calls = 0, fromCache = 0;
        for (; ; k--)
        {
            var from = Epoch.AddDays(k * win);
            var end = from.AddDays(win - 1);
            if (end < stop) break;
            var to = end > today ? today : end;
            var (batch, hit) = await WindowAsync(baseUrl, token, ownerMst, from, end, today, log, ct);
            if (hit) fromCache++; else calls++;
            foreach (var h in batch) all.TryAdd(h.Key, h);
            int valid = all.Values.Count(h => !h.Cancelled);
            log($"WinInvoice {from:dd/MM/yyyy}–{to:dd/MM/yyyy}: {batch.Count} HĐ{(hit ? " (cache)" : "")} (cộng dồn {valid} hợp lệ)");
            progress?.Invoke(Math.Min(100, valid * 100 / Math.Max(1, limit)));
            if (valid >= limit) break;
        }
        log($"WinInvoice: {calls} lần gọi, {fromCache} cửa sổ đọc từ cache, lấy {Math.Min(limit, all.Count)} / {all.Count} HĐ gần nhất.");
        return all.Values.Where(h => !h.Cancelled)
                  .OrderByDescending(h => h.Date).ThenByDescending(h => long.TryParse(h.Number, out var n) ? n : 0)
                  .Take(limit)
                  .Concat(all.Values.Where(h => h.Cancelled))   // giữ HĐ hủy để bộ lọc đếm, không tính vào 300
                  .ToList();
    }

    /// <summary>
    /// Lấy ĐỦ HĐ đầu ra trong khoảng ngày (Master Data theo kỳ): mọi cửa sổ cố định giao với [from, to], không giới hạn số HĐ.
    /// Cửa sổ đã "đóng băng" đọc từ cache. Trả cả HĐ hủy (master data đếm riêng).
    /// </summary>
    public async Task<List<InvoiceHeader>> GetRangeAsync(string ownerMst, WinInvoiceAuth auth, DateOnly from, DateOnly to, DateOnly today,
                                                         Action<string> log, Action<int>? progress, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(auth.ClientId) || string.IsNullOrWhiteSpace(auth.ClientSecret))
            throw new WinInvoiceException("Thiếu ClientID / Client Secret của WinInvoice.");
        var baseUrl = (string.IsNullOrWhiteSpace(auth.BaseUrl) ? options.BaseUrl : auth.BaseUrl!).TrimEnd('/');
        var token = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{auth.ClientId}:{auth.ClientSecret}"));
        if (to > today) to = today;
        int win = Math.Clamp(options.WindowDays, 1, 15);
        int k0 = (from.DayNumber - Epoch.DayNumber) / win, k1 = (to.DayNumber - Epoch.DayNumber) / win;
        var all = new Dictionary<string, InvoiceHeader>(StringComparer.OrdinalIgnoreCase);
        int calls = 0, fromCache = 0, done = 0;
        for (int k = k1; k >= k0; k--)
        {
            var wf = Epoch.AddDays(k * win);
            var we = wf.AddDays(win - 1);
            var (batch, hit) = await WindowAsync(baseUrl, token, ownerMst, wf, we, today, log, ct);
            if (hit) fromCache++; else calls++;
            foreach (var h in batch) all.TryAdd(h.Key, h);
            log($"WinInvoice {wf:dd/MM/yyyy}–{(we > today ? today : we):dd/MM/yyyy}: {batch.Count} HĐ{(hit ? " (cache)" : "")}");
            progress?.Invoke(++done * 100 / Math.Max(1, k1 - k0 + 1));
        }
        var res = all.Values.Where(h => h.Date >= from && h.Date <= to).ToList();
        log($"WinInvoice {from:dd/MM/yyyy}–{to:dd/MM/yyyy}: {res.Count} HĐ ({res.Count(h => h.Cancelled)} hủy); {calls} lần gọi, {fromCache} cửa sổ đọc từ cache.");
        return res;
    }

    /// <summary>1 cửa sổ cố định [from, end]: cửa sổ đủ cũ đọc cache (nếu có), không thì gọi API rồi lưu cache. hit = đọc từ cache.</summary>
    async Task<(List<InvoiceHeader> batch, bool hit)> WindowAsync(string baseUrl, string token, string ownerMst, DateOnly from, DateOnly end, DateOnly today,
                                                               Action<string> log, CancellationToken ct)
    {
        var to = end > today ? today : end;
        bool frozen = options.CacheFreezeDays > 0 && end == to && end < today.AddDays(-options.CacheFreezeDays);
        if (frozen && cache != null)
        {
            try
            {
                if (await cache.GetWindowAsync(ownerMst, InvoiceSources.WinInvoice, from, to, ct) is { } cached) return (cached, true);
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { log("⚠ Cache WinInvoice lỗi, gọi nguồn: " + ex.Message); }
        }
        var batch = await CallAsync(baseUrl, token, ownerMst, from, to, ct);
        if (cache != null)
        {
            try { await cache.SaveWindowAsync(ownerMst, InvoiceSources.WinInvoice, from, to, frozen, batch, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException) { log("⚠ Không lưu được cache WinInvoice: " + ex.Message); }
        }
        return (batch, false);
    }

    async Task<List<InvoiceHeader>> CallAsync(string baseUrl, string token, string ownerMst, DateOnly from, DateOnly to, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, baseUrl + "/api/invoice/get_signed_inv")
        {
            Content = new StringContent(JsonSerializer.Serialize(new { fromDate = from.ToString("yyyy-MM-dd"), toDate = to.ToString("yyyy-MM-dd") }),
                                        Encoding.UTF8, "application/json"),
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Basic", token);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(options.TimeoutSeconds));
        using var resp = await http.SendAsync(req, cts.Token);
        var body = await resp.Content.ReadAsStringAsync(cts.Token);
        if ((int)resp.StatusCode is 401 or 403) throw new WinInvoiceException("WinInvoice từ chối xác thực (kiểm tra ClientID / Client Secret).");
        if (!resp.IsSuccessStatusCode) throw new WinInvoiceException($"WinInvoice HTTP {(int)resp.StatusCode}: {Trim(body)}");

        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        if (!root.Flag("isSuccess"))
            throw new WinInvoiceException("WinInvoice: " + (root.Str("errorMessage") is { Length: > 0 } m ? m : Trim(body)));
        return root.Arr("data").Select(e => Map(e, ownerMst)).ToList();
    }

    static InvoiceHeader Map(JsonElement e, string ownerMst)
    {
        var form = e.Str("invName");
        var serial = e.Str("invSerial");
        var number = e.Has("invNumber") ? e.Str("invNumber") : e.Str("invCode");
        var rate = e.Dec("invExchangeRate");
        if (rate <= 0) rate = 1;
        int option = e.Int("option");
        // Thiếu option nhưng có cờ hóa đơn: invIsChange → thay thế (4), invIsAdjust → điều chỉnh (3).
        if (option == 0 && e.Int("invIsChange") > 0) option = 4;
        else if (option == 0 && e.Int("invIsAdjust") > 0) option = 3;
        bool individual = e.Int("invCustomer") == 1;
        var h = new InvoiceHeader
        {
            Key = $"{ownerMst}|{form}|{serial}|{number}",
            Direction = Direction.Out,
            OwnerMst = ownerMst,
            Date = e.Date("invDate"),
            Form = form,
            Serial = serial,
            Number = number,
            Option = option,
            Cancelled = e.Flag("invIsCancel") || e.Flag("deleted"),
            ReplacesKey = option == 4 && e.Str("invCodeOld").Length > 0
                ? $"{ownerMst}|{(e.Str("invNameOld") is { Length: > 0 } fo ? fo : form)}|{e.Str("invSignOld")}|{e.Str("invCodeOld")}"
                : null,
            PartnerMst = e.Str("buyerTax"),
            // KHÔNG lấy buyerName / buyerEmail / buyerPhone / buyerFax (dữ liệu cá nhân, AI không cần).
            PartnerName = e.Str("buyerCompany"),
            PartnerAddress = e.Str("buyerAddress"),
            PartnerIsIndividual = individual,
            SubTotalVnd = e.Dec("invSubTotal") * rate,
            TotalVnd = e.Dec("invTotalAmount") * rate,
            SourceRef = e.Str("oid"),
            // Field thuế / thanh toán cho Master Data.
            VatVnd = e.Has("invVatAmount") ? e.Dec("invVatAmount") * rate : null,
            DiscountVnd = e.Has("invDscnAmnt") ? e.Dec("invDscnAmnt") * rate : null,
            PaymentMethod = e.Str("invPayment"),
            Currency = e.Str("invCurrency"),
            ExchangeRate = rate,
            TaxAuthorityCode = e.Str("govCode"),
            IssueKind = e.Str("govCode").Length > 0 ? "co_ma" : "",
            RelatedKey = option is >= 1 and <= 4 && e.Str("invCodeOld").Length > 0
                ? $"{ownerMst}|{(e.Str("invNameOld") is { Length: > 0 } fo2 ? fo2 : form)}|{e.Str("invSignOld")}|{e.Str("invCodeOld")}"
                : null,
            RelatedDate = e.Str("invDateOld").Length >= 10 ? e.Date("invDateOld") : null,
        };
        foreach (var it in e.Arr("items"))
        {
            var line = new InvoiceLine
            {
                LineNo = it.Int("itemNo"),
                ItemCode = it.Str("itemCode"),
                ItemName = it.Str("itemName"),
                Unit = it.Str("itemUnit"),
                Quantity = it.Dec("itemQuantity"),
                UnitPriceVnd = it.Dec("itemPrice") * rate,
                AmountVnd = it.Dec("itemAmountNoVat") * rate,
                VatRate = it.DecOrNull("itemVatRate"),
                TaxCategory = TaxCategories.FromRate(it.DecOrNull("itemVatRate")),
                VatVnd = it.Has("itemVatAmnt") ? it.Dec("itemVatAmnt") * rate : null,
                DiscountVnd = it.Has("itemDscnAmnt") ? it.Dec("itemDscnAmnt") * rate : null,
            };
            // Cờ loại dòng (WinInvoice bổ sung 16/11/2026): CHỈ tin khi cờ = 1. Cờ = 0 chưa chắc là hàng thường —
            // test thật: 6/118 dòng giá 0 "(Hàng không thu tiền)" vẫn itemPromo = 0 → để bước lọc đoán tiếp theo tên/giá.
            if (it.Flag("isNoteItem")) { line.Kind = LineKind.Note; line.KindFromSource = true; }
            else if (it.Flag("isDscnItem")) { line.Kind = LineKind.Discount; line.KindFromSource = true; }
            else if (it.Flag("itemPromo")) { line.Kind = LineKind.Promo; line.KindFromSource = true; }
            h.Lines.Add(line);
        }
        // Dòng không ghi thuế suất → dùng thuế suất chung của HĐ (invVatRate), trừ dòng ghi chú.
        // invVatRate = 0 không dùng (nhiều HĐ để 0 khi có nhiều thuế suất) — để trống, master data gắn cờ.
        var hdrCat = TaxCategories.FromRate(e.DecOrNull("invVatRate"));
        if (hdrCat is not ("" or "0"))
            foreach (var l in h.Lines.Where(l => l.TaxCategory.Length == 0 && l.Kind != LineKind.Note)) l.TaxCategory = hdrCat;
        h.NormalizeLineNumbers();
        return h;
    }

    static string Trim(string s) => s.Length > 300 ? s[..300] + "…" : s;
}
