namespace Catalog.Core;

/// <summary>Cấu hình AI (section "Ai" trong appsettings). Key nên đặt qua biến môi trường Ai__ApiKey.</summary>
public sealed class AiOptions
{
    /// <summary>Heuristic = phân loại bằng luật (không cần key) · Llm = gọi endpoint chuẩn OpenAI.</summary>
    public string Mode { get; set; } = "Heuristic";
    /// <summary>Gốc API chuẩn OpenAI, VD https://api.openai.com/v1, https://dashscope-intl.aliyuncs.com/compatible-mode/v1, http://localhost:8000/v1.</summary>
    public string BaseUrl { get; set; } = "https://api.openai.com/v1";
    public string Model { get; set; } = "";
    public string ApiKey { get; set; } = "";
    /// <summary>Đọc key từ file (chỉ dùng khi ApiKey trống) — để key nằm ngoài appsettings. Đường dẫn tương đối tính từ thư mục project API.</summary>
    public string ApiKeyFile { get; set; } = "";
    public int MaxOutputTokens { get; set; } = 16000;
    /// <summary>"max_tokens" (đa số nhà cung cấp) hoặc "max_completion_tokens" (một số model OpenAI mới).</summary>
    public string MaxTokensField { get; set; } = "max_tokens";
    /// <summary>Để trống = không gửi (một số model không nhận temperature).</summary>
    public double? Temperature { get; set; }
    /// <summary>"auto" hoặc "required" (nếu nhà cung cấp hỗ trợ — ép model phải gọi tool).</summary>
    public string ToolChoice { get; set; } = "auto";
    public int TimeoutSeconds { get; set; } = 180;
    public int MaxParallel { get; set; } = 3;
    public int ClassifyBatchSize { get; set; } = 120;
    public int PartnerBatchSize { get; set; } = 150;
    public int DedupeClustersPerCall { get; set; } = 30;
    public int SkeletonTopItems { get; set; } = 80;
    public int MaxTurns { get; set; } = 6;
    /// <summary>Số lượt tối đa model được gọi tool đọc (VD get_item_samples); sau đó chỉ còn tool nộp kết quả → bắt buộc nộp.</summary>
    public int MaxReadTurns { get; set; } = 2;
    /// <summary>Đối tác hạng nào được gửi cho Agent 5 (mặc định A,B — hạng C phân loại bằng luật cho nhanh).</summary>
    public string PartnerRanksForAi { get; set; } = "A,B";
    public double ReviewThreshold { get; set; } = 0.7;
    /// <summary>JSON gộp thêm vào body request (tham số riêng của nhà cung cấp), VD {"enable_thinking": false}.</summary>
    public string ExtraBodyJson { get; set; } = "";
    /// <summary>Model embedding chuẩn OpenAI /v1/embeddings (VD bge-m3 qua TEI / Infinity / vLLM). Trống = không dùng — gộp trùng chỉ bằng trigram + thuộc tính + LLM.</summary>
    public string EmbeddingModel { get; set; } = "";
    /// <summary>Gốc API embedding; trống = dùng BaseUrl.</summary>
    public string EmbeddingBaseUrl { get; set; } = "";
    /// <summary>Key embedding; trống = dùng ApiKey.</summary>
    public string EmbeddingApiKey { get; set; } = "";
    /// <summary>Số văn bản mỗi lần gọi /v1/embeddings (Nexa khuyên ~32).</summary>
    public int EmbeddingBatchSize { get; set; } = 32;
    /// <summary>Ngưỡng cosine để đưa 2 mặt hàng vào cùng cụm nghi trùng (Agent 3 vẫn quyết định).</summary>
    public double EmbedThreshold { get; set; } = 0.86;
    /// <summary>Thư mục prompt/tool (tương đối với thư mục chạy).</summary>
    public string PromptsPath { get; set; } = "Prompts";
}
