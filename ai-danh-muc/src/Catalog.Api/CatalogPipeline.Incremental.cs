using System.Collections.Concurrent;
using System.Diagnostics;
using Catalog.Agents;
using Catalog.Connectors;
using Catalog.Core;

namespace Catalog.Api;

/// <summary>
/// "Cập nhật hóa đơn mới" (mỗi kỳ hạch toán): chỉ xử lý HĐ chưa có trong danh mục, áp danh mục + thói quen sẵn có
/// (khớp mã cũ / tên đã biết / biến thể theo thói quen — không gọi AI), chỉ mặt hàng thật sự mới mới hỏi Agent 2.
/// Thay đổi tự áp (thói quen, AI) vào danh sách chờ kế toán duyệt.
/// </summary>
public sealed partial class CatalogPipeline
{
    /// <returns>false = MST chưa có danh mục (phải tạo đầy đủ).</returns>
    async Task<bool> RunIncrementalAsync(CatalogJob job, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var req = job.Request;
        var mst = req.Mst;
        var snap = await store.LoadAsync(mst, ct);
        if (snap is null) return false;
        var engine = PickAi(req.AiMode);
        job.AiEngine = engine.Name;
        var rules = sp.GetRequiredService<PromptLibrary>().CompanyRules(mst);
        var warnings = new List<string>();
        job.Report(1, "Cập nhật hóa đơn mới vào danh mục sẵn có");

        // ---------- 1. Lấy HĐ (có cache) + chỉ giữ HĐ chưa đưa vào danh mục ----------
        var (invoices, _, _, _) = await GetInvoicesAsync(job, req, mst, HddvClient.TodayVn(), warnings, ct);
        var filtered = InvoiceFilter.Apply(invoices);
        var processed = snap.ProcessedInvoices.ToHashSet(StringComparer.OrdinalIgnoreCase);
        List<InvoiceHeader> fresh;
        if (processed.Count == 0 && snap.Stats.To is { } upTo)
        {
            // Danh mục tạo từ bản cũ chưa lưu danh sách HĐ đã xử lý → coi HĐ tới ngày cuối của dữ liệu cũ là đã có.
            fresh = filtered.Valid.Where(h => h.Date > upTo).ToList();
            snap.ProcessedInvoices.AddRange(filtered.Valid.Where(h => h.Date <= upTo).Select(h => h.Key));
            job.Info($"Danh mục tạo từ bản cũ chưa lưu danh sách HĐ đã xử lý → coi HĐ đến ngày {upTo:dd/MM/yyyy} là đã có.");
        }
        else fresh = filtered.Valid.Where(h => !processed.Contains(h.Key)).ToList();
        job.Info($"{filtered.Valid.Count} HĐ hợp lệ, {fresh.Count} HĐ mới chưa có trong danh mục (đã có {snap.ProcessedInvoices.Count} HĐ).");
        if (fresh.Count == 0)
        {
            job.Info("Không có hóa đơn mới kể từ lần cập nhật trước — danh mục giữ nguyên.");
            job.Stats = snap.Stats;
            job.Warnings = warnings;
            return true;
        }

        // ---------- 2. Gom mặt hàng của HĐ mới + khớp danh mục / thói quen (không gọi AI) ----------
        job.Report(45, "Áp danh mục + thói quen cho mặt hàng mới (không gọi AI)");
        var grouping = ItemGrouper.Group(fresh);
        var groups = grouping.Groups;
        var (idx, warn) = await memory.BuildAsync(snap, ct);
        if (warn != null) { warnings.Add(warn); job.Info("⚠ " + warn); }
        var qvecs = idx.HasVectors ? await memory.EmbedQueriesAsync(groups.Select(g => g.DisplayName), ct) : null;
        bool useMemory = !memory.Settings.Mode.Equals("Off", StringComparison.OrdinalIgnoreCase);
        var results = CatalogMapper.MapKnown(snap, groups, useMemory ? idx : null, qvecs);
        var unknown = results.Where(r => r.Type == "unknown").ToList();
        int C(string t) => results.Count(r => r.Type == t);
        job.Info($"{groups.Count} mặt hàng mới: {C("alias")} khớp mã cũ, {C("name")} khớp theo tên đã biết, {C("habit")} theo thói quen gộp tay, " +
                 $"{C("dormant")} sản phẩm quay lại → {unknown.Count} mặt hàng cần AI.");

        // ---------- 3. Mặt hàng thật sự mới → Agent 2 xếp vào khung nhóm sẵn có ----------
        var ctx = new AiContext
        {
            Log = job.Info, Ct = ct, CompanyRules = rules, Preferences = useMemory ? idx.GlobalRules() : null,
            PreferencesFor = useMemory && idx.Units.Count > 0
                ? items => idx.ForBatch(items.Select(g => new MemoryQuery(g.DisplayName, null, g.Codes)).ToList(), qvecs).text : null,
        };
        if (unknown.Count > 0)
        {
            job.Report(55, $"Agent 2: xếp {unknown.Count} mặt hàng mới vào khung nhóm sẵn có — {engine.Name}");
            var skeleton = new CategorySkeleton
            {
                BusinessSummary = snap.BusinessSummary ?? "",
                Categories = CatalogEditor.Walk(snap.Categories)
                    .Select(x => new CategoryDef { Id = x.node.Code, Name = x.node.Name, ParentId = x.parent?.Code, Description = x.node.Description }).ToList(),
            };
            var ugroups = unknown.Select(r => r.Group).ToList();
            var cls = new ConcurrentDictionary<string, ItemClassification>();
            var proposals = new ConcurrentBag<NewCategoryProposal>();
            var batches = ugroups.Chunk(Math.Max(10, ai.ClassifyBatchSize)).ToList();
            int done = 0;
            await Parallel.ForEachAsync(batches.Select((b, i) => (b, i)),
                new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, ai.MaxParallel), CancellationToken = ct },
                async (x, _) =>
                {
                    ClassificationBatch r;
                    try { r = await engine.ClassifyAsync(skeleton, x.b, ctx); }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        job.Info($"⚠ Agent 2 lỗi batch {x.i + 1}: {ex.Message} → đưa vào '{CatalogAssembler.FallbackName}'.");
                        r = new ClassificationBatch();
                    }
                    var prefix = $"B{x.i + 1}_";
                    var ids = r.NewCategories.Select(n => n.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    foreach (var n in r.NewCategories) { n.Id = prefix + n.Id; proposals.Add(n); }
                    foreach (var it in r.Items) { if (ids.Contains(it.CategoryId)) it.CategoryId = prefix + it.CategoryId; cls[it.Id] = it; }
                    foreach (var g in x.b.Where(g => !cls.ContainsKey(g.Id)))
                        cls[g.Id] = new ItemClassification { Id = g.Id, CanonicalName = g.DisplayName, CategoryId = "", ItemType = "khac", Confidence = 0, Note = "AI không trả kết quả" };
                    job.Report(55 + Interlocked.Increment(ref done) * 25 / batches.Count, null);
                });

