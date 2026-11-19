namespace Catalog.Core;

// =================================================================================================
// Cập nhật hóa đơn mới (mỗi kỳ hạch toán) — áp danh mục + thói quen sẵn có cho các dòng hàng mới, không tạo lại cả danh mục:
//   1. Khóa mặt hàng đã gặp (alias)        → vào thẳng mã cũ               (chắc chắn, không cần duyệt)
//   2. Sản phẩm tạm vắng quay lại          → khôi phục mã cũ, nhóm cũ      (chắc chắn)
//   3. Tên đã biết (tên chuẩn / tên gốc)    → mã cũ                         (chắc chắn)
//   4. Biến thể theo thói quen gộp tay      → mã sản phẩm đã gộp            (chờ kế toán duyệt)
//   5. Còn lại mới hỏi AI (Agent 2, theo khung nhóm sẵn có) → sản phẩm có sẵn hoặc sản phẩm mới (chờ duyệt)
// Bước 1–4 không gọi LLM.
// =================================================================================================

public sealed class MappingResult
{
    public ItemGroup Group { get; init; } = new();
    /// <summary>alias · dormant · name · habit · ai-existing · ai-new · not-product · unknown</summary>
    public string Type { get; set; } = "unknown";
    public Product? Product { get; set; }
    public DormantProduct? Dormant { get; set; }
    public MemoryUnit? Evidence { get; set; }
    public ItemClassification? Classification { get; set; }
    public double Confidence { get; set; }

    public bool Automatic => Type is "alias" or "dormant" or "name";
}

public static class CatalogMapper
{
    public static string NameOf(string? s) => CatalogEditor.NameKey(TextNormalizer.CleanDisplay(s));

    static bool UnitOk(string a, string b) =>
        a.Length == 0 || b.Length == 0 || TextNormalizer.NormalizeUnit(a) == TextNormalizer.NormalizeUnit(b);

