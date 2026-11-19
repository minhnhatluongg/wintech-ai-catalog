using Catalog.Core;
using Catalog.Storage;

namespace Catalog.Api;

/// <summary>Cấu hình bộ nhớ thói quen (section "Memory").</summary>
public sealed class MemorySettings
{
    /// <summary>ZeroMem (tìm bằng chứng theo từng batch) | Digest (tóm tắt cũ, tối đa 60 dòng cho mọi batch) | Off.</summary>
    public string Mode { get; set; } = "ZeroMem";
    /// <summary>Giờ chạy job đêm (giờ máy chủ, HH:mm). Trống = tắt.</summary>
    public string NightlyAt { get; set; } = "02:00";
    /// <summary>Hiệu chỉnh kết quả Agent 2 theo thói quen (biến thể mới của sản phẩm đã gộp tay).</summary>
    public bool Calibrate { get; set; } = true;
    /// <summary>Endpoint embedding lỗi thì tạm ngừng gọi trong N phút (tránh mỗi job đều chờ lỗi).</summary>
    public int EmbeddingPauseMinutes { get; set; } = 30;
    public ZeroMemOptions ZeroMem { get; set; } = new();
}

/// <summary>Gói ITextEmbedder tùy chọn (DI không đăng ký được null).</summary>
public sealed record EmbedderHolder(ITextEmbedder? Embedder);

/// <summary>
/// Bộ nhớ thói quen: dựng chỉ mục Zero-Mem từ bản danh mục (tất định, không gọi LLM), nhúng truy vấn bằng BGE-M3 (có cache),
/// lưu đơn vị + đồ thị + vector vào PostgreSQL (aicat.mem_unit / mem_edge) sau mỗi chỉnh sửa / lần tạo và theo lịch đêm.
/// </summary>
public sealed class MemoryService(EmbedderHolder holder, MemorySettings settings, ILogger<MemoryService> log, PgMemoryRepository? repo = null)
{
    DateTime _pausedUntil = DateTime.MinValue;

    /// <summary>Embedder đang dùng được: đã cấu hình và không trong thời gian tạm ngắt sau lỗi.</summary>
    public ITextEmbedder? Embedder => DateTime.Now < _pausedUntil ? null : holder.Embedder;
    public string? ConfiguredModel => holder.Embedder?.Model;
    public MemorySettings Settings => settings;
    public string? LastError { get; private set; }
    public DateTime? PausedUntil => DateTime.Now < _pausedUntil ? _pausedUntil : null;

    /// <summary>Endpoint embedding lỗi (VD Nexa chưa mở /v1/embeddings → 404) → tạm ngắt N phút, bộ nhớ chạy bằng đồ thị + từ khóa.</summary>
    void Pause(Exception ex)
    {
        LastError = ex.Message;
        _pausedUntil = DateTime.Now.AddMinutes(Math.Max(1, settings.EmbeddingPauseMinutes));
        log.LogWarning("Embedding lỗi, tạm ngắt đến {Until:HH:mm}: {Msg}", _pausedUntil, ex.Message);
    }

    /// <summary>Gọi embedding có cache + ngắt tạm. null = không có vector (dùng đường không vector).</summary>
    public async Task<IReadOnlyList<float[]>?> TryEmbedAsync(IReadOnlyList<string> texts, CancellationToken ct)
    {
        if (Embedder is not { } emb || texts.Count == 0) return null;
        try { return await emb.EmbedAsync(texts, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException) { Pause(ex); return null; }
    }

    public async Task<(ZeroMemIndex index, string? warning)> BuildAsync(CatalogSnapshot snap, CancellationToken ct)
    {
        var units = MemoryUnitBuilder.FromSnapshot(snap);
        if (Embedder != null && units.Count > 0)
        {
            try { return (await ZeroMemIndex.BuildAsync(units, Embedder, settings.ZeroMem, ct), null); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Pause(ex);
                return (ZeroMemIndex.Build(units, settings.ZeroMem), $"Embedding ({ConfiguredModel}) không phản hồi, bộ nhớ dùng đồ thị + từ khóa: {ex.Message}");
            }
        }
        return (ZeroMemIndex.Build(units, settings.ZeroMem), null);
    }

    public async Task<Dictionary<string, float[]>?> EmbedQueriesAsync(IEnumerable<string> texts, CancellationToken ct)
    {
        if (Embedder is null) return null;
        try { return await ZeroMemIndex.EmbedQueriesAsync(texts, Embedder, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException) { Pause(ex); return null; }
    }

    /// <summary>Lưu bộ nhớ của MST vào PostgreSQL (không chặn request). Không cấu hình PostgreSQL thì bỏ qua.</summary>
    public void ReindexInBackground(CatalogSnapshot snap)
    {
        if (repo is null) return;
        _ = Task.Run(async () =>
        {
            try { await ReindexAsync(snap, CancellationToken.None); }
            catch (Exception ex) { LastError = ex.Message; log.LogWarning(ex, "Lưu bộ nhớ {Mst} lỗi", snap.Mst); }
        });
    }

    public async Task<int> ReindexAsync(CatalogSnapshot snap, CancellationToken ct)
    {
        var units = MemoryUnitBuilder.FromSnapshot(snap);
        if (repo is null) return units.Count;
        ITextEmbedder? emb = Embedder;
        try { if (emb != null && units.Count > 0) await emb.EmbedAsync(units.SelectMany(u => u.Sentences).Distinct().ToList(), ct); }
        catch (Exception ex) when (ex is not OperationCanceledException) { Pause(ex); emb = null; }
        return await repo.SaveAsync(snap.Mst, units, emb, ct);
    }
}

/// <summary>Job đêm: với mọi MST, dựng lại bộ nhớ (đơn vị, đồ thị, vector) — chỉ tốn BGE-M3, không tốn token LLM.</summary>
public sealed class MemoryNightlyJob(MemoryService memory, ICatalogStore store, ILogger<MemoryNightlyJob> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (!TimeOnly.TryParse(memory.Settings.NightlyAt, out var at)) return;
        while (!ct.IsCancellationRequested)
        {
            var now = DateTime.Now;
            var next = now.Date + at.ToTimeSpan();
            if (next <= now) next = next.AddDays(1);
            await Task.Delay(next - now, ct);
            await RunOnceAsync(ct);
        }
    }

    public async Task<string> RunOnceAsync(CancellationToken ct)
    {
        int msts = 0, units = 0;
        foreach (var mst in await store.ListMstAsync(ct))
        {
            try
            {
                if (await store.LoadAsync(mst, ct) is not { } snap) continue;
                units += await memory.ReindexAsync(snap, ct);
                msts++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { log.LogWarning(ex, "Job đêm: bộ nhớ {Mst} lỗi", mst); }
        }
        var msg = $"Job đêm bộ nhớ: {msts} MST, {units} đơn vị.";
        log.LogInformation("{Msg}", msg);
        return msg;
    }
}
