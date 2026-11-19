using System.Globalization;

namespace Catalog.Core;

// =================================================================================================
// MASTER DATA TỪ HÓA ĐƠN (docs/05_master-data.md)
// Mỗi dòng hóa đơn → 1 bản ghi chuẩn hóa (MdLine) + chỉ tiêu chung theo tháng / quý (MdPeriod), chưa gắn tờ khai nào.
// Thuần code, không gọi AI: mọi con số truy ngược được tới hóa đơn. Luật kê khai từng tờ khai đặt ở tầng trên.
// =================================================================================================

/// <summary>Trạng thái hóa đơn trong master data.</summary>
public static class MdStatus
{
    public const string Goc = "goc", ThayThe = "thay_the", DcTang = "dieu_chinh_tang", DcGiam = "dieu_chinh_giam",
                        DcThongTin = "dieu_chinh_thong_tin", Huy = "huy", BiThayThe = "bi_thay_the";
}

/// <summary>Cờ chất lượng / cần lưu ý trên từng dòng master data.</summary>
public static class MdFlags
{
    public const string KhongChiTiet = "khong_co_chi_tiet";      // HĐ đầu vào chưa lấy chi tiết dòng — chỉ có số tổng
    public const string ThueTinh = "thue_tinh";                   // nguồn không ghi tiền thuế dòng → tính = tiền × thuế suất
    public const string ThieuThueSuat = "thieu_thue_suat";        // dòng hàng có tiền nhưng không ghi thuế suất
    public const string NhieuThueSuat = "nhieu_thue_suat_chua_tach"; // HĐ chỉ có số tổng, thuế / tiền không khớp 1 mức thuế suất
    public const string LechThue = "lech_thue_hd";                // tổng thuế các dòng ≠ tổng thuế ghi trên HĐ
    public const string LechTien = "lech_tien_hd";                // tổng tiền các dòng ≠ tổng tiền chưa thuế của HĐ
    public const string NgoaiTe = "ngoai_te";
    public const string TienMatVuotNguong = "tien_mat_vuot_nguong"; // mua vào ≥ ngưỡng mà ghi thanh toán tiền mặt
    public const string ThayTheKyTruoc = "thay_the_ky_truoc";     // HĐ thay thế cho HĐ của kỳ trước → luật kê khai quyết định
    public const string BiThayTheKySau = "bi_thay_the_ky_sau";    // HĐ bị thay thế ở kỳ sau → vẫn tính ở kỳ của nó
    public const string KhongMaSp = "khong_ma_san_pham";          // dòng hàng chưa khớp sản phẩm trong danh mục
}

public sealed class MdLine
{
    public string Mst { get; set; } = "";
    public string Direction { get; set; } = "";          // Out | In
    public string InvKey { get; set; } = "";
    public int LineNo { get; set; }                       // 0 = dòng tổng của HĐ chưa có chi tiết
    public string Source { get; set; } = "";             // wininvoice | hddv
    public DateOnly InvDate { get; set; }
    public string PeriodMonth { get; set; } = "";        // 2026-11
    public string PeriodQuarter { get; set; } = "";      // 2026-Q4
    public string Form { get; set; } = "";
    public string Serial { get; set; } = "";
    public string Number { get; set; } = "";
    public string TaxAuthorityCode { get; set; } = "";
    public string IssueKind { get; set; } = "";
    public DateOnly? SignedDate { get; set; }
    public string InvStatus { get; set; } = MdStatus.Goc;
    public string? RelatedKey { get; set; }
    public string? RelatedPeriod { get; set; }
    public string PartnerMst { get; set; } = "";
    public string PartnerName { get; set; } = "";
    public string PartnerType { get; set; } = "";        // to_chuc | ca_nhan | khong_mst
    public string ItemCode { get; set; } = "";
    public string ItemName { get; set; } = "";
    public string Unit { get; set; } = "";
    public decimal Quantity { get; set; }
    public decimal UnitPriceVnd { get; set; }
    public string LineKind { get; set; } = "";           // hang_hoa | khuyen_mai | chiet_khau | ghi_chu | dieu_chinh | tong_hd
    public bool KindFromSource { get; set; }
    public string TaxCategory { get; set; } = "";
    public decimal AmountVnd { get; set; }               // chưa thuế, có dấu
    public decimal VatVnd { get; set; }
    public string VatSource { get; set; } = "";          // nguon | tinh | tong_hd | khong
    public decimal ReducedVatVnd { get; set; }           // thuế được giảm theo NĐ (dòng 8%), ước tính
    public decimal? DiscountVnd { get; set; }
    public string PaymentMethod { get; set; } = "";
    public string PaymentKind { get; set; } = "";        // tien_mat | chuyen_khoan | hon_hop | can_tru | khac | ""
    public decimal InvoiceTotalVnd { get; set; }
    public string? ProductCode { get; set; }
    public string? ProductName { get; set; }
    public string? CategoryPath { get; set; }
    public string? ItemType { get; set; }
    public bool HasDetail { get; set; }
    public List<string> Flags { get; set; } = new();
    /// <summary>Loại HĐ theo mẫu số: gtgt (1) · ban_hang (2, không ghi thuế GTGT) · ban_tai_san_cong (3) · ban_hang_dtqg (4) · tem_ve_the (5) · phieu_xuat_kho (6) · "".</summary>
    public string InvoiceType { get; set; } = "";

