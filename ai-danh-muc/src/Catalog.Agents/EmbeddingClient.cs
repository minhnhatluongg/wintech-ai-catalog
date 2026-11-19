using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Catalog.Core;

namespace Catalog.Agents;

/// <summary>
/// POST {EmbeddingBaseUrl}/embeddings chuẩn OpenAI — dùng cho model embedding (VD BGE-M3) để tìm mặt hàng nghi trùng
/// theo nghĩa (bán ra ↔ mua vào gọi tên khác nhau). Tùy chọn: chưa cấu hình Ai:EmbeddingModel thì không gọi.
/// </summary>
public sealed class EmbeddingClient(HttpClient http, AiOptions o) : ITextEmbedder
{
    public bool IsConfigured => !string.IsNullOrWhiteSpace(o.EmbeddingModel);
    public string Model => o.EmbeddingModel;

    public async Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken ct)
    {
        var baseUrl = string.IsNullOrWhiteSpace(o.EmbeddingBaseUrl) ? o.BaseUrl : o.EmbeddingBaseUrl;
        var key = string.IsNullOrWhiteSpace(o.EmbeddingApiKey) ? o.ApiKey : o.EmbeddingApiKey;
        var result = new List<float[]>(texts.Count);
        foreach (var chunk in texts.Chunk(Math.Clamp(o.EmbeddingBatchSize, 1, 256)))
        {
            var body = new JsonObject { ["model"] = o.EmbeddingModel, ["input"] = new JsonArray(chunk.Select(t => (JsonNode)t).ToArray()) };
            using var req = new HttpRequestMessage(HttpMethod.Post, baseUrl.TrimEnd('/') + "/embeddings")
            { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
            if (!string.IsNullOrWhiteSpace(key)) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(Math.Max(30, o.TimeoutSeconds)));
            using var resp = await http.SendAsync(req, cts.Token);
            var text = await resp.Content.ReadAsStringAsync(cts.Token);
            if (!resp.IsSuccessStatusCode) throw new LlmException($"Embedding HTTP {(int)resp.StatusCode}: {(text.Length > 300 ? text[..300] : text)}");
            var data = (JsonNode.Parse(text)?["data"] as JsonArray) ?? throw new LlmException("Embedding không trả 'data'.");
            var ordered = data.OfType<JsonObject>().OrderBy(d => d["index"]?.GetValue<int>() ?? 0)
                              .Select(d => (d["embedding"] as JsonArray ?? new JsonArray()).Select(x => x!.GetValue<float>()).ToArray()).ToList();
            if (ordered.Count != chunk.Length) throw new LlmException($"Embedding trả {ordered.Count}/{chunk.Length} vector.");
            result.AddRange(ordered);
        }
        return result;
    }
}
