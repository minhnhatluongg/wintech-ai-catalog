using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Catalog.Core;

/// <summary>
/// Chuẩn hóa tên hàng bằng luật (không AI). Nguyên tắc: chỉ bỏ phần CHẮC CHẮN là nhiễu;
/// thuộc tính phân biệt sản phẩm (quy cách, thời hạn gói "1 năm", quy mô "3000 tờ") phải giữ nguyên.
/// </summary>
public static class TextNormalizer
{
    static readonly Regex Spaces = new(@"\s+", RegexOptions.Compiled);

    // Dấu hiệu hàng tặng/khuyến mại trong tên. "(miễn phí token)" KHÔNG phải dấu hiệu tặng (là mô tả sản phẩm có tính tiền).
    static readonly Regex PromoMarkers = new(
        @"\(\s*[^()]*không\s+thu\s+tiền[^()]*\)?" +       // (Hàng không thu tiền), ( 2 tháng - Hàng tặng không thu tiền)
        @"|\(\s*hàng\s+không\s+thu\b[^()]*$" +             // bị cắt cụt: "(Hàng không thu"
        @"|^\s*km\s*[:\-]\s*" +                            // KM: ...
        @"|\(\s*hàng\s+(khuyến\s+mại|khuyến\s+mãi|tặng)\s*\)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    // Hậu tố nhà cung cấp: "(NCC: Wintech Solution)" hoặc nằm giữa ngoặc "(phần mềm NexERP, NCC: LOT)".
    static readonly Regex SupplierSuffix = new(@"\(\s*ncc\s*:[^)]*\)?|[,;]\s*ncc\s*:[^)]*(?=\))", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    // Mã nội bộ gắn trong ngoặc, có dấu gạch dưới: "(NEX_TT)", "(NEXTD_NEXNOW)", "(NEXTT_NE" (bị cắt).
    // Chỉ bỏ khi có "_" để không đụng quy cách thật như "(PCB40)", "(XP-Q807K)".
    static readonly Regex InternalCode = new(@"\(\s*[A-Za-z0-9]*_[A-Za-z0-9_]*\s*(\)|$)", RegexOptions.Compiled);
    static readonly Regex ParenSpaces = new(@"\(\s+|\s+\)", RegexOptions.Compiled);

    // Kỳ / ngày tháng gắn theo từng hóa đơn: "tháng 10/2026", "kỳ 10/2026", "từ ngày 01/10/2026 đến ngày 31/10/2026", "quý 3/2026", "năm 2026".
    // Không đụng tới thời hạn gói kiểu "1 năm", "2 tháng" (không có năm dương lịch đi kèm).
    static readonly Regex Periods = new(
        @"(từ\s+ngày\s+)?\b\d{1,2}/\d{1,2}/\d{2,4}(\s*(đến|-|–)\s*(ngày\s+)?\d{1,2}/\d{1,2}/\d{2,4})?" +
        @"|\b(tháng|kỳ|kì)\s*\d{1,2}\s*[/\-.]\s*\d{4}" +
        @"|\bquý\s*([1-4]|i{1,3}|iv)\s*[/\-.]?\s*\d{4}" +
        @"|\bnăm\s+20\d{2}\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    static readonly char[] TrimChars = { ' ', '-', '–', '.', ',', ';', ':', '/', '+' };

    public static string Nfc(string? s) => (s ?? "").Normalize(NormalizationForm.FormC);

    /// <summary>NFC + gom khoảng trắng + trim.</summary>
    public static string Basic(string? s) => Spaces.Replace(Nfc(s), " ").Trim();

    public static bool HasPromoMarker(string? raw) => PromoMarkers.IsMatch(Basic(raw));

    /// <summary>Tên đã bỏ nhiễu, giữ nguyên chữ hoa/thường để hiển thị.</summary>
    public static string CleanDisplay(string? raw)
    {
        var s = Basic(raw);
        s = PromoMarkers.Replace(s, " ");
        s = SupplierSuffix.Replace(s, " ");
        s = InternalCode.Replace(s, " ");
        s = Periods.Replace(s, " ");
        s = ParenSpaces.Replace(s, m => m.Value.Trim());
        s = s.Replace("()", " ");
        s = Spaces.Replace(s, " ").Trim().Trim(TrimChars).Trim();
        return s;
    }

    /// <summary>Khóa gom trùng: tên sạch, chữ thường.</summary>
    public static string Key(string? raw) => CleanDisplay(raw).ToLowerInvariant();

    public static string NormalizeUnit(string? u) => Basic(u).ToLowerInvariant().Trim('.', ' ');

    /// <summary>Bỏ dấu tiếng Việt (đ → d), chữ thường — dùng cho so khớp gần đúng và sinh mã.</summary>
    public static string Unaccent(string? s)
    {
        var lower = Basic(s).ToLowerInvariant().Replace('đ', 'd');
        var d = lower.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(d.Length);
        foreach (var c in d)
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(c);
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }

    /// <summary>Làm sạch chuỗi trước khi đưa vào bảng TSV gửi AI (bỏ tab, xuống dòng, ký tự |).</summary>
    public static string Cell(string? s, int max = 160)
    {
        var t = Basic(s).Replace('\t', ' ').Replace('|', '/');
        return t.Length <= max ? t : t[..max] + "…";
    }
}
