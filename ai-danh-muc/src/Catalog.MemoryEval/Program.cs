// =================================================================================================
// Bộ đo bộ nhớ thói quen (bước 5). Không gọi LLM. So sánh:
//   ZeroMem (đầy đủ) · ZeroMem chỉ đồ thị · ZeroMem chỉ phân cấp · chỉ BM25 · chỉ vector (BGE-M3) · Tóm tắt 60 dòng (cách cũ)
// Dữ liệu:
//   1) Kịch bản tổng hợp có đáp án (áo nhiều size/màu, cặp đã tách, IntrustCA cá nhân/tổ chức, quy tắc nhóm T-VAN, mặt hàng lạ).
//   2) Thói quen giả lập từ danh mục thật: họ sản phẩm chỉ khác size / màu / số → coi như kế toán đã gộp; giấu 1 biến thể
//      làm "mặt hàng mới" rồi đo hệ thống có tìm đúng bằng chứng và tự hiệu chỉnh đúng không; sản phẩm khác làm mẫu âm tính.
// Chạy:  dotnet run --project src/Catalog.MemoryEval -- [--embed http://localhost:8090/v1] [--catalog file.json ...] [--out report.md]
// =================================================================================================
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Catalog.Agents;
using Catalog.Core;

Console.OutputEncoding = Encoding.UTF8;
string? embedUrl = null, outFile = null, keyFile = null;
var catalogFiles = new List<string>();
for (int i = 0; i < args.Length; i++)
    switch (args[i])
    {
        case "--embed": embedUrl = args[++i]; break;
        case "--key-file": keyFile = args[++i]; break;
        case "--catalog": catalogFiles.Add(args[++i]); break;
        case "--out": outFile = args[++i]; break;
    }

ITextEmbedder? embedder = null;
if (embedUrl != null)
    embedder = new CachedEmbedder(new EmbeddingClient(new HttpClient { Timeout = Timeout.InfiniteTimeSpan },
        new AiOptions { EmbeddingModel = "bge-m3", EmbeddingBaseUrl = embedUrl, EmbeddingBatchSize = 32, TimeoutSeconds = 600,
                        EmbeddingApiKey = keyFile != null ? File.ReadAllText(keyFile).Trim() : "none" }), new MemoryEmbeddingCache());

var cases = new List<EvalCase>();
cases.AddRange(Cases.Synthetic());
cases.AddRange(Cases.Semantic());
foreach (var f in catalogFiles) cases.AddRange(Cases.FromCatalog(f));
Console.WriteLine($"{cases.Count} truy vấn · {(embedder is null ? "không có BGE-M3 (chỉ đồ thị + từ khóa)" : "BGE-M3 tại " + embedUrl)}");

var methods = new[] { "ZeroMem", "ZeroMem-graph", "ZeroMem-hier", "BM25", "Dense", "Digest-60" }
    .Where(m => embedder != null || m != "Dense").ToList();