    // ---- Nhãn nghiệp vụ (MasterDataLabels.cs) ----
    /// <summary>Mua vào: mục đích sử dụng (Purposes) — AI gợi ý theo sản phẩm, kế toán duyệt.</summary>
    public string Purpose { get; set; } = "";
    public string PurposeStatus { get; set; } = "";      // "" chưa gắn · pending · accepted
    /// <summary>Bán ra: nhóm ngành (Industries).</summary>
    public string IndustryGroup { get; set; } = "";
    public string IndustryStatus { get; set; } = "";
    /// <summary>Mua vào: kết luận khấu trừ (Deductibles) — luật code từ mục đích + thuế suất + thanh toán.</summary>
    public string Deductible { get; set; } = "";
    public string DeductibleReason { get; set; } = "";
}

/// <summary>Tiền + thuế + số HĐ của 1 nhóm.</summary>
public sealed class MdMoney
{
    public decimal AmountVnd { get; set; }
    public decimal VatVnd { get; set; }
    public int Invoices { get; set; }
    internal HashSet<string> Keys { get; } = new();
    internal void Add(MdLine l) { AmountVnd += l.AmountVnd; VatVnd += l.VatVnd; if (Keys.Add(l.InvKey)) Invoices = Keys.Count; }
}

/// <summary>Số liệu 1 chiều (bán ra / mua vào) trong 1 kỳ.</summary>
public sealed class MdSide
{
    public int Invoices { get; set; }
    public int Partners { get; set; }
    public decimal AmountVnd { get; set; }
    public decimal VatVnd { get; set; }
    /// <summary>Theo nhóm thuế suất: 10, 8, 5, 0, KCT, KKKNT, KHAC, CHUA_RO.</summary>
    public SortedDictionary<string, MdMoney> ByTax { get; set; } = new();
    /// <summary>Thuế GTGT được giảm theo NĐ (dòng 8% × 2%), ước tính.</summary>
    public decimal ReducedVatVnd { get; set; }
    public MdMoney Promo { get; set; } = new();
    public MdMoney Discount { get; set; } = new();
    public MdMoney AdjustUp { get; set; } = new();
    public MdMoney AdjustDown { get; set; } = new();
    /// <summary>HĐ thay thế cho HĐ của kỳ trước — KHÔNG cộng vào tổng; tầng luật kê khai quyết định.</summary>
    public MdMoney ReplaceEarlierPeriod { get; set; } = new();
    public int Cancelled { get; set; }
    /// <summary>Theo loại hàng (từ danh mục): hang_hoa, dich_vu, nguyen_vat_lieu, cong_cu_dung_cu, tai_san_co_dinh, chi_phi… · chua_xep.</summary>
    public SortedDictionary<string, MdMoney> ByItemType { get; set; } = new();
    /// <summary>Mua vào: HĐ ≥ ngưỡng ghi thanh toán tiền mặt.</summary>
    public MdMoney CashOverThreshold { get; set; } = new();
    /// <summary>Mua vào: HĐ ≥ ngưỡng ghi "TM/CK" hoặc không ghi → cần chứng từ thanh toán để biết.</summary>
    public MdMoney PaymentUnclearOverThreshold { get; set; } = new();
    /// <summary>HĐ chưa có chi tiết dòng (chỉ số tổng).</summary>
    public MdMoney HeaderOnly { get; set; } = new();

