using System.Text.Json.Serialization;

namespace Catalog.Core;

/// <summary>Out = hóa đơn bán ra (đầu ra), In = hóa đơn mua vào (đầu vào).</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum Direction { Out, In }

/// <summary>Loại dòng hàng. Chỉ Goods và Promo tạo sản phẩm.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum LineKind { Goods, Promo, Discount, Note, Adjust }

// ------------------------------------------------------------------------------------------------
// Dữ liệu vào đã chuẩn hóa: mọi nguồn (WinInvoice đầu ra, TCT đầu vào qua HĐĐV) map về đây.
// Prompt và tool của AI chỉ thấy model này nên đổi nguồn không phải sửa prompt.
// ------------------------------------------------------------------------------------------------

public sealed class InvoiceHeader
{
    /// <summary>Khóa hóa đơn: MST người bán | mẫu số | ký hiệu | số.</summary>
    public string Key { get; set; } = "";
    public Direction Direction { get; set; }
    /// <summary>MST doanh nghiệp đang tạo danh mục.</summary>
    public string OwnerMst { get; set; } = "";
    public DateOnly Date { get; set; }
    public string Form { get; set; } = "";
    public string Serial { get; set; } = "";
    public string Number { get; set; } = "";
    /// <summary>0 thường · 1 điều chỉnh thông tin · 2 điều chỉnh tăng · 3 điều chỉnh giảm · 4 thay thế.</summary>
    public int Option { get; set; }
    public bool Cancelled { get; set; }
    /// <summary>Khóa hóa đơn gốc bị hóa đơn này thay thế (Option = 4).</summary>
    public string? ReplacesKey { get; set; }
    /// <summary>Người mua (HĐ ra) hoặc người bán (HĐ vào).</summary>
    public string PartnerMst { get; set; } = "";
    public string PartnerName { get; set; } = "";
    public string PartnerAddress { get; set; } = "";
    public bool PartnerIsIndividual { get; set; }
    public decimal SubTotalVnd { get; set; }
    public decimal TotalVnd { get; set; }
    /// <summary>Mã truy ngược về nguồn (oid WinInvoice / bộ 4 khóa HĐĐV).</summary>
    public string SourceRef { get; set; } = "";
    public List<InvoiceLine> Lines { get; set; } = new();

    // ---- Field thuế / thanh toán giữ lại cho Master Data (docs/05_master-data.md) ----
    /// <summary>Tổng tiền thuế GTGT ghi trên HĐ (VND). null = nguồn không trả.</summary>
    public decimal? VatVnd { get; set; }
    /// <summary>Tổng chiết khấu thương mại ghi trên HĐ (VND). null = nguồn không trả.</summary>
    public decimal? DiscountVnd { get; set; }
    /// <summary>Hình thức thanh toán ghi trên HĐ, nguyên văn (VD "TM/CK", "Chuyển khoản").</summary>
    public string PaymentMethod { get; set; } = "";
    /// <summary>Đơn vị tiền tệ trên HĐ ("" = VND). Mọi số tiền trong model đã quy đổi VND theo ExchangeRate.</summary>
    public string Currency { get; set; } = "";
    public decimal ExchangeRate { get; set; } = 1;
    /// <summary>Mã của cơ quan thuế (HĐ có mã).</summary>
    public string TaxAuthorityCode { get; set; } = "";
    public DateOnly? SignedDate { get; set; }
    /// <summary>co_ma · khong_ma · mtt (khởi tạo từ máy tính tiền) · "" chưa rõ.</summary>
    public string IssueKind { get; set; } = "";
    /// <summary>Khóa HĐ gốc bị HĐ này điều chỉnh / thay thế (Option 1–4).</summary>
    public string? RelatedKey { get; set; }
    /// <summary>Ngày lập của HĐ gốc bị điều chỉnh / thay thế.</summary>
    public DateOnly? RelatedDate { get; set; }

    [JsonIgnore] public bool IsAdjustment => Option is 1 or 2 or 3;

    /// <summary>
    /// Số thứ tự dòng trùng / thiếu (VD HĐ máy tính tiền ghi stt = 1 cho mọi dòng) → đánh lại 1..n theo thứ tự trên HĐ,
    /// để khi lưu (khóa inv_key + line_no) không bị mất dòng.
    /// </summary>
    public void NormalizeLineNumbers()
    {
        if (Lines.All(l => l.LineNo > 0) && Lines.Select(l => l.LineNo).Distinct().Count() == Lines.Count) return;
        for (int i = 0; i < Lines.Count; i++) Lines[i].LineNo = i + 1;
    }
}

