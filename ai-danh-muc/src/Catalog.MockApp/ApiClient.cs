using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Catalog.Core;

namespace Catalog.MockApp;

public sealed class ApiException(string message) : Exception(message);

public sealed class JobLogView
{
    public DateTime At { get; set; }
    public string Message { get; set; } = "";
}

public sealed class JobView
{
    public Guid Id { get; set; }
    public string State { get; set; } = "";
    public int Progress { get; set; }
    public string Step { get; set; } = "";
    public string? Error { get; set; }
    public string? AiEngine { get; set; }
    public CatalogStats? Stats { get; set; }
    public List<string> Warnings { get; set; } = new();
    public List<JobLogView> Log { get; set; } = new();
    public bool Done => State is "Succeeded" or "Failed";
}

/// <summary>Gọi Catalog API giống hệt cách web quanly.wininvoice.vn sẽ gọi sau này.</summary>
public sealed class ApiClient(AppSettings s)
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(150) };
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    HttpRequestMessage Req(HttpMethod m, string path, object? body = null)
    {
        var r = new HttpRequestMessage(m, s.ApiBaseUrl.TrimEnd('/') + path);
        if (!string.IsNullOrWhiteSpace(s.ApiKey)) r.Headers.Add("X-Api-Key", s.ApiKey);
        if (body != null) r.Content = JsonContent.Create(body, options: Json);
        return r;
    }

    async Task<string> Send(HttpRequestMessage req, bool allow404 = false)
    {
        HttpResponseMessage resp;
        try { resp = await Http.SendAsync(req); }
        catch (HttpRequestException ex) { throw new ApiException($"Không kết nối được Catalog API ({s.ApiBaseUrl}): {ex.Message}"); }
        catch (TaskCanceledException) { throw new ApiException("Catalog API không phản hồi (quá 150 giây)."); }
        using (resp)
        {
            var text = await resp.Content.ReadAsStringAsync();
            if (resp.IsSuccessStatusCode || (allow404 && resp.StatusCode == HttpStatusCode.NotFound)) return resp.StatusCode == HttpStatusCode.NotFound ? "" : text;
            string msg = text;
            try
            {
                using var d = JsonDocument.Parse(text);
                if (d.RootElement.TryGetProperty("error", out var e)) msg = e.GetString() ?? text;
                else if (d.RootElement.TryGetProperty("title", out var t)) msg = t.GetString() ?? text;
            }
            catch (JsonException) { }
            throw new ApiException($"HTTP {(int)resp.StatusCode}: {(msg.Length > 400 ? msg[..400] : msg)}");
        }
    }

    public Task<string> HealthAsync() => Send(Req(HttpMethod.Get, "/health"));

    /// <param name="mode">full = tạo danh mục · incremental = cập nhật hóa đơn mới vào danh mục sẵn có.</param>
    /// <param name="storedFrom">Có giá trị → dùng hóa đơn đã lưu trong [storedFrom, storedTo] (không gọi nguồn);
    /// không có → theo cài đặt "Nguồn hóa đơn" (lấy mẫu / kỳ đã lấy đủ).</param>
    public async Task<Guid> CreateJobAsync(string mode = "full", DateOnly? storedFrom = null, DateOnly? storedTo = null)
    {
        bool stored = storedFrom != null || s.CatalogSource == "stored";
        var body = new
        {
            source = stored ? "stored" : "fetch",
            from = stored ? storedFrom ?? s.CatalogFrom : null,
            to = stored ? storedTo ?? s.CatalogTo : null,
            mst = s.Mst,
            companyName = string.IsNullOrWhiteSpace(s.CompanyName) ? null : s.CompanyName,
            winInvoice = string.IsNullOrWhiteSpace(s.ClientId) ? null : new
            {
                clientId = s.ClientId,
                clientSecret = s.ClientSecret,
                baseUrl = string.IsNullOrWhiteSpace(s.WinInvoiceBaseUrl) ? null : s.WinInvoiceBaseUrl,
            },
            tct = string.IsNullOrWhiteSpace(s.TctPassword) ? null : new { username = s.TctUser, password = s.TctPassword },
            includeInput = s.IncludeInput,
            outputLimit = s.OutputLimit,
            inputLimit = s.InputLimit,
            aiMode = string.IsNullOrWhiteSpace(s.AiMode) ? null : s.AiMode,
            mode,
        };
        var text = await Send(Req(HttpMethod.Post, "/api/catalog/jobs", body));
        using var d = JsonDocument.Parse(text);
        return d.RootElement.GetProperty("jobId").GetGuid();
    }

    public async Task<JobView> GetJobAsync(Guid id) =>
        JsonSerializer.Deserialize<JobView>(await Send(Req(HttpMethod.Get, $"/api/catalog/jobs/{id}")), Json)!;

    public async Task<CatalogSnapshot?> GetCatalogAsync(string mst)
    {
        var text = await Send(Req(HttpMethod.Get, $"/api/catalog/{Uri.EscapeDataString(mst)}"), allow404: true);
        return text.Length == 0 ? null : JsonSerializer.Deserialize<CatalogSnapshot>(text, Json);
    }

    public async Task<Partner> RefreshPartnerAsync(string mst, string key) =>
        JsonSerializer.Deserialize<Partner>(await Send(Req(HttpMethod.Post,
            $"/api/catalog/{Uri.EscapeDataString(mst)}/partners/{Uri.EscapeDataString(key)}/refresh")), Json)!;

    /// <summary>Chỉnh sửa thủ công: op = merge-products | split-product | move-products | rename-product | merge-categories | rename-category.</summary>
    public async Task<EditResult> EditAsync(string mst, string op, object body)
    {
        var req = Req(HttpMethod.Post, $"/api/catalog/{Uri.EscapeDataString(mst)}/edits/{op}", body);
        req.Headers.Add("X-User", Environment.UserName);
        return JsonSerializer.Deserialize<EditResult>(await Send(req), Json)!;
    }

    public async Task<EditResult> UndoAsync(string mst) =>
        JsonSerializer.Deserialize<EditResult>(await Send(Req(HttpMethod.Post, $"/api/catalog/{Uri.EscapeDataString(mst)}/edits/undo")), Json)!;

    /// <summary>Thay đổi hệ thống tự áp (theo thói quen / AI) — status: pending | accepted | rejected | all.</summary>
    public async Task<ReviewsView> GetReviewsAsync(string mst, string status = "pending") =>
        JsonSerializer.Deserialize<ReviewsView>(await Send(Req(HttpMethod.Get, $"/api/catalog/{Uri.EscapeDataString(mst)}/reviews?status={status}")), Json)!;

    /// <summary>Đồng ý / không đồng ý (không đồng ý = tách mặt hàng ra, lần sau không gộp như vậy).</summary>
    public async Task<EditResult> DecideReviewsAsync(string mst, IEnumerable<string> ids, bool accept)
    {
        var req = Req(HttpMethod.Post, $"/api/catalog/{Uri.EscapeDataString(mst)}/reviews/decide", new { ids = ids.ToList(), accept });
        req.Headers.Add("X-User", Environment.UserName);
        return JsonSerializer.Deserialize<EditResult>(await Send(req), Json)!;
    }

    /// <summary>Thói quen AI đã học từ chỉnh sửa (sẽ chèn vào prompt lần tạo sau).</summary>
    public async Task<string> PreferencesAsync(string mst)
    {
        using var d = JsonDocument.Parse(await Send(Req(HttpMethod.Get, $"/api/catalog/{Uri.EscapeDataString(mst)}/preferences")));
        return d.RootElement.TryGetProperty("text", out var t) ? t.GetString() ?? "" : "";
    }

    // ---------------------------------------------------------------- Master Data (docs/05_master-data.md)
    static readonly HttpClient LongHttp = new() { Timeout = TimeSpan.FromMinutes(15) };
    string Md(string mst) => $"/api/masterdata/{Uri.EscapeDataString(mst)}";

    /// <summary>Nhãn nghiệp vụ (status: pending | accepted | null = tất cả; kind: purpose | industry | null).</summary>
    public async Task<List<MdLabel>> GetMdLabelsAsync(string mst, string? status, string? kind)
    {
        var q = string.Join("&", new[] { status is null ? null : "status=" + status, kind is null ? null : "kind=" + kind }.Where(x => x != null));
        return JsonSerializer.Deserialize<List<MdLabel>>(await Send(Req(HttpMethod.Get, $"{Md(mst)}/labels{(q.Length > 0 ? "?" + q : "")}")), Json) ?? new();
    }

    /// <summary>Duyệt nhãn: value = null → đồng ý; có value → sửa nhãn.</summary>
    public async Task<int> DecideMdLabelsAsync(string mst, IEnumerable<string> ids, string? value)
    {
        var req = Req(HttpMethod.Post, $"{Md(mst)}/labels/decide", new { ids = ids.ToList(), value });
        req.Headers.Add("X-User", Environment.UserName);
        using var d = JsonDocument.Parse(await Send(req));
        return d.RootElement.TryGetProperty("updated", out var u) ? u.GetInt32() : 0;
    }

    /// <summary>AI gợi ý nhãn cho sản phẩm chưa có nhãn (có thể mất vài phút với MST nhiều sản phẩm).</summary>
    public async Task<MdSuggestView> SuggestMdLabelsAsync(string mst)
    {
        var mode = string.IsNullOrWhiteSpace(s.AiMode) ? "" : "?aiMode=" + s.AiMode;
        var req = Req(HttpMethod.Post, $"{Md(mst)}/labels/suggest{mode}", new { });
        HttpResponseMessage resp;
        try { resp = await LongHttp.SendAsync(req); }
        catch (HttpRequestException ex) { throw new ApiException($"Không kết nối được Catalog API ({s.ApiBaseUrl}): {ex.Message}"); }
        catch (TaskCanceledException) { throw new ApiException("Gợi ý nhãn quá 15 phút."); }
        using (resp)
        {
            var text = await resp.Content.ReadAsStringAsync();
            if (!resp.IsSuccessStatusCode) throw new ApiException($"HTTP {(int)resp.StatusCode}: {(text.Length > 400 ? text[..400] : text)}");
            return JsonSerializer.Deserialize<MdSuggestView>(text, Json)!;
        }
    }

    public async Task<List<MdPeriod>> GetMdPeriodsAsync(string mst, string kind = "thang") =>
        JsonSerializer.Deserialize<List<MdPeriod>>(await Send(Req(HttpMethod.Get, $"{Md(mst)}/periods?kind={kind}")), Json) ?? new();

    public async Task<MdReport?> GetMdReportAsync(string mst)
    {
        var text = await Send(Req(HttpMethod.Get, Md(mst)), allow404: true);
        return text.Length == 0 ? null : JsonSerializer.Deserialize<MdReport>(text, Json);
    }

    public async Task<MdBuildView> BuildMdAsync(string mst) =>
        JsonSerializer.Deserialize<MdBuildView>(await Send(Req(HttpMethod.Post, $"{Md(mst)}/build")), Json)!;

    /// <summary>Job nền: lấy ĐỦ hóa đơn trong [from, to] (đầu ra + đầu vào kèm chi tiết mọi HĐ) rồi dựng lại Master Data.</summary>
    public async Task<Guid> CreateMasterDataFetchAsync(DateOnly from, DateOnly to)
    {
        var body = new
        {
            from, to,
            winInvoice = string.IsNullOrWhiteSpace(s.ClientId) ? null : new
            {
                clientId = s.ClientId,
                clientSecret = s.ClientSecret,
                baseUrl = string.IsNullOrWhiteSpace(s.WinInvoiceBaseUrl) ? null : s.WinInvoiceBaseUrl,
            },
            tct = string.IsNullOrWhiteSpace(s.TctPassword) ? null : new { username = s.TctUser, password = s.TctPassword },
            includeInput = s.IncludeInput,
        };
        using var d = JsonDocument.Parse(await Send(Req(HttpMethod.Post, $"{Md(s.Mst)}/fetch", body)));
        return d.RootElement.GetProperty("jobId").GetGuid();
    }
}

public sealed class MdSuggestView
{
    public int Items { get; set; }
    public int Suggested { get; set; }
    public int Inserted { get; set; }
    public Dictionary<string, int> ByValue { get; set; } = new();
    public string Engine { get; set; } = "";
    public int AiCalls { get; set; }
    public long Tokens { get; set; }
}

public sealed class MdBuildView
{
    public MdReport? Report { get; set; }
    public List<MdPeriod> Months { get; set; } = new();
}

public sealed class ReviewsView
{
    public int Pending { get; set; }
    public List<ReviewItem> Items { get; set; } = new();
    public List<MappingRun> Runs { get; set; } = new();
    public DateTime? UpdatedAt { get; set; }
    public string? UpdateKind { get; set; }
}

public sealed class EditResult
{
    public EditEntry? Edit { get; set; }
    public string? Undone { get; set; }
    public CatalogSnapshot? Catalog { get; set; }
}