    // ---- Theo nhãn nghiệp vụ ----
    /// <summary>Mua vào: theo kết luận khấu trừ (co, co_dieu_kien, mot_phan, khong, can_xac_nhan, chua_ro, khong_ap_dung).</summary>
    public SortedDictionary<string, MdMoney> Deductible { get; set; } = new();
    /// <summary>Mua vào không được khấu trừ, theo lý do.</summary>
    public SortedDictionary<string, MdMoney> NonDeductibleReasons { get; set; } = new();
    /// <summary>Mua vào: thuế ước tính được khấu trừ = có + có điều kiện + dùng chung × tỷ lệ phân bổ (bản nháp, chưa phải [25]).</summary>
    public decimal VatDeductibleEstimateVnd { get; set; }
    /// <summary>Tỷ lệ phân bổ thuế đầu vào dùng chung = doanh thu chịu thuế / (chịu thuế + không chịu thuế) của kỳ; 1 khi không có doanh thu KCT.</summary>
    public decimal AllocationRatio { get; set; } = 1;
    /// <summary>Bán ra: theo nhóm ngành (tỷ lệ % phương pháp trực tiếp).</summary>
    public SortedDictionary<string, MdMoney> ByIndustry { get; set; } = new();
    /// <summary>Dòng có nhãn đang chờ kế toán duyệt hoặc chưa gắn nhãn.</summary>
    public MdMoney LabelPending { get; set; } = new();
    internal HashSet<string> InvKeys { get; } = new();
    internal HashSet<string> PartnerKeys { get; } = new();
}

/// <summary>Chỉ tiêu chung của 1 kỳ — chưa gắn với tờ khai nào.</summary>
public sealed class MdPeriod
{
    public string Mst { get; set; } = "";
    public string Kind { get; set; } = "";               // thang | quy
    public string Period { get; set; } = "";
    public MdSide Out { get; set; } = new();
    public MdSide In { get; set; } = new();
    /// <summary>Đếm cờ chất lượng trong kỳ.</summary>
    public SortedDictionary<string, int> Flags { get; set; } = new();
    /// <summary>Dữ liệu của kỳ đã đủ chưa, theo từng chiều (Out / In).</summary>
    public Dictionary<string, MdCoverage> Coverage { get; set; } = new();
}

/// <summary>
/// Độ phủ dữ liệu của 1 kỳ, theo các đoạn ngày đã tra đủ HĐ (+ khoảng giữa HĐ sớm nhất và muộn nhất).
/// du = phủ mọi ngày của kỳ · thieu_dau_ky = chưa có dữ liệu ngày đầu kỳ · thieu_giua_ky = có khoảng trống trong kỳ ·
/// chua_het_ky = kỳ chưa kết thúc / chưa lấy tới cuối kỳ · khong_co = không có dữ liệu chiều này.
/// </summary>
public sealed class MdCoverage
{
    public DateOnly? DataFrom { get; set; }
    public DateOnly? DataTo { get; set; }
    public string Status { get; set; } = "";
}

public sealed class MdSourceCoverage
{
    public string Source { get; set; } = "";
    public int Invoices { get; set; }
    public int WithDetail { get; set; }
    public DateOnly? From { get; set; }
    public DateOnly? To { get; set; }
}

public sealed class MdReport
{
    public string Mst { get; set; } = "";
    public DateTime BuiltAt { get; set; }
    public DateOnly? From { get; set; }
    public DateOnly? To { get; set; }
    public int Invoices { get; set; }
    public int Lines { get; set; }
    public List<MdSourceCoverage> Sources { get; set; } = new();
    public SortedDictionary<string, int> Flags { get; set; } = new();
    public int ProductMapped { get; set; }
    public int ProductLines { get; set; }
    public List<string> Notes { get; set; } = new();
}

public sealed class MdBuildResult
{
    public List<MdLine> Lines { get; set; } = new();
    public List<MdPeriod> Periods { get; set; } = new();
    public MdReport Report { get; set; } = new();
}

public static class MasterDataBuilder
{
    /// <summary>
    /// Ngưỡng HĐ mua vào phải thanh toán không dùng tiền mặt để được khấu trừ. Luật GTGT 2024 (hiệu lực 1/7/2025): 5 triệu
    /// (trước đó 20 triệu) — chỉ dùng để gắn cờ; luật khấu trừ chính thức đặt ở tầng tờ khai, cần chuyên gia thuế xác nhận.
    /// </summary>
    public const decimal CashThresholdVnd = 5_000_000;
    const decimal Tolerance = 1_000;     // lệch ≤ 1.000đ coi như làm tròn

    public static string Month(DateOnly d) => d.ToString("yyyy-MM", CultureInfo.InvariantCulture);
    public static string Quarter(DateOnly d) => $"{d.Year}-Q{(d.Month - 1) / 3 + 1}";

