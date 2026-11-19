using System.Text;
using System.Text.RegularExpressions;

namespace Catalog.Core;

// =================================================================================================
// Bộ nhớ thói quen theo cấu trúc Zero-Mem (arXiv 2607.29377), không gọi LLM ở bất kỳ thao tác bộ nhớ nào:
//   - Nguồn gốc giữ nguyên: mỗi đơn vị bộ nhớ dựng TẤT ĐỊNH từ chỉnh sửa của người dùng (không để LLM tóm tắt).
//   - Hai cách nhìn: đồ thị thực thể ↔ đơn vị (lan tỏa + Personalized PageRank) và phân cấp thời gian (ngày → phiên → thao tác).
//   - Điều phối theo truy vấn (λ), trộn điểm, bổ sung bằng chứng (cặp gộp/tách đối lập, thao tác cùng phiên),
//     hiệu chỉnh trước khi đưa vào prompt và hiệu chỉnh kết quả AI sau khi đọc.
// Khác bài báo: không dùng NER (spaCy yếu với tiếng Việt) — thực thể lấy từ dữ liệu có cấu trúc (hãng, size, thời hạn, nhóm…).
// =================================================================================================

/// <summary>1 đơn vị bộ nhớ = 1 quyết định của người dùng (lượt / "turn" trong phân cấp thời gian).</summary>
public sealed class MemoryUnit
{
    public string Id { get; set; } = "";
    /// <summary>merge (gộp) · split (để chi tiết) · name (đổi tên) · category (chọn nhóm) · catrule (quy tắc nhóm)</summary>
    public string Kind { get; set; } = "";
    /// <summary>Dòng bằng chứng đưa vào prompt — sinh bằng mẫu cố định từ dữ liệu gốc.</summary>
    public string Text { get; set; } = "";
    /// <summary>Câu nguồn để so khớp: tên mặt hàng gốc và tên kết quả.</summary>
    public List<string> Sentences { get; set; } = new();
    public string? ResultName { get; set; }
    public string? ResultCode { get; set; }
    public string? ResultPath { get; set; }
    public List<string> AliasKeys { get; set; } = new();
    public List<string> ItemCodes { get; set; } = new();
    /// <summary>Trục khác biệt giữa các mặt hàng (size, color, number, duration…) — dùng để suy cho biến thể mới.</summary>
    public List<string> Axes { get; set; } = new();
    /// <summary>Phần đầu tên chung đã bỏ dấu, VD "ao thun dong phuc".</summary>
    public string FamilyKey { get; set; } = "";
    /// <summary>Họ tên tính theo TÊN GỐC trên hóa đơn (khi AI đặt tên chuẩn khác, VD "HĐĐT" ↔ "hóa đơn điện tử").</summary>
    public List<string> AltFamilies { get; set; } = new();
    public IEnumerable<string> Families => AltFamilies.Prepend(FamilyKey).Where(f => f.Length > 0);
    public DateTime At { get; set; }
    public string? User { get; set; }
    public string? EditId { get; set; }
    public string WindowId { get; set; } = "";
    public string EpisodeId { get; set; } = "";
    /// <summary>Thực thể "loại:giá trị", VD "head2:ao thun", "size:xl", "dur:24", "brand:intrustca".</summary>
    public List<string> Entities { get; set; } = new();
    /// <summary>Luật để chi tiết: tên 2 bên và token phân biệt của mỗi bên (có ở mọi mặt hàng bên này, không có ở bên kia), VD bên A {"s"}.</summary>
    public string? NameA { get; set; }
    public string? NameB { get; set; }
    public List<string> DistinctA { get; set; } = new();
    public List<string> DistinctB { get; set; } = new();
}

/// <summary>Từ vựng và trích thực thể tiếng Việt (bỏ dấu) cho tên hàng hóa.</summary>
public static class MemoryVocab
{
    static readonly HashSet<string> Sizes = new() { "xs", "s", "m", "l", "xl", "xxl", "xxxl", "2xl", "3xl", "4xl", "5xl", "6xl", "freesize", "free" };
    static readonly HashSet<string> StrongColors = new() { "navy", "trang", "xanh", "vang", "xam", "ghi", "hong", "tim", "cam", "nau", "kem", "bac", "reu", "ngoc" };
    static readonly HashSet<string> WeakColors = new() { "den", "do", "be", "la", "duong", "bien", "dam", "nhat", "sang", "toi", "than" };
    static readonly HashSet<string> Fillers = new() { "size", "co", "mau", "sz", "loai", "kich", "thuoc" };
    static readonly HashSet<string> Stop = new() { "va", "cua", "cho", "voi", "tai", "cac", "nhung", "mot", "theo" };
    /// <summary>Chữ đơn vị đứng ngay sau con số ("1 năm", "500 hóa đơn", "20.000 lượt", "3 years") — là phần đệm của trục số.</summary>
    static readonly HashSet<string> UnitWords = new() { "nam", "thang", "ngay", "to", "luot", "hoa", "don", "ky", "chu", "nguoi", "user", "lan",
                                                        "year", "years", "month", "months", "day", "days", "users" };
    static readonly Regex Dur = new(@"(\d+)\s*(nam|thang)\b", RegexOptions.Compiled);
    static readonly Regex Quota = new(@"(\d[\d\.,]*)\s*(luot|hoa don|to\b|chu ky)", RegexOptions.Compiled);
    static readonly Regex Spec = new(@"\b(\d+(?:[\.,]\d+)?)\s*(ml|l|lit|kg|g|gr|cm|mm|m2|m3|w|kw|v|gb|tb|inch|lon|chai)\b", RegexOptions.Compiled);

    public static List<string> Tokens(string? s) =>
        Regex.Split(TextNormalizer.Unaccent(s), @"[^a-z0-9]+").Where(t => t.Length > 0 && !Stop.Contains(t)).ToList();

    public static bool IsSize(string t, string? prev) => Sizes.Contains(t) && (t.Length >= 2 || prev is "size" or "co" or "sz");
    public static bool IsColor(string t, string? prev) => StrongColors.Contains(t) || (WeakColors.Contains(t) && prev is "mau" or "do" or "xanh");
    /// <summary>Số, kể cả viết tắt nghìn ("1k", "500k" — VD gói "WIN-1K" = 1.000 hóa đơn).</summary>
    public static bool IsNumber(string t) => t.Length > 0 && (t.All(char.IsDigit) || (t.Length >= 2 && t[^1] == 'k' && t[..^1].All(char.IsDigit)));

