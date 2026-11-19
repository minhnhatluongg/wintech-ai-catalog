using System.Text.Json;

namespace Catalog.Connectors;

/// <summary>
/// Tra cứu thông tin doanh nghiệp — service tracuu_mst_v26 (taxinfo-new.wintvan.vn).
/// Xác thực: header X-Api-Key + X-Api-Secret (key cấp ở trang quản trị tracuu_mst_v26; nên cấp key riêng cho AI Catalog).
/// </summary>
public sealed class TaxInfoOptions
{
    public string BaseUrl { get; set; } = "https://taxinfo-new.wintvan.vn";
    public string ApiKey { get; set; } = "";
    public string ApiKeyFile { get; set; } = "";
    public string ApiSecret { get; set; } = "";
    public string ApiSecretFile { get; set; } = "";
    /// <summary>Mỗi MST xấu nhất ~30s (GIP) + 30s (HĐĐT) phía server.</summary>
    public int TimeoutSeconds { get; set; } = 90;

    public void LoadKeyFiles(string baseDir)
    {
        static string Read(string file, string baseDir) =>
            File.Exists(file = Path.IsPathRooted(file) ? file : Path.GetFullPath(Path.Combine(baseDir, file))) ? File.ReadAllText(file).Trim() : "";
        if (string.IsNullOrWhiteSpace(ApiKey) && !string.IsNullOrWhiteSpace(ApiKeyFile)) ApiKey = Read(ApiKeyFile, baseDir);
        if (string.IsNullOrWhiteSpace(ApiSecret) && !string.IsNullOrWhiteSpace(ApiSecretFile)) ApiSecret = Read(ApiSecretFile, baseDir);
    }
}

public sealed class MstInfo
{
    public bool Success { get; set; }
    public string Mst { get; set; } = "";
    public string Name { get; set; } = "";
    public string Address { get; set; } = "";
    /// <summary>Mã trạng thái NNT (00 = đang hoạt động...).</summary>
    public string StatusCode { get; set; } = "";
    public string StatusText { get; set; } = "";
    /// <summary>none | warning | high | unknown (suy từ mã trạng thái).</summary>
    public string Risk { get; set; } = "";
    public string TaxOffice { get; set; } = "";
    public string Message { get; set; } = "";
}

public sealed class TaxInfoException(string message) : Exception(message);

public sealed class TaxInfoClient(HttpClient http, TaxInfoOptions o)
{
    public bool IsConfigured => !string.IsNullOrWhiteSpace(o.ApiKey) && !string.IsNullOrWhiteSpace(o.ApiSecret);

    /// <summary>GET /api/Tracuu/tracuumst?mst= — tên, địa chỉ, trạng thái, CQT quản lý, mức rủi ro. Trừ 1 lượt / request.</summary>
    public async Task<MstInfo> LookupAsync(string mst, CancellationToken ct)
    {
        if (!IsConfigured) throw new TaxInfoException("Chưa cấu hình TaxInfo:ApiKey / TaxInfo:ApiSecret (tracuu_mst_v26) nên chưa tra cứu MST được.");
        using var req = new HttpRequestMessage(HttpMethod.Get, $"{o.BaseUrl.TrimEnd('/')}/api/Tracuu/tracuumst?mst={Uri.EscapeDataString(mst)}");
        req.Headers.Add("X-Api-Key", o.ApiKey);
        req.Headers.Add("X-Api-Secret", o.ApiSecret);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(o.TimeoutSeconds));
        using var resp = await http.SendAsync(req, cts.Token);
        var body = await resp.Content.ReadAsStringAsync(cts.Token);
        if ((int)resp.StatusCode is 401 or 403) throw new TaxInfoException("Tra cứu MST: API key / secret không hợp lệ hoặc hết lượt.");
        if (!resp.IsSuccessStatusCode) throw new TaxInfoException($"Tra cứu MST HTTP {(int)resp.StatusCode}: {(body.Length > 300 ? body[..300] : body)}");

        using var doc = JsonDocument.Parse(body);
        var d = doc.RootElement;
        var tax = d.Str("cqt_ql") is { Length: > 0 } q ? q : d.Str("tencqt");
        return new MstInfo
        {
            Success = d.Flag("success"),
            Mst = d.Str("mst") is { Length: > 0 } m ? m : mst,
            Name = d.Str("name"),
            Address = d.Str("address") is { Length: > 0 } a ? a : d.Str("address_bk"),
            StatusCode = d.Str("status"),
            StatusText = d.Str("status_text") is { Length: > 0 } st ? st : d.Str("status"),
            Risk = d.Str("risk"),
            TaxOffice = tax,
            Message = d.Str("message"),
        };
    }
}
