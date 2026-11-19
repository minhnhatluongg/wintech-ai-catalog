namespace Catalog.Core;

// =================================================================================================
// NHÃN NGHIỆP VỤ CHO MASTER DATA (docs/05_master-data.md, mục 12)
// - AI gắn theo SẢN PHẨM (không theo từng dòng): mục đích mua vào, nhóm ngành bán ra → ít lượt gọi, nhất quán.
// - Kế toán duyệt / sửa; nhãn đã duyệt giữ qua các lần dựng lại (bảng aicat.md_label).
// - "Được khấu trừ" tính bằng LUẬT CODE từ mục đích + thuế suất + cờ thanh toán — AI không quyết định số thuế.
// =================================================================================================

public static class LabelKinds
{
    public const string Purpose = "purpose", Industry = "industry";
}

/// <summary>Mục đích sử dụng hàng hóa / dịch vụ mua vào.</summary>
public static class Purposes
{
    public const string SxkdChiuThue = "sxkd_chiu_thue", SxkdKhongChiuThue = "sxkd_khong_chiu_thue", DungChung = "dung_chung",
                        DuAnDauTu = "du_an_dau_tu", PhucLoi = "phuc_loi", KhongLienQuan = "khong_lien_quan";
    public static readonly string[] All = { SxkdChiuThue, SxkdKhongChiuThue, DungChung, DuAnDauTu, PhucLoi, KhongLienQuan };
    public static readonly Dictionary<string, string> Vi = new()
    {
        [SxkdChiuThue] = "Phục vụ SXKD chịu thuế GTGT", [SxkdKhongChiuThue] = "Phục vụ hoạt động không chịu thuế GTGT",
        [DungChung] = "Dùng chung (chịu thuế + không chịu thuế)", [DuAnDauTu] = "Dự án đầu tư",
        [PhucLoi] = "Phúc lợi cho người lao động", [KhongLienQuan] = "Không liên quan SXKD",
    };
}

/// <summary>Nhóm ngành của hàng bán ra — theo tỷ lệ % trên doanh thu của phương pháp trực tiếp (04/GTGT).</summary>
public static class Industries
{
    public const string PhanPhoi = "phan_phoi_hang_hoa", DichVu = "dich_vu", SanXuatVanTai = "san_xuat_van_tai", Khac = "khac";
    public static readonly string[] All = { PhanPhoi, DichVu, SanXuatVanTai, Khac };
    public static readonly Dictionary<string, string> Vi = new()
    {
        // % = tỷ lệ GTGT trên doanh thu khi kê khai theo PHƯƠNG PHÁP TRỰC TIẾP (04/GTGT) — KHÔNG phải thuế suất VAT trên hóa đơn.
        [PhanPhoi] = "Phân phối, cung cấp hàng hóa (PP trực tiếp: 1% doanh thu)", [DichVu] = "Dịch vụ, xây dựng không bao thầu NVL (PP trực tiếp: 5% doanh thu)",
        [SanXuatVanTai] = "Sản xuất, vận tải, dịch vụ gắn với hàng hóa, xây dựng có bao thầu NVL (PP trực tiếp: 3% doanh thu)",
        [Khac] = "Hoạt động kinh doanh khác (PP trực tiếp: 2% doanh thu)",
    };
}

/// <summary>Kết luận khấu trừ thuế GTGT đầu vào của 1 dòng (luật code).</summary>
public static class Deductibles
{
    public const string Co = "co", CoDieuKien = "co_dieu_kien", MotPhan = "mot_phan", Khong = "khong", CanXacNhan = "can_xac_nhan",
                        ChuaRo = "chua_ro", KhongApDung = "khong_ap_dung";
}