    /// <summary>
    /// Loại biến thể của 1 token: size | color | number | filler | null (không phải biến thể).
    /// Chữ đơn vị chỉ là đệm khi đứng sau số ("500 hóa đơn": cả "hóa" và "đơn"), không phải "truyền nhận hóa đơn điện tử".
    /// </summary>
    public static string? VariantClass(string t, string? prev, string? prev2 = null)
    {
        if (Fillers.Contains(t)) return "filler";
        if (UnitWords.Contains(t) && prev != null && (IsNumber(prev) || (UnitWords.Contains(prev) && prev2 != null && IsNumber(prev2)))) return "filler";
        if (IsSize(t, prev) || Sizes.Contains(t)) return "size";
        if (StrongColors.Contains(t) || WeakColors.Contains(t)) return "color";
        if (IsNumber(t)) return "number";
        return null;
    }

    /// <summary>Phần đầu chung của các tên (theo token), bỏ token biến thể ở cuối. 1 tên → bỏ phần biến thể ở cuối tên đó.</summary>
    public static string FamilyKey(IEnumerable<string> names)
    {
        var lists = names.Select(Tokens).Where(l => l.Count > 0).ToList();
        if (lists.Count == 0) return "";
        int len = lists.Min(l => l.Count);
        int k = 0;
        while (k < len && lists.All(l => l[k] == lists[0][k])) k++;
        if (lists.Count > 1 && k == 0) return "";      // không có phần đầu chung (VD "Chứng thư số…" và "Gia hạn CKS…") → không có họ
        if (lists.Count == 1)
        {
            // Một tên: cắt ở token biến thể đầu tiên (sau ít nhất 1 token nội dung).
            k = lists[0].Count;
            for (int i = 1; i < lists[0].Count; i++)
                if (VariantClass(lists[0][i], lists[0][i - 1], i >= 2 ? lists[0][i - 2] : null) is not null) { k = i; break; }
        }
        while (k > 1 && VariantClass(lists[0][k - 1], k >= 2 ? lists[0][k - 2] : null, k >= 3 ? lists[0][k - 3] : null) is not null) k--;
        return string.Join(' ', lists[0].Take(Math.Max(1, k)));
    }

    /// <summary>Trục khác biệt suy từ token giữa các tên cùng họ (size / color / number / other).</summary>
    public static List<string> InferAxes(IEnumerable<string> names, string family)
    {
        var fam = family.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
        var axes = new HashSet<string>();
        var tails = names.Select(n => Tokens(n).Skip(fam).ToList()).ToList();
        if (tails.Select(t => string.Join(' ', t)).Distinct().Count() <= 1) return new();
        foreach (var t in tails)
            for (int i = 0; i < t.Count; i++)
            {
                var c = VariantClass(t[i], i > 0 ? t[i - 1] : null, i > 1 ? t[i - 2] : null);
                if (c is "filler") continue;
                axes.Add(c ?? "other");
            }
        return axes.OrderBy(a => a).ToList();
    }

    /// <summary>Phần đuôi (sau họ tên) của 1 tên, bỏ token đệm ("size", "màu"…).</summary>
    public static List<string> Tail(string name, string family)
    {
        int fam = family.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
        return Tokens(name).Skip(fam).Where(t => !Fillers.Contains(t)).ToList();
    }

    /// <summary>Token có ở đuôi MỌI tên bên này nhưng không có ở đuôi tên nào bên kia — giá trị phân biệt (VD size "s").</summary>
    public static List<string> DistinctTail(IReadOnlyCollection<string> side, IReadOnlyCollection<string> other, string family)
    {
        var tails = side.Select(n => Tail(n, family).ToHashSet()).ToList();
        if (tails.Count == 0) return new();
        var common = tails.Skip(1).Aggregate(new HashSet<string>(tails[0]), (acc, t) => { acc.IntersectWith(t); return acc; });
        common.ExceptWith(other.SelectMany(n => Tail(n, family)));
        return common.OrderBy(t => t).ToList();
    }

    /// <summary>Thực thể của 1 tên hàng: đầu tên, size, màu, thời hạn, đối tượng, hạn mức, quy cách, hãng.</summary>
    public static List<string> Entities(string? name, IReadOnlyDictionary<string, string>? attrs = null)
    {
        var set = new List<string>();
        var toks = Tokens(name);
        var content = new List<string>();
        for (int i = 0; i < toks.Count; i++)
        {
            var prev = i > 0 ? toks[i - 1] : null;
            if (IsSize(toks[i], prev)) set.Add("size:" + toks[i]);
            else if (IsColor(toks[i], prev)) set.Add("color:" + toks[i]);
            else if (!Fillers.Contains(toks[i]) && !IsNumber(toks[i])) content.Add(toks[i]);
        }
        if (content.Count >= 2) set.Add("head2:" + content[0] + " " + content[1]);
        if (content.Count >= 3) set.Add("head3:" + content[0] + " " + content[1] + " " + content[2]);
        if (content.Count == 1) set.Add("head2:" + content[0]);
        var u = TextNormalizer.Unaccent(name);
        if (Dur.Match(u) is { Success: true } d && int.TryParse(d.Groups[1].Value, out var n)) set.Add("dur:" + (d.Groups[2].Value == "nam" ? n * 12 : n));
        if (u.Contains("ca nhan")) set.Add("aud:ca_nhan");
        else if (u.Contains("ho kinh doanh") || Regex.IsMatch(u, @"\bhkd\b")) set.Add("aud:hkd");
        else if (u.Contains("to chuc") || u.Contains("doanh nghiep")) set.Add("aud:to_chuc");
        if (u.Contains("khong gioi han")) set.Add("quota:unlimited");
        else if (Quota.Match(u) is { Success: true } q) set.Add("quota:" + new string(q.Groups[1].Value.Where(char.IsDigit).ToArray()));
        foreach (Match m in Spec.Matches(u)) set.Add("spec:" + m.Groups[1].Value.Replace(',', '.') + m.Groups[2].Value);
        if (attrs != null)
        {
            if (attrs.TryGetValue("brand", out var b) && Norm(b).Length > 1) set.Add("brand:" + Norm(b));
            if (attrs.TryGetValue("size", out var sz) && Norm(sz).Length > 0) set.Add("size:" + Norm(sz));
        }
        return set.Distinct().ToList();
    }

