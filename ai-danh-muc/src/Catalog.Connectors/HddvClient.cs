using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Catalog.Core;

namespace Catalog.Connectors;

/// <summary>
/// HĐĐV — API hóa đơn ĐẦU VÀO của WinTech (source Vitax), tài liệu "Vitax_API_TaiLieuTichHop_HoaDonDauVao v1.3".
/// Chỉ lo đầu vào; tra cứu doanh nghiệp dùng TaxInfoClient (tracuu_mst_v26).
/// </summary>
public sealed class HddvOptions
{
    public string BaseUrl { get; set; } = "https://hddv.wininvoice.vn/api/partner/Invoices";
    /// <summary>X-Internal-Key (= "InternalSecret" trong appsettings của Vitax): get-list-invoice KHÔNG đếm lượt, không giới hạn
    /// 5 lượt/ngày, không chặn 1-yêu-cầu-một-lúc; login_tct_client. Đặt bằng biến môi trường Hddv__InternalKey hoặc InternalKeyFile.</summary>
    public string InternalKey { get; set; } = "";
    public string InternalKeyFile { get; set; } = "";
    /// <summary>Partner Key (Bearer): KHÔNG cần nếu HĐĐV đã cập nhật bản cho invoice-detail nhận X-Internal-Key (16/11/2026).
    /// Chỉ dùng làm dự phòng khi server HĐĐV còn bản cũ.</summary>
    public string PartnerKey { get; set; } = "";
    public string PartnerKeyFile { get; set; } = "";
    /// <summary>get-list-invoice tối đa 10 ngày mỗi lần, kết thúc tối đa hôm qua.</summary>
    public int WindowDays { get; set; } = 10;
    /// <summary>Giới hạn số lần tra danh sách / 1 job. Không có InternalKey (dùng Partner Key) thì tự hạ về 5 (5 lượt/MST/ngày).</summary>
    public int MaxListCalls { get; set; } = 12;
    /// <summary>Tài liệu khuyến nghị timeout ≥ 120 giây cho tra danh sách (TCT có thể mất ~90 giây).</summary>
    public int ListTimeoutSeconds { get; set; } = 150;
    public int DetailTimeoutSeconds { get; set; } = 60;
    /// <summary>Số HĐ tối đa lấy chi tiết (dòng hàng) mỗi job. Server HĐĐV giãn ~2 giây/HĐ/MST nên 120 HĐ ≈ 4 phút. 0 = lấy hết.
    /// HĐ có sẵn trong cache không tính vào ngân sách.</summary>
    public int DetailBudget { get; set; } = 120;
    /// <summary>Mỗi nhà cung cấp lấy trước tối đa N HĐ mới nhất (hàng của cùng NCC thường lặp lại); còn ngân sách thì lấy thêm theo giá trị lớn. 0 = không giới hạn.</summary>
    public int DetailPerSupplier { get; set; } = 3;
    /// <summary>Ngân sách tính cả HĐ đã có trong cache; nhưng mỗi lần chạy vẫn lấy thêm ít nhất N HĐ chưa có (HĐ mới nhất trước) để cập nhật dần.</summary>
    public int DetailMinNewPerRun { get; set; } = 20;
    /// <summary>Thư mục cache chi tiết HĐ (HĐ đã phát hành không đổi) — chạy lại không phải gọi lại. Trống = tắt.</summary>
    public string DetailCacheDir { get; set; } = "";

    /// <summary>Đọc key từ file khi chưa đặt trực tiếp và quy đổi thư mục cache (đường dẫn tương đối tính từ baseDir).</summary>
    public void LoadKeyFiles(string baseDir)
    {
        static string Full(string p, string baseDir) => Path.IsPathRooted(p) ? p : Path.GetFullPath(Path.Combine(baseDir, p));
        static string Read(string file, string baseDir) => File.Exists(file = Full(file, baseDir)) ? File.ReadAllText(file).Trim() : "";
        if (string.IsNullOrWhiteSpace(InternalKey) && !string.IsNullOrWhiteSpace(InternalKeyFile)) InternalKey = Read(InternalKeyFile, baseDir);
        if (string.IsNullOrWhiteSpace(PartnerKey) && !string.IsNullOrWhiteSpace(PartnerKeyFile)) PartnerKey = Read(PartnerKeyFile, baseDir);
        if (!string.IsNullOrWhiteSpace(DetailCacheDir)) DetailCacheDir = Full(DetailCacheDir, baseDir);
    }
}