    public static string PaymentKind(string? raw)
    {
        var s = TextNormalizer.Unaccent(raw).Replace(" ", "");
        if (s.Length == 0) return "";
        bool cash = s.Contains("tienmat") || System.Text.RegularExpressions.Regex.IsMatch(s, @"(^|[^a-z])tm($|[^a-z])");
        bool bank = s.Contains("chuyenkhoan") || s.Contains("nganhang") || System.Text.RegularExpressions.Regex.IsMatch(s, @"(^|[^a-z])ck($|[^a-z])");
        bool offset = s.Contains("cantru") || s.Contains("butru") || s.Contains("doitru");
        if (offset && !cash && !bank) return "can_tru";
        if (cash && bank) return "hon_hop";
        if (cash) return "tien_mat";
        if (bank) return "chuyen_khoan";
        return offset ? "hon_hop" : "khac";
    }

    /// <summary>Loại hóa đơn theo ký hiệu mẫu số (TT78/2021): 1 GTGT, 2 bán hàng, 3 bán tài sản công, 4 bán hàng dự trữ quốc gia, 5 tem / vé / thẻ, 6 phiếu xuất kho.</summary>
    public static string InvoiceType(string form) => form.Trim() is { Length: > 0 } f ? f[0] switch
    {
        '1' => "gtgt", '2' => "ban_hang", '3' => "ban_tai_san_cong", '4' => "ban_hang_dtqg", '5' => "tem_ve_the", '6' => "phieu_xuat_kho", _ => "",
    } : "";

    public static string PartnerType(InvoiceHeader h) =>
        h.PartnerIsIndividual ? "ca_nhan" : h.PartnerMst.Trim().Length == 0 ? "khong_mst" : PartnerBuilder.IsPersonalId(h.PartnerMst) ? "ca_nhan" : "to_chuc";

    static string KindCode(LineKind k) => k switch
    {
        Catalog.Core.LineKind.Promo => "khuyen_mai", Catalog.Core.LineKind.Discount => "chiet_khau",
        Catalog.Core.LineKind.Note => "ghi_chu", Catalog.Core.LineKind.Adjust => "dieu_chinh", _ => "hang_hoa",
    };

