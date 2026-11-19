using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Catalog.Core;

namespace Catalog.Agents;

public sealed class ChatResult
{
    public JsonObject Message { get; init; } = new();
    public string? FinishReason { get; init; }
    public int PromptTokens { get; init; }
    public int CompletionTokens { get; init; }
}

/// <summary>Lớp trừu tượng gọi LLM — đổi nhà cung cấp chỉ cần cài đặt lại interface này.</summary>
public interface ILlmClient
{
    Task<ChatResult> ChatAsync(JsonArray messages, JsonArray tools, CancellationToken ct);
}

public sealed class LlmException(string message) : Exception(message);

/// <summary>POST {BaseUrl}/chat/completions theo chuẩn OpenAI (OpenAI, Qwen/DashScope, DeepSeek, Kimi, vLLM, Ollama...).</summary>
public sealed class OpenAiChatClient(HttpClient http, AiOptions o) : ILlmClient
{
    public async Task<ChatResult> ChatAsync(JsonArray messages, JsonArray tools, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(o.Model)) throw new LlmException("Chưa cấu hình Ai:Model.");
        var body = new JsonObject
        {
            ["model"] = o.Model,
            ["messages"] = messages.DeepClone(),
            [string.IsNullOrWhiteSpace(o.MaxTokensField) ? "max_tokens" : o.MaxTokensField] = o.MaxOutputTokens,
        };
        if (tools.Count > 0)
        {
            body["tools"] = tools.DeepClone();
            body["tool_choice"] = string.IsNullOrWhiteSpace(o.ToolChoice) ? "auto" : o.ToolChoice;
        }
        if (o.Temperature.HasValue) body["temperature"] = o.Temperature.Value;
        if (!string.IsNullOrWhiteSpace(o.ExtraBodyJson) && JsonNode.Parse(o.ExtraBodyJson) is JsonObject extra)
            foreach (var kv in extra) body[kv.Key] = kv.Value?.DeepClone();

        var json = body.ToJsonString();
        var url = o.BaseUrl.TrimEnd('/') + "/chat/completions";
        for (int attempt = 1; ; attempt++)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
            if (!string.IsNullOrWhiteSpace(o.ApiKey)) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", o.ApiKey);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(o.TimeoutSeconds));
            HttpResponseMessage? resp = null;
            string text;
            try
            {
                resp = await http.SendAsync(req, cts.Token);
                text = await resp.Content.ReadAsStringAsync(cts.Token);
            }
            catch (Exception ex) when (attempt < 3 && !ct.IsCancellationRequested && ex is HttpRequestException or TaskCanceledException)
            {
                resp?.Dispose();
                await Task.Delay(TimeSpan.FromSeconds(2 * attempt), ct);
                continue;
            }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new LlmException($"LLM quá thời gian chờ {o.TimeoutSeconds}s.");
            }

            using (resp)
            {
                var code = (int)resp.StatusCode;
                if ((resp.StatusCode == HttpStatusCode.TooManyRequests || code >= 500) && attempt < 3)
                {
                    var wait = resp.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(3 * attempt);
                    await Task.Delay(wait > TimeSpan.FromSeconds(30) ? TimeSpan.FromSeconds(30) : wait, ct);
                    continue;
                }
                if (!resp.IsSuccessStatusCode)
                    throw new LlmException($"LLM HTTP {code}: {(text.Length > 500 ? text[..500] : text)}");

                var root = JsonNode.Parse(text) as JsonObject ?? throw new LlmException("LLM trả về không phải JSON.");
                var choice = (root["choices"] as JsonArray)?.FirstOrDefault() as JsonObject
                             ?? throw new LlmException("LLM không trả choices: " + (text.Length > 300 ? text[..300] : text));
                var usage = root["usage"] as JsonObject;
                return new ChatResult
                {
                    Message = choice["message"] as JsonObject ?? new JsonObject(),
                    FinishReason = choice["finish_reason"]?.GetValue<string>(),
                    PromptTokens = usage?["prompt_tokens"]?.GetValue<int>() ?? 0,
                    CompletionTokens = usage?["completion_tokens"]?.GetValue<int>() ?? 0,
                };
            }
        }
    }
}
