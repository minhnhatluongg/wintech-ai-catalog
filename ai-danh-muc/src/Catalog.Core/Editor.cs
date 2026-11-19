using System.Text;
using System.Text.RegularExpressions;

namespace Catalog.Core;

public sealed class EditException(string message) : Exception(message);

/// <summary>Số liệu sản phẩm tính từ các mặt hàng thành phần (Members).</summary>
public static class ProductMath
{
    public static Dictionary<string, string> CleanAttrs(Dictionary<string, string?>? a) =>
        (a ?? new()).Where(kv => !string.IsNullOrWhiteSpace(kv.Value)).ToDictionary(kv => kv.Key, kv => kv.Value!.Trim());

    public static ProductMember Member(ItemGroup g, ItemClassification c) => new()
    {
        Key = g.Key,
        Name = string.IsNullOrWhiteSpace(c.CanonicalName) ? g.DisplayName : c.CanonicalName.Trim(),
        Unit = g.Unit,
        ItemType = ItemTypes.Normalize(c.ItemType),
        Attributes = CleanAttrs(c.Attributes),
        Codes = g.Codes.ToList(),
        Variants = g.Variants.OrderByDescending(v => v.Count).Take(6).ToList(),
        Sold = g.Sold,
        Purchased = g.Purchased,
        InvoiceCount = g.InvoiceCount,
        PromoCount = g.PromoCount,
        TotalQty = g.TotalQty,
        TotalAmountVnd = g.TotalAmountVnd,
        MinPrice = g.MinPrice,
        MaxPrice = g.MaxPrice,
        AvgPrice = g.AvgPrice,
        VatRates = g.VatRates.ToList(),
        FirstDate = g.FirstDate,
        LastDate = g.LastDate,
    };

    public static void Recompute(Product p)
    {
        var ms = p.Members;
        p.ItemTypeLabel = ItemTypes.Label(p.ItemType);
        if (ms.Count == 0) return;
        p.Unit = ms.OrderByDescending(m => m.InvoiceCount).Select(m => m.Unit).FirstOrDefault(u => u.Length > 0) ?? "";
        p.Sold = ms.Any(m => m.Sold);
        p.Purchased = ms.Any(m => m.Purchased);
        p.ItemCodes = ms.SelectMany(m => m.Codes).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        p.RawNames = ms.SelectMany(m => m.Variants).GroupBy(v => v.Name).Select(g => new NameVariant { Name = g.Key, Count = g.Sum(v => v.Count) })
                       .OrderByDescending(v => v.Count).Take(10).ToList();
        p.InvoiceCount = ms.Sum(m => m.InvoiceCount);
        p.PromoCount = ms.Sum(m => m.PromoCount);
        p.TotalQty = ms.Sum(m => m.TotalQty);
        p.TotalAmountVnd = ms.Sum(m => m.TotalAmountVnd);
        p.MinPrice = ms.Where(m => m.MinPrice > 0).Select(m => m.MinPrice).DefaultIfEmpty(0).Min();
        p.MaxPrice = ms.Select(m => m.MaxPrice).DefaultIfEmpty(0).Max();
        var withAvg = ms.Where(m => m.AvgPrice > 0).ToList();
        int w = withAvg.Sum(m => Math.Max(1, m.InvoiceCount));
        p.AvgPrice = w > 0 ? Math.Round(withAvg.Sum(m => m.AvgPrice * Math.Max(1, m.InvoiceCount)) / w, 0) : 0;
        p.VatRates = ms.SelectMany(m => m.VatRates).Distinct().OrderBy(v => v).ToList();
        p.FirstDate = ms.Min(m => m.FirstDate);
        p.LastDate = ms.Max(m => m.LastDate);
        p.AliasKeys = ms.Select(m => m.Key).Distinct().ToList();
    }

    /// <summary>Thuộc tính chung của mọi thành phần (gộp áo size S/M/L → bỏ size, giữ hãng).</summary>
    public static Dictionary<string, string> CommonAttrs(IReadOnlyList<ProductMember> ms)
    {
        if (ms.Count == 0) return new();
        return ms[0].Attributes.Where(kv => ms.All(m => m.Attributes.TryGetValue(kv.Key, out var v) && Same(v, kv.Value)))
                               .ToDictionary(kv => kv.Key, kv => kv.Value);
    }

    /// <summary>Tên thuộc tính khác nhau giữa các thành phần — "trục" người dùng đã bỏ qua khi gộp / muốn giữ khi tách.</summary>
    public static List<string> DiffAxes(IEnumerable<IReadOnlyDictionary<string, string>> attrs)
    {
        // Chỉ tính trục có >= 2 giá trị THỰC khác nhau (thiếu thuộc tính không phải là khác; "IntrustCA" = "Intrust CA").
        var list = attrs.ToList();
        return list.SelectMany(a => a.Keys).Distinct()
                   .Where(k => list.Select(a => a.TryGetValue(k, out var v) ? Norm(v) : "").Where(v => v.Length > 0).Distinct().Count() > 1)
                   .ToList();
    }

    static string Norm(string v) => new(TextNormalizer.Unaccent(v).Where(char.IsLetterOrDigit).ToArray());
    static bool Same(string a, string b) => Norm(a) == Norm(b);
}

/// <summary>
/// Chỉnh sửa thủ công danh mục (người dùng): gộp / tách / chuyển / đổi tên sản phẩm, gộp / đổi tên nhóm.
/// Mọi thao tác đánh dấu khóa (NameLocked, CategoryLocked, UserMerged), ghi quy tắc (CategoryRule, KeepApartRule)
/// và nhật ký có cấu trúc (EditEntry) để lần tạo sau áp lại + AI học thói quen.
/// Mã sản phẩm không đổi khi chuyển nhóm / đổi tên; khi gộp giữ mã nhỏ nhất; mã đã dùng không bao giờ cấp lại.
/// </summary>
public static class CatalogEditor
{
    // ---------------- Tra cứu ----------------

    public static IEnumerable<(CategoryNode node, CategoryNode? parent)> Walk(IEnumerable<CategoryNode> roots, CategoryNode? parent = null)
    {
        foreach (var n in roots.ToList())
        {
            yield return (n, parent);
            foreach (var x in Walk(n.Children, n)) yield return x;
        }
    }

    public static IEnumerable<Product> AllProducts(CatalogSnapshot s) => Walk(s.Categories).SelectMany(x => x.node.Products);