    /// <summary>Dựng master data từ hóa đơn (mọi nguồn) + danh mục sản phẩm (để gắn mã / nhóm / loại hàng; có thể null).</summary>
    /// <param name="fetched">Các đoạn ngày đã tra đủ HĐ của từng chiều (fetch_window) — để tính độ phủ kỳ chính xác; null = suy từ ngày HĐ.</param>
    public static MdBuildResult Build(string mst, IReadOnlyList<(InvoiceHeader h, string source)> invoices, CatalogSnapshot? catalog,
                                     IReadOnlyList<MdLabel>? labels = null,
                                     IReadOnlyDictionary<Direction, List<(DateOnly from, DateOnly to)>>? fetched = null)
    {
        var res = new MdBuildResult();
        var products = ProductIndex(catalog);
        // HĐ bị thay thế: khóa gốc → kỳ của HĐ thay thế.
        var replacedBy = invoices.Where(x => x.h.Option == 4 && !x.h.Cancelled && (x.h.RelatedKey ?? x.h.ReplacesKey) is { Length: > 0 })
                                 .GroupBy(x => (x.h.Direction, Key: x.h.RelatedKey ?? x.h.ReplacesKey!))
                                 .ToDictionary(g => g.Key, g => Month(g.Max(x => x.h.Date)));
        var byKey = invoices.GroupBy(x => (x.h.Direction, x.h.Key)).ToDictionary(g => g.Key, g => g.First().h);

        foreach (var (h, source) in invoices)
        {
            h.NormalizeLineNumbers();
            var month = Month(h.Date);
            string status = h.Cancelled ? MdStatus.Huy : h.Option switch
            {
                4 => MdStatus.ThayThe, 2 => MdStatus.DcTang, 3 => MdStatus.DcGiam, 1 => MdStatus.DcThongTin, _ => MdStatus.Goc,
            };
            var relKey = h.RelatedKey ?? h.ReplacesKey;
            string? relPeriod = h.RelatedDate is { } rd ? Month(rd)
                : relKey != null && byKey.TryGetValue((h.Direction, relKey), out var orig) ? Month(orig.Date) : null;
            var invFlags = new List<string>();
            if (status == MdStatus.Goc && replacedBy.TryGetValue((h.Direction, h.Key), out var replMonth))
            {
                status = MdStatus.BiThayThe;
                if (string.CompareOrdinal(replMonth, month) > 0) invFlags.Add(MdFlags.BiThayTheKySau);
            }
            if (status == MdStatus.ThayThe && relPeriod != null && string.CompareOrdinal(relPeriod, month) < 0) invFlags.Add(MdFlags.ThayTheKyTruoc);
            if (h.Currency.Length > 0 && !h.Currency.Equals("VND", StringComparison.OrdinalIgnoreCase)) invFlags.Add(MdFlags.NgoaiTe);
            var pay = PaymentKind(h.PaymentMethod);
            if (h.Direction == Direction.In && h.TotalVnd >= CashThresholdVnd && pay == "tien_mat") invFlags.Add(MdFlags.TienMatVuotNguong);

            MdLine Base(int lineNo) => new()
            {
                Mst = mst, Direction = h.Direction.ToString(), InvKey = h.Key, LineNo = lineNo, Source = source, InvDate = h.Date,
                PeriodMonth = month, PeriodQuarter = Quarter(h.Date), Form = h.Form, Serial = h.Serial, Number = h.Number,
                TaxAuthorityCode = h.TaxAuthorityCode, IssueKind = h.IssueKind, SignedDate = h.SignedDate, InvStatus = status,
                RelatedKey = relKey, RelatedPeriod = relPeriod, PartnerMst = h.PartnerMst, PartnerName = h.PartnerName, PartnerType = PartnerType(h),
                PaymentMethod = h.PaymentMethod, PaymentKind = pay, InvoiceTotalVnd = h.TotalVnd, HasDetail = h.Lines.Count > 0,
                Flags = new List<string>(invFlags), InvoiceType = InvoiceType(h.Form),
            };

            var lines = new List<MdLine>();
            if (h.Lines.Count == 0)
            {
                // HĐ chỉ có số tổng (HĐ đầu vào chưa lấy chi tiết): suy nhóm thuế suất từ tỉ lệ thuế / tiền nếu khớp 1 mức.
                var l = Base(0);
                l.LineKind = "tong_hd";
                l.AmountVnd = h.SubTotalVnd;
                l.VatVnd = h.VatVnd ?? 0;
                l.VatSource = h.VatVnd is null ? "khong" : "tong_hd";
                l.TaxCategory = InferCategory(h.SubTotalVnd, h.VatVnd);
                l.Flags.Add(MdFlags.KhongChiTiet);
                if (l.TaxCategory == TaxCategories.Other) l.Flags.Add(MdFlags.NhieuThueSuat);
                lines.Add(l);
            }
            else
            {
                foreach (var src in h.Lines)
                {
                    var l = Base(src.LineNo);
                    l.ItemCode = src.ItemCode; l.ItemName = src.ItemName; l.Unit = src.Unit;
                    l.Quantity = src.Quantity; l.UnitPriceVnd = src.UnitPriceVnd;
                    l.LineKind = KindCode(src.Kind); l.KindFromSource = src.KindFromSource;
                    l.TaxCategory = src.Kind == Catalog.Core.LineKind.Note ? "" : src.TaxCategory.Length > 0 ? src.TaxCategory : TaxCategories.FromRate(src.VatRate);
                    l.DiscountVnd = src.DiscountVnd;
                    // Chiết khấu thương mại luôn làm giảm doanh thu: tiền và thuế của dòng chiết khấu luôn âm (WinInvoice ghi số dương, HĐĐV ghi âm).
                    bool disc = src.Kind == Catalog.Core.LineKind.Discount;
                    l.AmountVnd = disc ? -Math.Abs(src.AmountVnd) : src.AmountVnd;
                    if (src.VatVnd is { } v) { l.VatVnd = disc ? -Math.Abs(v) : v; l.VatSource = "nguon"; }
                    else if (TaxCategories.Percent(l.TaxCategory) is { } p) { l.VatVnd = Math.Round(l.AmountVnd * p / 100, 0, MidpointRounding.AwayFromZero); l.VatSource = "tinh"; }
                    else if (l.TaxCategory == TaxCategories.Other && src.VatRate is { } r && r > 0) { l.VatVnd = Math.Round(l.AmountVnd * r / 100, 0, MidpointRounding.AwayFromZero); l.VatSource = "tinh"; }
                    else l.VatSource = "khong";
                    if (l.VatSource == "tinh" && l.VatVnd != 0) l.Flags.Add(MdFlags.ThueTinh);
                    // HĐ bán hàng (mẫu 2) vốn không ghi thuế GTGT → không phải thiếu thuế suất.
                    if (l.TaxCategory.Length == 0 && l.LineKind is "hang_hoa" or "khuyen_mai" && l.AmountVnd != 0 && l.InvoiceType != "ban_hang") l.Flags.Add(MdFlags.ThieuThueSuat);
                    if (l.TaxCategory == "8") l.ReducedVatVnd = Math.Round(l.AmountVnd * 0.02m, 0, MidpointRounding.AwayFromZero);
                    if (l.LineKind is "hang_hoa" or "khuyen_mai" && products.Count > 0)
                    {
                        var key = TextNormalizer.Key(src.ItemName) + "|" + TextNormalizer.NormalizeUnit(src.Unit);
                        if (products.TryGetValue(key, out var pinfo))
                            (l.ProductCode, l.ProductName, l.CategoryPath, l.ItemType) = pinfo;
                        else l.Flags.Add(MdFlags.KhongMaSp);
                    }
                    lines.Add(l);
                }
                // Đối chiếu tổng của HĐ (bỏ dòng ghi chú).
                var counted = lines.Where(l => l.LineKind != "ghi_chu").ToList();
                bool vatOff = h.VatVnd is { } hv && Math.Abs(counted.Sum(l => l.VatVnd) - hv) > Math.Max(Tolerance, Math.Abs(hv) * 0.005m);
                bool amtOff = h.SubTotalVnd != 0 && Math.Abs(counted.Sum(l => l.AmountVnd) - h.SubTotalVnd) > Math.Max(Tolerance, Math.Abs(h.SubTotalVnd) * 0.005m);
                foreach (var l in lines)
                {
                    if (vatOff) l.Flags.Add(MdFlags.LechThue);
                    if (amtOff) l.Flags.Add(MdFlags.LechTien);
                }
            }
            res.Lines.AddRange(lines);
        }

        TaxLabels.Apply(res.Lines, labels);
        res.Periods = Aggregate(mst, res.Lines, "thang", l => l.PeriodMonth).Concat(Aggregate(mst, res.Lines, "quy", l => l.PeriodQuarter)).ToList();
        // Độ phủ: ngày đã có dữ liệu của từng chiều = các đoạn ngày đã tra đủ (fetch_window) ∪ [HĐ sớm nhất, HĐ muộn nhất]
        // (cách lấy cũ lùi liên tục từ hôm nay nên khoảng giữa HĐ đầu và cuối là liên tục).
        foreach (var dir in new[] { Direction.Out, Direction.In })
        {
            var dates = invoices.Where(x => x.h.Direction == dir).Select(x => x.h.Date).ToList();
            var ranges = new List<(DateOnly from, DateOnly to)>();
            if (fetched != null && fetched.TryGetValue(dir, out var fr)) ranges.AddRange(fr);
            if (dates.Count > 0) ranges.Add((dates.Min(), dates.Max()));
            bool Covered(DateOnly d) => ranges.Any(x => d >= x.from && d <= x.to);
            foreach (var p in res.Periods)
            {
                var (start, end) = Bounds(p.Kind, p.Period);
                var cov = new MdCoverage();
                var days = Enumerable.Range(0, end.DayNumber - start.DayNumber + 1).Select(i => start.AddDays(i)).ToList();
                var covered = days.Where(Covered).ToList();
                if (covered.Count == 0) cov.Status = "khong_co";
                else
                {
                    cov.DataFrom = covered[0];
                    cov.DataTo = covered[^1];
                    var st = new List<string>();
                    if (!Covered(start)) st.Add("thieu_dau_ky");
                    if (covered.Count < days.Count(d => d >= covered[0] && d <= covered[^1])) st.Add("thieu_giua_ky");
                    if (!Covered(end)) st.Add("chua_het_ky");
                    cov.Status = st.Count == 0 ? "du" : string.Join(",", st);
                }
                p.Coverage[dir.ToString()] = cov;
            }
        }
        res.Report = Report(mst, invoices, res.Lines);
        return res;
    }