    /// <summary>Khớp các mặt hàng mới với danh mục hiện có (bước 1–4, không gọi LLM). Mặt hàng chưa khớp có Type = unknown.</summary>
    public static List<MappingResult> MapKnown(CatalogSnapshot s, IReadOnlyList<ItemGroup> groups, ZeroMemIndex? index,
                                               IReadOnlyDictionary<string, float[]>? qvecs)
    {
        var products = CatalogEditor.AllProducts(s).ToList();
        var byAlias = new Dictionary<string, Product>();
        var byName = new Dictionary<string, Product>();
        foreach (var p in products)
        {
            foreach (var k in p.AliasKeys.Concat(p.Members.Select(m => m.Key))) byAlias.TryAdd(k, p);
            var names = new[] { p.Name }.Concat(p.Members.Select(m => m.Name)).Concat(p.Members.SelectMany(m => m.Variants.Select(v => v.Name)))
                                        .Concat(p.RawNames.Select(v => v.Name));
            foreach (var n in names)
                if (NameOf(n) is { Length: > 2 } k) byName.TryAdd(k, p);
        }
        var byCode = products.GroupBy(p => p.Code, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        // Dòng mới bỏ trống ĐVT: khớp theo phần tên của khóa nếu chỉ đúng 1 sản phẩm có tên đó.
        var byNamePart = byAlias.GroupBy(kv => kv.Key.Split('|')[0]).ToDictionary(g => g.Key, g => g.Select(kv => kv.Value).Distinct().ToList());
        var dormant = new Dictionary<string, DormantProduct>();
        foreach (var d in s.Dormant)
            foreach (var k in d.AliasKeys) dormant.TryAdd(k, d);

        var res = new List<MappingResult>();
        foreach (var g in groups)
        {
            var r = new MappingResult { Group = g };
            if (byAlias.TryGetValue(g.Key, out var p)) { r.Type = "alias"; r.Product = p; r.Confidence = 1; }
            else if (g.Unit.Length == 0 && byNamePart.TryGetValue(g.Key.Split('|')[0], out var same) && same.Count == 1) { r.Type = "alias"; r.Product = same[0]; r.Confidence = 1; }
            else if (dormant.TryGetValue(g.Key, out var d)) { r.Type = "dormant"; r.Dormant = d; r.Confidence = 1; }
            else if (byName.TryGetValue(NameOf(g.DisplayName), out p) && UnitOk(p.Unit, g.Unit)) { r.Type = "name"; r.Product = p; r.Confidence = 0.95; }
            else if (index is { Units.Count: > 0 })
            {
                var hits = index.Retrieve(new MemoryQuery(g.DisplayName, null, g.Codes), qvecs != null && qvecs.TryGetValue(g.DisplayName, out var v) ? v : null);
                var u = MemoryCalibrator.FindVariantTarget(g.DisplayName, null, hits);
                if (u?.ResultCode != null && byCode.TryGetValue(u.ResultCode, out p))
                {
                    r.Type = "habit"; r.Product = p; r.Evidence = u; r.Confidence = 0.9;
                }
            }
            res.Add(r);
        }
        return res;
    }

    /// <summary>Gợi ý sản phẩm gần tên nhất (trùng token) — cho mặt hàng chưa khớp khi gọi API tra mã.</summary>
    public static List<(Product product, double score)> Suggest(CatalogSnapshot s, string name, int k = 3)
    {
        var q = MemoryVocab.Tokens(name).ToHashSet();
        if (q.Count == 0) return new();
        return CatalogEditor.AllProducts(s)
            .Select(p =>
            {
                var t = MemoryVocab.Tokens(p.Name).Concat(p.Members.SelectMany(m => MemoryVocab.Tokens(m.Name))).ToHashSet();
                return (p, score: t.Count == 0 ? 0 : q.Count(t.Contains) / (double)q.Union(t).Count());
            })
            .Where(x => x.score >= 0.3).OrderByDescending(x => x.score).Take(k).ToList();
    }
}

public static class IncrementalApply
{
    /// <summary>Gắn mặt hàng mới vào sản phẩm có sẵn: cộng số liệu vào thành phần cùng khóa, hoặc thêm thành phần mới.</summary>
    public static void AddToProduct(Product p, ItemGroup g, ItemClassification? c)
    {
        var prevAliases = p.AliasKeys.ToList();
        if (p.Members.Count == 0)   // danh mục tạo từ bản cũ chưa lưu thành phần: giữ số liệu cũ thành 1 thành phần
            p.Members.Add(new ProductMember
            {
                Key = p.AliasKeys.FirstOrDefault() ?? "legacy:" + p.Code, Name = p.Name, Unit = p.Unit, ItemType = p.ItemType, Attributes = new(p.Attributes),
                Codes = p.ItemCodes.ToList(), Variants = p.RawNames.Take(6).ToList(), Sold = p.Sold, Purchased = p.Purchased,
                InvoiceCount = p.InvoiceCount, PromoCount = p.PromoCount, TotalQty = p.TotalQty, TotalAmountVnd = p.TotalAmountVnd,
                MinPrice = p.MinPrice, MaxPrice = p.MaxPrice, AvgPrice = p.AvgPrice, VatRates = p.VatRates.ToList(), FirstDate = p.FirstDate, LastDate = p.LastDate,
            });
        var add = ProductMath.Member(g, c ?? new ItemClassification { CanonicalName = g.DisplayName, ItemType = p.ItemType });
        var m = p.Members.FirstOrDefault(x => x.Key == g.Key);
        if (m is null) p.Members.Add(add);
        else Merge(m, add);
        ProductMath.Recompute(p);
        p.AliasKeys = p.AliasKeys.Union(prevAliases).ToList();
        p.SourceGroupIds = new();
    }