/// <summary>Nhãn của 1 sản phẩm / mặt hàng (lưu aicat.md_label).</summary>
public sealed class MdLabel
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string Mst { get; set; } = "";
    public string Kind { get; set; } = "";               // purpose | industry
    public string Key { get; set; } = "";                // sp:{mã SP} | mh:{tên chuẩn hóa|ĐVT} | ncc:{MST}
    public string Name { get; set; } = "";
    public string Direction { get; set; } = "";          // In | Out
    public string Value { get; set; } = "";
    public string Reason { get; set; } = "";
    public double Confidence { get; set; }
    public string Source { get; set; } = "";             // ai | heuristic | user
    public string Status { get; set; } = "pending";      // pending | accepted
    public string? DecidedBy { get; set; }
    public DateTime? DecidedAt { get; set; }
    public decimal AmountVnd { get; set; }               // giá trị giao dịch lúc gợi ý — để ưu tiên duyệt mục lớn
    public int Invoices { get; set; }
}

/// <summary>1 sản phẩm / mặt hàng cần gắn nhãn (gom từ các dòng master data).</summary>
public sealed class TaxLabelItem
{
    public string Key { get; set; } = "";
    public string Kind { get; set; } = "";
    public string Direction { get; set; } = "";
    public string Name { get; set; } = "";
    public string Unit { get; set; } = "";
    public string CategoryPath { get; set; } = "";
    public string ItemType { get; set; } = "";
    public decimal AmountVnd { get; set; }
    public int Invoices { get; set; }
    public List<string> Partners { get; set; } = new();
    public List<string> Samples { get; set; } = new();
}

public sealed class TaxLabelSuggestion
{
    public string Key { get; set; } = "";
    public string Kind { get; set; } = "";
    public string Value { get; set; } = "";
    public double Confidence { get; set; }
    public string Reason { get; set; } = "";
}

/// <summary>Bộ gắn nhãn (LLM hoặc luật từ khóa).</summary>
public interface ITaxLabeler
{
    string Name { get; }
    Task<List<TaxLabelSuggestion>> SuggestAsync(string businessSummary, bool hasNonTaxableRevenue, IReadOnlyList<TaxLabelItem> items, AiContext ctx);
}

public static class TaxLabels
{
    /// <summary>Khóa nhãn của 1 dòng: theo mã sản phẩm danh mục; chưa khớp thì theo tên + ĐVT; HĐ chỉ có số tổng thì theo NCC.</summary>
    public static string KeyOf(MdLine l) => l.ProductCode is { Length: > 0 } pc ? "sp:" + pc : NameKeyOf(l);

    /// <summary>Khóa theo tên hàng | ĐVT; HĐ chỉ có số tổng, hoặc dòng không ghi tên hàng (VD vé máy bay chỉ có số vé) → theo nhà cung cấp.</summary>
    static string NameKeyOf(MdLine l) =>
        l.LineKind == "tong_hd" || TextNormalizer.Key(l.ItemName).Length == 0 ? "ncc:" + (l.PartnerMst.Length > 0 ? l.PartnerMst : l.PartnerName)
        : "mh:" + TextNormalizer.Key(l.ItemName) + "|" + TextNormalizer.NormalizeUnit(l.Unit);

    /// <summary>
    /// Các khóa nhãn của 1 dòng, ưu tiên trước: mã sản phẩm, rồi tên hàng. Mặt hàng từng gắn nhãn theo tên (chưa có trong danh mục)
    /// nay đã có mã sản phẩm → vẫn dùng nhãn cũ (kể cả nhãn kế toán đã duyệt), không phải gắn lại.
    /// </summary>
    static IEnumerable<string> KeysOf(MdLine l)
    {
        yield return KeyOf(l);
        if (l.ProductCode is { Length: > 0 }) yield return NameKeyOf(l);
    }

    static bool Labelable(MdLine l) => l.LineKind is "hang_hoa" or "khuyen_mai" or "tong_hd" && MasterDataBuilder.Counted(l);