    public static string Norm(string? s) => new(TextNormalizer.Unaccent(s).Where(char.IsLetterOrDigit).ToArray());
}

/// <summary>Dựng đơn vị bộ nhớ từ trạng thái danh mục + nhật ký chỉnh sửa (tất định, có nguồn gốc: thời điểm, người sửa, Id thao tác).</summary>
public static class MemoryUnitBuilder
{
    public static List<MemoryUnit> FromSnapshot(CatalogSnapshot s, int windowGapMinutes = 30)
    {
        // Nguồn gốc: thao tác gần nhất chạm vào mỗi mã sản phẩm.
        var lastEdit = new Dictionary<string, EditEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in s.Edits.Where(e => e.Op != "undo").OrderBy(e => e.At))
            foreach (var c in (e.ResultCode ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Concat(e.Items.Select(i => i.Code)))
                if (c.Length > 0) lastEdit[c] = e;
        EditEntry? EditOf(string code) => lastEdit.TryGetValue(code, out var e) ? e : null;

        var units = new List<MemoryUnit>();
        var namesByKey = new Dictionary<string, List<string>>();
        foreach (var (node, _) in CatalogEditor.Walk(s.Categories))
        {
            var path = CatalogEditor.PathOf(s, node);
            foreach (var p in node.Products)
            {
                var names = (p.Members.Count > 0 ? p.Members.Select(m => m.Name) : p.RawNames.Select(v => v.Name))
                            .Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Take(12).ToList();
                foreach (var k in p.AliasKeys) namesByKey[k] = names;
                var edit = EditOf(p.Code);
                MemoryUnit? u = null;
                if (p.UserMerged)
                {
                    // Thành phần gắn sau (AI / hiệu chỉnh) mang luôn tên sản phẩm gộp → không dùng để suy họ tên và trục khác biệt.
                    var own = names.Where(n => CatalogEditor.NameKey(n) != CatalogEditor.NameKey(p.Name)).ToList();
                    if (own.Count >= 2) names = own;
                    var fam = MemoryVocab.FamilyKey(names);
                    // Tên gốc phổ biến nhất của từng thành phần — họ tên theo cách ghi trên hóa đơn.
                    var raw = p.Members.Select(m => TextNormalizer.CleanDisplay(m.Variants.OrderByDescending(v => v.Count).FirstOrDefault()?.Name ?? m.Name))
                               .Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                    var rawFam = raw.Count > 0 ? MemoryVocab.FamilyKey(raw) : "";
                    var axes = ProductMath.DiffAxes(p.Members.Select(m => (IReadOnlyDictionary<string, string>)m.Attributes))
                               .Concat(MemoryVocab.InferAxes(names, fam)).Concat(rawFam.Length > 0 ? MemoryVocab.InferAxes(raw, rawFam) : Enumerable.Empty<string>())
                               .Distinct().OrderBy(a => a).ToList();
                    // Chỉ gợi ý "chỉ khác …" khi các mặt hàng khác nhau theo trục rõ ràng (size / màu / số / thuộc tính), không có phần khác tự do.
                    var hint = axes.Count > 0 && !axes.Contains("other") ? $" Mặt hàng mới cùng loại chỉ khác {AxisVi(axes)} cũng gộp vào đây." : " Mặt hàng mới cùng loại cũng gộp vào đây.";
                    u = new MemoryUnit
                    {
                        Kind = "merge", FamilyKey = fam, Axes = axes,
                        // Họ tên theo tên gốc: chung của các tên gốc + riêng từng tên gốc (thành phần có thể ghi tiếng Anh, viết tắt…).
                        AltFamilies = raw.Select(n => MemoryVocab.FamilyKey(new[] { n })).Prepend(rawFam)
                                         .Where(f => f.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length >= 2 && f != fam).Distinct().Take(8).ToList(),
                        Text = $"- GỘP: {string.Join(", ", names.Take(6).Select(Q))} → 1 sản phẩm {Q(p.Name)} (nhóm {Q(path)}). Dùng đúng tên chuẩn này.{hint}",
                    };
                }
                else if (p.NameLocked)
                {
                    var raw = names.FirstOrDefault() ?? "";
                    if (raw.Length > 0 && CatalogEditor.NameKey(raw) != CatalogEditor.NameKey(p.Name))
                        u = new MemoryUnit { Kind = "name", FamilyKey = MemoryVocab.FamilyKey(new[] { raw }),
                                             Text = $"- TÊN: mặt hàng {Q(raw)} đặt tên chuẩn {Q(p.Name)}; mặt hàng tương tự đặt tên theo cách này." };
                }
                else if (p.CategoryLocked)
                    u = new MemoryUnit { Kind = "category", FamilyKey = MemoryVocab.FamilyKey(names.Take(1)),
                                         Text = $"- NHÓM: {Q(p.Name)} thuộc nhóm {Q(path)} — mặt hàng cùng loại xếp vào nhóm này." };
                if (u is null) continue;
                u.Sentences = names.Append(p.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (u.Kind == "category") u.Sentences.Add(path.Split(" > ").Last());
                (u.ResultName, u.ResultCode, u.ResultPath) = (p.Name, p.Code, path);
                u.AliasKeys = p.AliasKeys.ToList();
                u.ItemCodes = p.ItemCodes.Take(8).ToList();
                u.At = edit?.At ?? s.GeneratedAt;
                u.User = edit?.User;
                u.EditId = edit?.Id;
                u.Entities = Entities(u, p.Attributes, path);
                units.Add(u);
            }
        }
        foreach (var r in s.KeepApart)
        {
            // Họ tên tính từ tên mặt hàng gốc 2 bên (tên sản phẩm có thể do người dùng đặt khác hẳn, VD "Chi phí mua áo").
            var a = r.KeysA.SelectMany(k => namesByKey.TryGetValue(k, out var n) ? n : new()).Distinct().ToList();
            var b = r.KeysB.SelectMany(k => namesByKey.TryGetValue(k, out var n) ? n : new()).Distinct().ToList();
            if (a.Count == 0) a.Add(r.NameA);
            if (b.Count == 0) b.AddRange(r.NameB.Split(" ; "));
            var fam = MemoryVocab.FamilyKey(a.Concat(b));
            var names = new[] { r.NameA }.Concat(r.NameB.Split(" ; ")).Concat(a).Concat(b).Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Take(12).ToList();
            var u = new MemoryUnit
            {
                Kind = "split", FamilyKey = fam, Axes = MemoryVocab.InferAxes(a.Concat(b), fam), Sentences = names, AliasKeys = r.KeysA.Concat(r.KeysB).ToList(),
                Text = $"- ĐỂ CHI TIẾT: {Q(r.NameA)} và {Q(r.NameB)} là các sản phẩm RIÊNG — không gộp; biến thể mới cùng loại cũng để riêng.",
                At = r.At, NameA = r.NameA, NameB = r.NameB,
                DistinctA = MemoryVocab.DistinctTail(a, b, fam), DistinctB = MemoryVocab.DistinctTail(b, a, fam),
            };
            u.Entities = Entities(u, null, null);
            units.Add(u);
        }
        foreach (var r in s.CategoryRules)
        {
            var last = r.SourcePath.Split(" > ").Last();
            var target = r.TargetPath is null ? null : CatalogEditor.FindByPath(s, r.TargetPath);
            var sample = target is null ? new List<string>() : CatalogEditor.Walk(new[] { target }).SelectMany(x => x.node.Products).Take(8).Select(p => p.Name).ToList();
            var u = new MemoryUnit
            {
                Kind = "catrule", ResultPath = r.TargetPath, At = r.At,
                Text = r.Op == "merge" && r.TargetPath != null
                    ? $"- NHÓM: không tạo nhóm {Q(last)}; mặt hàng loại này xếp vào {Q(r.TargetPath)}."
                    : $"- NHÓM: dùng tên {Q(r.NewName ?? "")} thay cho {Q(last)}.",
                Sentences = new[] { last, r.NewName ?? r.TargetPath?.Split(" > ").Last() ?? "" }.Concat(sample).Where(x => x.Length > 0).Distinct().ToList(),
            };
            u.Entities = Entities(u, null, r.TargetPath);
            units.Add(u);
        }
        // Id ổn định + phân cấp thời gian: ngày (episode) → phiên sửa của 1 người, cách nhau < N phút (window) → thao tác (turn).
        foreach (var u in units)
        {
            u.Id = u.Kind + ":" + Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(Encoding.UTF8.GetBytes(u.Text)), 0, 8).ToLowerInvariant();
            u.EpisodeId = u.At.ToString("yyyy-MM-dd");
        }
        int w = 0;
        foreach (var g in units.OrderBy(u => u.At).GroupBy(u => (u.User ?? "", u.EpisodeId)))
        {
            DateTime? prev = null;
            foreach (var u in g)
            {
                if (prev is null || (u.At - prev.Value).TotalMinutes > windowGapMinutes) w++;
                u.WindowId = "w" + w;
                prev = u.At;
            }
        }
        return units.GroupBy(u => u.Id).Select(g => g.First()).ToList();
    }