            // Thói quen trên kết quả AI (tên AI đặt cũng có thể là biến thể của sản phẩm đã gộp tay).
            var fixes = useMemory && memory.Settings.Calibrate
                ? MemoryCalibrator.Apply(ugroups, cls, g => idx.Retrieve(new MemoryQuery(g.DisplayName, cls.TryGetValue(g.Id, out var c) ? ProductMath.CleanAttrs(c.Attributes) : null, g.Codes),
                                                                          qvecs != null && qvecs.TryGetValue(g.DisplayName, out var v) ? v : null), new HashSet<string>())
                : new List<CalibrationFix>();
            var byCode = CatalogEditor.AllProducts(snap).GroupBy(p => p.Code).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var byName = new Dictionary<string, Product>();
            foreach (var p in CatalogEditor.AllProducts(snap))
                foreach (var n in new[] { p.Name }.Concat(p.Members.Select(m => m.Name)))
                    if (CatalogMapper.NameOf(n) is { Length: > 2 } k) byName.TryAdd(k, p);
            var fresher = new Dictionary<string, List<MappingResult>>();
            foreach (var r in unknown)
            {
                var c = cls.GetValueOrDefault(r.Group.Id);
                r.Classification = c;
                if (c is null || !c.IsProduct) { r.Type = "not-product"; continue; }
                if (fixes.FirstOrDefault(f => f.GroupId == r.Group.Id) is { Unit.ResultCode: { } code } fix && byCode.TryGetValue(code, out var hp))
                { r.Type = "habit"; r.Product = hp; r.Evidence = fix.Unit; r.Confidence = 0.9; continue; }
                if (byName.TryGetValue(CatalogMapper.NameOf(c.CanonicalName), out var ep)) { r.Type = "ai-existing"; r.Product = ep; r.Confidence = c.Confidence; continue; }
                r.Type = "ai-new";
                var key = CatalogMapper.NameOf(c.CanonicalName) + "|" + r.Group.Unit;
                if (!fresher.TryGetValue(key, out var l)) fresher[key] = l = new();
                l.Add(r);
            }
            foreach (var list in fresher.Values)
            {
                var c0 = list[0].Classification!;
                var cat = ResolveCategory(snap, c0.CategoryId, proposals);
                var p = IncrementalApply.NewProduct(list.Select(x => x.Group).ToList(), c0, ai.ReviewThreshold);
                cat.Products.Add(p);
                p.Code = CatalogEditor.NextProductCode(snap, cat);
                foreach (var x in list) { x.Product = p; x.Confidence = c0.Confidence; }
            }
        }

        // ---------- 4. Áp vào danh mục (giữ mã cũ; mặt hàng mới thành thành phần của sản phẩm) ----------
        job.Report(85, "Ghi vào danh mục, cập nhật đối tác");
        var revived = new Dictionary<string, Product>();
        foreach (var r in results)
        {
            switch (r.Type)
            {
                case "alias" or "name" or "habit" or "ai-existing":
                    IncrementalApply.AddToProduct(r.Product!, r.Group, r.Classification);
                    break;
                case "dormant" when r.Dormant != null:
                    if (revived.TryGetValue(r.Dormant.Code, out var rp)) { IncrementalApply.AddToProduct(rp, r.Group, r.Classification); r.Product = rp; break; }
                    var (p, path) = IncrementalApply.Revive(r.Dormant, r.Group, r.Classification);
                    (CatalogEditor.FindByPath(snap, path) ?? CatalogEditor.EnsurePath(snap, path)).Products.Add(p);
                    snap.Dormant.Remove(r.Dormant);
                    revived[p.Code] = r.Product = p;
                    break;
            }
        }
        // Chờ duyệt: tự gộp theo thói quen, AI xếp vào sản phẩm có sẵn, AI tạo sản phẩm mới (mỗi sản phẩm mới 1 mục).
        var newDone = new HashSet<Product>();
        foreach (var r in results.Where(r => r.Product != null && r.Type is "habit" or "ai-existing" or "ai-new"))
        {
            if (r.Type == "ai-new" && !newDone.Add(r.Product!)) continue;
            snap.Reviews.Add(IncrementalApply.Review(snap, r, "incremental"));
        }

        // Đối tác của HĐ mới: cộng dồn; đối tác mới phân loại bằng luật (không gọi AI).
        var freshPartners = PartnerBuilder.Build(fresh);
        PartnerBuilder.AttachTopProducts(freshPartners, grouping.Refs, results.Where(r => r.Product != null).ToDictionary(r => r.Group.Id, r => r.Product!));
        var known = snap.Partners.Select(p => p.Key).ToHashSet();
        var newCompanies = freshPartners.Where(p => !known.Contains(p.Key) && !p.IsIndividualGroup).ToList();
        if (newCompanies.Count > 0)
            foreach (var pc in await heuristic.ClassifyPartnersAsync(new CompanyProfile { Mst = mst, Name = snap.CompanyName }, newCompanies, ctx))
                if (newCompanies.FirstOrDefault(p => p.Key == pc.Key) is { } np) (np.Segment, np.Industry, np.SegmentConfidence) = (pc.Segment, pc.Industry, pc.Confidence);
        int addedPartners = IncrementalApply.MergePartners(snap.Partners, freshPartners);

        // ---------- 5. Thống kê + lưu (1 phiên bản mới, hoàn tác được) ----------
        snap.ProcessedInvoices.AddRange(fresh.Select(h => h.Key));
        var st = snap.Stats;
        st.OutputInvoices += fresh.Count(h => h.Direction == Direction.Out);
        st.InputInvoices += fresh.Count(h => h.Direction == Direction.In);
        st.Lines += grouping.TotalLines;
        st.ExcludedLines += grouping.ExcludedLines;
        st.ItemGroups += groups.Count;
        st.Partners = snap.Partners.Count;
        var maxDate = fresh.Max(h => h.Date);
        if (st.To is null || maxDate > st.To) st.To = maxDate;
        st.AiCalls += ctx.Usage.Calls;
        st.PromptTokens += ctx.Usage.PromptTokens;
        st.CompletionTokens += ctx.Usage.CompletionTokens;
        st.DurationSeconds = Math.Round(sw.Elapsed.TotalSeconds, 1);
        CatalogEditor.Recount(snap);

        var run = new MappingRun
        {
            At = DateTime.Now, Source = "incremental", NewInvoices = fresh.Count, Items = groups.Count,
            Alias = C("alias"), Name = C("name"), Habit = C("habit"), Revived = C("dormant"),
            AiExisting = C("ai-existing"), AiNew = C("ai-new"), NotProduct = C("not-product"),
        };
        int productItems = Math.Max(1, run.Items - run.NotProduct);
        run.AutoRate = Math.Round((run.Alias + run.Name + run.Habit + run.Revived) * 100.0 / productItems, 1);
        snap.MappingRuns.Add(run);
        if (snap.MappingRuns.Count > 60) snap.MappingRuns.RemoveRange(0, snap.MappingRuns.Count - 60);
        snap.UpdatedAt = DateTime.Now;
        snap.UpdateKind = "incremental";
        IncrementalApply.TrimReviews(snap);
        await store.SaveAsync(snap, ct, "incremental");
        memory.ReindexInBackground(snap);

        job.Stats = snap.Stats;
        job.Warnings = warnings;
        int pending = snap.Reviews.Count(r => r.Status == "pending");
        job.Info($"Xong cập nhật: {fresh.Count} HĐ mới, {groups.Count} mặt hàng — tự xử lý {run.AutoRate:0.#}% không cần AI " +
                 $"({run.Alias + run.Name + run.Revived} mã cũ, {run.Habit} theo thói quen), AI xếp {run.AiExisting + run.AiNew} " +
                 $"({run.AiNew} sản phẩm mới); {pending} mục chờ duyệt; {addedPartners} đối tác mới; {ctx.Usage.Calls} lần gọi AI; {sw.Elapsed.TotalSeconds:0.0}s.");
        return true;
    }

    /// <summary>Nhóm cho sản phẩm mới: mã nhóm có sẵn → dùng; nhóm AI đề xuất → tạo (dưới nhóm cha nếu có); không rõ → "Chưa phân loại".</summary>
    static CategoryNode ResolveCategory(CatalogSnapshot s, string? categoryId, IEnumerable<NewCategoryProposal> proposals)
    {
        if (!string.IsNullOrWhiteSpace(categoryId) && CatalogEditor.FindCategory(s, categoryId) is { } c) return c;
        if (proposals.FirstOrDefault(p => p.Id.Equals(categoryId, StringComparison.OrdinalIgnoreCase)) is { } prop)
        {
            var parent = string.IsNullOrWhiteSpace(prop.ParentId) ? null : CatalogEditor.FindCategory(s, prop.ParentId!);
            return CatalogEditor.EnsurePath(s, (parent is null ? "" : CatalogEditor.PathOf(s, parent) + " > ") + prop.Name);
        }
        return CatalogEditor.EnsurePath(s, CatalogAssembler.FallbackName);
    }
}
