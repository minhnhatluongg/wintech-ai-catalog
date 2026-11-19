using System.Collections.Concurrent;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using Catalog.Connectors;
using Catalog.Core;

namespace Catalog.Api;

/// <summary>Yêu cầu tạo danh mục. Thông tin đăng nhập chỉ giữ trong bộ nhớ trong lúc job chạy, không lưu, không trả lại.</summary>
public sealed class CatalogJobRequest
{
    public string Mst { get; set; } = "";
    /// <summary>Tên doanh nghiệp (quanly đã biết). Trống thì tra cứu MST qua HĐĐV nếu có Partner Key.</summary>
    public string? CompanyName { get; set; }
    /// <summary>Đầu ra: ClientID / Client Secret API WinInvoice (sau này backend quanly cấp theo cơ chế nội bộ).</summary>
    public WinInvoiceAuth? WinInvoice { get; set; }
    /// <summary>Đầu vào: tài khoản thuế (chỉ cần khi MST chưa đăng nhập hoặc hết token: HĐĐV login_tct_client, token TCT giữ 24 giờ).</summary>
    public TctAuth? Tct { get; set; }
    public bool IncludeInput { get; set; } = true;
    public int OutputLimit { get; set; } = 500;
    public int InputLimit { get; set; } = 200;
    public int InputMonths { get; set; } = 3;
    /// <summary>Ghi đè Ai:Mode cho riêng job này: Heuristic | Llm.</summary>
    public string? AiMode { get; set; }
    /// <summary>full = tạo danh mục (áp lại thói quen) · incremental = cập nhật hóa đơn mới vào danh mục sẵn có (mỗi kỳ hạch toán)
    /// · masterdata = lấy ĐỦ hóa đơn trong [From, To] (không giới hạn số HĐ, chi tiết mọi HĐ đầu vào) rồi dựng Master Data.</summary>
    public string Mode { get; set; } = "full";
    /// <summary>mode = masterdata: khoảng ngày cần lấy đủ (VD cả quý). Source = stored: khoảng ngày của hóa đơn đã lưu dùng để tạo / cập nhật danh mục.</summary>
    public DateOnly? From { get; set; }
    public DateOnly? To { get; set; }
    /// <summary>
    /// Nguồn hóa đơn khi tạo / cập nhật danh mục: fetch = lấy MẪU N HĐ gần nhất từ WinInvoice / HĐĐV (mặc định) ·
    /// stored = dùng hóa đơn ĐÃ LƯU trong [From, To] (thường sau khi "lấy đủ hóa đơn theo kỳ") — không gọi nguồn, danh mục phủ mọi mặt hàng của kỳ.
    /// </summary>
    public string Source { get; set; } = "fetch";
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum JobState { Queued, Running, Succeeded, Failed }

public sealed record JobLogEntry(DateTime At, string Message);

public sealed class CatalogJob
{
    readonly object _lock = new();
    readonly List<JobLogEntry> _log = new();

    public Guid Id { get; init; } = Guid.NewGuid();
    public string Mst { get; init; } = "";
    public JobState State { get; set; } = JobState.Queued;
    public int Progress { get; set; }
    public string Step { get; set; } = "Đang chờ";
    public DateTime CreatedAt { get; init; } = DateTime.Now;
    public DateTime? StartedAt { get; set; }
    public DateTime? FinishedAt { get; set; }
    public string? Error { get; set; }
    public string? AiEngine { get; set; }
    public CatalogStats? Stats { get; set; }
    public List<string> Warnings { get; set; } = new();
    public List<JobLogEntry> Log { get { lock (_lock) return _log.ToList(); } }

    [JsonIgnore] public CatalogJobRequest Request { get; init; } = new();

    public void Info(string message)
    {
        lock (_lock)
        {
            _log.Add(new JobLogEntry(DateTime.Now, message));
            if (_log.Count > 1000) _log.RemoveAt(0);
        }
    }

    public void Report(int progress, string? step)
    {
        Progress = Math.Clamp(Math.Max(Progress, progress), 0, 100);
        if (step != null) { Step = step; Info("▶ " + step); }
    }
}

public sealed class JobStore
{
    readonly ConcurrentDictionary<Guid, CatalogJob> _jobs = new();

    public CatalogJob Create(CatalogJobRequest req)
    {
        var job = new CatalogJob { Mst = req.Mst, Request = req };
        _jobs[job.Id] = job;
        foreach (var old in _jobs.Values.Where(j => j.FinishedAt < DateTime.Now.AddHours(-24)).ToList()) _jobs.TryRemove(old.Id, out _);
        return job;
    }

    public CatalogJob? Get(Guid id) => _jobs.GetValueOrDefault(id);

    public CatalogJob? Active(string mst) =>
        _jobs.Values.FirstOrDefault(j => j.Mst == mst && j.State is JobState.Queued or JobState.Running);
}

public sealed class JobQueue
{
    readonly Channel<CatalogJob> _ch = Channel.CreateUnbounded<CatalogJob>();
    public void Enqueue(CatalogJob job) => _ch.Writer.TryWrite(job);
    public IAsyncEnumerable<CatalogJob> ReadAllAsync(CancellationToken ct) => _ch.Reader.ReadAllAsync(ct);
}

/// <summary>Chạy job nền (giới hạn số job đồng thời). Sau này có thể thay bằng Hangfire mà không đổi API.</summary>
public sealed class JobWorker(JobQueue queue, CatalogPipeline pipeline, IConfiguration cfg, ILogger<JobWorker> log) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        int n = Math.Max(1, cfg.GetValue("Jobs:MaxConcurrent", 2));
        return Task.WhenAll(Enumerable.Range(0, n).Select(_ => Consume(stoppingToken)));
    }

    async Task Consume(CancellationToken ct)
    {
        await foreach (var job in queue.ReadAllAsync(ct))
        {
            job.State = JobState.Running;
            job.StartedAt = DateTime.Now;
            try
            {
                await pipeline.RunAsync(job, ct);
                job.Report(100, "Hoàn tất");
                job.State = JobState.Succeeded;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                log.LogError(ex, "Job {Id} ({Mst}) lỗi", job.Id, job.Mst);
                job.Error = ex.Message;
                job.Info("✖ " + ex.Message);
                job.State = JobState.Failed;
            }
            finally { job.FinishedAt = DateTime.Now; }
        }
    }
}