    static List<string> Entities(MemoryUnit u, IReadOnlyDictionary<string, string>? attrs, string? path)
    {
        var e = u.Sentences.SelectMany(s => MemoryVocab.Entities(s, attrs)).ToList();
        if (!string.IsNullOrWhiteSpace(path)) e.Add("cat:" + MemoryVocab.Norm(path.Split(" > ").Last()));
        e.AddRange(u.ItemCodes.Select(c => "code:" + MemoryVocab.Norm(c)).Where(c => c.Length > 5));
        e.AddRange(u.Families.Select(f => "fam:" + f));
        return e.Distinct().ToList();
    }

    static string Q(string s) => "\"" + TextNormalizer.Cell(s, 90) + "\"";
    static string AxisVi(IEnumerable<string> axes) => string.Join(", ", axes.Select(a => a switch
    {
        "size" => "kích cỡ", "color" => "màu", "number" => "số", "duration" => "thời hạn", "spec" => "quy cách", "package" => "đóng gói",
        "brand" => "hãng", "audience" => "đối tượng", "quota" => "hạn mức", "other" => "chi tiết khác", _ => a,
    }));
}

public sealed class ZeroMemOptions
{
    /// <summary>Hệ số lan truyền PageRank (bài báo: 0,6).</summary>
    public double Alpha { get; set; } = 0.6;
    /// <summary>Trọng số cách nhìn chính khi trộn (bài báo: 0,6).</summary>
    public double Lambda { get; set; } = 0.6;
    public int TopK { get; set; } = 5;
    public int PprIterations { get; set; } = 30;
    /// <summary>Ngưỡng tuyệt đối: cosine BGE-M3 tối thiểu để coi là liên quan.</summary>
    public double DenseGate { get; set; } = 0.60;   // đo trên BGE-M3 (Nexa): câu đúng ≥ 0,61, mặt hàng lạ ≤ 0,56
    /// <summary>Ngưỡng tuyệt đối: tỉ lệ token truy vấn có trong đơn vị.</summary>
    public double LexicalGate { get; set; } = 0.5;
    /// <summary>Số dòng bằng chứng tối đa cho 1 batch mặt hàng.</summary>
    public int MaxLinesPerBatch { get; set; } = 25;
    /// <summary>both | graph | hier — tắt bớt 1 cách nhìn để đo đóng góp (ablation).</summary>
    public string Views { get; set; } = "both";
}

public sealed record MemoryQuery(string Text, IReadOnlyDictionary<string, string>? Attrs = null, IReadOnlyList<string>? Codes = null);

public sealed class MemoryHit
{
    public MemoryUnit Unit { get; init; } = new();
    public double Score { get; set; }
    public double Graph { get; set; }
    public double Hier { get; set; }
    public double Dense { get; set; }
    public double Lexical { get; set; }
    public string Route { get; set; } = "";
    public bool FromClosure { get; set; }
    public string Reason { get; set; } = "";
}

/// <summary>Chỉ mục của 1 MST: câu nguồn + vector, đồ thị thực thể ↔ đơn vị, thống kê BM25, phân cấp thời gian.</summary>
public sealed class ZeroMemIndex
{
    public IReadOnlyList<MemoryUnit> Units { get; }
    public ZeroMemOptions Options { get; }
    public bool HasVectors => _vec.Count > 0;
    readonly Dictionary<string, float[]> _vec;
    // Đồ thị: nút 0..U-1 là đơn vị, U..U+E-1 là thực thể.
    readonly List<string> _entities = new();
    readonly Dictionary<string, int> _entIndex = new();
    readonly List<(int to, double w)>[] _adj;
    readonly Dictionary<int, List<int>> _sentByEntity = new();       // thực thể → câu chứa nó
    readonly List<(int unit, string text, HashSet<string> ents, List<string> toks)> _sent = new();
    // BM25 trên đơn vị (văn bản = mọi câu nguồn).
    readonly List<Dictionary<string, int>> _tf = new();
    readonly Dictionary<string, int> _df = new();
    readonly double _avgdl;
    readonly HashSet<string> _brands = new();

