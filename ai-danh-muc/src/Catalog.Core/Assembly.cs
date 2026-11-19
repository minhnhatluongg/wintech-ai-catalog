namespace Catalog.Core;

/// <summary>Gom cụm "nghi trùng" bằng code (chung mã hàng hoặc tên gần giống) để Agent 3 quyết định.</summary>
public static class DedupeCandidates
{
    /// <param name="vectors">Embedding tên chuẩn (tùy chọn, VD BGE-M3) — cosine ≥ embedThreshold cũng đưa vào cụm.</param>
    public static List<DedupeCluster> Build(IReadOnlyList<ItemGroup> groups, IReadOnlyDictionary<string, ItemClassification> cls,
                                            double threshold = 0.55, int maxClusterSize = 12,
                                            IReadOnlyDictionary<string, float[]>? vectors = null, double embedThreshold = 0.86)
    {
        return BuildWithStats(groups, cls, threshold, maxClusterSize, vectors, embedThreshold).clusters;
    }

    /// <summary>Như Build, kèm số cặp bán ra ↔ mua vào được đưa vào cụm nhờ thuộc tính định giá / embedding.</summary>
    public static (List<DedupeCluster> clusters, int crossPairs, int embedPairs) BuildWithStats(
        IReadOnlyList<ItemGroup> groups, IReadOnlyDictionary<string, ItemClassification> cls,
        double threshold = 0.55, int maxClusterSize = 12, IReadOnlyDictionary<string, float[]>? vectors = null, double embedThreshold = 0.86)
    {
        int crossPairs = 0, embedPairs = 0;
        var items = groups.Where(g => cls.TryGetValue(g.Id, out var c) && c.IsProduct).ToList();
        var parent = items.ToDictionary(g => g.Id, g => g.Id);
        string Find(string x) { while (parent[x] != x) x = parent[x] = parent[parent[x]]; return x; }
        void Union(string a, string b) { a = Find(a); b = Find(b); if (a != b) parent[b] = a; }

        var grams = items.ToDictionary(g => g.Id, g => Trigrams(TextNormalizer.Unaccent(cls[g.Id].CanonicalName is { Length: > 0 } n ? n : g.DisplayName)));
        for (int i = 0; i < items.Count; i++)
            for (int j = i + 1; j < items.Count; j++)
            {
                var a = items[i]; var b = items[j];
                bool sameCode = a.Codes.Intersect(b.Codes, StringComparer.OrdinalIgnoreCase).Any();
                var jac = Jaccard(grams[a.Id], grams[b.Id]);
                if (sameCode || jac >= threshold) { Union(a.Id, b.Id); continue; }
                // Bán ra ↔ mua vào: cùng nhóm (hoặc cùng hãng) + cùng thuộc tính định giá (thời hạn, đối tượng, hạn mức)
                // → nghi là 1 sản phẩm, đưa cho Agent 3 xét để đầu ra / đầu vào dùng chung 1 mã.
                bool cross = (a.Sold && !a.Purchased && b.Purchased && !b.Sold) || (a.Purchased && !a.Sold && b.Sold && !b.Purchased);
                if (cross)
                {
                    var ca = cls[a.Id]; var cb = cls[b.Id];
                    var ba = PricingAttrs.Brand(ca);
                    bool sameBrand = ba.Length > 0 && ba == PricingAttrs.Brand(cb);
                    bool sameCat = string.Equals(ca.CategoryId, cb.CategoryId, StringComparison.OrdinalIgnoreCase);
                    if ((sameCat || sameBrand) && (sameBrand || jac >= 0.3) && PricingAttrs.Compatible(a, ca, b, cb))
                    { Union(a.Id, b.Id); crossPairs++; continue; }
                }
                if (vectors != null && vectors.TryGetValue(a.Id, out var va) && vectors.TryGetValue(b.Id, out var vb) && Cosine(va, vb) >= embedThreshold
                    && PricingAttrs.Compatible(a, cls[a.Id], b, cls[b.Id]))
                { Union(a.Id, b.Id); embedPairs++; }
            }

        var clusters = new List<DedupeCluster>();
        foreach (var grp in items.GroupBy(g => Find(g.Id)).Where(g => g.Count() > 1))
        {
            // Cụm lớn phải chia nhỏ: xếp theo tên chuẩn để các tên gần nhau nằm cùng một phần.
            var members = grp.OrderBy(g => TextNormalizer.Unaccent(cls[g.Id].CanonicalName)).ThenByDescending(g => g.InvoiceCount).ToList();
            for (int k = 0; k < members.Count; k += maxClusterSize)
            {
                var chunk = members.Skip(k).Take(maxClusterSize).ToList();
                if (chunk.Count < 2) continue;
                clusters.Add(new DedupeCluster
                {
                    Id = "K" + (clusters.Count + 1),
                    Items = chunk.Select(g => new DedupeItem { Group = g, Classification = cls[g.Id] }).ToList(),
                });
            }
        }
        return (clusters, crossPairs, embedPairs);
    }