    /// <summary>Mặt hàng chưa có nhãn (mua vào → mục đích; bán ra → nhóm ngành), giá trị lớn trước.</summary>
    public static List<TaxLabelItem> CollectItems(IEnumerable<MdLine> lines, IEnumerable<MdLabel> existing)
    {
        var have = existing.Select(x => (x.Kind, x.Key)).ToHashSet();
        return lines.Where(Labelable)
            .GroupBy(l => (Kind: l.Direction == "In" ? LabelKinds.Purpose : LabelKinds.Industry, Key: KeyOf(l)))
            .Where(g => !g.Any(l => KeysOf(l).Any(k => have.Contains((g.Key.Kind, k)))))
            .Select(g =>
            {
                var f = g.First();
                return new TaxLabelItem
                {
                    Key = g.Key.Key, Kind = g.Key.Kind, Direction = f.Direction,
                    Name = f.ProductName ?? (g.Key.Key.StartsWith("ncc:") ? "Hàng / dịch vụ mua của " + f.PartnerName : f.ItemName),
                    Unit = f.Unit, CategoryPath = f.CategoryPath ?? "", ItemType = f.ItemType ?? "",
                    AmountVnd = g.Sum(l => l.AmountVnd), Invoices = g.Select(l => l.InvKey).Distinct().Count(),
                    Partners = g.GroupBy(l => l.PartnerName).OrderByDescending(p => p.Sum(l => l.AmountVnd)).Take(3).Select(p => p.Key).ToList(),
                    Samples = g.Select(l => l.ItemName).Where(n => n.Length > 0).Distinct().Take(3).ToList(),
                };
            })
            .OrderByDescending(i => Math.Abs(i.AmountVnd)).ToList();
    }

    /// <summary>Gắn nhãn vào dòng master data + tính "được khấu trừ" cho dòng mua vào.</summary>
    public static void Apply(IEnumerable<MdLine> lines, IReadOnlyList<MdLabel>? labels)
    {
        var map = (labels ?? Array.Empty<MdLabel>()).GroupBy(x => (x.Kind, x.Key)).ToDictionary(g => g.Key, g => g.First());
        var list = lines as IList<MdLine> ?? lines.ToList();
        foreach (var l in list.Where(l => l.LineKind is "hang_hoa" or "khuyen_mai" or "tong_hd"))
        {
            var kind = l.Direction == "In" ? LabelKinds.Purpose : LabelKinds.Industry;
            var hit = KeysOf(l).Select(k => map.GetValueOrDefault((kind, k))).FirstOrDefault(x => x != null);
            if (hit is null) continue;
            if (l.Direction == "In") (l.Purpose, l.PurposeStatus) = (hit.Value, hit.Status);
            else (l.IndustryGroup, l.IndustryStatus) = (hit.Value, hit.Status);
        }
        // Dòng chiết khấu / điều chỉnh không phải mặt hàng → theo nhãn của mặt hàng giá trị lớn nhất trên cùng HĐ.
        foreach (var inv in list.GroupBy(l => (l.Direction, l.InvKey)))
        {
            var main = inv.Where(l => l.LineKind is "hang_hoa" or "khuyen_mai").OrderByDescending(l => Math.Abs(l.AmountVnd)).FirstOrDefault();
            if (main is null) continue;
            foreach (var l in inv.Where(l => l.LineKind is "chiet_khau" or "dieu_chinh"))
            {
                (l.Purpose, l.PurposeStatus) = (main.Purpose, main.PurposeStatus);
                (l.IndustryGroup, l.IndustryStatus) = (main.IndustryGroup, main.IndustryStatus);
            }
        }
        foreach (var l in list.Where(l => l.Direction == "In")) (l.Deductible, l.DeductibleReason) = Deductible(l);
    }