public sealed class InvoiceLine
{
    public int LineNo { get; set; }
    public string ItemCode { get; set; } = "";
    public string ItemName { get; set; } = "";
    public string Unit { get; set; } = "";
    public decimal Quantity { get; set; }
    public decimal UnitPriceVnd { get; set; }
    public decimal AmountVnd { get; set; }
    /// <summary>Thuế suất % (0, 5, 8, 10…); -1 = không chịu thuế (KCT), -2 = không kê khai, tính nộp (KKKNT); null = không ghi.</summary>
    public decimal? VatRate { get; set; }
    public LineKind Kind { get; set; } = LineKind.Goods;
    /// <summary>true = loại dòng lấy từ cờ của nguồn (itemPromo/isDscnItem/tchat...); false = đoán theo tên và giá.</summary>
    public bool KindFromSource { get; set; }
    /// <summary>Nhóm thuế suất: "10", "8", "5", "0", "KCT", "KKKNT", "KHAC" (mức khác), "" (không ghi) — xem TaxCategories.</summary>
    public string TaxCategory { get; set; } = "";
    /// <summary>Tiền thuế GTGT của dòng ghi trên HĐ (VND, cùng dấu với tiền hàng). null = nguồn không ghi.</summary>
    public decimal? VatVnd { get; set; }
    /// <summary>Tiền chiết khấu của dòng (VND). null = nguồn không ghi.</summary>
    public decimal? DiscountVnd { get; set; }
}

/// <summary>Nhóm thuế suất chuẩn hóa từ mọi nguồn (WinInvoice: số / -1 / -2; HĐĐV: chữ "10%", "KCT", "KKKNT"…).</summary>
public static class TaxCategories
{
    public const string Kct = "KCT", Kkknt = "KKKNT", Other = "KHAC", None = "";
    public static readonly string[] All = { "10", "8", "5", "0", Kct, Kkknt, Other, None };

    /// <summary>Từ thuế suất dạng số (%; nhận cả dạng 0,1 = 10%). -1 → KCT, -2 → KKKNT.</summary>
    public static string FromRate(decimal? rate)
    {
        if (rate is null) return None;
        var r = rate.Value;
        if (r == -1) return Kct;
        if (r == -2) return Kkknt;
        if (r > 0 && r < 1) r *= 100;
        r = Math.Round(r, 2);
        return r is 0 or 5 or 8 or 10 ? ((int)r).ToString() : Other;
    }

    /// <summary>Từ nhãn chữ (VD "10%", "KCT", "KKKNT", "KHAC:3.5%"); nhãn trống thì dùng thuế suất số.</summary>
    public static string FromLabel(string? label, decimal? rate)
    {
        var s = (label ?? "").Trim().ToUpperInvariant().Replace(" ", "");
        if (s.Length == 0) return FromRate(rate);
        if (s.Contains("KKKNT")) return Kkknt;
        if (s.Contains("KCT")) return Kct;
        if (s.StartsWith("KHAC")) return Other;
        return decimal.TryParse(s.TrimEnd('%').Replace(',', '.'), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var d)
            ? FromRate(d) : Other;
    }

    /// <summary>Nhãn hiển thị của thuế suất dạng số: -1 → "KCT", -2 → "KKKNT", còn lại "8%", "10%".</summary>
    public static string Label(decimal v) =>
        v == -1 ? Kct : v == -2 ? Kkknt : v.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + "%";

    /// <summary>Thuế suất (phần trăm) của nhóm; null = nhóm không tính thuế (KCT, KKKNT, không ghi, khác).</summary>
    public static decimal? Percent(string cat) => cat switch { "10" => 10, "8" => 8, "5" => 5, "0" => 0, _ => null };
}

public sealed class CompanyProfile
{
    public string Mst { get; set; } = "";
    public string Name { get; set; } = "";
    public string Address { get; set; } = "";
    public string? Industry { get; set; }
}

