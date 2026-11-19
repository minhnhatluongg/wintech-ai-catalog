using System.Collections.Concurrent;
using System.Text.Encodings.Web;
using System.Text.Json;
using Catalog.Core;

namespace Catalog.Api;

/// <summary>
/// Lưu danh mục mỗi MST thành 1 file JSON (App_Data/catalogs/{mst}.json). Đủ cho giai đoạn mock;
/// khi lên production thay bằng SQL Server (bảng categories, products, product_aliases, partners) sau cùng interface.
/// </summary>
public sealed class JsonCatalogStore : ICatalogStore
{
    public string Name => "json";
    readonly string _dir;
    readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new();
    static readonly JsonSerializerOptions Opt = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public JsonCatalogStore(string dir)
    {
        _dir = dir;
        Directory.CreateDirectory(dir);
    }

    const int MaxHistory = 30;
    static string Safe(string mst) => new(mst.Where(c => char.IsDigit(c) || c == '-').ToArray());
    string PathFor(string mst) => Path.Combine(_dir, Safe(mst) + ".json");
    string HistoryDir(string mst) => Path.Combine(_dir, "history", Safe(mst));
    SemaphoreSlim Lock(string mst) => _locks.GetOrAdd(mst, _ => new SemaphoreSlim(1, 1));

    public async Task<CatalogSnapshot?> LoadAsync(string mst, CancellationToken ct)
    {
        var p = PathFor(mst);
        if (!File.Exists(p)) return null;
        await using var fs = File.OpenRead(p);
        return await JsonSerializer.DeserializeAsync<CatalogSnapshot>(fs, Opt, ct);
    }

    /// <summary>Lưu bản tạo mới (bản cũ vào lịch sử để hoàn tác được).</summary>
    public async Task SaveAsync(CatalogSnapshot snap, CancellationToken ct, string reason = "generate")
    {
        var l = Lock(snap.Mst);
        await l.WaitAsync(ct);
        try { PushHistory(snap.Mst); await WriteAsync(snap, ct); }
        finally { l.Release(); }
    }

    /// <summary>
    /// Đọc - sửa - ghi trong cùng khóa. keepHistory = true (chỉnh sửa danh mục) thì lưu bản trước vào lịch sử để hoàn tác.
    /// Trả null nếu chưa có danh mục. Nếu change ném lỗi thì không ghi gì.
    /// </summary>
    public async Task<T?> UpdateAsync<T>(string mst, Func<CatalogSnapshot, Task<T>> change, CancellationToken ct, bool keepHistory = false) where T : class
    {
        var l = Lock(mst);
        await l.WaitAsync(ct);
        try
        {
            var snap = await LoadAsync(mst, ct);
            if (snap is null) return null;
            var r = await change(snap);
            if (keepHistory) PushHistory(mst);
            await WriteAsync(snap, ct);
            return r;
        }
        finally { l.Release(); }
    }

    public Task<IReadOnlyList<string>> ListMstAsync(CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<string>>(Directory.GetFiles(_dir, "*.json").Select(f => Path.GetFileNameWithoutExtension(f)).OrderBy(x => x).ToList());

    public Task<int> HistoryCountAsync(string mst, CancellationToken ct) =>
        Task.FromResult(Directory.Exists(HistoryDir(mst)) ? Directory.GetFiles(HistoryDir(mst), "*.json").Length : 0);

    /// <summary>Hoàn tác: khôi phục bản gần nhất trong lịch sử (trước lần sửa / lần tạo cuối). Trả null nếu không còn gì để hoàn tác.</summary>
    public async Task<(CatalogSnapshot snap, string undone)?> UndoAsync(string mst, CancellationToken ct)
    {
        var l = Lock(mst);
        await l.WaitAsync(ct);
        try
        {
            var dir = HistoryDir(mst);
            var last = Directory.Exists(dir) ? Directory.GetFiles(dir, "*.json").OrderBy(f => f, StringComparer.Ordinal).LastOrDefault() : null;
            if (last is null) return null;
            var cur = await LoadAsync(mst, ct);
            CatalogSnapshot? restored;
            await using (var fs = File.OpenRead(last)) restored = await JsonSerializer.DeserializeAsync<CatalogSnapshot>(fs, Opt, ct);
            if (restored is null) { File.Delete(last); return null; }
            var lastEdit = cur?.Edits.LastOrDefault(e => e.Op != "undo");      // thao tác thật gần nhất (bỏ qua bản ghi hoàn tác)
            var sysAt = cur?.UpdatedAt ?? cur?.GeneratedAt ?? DateTime.MinValue;
            bool wasEdit = cur != null && lastEdit != null && lastEdit.At >= sysAt;
            var undone = cur is null ? "-" : wasEdit ? $"{lastEdit!.Action}: {lastEdit.Detail}"
                : cur.UpdateKind == "incremental" ? $"Cập nhật hóa đơn mới lúc {sysAt:dd/MM/yyyy HH:mm}" : $"Tạo danh mục lúc {cur.GeneratedAt:dd/MM/yyyy HH:mm}";
            restored.Edits.Add(new EditEntry { Id = Guid.NewGuid().ToString("N"), At = DateTime.Now, Op = "undo", Action = "Hoàn tác", Detail = undone,
                                               UndoneId = wasEdit ? lastEdit!.Id : null });
            await WriteAsync(restored, ct);
            File.Delete(last);
            return (restored, undone);
        }
        finally { l.Release(); }
    }

    void PushHistory(string mst)
    {
        var p = PathFor(mst);
        if (!File.Exists(p)) return;
        var dir = HistoryDir(mst);
        Directory.CreateDirectory(dir);
        File.Copy(p, Path.Combine(dir, DateTime.Now.ToString("yyyyMMdd_HHmmss_fffffff") + ".json"), overwrite: true);
        foreach (var old in Directory.GetFiles(dir, "*.json").OrderByDescending(f => f, StringComparer.Ordinal).Skip(MaxHistory)) File.Delete(old);
    }

    async Task WriteAsync(CatalogSnapshot snap, CancellationToken ct)
    {
        var p = PathFor(snap.Mst);
        var tmp = p + ".tmp";
        await using (var fs = File.Create(tmp))
            await JsonSerializer.SerializeAsync(fs, snap, Opt, ct);
        File.Move(tmp, p, overwrite: true);
    }
}