    /// <summary>Ngày đầu / cuối của kỳ "2026-11" hoặc "2026-Q4".</summary>
    public static (DateOnly start, DateOnly end) Bounds(string kind, string period)
    {
        int year = int.Parse(period[..4], CultureInfo.InvariantCulture);
        if (kind == "quy")
        {
            int q = period[^1] - '0';
            var s = new DateOnly(year, (q - 1) * 3 + 1, 1);
            return (s, s.AddMonths(3).AddDays(-1));
        }
        var m = new DateOnly(year, int.Parse(period[5..7], CultureInfo.InvariantCulture), 1);
        return (m, m.AddMonths(1).AddDays(-1));
    }

    /// <summary>Nhóm thuế suất của HĐ chỉ có số tổng: thuế / tiền khớp 10% · 8% · 5% (±0,2%); thuế = 0 → chưa rõ (có thể KCT / 0% / KKKNT).</summary>
    public static string InferCategory(decimal sub, decimal? vat)
    {
        if (vat is null || sub == 0) return "";
        if (vat == 0) return "";
        var ratio = vat.Value / sub;
        foreach (var r in new[] { 0.10m, 0.08m, 0.05m })
            if (Math.Abs(ratio - r) <= 0.002m) return ((int)(r * 100)).ToString();
        return TaxCategories.Other;
    }