    static double Cosine(float[] a, float[] b)
    {
        if (a.Length != b.Length || a.Length == 0) return 0;
        double dot = 0, na = 0, nb = 0;
        for (int i = 0; i < a.Length; i++) { dot += a[i] * b[i]; na += a[i] * a[i]; nb += b[i] * b[i]; }
        return na == 0 || nb == 0 ? 0 : dot / Math.Sqrt(na * nb);
    }

    /// <summary>
    /// Gộp bằng code (không hỏi AI): các mặt hàng mà Agent 2 đã đặt CÙNG tên chuẩn (bỏ dấu, bỏ khoảng trắng / dấu câu)
    /// và không xung đột ĐVT là cùng 1 sản phẩm. Kết quả ổn định giữa các lần chạy; Agent 3 chỉ còn xử lý ca gần giống.
    /// </summary>
    public static List<MergeDecision> ExactNameMerges(IReadOnlyList<ItemGroup> groups, IReadOnlyDictionary<string, ItemClassification> cls)
    {
        static string NameKey(string s) => new(TextNormalizer.Unaccent(s).Where(char.IsLetterOrDigit).ToArray());
        var res = new List<MergeDecision>();
        var items = groups.Where(g => cls.TryGetValue(g.Id, out var c) && c.IsProduct && !string.IsNullOrWhiteSpace(c.CanonicalName));
        foreach (var sameName in items.GroupBy(g => NameKey(cls[g.Id].CanonicalName)).Where(x => x.Count() > 1))
        {
            // ĐVT khác nhau (đều có giá trị) → giữ riêng theo từng ĐVT; dòng trống ĐVT nhập vào nhóm ĐVT lớn nhất.
            var units = sameName.Where(g => g.Unit.Length > 0).GroupBy(g => g.Unit).OrderByDescending(u => u.Sum(g => g.InvoiceCount)).ToList();
            var buckets = units.Count == 0 ? new List<List<ItemGroup>> { sameName.ToList() } : units.Select(u => u.ToList()).ToList();
            if (units.Count > 0) buckets[0].AddRange(sameName.Where(g => g.Unit.Length == 0));
            foreach (var b in buckets.Where(b => b.Count > 1))
            {
                var keep = b.OrderByDescending(g => g.InvoiceCount).First();
                res.Add(new MergeDecision { KeepId = keep.Id, MergeIds = b.Where(g => g.Id != keep.Id).Select(g => g.Id).ToList(), Reason = "Trùng tên chuẩn (code)" });
            }
        }
        return res;
    }

    static HashSet<string> Trigrams(string s)
    {
        s = "  " + s + " ";
        var set = new HashSet<string>();
        for (int i = 0; i + 3 <= s.Length; i++) set.Add(s.Substring(i, 3));
        return set;
    }

    static double Jaccard(HashSet<string> a, HashSet<string> b)
    {
        if (a.Count == 0 || b.Count == 0) return 0;
        int inter = a.Count(b.Contains);
        return (double)inter / (a.Count + b.Count - inter);
    }
}

/// <summary>Sinh mã nhóm / mã sản phẩm ổn định bằng code (không để AI tự đặt mã).</summary>
public static class CodeGenerator
{
    static readonly HashSet<string> StopWords = new() { "va", "cac", "cua", "cho", "&", "-", "cung", "loai", "khac" };