    public static CategoryNode? FindCategory(CatalogSnapshot s, string code) =>
        Walk(s.Categories).Select(x => x.node).FirstOrDefault(n => n.Code.Equals(code, StringComparison.OrdinalIgnoreCase));

    public static CategoryNode? ParentOf(CatalogSnapshot s, CategoryNode n) =>
        Walk(s.Categories).FirstOrDefault(x => ReferenceEquals(x.node, n)).parent;

    public static (Product product, CategoryNode owner)? FindProduct(CatalogSnapshot s, string code)
    {
        foreach (var (n, _) in Walk(s.Categories))
            foreach (var p in n.Products)
                if (p.Code.Equals(code, StringComparison.OrdinalIgnoreCase)) return (p, n);
        return null;
    }

    public static string PathOf(CatalogSnapshot s, CategoryNode n)
    {
        var parts = new List<string>();
        for (CategoryNode? cur = n; cur != null; cur = ParentOf(s, cur)) parts.Insert(0, cur.Name);
        return string.Join(" > ", parts);
    }

    public static string NameKey(string s) => new(TextNormalizer.Unaccent(s).Where(char.IsLetterOrDigit).ToArray());
    static string[] Split(string path) => path.Split(" > ", StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    public static CategoryNode? FindByPath(CatalogSnapshot s, string path)
    {
        List<CategoryNode> level = s.Categories;
        CategoryNode? hit = null;
        foreach (var part in Split(path))
        {
            hit = level.FirstOrDefault(n => NameKey(n.Name) == NameKey(part));
            if (hit is null) return null;
            level = hit.Children;
        }
        return hit;
    }

    /// <summary>Tìm theo đường dẫn tên, thiếu cấp nào thì tạo cấp đó.</summary>
    public static CategoryNode EnsurePath(CatalogSnapshot s, string path, IEnumerable<string>? reservedCodes = null)
    {
        List<CategoryNode> level = s.Categories;
        CategoryNode? parent = null;
        foreach (var part in Split(path))
        {
            var hit = level.FirstOrDefault(n => NameKey(n.Name) == NameKey(part));
            if (hit is null)
            {
                hit = new CategoryNode { Id = "U" + Guid.NewGuid().ToString("N")[..8], Name = part, Level = (parent?.Level ?? 0) + 1, Code = NewCategoryCode(s, parent, part, reservedCodes) };
                level.Add(hit);
            }
            parent = hit;
            level = hit.Children;
        }
        return parent ?? throw new EditException("Đường dẫn nhóm rỗng.");
    }

    public static bool IsAncestor(CategoryNode ancestor, CategoryNode node) =>
        Walk(ancestor.Children).Any(x => ReferenceEquals(x.node, node));

    public static string NewCategoryCode(CatalogSnapshot s, CategoryNode? parent, string name, IEnumerable<string>? reserved = null)
    {
        var used = Walk(s.Categories).Select(x => x.node.Code).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (reserved != null) used.UnionWith(reserved);
        return CodeGenerator.Unique((parent is null ? "" : parent.Code + ".") + CodeGenerator.Abbrev(name), used);
    }

    /// <summary>Mã sản phẩm kế tiếp trong nhóm: số thứ tự lớn nhất (kể cả mã đã dành riêng) + 1 — không dùng lại mã cũ.</summary>
    public static string NextProductCode(CatalogSnapshot s, CategoryNode cat, IEnumerable<string>? reserved = null)
    {
        var prefix = cat.Code + ".";
        var codes = AllProducts(s).Select(p => p.Code).Where(c => c.Length > 0).Concat(s.RetiredCodes).Concat(s.Dormant.Select(d => d.Code));
        if (reserved != null) codes = codes.Concat(reserved);
        int max = 0;
        foreach (var c in codes)
            if (c.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && c.Length == prefix.Length + 4 && int.TryParse(c[prefix.Length..], out var n) && n > max) max = n;
        return $"{prefix}{max + 1:0000}";
    }

    // ---------------- Gộp số liệu ----------------

    public static Product Combine(IReadOnlyList<Product> ps, string name, string code, bool byUser)
    {
        var main = ps.OrderByDescending(p => p.TotalAmountVnd).First();
        var r = new Product
        {
            Code = code,
            Name = name,
            ItemType = main.ItemType,
            Confidence = byUser ? 1.0 : ps.Min(p => p.Confidence),
            Note = byUser ? $"Gộp thủ công từ {ps.Count} sản phẩm." : main.Note,
            SourceGroupIds = ps.SelectMany(p => p.SourceGroupIds).Distinct().ToList(),
            AliasKeys = ps.SelectMany(p => p.AliasKeys).Distinct().ToList(),
            NameLocked = ps.Any(p => p.NameLocked),
            CategoryLocked = ps.Any(p => p.CategoryLocked),
            UserMerged = byUser || ps.Any(p => p.UserMerged),
        };
        if (ps.All(p => p.Members.Count > 0))
        {
            r.Members = ps.SelectMany(p => p.Members).ToList();
            ProductMath.Recompute(r);
            r.Attributes = ProductMath.CommonAttrs(r.Members);
        }
        else
        {
            // Danh mục cũ chưa lưu thành phần: cộng dồn số liệu.
            var withAvg = ps.Where(p => p.AvgPrice > 0).ToList();
            int weight = withAvg.Sum(p => Math.Max(1, p.InvoiceCount));
            r.Unit = ps.Select(p => p.Unit).FirstOrDefault(u => u.Length > 0) ?? "";
            r.ItemTypeLabel = main.ItemTypeLabel;
            r.Attributes = new Dictionary<string, string>(main.Attributes);
            r.Sold = ps.Any(p => p.Sold);
            r.Purchased = ps.Any(p => p.Purchased);
            r.ItemCodes = ps.SelectMany(p => p.ItemCodes).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            r.RawNames = ps.SelectMany(p => p.RawNames).GroupBy(v => v.Name).Select(g => new NameVariant { Name = g.Key, Count = g.Sum(v => v.Count) })
                           .OrderByDescending(v => v.Count).Take(20).ToList();
            r.InvoiceCount = ps.Sum(p => p.InvoiceCount);
            r.PromoCount = ps.Sum(p => p.PromoCount);
            r.TotalQty = ps.Sum(p => p.TotalQty);
            r.TotalAmountVnd = ps.Sum(p => p.TotalAmountVnd);
            r.MinPrice = ps.Where(p => p.MinPrice > 0).Select(p => p.MinPrice).DefaultIfEmpty(0).Min();
            r.MaxPrice = ps.Select(p => p.MaxPrice).DefaultIfEmpty(0).Max();
            r.AvgPrice = weight > 0 ? Math.Round(withAvg.Sum(p => p.AvgPrice * Math.Max(1, p.InvoiceCount)) / weight, 0) : 0;
            r.VatRates = ps.SelectMany(p => p.VatRates).Distinct().OrderBy(v => v).ToList();
            r.FirstDate = ps.Min(p => p.FirstDate);
            r.LastDate = ps.Max(p => p.LastDate);
        }
        r.NeedsReview = !byUser && ps.Any(p => p.NeedsReview);
        return r;
    }

    /// <summary>Đếm lại, bỏ nhóm rỗng, tính lại cấp, sắp xếp sản phẩm theo mã và thống kê.</summary>
    public static void Recount(CatalogSnapshot s)
    {
        void Prune(List<CategoryNode> list)
        {
            foreach (var x in list) Prune(x.Children);
            list.RemoveAll(x => x.Products.Count == 0 && x.Children.Count == 0);
        }
        int Count(CategoryNode n) => n.TotalProducts = n.Products.Count + n.Children.Sum(Count);
        void Levels(List<CategoryNode> list, int lv)
        {
            foreach (var x in list)
            {
                x.Level = lv;
                x.Products.Sort((a, b) => string.CompareOrdinal(a.Code, b.Code));
                Levels(x.Children, lv + 1);
            }
        }
        Prune(s.Categories);
        foreach (var r in s.Categories) Count(r);
        Levels(s.Categories, 1);
        var all = AllProducts(s).ToList();
        s.Stats.Products = all.Count;
        s.Stats.Categories = Walk(s.Categories).Count();
        s.Stats.NeedsReview = all.Count(p => p.NeedsReview);
    }

    static void RemapPartners(CatalogSnapshot s, IReadOnlyDictionary<string, (string code, string name)> map)
    {
        foreach (var partner in s.Partners)
        {
            if (!partner.TopProducts.Any(t => map.ContainsKey(t.ProductCode))) continue;
            partner.TopProducts = partner.TopProducts
                .Select(t => map.TryGetValue(t.ProductCode, out var m)
                    ? new PartnerProduct { ProductCode = m.code, ProductName = m.name, Direction = t.Direction, AmountVnd = t.AmountVnd } : t)
                .GroupBy(t => (t.ProductCode, t.Direction))
                .Select(g => new PartnerProduct { ProductCode = g.Key.ProductCode, ProductName = g.First().ProductName, Direction = g.Key.Direction, AmountVnd = g.Sum(x => x.AmountVnd) })
                .OrderByDescending(t => t.AmountVnd).ToList();
        }
    }

    static EditItem Item(CatalogSnapshot s, Product p, CategoryNode owner) => new()
    {
        Code = p.Code, Name = p.Name, Path = PathOf(s, owner), Keys = p.AliasKeys.ToList(), Attributes = new(p.Attributes),
    };

    static EditEntry Log(CatalogSnapshot s, string op, string action, string detail, List<EditItem> items, string? code = null, string? name = null, string? path = null)
    {
        var e = new EditEntry { Id = Guid.NewGuid().ToString("N"), At = DateTime.Now, Op = op, Action = action, Detail = detail, Items = items, ResultCode = code, ResultName = name, ResultPath = path };
        s.Edits.Add(e);
        if (s.Edits.Count > 500) s.Edits.RemoveRange(0, s.Edits.Count - 500);
        return e;
    }

    static (Product product, CategoryNode owner) Need(CatalogSnapshot s, string code) =>
        FindProduct(s, code) ?? throw new EditException($"Không tìm thấy sản phẩm {code}.");

    static CategoryNode NeedCat(CatalogSnapshot s, string code) =>
        FindCategory(s, code) ?? throw new EditException($"Không tìm thấy nhóm {code}.");

    // ---------------- Thao tác sản phẩm ----------------

    /// <summary>Gộp ≥ 2 sản phẩm thành 1 (giữ mã nhỏ nhất). Tên mới tùy chọn; nhóm đích tùy chọn (mặc định nhóm của mã giữ lại).</summary>
    public static EditEntry MergeProducts(CatalogSnapshot s, IReadOnlyList<string> codes, string? newName, string? targetCategoryCode)
    {
        var found = codes.Distinct(StringComparer.OrdinalIgnoreCase).Select(c => Need(s, c)).ToList();
        if (found.Count < 2) throw new EditException("Chọn ít nhất 2 sản phẩm để gộp.");
        var keep = found.OrderBy(f => f.product.Code, StringComparer.Ordinal).First();
        var target = string.IsNullOrWhiteSpace(targetCategoryCode) ? keep.owner : NeedCat(s, targetCategoryCode!);
        var name = string.IsNullOrWhiteSpace(newName) ? keep.product.Name : newName!.Trim();
        var items = found.Select(f => Item(s, f.product, f.owner)).ToList();
        var merged = Combine(found.Select(f => f.product).ToList(), name, keep.product.Code, byUser: true);
        merged.NameLocked |= !string.IsNullOrWhiteSpace(newName);
        merged.CategoryLocked = true;      // giữ ở nhóm người dùng thấy, kể cả khi AI lần sau xếp khác
        foreach (var (p, owner) in found) owner.Products.Remove(p);
        target.Products.Add(merged);
        s.RetiredCodes.AddRange(found.Select(f => f.product.Code).Where(c => !c.Equals(merged.Code, StringComparison.OrdinalIgnoreCase)));
        // Người dùng gộp lại những gì từng tách → bỏ luật "giữ riêng" mâu thuẫn (thao tác gần nhất thắng).
        var keys = merged.AliasKeys.ToHashSet();
        s.KeepApart.RemoveAll(r => r.KeysA.Any(keys.Contains) && r.KeysB.Any(keys.Contains));
        RemapPartners(s, found.ToDictionary(f => f.product.Code, _ => (merged.Code, merged.Name), StringComparer.OrdinalIgnoreCase));
        Recount(s);
        var path = PathOf(s, target);
        return Log(s, "merge_products", "Gộp sản phẩm", $"{string.Join(", ", found.Select(f => f.product.Code))} → {merged.Code} \"{merged.Name}\" ({path})",
                   items, merged.Code, merged.Name, path);
    }

    /// <summary>
    /// Tách sản phẩm (người dùng muốn để chi tiết). memberKeys rỗng = tách mọi thành phần thành sản phẩm riêng;
    /// có memberKeys = tách các thành phần đó ra 1 sản phẩm mới (tên newName). Ghi KeepApartRule để lần sau AI không gộp lại.
    /// </summary>
    public static EditEntry SplitProduct(CatalogSnapshot s, string code, IReadOnlyList<string>? memberKeys, string? newName)
    {
        var (p, owner) = Need(s, code);
        if (p.Members.Count < 2)
            throw new EditException(p.Members.Count == 0
                ? "Sản phẩm này thuộc danh mục tạo từ phiên bản cũ (chưa lưu thành phần) — tạo lại danh mục rồi tách."
                : "Sản phẩm chỉ có 1 mặt hàng gốc, không tách được.");
        bool partial = memberKeys is { Count: > 0 };
        var item = Item(s, p, owner);
        var partitions = new List<List<ProductMember>>();
        if (partial)
        {
            var sel = p.Members.Where(m => memberKeys!.Contains(m.Key)).ToList();
            if (sel.Count == 0 || sel.Count == p.Members.Count) throw new EditException("Chọn một phần (không phải tất cả) mặt hàng gốc để tách ra.");
            partitions.Add(p.Members.Except(sel).ToList());   // phần còn lại giữ mã + tên cũ
            partitions.Add(sel);
        }
        else partitions.AddRange(p.Members.OrderByDescending(m => m.TotalAmountVnd).Select(m => new List<ProductMember> { m }));

        var created = new List<Product>();
        owner.Products.Remove(p);
        for (int i = 0; i < partitions.Count; i++)
        {
            var ms = partitions[i];
            bool first = i == 0;
            var main = ms.OrderByDescending(m => m.TotalAmountVnd).First();
            var name = partial && first ? p.Name
                     : partial && !string.IsNullOrWhiteSpace(newName) ? newName!.Trim()
                     : main.Name;
            var np = new Product
            {
                Code = first ? p.Code : "",
                Name = name,
                ItemType = main.ItemType.Length > 0 ? main.ItemType : p.ItemType,
                Members = ms,
                Confidence = 1.0,
                Note = $"Tách thủ công từ {p.Code}.",
                NameLocked = (partial && first && p.NameLocked) || (partial && !first && !string.IsNullOrWhiteSpace(newName)),
                CategoryLocked = true,
                UserMerged = ms.Count > 1 && p.UserMerged,
            };
            ProductMath.Recompute(np);
            np.Attributes = ms.Count == 1 ? new(ms[0].Attributes) : ProductMath.CommonAttrs(ms);
            owner.Products.Add(np);
            if (!first) np.Code = NextProductCode(s, owner);
            created.Add(np);
        }
        // Mỗi phần giữ riêng với các phần còn lại.
        foreach (var c in created)
        {
            var others = created.Where(o => !ReferenceEquals(o, c)).ToList();
            s.KeepApart.Add(new KeepApartRule
            {
                KeysA = c.AliasKeys.ToList(), KeysB = others.SelectMany(o => o.AliasKeys).Distinct().ToList(),
                NameA = c.Name, NameB = string.Join(" ; ", others.Select(o => o.Name)), At = DateTime.Now,
            });
            if (partial) break;   // tách 2 phần: 1 luật là đủ
        }
        Recount(s);
        return Log(s, "split_product", "Tách sản phẩm", $"{p.Code} \"{p.Name}\" → {string.Join(", ", created.Select(c => $"{c.Code} \"{c.Name}\""))}",
                   new() { item }, string.Join(",", created.Select(c => c.Code)), string.Join(" ; ", created.Select(c => c.Name)), PathOf(s, owner));
    }

    public static EditEntry MoveProducts(CatalogSnapshot s, IReadOnlyList<string> codes, string targetCategoryCode)
    {
        var target = NeedCat(s, targetCategoryCode);
        var items = new List<EditItem>();
        foreach (var code in codes.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var (p, owner) = Need(s, code);
            items.Add(Item(s, p, owner));
            p.CategoryLocked = true;
            if (ReferenceEquals(owner, target)) continue;
            owner.Products.Remove(p);
            target.Products.Add(p);
        }
        if (items.Count == 0) throw new EditException("Chọn sản phẩm cần chuyển.");
        Recount(s);
        var path = PathOf(s, target);
        return Log(s, "move_products", "Chuyển nhóm", $"{string.Join(", ", items.Select(i => i.Code))} → {path}", items, null, null, path);
    }

    public static EditEntry RenameProduct(CatalogSnapshot s, string code, string name)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new EditException("Tên sản phẩm không được trống.");
        var (p, owner) = Need(s, code);
        var item = Item(s, p, owner);
        p.Name = name.Trim();
        p.NameLocked = true;
        RemapPartners(s, new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase) { [p.Code] = (p.Code, p.Name) });
        return Log(s, "rename_product", "Đổi tên sản phẩm", $"{p.Code}: \"{item.Name}\" → \"{p.Name}\"", new() { item }, p.Code, p.Name, item.Path);
    }

    // ---------------- Duyệt ----------------

    /// <summary>
    /// Duyệt sản phẩm (kết quả AI đúng): khóa tên + nhóm, bỏ cờ "cần duyệt", đồng ý luôn các mục tự áp đang chờ của sản phẩm.
    /// Lần tạo / cập nhật sau giữ nguyên như đã duyệt — tín hiệu "đúng" cho bộ nhớ thói quen.
    /// </summary>
    public static EditEntry ApproveProducts(CatalogSnapshot s, IReadOnlyList<string> codes, string? user = null)
    {
        var items = new List<EditItem>();
        foreach (var code in codes.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var (p, owner) = Need(s, code);
            items.Add(Item(s, p, owner));
            p.NeedsReview = false;
            p.Confidence = 1;
            p.NameLocked = true;
            p.CategoryLocked = true;
            foreach (var r in s.Reviews.Where(r => r.Status == "pending" && r.ProductCode.Equals(code, StringComparison.OrdinalIgnoreCase)))
                (r.Status, r.DecidedAt, r.DecidedBy) = ("accepted", DateTime.Now, user);
        }
        if (items.Count == 0) throw new EditException("Chọn sản phẩm cần duyệt.");
        Recount(s);
        return Log(s, "approve_products", "Duyệt sản phẩm", $"{items.Count} sản phẩm: {string.Join(", ", items.Take(8).Select(i => i.Code))}{(items.Count > 8 ? "…" : "")}", items);
    }

    /// <summary>
    /// Đồng ý / không đồng ý với thay đổi hệ thống tự áp.
    /// Không đồng ý với "tự gộp theo thói quen" / "AI xếp vào sản phẩm có sẵn" → tách mặt hàng đó ra thành sản phẩm riêng + luật để riêng
    /// (lần sau không gộp như vậy nữa). Không đồng ý với "AI tạo sản phẩm mới" → giữ cờ cần duyệt để kế toán sửa tay.
    /// </summary>
    public static EditEntry DecideReviews(CatalogSnapshot s, IReadOnlyList<string> ids, bool accept, string? user = null)
    {
        var list = s.Reviews.Where(r => r.Status == "pending" && ids.Contains(r.Id)).ToList();
        if (list.Count == 0) throw new EditException("Không có mục nào đang chờ duyệt trong số đã chọn.");
        var items = new List<EditItem>();
        int split = 0;
        foreach (var r in list)
        {
            var found = FindProduct(s, r.ProductCode);
            if (found is { } f) items.Add(Item(s, f.product, f.owner));
            if (accept)
            {
                if (r.Kind == "ai-new" && found is { } fa)
                {
                    fa.product.NeedsReview = false;
                    fa.product.Confidence = 1;
                    fa.product.NameLocked = true;
                    fa.product.CategoryLocked = true;
                }
            }
            else if (r.Kind is "habit" or "ai-existing" && found is { } fr && r.MemberKey != null
                     && fr.product.Members.Count > 1 && fr.product.Members.Any(m => m.Key == r.MemberKey))
            {
                SplitProduct(s, r.ProductCode, new[] { r.MemberKey }, null);
                split++;
            }
            else if (found is { } fn) fn.product.NeedsReview = true;
            (r.Status, r.DecidedAt, r.DecidedBy) = (accept ? "accepted" : "rejected", DateTime.Now, user);
        }
        Recount(s);
        var detail = $"{list.Count} mục: " + string.Join("; ", list.Take(5).Select(r => $"\"{r.ItemName}\" → {r.ProductCode}")) + (list.Count > 5 ? "…" : "") +
                     (split > 0 ? $" — tách riêng {split} mặt hàng, lần sau không gộp như vậy" : "");
        return Log(s, accept ? "review_accept" : "review_reject", accept ? "Đồng ý thay đổi tự động" : "Không đồng ý thay đổi tự động", detail, items);
    }

    // ---------------- Thao tác nhóm ----------------

    /// <summary>
    /// Gộp nhóm: có targetCode → gộp các nhóm nguồn vào nhóm đích (A ▸ B);
    /// không có → tạo nhóm mới tên newName (dưới parentCode, mặc định cùng cha với các nguồn) và gom các nguồn vào đó.
    /// Sản phẩm và nhóm con của nguồn chuyển sang đích; ghi CategoryRule để lần tạo sau áp lại.
    /// </summary>
    public static EditEntry MergeCategories(CatalogSnapshot s, IReadOnlyList<string> sourceCodes, string? targetCode, string? newName, string? parentCode)
    {
        var sources = sourceCodes.Distinct(StringComparer.OrdinalIgnoreCase).Select(c => NeedCat(s, c)).ToList();
        if (sources.Count == 0) throw new EditException("Chọn nhóm cần gộp.");
        CategoryNode target;
        if (!string.IsNullOrWhiteSpace(targetCode))
        {
            target = NeedCat(s, targetCode!);
            sources.RemoveAll(x => ReferenceEquals(x, target));
            if (sources.Count == 0) throw new EditException("Nhóm đích trùng nhóm nguồn.");
        }
        else
        {
            if (string.IsNullOrWhiteSpace(newName)) throw new EditException("Nhập tên nhóm mới.");
            CategoryNode? parent;
            if (!string.IsNullOrWhiteSpace(parentCode)) parent = NeedCat(s, parentCode!);
            else
            {
                var parents = sources.Select(x => ParentOf(s, x)).Distinct().ToList();
                parent = parents.Count == 1 ? parents[0] : null;
            }
            if (parent != null && sources.Any(x => ReferenceEquals(x, parent) || IsAncestor(x, parent)))
                throw new EditException("Nhóm cha của nhóm mới không được là một trong các nhóm đang gộp.");
            target = EnsurePath(s, (parent is null ? "" : PathOf(s, parent) + " > ") + newName!.Trim());
            if (sources.Any(x => ReferenceEquals(x, target))) { sources.RemoveAll(x => ReferenceEquals(x, target)); if (sources.Count == 0) throw new EditException("Tên nhóm mới trùng nhóm đang gộp."); }
        }
        if (sources.Any(x => IsAncestor(x, target))) throw new EditException("Không thể gộp nhóm cha vào nhóm con của chính nó.");

        var targetPath = PathOf(s, target);
        var items = new List<EditItem>();
        foreach (var src in sources)
        {
            var srcPath = PathOf(s, src);
            items.Add(new EditItem { Code = src.Code, Name = src.Name, Path = srcPath,
                                     Keys = Walk(new[] { src }).SelectMany(x => x.node.Products).SelectMany(p => p.AliasKeys).Take(50).ToList() });
            foreach (var p in Walk(new[] { src }).SelectMany(x => x.node.Products)) p.CategoryLocked = true;
            target.Products.AddRange(src.Products);
            src.Products.Clear();
            target.Children.AddRange(src.Children);
            src.Children.Clear();
            (ParentOf(s, src)?.Children ?? s.Categories).Remove(src);
            s.CategoryRules.Add(new CategoryRule { Op = "merge", SourcePath = srcPath, TargetPath = targetPath, At = DateTime.Now });
        }
        Recount(s);
        return Log(s, "merge_categories", "Gộp nhóm", $"{string.Join(" ; ", items.Select(i => i.Path))} → {targetPath}", items, target.Code, target.Name, targetPath);
    }

    public static EditEntry RenameCategory(CatalogSnapshot s, string code, string newName)
    {
        if (string.IsNullOrWhiteSpace(newName)) throw new EditException("Tên nhóm không được trống.");
        var c = NeedCat(s, code);
        var oldPath = PathOf(s, c);
        var oldName = c.Name;
        c.Name = newName.Trim();
        var newPath = PathOf(s, c);
        // Quy tắc cũ trỏ tới đường dẫn cũ → đổi theo.
        foreach (var r in s.CategoryRules)
            if (r.TargetPath != null && (r.TargetPath == oldPath || r.TargetPath.StartsWith(oldPath + " > ")))
                r.TargetPath = newPath + r.TargetPath[oldPath.Length..];
        s.CategoryRules.Add(new CategoryRule { Op = "rename", SourcePath = oldPath, NewName = c.Name, At = DateTime.Now });
        return Log(s, "rename_category", "Đổi tên nhóm", $"{oldPath} → {c.Name}", new() { new EditItem { Code = c.Code, Name = oldName, Path = oldPath } }, c.Code, c.Name, newPath);
    }
}