    /// <summary>Khóa mặt hàng (tên chuẩn hóa | ĐVT) → sản phẩm trong danh mục (kể cả sản phẩm tạm vắng).</summary>
    static Dictionary<string, (string code, string name, string path, string? type)> ProductIndex(CatalogSnapshot? s)
    {
        var map = new Dictionary<string, (string, string, string, string?)>();
        if (s is null) return map;
        foreach (var (node, _) in CatalogEditor.Walk(s.Categories))
        {
            var path = CatalogEditor.PathOf(s, node);
            foreach (var p in node.Products)
                foreach (var k in p.AliasKeys.Concat(p.Members.Select(m => m.Key)))
                    map.TryAdd(k, (p.Code, p.Name, path, string.IsNullOrEmpty(p.ItemType) ? null : p.ItemType));
        }
        foreach (var d in s.Dormant)
            foreach (var k in d.AliasKeys) map.TryAdd(k, (d.Code, d.Name, d.Path, null));
        return map;
    }

    /// <summary>Dòng được cộng vào tổng của kỳ: bỏ HĐ hủy, HĐ bị thay thế trong cùng kỳ, HĐ thay thế cho kỳ trước, dòng ghi chú.</summary>
    public static bool Counted(MdLine l) =>
        l.InvStatus != MdStatus.Huy && l.LineKind != "ghi_chu" && !l.Flags.Contains(MdFlags.ThayTheKyTruoc)
        && !(l.InvStatus == MdStatus.BiThayThe && !l.Flags.Contains(MdFlags.BiThayTheKySau));

