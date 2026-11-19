using System.Text.Json;
using System.Text.Json.Nodes;
using Catalog.Core;

namespace Catalog.Agents;

public class AgentException(string message) : Exception(message);
public sealed class AgentTruncatedException(string message) : AgentException(message);

public sealed class AgentSpec
{
    public string Name { get; init; } = "";
    public string SystemPrompt { get; init; } = "";
    public JsonArray Tools { get; init; } = new();
    public string SubmitTool { get; init; } = "";
}

/// <summary>Đọc prompt (.md) và tool (.json) từ thư mục Prompts mỗi lần dùng — sửa file là có hiệu lực, không cần build lại.</summary>
public sealed class PromptLibrary(AiOptions o)
{
    string Root => Path.IsPathRooted(o.PromptsPath) ? o.PromptsPath : Path.Combine(AppContext.BaseDirectory, o.PromptsPath);

    public string Prompt(string name) => File.ReadAllText(Path.Combine(Root, name + ".md"));

    /// <summary>Quy tắc riêng của 1 doanh nghiệp: Prompts/rules/{mst}.md (không có thì null).</summary>
    public string? CompanyRules(string mst)
    {
        var safe = new string(mst.Where(c => char.IsDigit(c) || c == '-').ToArray());
        var file = Path.Combine(Root, "rules", safe + ".md");
        return safe.Length >= 10 && File.Exists(file) ? File.ReadAllText(file).Trim() : null;
    }

    public JsonNode Tool(string name) =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(Root, "tools", name + ".json"))) ?? throw new AgentException($"Tool {name} rỗng.");

    public AgentSpec Spec(string agent, params string[] tools)
    {
        var arr = new JsonArray();
        foreach (var t in tools) arr.Add(Tool(t));
        return new AgentSpec
        {
            Name = agent,
            SystemPrompt = Prompt(agent) + "\n\n" + Prompt("_common"),
            Tools = arr,
            SubmitTool = tools.First(t => t.StartsWith("submit_")),
        };
    }
}

/// <summary>
/// Vòng lặp tool cho 1 agent: model có thể gọi tool đọc (get_item_samples) rồi phải nộp kết quả qua tool submit_*.
/// Trả về tham số của lần gọi submit hợp lệ. Hết lượt / bị cắt output → ném lỗi để pipeline chia nhỏ hoặc dùng phương án dự phòng.
/// </summary>
public sealed class AgentRunner(ILlmClient llm, AiOptions o)
{
    public async Task<JsonElement> RunAsync(AgentSpec spec, string userContent,
                                            Func<string, JsonElement, string>? readTool, AiContext ctx)
    {
        var messages = new JsonArray
        {
            new JsonObject { ["role"] = "system", ["content"] = spec.SystemPrompt },
            new JsonObject { ["role"] = "user", ["content"] = userContent },
        };
        int nudges = 0, readTurns = 0;
        int maxTurns = Math.Max(2, o.MaxTurns);
        // Chỉ còn tool nộp kết quả: dùng khi model đã đọc đủ / sắp hết lượt (với tool_choice "required" → bắt buộc nộp).
        var submitOnly = new JsonArray(spec.Tools.Where(t => t?["function"]?["name"]?.GetValue<string>() == spec.SubmitTool).Select(t => t!.DeepClone()).ToArray());
        bool forced = false;
        for (int turn = 1; turn <= maxTurns; turn++)
        {
            bool force = submitOnly.Count > 0 && submitOnly.Count < spec.Tools.Count && (readTurns >= Math.Max(0, o.MaxReadTurns) || turn >= maxTurns - 1);
            if (force && !forced)
            {
                forced = true;
                messages.Add(new JsonObject { ["role"] = "user", ["content"] =
                    $"Đã đủ dữ liệu. Gọi `{spec.SubmitTool}` NGAY, nộp kết quả cho TẤT CẢ id trong bảng (mặt hàng chưa chắc: chọn nhóm gần nhất, hạ confidence)." });
            }
            var r = await llm.ChatAsync(messages, force ? submitOnly : spec.Tools, ctx.Ct);
            ctx.Usage.Add(r.PromptTokens, r.CompletionTokens);
            ctx.Log($"  [{spec.Name}] lượt {turn}: {r.PromptTokens:N0} token vào, {r.CompletionTokens:N0} token ra ({r.FinishReason})" +
                    (force ? " — chỉ cho nộp kết quả" : ""));
            if (r.FinishReason == "length")
                throw new AgentTruncatedException($"{spec.Name}: output bị cắt do vượt Ai:MaxOutputTokens.");

            var calls = r.Message["tool_calls"] as JsonArray;
            // Chỉ gửi lại role/content/tool_calls (một số nhà cung cấp từ chối field lạ như reasoning_content).
            var assistant = new JsonObject { ["role"] = "assistant", ["content"] = r.Message["content"]?.DeepClone() ?? "" };
            if (calls is { Count: > 0 }) assistant["tool_calls"] = calls.DeepClone();
            messages.Add(assistant);

            if (calls is null || calls.Count == 0)
            {
                if (++nudges > 2) throw new AgentException($"{spec.Name}: model không gọi tool {spec.SubmitTool}.");
                messages.Add(new JsonObject { ["role"] = "user", ["content"] = $"Hãy nộp kết quả bằng cách gọi tool `{spec.SubmitTool}`." });
                continue;
            }

            JsonElement? submitted = null;
            foreach (var c in calls.OfType<JsonObject>())
            {
                var id = c["id"]?.GetValue<string>() ?? "";
                var fn = c["function"] as JsonObject;
                var name = fn?["name"]?.GetValue<string>() ?? "";
                var argNode = fn?["arguments"];
                // Chuẩn OpenAI: arguments là chuỗi JSON; vài server tự host trả thẳng object → chấp nhận cả hai.
                var argText = argNode is JsonValue v && v.TryGetValue<string>(out var s) ? s : argNode?.ToJsonString() ?? "{}";
                string result;
                try
                {
                    using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(argText) ? "{}" : argText);
                    if (name == spec.SubmitTool)
                    {
                        submitted = doc.RootElement.Clone();
                        result = "Đã nhận.";
                    }
                    else if (readTool != null)
                        result = readTool(name, doc.RootElement);
                    else
                        result = $"LỖI: tool '{name}' không tồn tại.";
                }
                catch (JsonException ex)
                {
                    result = $"LỖI: tham số không phải JSON hợp lệ ({ex.Message}). Gọi lại tool với JSON hợp lệ.";
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    result = $"LỖI: {ex.Message}";
                }
                messages.Add(new JsonObject { ["role"] = "tool", ["tool_call_id"] = id, ["content"] = result });
            }
            if (submitted.HasValue) return submitted.Value;
            readTurns++;
        }
        throw new AgentException($"{spec.Name}: hết {o.MaxTurns} lượt mà chưa nộp kết quả.");
    }
}