var results = new List<CaseResult>();
var sw = System.Diagnostics.Stopwatch.StartNew();
foreach (var snapGroup in cases.GroupBy(c => c.Memory))
{
    var units = MemoryUnitBuilder.FromSnapshot(snapGroup.Key);
    var idx = new Dictionary<string, ZeroMemIndex>();
    foreach (var v in new[] { "both", "graph", "hier" })
    {
        var opt = new ZeroMemOptions { Views = v };
        idx[v] = embedder != null ? await ZeroMemIndex.BuildAsync(units, embedder, opt, CancellationToken.None) : ZeroMemIndex.Build(units, opt);
    }
    var digest = (PreferenceDigest.Build(snapGroup.Key, 60) ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList();
    var qv = await ZeroMemIndex.EmbedQueriesAsync(snapGroup.Select(c => c.Query), embedder, CancellationToken.None);
    foreach (var c in snapGroup)
    {
        var vec = qv.TryGetValue(c.Query, out var x) ? x : null;
        var q = new MemoryQuery(c.Query);
        var r = new CaseResult(c);
        foreach (var m in methods)
        {
            List<string> ranked; int lines;
            switch (m)
            {
                case "ZeroMem": case "ZeroMem-graph": case "ZeroMem-hier":
                    var hits = idx[m == "ZeroMem" ? "both" : m == "ZeroMem-graph" ? "graph" : "hier"].Retrieve(q, vec);
                    ranked = hits.Select(h => Key(h.Unit)).ToList();
                    lines = Math.Min(hits.Count, idx["both"].Options.TopK + 2);
                    if (m == "ZeroMem") r.Calibrated = Calibrate(c.Query, idx["both"], vec);
                    break;
                case "BM25": case "Dense":
                    ranked = idx["both"].Baseline(m == "BM25" ? "bm25" : "dense", q, vec).Take(10).Select(h => Key(h.unit)).ToList();
                    lines = Math.Min(5, ranked.Count);
                    break;
                default:   // Digest-60: mọi dòng tóm tắt cho mọi batch
                    ranked = digest.Select(d => "digest:" + d).ToList();
                    lines = digest.Count;
                    break;
            }
            r.Rank[m] = c.Expect is null ? 0 : FindRank(ranked, c.Expect, m == "Digest-60");
            r.Lines[m] = lines;
            r.Absent[m] = c.ExpectAbsent is null || FindRank(ranked.Take(m == "Digest-60" ? 999 : 5).ToList(), c.ExpectAbsent, m == "Digest-60") == 0;
        }
        results.Add(r);
    }
}
Console.WriteLine($"Xong trong {sw.Elapsed.TotalSeconds:0.0} giây.\n");

var report = new StringBuilder();
foreach (var grp in results.GroupBy(r => r.Case.Group))
{
    var pos = grp.Where(r => r.Case.Expect != null).ToList();
    var neg = grp.Where(r => r.Case.Expect is null).ToList();
    report.AppendLine($"### {grp.Key} — {pos.Count} truy vấn có đáp án, {neg.Count} mẫu âm tính / ca khó\n");
    report.AppendLine("| Cách | Đúng ở vị trí 1 | Có trong top 5 | MRR | Số dòng bằng chứng / mặt hàng (có đáp án) | Số dòng cho mẫu âm tính | Loại bỏ đúng bằng chứng sai |");
    report.AppendLine("|---|---|---|---|---|---|---|");
    foreach (var m in methods)
    {
        double h1 = pos.Count == 0 ? 0 : pos.Count(r => r.Rank[m] == 1) * 100.0 / pos.Count;
        double h5 = pos.Count == 0 ? 0 : pos.Count(r => r.Rank[m] is > 0 and <= 5) * 100.0 / pos.Count;
        double mrr = pos.Count == 0 ? 0 : pos.Average(r => r.Rank[m] > 0 ? 1.0 / r.Rank[m] : 0);
        var absentCases = grp.Where(r => r.Case.ExpectAbsent != null).ToList();
        string absent = absentCases.Count == 0 ? "—" : $"{absentCases.Count(r => r.Absent[m])}/{absentCases.Count}";
        report.AppendLine($"| {m} | {h1:0}% | {h5:0}% | {mrr:0.00} | {(pos.Count == 0 ? 0 : pos.Average(r => r.Lines[m])):0.0} | {(neg.Count == 0 ? 0 : neg.Average(r => r.Lines[m])):0.0} | {absent} |");
    }
    var calPos = grp.Where(r => r.Case.ExpectCalibrated != null).ToList();
    var calNeg = grp.Where(r => r.Case.ExpectCalibrated is null).ToList();
    int tp = calPos.Count(r => r.Calibrated != null && Same(r.Calibrated, r.Case.ExpectCalibrated!));
    int wrong = calPos.Count(r => r.Calibrated != null && !Same(r.Calibrated, r.Case.ExpectCalibrated!));
    int fp = calNeg.Count(r => r.Calibrated != null);
    report.AppendLine();
    report.AppendLine($"Tự hiệu chỉnh sau AI (ZeroMem): đúng **{tp}/{calPos.Count}** biến thể mới" +
                      (wrong > 0 ? $", gán sai tên {wrong}" : "") + $"; tự sửa nhầm ở mẫu âm tính / ca khó: **{fp}/{calNeg.Count}**.\n");
    foreach (var r in grp.Where(r => r.Case.Group.StartsWith("Danh mục thật") && r.Calibrated != null &&
                                     (r.Case.ExpectCalibrated is null || !Same(r.Calibrated, r.Case.ExpectCalibrated))))
        report.AppendLine($"- Tự sửa nhầm: `{r.Case.Query}` → \"{r.Calibrated}\" ({r.Case.Note})");
    foreach (var r in grp.Where(r => r.Case.Group.StartsWith("Danh mục thật") && r.Case.ExpectCalibrated != null && r.Calibrated is null))
        report.AppendLine($"- Bỏ sót: `{r.Case.Query}` (mong đợi \"{r.Case.ExpectCalibrated}\", hạng bằng chứng {r.Rank["ZeroMem"]}; {r.Case.Note})");
    foreach (var r in grp.Where(r => !r.Case.Group.StartsWith("Danh mục thật")))
        report.AppendLine($"- `{r.Case.Query}` → hạng ZeroMem: {(r.Case.Expect is null ? "—" : r.Rank["ZeroMem"] == 0 ? "không thấy" : r.Rank["ZeroMem"].ToString())}" +
                          $"{(r.Case.ExpectAbsent is null ? "" : r.Absent["ZeroMem"] ? ", đã loại bằng chứng sai" : ", CÒN bằng chứng sai")}" +
                          $", hiệu chỉnh: {(r.Calibrated ?? "không")} (mong đợi: {r.Case.ExpectCalibrated ?? "không"}) — {r.Case.Note}");
    report.AppendLine();
}
Console.WriteLine(report.ToString());
if (outFile != null) { File.WriteAllText(outFile, report.ToString()); Console.WriteLine("Đã ghi " + outFile); }
return 0;

static string Key(MemoryUnit u) => u.Kind + "|" + (u.ResultName ?? u.ResultPath ?? "") + "|" + u.Text;
static bool Same(string a, string b) => CatalogEditor.NameKey(a) == CatalogEditor.NameKey(b);

static int FindRank(List<string> ranked, Expectation e, bool digest)
{
    for (int i = 0; i < ranked.Count; i++)
    {
        var k = ranked[i];
        bool kindOk = digest ? e.Kind switch { "merge" => k.Contains("GỘP"), "split" => k.Contains("ĐỂ CHI TIẾT"), "name" => k.Contains("TÊN:"), _ => k.Contains("NHÓM") }
                             : k.StartsWith(e.Kind + "|");
        if (kindOk && k.Contains(e.Contains, StringComparison.OrdinalIgnoreCase)) return i + 1;
    }
    return 0;
}

static string? Calibrate(string query, ZeroMemIndex idx, float[]? vec)
{
    var g = new ItemGroup { Id = "Q", Key = "new|" + query, DisplayName = query };
    var cls = new Dictionary<string, ItemClassification> { ["Q"] = new() { Id = "Q", CanonicalName = query, IsProduct = true, Confidence = 0.8 } };
    var fixes = MemoryCalibrator.Apply(new[] { g }, cls, _ => idx.Retrieve(new MemoryQuery(query), vec), new HashSet<string>());
    return fixes.Count > 0 ? cls["Q"].CanonicalName : null;
}

sealed record Expectation(string Kind, string Contains);

sealed record EvalCase(string Group, CatalogSnapshot Memory, string Query, Expectation? Expect, string? ExpectCalibrated, string Note, Expectation? ExpectAbsent = null);

sealed class CaseResult(EvalCase c)
{
    public EvalCase Case { get; } = c;
    public Dictionary<string, int> Rank { get; } = new();
    public Dictionary<string, int> Lines { get; } = new();
    public Dictionary<string, bool> Absent { get; } = new();
    public string? Calibrated { get; set; }
}

static class Cases
{
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    static ProductMember M(string key, string name, params (string k, string v)[] attrs) =>
        new() { Key = key, Name = name, Attributes = attrs.ToDictionary(a => a.k, a => a.v), InvoiceCount = 3, TotalAmountVnd = 1_000_000,
                Variants = { new NameVariant { Name = name, Count = 3 } } };

    static Product P(string code, string name, IEnumerable<ProductMember> members, bool merged = false, bool nameLocked = false, bool catLocked = false)
    {
        var p = new Product { Code = code, Name = name, Members = members.ToList(), UserMerged = merged, NameLocked = nameLocked, CategoryLocked = catLocked, Confidence = 1 };
        ProductMath.Recompute(p);
        return p;
    }

    public static List<EvalCase> Synthetic()
    {
        var at = new DateTime(2026, 11, 17, 9, 0, 0);
        var ao = P("CP.DP.0001", "Chi phí mua áo đồng phục", new[]
        {
            M("ao-nl", "Áo thun đồng phục màu Navy size L"), M("ao-nxl", "Áo thun đồng phục màu Navy size XL"),
            M("ao-tl", "Áo thun đồng phục màu Trắng size L"), M("ao-txl", "Áo thun đồng phục màu Trắng size XL"), M("ao-tm", "Áo thun đồng phục màu Trắng size M"),
        }, merged: true, nameLocked: true, catLocked: true);
        var aoS = P("CP.DP.0002", "Áo thun đồng phục size S (riêng)", new[] { M("ao-ns", "Áo thun đồng phục màu Navy size S") }, nameLocked: true, catLocked: true);
        var cks = P("DV.CKS.0001", "Chứng thư số IntrustCA 2 năm", new[]
        {
            M("cks-ra", "Chứng thư số IntrustCA 2 năm", ("brand", "IntrustCA"), ("duration", "2 năm")),
            M("cks-vao", "Gia hạn chữ ký số IntrustCA tổ chức 2 năm", ("brand", "IntrustCA"), ("duration", "2 năm"), ("audience", "Tổ chức")),
        }, merged: true);
        var cksQuota = P("DV.CKS.0002", "Chữ ký số IntrustCA 20.000 lượt - 1 năm", new[] { M("cks-20k", "CKS IntrustCA 20.000 lượt ký 1 năm", ("brand", "IntrustCA")) }, nameLocked: true);
        var tvan = P("DV.TV.0001", "Đường truyền T-VAN 1 năm", new[] { M("tv-1", "Đường truyền TVAN 1 năm") }, catLocked: true);
        var tvanFee = P("DV.TV.0002", "Phí truyền nhận và duy trì T-VAN 1 năm", new[] { M("tv-2", "Phí duy trì TVAN 1 năm") });
        var beer = P("CP.VP.0001", "Bia Heineken lon 330ml", new[] { M("bia", "Bia Heineken lon 330ml") });
        var snap = new CatalogSnapshot
        {
            Mst = "0100000000", GeneratedAt = at.AddHours(-2),
            Categories =
            {
                new CategoryNode { Code = "CP", Name = "Chi phí & dịch vụ mua ngoài", Children =
                {
                    new CategoryNode { Code = "CP.DP", Name = "Đồng phục", Products = { ao, aoS } },
                    new CategoryNode { Code = "CP.VP", Name = "Chi phí văn phòng", Products = { beer } },
                } },
                new CategoryNode { Code = "DV", Name = "Dịch vụ", Children =
                {
                    new CategoryNode { Code = "DV.CKS", Name = "Chữ ký số", Products = { cks, cksQuota } },
                    new CategoryNode { Code = "DV.TV", Name = "Phí truyền nhận và duy trì T-VAN", Products = { tvan, tvanFee } },
                } },
            },
            KeepApart = { new KeepApartRule { KeysA = { "ao-ns" }, KeysB = { "ao-nl", "ao-nxl", "ao-tl", "ao-txl", "ao-tm" },
                                              NameA = "Áo thun đồng phục size S (riêng)", NameB = "Chi phí mua áo đồng phục", At = at.AddMinutes(5) } },
            CategoryRules = { new CategoryRule { Op = "merge", SourcePath = "Dịch vụ > Đường truyền T-VAN theo năm", TargetPath = "Dịch vụ > Phí truyền nhận và duy trì T-VAN", At = at.AddMinutes(20) } },
            Edits =
            {
                new EditEntry { Id = "e1", At = at, User = "ketoan1", Op = "merge_products", ResultCode = "CP.DP.0001" },
                new EditEntry { Id = "e2", At = at.AddMinutes(5), User = "ketoan1", Op = "split_product", ResultCode = "CP.DP.0001,CP.DP.0002" },
                new EditEntry { Id = "e3", At = at.AddMinutes(12), User = "ketoan1", Op = "merge_products", ResultCode = "DV.CKS.0001" },
                new EditEntry { Id = "e4", At = at.AddDays(1), User = "ketoan2", Op = "rename_product", ResultCode = "DV.CKS.0002" },
                new EditEntry { Id = "e5", At = at.AddMinutes(20), User = "ketoan1", Op = "move_products", ResultCode = "DV.TV.0001" },
            },
        };
        CatalogEditor.Recount(snap);
        const string G = "Tổng hợp";
        var aoName = "Chi phí mua áo đồng phục";
        return new()
        {
            new(G, snap, "Áo thun đồng phục màu Navy size 3XL", new("merge", aoName), aoName, "size mới của áo đã gộp"),
            new(G, snap, "Áo thun đồng phục màu Đen size XL", new("merge", aoName), aoName, "màu mới của áo đã gộp"),
            new(G, snap, "ÁO THUN ĐỒNG PHỤC TRẮNG SIZE 2XL", new("merge", aoName), aoName, "viết hoa, thiếu chữ 'màu'"),
            new(G, snap, "Áo thun đồng phục màu Trắng size S", new("split", "size S"), null, "size S đã được tách riêng → không tự gộp"),
            new(G, snap, "Áo khoác đồng phục màu Navy size XL", null, null, "loại áo khác (áo khoác) → không tự gộp"),
            new(G, snap, "Gia hạn chứng thư số IntrustCA 2 năm cho doanh nghiệp", new("merge", "Chứng thư số IntrustCA 2 năm"), null, "mua vào cùng gói → cần bằng chứng, AI quyết định"),
            new(G, snap, "Chứng thư số IntrustCA cá nhân 2 năm", null, null, "gói cá nhân ≠ tổ chức → không được dùng bằng chứng gộp",
                ExpectAbsent: new("merge", "Chứng thư số IntrustCA 2 năm")),
            new(G, snap, "CKS IntrustCA 20.000 lượt ký 3 năm", new("name", "20.000 lượt"), null, "cách đặt tên đã đổi tay"),
            new(G, snap, "Đường truyền T-VAN 3 năm", new("catrule", "Phí truyền nhận và duy trì T-VAN"), null, "quy tắc gộp nhóm T-VAN"),
            new(G, snap, "Bia Tiger lon 330ml", null, null, "mặt hàng không có thói quen nào"),
            new(G, snap, "Dịch vụ vận chuyển hàng hóa nội thành", null, null, "mặt hàng lạ"),
            new(G, snap, "Mực in Canon 2900", null, null, "mặt hàng lạ"),
        };
    }

    /// <summary>
    /// Kịch bản "ngữ nghĩa": mặt hàng mới gọi KHÁC CHỮ so với thói quen đã có (đồng nghĩa, viết tắt, Anh ↔ Việt) —
    /// nơi vector BGE-M3 có thể giúp. Chỉ đo bằng chứng đưa cho AI; tự hiệu chỉnh không được bật (không gộp chỉ vì giống nghĩa).
    /// </summary>
    public static List<EvalCase> Semantic()
    {
        var at = new DateTime(2026, 11, 10, 9, 0, 0);
        Product Locked(string code, string name, string raw, bool nameLocked = false) =>
            P(code, name, new[] { M(code.ToLowerInvariant(), raw) }, nameLocked: nameLocked, catLocked: true);
        var snap = new CatalogSnapshot
        {
            Mst = "0100000001", GeneratedAt = at,
            Categories =
            {
                new CategoryNode { Code = "CP", Name = "Chi phí & dịch vụ mua ngoài", Children =
                {
                    new CategoryNode { Code = "CP.VC", Name = "Chi phí vận chuyển", Products = { Locked("CP.VC.0001", "Phí giao hàng nội thành", "Phí giao hàng nội thành") } },
                    new CategoryNode { Code = "CP.DN", Name = "Điện nước", Products = { Locked("CP.DN.0001", "Tiền điện EVN", "Hóa đơn tiền điện EVN HCMC") } },
                    new CategoryNode { Code = "CP.DU", Name = "Đồ uống văn phòng", Products = { Locked("CP.DU.0001", "Nước suối Lavie 500ml", "Nước uống đóng chai Lavie 500ml", nameLocked: true) } },
                    new CategoryNode { Code = "CP.VT", Name = "Viễn thông", Products = { Locked("CP.VT.0001", "Cước điện thoại Viettel", "Cước dịch vụ viễn thông di động Viettel") } },
                } },
                new CategoryNode { Code = "TS", Name = "Tài sản & công cụ", Children =
                {
                    new CategoryNode { Code = "TS.TB", Name = "Thiết bị văn phòng", Products = { Locked("TS.TB.0001", "Máy tính xách tay Dell Latitude 5430", "Máy tính xách tay Dell Latitude 5430") } },
                } },
                new CategoryNode { Code = "DV", Name = "Dịch vụ", Children =
                {
                    new CategoryNode { Code = "DV.TV", Name = "T-VAN", Products = { P("DV.TV.0001", "Phí duy trì hệ thống và TVAN",
                        new[] { M("tv1", "Phí duy trì hệ thống và TVAN - 1 năm"), M("tv2", "Phí duy trì hệ thống và TVAN - 2 năm") }, merged: true, nameLocked: true, catLocked: true) } },
                    new CategoryNode { Code = "DV.HD", Name = "Hóa đơn điện tử", Products = { P("DV.HD.0001", "Hóa đơn điện tử WinInvoice",
                        new[] { M("hd1", "HĐĐT đầu ra WinInvoice - 500 hóa đơn"), M("hd2", "HĐĐT đầu ra WinInvoice - 1.000 hóa đơn") }, merged: true, nameLocked: true, catLocked: true) } },
                } },
            },
        };
        CatalogEditor.Recount(snap);
        const string G = "Ngữ nghĩa";
        return new()
        {
            new(G, snap, "Cước vận chuyển hàng hóa đi tỉnh", new("category", "Phí giao hàng"), null, "cước vận chuyển ≈ phí giao hàng"),
            new(G, snap, "Tiền điện sinh hoạt tháng 10", new("category", "Tiền điện"), null, "tiền điện ≈ hóa đơn EVN"),
            new(G, snap, "Nước khoáng Lavie 350ml", new("name", "Lavie"), null, "nước khoáng ≈ nước suối"),
            new(G, snap, "Sim 4G Viettel gói data tháng", new("category", "Viettel"), null, "sim data ≈ cước viễn thông"),
            new(G, snap, "Laptop Dell Latitude 5440", new("category", "Dell Latitude"), null, "laptop ≈ máy tính xách tay"),
            new(G, snap, "System maintenance & T-VAN fee - 3 years", new("merge", "Phí duy trì hệ thống và TVAN"), null, "tiếng Anh ↔ tiếng Việt"),
            new(G, snap, "Hóa đơn điện tử đầu ra WinInvoice gói 3.000 số", new("merge", "Hóa đơn điện tử WinInvoice"), null, "hóa đơn điện tử ↔ HĐĐT"),
            new(G, snap, "Xi măng Hà Tiên PCB40 bao 50kg", null, null, "mặt hàng lạ"),
            new(G, snap, "Thép cuộn Hòa Phát D6", null, null, "mặt hàng lạ"),
            new(G, snap, "Dịch vụ tư vấn thuế", null, null, "mặt hàng lạ"),
        };
    }

    /// <summary>Thói quen giả lập từ danh mục thật (xem đầu file).</summary>
    public static List<EvalCase> FromCatalog(string file)
    {
        var snap = JsonSerializer.Deserialize<CatalogSnapshot>(File.ReadAllText(file), Json)!;
        var group = $"Danh mục thật {snap.Mst}";
        var items = CatalogEditor.Walk(snap.Categories).SelectMany(x => x.node.Products.Select(p => (p, owner: x.node))).ToList();
        string Raw(Product p) => p.RawNames.FirstOrDefault()?.Name is { Length: > 0 } r ? TextNormalizer.CleanDisplay(r) : p.Name;

        // Họ sản phẩm: cùng nhóm, cùng họ tên (≥ 2 token), phần khác chỉ là size / màu / số.
        var families = items.GroupBy(x => (x.owner.Code, fam: MemoryVocab.FamilyKey(new[] { x.p.Name })))
            .Where(g => g.Key.fam.Split(' ').Length >= 2 && g.Count() >= 3)
            .Select(g => g.Where(x =>
            {
                var tail = MemoryVocab.Tail(x.p.Name, g.Key.fam);
                return tail.Count > 0 && tail.Select((t, i) => MemoryVocab.VariantClass(t, i > 0 ? tail[i - 1] : null, i > 1 ? tail[i - 2] : null)).All(c => c is not null);
            }).ToList())
            .Where(l => l.Count >= 3).ToList();

        string Display(Product p, string fam)
        {
            int n = fam.Split(' ').Length;
            return string.Join(' ', p.Name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(n)) + " (gộp)";
        }

        CatalogSnapshot Merged(IEnumerable<List<(Product p, CategoryNode owner)>> fams, (Product p, CategoryNode owner)? holdOut)
        {
            var copy = JsonSerializer.Deserialize<CatalogSnapshot>(JsonSerializer.Serialize(snap, Json), Json)!;
            var byCode = CatalogEditor.Walk(copy.Categories).SelectMany(x => x.node.Products.Select(p => (p, owner: x.node))).ToDictionary(x => x.p.Code);
            foreach (var fam in fams)
            {
                var members = fam.Where(x => holdOut is null || x.p.Code != holdOut.Value.p.Code).Select(x => byCode[x.p.Code]).ToList();
                foreach (var (p, owner) in members) owner.Products.Remove(p);
                var famKey = MemoryVocab.FamilyKey(new[] { members[0].p.Name });
                var merged = P(members.Min(x => x.p.Code)!, Display(members[0].p, famKey),
                               members.Select(x => M(x.p.AliasKeys.FirstOrDefault() ?? x.p.Code, x.p.Name)), merged: true, nameLocked: true, catLocked: true);
                members[0].owner.Products.Add(merged);
            }
            if (holdOut is { } h && byCode.TryGetValue(h.p.Code, out var hp)) hp.owner.Products.Remove(hp.p);
            CatalogEditor.Recount(copy);
            return copy;
        }

        var cases = new List<EvalCase>();
        foreach (var fam in families)
            foreach (var h in fam.Take(4))
            {
                var famKey = MemoryVocab.FamilyKey(new[] { h.p.Name });
                var others = fam.Where(x => x.p.Code != h.p.Code).ToList();
                var name = Display(others[0].p, famKey);
                cases.Add(new(group, Merged(new[] { fam }, h), Raw(h.p), new("merge", name), name, $"giấu {h.p.Code}"));
            }
        var inFamily = families.SelectMany(f => f.Select(x => x.p.Code)).ToHashSet();
        var famKeys = families.Select(f => MemoryVocab.FamilyKey(new[] { f[0].p.Name })).ToHashSet();
        var all = Merged(families, null);
        // Mẫu âm tính: bỏ sản phẩm cùng họ nhưng tên chuẩn không có phần biến thể (VD "Áo thun đồng phục" do AI tự gộp XL/2XL) — thực chất là biến thể, không phải âm tính.
        foreach (var x in items.Where(x => !inFamily.Contains(x.p.Code) && !famKeys.Contains(MemoryVocab.FamilyKey(new[] { x.p.Name }))).Take(80))
            cases.Add(new(group, all, Raw(x.p), null, null, "mẫu âm tính"));
        Console.WriteLine($"{group}: {items.Count} sản phẩm, {families.Count} họ biến thể ({string.Join("; ", families.Select(f => $"{f[0].p.Name.Split(' ').Take(4).Aggregate((a, b) => a + " " + b)}… ×{f.Count}"))})");
        return cases;
    }
}