/// <summary>
/// Bộ nhớ danh mục theo MST (lớp "cứng" của HITL): ở mỗi lần tạo lại, nhận lại sản phẩm cũ qua AliasKeys
/// (tên gốc chuẩn hóa | ĐVT; dự phòng: trùng tên chuẩn + ĐVT) để GIỮ MÃ, giữ tên / nhóm người dùng đã chọn,
/// gộp lại những gì đã gộp, áp lại quy tắc nhóm, giữ mã nhóm theo đường dẫn.
/// Sản phẩm mới nhận mã tiếp theo trong nhóm, không bao giờ dùng lại mã cũ.
/// </summary>
public static class CatalogMemory
{
    public static string Apply(CatalogSnapshot cur, CatalogSnapshot prev, IDictionary<string, Product> productByGroup)
    {
        cur.CategoryRules = prev.CategoryRules.ToList();
        cur.KeepApart = prev.KeepApart.ToList();
        cur.Edits = prev.Edits.ToList();
        cur.RetiredCodes = prev.RetiredCodes.ToList();

        // 1) Quy tắc nhóm (đúng thứ tự người dùng đã làm).
        int rules = 0;
        foreach (var r in cur.CategoryRules)
        {
            var src = CatalogEditor.FindByPath(cur, r.SourcePath);
            if (src is null) continue;
            if (r.Op == "rename" && !string.IsNullOrWhiteSpace(r.NewName)) { src.Name = r.NewName!; rules++; }
            else if (r.Op == "merge" && !string.IsNullOrWhiteSpace(r.TargetPath))
            {
                var target = CatalogEditor.EnsurePath(cur, r.TargetPath!);
                if (ReferenceEquals(target, src) || CatalogEditor.IsAncestor(src, target)) continue;
                target.Products.AddRange(src.Products); src.Products.Clear();
                target.Children.AddRange(src.Children); src.Children.Clear();
                (CatalogEditor.ParentOf(cur, src)?.Children ?? cur.Categories).Remove(src);
                rules++;
            }
        }

        // 2) Sản phẩm: nhận lại theo AliasKeys, dự phòng theo tên chuẩn + ĐVT.
        var prevItems = CatalogEditor.Walk(prev.Categories)
            .SelectMany(x => x.node.Products.Select(p => (p, path: CatalogEditor.PathOf(prev, x.node)))).ToList();
        // Sản phẩm tạm vắng ở lần trước cũng được nhận lại (quay lại thì giữ mã cũ).
        prevItems.AddRange(prev.Dormant.Select(d => (new Product
        {
            Code = d.Code, Name = d.Name, Unit = d.Unit, AliasKeys = d.AliasKeys, NameLocked = d.NameLocked,
            CategoryLocked = d.CategoryLocked, UserMerged = d.UserMerged, LastDate = d.LastDate, Confidence = 1,
        }, d.Path)));
        var byAlias = new Dictionary<string, int>();
        var byName = new Dictionary<string, int>();
        for (int i = 0; i < prevItems.Count; i++)
        {
            foreach (var a in prevItems[i].p.AliasKeys) byAlias.TryAdd(a, i);
            byName.TryAdd(CatalogEditor.NameKey(prevItems[i].p.Name) + "|" + prevItems[i].p.Unit.ToLowerInvariant(), i);
        }
        var reserved = prevItems.Select(x => x.p.Code).Where(c => c.Length > 0).Concat(prev.RetiredCodes).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var curItems = CatalogEditor.Walk(cur.Categories).SelectMany(x => x.node.Products.Select(p => (p, owner: x.node))).ToList();
        int MatchOf(Product p)
        {
            var hit = p.AliasKeys.Where(byAlias.ContainsKey).Select(a => byAlias[a]).GroupBy(i => i)
                       .OrderByDescending(g => g.Count()).Select(g => g.Key).DefaultIfEmpty(-1).First();
            return hit >= 0 ? hit : byName.TryGetValue(CatalogEditor.NameKey(p.Name) + "|" + p.Unit.ToLowerInvariant(), out var n) ? n : -1;
        }
        var matched = new HashSet<Product>();
        var usedPrev = new HashSet<int>();
        var moves = new List<(Product p, CategoryNode from, string path)>();
        int reused = 0, remerged = 0;
        foreach (var grp in curItems.Select(ci => (ci, idx: MatchOf(ci.p))).Where(m => m.idx >= 0).GroupBy(m => m.idx))
        {
            var (pp, ppath) = prevItems[grp.Key];
            usedPrev.Add(grp.Key);
            var list = grp.Select(m => m.ci).OrderByDescending(x => x.p.TotalAmountVnd).ToList();
            if (list.Count > 1)
            {
                // Người dùng đã tách các phần này (KeepApart) → không gộp lại; chỉ phần lớn nhất nhận mã cũ.
                var keysets = list.Select(x => x.p.AliasKeys.ToHashSet()).ToList();
                bool apart = cur.KeepApart.Any(r => keysets.Any(a => r.KeysA.Any(a.Contains)) && keysets.Any(b => r.KeysB.Any(b.Contains)));
                if (apart) list = list.Take(1).ToList();
            }
            Product target;
            CategoryNode owner;
            if (list.Count > 1)
            {
                // Lần trước là 1 sản phẩm (AI hoặc người dùng đã gộp) → gộp lại cho nhất quán.
                var combined = CatalogEditor.Combine(list.Select(x => x.p).ToList(), pp.Name, pp.Code, byUser: false);
                owner = list[0].owner;
                foreach (var x in list) x.owner.Products.Remove(x.p);
                owner.Products.Add(combined);
                foreach (var key in productByGroup.Where(kv => list.Any(x => ReferenceEquals(x.p, kv.Value))).Select(kv => kv.Key).ToList())
                    productByGroup[key] = combined;
                target = combined;
                remerged += list.Count - 1;
            }
            else (target, owner) = (list[0].p, list[0].owner);

            target.Code = pp.Code;
            if (pp.NameLocked) { target.Name = pp.Name; target.NameLocked = true; }
            if (pp.UserMerged) { target.UserMerged = true; target.Confidence = Math.Max(target.Confidence, pp.Confidence); target.NeedsReview = false; }
            if (pp.CategoryLocked) { target.CategoryLocked = true; moves.Add((target, owner, ppath)); }
            matched.Add(target);
            reused++;
        }

        // 3) Mã nhóm: cùng đường dẫn → giữ mã cũ; nhóm mới tránh mọi mã cũ.
        var prevCatCodes = new Dictionary<string, string>();
        foreach (var (n, _) in CatalogEditor.Walk(prev.Categories)) prevCatCodes.TryAdd(CatalogEditor.PathOf(prev, n), n.Code);
        var reservedCats = prevCatCodes.Values.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var assigned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Codes(List<CategoryNode> list, CategoryNode? parent, string parentPath)
        {
            foreach (var n in list)
            {
                var path = parentPath.Length == 0 ? n.Name : parentPath + " > " + n.Name;
                if (prevCatCodes.TryGetValue(path, out var old) && assigned.Add(old)) n.Code = old;
                else
                {
                    var used = new HashSet<string>(reservedCats.Concat(assigned), StringComparer.OrdinalIgnoreCase);
                    n.Code = CodeGenerator.Unique((parent is null ? "" : parent.Code + ".") + CodeGenerator.Abbrev(n.Name), used);
                    assigned.Add(n.Code);
                }
                Codes(n.Children, n, path);
            }
        }
        Codes(cur.Categories, null, "");

        // 4) Nhóm người dùng đã chọn (chuyển nhóm / gộp vào nhóm).
        foreach (var (p, from, path) in moves)
        {
            var dest = CatalogEditor.FindByPath(cur, path);
            if (dest is null)
            {
                dest = CatalogEditor.EnsurePath(cur, path, reservedCats.Concat(assigned));
                if (prevCatCodes.TryGetValue(path, out var oldCode) && !assigned.Contains(oldCode)) dest.Code = oldCode;
                assigned.Add(dest.Code);
            }
            if (!ReferenceEquals(dest, from)) { from.Products.Remove(p); dest.Products.Add(p); }
        }

        // 5) Sản phẩm mới: mã tiếp theo trong nhóm, tránh mọi mã cũ.
        var fresh = CatalogEditor.Walk(cur.Categories).SelectMany(x => x.node.Products.Where(p => !matched.Contains(p)).Select(p => (p, owner: x.node))).ToList();
        foreach (var (p, _) in fresh) p.Code = "";
        foreach (var (p, owner) in fresh.OrderBy(x => x.owner.Code, StringComparer.Ordinal).ThenByDescending(x => x.p.TotalAmountVnd))
            p.Code = CatalogEditor.NextProductCode(cur, owner, reserved);

        // 6) Sản phẩm cũ không xuất hiện lần này → tạm vắng (giữ mã để khi quay lại nhận đúng).
        cur.Dormant = prevItems.Where((x, i) => !usedPrev.Contains(i) && x.p.Code.Length > 0)
            .Select(x => new DormantProduct
            {
                Code = x.p.Code, Name = x.p.Name, Unit = x.p.Unit, Path = x.path, AliasKeys = x.p.AliasKeys.ToList(),
                NameLocked = x.p.NameLocked, CategoryLocked = x.p.CategoryLocked, UserMerged = x.p.UserMerged, LastDate = x.p.LastDate,
            })
            .OrderByDescending(d => d.LastDate).Take(5000).ToList();

        CatalogEditor.Recount(cur);
        return $"Bộ nhớ danh mục: giữ mã {reused} sản phẩm, gộp lại {remerged} theo lần trước, {fresh.Count} sản phẩm mới, {cur.Dormant.Count} tạm vắng; " +
               $"áp {rules} quy tắc nhóm, {cur.KeepApart.Count} luật để chi tiết, {moves.Count} sản phẩm giữ nhóm người dùng chọn.";
    }
}

