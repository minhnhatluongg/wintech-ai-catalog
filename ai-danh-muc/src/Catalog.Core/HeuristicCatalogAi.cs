namespace Catalog.Core;

/// <summary>
/// "AI" bằng luật — không gọi LLM. Dùng để test toàn bộ luồng (API, UI) khi chưa có key.
/// Kết quả thô: mọi sản phẩm có confidence 0.5 → đều được đánh dấu cần duyệt.
/// </summary>
public sealed class HeuristicCatalogAi : ICatalogAi
{
    public string Name => "Heuristic (luật, không dùng LLM)";

    const string Goods = "C01", Services = "C02", Expenses = "C03";

    static readonly string[] ServiceWords = { "phí", "dịch vụ", "cước", "thuê", "bảo trì", "duy trì", "vận chuyển", "tư vấn", "lắp đặt", "sửa chữa", "gói", "phần mềm", "bản quyền", "chữ ký số", "hđđt", "hóa đơn điện tử" };
    static readonly string[] ExpenseWords = { "tiền điện", "điện năng", "tiền nước", "nước sạch", "internet", "viễn thông", "điện thoại", "xăng", "dầu do", "dầu diesel", "ăn uống", "phí ngân hàng", "phí chuyển tiền", "cước" };
    static readonly char[] Stops = { ':', '-', '–', '(', ',', '+', '/' };

    public Task<CategorySkeleton> BuildSkeletonAsync(CompanyProfile company, IReadOnlyList<ItemGroup> topItems, AiContext ctx)
    {
        int sold = topItems.Count(i => i.Sold), services = topItems.Count(i => Has(i.DisplayName, ServiceWords));
        return Task.FromResult(new CategorySkeleton
        {
            BusinessSummary = $"(Luật) {topItems.Count} mặt hàng chính, {sold} mặt hàng bán ra, {services} mặt hàng có dấu hiệu dịch vụ.",
            MainItemType = services * 2 >= topItems.Count ? "dich_vu" : "hang_hoa",
            Categories = new()
            {
                new() { Id = Goods, Name = "Hàng hóa" },
                new() { Id = Services, Name = "Dịch vụ" },
                new() { Id = Expenses, Name = "Chi phí & dịch vụ mua ngoài" },
            },
        });
    }

    public Task<ClassificationBatch> ClassifyAsync(CategorySkeleton skeleton, IReadOnlyList<ItemGroup> batch, AiContext ctx)
    {
        var res = new ClassificationBatch();
        var proposals = new Dictionary<string, NewCategoryProposal>(StringComparer.OrdinalIgnoreCase);
        foreach (var g in batch)
        {
            string type, parent;
            if (!g.Sold && Has(g.DisplayName, ExpenseWords)) { type = "chi_phi"; parent = Expenses; }
            else if (Has(g.DisplayName, ServiceWords)) { type = g.Sold ? "dich_vu" : "chi_phi"; parent = g.Sold ? Services : Expenses; }
            else { type = "hang_hoa"; parent = Goods; }

            var l2Name = Lead(g.DisplayName);
            var pk = parent + "|" + l2Name;
            if (!proposals.TryGetValue(pk, out var prop))
                proposals[pk] = prop = new NewCategoryProposal { Id = "N" + (proposals.Count + 1), Name = l2Name, ParentId = parent, Reason = "Luật: 3 từ đầu của tên" };

            res.Items.Add(new ItemClassification
            {
                Id = g.Id,
                IsProduct = true,
                CanonicalName = g.DisplayName,
                CategoryId = prop.Id,
                ItemType = type,
                Confidence = 0.5,
                Note = "Phân loại bằng luật, cần duyệt",
            });
        }
        res.NewCategories = proposals.Values.ToList();
        return Task.FromResult(res);
    }

    public Task<List<MergeDecision>> DedupeAsync(IReadOnlyList<DedupeCluster> clusters, AiContext ctx) => Task.FromResult(new List<MergeDecision>());

    public Task<List<TaxonomyChange>> ReviewAsync(CategorySkeleton skeleton, IReadOnlyList<CategoryStat> tree, AiContext ctx) => Task.FromResult(new List<TaxonomyChange>());

    public Task<List<PartnerClassification>> ClassifyPartnersAsync(CompanyProfile company, IReadOnlyList<Partner> partners, AiContext ctx)
    {
        var res = partners.Select(p =>
        {
            var n = TextNormalizer.Basic(p.Name).ToLowerInvariant();
            bool business = n.Contains("công ty") || n.Contains("tnhh") || n.Contains("cổ phần") || n.Contains("doanh nghiệp");
            bool household = n.Contains("hộ kinh doanh") || n.StartsWith("hkd") || n.StartsWith("cửa hàng") || n.StartsWith("tiệm ");
            string seg =
                p.IsIndividualGroup || n.StartsWith("cá nhân") ? "ca_nhan" :
                n.Contains("chi nhánh") && business ? "chi_nhanh_dn" :
                household ? "ho_kinh_doanh" :
                n.Contains("ủy ban") || n.Contains("ubnd") || n.StartsWith("sở ") || n.StartsWith("cục ") || n.StartsWith("chi cục") || n.Contains("ban quản lý") ? "co_quan_nha_nuoc" :
                n.StartsWith("trường ") || n.Contains("bệnh viện") || n.Contains("trung tâm y tế") || n.Contains("trạm y tế") ? "don_vi_su_nghiep" :
                business ? "doanh_nghiep" :
                n.Contains("hợp tác xã") || n.Contains("hiệp hội") || n.StartsWith("hội ") ? "to_chuc_khac" :
                PartnerBuilder.IsPersonalId(p.Mst) ? "ca_nhan" : "khong_ro";
            return new PartnerClassification { Key = p.Key, Segment = seg, Confidence = seg == "khong_ro" ? 0.3 : 0.7 };
        }).ToList();
        return Task.FromResult(res);
    }

    static bool Has(string name, string[] words)
    {
        var n = TextNormalizer.Basic(name).ToLowerInvariant();
        return words.Any(w => n.Contains(w));
    }

    /// <summary>Tên nhóm cấp 2 = tối đa 3 từ đầu, dừng ở dấu phân cách.</summary>
    static string Lead(string name)
    {
        var s = TextNormalizer.Basic(name);
        var cut = s.IndexOfAny(Stops);
        if (cut > 0) s = s[..cut];
        var words = s.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(3).ToArray();
        if (words.Length == 0) return "Khác";
        var r = string.Join(' ', words);
        return char.ToUpperInvariant(r[0]) + r[1..];
    }
}
