using System.Globalization;
using System.Text;
using System.Text.Json;
using Catalog.Core;

namespace Catalog.Agents;

/// <summary>Agent 6 — gắn nhãn mục đích mua vào / nhóm ngành bán ra cho sản phẩm (Master Data). Không tính thuế.</summary>
public sealed class LlmTaxLabeler(AgentRunner runner, PromptLibrary prompts, AiOptions o) : ITaxLabeler
{
    public string Name => $"LLM ({o.Model})";
    const int BatchSize = 80;
    static readonly CultureInfo Vi = CultureInfo.GetCultureInfo("vi-VN");
    static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true, NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowReadingFromString };
    static string C(string? s, int max = 120) => TextNormalizer.Cell(s, max);

    sealed class Row { public string Key { get; set; } = ""; public string Value { get; set; } = ""; public double Confidence { get; set; } public string Reason { get; set; } = ""; }

    public async Task<List<TaxLabelSuggestion>> SuggestAsync(string businessSummary, bool hasNonTaxableRevenue, IReadOnlyList<TaxLabelItem> items, AiContext ctx)
    {
        var all = new List<TaxLabelSuggestion>();
        foreach (var chunk in items.Chunk(BatchSize))
        {
            // Mã nội bộ ngắn (k1, k2…) thay khóa thật để model chép lại không sai.
            var ids = chunk.Select((it, i) => ($"k{i + 1}", it)).ToDictionary(x => x.Item1, x => x.it);
            var sb = new StringBuilder();
            sb.AppendLine($"Doanh nghiệp: {C(businessSummary, 400)}");
            sb.AppendLine($"Có doanh thu không chịu thuế GTGT (KCT): {(hasNonTaxableRevenue ? "CÓ" : "KHÔNG")}.");
            sb.AppendLine();
            sb.AppendLine($"Sản phẩm ({chunk.Length} dòng; key | loại nhãn | tên | ĐVT | nhóm danh mục | loại hàng | số HĐ | giá trị | đối tác chính | tên khác trên HĐ):");
            sb.AppendLine("<data>");
            foreach (var (id, it) in ids)
                sb.AppendLine($"{id} | {it.Kind} | {C(it.Name)} | {C(it.Unit, 20)} | {C(it.CategoryPath, 80)} | {it.ItemType} | {it.Invoices} | " +
                              $"{it.AmountVnd.ToString("#,0", Vi)} | {C(string.Join(" ; ", it.Partners), 120)} | {C(string.Join(" ; ", it.Samples.Where(s => s != it.Name)), 160)}");
            sb.AppendLine("</data>");
            var el = await runner.RunAsync(prompts.Spec("agent6_tax_labeler", "submit_tax_labels"), sb.ToString(), null, ctx);
            var rows = el.TryGetProperty("labels", out var arr) ? arr.Deserialize<List<Row>>(Json) ?? new() : new();
            foreach (var r in rows)
            {
                if (!ids.TryGetValue(r.Key.Trim(), out var it) || !TaxLabels.Valid(it.Kind, r.Value)) continue;
                if (all.Any(x => x.Key == it.Key && x.Kind == it.Kind)) continue;
                all.Add(new TaxLabelSuggestion { Key = it.Key, Kind = it.Kind, Value = r.Value, Confidence = Math.Clamp(r.Confidence, 0, 1), Reason = C(r.Reason, 160) });
            }
        }
        return all;
    }
}