/// <summary>
/// Lớp "mềm" của HITL: tóm tắt thói quen chỉnh sửa (trạng thái mới nhất — mâu thuẫn đã giải quyết theo thao tác gần nhất)
/// thành vài chục dòng chèn vào prompt, để AI tự làm giống vậy với cả mặt hàng MỚI tương tự (size mới, gói mới…).
/// Không fine-tune model.
/// </summary>
public static class PreferenceDigest
{
    static readonly Dictionary<string, string> AxisVi = new()
    {
        ["size"] = "kích cỡ", ["duration"] = "thời hạn", ["spec"] = "quy cách", ["package"] = "đóng gói", ["brand"] = "hãng",
        ["color"] = "màu", ["audience"] = "đối tượng", ["quota"] = "hạn mức",
    };

    static string Q(string s) => "\"" + TextNormalizer.Cell(s, 90) + "\"";
    static string Axes(IEnumerable<string> axes) => string.Join(", ", axes.Select(a => AxisVi.TryGetValue(a, out var v) ? v : a));

    public static string? Build(CatalogSnapshot s, int maxLines = 60)
    {
        var lines = new List<(DateTime at, string text)>();
        var lastEdit = new Dictionary<string, DateTime>();
        foreach (var e in s.Edits)
            foreach (var c in (e.ResultCode ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Concat(e.Items.Select(i => i.Code)))
                lastEdit[c] = e.At;
        DateTime At(Product p) => lastEdit.TryGetValue(p.Code, out var t) ? t : DateTime.MinValue;

        foreach (var (node, _) in CatalogEditor.Walk(s.Categories))
        {
            var path = CatalogEditor.PathOf(s, node);
            foreach (var p in node.Products)
            {
                if (p.UserMerged)
                {
                    var names = (p.Members.Count > 0 ? p.Members.Select(m => m.Name) : p.RawNames.Select(v => v.Name))
                                .Distinct(StringComparer.OrdinalIgnoreCase).Take(6).ToList();
                    var axes = ProductMath.DiffAxes(p.Members.Select(m => (IReadOnlyDictionary<string, string>)m.Attributes));
                    var hint = axes.Count > 0 ? $" Mặt hàng mới cùng loại chỉ khác {Axes(axes)} cũng gộp vào đây." : " Mặt hàng mới cùng loại cũng gộp vào đây.";
                    lines.Add((At(p), $"- GỘP: {string.Join(", ", names.Select(Q))} → 1 sản phẩm {Q(p.Name)} (nhóm {Q(path)}). Dùng đúng tên chuẩn này.{hint}"));
                }
                else if (p.NameLocked)
                {
                    var raw = p.Members.Count > 0 ? p.Members.OrderByDescending(m => m.InvoiceCount).First().Name : p.RawNames.FirstOrDefault()?.Name ?? "";
                    if (raw.Length > 0 && CatalogEditor.NameKey(raw) != CatalogEditor.NameKey(p.Name))
                        lines.Add((At(p), $"- TÊN: mặt hàng {Q(raw)} đặt tên chuẩn {Q(p.Name)}; mặt hàng tương tự đặt tên theo cách này."));
                }
            }
            var locked = node.Products.Where(p => p.CategoryLocked && !p.UserMerged).ToList();
            if (locked.Count > 0)
                lines.Add((locked.Max(At), $"- NHÓM {Q(path)} gồm: {string.Join(", ", locked.Take(5).Select(p => Q(p.Name)))}" +
                                           $"{(locked.Count > 5 ? $" (+{locked.Count - 5})" : "")} — mặt hàng cùng loại xếp vào nhóm này."));
        }
        foreach (var r in s.KeepApart)
            lines.Add((r.At, $"- ĐỂ CHI TIẾT: {Q(r.NameA)} và {Q(r.NameB)} là các sản phẩm RIÊNG — không gộp; biến thể mới cùng loại cũng để riêng."));
        foreach (var r in s.CategoryRules)
        {
            var last = r.SourcePath.Split(" > ").Last();
            if (r.Op == "merge" && r.TargetPath != null)
                lines.Add((r.At, $"- NHÓM: không tạo nhóm {Q(last)}; mặt hàng loại này xếp vào {Q(r.TargetPath)}."));
            else if (r.Op == "rename" && r.NewName != null)
                lines.Add((r.At, $"- NHÓM: dùng tên {Q(r.NewName)} thay cho {Q(last)}."));
        }
        if (lines.Count == 0) return null;
        var sb = new StringBuilder();
        foreach (var l in lines.OrderByDescending(l => l.at).Take(maxLines)) sb.AppendLine(TextNormalizer.Cell(l.text, 420));
        return sb.ToString().TrimEnd();
    }
}

/// <summary>Thuộc tính định giá / hạch toán dùng để ghép hàng bán ra ↔ mua vào (hãng, thời hạn, đối tượng, hạn mức).</summary>
public static class PricingAttrs
{
    static readonly Regex Dur = new(@"(\d+)\s*(nam|thang)\b", RegexOptions.Compiled);
    static readonly Regex QuotaRx = new(@"(\d[\d\.,]*)\s*(luot|hoa don|to\b|chu ky)", RegexOptions.Compiled);

