using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Catalog.Core;

namespace Catalog.Agents;

/// <summary>5 agent LLM. Mỗi agent nhận bảng TSV gọn (đã gom trùng bằng code), nộp kết quả qua tool submit_*.</summary>
public sealed class LlmCatalogAi(AgentRunner runner, PromptLibrary prompts, AiOptions o) : ICatalogAi
{
    public string Name => $"LLM ({o.Model})";

    static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
    };
    static readonly CultureInfo Vi = CultureInfo.GetCultureInfo("vi-VN");
    static int _callSeq;

    static string Money(decimal v) => v.ToString("#,0", Vi);
    static string C(string? s, int max = 160) => TextNormalizer.Cell(s, max);

    /// <summary>Mở đầu input của mọi agent: chèn quy tắc riêng của doanh nghiệp (Prompts/rules/{mst}.md) nếu có.</summary>
    static StringBuilder Start(AiContext ctx, IReadOnlyList<ItemGroup>? items = null, bool withPreferences = true)
    {
        var sb = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(ctx.CompanyRules))
        {
            sb.AppendLine("Quy tắc riêng của doanh nghiệp này (do quản trị viên đặt; ƯU TIÊN hơn quy tắc chung khi mâu thuẫn):");
            sb.AppendLine("<rules>");
            sb.AppendLine(ctx.CompanyRules);
            sb.AppendLine("</rules>");
            sb.AppendLine();
        }
        var prefs = !withPreferences ? null : items != null && ctx.PreferencesFor != null ? ctx.PreferencesFor(items) : ctx.Preferences;
        if (!string.IsNullOrWhiteSpace(prefs))
        {
            sb.AppendLine("Thói quen chỉnh sửa của kế toán doanh nghiệp này (học từ các lần sửa / duyệt trước, mới nhất ở trên).");
            sb.AppendLine("Làm SẴN giống vậy — kể cả với mặt hàng MỚI cùng loại; ưu tiên hơn quy tắc chung:");
            sb.AppendLine("<preferences>");
            sb.AppendLine(prefs);
            sb.AppendLine("</preferences>");
            sb.AppendLine();
        }
        return sb;
    }

    // ---------------- Agent 1 ----------------
    public async Task<CategorySkeleton> BuildSkeletonAsync(CompanyProfile company, IReadOnlyList<ItemGroup> top, AiContext ctx)
    {
        var sb = Start(ctx);
        sb.AppendLine("Hồ sơ doanh nghiệp:");
        sb.AppendLine($"- MST: {company.Mst}");
        sb.AppendLine($"- Tên: {C(company.Name)}");
        if (company.Address.Length > 0) sb.AppendLine($"- Địa chỉ: {C(company.Address)}");
        if (!string.IsNullOrWhiteSpace(company.Industry)) sb.AppendLine($"- Ngành nghề: {C(company.Industry, 400)}");
        sb.AppendLine();
        sb.AppendLine("Mặt hàng chính (id | tên | ĐVT | chiều | số HĐ | doanh số | giá TB):");
        sb.AppendLine("<data>");
        foreach (var g in top)
            sb.AppendLine($"{g.Id} | {C(g.DisplayName)} | {C(g.Unit, 20)} | {g.DirectionLabel} | {g.InvoiceCount} | {Money(g.TotalAmountVnd)} | {Money(g.AvgPrice)}");
        sb.AppendLine("</data>");

        var el = await runner.RunAsync(prompts.Spec("agent1_profiler", "submit_category_skeleton"), sb.ToString(), null, ctx);
        var sk = el.Deserialize<CategorySkeleton>(Json) ?? throw new AgentException("Agent 1 trả kết quả rỗng.");
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        sk.Categories = sk.Categories.Where(c => !string.IsNullOrWhiteSpace(c.Id) && !string.IsNullOrWhiteSpace(c.Name) && ids.Add(c.Id.Trim())).ToList();
        foreach (var c in sk.Categories)
        {
            c.Id = c.Id.Trim();
            c.ParentId = string.IsNullOrWhiteSpace(c.ParentId) || !ids.Contains(c.ParentId.Trim()) || c.ParentId.Trim() == c.Id ? null : c.ParentId.Trim();
        }
        if (sk.Categories.Count == 0) throw new AgentException("Agent 1 không trả nhóm danh mục nào.");
        return sk;
    }

    // ---------------- Agent 2 ----------------
    public async Task<ClassificationBatch> ClassifyAsync(CategorySkeleton skeleton, IReadOnlyList<ItemGroup> batch, AiContext ctx)
    {
        var result = new ClassificationBatch();
        await ClassifyInto(skeleton, batch, result, ctx, 0);
        var got = result.Items.Select(i => i.Id).ToHashSet();
        var missing = batch.Where(g => !got.Contains(g.Id)).ToList();
        if (missing.Count > 0 && missing.Count < batch.Count)
        {
            ctx.Log($"  [agent2] thiếu {missing.Count} mặt hàng, gọi lại cho phần thiếu.");
            await ClassifyInto(skeleton, missing, result, ctx, 1);
        }
        return result;
    }

    async Task ClassifyInto(CategorySkeleton sk, IReadOnlyList<ItemGroup> batch, ClassificationBatch result, AiContext ctx, int depth)
    {
        var byId = batch.ToDictionary(g => g.Id);
        var sb = Start(ctx, batch);
        sb.AppendLine("Khung danh mục (id | id cha | tên | mô tả):");
        foreach (var c in sk.Categories) sb.AppendLine($"{c.Id} | {c.ParentId} | {c.Name} | {C(c.Description, 120)}");
        sb.AppendLine();
        sb.AppendLine($"Mặt hàng ({batch.Count} dòng; id | tên | ĐVT | mã hàng | chiều | số HĐ | giá min–max | thuế suất % | biến thể tên khác):");
        sb.AppendLine("<data>");
        foreach (var g in batch)
        {
            var others = g.Variants.Select(v => TextNormalizer.CleanDisplay(v.Name)).Where(v => !v.Equals(g.DisplayName, StringComparison.OrdinalIgnoreCase))
                                   .Distinct(StringComparer.OrdinalIgnoreCase).Take(3);
            sb.AppendLine($"{g.Id} | {C(g.DisplayName)} | {C(g.Unit, 20)} | {C(string.Join(",", g.Codes.Take(3)), 40)} | {g.DirectionLabel} | {g.InvoiceCount} | " +
                          $"{Money(g.MinPrice)}–{Money(g.MaxPrice)} | {string.Join("/", g.VatRates.Select(TaxCategories.Label))} | {C(string.Join(" ; ", others), 240)}");
        }
        sb.AppendLine("</data>");

        string ReadTool(string name, JsonElement args)
        {
            if (name != "get_item_samples") return $"LỖI: tool '{name}' không tồn tại.";
            var ids = args.TryGetProperty("ids", out var a) && a.ValueKind == JsonValueKind.Array
                ? a.EnumerateArray().Select(x => x.GetString() ?? "").Take(20).ToList() : new();
            var data = ids.Where(byId.ContainsKey).Select(id => byId[id]).Select(g => new
            {
                id = g.Id, unit = g.Unit, codes = g.Codes,
                names = g.Variants.Select(v => new { v.Name, v.Count }),
                price_min = g.MinPrice, price_max = g.MaxPrice, price_avg = g.AvgPrice,
                invoices = g.InvoiceCount, partners = g.PartnerCount, promo_lines = g.PromoCount,
                first_date = g.FirstDate.ToString("yyyy-MM-dd"), last_date = g.LastDate.ToString("yyyy-MM-dd"),
            });
            return JsonSerializer.Serialize(data, new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        }

        JsonElement el;
        try
        {
            el = await runner.RunAsync(prompts.Spec("agent2_classifier", "get_item_samples", "submit_classifications"), sb.ToString(), ReadTool, ctx);
        }
        catch (AgentTruncatedException) when (batch.Count >= 10 && depth < 3)
        {
            ctx.Log($"  [agent2] output bị cắt với {batch.Count} mặt hàng → chia đôi batch.");
            var half = batch.Count / 2;
            await ClassifyInto(sk, batch.Take(half).ToList(), result, ctx, depth + 1);
            await ClassifyInto(sk, batch.Skip(half).ToList(), result, ctx, depth + 1);
            return;
        }
        catch (AgentException ex) when (batch.Count >= 20 && depth < 2)
        {
            // VD model không chịu nộp kết quả: batch nhỏ hơn dễ xử lý hơn — thử lại 2 nửa thay vì đẩy cả batch vào "Chưa phân loại".
            ctx.Log($"  [agent2] {ex.Message} → chia đôi batch {batch.Count} mặt hàng, thử lại.");
            var half = batch.Count / 2;
            await ClassifyInto(sk, batch.Take(half).ToList(), result, ctx, depth + 1);
            await ClassifyInto(sk, batch.Skip(half).ToList(), result, ctx, depth + 1);
            return;
        }

        var parsed = el.Deserialize<ClassificationBatch>(Json) ?? new ClassificationBatch();
        parsed.Items ??= new();
        parsed.NewCategories ??= new();
        // Id nhóm mới (N1, N2...) chỉ duy nhất trong 1 lần gọi → gắn tiền tố theo lần gọi.
        var call = Interlocked.Increment(ref _callSeq);
        var remap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var n in parsed.NewCategories.Where(n => !string.IsNullOrWhiteSpace(n.Id) && !string.IsNullOrWhiteSpace(n.Name)))
        {
            var newId = $"N{call}_{n.Id.Trim()}";
            remap[n.Id.Trim()] = newId;
            result.NewCategories.Add(new NewCategoryProposal { Id = newId, Name = n.Name.Trim(), ParentId = string.IsNullOrWhiteSpace(n.ParentId) ? null : n.ParentId.Trim(), Reason = n.Reason });
        }
        var seen = result.Items.Select(i => i.Id).ToHashSet();
        foreach (var it in parsed.Items.Where(i => byId.ContainsKey(i.Id) && seen.Add(i.Id)))
        {
            if (remap.TryGetValue(it.CategoryId ?? "", out var nid)) it.CategoryId = nid;
            it.ItemType = ItemTypes.Normalize(it.ItemType);
            it.Confidence = Math.Clamp(it.Confidence, 0, 1);
            result.Items.Add(it);
        }
    }

    // ---------------- Agent 3 ----------------
    public async Task<List<MergeDecision>> DedupeAsync(IReadOnlyList<DedupeCluster> clusters, AiContext ctx)
    {
        var all = new List<MergeDecision>();
        foreach (var chunk in clusters.Chunk(Math.Max(1, o.DedupeClustersPerCall)))
        {
            var sb = Start(ctx, chunk.SelectMany(k => k.Items.Select(i => i.Group)).ToList());
            sb.AppendLine("Các cụm nghi trùng (id | tên chuẩn | ĐVT | mã hàng | chiều | số HĐ | giá min–max | thuộc tính định giá | biến thể tên):");
            sb.AppendLine("<data>");
            foreach (var k in chunk)
            {
                sb.AppendLine($"[{k.Id}]");
                foreach (var it in k.Items)
                {
                    var g = it.Group;
                    sb.AppendLine($"{g.Id} | {C(it.Classification.CanonicalName)} | {C(g.Unit, 20)} | {C(string.Join(",", g.Codes.Take(3)), 40)} | {g.DirectionLabel} | " +
                                  $"{g.InvoiceCount} | {Money(g.MinPrice)}–{Money(g.MaxPrice)} | {C(PricingAttrs.Describe(g, it.Classification), 120)} | " +
                                  $"{C(string.Join(" ; ", g.Variants.Take(3).Select(v => v.Name)), 240)}");
                }
            }
            sb.AppendLine("</data>");
            var el = await runner.RunAsync(prompts.Spec("agent3_deduper", "submit_merge_decisions"), sb.ToString(), null, ctx);
            var parsed = el.TryGetProperty("merges", out var m) ? m.Deserialize<List<MergeDecision>>(Json) ?? new() : new();

            var clusterOf = chunk.SelectMany(k => k.Items.Select(i => (i.Group.Id, k.Id))).ToDictionary(x => x.Item1, x => x.Item2);
            var used = new HashSet<string>();
            foreach (var d in parsed)
            {
                if (!clusterOf.TryGetValue(d.KeepId ?? "", out var kid) || used.Contains(d.KeepId!)) continue;
                d.MergeIds = (d.MergeIds ?? new()).Where(id => id != d.KeepId && clusterOf.TryGetValue(id, out var k2) && k2 == kid && !used.Contains(id)).Distinct().ToList();
                if (d.MergeIds.Count == 0) continue;
                used.Add(d.KeepId!); used.UnionWith(d.MergeIds);
                all.Add(d);
            }
        }
        return all;
    }

    // ---------------- Agent 4 ----------------
    public async Task<List<TaxonomyChange>> ReviewAsync(CategorySkeleton skeleton, IReadOnlyList<CategoryStat> tree, AiContext ctx)
    {
        var sb = Start(ctx);
        sb.AppendLine($"Doanh nghiệp: {C(skeleton.BusinessSummary, 400)}");
        sb.AppendLine();
        sb.AppendLine("Cây hiện tại (id | id cha | tên | số sản phẩm | ví dụ sản phẩm):");
        sb.AppendLine("<data>");
        foreach (var c in tree)
            sb.AppendLine($"{c.Id} | {c.ParentId} | {C(c.Name, 80)} | {c.Products} | {C(string.Join(" ; ", c.Samples), 240)}");
        sb.AppendLine("</data>");
        var el = await runner.RunAsync(prompts.Spec("agent4_reviewer", "submit_taxonomy_changes"), sb.ToString(), null, ctx);
        return el.TryGetProperty("changes", out var ch) ? ch.Deserialize<List<TaxonomyChange>>(Json) ?? new() : new();
    }

    // ---------------- Agent 5 ----------------
    public async Task<List<PartnerClassification>> ClassifyPartnersAsync(CompanyProfile company, IReadOnlyList<Partner> partners, AiContext ctx)
    {
        var all = new List<PartnerClassification>();
        foreach (var chunk in partners.Chunk(Math.Max(1, o.PartnerBatchSize)))
        {
            var keys = chunk.Select(p => p.Key).ToHashSet();
            var sb = Start(ctx, withPreferences: false);
            sb.AppendLine($"Doanh nghiệp của mình: {C(company.Name)} (MST {company.Mst}).");
            sb.AppendLine();
            sb.AppendLine($"Đối tác ({chunk.Length} dòng; key | MST | tên trên hóa đơn | vai trò | số HĐ | giá trị giao dịch | sản phẩm giao dịch chính):");
            sb.AppendLine("<data>");
            foreach (var p in chunk)
            {
                var role = p.Role == PartnerRoles.Both ? "KH+NCC" : p.Role == PartnerRoles.Customer ? "KH" : "NCC";
                sb.AppendLine($"{p.Key} | {p.Mst} | {C(p.Name)} | {role} | {p.InvoiceCountOut + p.InvoiceCountIn} | {Money(p.AmountOutVnd + p.AmountInVnd)} | " +
                              $"{C(string.Join(" ; ", p.TopProducts.Take(3).Select(t => t.ProductName)), 200)}");
            }
            sb.AppendLine("</data>");
            var el = await runner.RunAsync(prompts.Spec("agent5_partner", "submit_partner_classifications"), sb.ToString(), null, ctx);
            var parsed = el.TryGetProperty("partners", out var ps) ? ps.Deserialize<List<PartnerClassification>>(Json) ?? new() : new();
            all.AddRange(parsed.Where(x => keys.Contains(x.Key)).Select(x =>
            {
                x.Segment = PartnerSegments.All.Contains(x.Segment) ? x.Segment : "khong_ro";
                x.Confidence = Math.Clamp(x.Confidence, 0, 1);
                return x;
            }));
        }
        return all;
    }
}