    ZeroMemIndex(IReadOnlyList<MemoryUnit> units, Dictionary<string, float[]> vec, ZeroMemOptions o)
    {
        Units = units; _vec = vec; Options = o;
        for (int u = 0; u < units.Count; u++)
        {
            foreach (var s in units[u].Sentences)
                _sent.Add((u, s, MemoryVocab.Entities(s).ToHashSet(), MemoryVocab.Tokens(s)));
            foreach (var e in units[u].Entities)
            {
                if (!_entIndex.ContainsKey(e)) { _entIndex[e] = _entities.Count; _entities.Add(e); }
                if (e.StartsWith("brand:")) _brands.Add(e[6..]);
            }
        }
        int n = units.Count + _entities.Count;
        _adj = Enumerable.Range(0, n).Select(_ => new List<(int, double)>()).ToArray();
        for (int u = 0; u < units.Count; u++)
        {
            // Trọng số cạnh đơn vị–thực thể = tần suất thực thể trong các câu của đơn vị / tổng (công thức 4 của bài báo).
            var counts = units[u].Entities.ToDictionary(e => e, e => Math.Max(1, _sent.Count(s => s.unit == u && s.ents.Contains(e))));
            double sum = counts.Values.Sum();
            foreach (var (e, c) in counts)
            {
                int en = units.Count + _entIndex[e];
                _adj[u].Add((en, c / sum));
                _adj[en].Add((u, c / sum));
            }
        }
        for (int i = 0; i < _sent.Count; i++)
            foreach (var e in _sent[i].ents.Where(_entIndex.ContainsKey))
            {
                var id = _entIndex[e];
                if (!_sentByEntity.TryGetValue(id, out var l)) _sentByEntity[id] = l = new();
                l.Add(i);
            }
        // Cạnh kề: các thao tác liên tiếp trong cùng phiên (giữ tính liên tục cục bộ).
        foreach (var win in Enumerable.Range(0, units.Count).GroupBy(i => units[i].WindowId))
        {
            var ord = win.OrderBy(i => units[i].At).ToList();
            for (int k = 1; k < ord.Count; k++) { _adj[ord[k - 1]].Add((ord[k], 0.3)); _adj[ord[k]].Add((ord[k - 1], 0.3)); }
        }
        foreach (var u in units)
        {
            var tf = new Dictionary<string, int>();
            foreach (var t in u.Sentences.SelectMany(MemoryVocab.Tokens)) tf[t] = tf.GetValueOrDefault(t) + 1;
            _tf.Add(tf);
            foreach (var t in tf.Keys) _df[t] = _df.GetValueOrDefault(t) + 1;
        }
        _avgdl = _tf.Count == 0 ? 1 : Math.Max(1, _tf.Average(t => t.Values.Sum()));
    }

    public static async Task<ZeroMemIndex> BuildAsync(IReadOnlyList<MemoryUnit> units, ITextEmbedder? embedder, ZeroMemOptions? options, CancellationToken ct)
    {
        var vec = new Dictionary<string, float[]>();
        if (embedder != null && units.Count > 0)
        {
            var texts = units.SelectMany(u => u.Sentences).Distinct().ToList();
            var vs = await embedder.EmbedAsync(texts, ct);
            for (int i = 0; i < texts.Count; i++) vec[texts[i]] = CachedEmbedder.Normalize(vs[i]);
        }
        return new ZeroMemIndex(units, vec, options ?? new ZeroMemOptions());
    }

    public static ZeroMemIndex Build(IReadOnlyList<MemoryUnit> units, ZeroMemOptions? options = null) =>
        new(units, new Dictionary<string, float[]>(), options ?? new ZeroMemOptions());

    static double Dot(float[] a, float[] b)
    {
        if (a.Length != b.Length) return 0;
        double s = 0;
        for (int i = 0; i < a.Length; i++) s += a[i] * b[i];
        return s;
    }

    double Bm25(List<string> q, int u)
    {
        const double k1 = 1.2, b = 0.75;
        var tf = _tf[u];
        double dl = tf.Values.Sum(), s = 0;
        foreach (var t in q.Distinct())
        {
            if (!tf.TryGetValue(t, out var f)) continue;
            var df = _df[t];
            var idf = Math.Log(1 + (Units.Count - df + 0.5) / (df + 0.5));
            s += idf * f * (k1 + 1) / (f + k1 * (1 - b + b * dl / _avgdl));
        }
        return s;
    }