    static string Attr(ItemClassification c, string key) =>
        c.Attributes != null && c.Attributes.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? TextNormalizer.Unaccent(v) : "";

    static string Text(ItemClassification c, ItemGroup g) => TextNormalizer.Unaccent(c.CanonicalName) + " | " + TextNormalizer.Unaccent(g.DisplayName);

    /// <summary>Thời hạn quy ra tháng (0 = không ghi).</summary>
    public static int Months(ItemClassification c, ItemGroup g)
    {
        foreach (var src in new[] { Attr(c, "duration"), TextNormalizer.Unaccent(c.CanonicalName), TextNormalizer.Unaccent(g.DisplayName) })
            if (Dur.Match(src) is { Success: true } m && int.TryParse(m.Groups[1].Value, out var n))
                return m.Groups[2].Value == "nam" ? n * 12 : n;
        return 0;
    }

    /// <summary>Đối tượng gói; không ghi = mặc định tổ chức.</summary>
    public static string Audience(ItemClassification c, ItemGroup g)
    {
        var s = Attr(c, "audience") + " " + Text(c, g);
        if (s.Contains("ca nhan")) return "ca_nhan";
        if (s.Contains("ho kinh doanh") || Regex.IsMatch(s, @"\bhkd\b")) return "ho_kinh_doanh";
        return "to_chuc";
    }