// ------------------------------------------------------------------------------------------------
// Nhóm mặt hàng sau khi gom trùng bằng code — đây là thứ được gửi cho AI (không gửi hóa đơn thô).
// ------------------------------------------------------------------------------------------------

public sealed class NameVariant
{
    public string Name { get; set; } = "";
    public int Count { get; set; }
}

public sealed class ItemGroup
{
    public string Id { get; set; } = "";
    public string Key { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string Unit { get; set; } = "";
    public List<string> Codes { get; set; } = new();
    public List<NameVariant> Variants { get; set; } = new();
    public bool Sold { get; set; }
    public bool Purchased { get; set; }
    public int LineCount { get; set; }
    public int InvoiceCount { get; set; }
    public int PromoCount { get; set; }
    public int PartnerCount { get; set; }
    public decimal TotalQty { get; set; }
    public decimal TotalAmountVnd { get; set; }
    public decimal MinPrice { get; set; }
    public decimal MaxPrice { get; set; }
    public decimal AvgPrice { get; set; }
    public List<decimal> VatRates { get; set; } = new();
    public DateOnly FirstDate { get; set; }
    public DateOnly LastDate { get; set; }

    [JsonIgnore] public string DirectionLabel => Sold && Purchased ? "ra+vào" : Sold ? "ra" : "vào";
}

/// <summary>1 dòng hàng đã gán vào nhóm — dùng để tính "đối tác giao dịch sản phẩm nào".</summary>
public sealed class LineRef
{
    public string GroupId { get; set; } = "";
    public string PartnerKey { get; set; } = "";
    public Direction Direction { get; set; }
    public decimal AmountVnd { get; set; }
}

// ------------------------------------------------------------------------------------------------
// Kết quả: danh mục sản phẩm (cây) + danh mục đối tác.
// ------------------------------------------------------------------------------------------------

public sealed class CategoryNode
{
    /// <summary>Id nội bộ do AI đặt (C01, C01.02, N1...).</summary>
    public string Id { get; set; } = "";
    /// <summary>Mã sinh bằng code, ổn định để hiển thị (DV, DV.PDT).</summary>
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public int Level { get; set; }
    public string? Description { get; set; }
    public int TotalProducts { get; set; }
    public List<CategoryNode> Children { get; set; } = new();
    public List<Product> Products { get; set; } = new();
}

public sealed class Product
{
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public string Unit { get; set; } = "";
    public string ItemType { get; set; } = "";
    public string ItemTypeLabel { get; set; } = "";
    public Dictionary<string, string> Attributes { get; set; } = new();
    public bool Sold { get; set; }
    public bool Purchased { get; set; }
    public List<string> ItemCodes { get; set; } = new();
    public List<NameVariant> RawNames { get; set; } = new();
    public int InvoiceCount { get; set; }
    public int PromoCount { get; set; }
    public decimal TotalQty { get; set; }
    public decimal TotalAmountVnd { get; set; }
    public decimal MinPrice { get; set; }
    public decimal MaxPrice { get; set; }
    public decimal AvgPrice { get; set; }
    public List<decimal> VatRates { get; set; } = new();
    public DateOnly FirstDate { get; set; }
    public DateOnly LastDate { get; set; }
    public double Confidence { get; set; }
    public bool NeedsReview { get; set; }
    public string? Note { get; set; }
    public List<string> SourceGroupIds { get; set; } = new();
    /// <summary>Khóa nhóm mặt hàng (tên chuẩn hóa|ĐVT) thuộc sản phẩm này — dùng để nhận lại sản phẩm ở lần tạo sau (giữ mã, giữ chỉnh sửa).</summary>
    public List<string> AliasKeys { get; set; } = new();
    /// <summary>Tên do người dùng đặt — lần tạo sau không để AI ghi đè.</summary>
    public bool NameLocked { get; set; }
    /// <summary>Nhóm do người dùng chọn (chuyển nhóm) — lần tạo sau giữ nguyên.</summary>
    public bool CategoryLocked { get; set; }
    /// <summary>Gộp thủ công từ nhiều sản phẩm.</summary>
    public bool UserMerged { get; set; }
    /// <summary>Các mặt hàng (nhóm dòng hóa đơn) tạo nên sản phẩm — để tách lại khi người dùng muốn để chi tiết.</summary>
    public List<ProductMember> Members { get; set; } = new();
}

/// <summary>1 mặt hàng thành phần của sản phẩm (số liệu riêng, tên chuẩn riêng do AI đặt trước khi gộp).</summary>
public sealed class ProductMember
{
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public string Unit { get; set; } = "";
    public string ItemType { get; set; } = "";
    public Dictionary<string, string> Attributes { get; set; } = new();
    public List<string> Codes { get; set; } = new();
    public List<NameVariant> Variants { get; set; } = new();
    public bool Sold { get; set; }
    public bool Purchased { get; set; }
    public int InvoiceCount { get; set; }
    public int PromoCount { get; set; }
    public decimal TotalQty { get; set; }
    public decimal TotalAmountVnd { get; set; }
    public decimal MinPrice { get; set; }
    public decimal MaxPrice { get; set; }
    public decimal AvgPrice { get; set; }
    public List<decimal> VatRates { get; set; } = new();
    public DateOnly FirstDate { get; set; }
    public DateOnly LastDate { get; set; }
}

/// <summary>Sản phẩm tạm vắng (không có trong kỳ dữ liệu lần tạo này) — vẫn giữ mã, tên, nhóm, khóa.</summary>
public sealed class DormantProduct
{
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public string Unit { get; set; } = "";
    public string Path { get; set; } = "";
    public List<string> AliasKeys { get; set; } = new();
    public bool NameLocked { get; set; }
    public bool CategoryLocked { get; set; }
    public bool UserMerged { get; set; }
    public DateOnly LastDate { get; set; }
}

/// <summary>Người dùng tách sản phẩm (muốn để chi tiết): các khóa bên A không được gộp với các khóa bên B ở lần tạo sau.</summary>
public sealed class KeepApartRule
{
    public List<string> KeysA { get; set; } = new();
    public List<string> KeysB { get; set; } = new();
    public string NameA { get; set; } = "";
    public string NameB { get; set; } = "";
    public DateTime At { get; set; }
}

/// <summary>Quy tắc nhóm do người dùng tạo (đổi tên / gộp nhóm) — áp lại ở mỗi lần tạo danh mục sau.</summary>
public sealed class CategoryRule
{
    /// <summary>rename | merge</summary>
    public string Op { get; set; } = "";
    /// <summary>Đường dẫn nhóm nguồn theo tên, VD "Dịch vụ đường truyền T-VAN > Đường truyền T-VAN theo năm".</summary>
    public string SourcePath { get; set; } = "";
    public string? NewName { get; set; }
    public string? TargetPath { get; set; }
    public DateTime At { get; set; }
}

/// <summary>
/// 1 thao tác sửa / duyệt của người dùng — có cấu trúc để tổng hợp thành "thói quen" (HITL preference learning),
/// không chỉ là chuỗi hiển thị.
/// </summary>
public sealed class EditEntry
{
    /// <summary>Định danh ổn định (bảng edit_event). Bản ghi cũ chưa có Id thì sinh tất định từ nội dung — xem EnsureId.</summary>
    public string Id { get; set; } = "";
    /// <summary>Thao tác hoàn tác: Id của thao tác bị hoàn tác.</summary>
    public string? UndoneId { get; set; }
    public DateTime At { get; set; }
    /// <summary>merge_products | move_products | rename_product | split_product | merge_categories | rename_category | undo</summary>
    public string Op { get; set; } = "";
    public string Action { get; set; } = "";
    public string Detail { get; set; } = "";
    public string? User { get; set; }
    /// <summary>Đối tượng bị sửa (sản phẩm / nhóm nguồn).</summary>
    public List<EditItem> Items { get; set; } = new();
    public string? ResultCode { get; set; }
    public string? ResultName { get; set; }
    public string? ResultPath { get; set; }
}

public sealed class EditItem
{
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public List<string> Keys { get; set; } = new();
    public Dictionary<string, string> Attributes { get; set; } = new();
}

/// <summary>1 thay đổi hệ thống tự áp cần kế toán xem: tự gộp theo thói quen, AI xếp vào sản phẩm có sẵn, AI tạo sản phẩm mới.</summary>
public sealed class ReviewItem
{
    public string Id { get; set; } = "";
    public DateTime At { get; set; }
    /// <summary>habit (tự gộp theo thói quen) · ai-existing (AI xếp vào sản phẩm có sẵn) · ai-new (AI tạo sản phẩm mới)</summary>
    public string Kind { get; set; } = "";
    /// <summary>pending · accepted · rejected</summary>
    public string Status { get; set; } = "pending";
    /// <summary>generate (tạo danh mục) · incremental (cập nhật hóa đơn mới)</summary>
    public string Source { get; set; } = "";
    public string ProductCode { get; set; } = "";
    public string ProductName { get; set; } = "";
    public string? CategoryPath { get; set; }
    /// <summary>Tên mặt hàng trên hóa đơn.</summary>
    public string ItemName { get; set; } = "";
    /// <summary>Khóa mặt hàng (thành phần) được gắn vào sản phẩm — dùng để tách ra khi không đồng ý.</summary>
    public string? MemberKey { get; set; }
    public int InvoiceCount { get; set; }
    public decimal AmountVnd { get; set; }
    /// <summary>Căn cứ: dòng thói quen (kèm người sửa, thời điểm) hoặc ghi chú của AI.</summary>
    public string? Evidence { get; set; }
    public string? EvidenceUser { get; set; }
    public DateTime? EvidenceAt { get; set; }
    public double Confidence { get; set; }
    public DateTime? DecidedAt { get; set; }
    public string? DecidedBy { get; set; }
}

/// <summary>Thống kê 1 lần cập nhật hóa đơn mới: bao nhiêu mặt hàng tự khớp, bao nhiêu phải hỏi AI.</summary>
public sealed class MappingRun
{
    public DateTime At { get; set; }
    public string Source { get; set; } = "";
    public int NewInvoices { get; set; }
    public int Items { get; set; }
    /// <summary>Khớp mã cũ theo khóa mặt hàng (đã gặp).</summary>
    public int Alias { get; set; }
    /// <summary>Khớp theo tên đã biết.</summary>
    public int Name { get; set; }
    /// <summary>Tự gộp theo thói quen (biến thể mới của sản phẩm đã gộp tay).</summary>
    public int Habit { get; set; }
    /// <summary>Sản phẩm tạm vắng quay lại (giữ mã cũ).</summary>
    public int Revived { get; set; }
    public int AiExisting { get; set; }
    public int AiNew { get; set; }
    public int NotProduct { get; set; }
    /// <summary>Tỉ lệ mặt hàng tự xử lý không cần AI / không cần duyệt (%).</summary>
    public double AutoRate { get; set; }
}

public static class PartnerRoles
{
    public const string Customer = "KhachHang";
    public const string Supplier = "NhaCungCap";
    public const string Both = "CaHai";
}

public sealed class PartnerProduct
{
    public string ProductCode { get; set; } = "";
    public string ProductName { get; set; } = "";
    public Direction Direction { get; set; }
    public decimal AmountVnd { get; set; }
}

public sealed class Partner
{
    /// <summary>MST 10 số (chi nhánh gom về MST mẹ) hoặc KHACH_LE.</summary>
    public string Key { get; set; } = "";
    public string Mst { get; set; } = "";
    /// <summary>Tên lấy từ hóa đơn gần nhất.</summary>
    public string Name { get; set; } = "";
    public string Address { get; set; } = "";
    public bool IsIndividualGroup { get; set; }
    public string Role { get; set; } = "";
    public List<string> BranchMsts { get; set; } = new();
    public int InvoiceCountOut { get; set; }
    public int InvoiceCountIn { get; set; }
    public decimal AmountOutVnd { get; set; }
    public decimal AmountInVnd { get; set; }
    public DateOnly FirstDate { get; set; }
    public DateOnly LastDate { get; set; }
    /// <summary>A/B/C theo giá trị giao dịch (Pareto 80/15/5).</summary>
    public string Rank { get; set; } = "";
    public string? Segment { get; set; }
    public string? Industry { get; set; }
    public double? SegmentConfidence { get; set; }
    public List<PartnerProduct> TopProducts { get; set; } = new();
    /// <summary>HoaDon = thông tin lấy từ hóa đơn; TraCuuMst = đã bấm làm mới (tra cứu MST).</summary>
    public string InfoSource { get; set; } = "HoaDon";
    public DateTime? RefreshedAt { get; set; }
    public string? OfficialName { get; set; }
    public string? OfficialAddress { get; set; }
    public string? MstStatus { get; set; }
    public string? MstStatusCode { get; set; }
    /// <summary>Mức rủi ro theo trạng thái MST: none | warning | high | unknown (tracuu_mst_v26).</summary>
    public string? MstRisk { get; set; }
    public string? TaxOffice { get; set; }
    public string? RefreshError { get; set; }
}

public sealed class CatalogStats
{
    public DateOnly? From { get; set; }
    public DateOnly? To { get; set; }
    public int OutputInvoices { get; set; }
    public int InputInvoices { get; set; }
    public int DroppedInvoices { get; set; }
    public int AdjustmentInvoices { get; set; }
    public int Lines { get; set; }
    public int ExcludedLines { get; set; }
    public int ItemGroups { get; set; }
    public int Products { get; set; }
    public int NotProducts { get; set; }
    public int Categories { get; set; }
    public int Partners { get; set; }
    public int NeedsReview { get; set; }
    public int AiCalls { get; set; }
    public long PromptTokens { get; set; }
    public long CompletionTokens { get; set; }
    public double DurationSeconds { get; set; }
}

public sealed class CatalogSnapshot
{
    public string Mst { get; set; } = "";
    public string CompanyName { get; set; } = "";
    public DateTime GeneratedAt { get; set; }
    public string AiEngine { get; set; } = "";
    public string? BusinessSummary { get; set; }
    public CatalogStats Stats { get; set; } = new();
    public List<CategoryNode> Categories { get; set; } = new();
    public List<Partner> Partners { get; set; } = new();
    public List<string> Warnings { get; set; } = new();
    /// <summary>Quy tắc nhóm của người dùng (áp lại khi tạo lại danh mục).</summary>
    public List<CategoryRule> CategoryRules { get; set; } = new();
    /// <summary>Các cặp người dùng đã tách (để chi tiết) — lần tạo sau không gộp lại.</summary>
    public List<KeepApartRule> KeepApart { get; set; } = new();
    /// <summary>Sản phẩm đã có mã nhưng vắng mặt trong kỳ dữ liệu lần này — giữ để khi quay lại vẫn nhận đúng mã cũ.</summary>
    public List<DormantProduct> Dormant { get; set; } = new();
    /// <summary>Mã đã từng cấp nhưng không còn dùng (bị gộp vào mã khác) — không bao giờ cấp lại.</summary>
    public List<string> RetiredCodes { get; set; } = new();
    /// <summary>Khóa các HĐ đã đưa vào danh mục — "Cập nhật hóa đơn mới" chỉ xử lý HĐ chưa có ở đây.</summary>
    public List<string> ProcessedInvoices { get; set; } = new();
    /// <summary>Thay đổi hệ thống tự áp (theo thói quen / AI xếp) chờ kế toán duyệt, và lịch sử đã duyệt.</summary>
    public List<ReviewItem> Reviews { get; set; } = new();
    /// <summary>Thống kê từng lần cập nhật hóa đơn mới — đo tỉ lệ tự động qua các kỳ.</summary>
    public List<MappingRun> MappingRuns { get; set; } = new();
    /// <summary>Lần thay đổi dữ liệu gần nhất do hệ thống (generate | incremental).</summary>
    public DateTime? UpdatedAt { get; set; }
    public string? UpdateKind { get; set; }
    /// <summary>Nhật ký chỉnh sửa thủ công.</summary>
    public List<EditEntry> Edits { get; set; } = new();
}

public static class ItemTypes
{
    public static readonly string[] All =
        { "hang_hoa", "thanh_pham", "nguyen_vat_lieu", "cong_cu_dung_cu", "tai_san_co_dinh", "dich_vu", "chi_phi", "khac" };

    public static string Label(string? t) => t switch
    {
        "hang_hoa" => "Hàng hóa (156)",
        "thanh_pham" => "Thành phẩm (155)",
        "nguyen_vat_lieu" => "Nguyên vật liệu (152)",
        "cong_cu_dung_cu" => "Công cụ dụng cụ (153)",
        "tai_san_co_dinh" => "Tài sản cố định (211)",
        "dich_vu" => "Dịch vụ",
        "chi_phi" => "Chi phí",
        _ => "Khác",
    };

    public static string Normalize(string? t) => All.Contains(t ?? "") ? t! : "khac";
}