    static void Merge(ProductMember m, ProductMember a)
    {
        int w1 = Math.Max(1, m.InvoiceCount), w2 = Math.Max(1, a.InvoiceCount);
        m.AvgPrice = m.AvgPrice > 0 && a.AvgPrice > 0 ? Math.Round((m.AvgPrice * w1 + a.AvgPrice * w2) / (w1 + w2), 0) : Math.Max(m.AvgPrice, a.AvgPrice);
        m.InvoiceCount += a.InvoiceCount;
        m.PromoCount += a.PromoCount;
        m.TotalQty += a.TotalQty;
        m.TotalAmountVnd += a.TotalAmountVnd;
        m.MinPrice = new[] { m.MinPrice, a.MinPrice }.Where(x => x > 0).DefaultIfEmpty(0).Min();
        m.MaxPrice = Math.Max(m.MaxPrice, a.MaxPrice);
        m.VatRates = m.VatRates.Union(a.VatRates).OrderBy(v => v).ToList();
        m.FirstDate = m.FirstDate == default || (a.FirstDate != default && a.FirstDate < m.FirstDate) ? a.FirstDate : m.FirstDate;
        m.LastDate = a.LastDate > m.LastDate ? a.LastDate : m.LastDate;
        m.Codes = m.Codes.Union(a.Codes, StringComparer.OrdinalIgnoreCase).ToList();
        m.Sold |= a.Sold;
        m.Purchased |= a.Purchased;
        m.Variants = m.Variants.Concat(a.Variants).GroupBy(v => v.Name).Select(x => new NameVariant { Name = x.Key, Count = x.Sum(v => v.Count) })
                      .OrderByDescending(v => v.Count).Take(6).ToList();
    }

    /// <summary>Sản phẩm mới từ 1 hoặc nhiều mặt hàng cùng tên chuẩn (AI vừa xếp).</summary>
    public static Product NewProduct(IReadOnlyList<ItemGroup> groups, ItemClassification c, double reviewThreshold)
    {
        var p = new Product
        {
            Name = string.IsNullOrWhiteSpace(c.CanonicalName) ? groups[0].DisplayName : c.CanonicalName.Trim(),
            ItemType = ItemTypes.Normalize(c.ItemType),
            Attributes = ProductMath.CleanAttrs(c.Attributes),
            Confidence = Math.Round(c.Confidence, 2),
            Note = c.Note,
            Members = groups.Select(g => ProductMath.Member(g, c)).ToList(),
        };
        ProductMath.Recompute(p);
        p.NeedsReview = p.Confidence < reviewThreshold;
        return p;
    }

    /// <summary>Sản phẩm tạm vắng quay lại: giữ mã, tên, nhóm, khóa cũ.</summary>
    public static (Product product, string path) Revive(DormantProduct d, ItemGroup g, ItemClassification? c)
    {
        var p = new Product
        {
            Code = d.Code, Name = d.Name, NameLocked = d.NameLocked, CategoryLocked = d.CategoryLocked, UserMerged = d.UserMerged, Confidence = 1,
            ItemType = ItemTypes.Normalize(c?.ItemType), Members = { ProductMath.Member(g, c ?? new ItemClassification { CanonicalName = d.Name }) },
        };
        ProductMath.Recompute(p);
        p.AliasKeys = p.AliasKeys.Union(d.AliasKeys).ToList();
        return (p, d.Path);
    }

    /// <summary>Gộp đối tác của HĐ mới vào danh mục đối tác: cộng số HĐ / giá trị, cập nhật tên theo HĐ mới nhất, xếp hạng lại A/B/C.</summary>
    public static int MergePartners(List<Partner> existing, List<Partner> fresh)
    {
        var byKey = existing.ToDictionary(p => p.Key);
        int added = 0;
        foreach (var f in fresh)
        {
            if (!byKey.TryGetValue(f.Key, out var e)) { existing.Add(f); byKey[f.Key] = f; added++; continue; }
            if (f.LastDate >= e.LastDate && !f.IsIndividualGroup)
            {
                if (f.Name.Length > 0) e.Name = f.Name;
                if (f.Address.Length > 0) e.Address = f.Address;
            }
            e.InvoiceCountOut += f.InvoiceCountOut;
            e.InvoiceCountIn += f.InvoiceCountIn;
            e.AmountOutVnd += f.AmountOutVnd;
            e.AmountInVnd += f.AmountInVnd;
            if (f.FirstDate < e.FirstDate) e.FirstDate = f.FirstDate;
            if (f.LastDate > e.LastDate) e.LastDate = f.LastDate;
            e.BranchMsts = e.BranchMsts.Union(f.BranchMsts).OrderBy(x => x).ToList();
            if (e.InvoiceCountOut + e.InvoiceCountIn > 0)
                e.Role = e.InvoiceCountOut > 0 && e.InvoiceCountIn > 0 ? PartnerRoles.Both : e.InvoiceCountOut > 0 ? PartnerRoles.Customer : PartnerRoles.Supplier;
            e.TopProducts = e.TopProducts.Concat(f.TopProducts).GroupBy(t => (t.ProductCode, t.Direction))
                .Select(g => new PartnerProduct { ProductCode = g.Key.ProductCode, ProductName = g.Last().ProductName, Direction = g.Key.Direction, AmountVnd = g.Sum(x => x.AmountVnd) })
                .OrderByDescending(x => x.AmountVnd).Take(5).ToList();
        }
        PartnerBuilder.Rank(existing);
        existing.Sort((a, b) => (b.AmountOutVnd + b.AmountInVnd).CompareTo(a.AmountOutVnd + a.AmountInVnd));
        return added;
    }

