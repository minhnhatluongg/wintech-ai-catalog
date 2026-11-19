using System.Security.Cryptography;
using System.Text;

namespace Catalog.Core;

/// <summary>
/// Kho danh mục theo MST. Hai cách cài đặt: JSON file (dev) và PostgreSQL (UAT / production, bảng aicat.catalog_version).
/// </summary>
public interface ICatalogStore
{
    string Name { get; }
    Task<CatalogSnapshot?> LoadAsync(string mst, CancellationToken ct);
    /// <summary>Lưu bản tạo mới / bản cập nhật hóa đơn mới; bản trước vào lịch sử (hoàn tác được). reason: generate | incremental.</summary>
    Task SaveAsync(CatalogSnapshot snap, CancellationToken ct, string reason = "generate");
    /// <summary>Đọc - sửa - ghi trong cùng khóa theo MST. keepHistory = true: bản trước vào lịch sử. Lỗi trong change → không ghi.</summary>
    Task<T?> UpdateAsync<T>(string mst, Func<CatalogSnapshot, Task<T>> change, CancellationToken ct, bool keepHistory = false) where T : class;
    Task<int> HistoryCountAsync(string mst, CancellationToken ct);
    /// <summary>Khôi phục bản trước. null = không còn gì để hoàn tác.</summary>
    Task<(CatalogSnapshot snap, string undone)?> UndoAsync(string mst, CancellationToken ct);
    /// <summary>Các MST đã có danh mục (job đêm).</summary>
    Task<IReadOnlyList<string>> ListMstAsync(CancellationToken ct);
}

/// <summary>Sinh vector cho văn bản (BGE-M3 qua endpoint /v1/embeddings). Lớp cache nằm phía cài đặt.</summary>
public interface ITextEmbedder
{
    string Model { get; }
    Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken ct);
}

/// <summary>Cache vector theo (model, nội dung) — dùng chung mọi MST.</summary>
public interface IEmbeddingCache
{
    Task<Dictionary<string, float[]>> GetAsync(string model, IReadOnlyCollection<string> texts, CancellationToken ct);
    Task PutAsync(string model, IReadOnlyDictionary<string, float[]> vectors, CancellationToken ct);
}

public sealed class MemoryEmbeddingCache : IEmbeddingCache
{
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, float[]> _d = new();
    public Task<Dictionary<string, float[]>> GetAsync(string model, IReadOnlyCollection<string> texts, CancellationToken ct) =>
        Task.FromResult(texts.Distinct().Where(t => _d.ContainsKey(model + "\n" + t)).ToDictionary(t => t, t => _d[model + "\n" + t]));
    public Task PutAsync(string model, IReadOnlyDictionary<string, float[]> vectors, CancellationToken ct)
    {
        foreach (var (t, v) in vectors) _d[model + "\n" + t] = v;
        return Task.CompletedTask;
    }
}

/// <summary>Bọc embedder thật bằng cache: chỉ gọi model cho văn bản chưa có vector.</summary>
public sealed class CachedEmbedder(ITextEmbedder inner, IEmbeddingCache cache) : ITextEmbedder
{
    public string Model => inner.Model;
    public int CacheHits { get; private set; }
    public int Computed { get; private set; }

    public async Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken ct)
    {
        var distinct = texts.Distinct().ToList();
        var have = await cache.GetAsync(Model, distinct, ct);
        var missing = distinct.Where(t => !have.ContainsKey(t)).ToList();
        CacheHits += have.Count;
        if (missing.Count > 0)
        {
            var vecs = await inner.EmbedAsync(missing, ct);
            var fresh = new Dictionary<string, float[]>();
            for (int i = 0; i < missing.Count; i++) { fresh[missing[i]] = Normalize(vecs[i]); have[missing[i]] = fresh[missing[i]]; }
            Computed += missing.Count;
            await cache.PutAsync(Model, fresh, ct);
        }
        return texts.Select(t => have[t]).ToList();
    }

    /// <summary>Chuẩn hóa độ dài 1 → cosine = tích vô hướng.</summary>
    public static float[] Normalize(float[] v)
    {
        double n = 0;
        foreach (var x in v) n += x * x;
        if (n <= 0) return v;
        var k = (float)(1 / Math.Sqrt(n));
        return v.Select(x => x * k).ToArray();
    }
}

public static class EditIds
{
    /// <summary>Bản ghi chỉnh sửa cũ (trước khi có Id): sinh Id tất định từ thời điểm + thao tác + nội dung để không chèn trùng.</summary>
    public static void EnsureIds(CatalogSnapshot s)
    {
        foreach (var e in s.Edits.Where(e => string.IsNullOrEmpty(e.Id)))
        {
            var h = SHA256.HashData(Encoding.UTF8.GetBytes($"{s.Mst}|{e.At:O}|{e.Op}|{e.Action}|{e.Detail}"));
            e.Id = Convert.ToHexString(h, 0, 16).ToLowerInvariant();
        }
    }
}