    /// <summary>Tìm bằng chứng cho 1 mặt hàng. qvec = vector đã chuẩn hóa của q.Text (null = chỉ dùng chữ + đồ thị).</summary>
    public List<MemoryHit> Retrieve(MemoryQuery q, float[]? qvec)
    {
        int U = Units.Count;
        if (U == 0) return new();
        var o = Options;
        var qTok = MemoryVocab.Tokens(q.Text);
        var qEnt = MemoryVocab.Entities(q.Text, q.Attrs);
        var qNorm = MemoryVocab.Norm(q.Text);
        foreach (var b in _brands.Where(b => b.Length >= 3 && qNorm.Contains(b))) qEnt.Add("brand:" + b);
        if (q.Codes != null) qEnt.AddRange(q.Codes.Select(c => "code:" + MemoryVocab.Norm(c)));
        var qFam = MemoryVocab.FamilyKey(new[] { q.Text });

        // ---- Tín hiệu chữ và vector theo câu → theo đơn vị ----
        var sentSim = new double[_sent.Count];
        var unitDense = new double[U];
        var unitOverlap = new double[U];
        var exactName = new bool[U];
        for (int i = 0; i < _sent.Count; i++)
        {
            var (u, text, _, toks) = _sent[i];
            double d = qvec != null && _vec.TryGetValue(text, out var v) ? Dot(qvec, v) : 0;
            double ov = qTok.Count == 0 ? 0 : qTok.Count(toks.Contains) / (double)qTok.Count;
            sentSim[i] = qvec != null ? Math.Max(d, 0) : ov;
            unitDense[u] = Math.Max(unitDense[u], d);
            unitOverlap[u] = Math.Max(unitOverlap[u], ov);
            if (MemoryVocab.Norm(text) == qNorm) exactName[u] = true;
        }
        var bm = Enumerable.Range(0, U).Select(u => Bm25(qTok, u)).ToArray();
        double bmMax = Math.Max(1e-9, bm.Max());

        // ---- Hồ sơ truy vấn + điều phối: có neo thực thể khớp đồ thị → ưu tiên đồ thị ----
        var anchors = qEnt.Where(e => _entIndex.ContainsKey(e) && (e.StartsWith("head") || e.StartsWith("brand:") || e.StartsWith("code:") || e.StartsWith("spec:") || e.StartsWith("fam:"))).ToList();
        if (qFam.Length > 0 && _entIndex.ContainsKey("fam:" + qFam)) anchors.Add("fam:" + qFam);
        string route = anchors.Count > 0 ? "relational" : "local";

        // ---- Cách nhìn 1: đồ thị — kích hoạt thực thể (CT 8), lan 1 bước qua câu liên quan (CT 9), Personalized PageRank (CT 10) ----
        var act = new double[_entities.Count];
        foreach (var e in qEnt.Append(qFam.Length > 0 ? "fam:" + qFam : "").Where(_entIndex.ContainsKey)) act[_entIndex[e]] = 1.0;
        var spread = new double[_entities.Count];
        for (int e = 0; e < act.Length; e++)
        {
            if (act[e] <= 0 || !_sentByEntity.TryGetValue(e, out var sents)) continue;
            foreach (var si in sents)
                foreach (var e2 in _sent[si].ents.Where(_entIndex.ContainsKey).Select(x => _entIndex[x]))
                    if (e2 != e) spread[e2] += act[e] * sentSim[si];
        }
        double spMax = spread.Max();
        if (spMax > 0) for (int e = 0; e < act.Length; e++) act[e] += 0.5 * spread[e] / spMax;
        var reset = new double[U + _entities.Count];
        double actSum = act.Sum();
        var prior = Enumerable.Range(0, U).Select(u => Math.Max(0, (qvec != null ? unitDense[u] : unitOverlap[u]) - 0.3)).ToArray();
        double priorSum = prior.Sum();
        double entShare = actSum > 0 ? (priorSum > 0 ? 0.5 : 1.0) : 0, unitShare = 1 - entShare;
        if (actSum > 0) for (int e = 0; e < act.Length; e++) reset[U + e] = entShare * act[e] / actSum;
        if (priorSum > 0) for (int u = 0; u < U; u++) reset[u] = unitShare * prior[u] / priorSum;
        var graph = new double[U];
        if (actSum + priorSum > 0)
        {
            var pi = (double[])reset.Clone();
            for (int it = 0; it < o.PprIterations; it++)
            {
                var next = reset.Select(r => (1 - o.Alpha) * r).ToArray();
                for (int i = 0; i < pi.Length; i++)
                {
                    if (pi[i] == 0 || _adj[i].Count == 0) continue;
                    double wsum = _adj[i].Sum(x => x.w);
                    foreach (var (to, w) in _adj[i]) next[to] += o.Alpha * pi[i] * w / wsum;
                }
                pi = next;
            }
            for (int u = 0; u < U; u++) graph[u] = pi[u] * (exactName[u] ? 1.5 : 1.0);
        }

        // ---- Cách nhìn 2: phân cấp thời gian — ngày → phiên → thao tác (thô đến mịn), có độ tương thích cấu trúc ----
        double Sem(int u) => qvec != null ? 0.7 * Math.Max(0, unitDense[u]) + 0.3 * bm[u] / bmMax : bm[u] / bmMax;
        double Compat(int u)
        {
            var un = Units[u];
            double c = 1;
            if (qFam.Length > 0 && (un.FamilyKey == qFam || qFam.StartsWith(un.FamilyKey + " ") || un.FamilyKey.StartsWith(qFam + " "))) c += 0.25;
            foreach (var kind in new[] { "dur:", "aud:", "quota:" })
            {
                var qv = qEnt.FirstOrDefault(e => e.StartsWith(kind));
                var uv = un.Entities.Where(e => e.StartsWith(kind)).ToList();
                if (qv != null && uv.Count > 0 && !uv.Contains(qv) && !un.Axes.Contains(kind.TrimEnd(':') switch { "dur" => "duration", "aud" => "audience", _ => "quota" })) c -= 0.35;
            }
            return Math.Max(0.1, c);
        }
        var hier = new double[U];
        var episodes = Enumerable.Range(0, U).GroupBy(u => Units[u].EpisodeId).OrderByDescending(g => g.Max(Sem)).Take(3);
        foreach (var ep in episodes)
            foreach (var win in ep.GroupBy(u => Units[u].WindowId).OrderByDescending(g => g.Max(Sem)).Take(3))
                foreach (var u in win) hier[u] = Sem(u) * Compat(u);

        // ---- Trộn (CT 12–13) ----
        double[] NormView(double[] v)
        {
            var cand = v.Where(x => x > 0).ToList();
            if (cand.Count == 0) return new double[v.Length];
            double mn = cand.Min(), mx = cand.Max();
            return v.Select(x => x <= 0 ? 0 : mx > mn ? (x - mn) / (mx - mn) : 1).ToArray();
        }
        var g = o.Views == "hier" ? new double[U] : NormView(graph);
        var h = o.Views == "graph" ? new double[U] : NormView(hier);
        var (primary, secondary) = o.Views switch { "graph" => (g, h), "hier" => (h, g), _ => route == "relational" ? (g, h) : (h, g) };
        bool Passes(int u) =>
            (qvec != null && unitDense[u] >= o.DenseGate) || unitOverlap[u] >= o.LexicalGate || exactName[u] ||
            Units[u].Entities.Intersect(anchors).Any(e => e.StartsWith("head3:") || e.StartsWith("code:") || e.StartsWith("fam:"));
        var hits = Enumerable.Range(0, U).Where(u => (g[u] > 0 || h[u] > 0) && Passes(u))
            .Select(u => new MemoryHit
            {
                Unit = Units[u], Score = o.Lambda * primary[u] + (1 - o.Lambda) * secondary[u], Graph = g[u], Hier = h[u],
                Dense = unitDense[u], Lexical = unitOverlap[u], Route = route,
                Reason = exactName[u] ? "trùng tên" : anchors.Count > 0 && Units[u].Entities.Intersect(anchors).Any() ? "khớp thực thể " + string.Join(",", Units[u].Entities.Intersect(anchors).Take(3)) : "gần nghĩa",
            })
            .OrderByDescending(x => x.Score).ToList();
        var main = hits.Take(o.TopK).ToList();

        // ---- Bổ sung bằng chứng (CT 14): cặp gộp ↔ tách cùng họ (cầu nối đồ thị) + thao tác liền kề cùng phiên ----
        var have = main.Select(x => x.Unit.Id).ToHashSet();
        var extra = new List<MemoryHit>();
        foreach (var m in main.ToList())
        {
            var related = Units.Where(x => !have.Contains(x.Id) && x.FamilyKey.Length > 0 && x.FamilyKey == m.Unit.FamilyKey && x.Kind != m.Unit.Kind && x.Kind is "merge" or "split");
            var nearby = Units.Where(x => !have.Contains(x.Id) && x.WindowId == m.Unit.WindowId && Math.Abs((x.At - m.Unit.At).TotalMinutes) < 30)
                              .Where(x => { int ui = IndexOf(x); return ui >= 0 && (unitOverlap[ui] >= 0.25 || unitDense[ui] >= 0.5); });
            foreach (var x in related.Concat(nearby).Take(2))
            {
                have.Add(x.Id);
                int ui = IndexOf(x);
                extra.Add(new MemoryHit { Unit = x, Score = m.Score * 0.5, Dense = ui >= 0 ? unitDense[ui] : 0, Lexical = ui >= 0 ? unitOverlap[ui] : 0,
                                          Route = route, FromClosure = true, Reason = x.FamilyKey == m.Unit.FamilyKey ? "cùng họ " + x.FamilyKey : "cùng phiên sửa" });
            }
        }

        // ---- Hiệu chỉnh trước khi đọc (CT 15): bỏ bằng chứng mâu thuẫn thuộc tính định giá, xếp theo độ tương thích ----
        var all = main.Concat(extra).Where(x => !Conflicts(x.Unit, qEnt)).ToList();
        return all.OrderByDescending(x => x.Score * KindWeight(x.Unit.Kind)).ToList();
    }