    static IEnumerable<MdPeriod> Aggregate(string mst, List<MdLine> lines, string kind, Func<MdLine, string> periodOf)
    {
        foreach (var g in lines.GroupBy(periodOf).OrderBy(g => g.Key))
        {
            var p = new MdPeriod { Mst = mst, Kind = kind, Period = g.Key };
            foreach (var l in g)
            {
                var side = l.Direction == "Out" ? p.Out : p.In;
                foreach (var f in l.Flags) p.Flags[f] = p.Flags.GetValueOrDefault(f) + 1;
                if (l.InvStatus == MdStatus.Huy) { if (side.InvKeys.Add("huy:" + l.InvKey)) side.Cancelled++; continue; }
                if (l.Flags.Contains(MdFlags.ThayTheKyTruoc)) { side.ReplaceEarlierPeriod.Add(l); continue; }
                if (!Counted(l)) continue;
                side.InvKeys.Add(l.InvKey);
                side.PartnerKeys.Add(l.PartnerMst.Length > 0 ? l.PartnerMst : "ten:" + l.PartnerName);
                side.AmountVnd += l.AmountVnd;
                side.VatVnd += l.VatVnd;
                var cat = l.TaxCategory.Length > 0 ? l.TaxCategory : l.InvoiceType == "ban_hang" ? "HD_BAN_HANG" : "CHUA_RO";
                if (!side.ByTax.TryGetValue(cat, out var t)) side.ByTax[cat] = t = new MdMoney();
                t.Add(l);
                side.ReducedVatVnd += l.ReducedVatVnd;
                if (l.LineKind == "khuyen_mai") side.Promo.Add(l);
                if (l.LineKind == "chiet_khau") side.Discount.Add(l);
                if (l.InvStatus == MdStatus.DcTang) side.AdjustUp.Add(l);
                if (l.InvStatus == MdStatus.DcGiam) side.AdjustDown.Add(l);
                var type = l.LineKind == "chiet_khau" ? "chiet_khau" : !string.IsNullOrEmpty(l.ItemType) ? l.ItemType : l.LineKind == "tong_hd" ? "chua_co_chi_tiet" : "chua_xep";
                if (!side.ByItemType.TryGetValue(type, out var it)) side.ByItemType[type] = it = new MdMoney();
                it.Add(l);
                if (l.Direction == "In" && l.InvoiceTotalVnd >= CashThresholdVnd)
                {
                    if (l.PaymentKind == "tien_mat") side.CashOverThreshold.Add(l);
                    else if (l.PaymentKind is "" or "hon_hop" or "khac") side.PaymentUnclearOverThreshold.Add(l);
                }
                if (l.LineKind == "tong_hd") side.HeaderOnly.Add(l);
                // Nhãn nghiệp vụ
                if (l.Direction == "In" && l.Deductible.Length > 0)
                {
                    if (!side.Deductible.TryGetValue(l.Deductible, out var d)) side.Deductible[l.Deductible] = d = new MdMoney();
                    d.Add(l);
                    if (l.Deductible == Deductibles.Khong)
                    {
                        if (!side.NonDeductibleReasons.TryGetValue(l.DeductibleReason, out var nr)) side.NonDeductibleReasons[l.DeductibleReason] = nr = new MdMoney();
                        nr.Add(l);
                    }
                }
                if (l.Direction == "Out" && l.LineKind is "hang_hoa" or "khuyen_mai")
                {
                    var ind = l.IndustryGroup.Length > 0 ? l.IndustryGroup : "chua_gan";
                    if (!side.ByIndustry.TryGetValue(ind, out var bi)) side.ByIndustry[ind] = bi = new MdMoney();
                    bi.Add(l);
                }
                bool labelable = l.LineKind is "hang_hoa" or "khuyen_mai" or "tong_hd";
                var status = l.Direction == "In" ? l.PurposeStatus : l.IndustryStatus;
                if (labelable && status != "accepted") side.LabelPending.Add(l);
            }
            foreach (var side in new[] { p.Out, p.In })
            {
                side.Invoices = side.InvKeys.Count(k => !k.StartsWith("huy:"));
                side.Partners = side.PartnerKeys.Count;
            }
            // Tỷ lệ phân bổ thuế đầu vào dùng chung theo doanh thu của kỳ; thuế ước tính được khấu trừ (bản nháp).
            decimal taxable = p.Out.ByTax.Where(kv => kv.Key is "10" or "8" or "5" or "0").Sum(kv => kv.Value.AmountVnd);
            decimal nonTaxable = p.Out.ByTax.TryGetValue(TaxCategories.Kct, out var kct) ? kct.AmountVnd : 0;
            p.In.AllocationRatio = nonTaxable > 0 && taxable + nonTaxable > 0 ? Math.Round(taxable / (taxable + nonTaxable), 4) : 1;
            decimal Vat(string k) => p.In.Deductible.TryGetValue(k, out var m) ? m.VatVnd : 0;
            p.In.VatDeductibleEstimateVnd = Vat(Deductibles.Co) + Vat(Deductibles.CoDieuKien)
                                            + Math.Round(Vat(Deductibles.MotPhan) * p.In.AllocationRatio, 0, MidpointRounding.AwayFromZero);
            yield return p;
        }
    }

    static MdReport Report(string mst, IReadOnlyList<(InvoiceHeader h, string source)> invoices, List<MdLine> lines)
    {
        var r = new MdReport
        {
            Mst = mst, BuiltAt = DateTime.Now, Invoices = invoices.Count, Lines = lines.Count,
            From = invoices.Count > 0 ? invoices.Min(x => x.h.Date) : null, To = invoices.Count > 0 ? invoices.Max(x => x.h.Date) : null,
            Sources = invoices.GroupBy(x => x.source).Select(g => new MdSourceCoverage
            {
                Source = g.Key, Invoices = g.Count(), WithDetail = g.Count(x => x.h.Lines.Count > 0), From = g.Min(x => x.h.Date), To = g.Max(x => x.h.Date),
            }).OrderBy(s => s.Source).ToList(),
            ProductLines = lines.Count(l => l.LineKind is "hang_hoa" or "khuyen_mai"),
            ProductMapped = lines.Count(l => l.ProductCode != null),
        };
        foreach (var f in lines.SelectMany(l => l.Flags)) r.Flags[f] = r.Flags.GetValueOrDefault(f) + 1;
        foreach (var s in r.Sources.Where(s => s.WithDetail < s.Invoices))
            r.Notes.Add($"{s.Source}: {s.Invoices - s.WithDetail}/{s.Invoices} HĐ chưa có chi tiết dòng — chỉ có số tổng (thuế suất suy từ tỉ lệ thuế / tiền).");
        r.Notes.Add("Master data chỉ đầy đủ trong khoảng ngày đã lấy hóa đơn của từng nguồn (xem Sources). Muốn dùng cho tờ khai phải lấy đủ HĐ của cả kỳ.");
        return r;
    }
}
