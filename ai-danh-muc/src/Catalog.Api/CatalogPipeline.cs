using System.Collections.Concurrent;
using System.Diagnostics;
using Catalog.Agents;
using Catalog.Connectors;
using Catalog.Core;

namespace Catalog.Api;

/// <summary>
/// Điều phối 1 lần tạo danh mục. Code làm phần xác định (lấy dữ liệu, lọc, gom trùng, đối tác, sinh mã, kiểm tra);
/// AI chỉ làm phần cần suy luận (5 agent). Tool của agent chỉ đọc dữ liệu đã gom trong bộ nhớ — không gọi API ngoài.
/// </summary>
public sealed partial class CatalogPipeline(
    WinInvoiceClient win, HddvClient hddv, TaxInfoClient taxInfo, ICatalogStore store, AiOptions ai,
    HeuristicCatalogAi heuristic, MemoryService memory, IServiceProvider sp)
{
    ICatalogAi PickAi(string? mode)
    {
        var m = string.IsNullOrWhiteSpace(mode) ? ai.Mode : mode;
        if (!m.Equals("Llm", StringComparison.OrdinalIgnoreCase)) return heuristic;
        if (string.IsNullOrWhiteSpace(ai.Model))
            throw new InvalidOperationException("Ai:Mode = Llm nhưng chưa cấu hình Ai:Model.");
        if (string.IsNullOrWhiteSpace(ai.ApiKey))
            throw new InvalidOperationException("Ai:Mode = Llm nhưng chưa có key: đặt biến môi trường Ai__ApiKey, hoặc Ai:ApiKeyFile trỏ tới file key " +
                                                "(máy chủ không cần key thì đặt Ai:ApiKey bất kỳ).");
        return sp.GetRequiredService<LlmCatalogAi>();
    }

    public async Task RunAsync(CatalogJob job, CancellationToken ct)
    {
        if (job.Request.Mode.Equals("masterdata", StringComparison.OrdinalIgnoreCase)) { await RunMasterDataFetchAsync(job, ct); return; }
        if (job.Request.Mode.Equals("incremental", StringComparison.OrdinalIgnoreCase))
        {
            if (await RunIncrementalAsync(job, ct)) { await RefreshMasterDataAsync(job, ct); return; }
            job.Info("Chưa có danh mục cho MST này → chạy tạo danh mục đầy đủ.");
        }
        await RunFullCatalogAsync(job, ct);
        await RefreshMasterDataAsync(job, ct);
    }

    /// <summary>
    /// Nguồn hóa đơn của job danh mục: lấy MẪU từ WinInvoice / HĐĐV (mặc định), hoặc dùng hóa đơn ĐÃ LƯU trong [From, To]
    /// (Source = stored — không gọi nguồn; danh mục phủ mọi mặt hàng của kỳ đã "lấy đủ").
    /// </summary>
    async Task<(List<InvoiceHeader> invoices, int outCount, int inCount, string? inputError)> GetInvoicesAsync(
        CatalogJob job, CatalogJobRequest req, string mst, DateOnly today, List<string> warnings, CancellationToken ct)
    {
        if (!req.Source.Equals("stored", StringComparison.OrdinalIgnoreCase)) return await FetchInvoicesAsync(job, req, mst, today, warnings, ct);
        var md = sp.GetService<MasterDataService>() ?? throw new InvalidOperationException("Dùng hóa đơn đã lưu cần Storage:Provider = Postgres.");
        var from = req.From ?? throw new InvalidOperationException("Thiếu from / to của kỳ hóa đơn đã lưu.");
        var to = req.To ?? today;
        job.Report(5, $"Dùng hóa đơn đã lưu {from:dd/MM/yyyy}–{to:dd/MM/yyyy} (không gọi WinInvoice / HĐĐV)");
        var (outs, ins, remapped) = await md.LoadStoredAsync(mst, from, to, ct);
        if (!req.IncludeInput) ins.Clear();
        job.Info($"Hóa đơn đã lưu {from:dd/MM/yyyy}–{to:dd/MM/yyyy}: {outs.Count} HĐ đầu ra ({outs.Count(h => h.Cancelled)} hủy), {ins.Count} HĐ đầu vào " +
                 $"({remapped} đọc lại từ chi tiết gốc). Muốn chắc đủ kỳ: \"Lấy đủ hóa đơn theo kỳ\" trước.");
        return (outs.Concat(ins).ToList(), outs.Count(h => !h.Cancelled), ins.Count, null);
    }

    /// <summary>Danh mục vừa đổi → dựng lại master data (nếu MST đã dùng master data) để dòng hàng khớp mã sản phẩm mới.</summary>
    async Task RefreshMasterDataAsync(CatalogJob job, CancellationToken ct)
    {
        if (sp.GetService<MasterDataService>() is not { } md || !await md.ExistsAsync(job.Request.Mst, ct)) return;
        try
        {
            var r = await md.BuildAsync(job.Request.Mst, null, null, ct);
            job.Info($"Dựng lại master data theo danh mục mới: khớp mã sản phẩm {r.Report.ProductMapped:N0}/{r.Report.ProductLines:N0} dòng hàng " +
                     $"({(r.Report.ProductLines == 0 ? 100 : r.Report.ProductMapped * 100.0 / r.Report.ProductLines):0.#}%).");
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { job.Info("⚠ Không dựng lại được master data: " + ex.Message); }
    }

    async Task RunFullCatalogAsync(CatalogJob job, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var req = job.Request;
        var mst = req.Mst;
        var today = HddvClient.TodayVn();
        var engine = PickAi(req.AiMode);
        job.AiEngine = engine.Name;
        var rules = sp.GetRequiredService<PromptLibrary>().CompanyRules(mst);
        if (rules != null) job.Info($"Áp dụng quy tắc riêng: Prompts/rules/{mst}.md");
        // Bộ nhớ HITL: bản danh mục trước (đã gồm chỉnh sửa của người dùng) → bằng chứng thói quen cho AI + áp lại sau khi AI chạy.
        var prev = await store.LoadAsync(mst, ct);
        var warnings = new List<string>();
        var (invoices, outCount, inCount, inputError) = await GetInvoicesAsync(job, req, mst, today, warnings, ct);
        if (invoices.Count == 0) throw new InvalidOperationException(req.Source == "stored"
            ? "Chưa có hóa đơn đã lưu trong kỳ này — \"Lấy đủ hóa đơn theo kỳ\" trước."
            : "Không lấy được hóa đơn nào (kiểm tra thông tin WinInvoice / tài khoản thuế).");
        // Nguồn đầu vào tạm lỗi và không có HĐ đã lưu: tạo lại lúc này sẽ đẩy mọi sản phẩm mua vào sang "tạm vắng" → dừng, giữ bản hiện tại.
        if (inputError != null && inCount == 0 && prev is { Stats.InputInvoices: > 0 })
        {
            int bought = CatalogEditor.AllProducts(prev).Count(p => p.Purchased && !p.Sold);
            throw new InvalidOperationException($"Không lấy được hóa đơn đầu vào ({inputError}) và chưa có HĐ đầu vào đã lưu → dừng, không lưu danh mục, " +
                                                $"để {bought} sản phẩm mua vào không bị chuyển sang tạm vắng. Thử lại khi HĐĐV hoạt động; HĐ đầu ra mới có thể lấy bằng nút \"Cập nhật hóa đơn mới\".");
        }
        await RunFullAsync(job, req, mst, engine, rules, prev, warnings, invoices, outCount, inCount, sw, ct);
    }

    /// <summary>
    /// Lấy HĐ đầu ra (WinInvoice) + đầu vào (HĐĐV), có cache PostgreSQL.
    /// HĐĐV lỗi (VD bên thuế bảo trì) → dùng HĐ đầu vào đã lưu lần trước; inputError = lý do lỗi (null nếu lấy được).
    /// </summary>
    async Task<(List<InvoiceHeader> invoices, int outCount, int inCount, string? inputError)> FetchInvoicesAsync(
        CatalogJob job, CatalogJobRequest req, string mst, DateOnly today, List<string> warnings, CancellationToken ct)
    {
        // ---------- 1. Hóa đơn đầu ra (WinInvoice) ----------
        var invoices = new List<InvoiceHeader>();
        int outCount = 0, inCount = 0;
        string? inputError = null;
        if (req.WinInvoice is { } wa && !string.IsNullOrWhiteSpace(wa.ClientId))
        {
            job.Report(2, $"Lấy {req.OutputLimit} hóa đơn đầu ra gần nhất (WinInvoice)");
            var outs = await win.GetRecentAsync(mst, wa, req.OutputLimit, today, job.Info, p => job.Report(2 + p * 23 / 100, null), ct);
            invoices.AddRange(outs);
            outCount = outs.Count(h => !h.Cancelled);
        }
        else warnings.Add("Không có thông tin WinInvoice → bỏ qua hóa đơn đầu ra.");

        // ---------- 2. Hóa đơn đầu vào (HĐĐV — hddv.wininvoice.vn) ----------
        if (req.IncludeInput)
        {
            if (!hddv.CanList) warnings.Add("Chưa cấu hình Hddv:InternalKey / Hddv:PartnerKey → bỏ qua hóa đơn đầu vào.");
            else
            {
                job.Report(25, $"Lấy hóa đơn đầu vào {req.InputMonths} tháng gần nhất (HĐĐV)");
                try
                {
                    var ins = await hddv.GetRecentPurchasesAsync(mst, req.InputLimit, req.InputMonths, req.Tct, job.Info, p => job.Report(25 + p * 15 / 100, null), ct);
                    invoices.AddRange(ins);
                    inCount = ins.Count;
                    if (ins.Count > 0 && ins.All(h => h.Lines.Count == 0)) warnings.Add("HĐ đầu vào không có dòng hàng (thiếu quyền invoice-detail) → chỉ dùng cho danh mục nhà cung cấp.");
                }
                catch (Exception ex) when (ex is HddvException or HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
                {
                    inputError = ex.Message;
                    var cached = await CachedInputAsync(job, mst, req, today, ct);
                    var msg = cached.Count == 0 ? "Đầu vào: " + ex.Message
                        : $"Đầu vào: HĐĐV lỗi ({ex.Message}) → dùng {cached.Count} HĐ đầu vào đã lưu (đến {cached.Max(h => h.Date):dd/MM/yyyy}); " +
                          "HĐ đầu vào mới hơn sẽ có khi HĐĐV hoạt động lại.";
                    invoices.AddRange(cached);
                    inCount = cached.Count;
                    warnings.Add(msg);
                    job.Info("⚠ " + msg);
                }
            }
        }
        return (invoices, outCount, inCount, inputError);
    }

    /// <summary>
    /// Job Master Data theo kỳ: lấy ĐỦ HĐ đầu ra + đầu vào trong [From, To] (lưu cache PostgreSQL), rồi dựng lại Master Data của MST.
    /// Không gọi AI, không đổi danh mục. Nguồn nào lỗi thì vẫn dựng từ phần đã có và ghi cảnh báo.
    /// </summary>
    async Task RunMasterDataFetchAsync(CatalogJob job, CancellationToken ct)
    {
        var req = job.Request;
        var today = HddvClient.TodayVn();
        var to = req.To ?? today;
        var from = req.From ?? new DateOnly(to.Year, (to.Month - 1) / 3 * 3 + 1, 1);   // mặc định: đầu quý của ngày cuối
        if (from > to) throw new InvalidOperationException("Khoảng ngày không hợp lệ (from > to).");
        var md = sp.GetService<MasterDataService>() ?? throw new InvalidOperationException("Master Data cần Storage:Provider = Postgres.");
        var warnings = new List<string>();
        int outN = 0, inN = 0;
        if (req.WinInvoice is { } wa && !string.IsNullOrWhiteSpace(wa.ClientId))
        {
            job.Report(2, $"Lấy đủ HĐ đầu ra {from:dd/MM/yyyy}–{to:dd/MM/yyyy} (WinInvoice)");
            try { outN = (await win.GetRangeAsync(req.Mst, wa, from, to, today, job.Info, p => job.Report(2 + p * 38 / 100, null), ct)).Count; }
            catch (Exception ex) when (ex is WinInvoiceException or HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
            { warnings.Add("Đầu ra: " + ex.Message); job.Info("⚠ Đầu ra: " + ex.Message); }
        }
        else warnings.Add("Không có thông tin WinInvoice → bỏ qua HĐ đầu ra.");
        if (req.IncludeInput && hddv.CanList)
        {
            job.Report(40, $"Lấy đủ HĐ đầu vào {from:dd/MM/yyyy}–{to:dd/MM/yyyy} + chi tiết dòng mọi HĐ (HĐĐV)");
            try { inN = (await hddv.GetPurchasesInRangeAsync(req.Mst, from, to, req.Tct, job.Info, p => job.Report(40 + p * 50 / 100, null), ct)).Count; }
            catch (Exception ex) when (ex is HddvException or HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
            { warnings.Add("Đầu vào: " + ex.Message); job.Info("⚠ Đầu vào: " + ex.Message); }
        }
        job.Report(92, "Dựng lại Master Data");
        var r = await md.BuildAsync(req.Mst, null, null, ct);
        foreach (var p in r.Periods.Where(p => p.Kind == "thang" && Bounds(p.Period) is var (s, e) && e >= from && s <= to))
            job.Info($"Tháng {p.Period}: bán ra {p.Out.Invoices} HĐ ({p.Coverage.GetValueOrDefault("Out")?.Status}), " +
                     $"mua vào {p.In.Invoices} HĐ ({p.Coverage.GetValueOrDefault("In")?.Status}).");
        job.Warnings = warnings;
        job.Info($"Xong: lấy {outN} HĐ đầu ra + {inN} HĐ đầu vào trong kỳ; master data {r.Report.Invoices} HĐ → {r.Report.Lines} dòng.");
        static (DateOnly, DateOnly) Bounds(string month) => MasterDataBuilder.Bounds("thang", month);
    }

    async Task<List<InvoiceHeader>> CachedInputAsync(CatalogJob job, string mst, CatalogJobRequest req, DateOnly today, CancellationToken ct)
    {
        try
        {
            return await sp.GetRequiredService<IInvoiceCache>()
                .GetRecentAsync(mst, InvoiceSources.Hddv, today.AddMonths(-Math.Max(1, req.InputMonths)), Math.Max(1, req.InputLimit), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            job.Info("⚠ Không đọc được HĐ đầu vào đã lưu: " + ex.Message);
            return new();
        }
    }

    async Task RunFullAsync(CatalogJob job, CatalogJobRequest req, string mst, ICatalogAi engine, string? rules, CatalogSnapshot? prev,
                            List<string> warnings, List<InvoiceHeader> invoices, int outCount, int inCount, Stopwatch sw, CancellationToken ct)
    {

        // ---------- 3. Lọc + gom trùng + đối tác (code) ----------
        job.Report(40, "Lọc hóa đơn, gom trùng mặt hàng, dựng danh mục đối tác (code)");
        var filtered = InvoiceFilter.Apply(invoices);
        var grouping = ItemGrouper.Group(filtered.Valid);
        var groups = grouping.Groups;
        var partners = PartnerBuilder.Build(filtered.Valid);
        job.Info($"{filtered.Valid.Count} HĐ hợp lệ (bỏ {filtered.Cancelled} hủy, {filtered.Replaced} bị thay thế; {filtered.Adjustments} HĐ điều chỉnh không tạo sản phẩm) " +
                 $"→ {grouping.TotalLines} dòng ({grouping.ExcludedLines} dòng chiết khấu/ghi chú/điều chỉnh) → {groups.Count} nhóm mặt hàng, {partners.Count} đối tác.");
        if (groups.Count == 0) throw new InvalidOperationException("Không còn dòng hàng nào sau khi lọc.");

        var company = await ProfileAsync(mst, req, ct);

        // ---------- Bộ nhớ thói quen (Zero-Mem: không gọi LLM; chỉ đưa bằng chứng liên quan vào từng batch) ----------
        var mode = memory.Settings.Mode;
        ZeroMemIndex? memIndex = null;
        Dictionary<string, float[]>? qvecs = null;
        string? globalPrefs = null;
        Func<IReadOnlyList<ItemGroup>, string?>? prefsFor = null;
        int prefBatches = 0, prefLines = 0;
        if (prev != null && mode.Equals("Digest", StringComparison.OrdinalIgnoreCase))
        {
            globalPrefs = PreferenceDigest.Build(prev);
            if (globalPrefs != null) job.Info($"Thói quen (tóm tắt): {globalPrefs.Split((char)10).Length} dòng cho mọi batch.");
        }
        else if (prev != null && mode.Equals("ZeroMem", StringComparison.OrdinalIgnoreCase))
        {
            job.Report(44, "Bộ nhớ thói quen: dựng đồ thị + phân cấp thời gian");
            var (idx, warn) = await memory.BuildAsync(prev, ct);
            if (warn != null) { warnings.Add(warn); job.Info("⚠ " + warn); }
            if (idx.Units.Count > 0)
            {
                memIndex = idx;
                qvecs = idx.HasVectors ? await memory.EmbedQueriesAsync(groups.Select(g => g.DisplayName), ct) : null;
                globalPrefs = idx.GlobalRules();
                var index = idx;
                var vecs = qvecs;
                prefsFor = items =>
                {
                    var (text, hits) = index.ForBatch(items.Select(g => new MemoryQuery(g.DisplayName, null, g.Codes)).ToList(), vecs);
                    Interlocked.Increment(ref prefBatches);
                    Interlocked.Add(ref prefLines, hits.Count);
                    return text;
                };
                job.Info($"Bộ nhớ thói quen (Zero-Mem): {idx.Units.Count} đơn vị ({string.Join(", ", idx.Units.GroupBy(u => u.Kind).Select(g => $"{g.Count()} {g.Key}"))}), " +
                         $"vector: {(idx.HasVectors && qvecs != null ? memory.ConfiguredModel : "không — dùng đồ thị + từ khóa")}; mỗi batch chỉ nhận bằng chứng liên quan (tối đa {memory.Settings.ZeroMem.MaxLinesPerBatch} dòng).");
            }
        }
        var ctx = new AiContext { Log = job.Info, Ct = ct, CompanyRules = rules, Preferences = globalPrefs, PreferencesFor = prefsFor };

        // ---------- 4. Agent 1: khung danh mục ----------
        job.Report(45, $"Agent 1: dựng khung danh mục — {engine.Name}");
        var skeleton = await engine.BuildSkeletonAsync(company, groups.Take(Math.Max(10, ai.SkeletonTopItems)).ToList(), ctx);
        var cats = skeleton.Categories;
        job.Info($"Khung: {cats.Count} nhóm. {skeleton.BusinessSummary}");

        // ---------- 5. Agent 2: phân loại (song song theo batch) ----------
        var batches = groups.Chunk(Math.Max(10, ai.ClassifyBatchSize)).ToList();
        job.Report(50, $"Agent 2: chuẩn hóa + phân loại {groups.Count} mặt hàng ({batches.Count} batch)");
        var cls = new ConcurrentDictionary<string, ItemClassification>();
        var proposals = new ConcurrentBag<NewCategoryProposal>();
        int done = 0, failed = 0;
        await Parallel.ForEachAsync(batches.Select((b, i) => (b, i)),
            new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, ai.MaxParallel), CancellationToken = ct },
            async (x, _) =>
            {
                ClassificationBatch r;
                try { r = await engine.ClassifyAsync(skeleton, x.b, ctx); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    Interlocked.Increment(ref failed);
                    job.Info($"⚠ Agent 2 lỗi batch {x.i + 1} ({x.b.Length} mặt hàng): {ex.Message} → đưa vào '{CatalogAssembler.FallbackName}'.");
                    r = new ClassificationBatch();
                }
                // Id nhóm đề xuất chỉ duy nhất trong 1 batch → gắn tiền tố batch.
                var prefix = $"B{x.i + 1}_";
                var ids = r.NewCategories.Select(n => n.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var n in r.NewCategories) { n.Id = prefix + n.Id; proposals.Add(n); }
                foreach (var it in r.Items)
                {
                    if (ids.Contains(it.CategoryId)) it.CategoryId = prefix + it.CategoryId;
                    cls[it.Id] = it;
                }
                foreach (var g in x.b.Where(g => !cls.ContainsKey(g.Id)))
                    cls[g.Id] = new ItemClassification { Id = g.Id, CanonicalName = g.DisplayName, CategoryId = CatalogAssembler.FallbackId, ItemType = "khac", Confidence = 0, Note = "AI không trả kết quả" };
                var d = Interlocked.Increment(ref done);
                job.Report(50 + d * 25 / batches.Count, null);
            });
        if (failed == batches.Count) throw new InvalidOperationException("Agent 2 lỗi ở mọi batch — kiểm tra cấu hình LLM (xem log).");
        MergeProposals(cats, proposals, cls);
        if (prefBatches > 0) job.Info($"Bằng chứng thói quen đưa vào Agent 2: trung bình {(double)prefLines / prefBatches:0.#} dòng / batch ({prefBatches} batch).");

        // Hiệu chỉnh SAU khi AI đọc: mặt hàng mới là biến thể của sản phẩm người dùng đã gộp tay → đặt đúng tên đã gộp (code gộp + giữ mã).
        var fixes = new List<CalibrationFix>();
        if (memIndex != null && memory.Settings.Calibrate && prev != null)
        {
            var known = CatalogEditor.AllProducts(prev).SelectMany(p => p.AliasKeys).Concat(prev.Dormant.SelectMany(d => d.AliasKeys)).ToHashSet();
            fixes = MemoryCalibrator.Apply(groups, cls,
                g => memIndex.Retrieve(new MemoryQuery(g.DisplayName, cls.TryGetValue(g.Id, out var c) ? ProductMath.CleanAttrs(c.Attributes) : null, g.Codes),
                                       qvecs != null && qvecs.TryGetValue(g.DisplayName, out var v) ? v : null),
                known);
            if (fixes.Count > 0) job.Info($"Áp thói quen (sau Agent 2): {fixes.Count} mặt hàng mới — " + string.Join("; ", fixes.Take(5)) + (fixes.Count > 5 ? "…" : "") + " → chờ kế toán duyệt.");
        }

        // ---------- 6. Gộp trùng: trùng tên chuẩn → code gộp luôn; gần giống → Agent 3 ----------
        job.Report(75, "Gộp mặt hàng trùng (code + Agent 3)");
        var exact = DedupeCandidates.ExactNameMerges(groups, cls);
        var exactAway = exact.SelectMany(m => m.MergeIds).ToHashSet();
        var remaining = groups.Where(g => !exactAway.Contains(g.Id)).ToList();
        var vectors = await EmbedAsync(remaining, cls, job, warnings, ct);
        var (clusters, crossPairs, embedPairs) = DedupeCandidates.BuildWithStats(remaining, cls, vectors: vectors, embedThreshold: ai.EmbedThreshold);
        if (crossPairs + embedPairs > 0) job.Info($"Ghép bán ra ↔ mua vào theo thuộc tính định giá: {crossPairs} cặp" + (vectors != null ? $", theo embedding: {embedPairs} cặp" : "") + " → đưa vào cụm cho Agent 3.");
        var aiMerges = clusters.Count == 0 ? new List<MergeDecision>()
            : await Safe(() => engine.DedupeAsync(clusters, ctx), new List<MergeDecision>(), "Agent 3", job, warnings);
        var merges = exact.Concat(aiMerges).ToList();
        var mergedAway = merges.SelectMany(m => m.MergeIds).ToHashSet();
        job.Info($"Gộp theo tên chuẩn trùng khớp (code): {exactAway.Count} mặt hàng. {clusters.Count} cụm nghi trùng → Agent 3 gộp thêm {aiMerges.Sum(m => m.MergeIds.Count)} mặt hàng.");

        // ---------- 7. Agent 4: rà soát cây ----------
        job.Report(82, "Agent 4: rà soát cây danh mục");
        var stats = CatalogAssembler.Stats(cats, groups, cls, mergedAway)
                                    .Where(s => s.Products > 0 || cats.Any(c => c.ParentId == s.Id)).ToList();
        var changes = await Safe(() => engine.ReviewAsync(skeleton, stats, ctx), new List<TaxonomyChange>(), "Agent 4", job, warnings);
        var catMap = CatalogAssembler.ApplyTaxonomyChanges(cats, changes, warnings);
        if (changes.Count > 0) job.Info($"Agent 4: {changes.Count} chỉnh sửa ({string.Join(", ", changes.GroupBy(c => c.Op).Select(g => $"{g.Count()} {g.Key}"))}).");

        // ---------- 8. Lắp cây + sinh mã (code) ----------
        job.Report(87, "Lắp cây danh mục, sinh mã sản phẩm");
        var asm = CatalogAssembler.Build(cats, groups, cls, merges, catMap, ai.ReviewThreshold, prev?.KeepApart);
        if (asm.BlockedMerges > 0) job.Info($"Giữ riêng {asm.BlockedMerges} cặp mặt hàng người dùng đã tách (không gộp lại).");
        var mem = new CatalogSnapshot { Mst = mst, Categories = asm.Roots };
        if (prev != null) job.Info(CatalogMemory.Apply(mem, prev, asm.ProductByGroup));
        PartnerBuilder.AttachTopProducts(partners, grouping.Refs, asm.ProductByGroup);

        // ---------- 9. Agent 5: phân loại đối tác ----------
        job.Report(90, "Agent 5: phân loại đối tác");
        var ranks = ai.PartnerRanksForAi.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToHashSet();
        var companies = partners.Where(p => !p.IsIndividualGroup).ToList();
        // Đối tác dùng số CCCD (12 số) làm MST là cá nhân / hộ kinh doanh: phân loại bằng luật, không gửi tên cá nhân cho LLM bên ngoài.
        var toAi = ReferenceEquals(engine, heuristic) ? companies
            : companies.Where(p => ranks.Contains(p.Rank) && !PartnerBuilder.IsPersonalId(p.Mst)).ToList();
        var pc = toAi.Count == 0 ? new List<PartnerClassification>()
            : await Safe(() => engine.ClassifyPartnersAsync(company, toAi, ctx), new List<PartnerClassification>(), "Agent 5", job, warnings);
        var rest = companies.Where(p => !pc.Any(c => c.Key == p.Key)).ToList();
        if (rest.Count > 0) pc.AddRange(await heuristic.ClassifyPartnersAsync(company, rest, ctx));
        var pcMap = pc.GroupBy(c => c.Key).ToDictionary(g => g.Key, g => g.First());
        foreach (var p in companies.Where(p => pcMap.ContainsKey(p.Key)))
        {
            var c = pcMap[p.Key];
            p.Segment = c.Segment;
            p.Industry = string.IsNullOrWhiteSpace(c.Industry) ? null : c.Industry.Trim();
            p.SegmentConfidence = Math.Round(c.Confidence, 2);
        }

        // ---------- 10. Kiểm tra + lưu ----------
        job.Report(95, "Kiểm tra và lưu danh mục");
        warnings.AddRange(asm.Warnings);
        warnings.AddRange(CatalogAssembler.Validate(asm.Roots, groups.Count, asm.ProductByGroup.Count, asm.NotProducts));
        var all = CatalogAssembler.Flatten(asm.Roots).ToList();
        var products = all.SelectMany(n => n.Products).ToList();
        var snap = new CatalogSnapshot
        {
            Mst = mst,
            CompanyName = company.Name,
            GeneratedAt = DateTime.Now,
            AiEngine = engine.Name,
            BusinessSummary = skeleton.BusinessSummary,
            Categories = asm.Roots,
            Partners = partners,
            Warnings = warnings,
            CategoryRules = mem.CategoryRules,
            ProcessedInvoices = filtered.Valid.Select(h => h.Key).Distinct().ToList(),
            UpdatedAt = DateTime.Now,
            UpdateKind = "generate",
            MappingRuns = prev?.MappingRuns.ToList() ?? new(),
            Reviews = prev?.Reviews.Where(r => r.Status != "pending").ToList() ?? new(),
            KeepApart = mem.KeepApart,
            Dormant = mem.Dormant,
            RetiredCodes = mem.RetiredCodes,
            Edits = mem.Edits,
            Stats = new CatalogStats
            {
                From = filtered.Valid.Count > 0 ? filtered.Valid.Min(h => h.Date) : null,
                To = filtered.Valid.Count > 0 ? filtered.Valid.Max(h => h.Date) : null,
                OutputInvoices = outCount,
                InputInvoices = inCount,
                DroppedInvoices = filtered.Cancelled + filtered.Replaced,
                AdjustmentInvoices = filtered.Adjustments,
                Lines = grouping.TotalLines,
                ExcludedLines = grouping.ExcludedLines,
                ItemGroups = groups.Count,
                Products = products.Count,
                NotProducts = asm.NotProducts,
                Categories = all.Count,
                Partners = partners.Count,
                NeedsReview = products.Count(p => p.NeedsReview),
                AiCalls = ctx.Usage.Calls,
                PromptTokens = ctx.Usage.PromptTokens,
                CompletionTokens = ctx.Usage.CompletionTokens,
                DurationSeconds = Math.Round(sw.Elapsed.TotalSeconds, 1),
            },
        };

        // Giữ thông tin đã "Làm mới" (tra cứu MST) của lần tạo trước.
        if (prev != null)
        {
            var old = prev.Partners.Where(p => p.RefreshedAt != null).ToDictionary(p => p.Key);
            foreach (var p in snap.Partners.Where(p => old.ContainsKey(p.Key)))
            {
                var o = old[p.Key];
                (p.OfficialName, p.OfficialAddress, p.MstStatus, p.MstStatusCode, p.MstRisk, p.TaxOffice, p.RefreshedAt, p.InfoSource, p.RefreshError) =
                    (o.OfficialName, o.OfficialAddress, o.MstStatus, o.MstStatusCode, o.MstRisk, o.TaxOffice, o.RefreshedAt, o.InfoSource, o.RefreshError);
            }
        }
        // Mục chờ duyệt của bản trước mà mặt hàng vẫn nằm đúng sản phẩm → giữ lại (không bắt kế toán mất mục chưa kịp duyệt).
        int carried = IncrementalApply.CarryPendingReviews(prev, snap);
        if (carried > 0) job.Info($"Giữ {carried} mục chờ duyệt của bản trước (mặt hàng vẫn nằm đúng sản phẩm).");
        // Mặt hàng mới được gộp vào sản phẩm đã gộp tay theo thói quen → kế toán duyệt (Đồng ý / Không đúng — tách ra).
        foreach (var f in fixes)
            if (asm.ProductByGroup.TryGetValue(f.GroupId, out var prod) && groups.FirstOrDefault(g => g.Id == f.GroupId) is { } grp
                && !snap.Reviews.Any(x => x.Status == "pending" && x.MemberKey == grp.Key))
                snap.Reviews.Add(IncrementalApply.Review(snap, new MappingResult { Group = grp, Type = "habit", Product = prod, Evidence = f.Unit, Confidence = 0.9 }, "generate"));
        IncrementalApply.TrimReviews(snap);
        await store.SaveAsync(snap, ct);
        memory.ReindexInBackground(snap);
        job.Stats = snap.Stats;
        job.Warnings = warnings;
        job.Info($"Xong: {products.Count} sản phẩm / {all.Count} nhóm, {partners.Count} đối tác, {ctx.Usage.Calls} lần gọi AI " +
                 $"({ctx.Usage.PromptTokens:N0} + {ctx.Usage.CompletionTokens:N0} token), {sw.Elapsed.TotalSeconds:N1}s.");
    }

    /// <summary>Embedding tên chuẩn (tùy chọn — Ai:EmbeddingModel, VD BGE-M3). Lỗi thì bỏ qua, chỉ cảnh báo.</summary>
    async Task<Dictionary<string, float[]>?> EmbedAsync(List<ItemGroup> items, IReadOnlyDictionary<string, ItemClassification> cls, CatalogJob job, List<string> warnings, CancellationToken ct)
    {
        // Embedding qua cache (aicat.embedding) + tạm ngắt khi endpoint lỗi; không có thì gộp trùng bằng trigram + thuộc tính + LLM.
        var list = items.Where(g => cls.TryGetValue(g.Id, out var c) && c.IsProduct).ToList();
        if (memory.Embedder is null || list.Count < 2) return null;
        try
        {
            var vecs = await memory.TryEmbedAsync(list.Select(g => cls[g.Id].CanonicalName is { Length: > 0 } n ? n : g.DisplayName).ToList(), ct);
            if (vecs is null) { warnings.Add("Embedding không phản hồi, gộp trùng không dùng vector: " + memory.LastError); return null; }
            job.Info($"Embedding ({memory.ConfiguredModel}) cho bước gộp trùng: {vecs.Count} mặt hàng.");
            return list.Select((g, i) => (g.Id, v: vecs[i])).ToDictionary(x => x.Id, x => x.v);
        }
        catch (Exception ex) when (ex is LlmException or HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            warnings.Add("Embedding lỗi, bỏ qua: " + ex.Message);
            job.Info("⚠ Embedding lỗi, bỏ qua: " + ex.Message);
            return null;
        }
    }

    async Task<CompanyProfile> ProfileAsync(string mst, CatalogJobRequest req, CancellationToken ct)
    {
        var p = new CompanyProfile { Mst = mst, Name = req.CompanyName?.Trim() ?? "" };
        if (p.Name.Length == 0 && taxInfo.IsConfigured)
        {
            try
            {
                var info = await taxInfo.LookupAsync(mst, ct);
                if (info.Success) { p.Name = info.Name; p.Address = info.Address; }
            }
            catch (Exception ex) when (ex is TaxInfoException or HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested) { /* không bắt buộc */ }
        }
        if (p.Name.Length == 0) p.Name = $"Doanh nghiệp MST {mst}";
        return p;
    }

    /// <summary>Gộp các nhóm mới do Agent 2 đề xuất ở nhiều batch: trùng tên + cùng cha → 1 nhóm.</summary>
    static void MergeProposals(List<CategoryDef> cats, IEnumerable<NewCategoryProposal> proposals, ConcurrentDictionary<string, ItemClassification> cls)
    {
        var l1 = cats.Where(c => string.IsNullOrEmpty(c.ParentId)).Select(c => c.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var byName = new Dictionary<string, CategoryDef>();
        foreach (var c in cats) byName.TryAdd((c.ParentId ?? "") + "|" + TextNormalizer.Unaccent(c.Name), c);
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in proposals.OrderBy(p => p.Id))
        {
            var parent = !string.IsNullOrEmpty(p.ParentId) && l1.Contains(p.ParentId) ? p.ParentId : null;
            var key = (parent ?? "") + "|" + TextNormalizer.Unaccent(p.Name);
            if (byName.TryGetValue(key, out var existing)) { map[p.Id] = existing.Id; continue; }
            var def = new CategoryDef { Id = p.Id, Name = p.Name, ParentId = parent, Description = p.Reason };
            cats.Add(def);
            byName[key] = def;
            if (parent is null) l1.Add(def.Id);
            map[p.Id] = def.Id;
        }
        foreach (var c in cls.Values)
            if (map.TryGetValue(c.CategoryId ?? "", out var id)) c.CategoryId = id;
    }

    static async Task<T> Safe<T>(Func<Task<T>> f, T fallback, string agent, CatalogJob job, List<string> warnings)
    {
        try { return await f(); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            warnings.Add($"{agent} lỗi, bỏ qua bước này: {ex.Message}");
            job.Info($"⚠ {agent} lỗi: {ex.Message}");
            return fallback;
        }
    }
}