    /// <summary>Xếp hạng đối chứng cho bộ đo: "bm25" (chỉ từ khóa) hoặc "dense" (chỉ vector), không đồ thị / phân cấp / bổ sung / hiệu chỉnh.</summary>
    public List<(MemoryUnit unit, double score)> Baseline(string kind, MemoryQuery q, float[]? qvec)
    {
        var qTok = MemoryVocab.Tokens(q.Text);
        var res = new List<(MemoryUnit, double)>();
        for (int u = 0; u < Units.Count; u++)
        {
            double s = kind == "dense"
                ? (qvec is null ? 0 : _sent.Where(x => x.unit == u).Select(x => _vec.TryGetValue(x.text, out var v) ? Dot(qvec, v) : 0).DefaultIfEmpty(0).Max())
                : Bm25(qTok, u);
            if (s > 0) res.Add((Units[u], s));
        }
        return res.OrderByDescending(x => x.Item2).ToList();
    }

    int IndexOf(MemoryUnit u)
    {
        for (int i = 0; i < Units.Count; i++) if (ReferenceEquals(Units[i], u)) return i;
        return -1;
    }

    static double KindWeight(string kind) => kind switch { "merge" or "split" => 1.0, "name" => 0.9, "category" => 0.8, _ => 0.7 };

    /// <summary>Đơn vị gộp chỉ có 1 giá trị thời hạn / đối tượng / hạn mức khác với mặt hàng (và đó không phải trục được bỏ qua) → mâu thuẫn.</summary>
    static bool Conflicts(MemoryUnit u, List<string> qEnt)
    {
        if (u.Kind != "merge") return false;
        // Trục được bỏ qua khi gộp: thời hạn / hạn mức có thể khác nhau ở dạng số; đối tượng thì phải là trục "audience" rõ ràng.
        foreach (var (kind, exempt) in new[] { ("dur:", new[] { "duration", "number" }), ("aud:", new[] { "audience" }), ("quota:", new[] { "quota", "number" }) })
        {
            var qv = qEnt.FirstOrDefault(e => e.StartsWith(kind));
            var uv = u.Entities.Where(e => e.StartsWith(kind)).Distinct().ToList();
            if (qv != null && uv.Count == 1 && uv[0] != qv && !exempt.Any(u.Axes.Contains)) return true;
        }
        return false;
    }

    /// <summary>Bằng chứng cho cả batch: hợp các kết quả, mỗi đơn vị lấy điểm cao nhất, cắt theo MaxLinesPerBatch.</summary>
    public (string? text, List<MemoryHit> hits) ForBatch(IReadOnlyList<MemoryQuery> queries, IReadOnlyDictionary<string, float[]>? qvecs)
    {
        var best = new Dictionary<string, MemoryHit>();
        foreach (var q in queries)
            foreach (var hit in Retrieve(q, qvecs != null && qvecs.TryGetValue(q.Text, out var v) ? v : null).Take(Options.TopK))
                if (!best.TryGetValue(hit.Unit.Id, out var cur) || cur.Score < hit.Score) best[hit.Unit.Id] = hit;
        var list = best.Values.OrderByDescending(h => h.Score * KindWeight(h.Unit.Kind)).Take(Options.MaxLinesPerBatch).ToList();
        return (list.Count == 0 ? null : string.Join("\n", list.Select(h => TextNormalizer.Cell(h.Unit.Text, 420))), list);
    }

    /// <summary>Đơn vị toàn cục cho Agent 1 / Agent 4: mọi quy tắc nhóm (ít, luôn liên quan tới cây).</summary>
    public string? GlobalRules()
    {
        var rules = Units.Where(u => u.Kind == "catrule").OrderByDescending(u => u.At).Select(u => u.Text).ToList();
        return rules.Count == 0 ? null : string.Join("\n", rules);
    }

