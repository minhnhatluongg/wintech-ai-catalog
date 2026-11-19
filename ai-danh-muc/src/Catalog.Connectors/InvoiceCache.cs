using System.Text.Json;
using Catalog.Core;

namespace Catalog.Connectors;

/// <summary>
/// Cache hóa đơn. Hai cách cài đặt: thư mục JSON (dev, như trước) và PostgreSQL (UAT / production — schema aicat).
/// </summary>
public interface IInvoiceCache
{
    string Name { get; }
    /// <summary>Dữ liệu gốc của nguồn theo khóa (VD chi tiết HĐĐV — HĐ đã phát hành không đổi nên dùng lại mãi).</summary>
    Task<Dictionary<string, JsonElement>> GetRawAsync(string ownerMst, string source, IReadOnlyCollection<string> keys, CancellationToken ct);
    Task SaveRawAsync(string ownerMst, string source, string key, JsonElement raw, CancellationToken ct);
    /// <summary>HĐ của 1 cửa sổ ngày đã "đóng" (đủ cũ, không còn thay đổi). null = chưa có → gọi nguồn.</summary>
    Task<List<InvoiceHeader>?> GetWindowAsync(string ownerMst, string source, DateOnly from, DateOnly to, CancellationToken ct);
    Task SaveWindowAsync(string ownerMst, string source, DateOnly from, DateOnly to, bool frozen, IReadOnlyList<InvoiceHeader> invoices, CancellationToken ct);
    /// <summary>Lưu HĐ đã chuẩn hóa (để tra cứu / phân tích).</summary>
    Task UpsertInvoicesAsync(string ownerMst, string source, IReadOnlyList<InvoiceHeader> invoices, CancellationToken ct);
    /// <summary>HĐ đã lưu gần nhất của 1 nguồn (từ ngày from, tối đa limit HĐ, kèm dòng hàng) — dùng thay khi nguồn tạm lỗi.</summary>
    Task<List<InvoiceHeader>> GetRecentAsync(string ownerMst, string source, DateOnly from, int limit, CancellationToken ct);
    /// <summary>Ghi nhận đã tra đủ HĐ của nguồn trong đoạn ngày (không lưu HĐ) — để biết độ phủ dữ liệu của kỳ.</summary>
    Task MarkFetchedAsync(string ownerMst, string source, DateOnly from, DateOnly to, int invoiceCount, CancellationToken ct);
}

public static class InvoiceSources
{
    public const string WinInvoice = "wininvoice";
    public const string Hddv = "hddv";
    public const string HddvDetail = "hddv_detail";
}

/// <summary>Cache bằng thư mục JSON (chỉ dữ liệu gốc; không cache cửa sổ). Thư mục trống = tắt.</summary>
public sealed class FileInvoiceCache(string dir) : IInvoiceCache
{
    public string Name => string.IsNullOrWhiteSpace(dir) ? "none" : "file";

    string? FileFor(string ownerMst, string key)
    {
        if (string.IsNullOrWhiteSpace(dir)) return null;
        var safe = new string(key.Select(c => char.IsLetterOrDigit(c) || c == '-' ? c : '_').ToArray());
        var mst = new string(ownerMst.Where(c => char.IsDigit(c) || c == '-').ToArray());
        return Path.Combine(dir, mst, safe + ".json");
    }

    public Task<Dictionary<string, JsonElement>> GetRawAsync(string ownerMst, string source, IReadOnlyCollection<string> keys, CancellationToken ct)
    {
        var res = new Dictionary<string, JsonElement>();
        foreach (var k in keys)
        {
            try
            {
                var f = FileFor(ownerMst, k);
                if (f is null || !File.Exists(f)) continue;
                using var doc = JsonDocument.Parse(File.ReadAllText(f));
                res[k] = doc.RootElement.Clone();
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
        }
        return Task.FromResult(res);
    }

    public Task SaveRawAsync(string ownerMst, string source, string key, JsonElement raw, CancellationToken ct)
    {
        try
        {
            var f = FileFor(ownerMst, key);
            if (f != null)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(f)!);
                File.WriteAllText(f, raw.GetRawText());
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* cache chỉ để tăng tốc */ }
        return Task.CompletedTask;
    }

    public Task<List<InvoiceHeader>?> GetWindowAsync(string ownerMst, string source, DateOnly from, DateOnly to, CancellationToken ct) =>
        Task.FromResult<List<InvoiceHeader>?>(null);

    public Task SaveWindowAsync(string ownerMst, string source, DateOnly from, DateOnly to, bool frozen, IReadOnlyList<InvoiceHeader> invoices, CancellationToken ct) =>
        Task.CompletedTask;

    public Task UpsertInvoicesAsync(string ownerMst, string source, IReadOnlyList<InvoiceHeader> invoices, CancellationToken ct) => Task.CompletedTask;

    public Task<List<InvoiceHeader>> GetRecentAsync(string ownerMst, string source, DateOnly from, int limit, CancellationToken ct) =>
        Task.FromResult(new List<InvoiceHeader>());

    public Task MarkFetchedAsync(string ownerMst, string source, DateOnly from, DateOnly to, int invoiceCount, CancellationToken ct) => Task.CompletedTask;
}
