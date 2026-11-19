namespace Catalog.Core;

/// <summary>
/// Danh mục đối tác dựng hoàn toàn bằng code từ hóa đơn: MST là khóa duy nhất, chi nhánh (MST 13 số) gom về MST mẹ.
/// Tên/địa chỉ lấy từ hóa đơn gần nhất; tra cứu MST chỉ chạy khi người dùng bấm "Làm mới".
/// </summary>
public static class PartnerBuilder
{
    public const string IndividualKey = "KHACH_LE";

    public static string NormalizeMst(string? mst)
    {
        var s = new string((mst ?? "").Where(c => char.IsDigit(c) || c == '-').ToArray()).Trim('-');
        if (s.Length == 13 && !s.Contains('-')) s = s[..10] + "-" + s[10..];
        return s;
    }

    public static string ParentMst(string mst) => mst.Length > 10 && mst[10] == '-' ? mst[..10] : mst;

    /// <summary>12 số = số định danh cá nhân (CCCD) dùng làm MST — cá nhân hoặc hộ / cá nhân kinh doanh (từ 07/2025).</summary>
    public static bool IsPersonalId(string? mst) => mst is { Length: 12 } && mst.All(char.IsDigit);

    public static string KeyFor(InvoiceHeader h)
    {
        var mst = NormalizeMst(h.PartnerMst);
        return mst.Length < 10 ? IndividualKey : ParentMst(mst);
    }

    public static List<Partner> Build(IReadOnlyList<InvoiceHeader> invoices)
    {
        var result = new List<Partner>();
        foreach (var g in invoices.GroupBy(KeyFor))
        {
            var latest = g.OrderByDescending(h => h.Date).ToList();
            bool individual = g.Key == IndividualKey;
            var p = new Partner
            {
                Key = g.Key,
                Mst = individual ? "" : g.Key,
                IsIndividualGroup = individual,
                Name = individual
                    ? "Khách lẻ / cá nhân (không có MST)"
                    : latest.Select(h => TextNormalizer.Basic(h.PartnerName)).FirstOrDefault(n => n.Length > 0)
                      ?? (latest.Any(h => h.PartnerIsIndividual) ? $"Cá nhân (MST {g.Key})" : $"MST {g.Key}"),
                Address = individual ? "" : latest.Select(h => TextNormalizer.Basic(h.PartnerAddress)).FirstOrDefault(a => a.Length > 0) ?? "",
                BranchMsts = individual ? new() : g.Select(h => NormalizeMst(h.PartnerMst)).Where(m => m != g.Key).Distinct().OrderBy(m => m).ToList(),
                FirstDate = g.Min(h => h.Date),
                LastDate = g.Max(h => h.Date),
            };
            // Hóa đơn điều chỉnh không cộng vào doanh số (số tiền trên HĐ điều chỉnh không mang dấu tăng/giảm).
            foreach (var h in g.Where(h => !h.IsAdjustment))
            {
                if (h.Direction == Direction.Out) { p.InvoiceCountOut++; p.AmountOutVnd += h.SubTotalVnd; }
                else { p.InvoiceCountIn++; p.AmountInVnd += h.SubTotalVnd; }
            }
            bool sold = g.Any(h => h.Direction == Direction.Out), bought = g.Any(h => h.Direction == Direction.In);
            p.Role = sold && bought ? PartnerRoles.Both : sold ? PartnerRoles.Customer : PartnerRoles.Supplier;
            if (individual) { p.Segment = "ca_nhan"; p.SegmentConfidence = 1; }
            result.Add(p);
        }

        var ordered = result.OrderByDescending(p => p.AmountOutVnd + p.AmountInVnd).ToList();
        Rank(ordered);
        return ordered;
    }

    /// <summary>Hạng A/B/C theo tổng giá trị giao dịch: A = nhóm chiếm 80% đầu, B = 15% tiếp, C = còn lại.</summary>
    public static void Rank(IEnumerable<Partner> partners)
    {
        var ordered = partners.OrderByDescending(p => p.AmountOutVnd + p.AmountInVnd).ToList();
        decimal total = ordered.Sum(p => p.AmountOutVnd + p.AmountInVnd), cum = 0;
        foreach (var p in ordered)
        {
            var share = total > 0 ? cum / total : 1;
            p.Rank = share < 0.80m ? "A" : share < 0.95m ? "B" : "C";
            cum += p.AmountOutVnd + p.AmountInVnd;
        }
    }

    /// <summary>Gắn danh sách sản phẩm giao dịch chính cho từng đối tác (sau khi đã có mã sản phẩm).</summary>
    public static void AttachTopProducts(List<Partner> partners, IEnumerable<LineRef> refs,
                                         IReadOnlyDictionary<string, Product> productByGroup, int top = 5)
    {
        var byPartner = refs.Where(r => productByGroup.ContainsKey(r.GroupId))
                            .GroupBy(r => r.PartnerKey)
                            .ToDictionary(g => g.Key, g => g.ToList());
        foreach (var p in partners)
        {
            if (!byPartner.TryGetValue(p.Key, out var list)) continue;
            p.TopProducts = list
                .GroupBy(r => (productByGroup[r.GroupId].Code, r.Direction))
                .Select(g => new PartnerProduct
                {
                    ProductCode = g.Key.Code,
                    ProductName = productByGroup[g.First().GroupId].Name,
                    Direction = g.Key.Direction,
                    AmountVnd = g.Sum(r => r.AmountVnd),
                })
                .OrderByDescending(x => x.AmountVnd).Take(top).ToList();
        }
    }
}
