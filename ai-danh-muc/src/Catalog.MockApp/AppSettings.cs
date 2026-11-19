using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Catalog.MockApp;

/// <summary>Cài đặt app mock. Client Secret và mật khẩu thuế KHÔNG ghi xuống đĩa (chỉ giữ trong bộ nhớ).</summary>
public sealed class AppSettings
{
    public string ApiBaseUrl { get; set; } = "http://localhost:5080";
    public string ApiKey { get; set; } = "";
    public string Mst { get; set; } = "";
    public string CompanyName { get; set; } = "";
    public string WinInvoiceBaseUrl { get; set; } = "";
    public string ClientId { get; set; } = "";
    public string TctUser { get; set; } = "";
    public int OutputLimit { get; set; } = 500;
    public int InputLimit { get; set; } = 200;
    public bool IncludeInput { get; set; } = true;
    /// <summary>Phiên bản cấu hình đã lưu — dùng để nâng mặc định cũ (v1: 300 HĐ đầu ra) lên mặc định mới.</summary>
    public int SettingsVersion { get; set; } = 2;
    /// <summary>"" = theo cấu hình API · Heuristic · Llm</summary>
    public string AiMode { get; set; } = "";
    /// <summary>Nguồn hóa đơn khi tạo / cập nhật danh mục: sample = lấy mẫu N HĐ gần nhất từ WinInvoice / HĐĐV ·
    /// stored = dùng hóa đơn đã lấy đủ (đã lưu) trong [CatalogFrom, CatalogTo], không gọi nguồn.</summary>
    public string CatalogSource { get; set; } = "sample";
    public DateOnly? CatalogFrom { get; set; }
    public DateOnly? CatalogTo { get; set; }

    [JsonIgnore] public string ClientSecret { get; set; } = "";
    [JsonIgnore] public string TctPassword { get; set; } = "";

    /// <summary>MST trống thì lấy theo ClientID WinInvoice hoặc tài khoản thuế (thường chính là MST). Trả true nếu vừa điền.</summary>
    public bool EnsureMst()
    {
        if (!string.IsNullOrWhiteSpace(Mst)) return false;
        var c = new[] { ClientId, TctUser }.FirstOrDefault(v => Regex.IsMatch(v ?? "", @"^\d{10}(-\d{3})?$"));
        if (c is null) return false;
        Mst = c;
        return true;
    }

    /// <summary>Biến môi trường CATALOG_MOCK_SETTINGS = đường dẫn file cấu hình khác (để test không đụng cấu hình thật).</summary>
    static string FilePath => Environment.GetEnvironmentVariable("CATALOG_MOCK_SETTINGS") is { Length: > 0 } alt ? alt
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WintechAiCatalogMock", "settings.json");

    public static AppSettings Load()
    {
        AppSettings s;
        try { s = File.Exists(FilePath) ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new() : new(); }
        catch { s = new(); }
        if (s.SettingsVersion < 2)          // file cũ không có field này → 0
        {
            if (s.OutputLimit == 300) s.OutputLimit = 500;
            if (s.InputLimit <= 0) s.InputLimit = 200;
            s.SettingsVersion = 2;
        }
        s.EnsureMst();
        return s;
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }

    /// <summary>
    /// Nạp từ file tài khoản test dạng:
    ///   Base Url : ... / user/CliendID : ... / Client Secret/Api Password: ... / userthue / user : ... / password: ...
    /// </summary>
    public void ImportAccountsFile(string path)
    {
        var txt = File.ReadAllText(path);
        static string? Grab(string text, string label) =>
            Regex.Match(text, label + @"\s*:\s*(\S+)", RegexOptions.IgnoreCase) is { Success: true } m ? m.Groups[1].Value : null;

        if (Grab(txt, @"Base\s*Url") is { } url) WinInvoiceBaseUrl = url.TrimEnd('/');
        if (Grab(txt, @"user/Cli\w*ID") is { } id) { ClientId = id; if (string.IsNullOrWhiteSpace(Mst)) Mst = id; }
        if (Grab(txt, @"Client\s*Secret/Api\s*Password") is { } sec) ClientSecret = sec;

        var tax = txt.IndexOf("userthue", StringComparison.OrdinalIgnoreCase);
        if (tax >= 0)
        {
            var part = txt[tax..];
            if (Grab(part, @"\buser") is { } u) TctUser = u;
            if (Grab(part, @"password") is { } p) TctPassword = p;
        }
    }
}