    public static string Abbrev(string name, int maxLen = 4)
    {
        var words = TextNormalizer.Unaccent(name).Split(new[] { ' ', '&', '-', '/', ',', '(', ')', ':', '+' }, StringSplitOptions.RemoveEmptyEntries)
                                                 .Where(w => !StopWords.Contains(w)).ToList();
        if (words.Count == 0) return "X";
        string code = words.Count == 1
            ? new string(words[0].Where(char.IsLetterOrDigit).Take(3).ToArray())
            : new string(words.Select(w => w.FirstOrDefault(char.IsLetterOrDigit)).Where(c => c != '\0').Take(maxLen).ToArray());
        return code.Length == 0 ? "X" : code.ToUpperInvariant();
    }

    public static string Unique(string code, HashSet<string> used)
    {
        var c = code; int n = 2;
        while (!used.Add(c)) c = code + n++;
        return c;
    }
}

public sealed class AssemblyResult
{
    public List<CategoryNode> Roots { get; set; } = new();
    public Dictionary<string, Product> ProductByGroup { get; set; } = new();
    public int NotProducts { get; set; }
    /// <summary>Số lần gộp bị chặn vì người dùng đã tách (KeepApart).</summary>
    public int BlockedMerges { get; set; }
    public List<string> Warnings { get; set; } = new();
}

/// <summary>
/// Lắp kết quả AI thành cây: áp dụng gộp nhóm danh mục (Agent 4), gộp sản phẩm trùng (Agent 3),
/// gắn sản phẩm vào nhóm, bỏ nhóm rỗng, sinh mã.
/// </summary>
public static class CatalogAssembler
{
    public const string FallbackId = "C99";
    public const string FallbackName = "Chưa phân loại";