    /// <summary>
    /// Luật khấu trừ thuế GTGT đầu vào của 1 dòng mua vào (bản nháp — chuyên gia thuế duyệt trước khi dùng cho tờ khai):
    /// không có thuế đầu vào → không áp dụng · tiền mặt ≥ ngưỡng → không · theo mục đích · ≥ ngưỡng chưa rõ hình thức TT → có điều kiện.
    /// </summary>
    public static (string value, string reason) Deductible(MdLine l)
    {
        if (l.LineKind == "ghi_chu") return ("", "");
        if (l.TaxCategory is not ("10" or "8" or "5") || l.VatVnd == 0) return (Deductibles.KhongApDung, "khong_co_thue_dau_vao");
        if (l.Flags.Contains(MdFlags.TienMatVuotNguong)) return (Deductibles.Khong, "thanh_toan_tien_mat_vuot_nguong");
        switch (l.Purpose)
        {
            case Purposes.KhongLienQuan: return (Deductibles.Khong, "khong_phuc_vu_sxkd");
            case Purposes.SxkdKhongChiuThue: return (Deductibles.Khong, "phuc_vu_hd_khong_chiu_thue");
            case Purposes.DungChung: return (Deductibles.MotPhan, "phan_bo_theo_doanh_thu");
            case Purposes.PhucLoi: return (Deductibles.CanXacNhan, "phuc_loi_can_xac_nhan_dieu_kien");
            case Purposes.DuAnDauTu: return (Deductibles.CanXacNhan, "du_an_dau_tu_ke_khai_rieng");
            case Purposes.SxkdChiuThue:
                return l.InvoiceTotalVnd >= MasterDataBuilder.CashThresholdVnd && l.PaymentKind is not ("chuyen_khoan" or "can_tru")
                    ? (Deductibles.CoDieuKien, "can_chung_tu_thanh_toan_khong_dung_tien_mat")
                    : (Deductibles.Co, "");
            default: return (Deductibles.ChuaRo, "chua_gan_muc_dich");
        }
    }

    /// <summary>Nhãn hợp lệ? (giá trị thuộc bộ giá trị của loại nhãn).</summary>
    public static bool Valid(string kind, string value) =>
        kind == LabelKinds.Purpose ? Purposes.All.Contains(value) : kind == LabelKinds.Industry && Industries.All.Contains(value);
}

/// <summary>Gắn nhãn bằng luật từ khóa — dùng khi không có LLM (Ai:Mode = Heuristic). Độ tin thấp → luôn chờ kế toán duyệt.</summary>
public sealed class HeuristicTaxLabeler : ITaxLabeler
{
    public string Name => "Luật từ khóa";
    static readonly string[] Welfare = { "du lich", "nghi mat", "qua tang", "qua tet", "trung thu", "sinh nhat", "tiec", "team building", "xem phim", "ve xem", "hoa tuoi", "banh kem" };
    static readonly string[] Transport = { "van chuyen", "van tai", "cuoc xe", "giao hang", "cho thue xe" };

    public Task<List<TaxLabelSuggestion>> SuggestAsync(string businessSummary, bool hasNonTaxableRevenue, IReadOnlyList<TaxLabelItem> items, AiContext ctx)
    {
        var res = new List<TaxLabelSuggestion>();
        foreach (var it in items)
        {
            var n = TextNormalizer.Unaccent(it.Name + " " + string.Join(" ", it.Samples) + " " + it.CategoryPath);
            if (it.Kind == LabelKinds.Purpose)
            {
                if (Welfare.Any(n.Contains)) res.Add(new() { Key = it.Key, Kind = it.Kind, Value = Purposes.PhucLoi, Confidence = 0.55, Reason = "Tên có dấu hiệu chi phúc lợi / quà tặng" });
                else res.Add(new() { Key = it.Key, Kind = it.Kind, Value = hasNonTaxableRevenue ? Purposes.DungChung : Purposes.SxkdChiuThue, Confidence = 0.4,
                                     Reason = hasNonTaxableRevenue ? "Mặc định: DN có cả doanh thu không chịu thuế" : "Mặc định: DN chỉ có doanh thu chịu thuế" });
            }
            else
            {
                var (v, why) = Transport.Any(n.Contains) ? (Industries.SanXuatVanTai, "Dịch vụ vận tải")
                    : it.ItemType switch
                    {
                        "dich_vu" => (Industries.DichVu, "Loại hàng: dịch vụ"),
                        "hang_hoa" => (Industries.PhanPhoi, "Loại hàng: hàng hóa mua về bán lại"),
                        "thanh_pham" => (Industries.SanXuatVanTai, "Loại hàng: thành phẩm tự sản xuất"),
                        _ => (Industries.Khac, "Chưa rõ loại hàng"),
                    };
                res.Add(new() { Key = it.Key, Kind = it.Kind, Value = v, Confidence = 0.45, Reason = why });
            }
        }
        return Task.FromResult(res);
    }
}