public sealed class TctAuth
{
    public string Username { get; set; } = "";
    public string Password { get; set; } = "";
}

public sealed class HddvException(string message) : Exception(message);

public sealed class HddvClient(HttpClient http, HddvOptions o, IInvoiceCache? invoiceCache = null)
{
    /// <summary>Cache chi tiết HĐ: PostgreSQL (aicat.invoice_raw) nếu cấu hình, không thì thư mục JSON Hddv:DetailCacheDir.</summary>
    readonly IInvoiceCache _cache = invoiceCache ?? new FileInvoiceCache(o.DetailCacheDir);
    public string CacheName => _cache.Name;

    static readonly TimeZoneInfo Vn = TryVnZone();

    public bool CanList => !string.IsNullOrWhiteSpace(o.InternalKey) || !string.IsNullOrWhiteSpace(o.PartnerKey);
    /// <summary>invoice-detail: X-Internal-Key (Vitax bản 16/11/2026 trở đi) hoặc Bearer Partner Key.</summary>
    public bool CanDetail => !string.IsNullOrWhiteSpace(o.InternalKey) || !string.IsNullOrWhiteSpace(o.PartnerKey);
    public bool CanLogin => !string.IsNullOrWhiteSpace(o.InternalKey);

    public static DateOnly TodayVn() => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, Vn).DateTime);

    HttpRequestMessage Req(HttpMethod m, string pathAndQuery, bool internalKey, object? body = null)
    {
        var r = new HttpRequestMessage(m, o.BaseUrl.TrimEnd('/') + "/" + pathAndQuery.TrimStart('/'));
        if (internalKey) r.Headers.Add("X-Internal-Key", o.InternalKey);
        else r.Headers.Authorization = new AuthenticationHeaderValue("Bearer", o.PartnerKey);
        if (body != null) r.Content = JsonContent.Create(body);
        return r;
    }

    async Task<JsonDocument> SendAsync(HttpRequestMessage req, int timeoutSeconds, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
        using var resp = await http.SendAsync(req, cts.Token);
        var body = await resp.Content.ReadAsStringAsync(cts.Token);
        var trimmed = body.TrimStart();
        if (!resp.IsSuccessStatusCode || !(trimmed.StartsWith('{') || trimmed.StartsWith('[')))
        {
            // Vitax trả lỗi dạng chữ ("Token không hợp lệ"), XML (<error>…) hoặc JSON {status:"Fail: …"}.
            string msg = trimmed.Replace("<error>", "").Replace("</error>", "");
            try { if (trimmed.StartsWith('{')) msg = JsonDocument.Parse(trimmed).RootElement.Str("status"); } catch (JsonException) { }
            throw new HddvException($"HĐĐV HTTP {(int)resp.StatusCode}: {(msg.Length > 300 ? msg[..300] : msg)}");
        }
        return JsonDocument.Parse(body);
    }

    /// <summary>Đăng nhập TCT cho MST (lần đầu hoặc đổi mật khẩu). Cần InternalKey.</summary>
    public async Task LoginTctAsync(TctAuth auth, CancellationToken ct)
    {
        if (!CanLogin) throw new HddvException("Chưa cấu hình Hddv:InternalKey nên không đăng nhập TCT được.");
        using var doc = await SendAsync(Req(HttpMethod.Post, "login_tct_client", true, new { username = auth.Username, password = auth.Password }), o.ListTimeoutSeconds, ct);
        var st = doc.RootElement.Str("status");
        if (!st.Contains("thành công", StringComparison.OrdinalIgnoreCase)) throw new HddvException("Đăng nhập TCT: " + st);
    }

    /// <summary>
    /// Hóa đơn mua vào gần nhất: tra danh sách lùi từng đoạn 10 ngày (kết thúc hôm qua) tới khi đủ <paramref name="limit"/> HĐ
    /// hoặc hết <paramref name="months"/> tháng, rồi lấy chi tiết (dòng hàng) tuần tự từng HĐ.
    /// Không có Partner Key thì chỉ có danh sách (đủ cho danh mục nhà cung cấp), không có dòng hàng.
    /// </summary>
    public Task<List<InvoiceHeader>> GetRecentPurchasesAsync(string ownerMst, int limit, int months, TctAuth? tct,
                                                             Action<string> log, Action<int>? progress, CancellationToken ct)
    {
        var yesterday = TodayVn().AddDays(-1);
        return FetchPurchasesAsync(ownerMst, yesterday, yesterday.AddMonths(-months).AddDays(1), limit, allDetails: false, tct, log, progress, ct);
    }

    /// <summary>
    /// Lấy ĐỦ HĐ đầu vào trong khoảng ngày (Master Data theo kỳ): không giới hạn số HĐ, lấy chi tiết dòng cho MỌI HĐ
    /// (HĐ đã có chi tiết trong cache không gọi lại; HĐ mới ~2 giây/HĐ). Ghi lại các đoạn ngày đã tra để tính độ phủ kỳ.
    /// </summary>
    public Task<List<InvoiceHeader>> GetPurchasesInRangeAsync(string ownerMst, DateOnly from, DateOnly to, TctAuth? tct,
                                                              Action<string> log, Action<int>? progress, CancellationToken ct)
    {
        var yesterday = TodayVn().AddDays(-1);
        return FetchPurchasesAsync(ownerMst, to > yesterday ? yesterday : to, from, int.MaxValue, allDetails: true, tct, log, progress, ct);
    }

    async Task<List<InvoiceHeader>> FetchPurchasesAsync(string ownerMst, DateOnly start, DateOnly stop, int limit, bool allDetails, TctAuth? tct,
                                                        Action<string> log, Action<int>? progress, CancellationToken ct)
    {
        if (!CanList) throw new HddvException("Chưa cấu hình Hddv:InternalKey hoặc Hddv:PartnerKey nên chưa lấy được hóa đơn đầu vào.");
        bool useInternal = !string.IsNullOrWhiteSpace(o.InternalKey);
        int windowDays = Math.Clamp(o.WindowDays, 1, 10);
        int maxCalls = useInternal ? Math.Max(1, o.MaxListCalls) : Math.Min(5, Math.Max(1, o.MaxListCalls));
        // Lấy theo kỳ: đủ số lượt để phủ hết khoảng ngày (X-Internal-Key không giới hạn lượt).
        if (allDetails && useInternal) maxCalls = Math.Max(maxCalls, (start.DayNumber - stop.DayNumber) / windowDays + 2);
        if (!useInternal) log("⚠ HĐĐV: không có InternalKey → dùng Partner Key cho danh sách (5 lượt/MST/ngày, tối đa 50 ngày mỗi lần chạy).");

        var rows = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        bool loggedIn = false;
        int calls = 0, valid = 0;
        for (var to = start; to >= stop && calls < maxCalls && valid < limit; calls++)
        {
            var from = to.AddDays(-(windowDays - 1));
            if (from < stop) from = stop;
            var q = $"get-list-invoice?datefrom={from:dd/MM/yyyy}&dateto={to:dd/MM/yyyy}&mst={Uri.EscapeDataString(ownerMst)}";
            JsonDocument doc;
            try { doc = await SendAsync(Req(HttpMethod.Get, q, useInternal), o.ListTimeoutSeconds, ct); }
            catch (HddvException ex) when (!loggedIn && tct is { Password.Length: > 0 } && NeedsLogin(ex.Message) && CanLogin)
            {
                log("HĐĐV: chưa đăng nhập / hết token TCT → đăng nhập lại…");
                await LoginTctAsync(tct, ct); loggedIn = true;
                doc = await SendAsync(Req(HttpMethod.Get, q, useInternal), o.ListTimeoutSeconds, ct);
            }
            using (doc)
            {
                var root = doc.RootElement;
                var status = root.Str("status");
                if (status.StartsWith("Fail", StringComparison.OrdinalIgnoreCase))
                {
                    if (!loggedIn && tct is { Password.Length: > 0 } && NeedsLogin(status) && CanLogin)
                    {
                        log("HĐĐV: chưa đăng nhập / hết token TCT → đăng nhập lại…");
                        await LoginTctAsync(tct, ct); loggedIn = true;
                        calls--;              // gọi lại đúng đoạn này
                        continue;
                    }
                    throw new HddvException("HĐĐV: " + status);
                }
                var list = root.Arr("result").ToList();
                foreach (var r in list) rows.TryAdd($"{r.Str("nbmst")}|{r.Str("khmshdon")}|{r.Str("khhdon")}|{r.Str("shdon")}", r.Clone());
                valid = rows.Values.Count(IsValid);
                bool partial = status.StartsWith("Thiếu", StringComparison.OrdinalIgnoreCase);
                log($"HĐĐV {from:dd/MM/yyyy}–{to:dd/MM/yyyy}: {list.Count} HĐ (cộng dồn {valid} hợp lệ)" +
                    (partial ? " ⚠ TCT trả thiếu dữ liệu, dùng phần đã có" : ""));
                // Ghi đoạn ngày đã tra đủ (để master data biết kỳ đã phủ hết chưa). TCT trả thiếu thì không ghi.
                if (!partial)
                    try { await _cache.MarkFetchedAsync(ownerMst, InvoiceSources.Hddv, from, to, list.Count, ct); }
                    catch (Exception ex) when (ex is not OperationCanceledException) { log("⚠ Không ghi được đoạn ngày đã lấy: " + ex.Message); }
            }
            progress?.Invoke(Math.Min(30, valid * 30 / Math.Max(1, limit)));
            to = from.AddDays(-1);
        }
        if (valid < limit && calls >= maxCalls) log($"⚠ HĐĐV: dừng sau {calls} lần tra danh sách (Hddv:MaxListCalls), chưa phủ hết khoảng {stop:dd/MM/yyyy}–{start:dd/MM/yyyy}.");

        var picked = rows.Values.Where(IsValid).OrderByDescending(r => r.Str("tdlap")).Take(limit).ToList();
        if (!CanDetail)
        {
            log($"⚠ HĐĐV: chưa có InternalKey / Partner Key → không lấy được dòng hàng của {picked.Count} HĐ đầu vào (vẫn dựng được danh mục nhà cung cấp).");
            return picked.Select(r => Map(r, default, ownerMst)).ToList();
        }

        // Ưu tiên X-Internal-Key (không đếm lượt). Máy chủ HĐĐV chưa cập nhật bản cho phép key nội bộ ở invoice-detail
        // sẽ báo "Chưa nhập bearer token" → chuyển sang Partner Key nếu có, không có thì dừng lấy chi tiết.
        bool detailInternal = useInternal;
        bool detailOff = false;

        // Chỉ lấy chi tiết cho 1 phần HĐ (server giãn ~2 giây/HĐ): HĐ có sẵn trong cache (miễn phí) + HĐ được chọn theo ngân sách.
        var cached = await _cache.GetRawAsync(ownerMst, InvoiceSources.HddvDetail, picked.Select(RowKey).ToList(), ct);
        int budget = allDetails || o.DetailBudget <= 0 ? picked.Count : o.DetailBudget;
        int newBudget = Math.Max(Math.Max(0, o.DetailMinNewPerRun), budget - cached.Count);
        // Lấy theo kỳ: chi tiết cho MỌI HĐ chưa có (không giới hạn số HĐ / NCC).
        var chosen = allDetails ? picked.Where(r => !cached.ContainsKey(RowKey(r))).Select(RowKey).ToHashSet(StringComparer.OrdinalIgnoreCase)
                                : SelectForDetail(picked.Where(r => !cached.ContainsKey(RowKey(r))).ToList(), newBudget);
        int toFetch = chosen.Count, fetched = 0;
        log(allDetails
            ? $"HĐĐV: dòng hàng của MỌI HĐ trong kỳ ({picked.Count}) — {cached.Count} có sẵn trong cache, {toFetch} cần gọi (≈ {Math.Ceiling(toFetch * 2.2 / 60):0} phút; " +
              $"{(detailInternal ? "X-Internal-Key" : "Partner Key")})."
            : $"HĐĐV: dòng hàng của {cached.Count + toFetch}/{picked.Count} HĐ — {cached.Count} có sẵn trong cache, {toFetch} cần gọi " +
              $"(≈ {Math.Ceiling(toFetch * 2.2 / 60):0} phút; tối đa {(o.DetailPerSupplier > 0 ? o.DetailPerSupplier : picked.Count)} HĐ/NCC, ngân sách {budget} gồm cả cache, tối thiểu {o.DetailMinNewPerRun} HĐ mới/lần; " +
              $"{(detailInternal ? "X-Internal-Key" : "Partner Key")}). Các HĐ còn lại vẫn dùng cho danh mục nhà cung cấp.");
        var result = new List<InvoiceHeader>(picked.Count);
        for (int i = 0; i < picked.Count; i++)
        {
            var r = picked[i];
            JsonElement detail = default;
            if (cached.TryGetValue(RowKey(r), out var hit)) detail = hit;
            else if (!detailOff && chosen.Contains(RowKey(r)))
            {
                fetched++;
                var q = $"invoice-detail?nbmst={Uri.EscapeDataString(r.Str("nbmst"))}&khhdon={Uri.EscapeDataString(r.Str("khhdon"))}" +
                        $"&shdon={Uri.EscapeDataString(r.Str("shdon"))}&khmshdon={Uri.EscapeDataString(r.Str("khmshdon"))}&mst={Uri.EscapeDataString(ownerMst)}";
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    try
                    {
                        using var doc = await SendAsync(Req(HttpMethod.Get, q, detailInternal), o.DetailTimeoutSeconds, ct);
                        var st = doc.RootElement.Str("status");
                        var first = doc.RootElement.Arr("result").FirstOrDefault();
                        if (first.ValueKind == JsonValueKind.Object) { detail = first.Clone(); await _cache.SaveRawAsync(ownerMst, InvoiceSources.HddvDetail, RowKey(r), detail, ct); }
                        else log($"  HĐ {r.Str("khhdon")}/{r.Str("shdon")}: không có chi tiết ({st})");
                        break;
                    }
                    catch (HddvException ex) when (detailInternal && ex.Message.Contains("bearer", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!string.IsNullOrWhiteSpace(o.PartnerKey))
                        {
                            log("⚠ HĐĐV chưa cho phép X-Internal-Key ở invoice-detail (server chưa cập nhật) → dùng Partner Key.");
                            detailInternal = false;
                            continue;
                        }
                        log("⚠ HĐĐV chưa cho phép X-Internal-Key ở invoice-detail (server chưa cập nhật) và chưa có Partner Key → bỏ qua dòng hàng đầu vào.");
                        detailOff = true;
                        break;
                    }
                    catch (Exception ex) when (ex is HddvException or HttpRequestException or JsonException || ex is TaskCanceledException && !ct.IsCancellationRequested)
                    {
                        log($"  bỏ qua chi tiết HĐ {r.Str("khhdon")}/{r.Str("shdon")}: {ex.Message}");
                        break;
                    }
                }
            }
            result.Add(Map(r, detail, ownerMst));
            progress?.Invoke(30 + fetched * 70 / Math.Max(1, toFetch));
        }
        try { await _cache.UpsertInvoicesAsync(ownerMst, InvoiceSources.Hddv, result, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException) { log("⚠ Không lưu được HĐ đầu vào vào cache: " + ex.Message); }
        return result;
    }

    static string RowKey(JsonElement r) => $"{r.Str("nbmst")}|{r.Str("khmshdon")}|{r.Str("khhdon")}|{r.Str("shdon")}";

    /// <summary>
    /// Chọn HĐ để lấy chi tiết trong ngân sách: lần lượt HĐ mới nhất thứ 1, 2, 3… của từng nhà cung cấp (NCC giá trị lớn trước),
    /// tối đa DetailPerSupplier HĐ/NCC; còn ngân sách thì lấy thêm HĐ giá trị lớn nhất trong số còn lại.
    /// </summary>
    HashSet<string> SelectForDetail(List<JsonElement> rows, int maxNew)
    {
        int budget = Math.Min(Math.Max(0, maxNew), rows.Count);
        int perSup = o.DetailPerSupplier > 0 ? o.DetailPerSupplier : int.MaxValue;
        var suppliers = rows.GroupBy(r => r.Str("nbmst")).OrderByDescending(g => g.Sum(r => r.Dec("tgtcthue"))).ToList();
        var ranked = suppliers.SelectMany((g, si) => g.OrderByDescending(r => r.Str("tdlap")).Select((r, i) => (r, i, si)));
        var chosen = ranked.Where(x => x.i < perSup).OrderBy(x => x.i).ThenBy(x => x.si)
                           .Take(budget).Select(x => RowKey(x.r)).ToHashSet();
        foreach (var r in rows.Where(r => !chosen.Contains(RowKey(r))).OrderByDescending(r => r.Dec("tgtcthue")))
        {
            if (chosen.Count >= budget) break;
            chosen.Add(RowKey(r));
        }
        return chosen;
    }

    static bool NeedsLogin(string msg) =>
        msg.Contains("Chưa đăng nhập", StringComparison.OrdinalIgnoreCase) || msg.Contains("hết hạn", StringComparison.OrdinalIgnoreCase);

    /// <summary>Bỏ HĐ đã bị thay thế (tthai 4) và đã bị hủy (tthai 6).</summary>
    static bool IsValid(JsonElement r)
    {
        if (r.Has("tthai")) return r.Int("tthai") is not (4 or 6);
        var t = r.Str("tthaibchu");
        return !(t.Contains("bị thay thế", StringComparison.OrdinalIgnoreCase) || t.Contains("bị hủy", StringComparison.OrdinalIgnoreCase));
    }

    static DateOnly VnDate(string iso)
    {
        if (DateTimeOffset.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dto))
            return DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(dto, Vn).DateTime);
        return iso.Length >= 10 && DateOnly.TryParseExact(iso[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : default;
    }

    static InvoiceHeader Map(JsonElement row, JsonElement detail, string ownerMst)
    {
        var src = detail.ValueKind == JsonValueKind.Object ? detail : row;
        var rate = src.Dec("tgia"); if (rate <= 0) rate = 1;
        // tchat của hóa đơn: 1 gốc, 2 thay thế, 3 điều chỉnh. (tthai 4/6 đã lọc ở danh sách.)
        int tchat = src.Has("tchat") ? src.Int("tchat") : row.Int("tchat");
        JsonElement Pick(string f) => row.Has(f) ? row : src;          // field có ở danh sách thì lấy danh sách, không thì chi tiết
        decimal? Money(string f) => Pick(f).Has(f) && Pick(f).Str(f).Length > 0 ? Pick(f).Dec(f) * rate : null;
        var sub = (Money("tgtcthue") ?? 0);
        var vat = Money("tgtthue");
        var h = new InvoiceHeader
        {
            Direction = Direction.In,
            OwnerMst = ownerMst,
            Form = row.Str("khmshdon"),
            Serial = row.Str("khhdon"),
            Number = row.Str("shdon"),
            Date = VnDate(row.Str("tdlap")),
            // Điều chỉnh: tiền âm = điều chỉnh giảm (3), dương = tăng (2), bằng 0 = điều chỉnh thông tin (1).
            Option = tchat == 2 ? 4 : tchat == 3 ? (sub < 0 || vat < 0 ? 3 : sub > 0 || vat > 0 ? 2 : 1) : 0,
            PartnerMst = row.Str("nbmst"),
            PartnerName = row.Str("nbten"),
            PartnerAddress = src.Str("nbdchi"),
            SubTotalVnd = sub,
            TotalVnd = Money("tgtttbso") ?? 0,
            SourceRef = $"{row.Str("nbmst")}|{row.Str("khmshdon")}|{row.Str("khhdon")}|{row.Str("shdon")}",
            // Field thuế / thanh toán cho Master Data.
            VatVnd = vat,
            DiscountVnd = Money("ttcktmai"),
            PaymentMethod = Pick("thtttoan").Str("thtttoan"),
            Currency = Pick("dvtte").Str("dvtte"),
            ExchangeRate = rate,
            TaxAuthorityCode = Pick("mhdon").Str("mhdon"),
            SignedDate = Pick("nky").Str("nky") is { Length: >= 10 } nky ? VnDate(nky) : null,
            IssueKind = Pick("ttxly").Int("ttxly") switch { 5 => "co_ma", 6 => "khong_ma", 8 => "mtt", _ => "" },
            RelatedDate = src.Str("tdlhdgoc") is { Length: >= 10 } dg ? VnDate(dg) : null,
        };
        h.Key = $"{h.PartnerMst}|{h.Form}|{h.Serial}|{h.Number}";
        if (tchat is 2 or 3 && src.Str("shdgoc").Length > 0)
            h.RelatedKey = $"{h.PartnerMst}|{src.Str("khmshdgoc")}|{src.Str("khhdgoc")}|{src.Str("shdgoc")}";
        if (h.Option == 4) h.ReplacesKey = h.RelatedKey;
        foreach (var it in src.Arr("hdhhdvu"))
        {
            int lt = it.Int("tchat");
            int sign = lt == 3 ? -1 : 1;
            // ltsuat (chữ) phân biệt được KCT / KKKNT; tsuat (số) ghi 0 cho cả KCT lẫn 0%.
            var cat = TaxCategories.FromLabel(it.Str("ltsuat"), it.DecOrNull("tsuat"));
            h.Lines.Add(new InvoiceLine
            {
                LineNo = it.Int("stt"),
                ItemCode = it.Str("mhhdvu"),
                ItemName = it.Str("ten"),
                Unit = it.Str("dvtinh"),
                Quantity = it.Dec("sluong"),
                UnitPriceVnd = it.Dec("dgia") * rate,
                AmountVnd = sign * it.Dec("thtien") * rate,
                VatRate = cat switch { TaxCategories.Kct => -1, TaxCategories.Kkknt => -2, _ => it.DecOrNull("tsuat") is { } ts ? (ts <= 1 ? ts * 100 : ts) : null },
                // tchat dòng (TT78): 1 hàng hóa/dịch vụ, 2 khuyến mại, 3 chiết khấu, 4 ghi chú. (Gặp cả 5 — VD cước vận chuyển trên HĐ máy tính tiền → coi là hàng hóa.)
                Kind = lt switch { 2 => LineKind.Promo, 3 => LineKind.Discount, 4 => LineKind.Note, _ => LineKind.Goods },
                KindFromSource = lt is >= 1 and <= 4,
                TaxCategory = lt == 4 ? "" : cat,
                VatVnd = it.Str("tthue").Length > 0 ? sign * it.Dec("tthue") * rate : null,
                DiscountVnd = it.Str("stckhau").Length > 0 ? it.Dec("stckhau") * rate : null,
            });
        }
        h.NormalizeLineNumbers();
        return h;
    }

    /// <summary>Đọc lại 1 HĐ đầu vào từ chi tiết gốc đã lưu (aicat.invoice_raw, hddv_detail) — không gọi TCT. Dùng cho Master Data.</summary>
    public static InvoiceHeader MapDetail(JsonElement detail, string ownerMst) => Map(detail, detail, ownerMst);

    static TimeZoneInfo TryVnZone()
    {
        foreach (var id in new[] { "SE Asia Standard Time", "Asia/Ho_Chi_Minh" })
            try { return TimeZoneInfo.FindSystemTimeZoneById(id); } catch (TimeZoneNotFoundException) { }
        return TimeZoneInfo.CreateCustomTimeZone("VN", TimeSpan.FromHours(7), "VN", "VN");
    }
}