    /// <summary>Áp dụng thay đổi của Agent 4 lên danh sách nhóm; trả về bảng ánh xạ id cũ → id mới.</summary>
    public static Dictionary<string, string> ApplyTaxonomyChanges(List<CategoryDef> cats, IEnumerable<TaxonomyChange> changes, List<string> warnings)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var byId = cats.ToDictionary(c => c.Id, StringComparer.OrdinalIgnoreCase);
        foreach (var ch in changes)
        {
            if (!byId.TryGetValue(ch.CategoryId ?? "", out var cat)) { warnings.Add($"Agent 4: bỏ qua thay đổi cho nhóm không tồn tại '{ch.CategoryId}'."); continue; }
            switch ((ch.Op ?? "").ToLowerInvariant())
            {
                case "rename" when !string.IsNullOrWhiteSpace(ch.NewName):
                    cat.Name = ch.NewName!.Trim();
                    break;
                case "move":
                    var np = string.IsNullOrWhiteSpace(ch.NewParentId) ? null : ch.NewParentId;
                    if (np is null || (byId.TryGetValue(np, out var npCat) && string.IsNullOrEmpty(npCat.ParentId) && !cats.Any(c => c.ParentId == cat.Id)))
                        cat.ParentId = np;
                    else warnings.Add($"Agent 4: không di chuyển được nhóm '{cat.Name}'.");
                    break;
                case "merge" when !string.IsNullOrWhiteSpace(ch.TargetId) && byId.ContainsKey(ch.TargetId!) && !ch.TargetId!.Equals(cat.Id, StringComparison.OrdinalIgnoreCase):
                    var target = byId[ch.TargetId!];
                    foreach (var child in cats.Where(c => string.Equals(c.ParentId, cat.Id, StringComparison.OrdinalIgnoreCase)))
                        child.ParentId = string.IsNullOrEmpty(target.ParentId) ? target.Id : target.ParentId;
                    map[cat.Id] = target.Id;
                    cats.Remove(cat); byId.Remove(cat.Id);
                    break;
                default:
                    warnings.Add($"Agent 4: thao tác không hợp lệ '{ch.Op}' cho nhóm '{cat.Name}'.");
                    break;
            }
        }
        return map;
    }

    public static string Resolve(string id, IReadOnlyDictionary<string, string> map)
    {
        int guard = 0;
        while (map.TryGetValue(id, out var next) && guard++ < 20) id = next;
        return id;
    }

    /// <summary>Thống kê số sản phẩm theo nhóm — đầu vào cho Agent 4.</summary>
    public static List<CategoryStat> Stats(IReadOnlyList<CategoryDef> cats, IReadOnlyList<ItemGroup> groups,
                                           IReadOnlyDictionary<string, ItemClassification> cls, IReadOnlySet<string> mergedAway)
    {
        var known = cats.Select(c => c.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var byCat = groups.Where(g => !mergedAway.Contains(g.Id) && cls.TryGetValue(g.Id, out var c) && c.IsProduct)
                          .GroupBy(g => known.Contains(cls[g.Id].CategoryId) ? cls[g.Id].CategoryId : FallbackId, StringComparer.OrdinalIgnoreCase)
                          .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
        return cats.Select(c => new CategoryStat
        {
            Id = c.Id,
            ParentId = c.ParentId,
            Name = c.Name,
            Products = byCat.TryGetValue(c.Id, out var l) ? l.Count : 0,
            Samples = byCat.TryGetValue(c.Id, out var s) ? s.Take(3).Select(g => cls[g.Id].CanonicalName).ToList() : new(),
        }).ToList();
    }

    public static AssemblyResult Build(IReadOnlyList<CategoryDef> categories, IReadOnlyList<ItemGroup> groups,
                                       IReadOnlyDictionary<string, ItemClassification> cls, IEnumerable<MergeDecision> merges,
                                       IReadOnlyDictionary<string, string> catMap, double reviewThreshold,
                                       IReadOnlyList<KeepApartRule>? keepApart = null)
    {
        var res = new AssemblyResult();
        var groupById = groups.ToDictionary(g => g.Id);

        // 1. Gộp sản phẩm trùng (code + Agent 3): keep_id hấp thụ merge_ids; gộp nhiều tầng (A ← B ← C) quy về gốc.
        //    Cặp người dùng đã tách (KeepApart) thì không gộp, kể cả khi AI muốn gộp.
        var parentOf = new Dictionary<string, string>();
        var keysOf = groups.ToDictionary(g => g.Id, g => new HashSet<string> { g.Key });
        string Root(string x) { int guard = 0; while (parentOf.TryGetValue(x, out var p) && guard++ < 100) x = p; return x; }
        bool Apart(HashSet<string> a, HashSet<string> b) => keepApart != null && keepApart.Any(r =>
            (r.KeysA.Any(a.Contains) && r.KeysB.Any(b.Contains)) || (r.KeysB.Any(a.Contains) && r.KeysA.Any(b.Contains)));
        foreach (var m in merges)
        {
            if (!groupById.ContainsKey(m.KeepId)) continue;
            var k = Root(m.KeepId);
            foreach (var id in (m.MergeIds ?? new()).Where(groupById.ContainsKey))
            {
                var r = Root(id);
                if (r == k) continue;
                if (Apart(keysOf[k], keysOf[r])) { res.BlockedMerges++; continue; }
                parentOf[r] = k;
                keysOf[k].UnionWith(keysOf[r]);
            }
        }
        var absorbedBy = groups.Select(g => (g.Id, root: Root(g.Id))).Where(x => x.root != x.Id).ToDictionary(x => x.Id, x => x.root);

        // 2. Nhóm danh mục (dạng phẳng → cây).
        var defs = categories.ToList();
        var nodes = defs.ToDictionary(c => c.Id, c => new CategoryNode { Id = c.Id, Name = c.Name, Description = c.Description }, StringComparer.OrdinalIgnoreCase);
        CategoryNode? fallback = null;
        CategoryNode CatFor(string? id)
        {
            var r = Resolve(id ?? "", catMap);
            if (nodes.TryGetValue(r, out var n)) return n;
            if (fallback is null) nodes[FallbackId] = fallback = new CategoryNode { Id = FallbackId, Name = FallbackName };
            return fallback;
        }

        // 3. Sản phẩm.
        foreach (var g in groups)
        {
            if (absorbedBy.ContainsKey(g.Id)) continue;
            if (!cls.TryGetValue(g.Id, out var c)) { c = new ItemClassification { Id = g.Id, CanonicalName = g.DisplayName, Confidence = 0, Note = "AI không trả kết quả cho mặt hàng này" }; }
            if (!c.IsProduct) { res.NotProducts++; continue; }

            var members = new List<ItemGroup> { g };
            members.AddRange(absorbedBy.Where(kv => kv.Value == g.Id).Select(kv => groupById[kv.Key]));
            var p = new Product
            {
                Name = string.IsNullOrWhiteSpace(c.CanonicalName) ? g.DisplayName : c.CanonicalName.Trim(),
                ItemType = ItemTypes.Normalize(c.ItemType),
                Attributes = ProductMath.CleanAttrs(c.Attributes),
                Confidence = Math.Round(c.Confidence, 2),
                Note = c.Note,
                SourceGroupIds = members.Select(m => m.Id).ToList(),
                Members = members.Select(m => ProductMath.Member(m, cls.TryGetValue(m.Id, out var mc) ? mc : c)).ToList(),
            };
            ProductMath.Recompute(p);
            p.NeedsReview = p.Confidence < reviewThreshold;
            CatFor(c.CategoryId).Products.Add(p);
            foreach (var m in members) res.ProductByGroup[m.Id] = p;
        }

        // 4. Dựng cây (cấp 1 → cấp 2), bỏ nhóm rỗng.
        foreach (var d in defs)
        {
            var n = nodes[d.Id];
            var pid = string.IsNullOrWhiteSpace(d.ParentId) ? null : Resolve(d.ParentId!, catMap);
            if (pid != null && nodes.TryGetValue(pid, out var parentNode) && !ReferenceEquals(parentNode, n)) parentNode.Children.Add(n);
            else res.Roots.Add(n);
        }
        if (fallback != null) res.Roots.Add(fallback);

        int Count(CategoryNode n) => n.TotalProducts = n.Products.Count + n.Children.Sum(Count);
        foreach (var r in res.Roots) Count(r);
        void Prune(List<CategoryNode> list) { list.RemoveAll(x => x.TotalProducts == 0); foreach (var x in list) Prune(x.Children); }
        Prune(res.Roots);

        // 5. Sắp xếp + sinh mã.
        var used = new HashSet<string>();
        void Assign(List<CategoryNode> list, string prefix, int level)
        {
            list.Sort((a, b) => b.TotalProducts.CompareTo(a.TotalProducts));
            foreach (var n in list)
            {
                n.Level = level;
                n.Code = CodeGenerator.Unique(prefix + CodeGenerator.Abbrev(n.Name), used);
                n.Products.Sort((a, b) => b.TotalAmountVnd.CompareTo(a.TotalAmountVnd));
                int seq = 0;
                foreach (var p in n.Products) p.Code = $"{n.Code}.{++seq:0000}";
                Assign(n.Children, n.Code + ".", level + 1);
            }
        }
        Assign(res.Roots, "", 1);
        return res;
    }

    public static IEnumerable<CategoryNode> Flatten(IEnumerable<CategoryNode> roots) =>
        roots.SelectMany(r => new[] { r }.Concat(Flatten(r.Children)));

    public static List<string> Validate(IReadOnlyList<CategoryNode> roots, int groupCount, int mappedGroups, int notProducts)
    {
        var w = new List<string>();
        var all = Flatten(roots).ToList();
        int products = all.Sum(n => n.Products.Count);
        if (mappedGroups + notProducts < groupCount)
            w.Add($"{groupCount - mappedGroups - notProducts} nhóm mặt hàng chưa được gán vào sản phẩm nào.");
        var other = all.Where(n => n.Name.Equals(FallbackName, StringComparison.OrdinalIgnoreCase) || n.Name.Equals("Khác", StringComparison.OrdinalIgnoreCase))
                       .Sum(n => n.Products.Count);
        if (products > 0 && other * 100 / products > 5)
            w.Add($"Nhóm 'Khác/Chưa phân loại' chiếm {other * 100 / products}% sản phẩm (> 5%).");
        if (all.Any(n => n.Level > 3)) w.Add("Cây danh mục sâu hơn 3 cấp.");
        return w;
    }
}