    /// <summary>Vector đã chuẩn hóa của văn bản truy vấn (cần embedder).</summary>
    public static async Task<Dictionary<string, float[]>> EmbedQueriesAsync(IEnumerable<string> texts, ITextEmbedder? embedder, CancellationToken ct)
    {
        var list = texts.Distinct().ToList();
        if (embedder is null || list.Count == 0) return new();
        var vs = await embedder.EmbedAsync(list, ct);
        return list.Select((t, i) => (t, v: CachedEmbedder.Normalize(vs[i]))).ToDictionary(x => x.t, x => x.v);
    }
}

/// <summary>
/// Hiệu chỉnh SAU khi AI đọc (answer calibration), tất định: mặt hàng MỚI là biến thể của sản phẩm người dùng đã gộp
/// (cùng họ tên, phần khác chỉ thuộc trục đã gộp — VD size / màu) → đặt đúng tên chuẩn đã gộp để code gộp vào sản phẩm đó (giữ mã).
/// Thận trọng: có luật "để chi tiết" cùng họ trong bằng chứng thì không tự sửa.
/// </summary>
public static class MemoryCalibrator
{
    /// <summary>Mặt hàng là biến thể của sản phẩm gộp: bắt đầu bằng 1 họ tên của sản phẩm (theo tên chuẩn hoặc tên gốc), phần còn lại chỉ thuộc các trục đã gộp.</summary>
    public static bool IsVariantOf(string name, MemoryUnit u)
    {
        if (u.Kind != "merge" || u.Axes.Count == 0) return false;
        var toks = MemoryVocab.Tokens(name);
        foreach (var family in u.Families)
        {
            var fam = family.Split(' ');
            if (fam.Length < 2 && fam[0].Length < 4) continue;
            if (toks.Count <= fam.Length || !toks.Take(fam.Length).SequenceEqual(fam)) continue;
            var tail = toks.Skip(fam.Length).ToList();
            bool ok = true;
            for (int i = 0; i < tail.Count && ok; i++)
            {
                var c = MemoryVocab.VariantClass(tail[i], i > 0 ? tail[i - 1] : fam[^1],
                                                 i > 1 ? tail[i - 2] : i == 1 ? fam[^1] : fam.Length > 1 ? fam[^2] : null);
                if (c is "filler") continue;
                ok = c is not null && u.Axes.Contains(c);
            }
            if (ok) return true;
        }
        return false;
    }

    /// <summary>
    /// Mặt hàng mang token phân biệt của bên ĐÃ TÁCH khỏi sản phẩm gộp (VD tách "size S" ra riêng, mặt hàng mới cũng size S)
    /// → không tự gộp vào sản phẩm gộp. Không xác định được bên nào là sản phẩm gộp → xét cả hai bên.
    /// </summary>
    public static bool MatchesOtherSide(string name, MemoryUnit split, MemoryUnit merge)
    {
        var tail = MemoryVocab.Tail(name, split.FamilyKey).ToHashSet();
        bool mergeIsA = split.NameA != null && CatalogEditor.NameKey(split.NameA) == CatalogEditor.NameKey(merge.ResultName ?? "");
        bool mergeIsB = split.NameB != null && split.NameB.Split(" ; ").Any(n => CatalogEditor.NameKey(n) == CatalogEditor.NameKey(merge.ResultName ?? ""));
        bool Has(List<string> d) => d.Count > 0 && d.All(tail.Contains);
        if (mergeIsA) return Has(split.DistinctB);
        if (mergeIsB) return Has(split.DistinctA);
        return Has(split.DistinctA) || Has(split.DistinctB);
    }

    /// <summary>
    /// Sản phẩm đã gộp tay mà mặt hàng là biến thể (theo bằng chứng đã tìm), không vướng luật "để chi tiết". null = không có.
    /// Dùng chung cho hiệu chỉnh sau AI và cho bước khớp hóa đơn mới (không gọi AI).
    /// </summary>
    public static MemoryUnit? FindVariantTarget(string name, string? canonical, IReadOnlyList<MemoryHit> hits)
    {
        var merge = hits.Where(h => !h.FromClosure).Select(h => h.Unit)
                        .FirstOrDefault(u => IsVariantOf(name, u) || (canonical != null && IsVariantOf(canonical, u)));
        if (merge?.ResultName is null) return null;
        if (hits.Any(h => h.Unit.Kind == "split" && merge.Families.Contains(h.Unit.FamilyKey) && MatchesOtherSide(name, h.Unit, merge))) return null;
        return merge;
    }

    /// <summary>Đặt tên chuẩn theo thói quen cho mặt hàng mới; trả về các mặt hàng đã áp (kể cả khi AI tự đặt đúng nhờ bằng chứng).</summary>
    public static List<CalibrationFix> Apply(IReadOnlyList<ItemGroup> groups, IDictionary<string, ItemClassification> cls,
                                             Func<ItemGroup, IReadOnlyList<MemoryHit>> evidence, ISet<string> knownAliasKeys)
    {
        var fixes = new List<CalibrationFix>();
        foreach (var g in groups)
        {
            if (knownAliasKeys.Contains(g.Key) || !cls.TryGetValue(g.Id, out var c) || !c.IsProduct) continue;
            var merge = FindVariantTarget(g.DisplayName, c.CanonicalName, evidence(g));
            if (merge?.ResultName is null) continue;
            bool changed = CatalogEditor.NameKey(c.CanonicalName) != CatalogEditor.NameKey(merge.ResultName);
            fixes.Add(new CalibrationFix(g.Id, g.Key, g.DisplayName, c.CanonicalName, merge, changed));
            if (!changed) continue;
            c.CanonicalName = merge.ResultName;
            c.Note = (string.IsNullOrWhiteSpace(c.Note) ? "" : c.Note + " · ") + $"Hiệu chỉnh theo thói quen: gộp vào {merge.ResultCode}.";
            c.Confidence = Math.Max(c.Confidence, 0.9);
        }
        return fixes;
    }
}

/// <summary>1 mặt hàng được áp thói quen: Changed = code đã sửa tên AI đặt; false = AI tự đặt đúng nhờ bằng chứng.</summary>
public sealed record CalibrationFix(string GroupId, string GroupKey, string ItemName, string AiName, MemoryUnit Unit, bool Changed)
{
    public override string ToString() => $"\"{ItemName}\" → \"{Unit.ResultName}\" ({(Changed ? "code hiệu chỉnh" : "AI tự đặt đúng")}, theo sản phẩm gộp tay {Unit.ResultCode})";
}