    /// <summary>Hạn mức: "unlimited", số (20000) hoặc rỗng.</summary>
    public static string Quota(ItemClassification c, ItemGroup g)
    {
        var s = Attr(c, "quota") + " | " + TextNormalizer.Unaccent(c.CanonicalName);
        if (s.Contains("khong gioi han")) return "unlimited";
        return QuotaRx.Match(s) is { Success: true } m ? new string(m.Groups[1].Value.Where(char.IsDigit).ToArray()) : "";
    }

    public static string Brand(ItemClassification c) => new(Attr(c, "brand").Where(char.IsLetterOrDigit).ToArray());

    /// <summary>Cùng thời hạn, cùng đối tượng; hạn mức và hãng không mâu thuẫn.</summary>
    public static bool Compatible(ItemGroup a, ItemClassification ca, ItemGroup b, ItemClassification cb)
    {
        if (Months(ca, a) != Months(cb, b)) return false;
        if (Audience(ca, a) != Audience(cb, b)) return false;
        string qa = Quota(ca, a), qb = Quota(cb, b);
        if (qa.Length > 0 && qb.Length > 0 && qa != qb) return false;
        string ba = Brand(ca), bb = Brand(cb);
        return ba.Length == 0 || bb.Length == 0 || ba == bb;
    }

    /// <summary>Mô tả gọn cho Agent 3: "hãng=IntrustCA; hạn=2 năm; đối tượng=tổ chức (mặc định); hạn mức=20000".</summary>
    public static string Describe(ItemGroup g, ItemClassification c)
    {
        var parts = new List<string>();
        var brand = c.Attributes != null && c.Attributes.TryGetValue("brand", out var b) && !string.IsNullOrWhiteSpace(b) ? b!.Trim() : "";
        if (brand.Length > 0) parts.Add("hãng=" + brand);
        var m = Months(c, g);
        if (m > 0) parts.Add("hạn=" + (m % 12 == 0 ? $"{m / 12} năm" : $"{m} tháng"));
        parts.Add("đối tượng=" + Audience(c, g) switch { "ca_nhan" => "cá nhân", "ho_kinh_doanh" => "hộ KD", _ => "tổ chức (mặc định)" });
        var q = Quota(c, g);
        if (q.Length > 0) parts.Add("hạn mức=" + (q == "unlimited" ? "không giới hạn" : q));
        return string.Join("; ", parts);
    }
}