    /// <summary>Mục chờ duyệt cho 1 kết quả khớp tự động / AI.</summary>
    public static ReviewItem Review(CatalogSnapshot s, MappingResult r, string source)
    {
        var p = r.Product!;
        var owner = CatalogEditor.Walk(s.Categories).FirstOrDefault(x => x.node.Products.Contains(p)).node;
        return new ReviewItem
        {
            Id = Guid.NewGuid().ToString("N")[..12], At = DateTime.Now, Kind = r.Type, Source = source,
            ProductCode = p.Code, ProductName = p.Name, CategoryPath = owner is null ? null : CatalogEditor.PathOf(s, owner),
            ItemName = r.Group.DisplayName, MemberKey = r.Group.Key, InvoiceCount = r.Group.InvoiceCount, AmountVnd = r.Group.TotalAmountVnd,
            Evidence = r.Evidence?.Text ?? r.Classification?.Note, EvidenceUser = r.Evidence?.User, EvidenceAt = r.Evidence?.At,
            Confidence = r.Classification?.Confidence ?? r.Confidence,
        };
    }

    /// <summary>
    /// Tạo lại danh mục: giữ mục chờ duyệt của bản trước nếu mặt hàng vẫn nằm trong đúng sản phẩm đó (cập nhật tên / nhóm hiện tại).
    /// Mục không còn đúng (sản phẩm đổi mã, tạm vắng, mặt hàng đã sang sản phẩm khác) thì bỏ.
    /// </summary>
    public static int CarryPendingReviews(CatalogSnapshot? prev, CatalogSnapshot s)
    {
        if (prev is null) return 0;
        var byCode = new Dictionary<string, (Product p, CategoryNode node)>(StringComparer.OrdinalIgnoreCase);
        foreach (var (node, _) in CatalogEditor.Walk(s.Categories))
            foreach (var p in node.Products) byCode.TryAdd(p.Code, (p, node));
        int kept = 0;
        foreach (var r in prev.Reviews.Where(r => r.Status == "pending"))
        {
            if (!byCode.TryGetValue(r.ProductCode, out var o)) continue;
            if (!string.IsNullOrEmpty(r.MemberKey) && !o.p.AliasKeys.Contains(r.MemberKey) && !o.p.Members.Any(m => m.Key == r.MemberKey)) continue;
            if (s.Reviews.Any(x => x.Id == r.Id || (x.Status == "pending" && x.MemberKey == r.MemberKey))) continue;
            r.ProductName = o.p.Name;
            r.CategoryPath = CatalogEditor.PathOf(s, o.node);
            s.Reviews.Add(r);
            kept++;
        }
        return kept;
    }

    /// <summary>Giữ lịch sử duyệt gọn: tối đa 300 mục đã quyết + mọi mục đang chờ.</summary>
    public static void TrimReviews(CatalogSnapshot s)
    {
        var decided = s.Reviews.Where(r => r.Status != "pending").OrderByDescending(r => r.DecidedAt ?? r.At).Skip(300).ToHashSet();
        s.Reviews.RemoveAll(decided.Contains);
    }
}
