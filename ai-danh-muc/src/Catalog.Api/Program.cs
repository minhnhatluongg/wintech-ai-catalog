using System.Text.Encodings.Web;
using System.Text.Json.Serialization;
using Catalog.Agents;
using Catalog.Api;
using Catalog.Connectors;
using Catalog.Core;
using Catalog.Storage;

var builder = WebApplication.CreateBuilder(args);
var cfg = builder.Configuration;

// ---------- Cấu hình ----------
var aiOpt = cfg.GetSection("Ai").Get<AiOptions>() ?? new();
var winOpt = cfg.GetSection("WinInvoice").Get<WinInvoiceOptions>() ?? new();
var hddvOpt = cfg.GetSection("Hddv").Get<HddvOptions>() ?? new();
hddvOpt.LoadKeyFiles(builder.Environment.ContentRootPath);
var taxInfoOpt = cfg.GetSection("TaxInfo").Get<TaxInfoOptions>() ?? new();
taxInfoOpt.LoadKeyFiles(builder.Environment.ContentRootPath);
var aiKeySource = string.IsNullOrWhiteSpace(aiOpt.ApiKey) ? "none" : "config/env";
if (string.IsNullOrWhiteSpace(aiOpt.ApiKey) && !string.IsNullOrWhiteSpace(aiOpt.ApiKeyFile))
{
    var kf = Path.IsPathRooted(aiOpt.ApiKeyFile) ? aiOpt.ApiKeyFile : Path.GetFullPath(Path.Combine(builder.Environment.ContentRootPath, aiOpt.ApiKeyFile));
    if (File.Exists(kf)) { aiOpt.ApiKey = File.ReadAllText(kf).Trim(); aiKeySource = "file"; }
    else aiKeySource = "file-missing";
}
builder.Services.AddSingleton(aiOpt).AddSingleton(winOpt).AddSingleton(hddvOpt).AddSingleton(taxInfoOpt);

// 1 HttpClient dùng chung (timeout đặt theo từng request), tự làm mới kết nối mỗi 5 phút.
var http = new HttpClient(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) }) { Timeout = Timeout.InfiniteTimeSpan };
http.DefaultRequestHeaders.UserAgent.ParseAdd("wintech-ai-catalog/0.1");
// ---------- Lưu trữ: JSON (dev) hoặc PostgreSQL + pgvector (UAT / production) ----------
var storageOpt = cfg.GetSection("Storage").Get<StorageOptions>() ?? new();
storageOpt.LoadConnectionString(builder.Environment.ContentRootPath);
var dataDir = Path.Combine(builder.Environment.ContentRootPath, storageOpt.Path);
var storeDir = Path.Combine(dataDir, "catalogs");
PgDatabase? pg = null;
string storageStatus = "json · " + storeDir;
if (storageOpt.Provider.Equals("Postgres", StringComparison.OrdinalIgnoreCase))
{
    if (!storageOpt.UsePostgres) storageStatus = "Postgres chưa có connection string (Storage:ConnectionString / ConnectionStringFile) → tạm dùng JSON";
    else
    {
        try
        {
            pg = new PgDatabase(storageOpt.ConnectionString);
            using var migrateCts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            storageStatus = await pg.MigrateAsync(migrateCts.Token);
        }
        catch (Exception ex)
        {
            storageStatus = "Postgres lỗi → tạm dùng JSON: " + ex.Message;
            pg = null;
        }
    }
}
Console.WriteLine("Storage: " + storageStatus);
IInvoiceCache invoiceCache = pg != null ? new PgInvoiceCache(pg) : new FileInvoiceCache(hddvOpt.DetailCacheDir);
ICatalogStore catalogStore = pg != null ? new PgCatalogStore(pg, storageOpt, storeDir) : new JsonCatalogStore(storeDir);
IEmbeddingCache embeddingCache = pg != null ? new PgEmbeddingCache(pg) : new MemoryEmbeddingCache();
builder.Services.AddSingleton(storageOpt).AddSingleton(invoiceCache).AddSingleton(catalogStore).AddSingleton(embeddingCache);
if (pg != null) builder.Services.AddSingleton(pg).AddSingleton(new PgMemoryRepository(pg))
                               .AddSingleton(new MasterDataService((PgInvoiceCache)invoiceCache, new PgMasterDataStore(pg), catalogStore));

builder.Services.AddSingleton(new WinInvoiceClient(http, winOpt, invoiceCache));
builder.Services.AddSingleton(new HddvClient(http, hddvOpt, invoiceCache));
builder.Services.AddSingleton(new TaxInfoClient(http, taxInfoOpt));
builder.Services.AddSingleton<ILlmClient>(new OpenAiChatClient(http, aiOpt));
var embeddingClient = new EmbeddingClient(http, aiOpt);
builder.Services.AddSingleton(embeddingClient);
builder.Services.AddSingleton(new EmbedderHolder(embeddingClient.IsConfigured ? new CachedEmbedder(embeddingClient, embeddingCache) : null));
var memorySettings = cfg.GetSection("Memory").Get<MemorySettings>() ?? new();
builder.Services.AddSingleton(memorySettings);
builder.Services.AddSingleton(sp => new MemoryService(sp.GetRequiredService<EmbedderHolder>(), memorySettings,
    sp.GetRequiredService<ILogger<MemoryService>>(), sp.GetService<PgMemoryRepository>()));
builder.Services.AddSingleton<MemoryNightlyJob>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<MemoryNightlyJob>());
builder.Services.AddSingleton<PromptLibrary>();
builder.Services.AddSingleton<AgentRunner>();
builder.Services.AddSingleton<LlmCatalogAi>();
builder.Services.AddSingleton<LlmTaxLabeler>();
builder.Services.AddSingleton<HeuristicCatalogAi>();

builder.Services.AddSingleton<JobStore>();
builder.Services.AddSingleton<JobQueue>();
builder.Services.AddSingleton<CatalogPipeline>();
builder.Services.AddHostedService<JobWorker>();

builder.Services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
    o.SerializerOptions.Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping;
});
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", new() { Title = "Wintech AI Catalog API", Version = "v1",
    Description = "Tạo danh mục sản phẩm + đối tác từ hóa đơn đầu ra (WinInvoice) / đầu vào (HĐĐV - hddv.wininvoice.vn)." }));
var origins = cfg.GetSection("Cors:Origins").Get<string[]>() ?? Array.Empty<string>();
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p.WithOrigins(origins).AllowAnyHeader().AllowAnyMethod()));

var app = builder.Build();
// PostgreSQL: nhập cache chi tiết HĐĐV dạng file JSON cũ vào aicat.invoice_raw (1 lần, trùng thì bỏ qua).
if (invoiceCache is PgInvoiceCache pgCache && Directory.Exists(hddvOpt.DetailCacheDir))
    app.Lifetime.ApplicationStarted.Register(() => _ = Task.Run(async () =>
    {
        try { Console.WriteLine($"Nhập cache HĐĐV từ file: {await pgCache.ImportFileCacheAsync(hddvOpt.DetailCacheDir, CancellationToken.None)} HĐ mới."); }
        catch (Exception ex) { Console.WriteLine("Nhập cache HĐĐV lỗi: " + ex.Message); }
    }));
app.UseSwagger();
app.UseSwaggerUI();
app.UseCors();

// X-Api-Key cho /api/* (để trống Security:ApiKey = tắt, chỉ dùng khi dev).
var apiKey = cfg["Security:ApiKey"];
if (!string.IsNullOrEmpty(apiKey))
    app.Use(async (ctx, next) =>
    {
        if (ctx.Request.Path.StartsWithSegments("/api") && ctx.Request.Headers["X-Api-Key"] != apiKey)
        {
            ctx.Response.StatusCode = 401;
            await ctx.Response.WriteAsJsonAsync(new { error = "Thiếu hoặc sai X-Api-Key" });
            return;
        }
        await next();
    });

app.MapGet("/", () => Results.Redirect("/swagger")).ExcludeFromDescription();
app.MapGet("/health", (AiOptions ai, HddvClient h, HddvOptions ho, TaxInfoClient t, TaxInfoOptions to, WinInvoiceOptions w, MemoryService mem, ICatalogStore st) => new
{
    storage = new { provider = st.Name, status = storageStatus, invoiceCache = h.CacheName },
    memory = new { mode = mem.Settings.Mode, embedding = mem.ConfiguredModel, embeddingBaseUrl = string.IsNullOrWhiteSpace(ai.EmbeddingBaseUrl) ? ai.BaseUrl : ai.EmbeddingBaseUrl,
                   embeddingPausedUntil = mem.PausedUntil, nightlyAt = mem.Settings.NightlyAt, lastError = mem.LastError },
    status = "ok",
    time = DateTime.Now,
    ai = new { mode = ai.Mode, model = ai.Model, baseUrl = ai.BaseUrl, hasKey = !string.IsNullOrEmpty(ai.ApiKey), keySource = aiKeySource,
               embedding = string.IsNullOrWhiteSpace(ai.EmbeddingModel) ? null : ai.EmbeddingModel },
    winInvoice = w.BaseUrl,
    hddv = new { baseUrl = ho.BaseUrl, internalKey = h.CanLogin, partnerKey = h.CanDetail },
    taxInfo = new { baseUrl = to.BaseUrl, configured = t.IsConfigured },
}).WithTags("System");

var api = app.MapGroup("/api/catalog").WithTags("Catalog");

api.MapPost("/jobs", (CatalogJobRequest req, JobStore jobs, JobQueue queue) =>
{
    req.Mst = PartnerBuilder.NormalizeMst(req.Mst);
    if (req.Mst.Length < 10) return Results.BadRequest(new { error = "MST không hợp lệ." });
    if (jobs.Active(req.Mst) is { } running)
        return Results.Accepted($"/api/catalog/jobs/{running.Id}", new { jobId = running.Id, state = running.State, reused = true });
    req.OutputLimit = Math.Clamp(req.OutputLimit, 1, 1000);
    req.InputLimit = Math.Clamp(req.InputLimit, 0, 1000);
    req.InputMonths = Math.Clamp(req.InputMonths, 1, 12);
    req.Mode = string.IsNullOrWhiteSpace(req.Mode) ? "full" : req.Mode.Trim().ToLowerInvariant();
    if (req.Mode is not ("full" or "incremental")) return Results.BadRequest(new { error = "mode phải là full hoặc incremental." });
    req.Source = string.IsNullOrWhiteSpace(req.Source) ? "fetch" : req.Source.Trim().ToLowerInvariant();
    if (req.Source is not ("fetch" or "stored")) return Results.BadRequest(new { error = "source phải là fetch hoặc stored." });
    if (req.Source == "stored")
    {
        if (app.Services.GetService<MasterDataService>() is null) return Results.BadRequest(new { error = "source = stored cần Storage:Provider = Postgres." });
        if (req.From is null) return Results.BadRequest(new { error = "source = stored cần from (và to) của kỳ hóa đơn đã lưu." });
        if (req.To is { } t && req.From > t) return Results.BadRequest(new { error = "from phải ≤ to." });
    }
    var job = jobs.Create(req);
    queue.Enqueue(job);
    return Results.Accepted($"/api/catalog/jobs/{job.Id}", new { jobId = job.Id, state = job.State, reused = false });
}).WithSummary("Tạo danh mục (mode = full) hoặc cập nhật hóa đơn mới vào danh mục sẵn có (mode = incremental) — chạy nền, trả jobId. " +
               "source = fetch (lấy mẫu N HĐ gần nhất, mặc định) | stored (dùng hóa đơn đã lưu trong from–to, không gọi nguồn)");

api.MapGet("/jobs/{id:guid}", (Guid id, JobStore jobs) => jobs.Get(id) is { } j ? Results.Ok(j) : Results.NotFound())
   .WithSummary("Tiến độ job: state, progress (0-100), step, log, stats");

api.MapGet("/{mst}", async (string mst, ICatalogStore store, CancellationToken ct) =>
    await store.LoadAsync(PartnerBuilder.NormalizeMst(mst), ct) is { } s ? Results.Ok(s)
        : Results.NotFound(new { error = "Chưa có danh mục cho MST này. Gọi POST /api/catalog/jobs để tạo." }))
   .WithSummary("Toàn bộ danh mục (sản phẩm + đối tác) của 1 MST");

api.MapGet("/{mst}/products", async (string mst, ICatalogStore store, CancellationToken ct) =>
    await store.LoadAsync(PartnerBuilder.NormalizeMst(mst), ct) is { } s
        ? Results.Ok(new { s.Mst, s.CompanyName, s.GeneratedAt, s.AiEngine, s.BusinessSummary, s.Stats, s.Categories })
        : Results.NotFound())
   .WithSummary("Cây danh mục sản phẩm");

api.MapGet("/{mst}/partners", async (string mst, string? role, string? q, ICatalogStore store, CancellationToken ct) =>
{
    if (await store.LoadAsync(PartnerBuilder.NormalizeMst(mst), ct) is not { } s) return Results.NotFound();
    var list = s.Partners.AsEnumerable();
    if (!string.IsNullOrWhiteSpace(role)) list = list.Where(p => p.Role.Equals(role, StringComparison.OrdinalIgnoreCase));
    if (!string.IsNullOrWhiteSpace(q))
    {
        var k = TextNormalizer.Unaccent(q);
        list = list.Where(p => p.Mst.Contains(q.Trim()) || TextNormalizer.Unaccent(p.Name).Contains(k) || TextNormalizer.Unaccent(p.OfficialName).Contains(k));
    }
    var items = list.ToList();
    return Results.Ok(new { s.Mst, s.CompanyName, s.GeneratedAt, total = items.Count, partners = items });
}).WithSummary("Danh mục đối tác (lọc theo role = KhachHang | NhaCungCap | CaHai, q = MST/tên)");

api.MapPost("/{mst}/partners/{key}/refresh", async (string mst, string key, ICatalogStore store, TaxInfoClient taxInfo, CancellationToken ct) =>
{
    if (!taxInfo.IsConfigured)
        return Results.Json(new { error = "Chưa cấu hình TaxInfo:ApiKey / TaxInfo:ApiSecret (tracuu_mst_v26) nên chưa tra cứu MST được." }, statusCode: 503);
    mst = PartnerBuilder.NormalizeMst(mst);
    if (await store.LoadAsync(mst, ct) is not { } snap0) return Results.NotFound(new { error = "Chưa có danh mục cho MST này." });
    var target = snap0.Partners.FirstOrDefault(x => x.Key == key);
    if (target is null || target.IsIndividualGroup) return Results.NotFound(new { error = "Không tìm thấy đối tác (hoặc là nhóm khách lẻ)." });

    // Tra cứu ngoài khóa ghi (có thể mất tới ~60 giây), rồi mới ghi kết quả.
    MstInfo? info = null; string? error = null;
    try { info = await taxInfo.LookupAsync(target.Mst, ct); }
    catch (Exception ex) when (ex is TaxInfoException or HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested) { error = ex.Message; }

    var updated = await store.UpdateAsync(mst, snap =>
    {
        var p = snap.Partners.First(x => x.Key == key);
        p.RefreshedAt = DateTime.Now;
        if (info is { Success: true })
        {
            (p.OfficialName, p.OfficialAddress, p.MstStatus, p.MstStatusCode, p.MstRisk, p.TaxOffice) =
                (info.Name, info.Address, info.StatusText, info.StatusCode, info.Risk, info.TaxOffice);
            p.InfoSource = "TraCuuMst";
            p.RefreshError = null;
        }
        else p.RefreshError = error ?? (string.IsNullOrWhiteSpace(info?.Message) ? "Không tra được MST." : info!.Message);
        return Task.FromResult(p);
    }, ct);
    return updated is null ? Results.NotFound() : Results.Ok(updated);
}).WithSummary("Nút 'Làm mới' đối tác: tra cứu MST qua tracuu_mst_v26 (tên chính thức, địa chỉ, trạng thái, rủi ro) — trừ 1 lượt mỗi lần");

// ---------- Chỉnh sửa thủ công (Human-in-the-loop) ----------
// Mỗi thao tác: sửa danh mục + ghi khóa / quy tắc / nhật ký có cấu trúc; bản trước vào lịch sử (hoàn tác được).
// Lần tạo lại sau: CatalogMemory áp lại (giữ mã, tên, nhóm, gộp / tách) + PreferenceDigest đưa thói quen vào prompt.
var edits = api.MapGroup("/{mst}/edits").WithTags("Chỉnh sửa danh mục");

edits.MapPost("/merge-products", (string mst, MergeProductsReq r, HttpContext h, ICatalogStore st, CancellationToken ct) =>
    EditApi.Run(mst, h, st, s => CatalogEditor.MergeProducts(s, r.Codes ?? new(), r.NewName, r.TargetCategory), ct))
    .WithSummary("Gộp nhiều sản phẩm thành 1 (giữ mã nhỏ nhất; tùy chọn tên mới, nhóm đích)");
edits.MapPost("/split-product", (string mst, SplitProductReq r, HttpContext h, ICatalogStore st, CancellationToken ct) =>
    EditApi.Run(mst, h, st, s => CatalogEditor.SplitProduct(s, r.Code, r.MemberKeys, r.NewName), ct))
    .WithSummary("Tách sản phẩm đã gộp (để chi tiết): memberKeys rỗng = tách hết; lần sau AI không gộp lại");
edits.MapPost("/move-products", (string mst, MoveProductsReq r, HttpContext h, ICatalogStore st, CancellationToken ct) =>
    EditApi.Run(mst, h, st, s => CatalogEditor.MoveProducts(s, r.Codes ?? new(), r.TargetCategory), ct))
    .WithSummary("Chuyển sản phẩm sang nhóm khác (giữ mã)");
edits.MapPost("/rename-product", (string mst, RenameReq r, HttpContext h, ICatalogStore st, CancellationToken ct) =>
    EditApi.Run(mst, h, st, s => CatalogEditor.RenameProduct(s, r.Code, r.Name), ct))
    .WithSummary("Đổi tên sản phẩm (khóa tên: AI lần sau không ghi đè)");
edits.MapPost("/merge-categories", (string mst, MergeCategoriesReq r, HttpContext h, ICatalogStore st, CancellationToken ct) =>
    EditApi.Run(mst, h, st, s => CatalogEditor.MergeCategories(s, r.Sources ?? new(), r.Target, r.NewName, r.Parent), ct))
    .WithSummary("Gộp nhóm: A > B (target) hoặc nhiều nhóm thành nhóm mới (newName, parent)");
edits.MapPost("/rename-category", (string mst, RenameReq r, HttpContext h, ICatalogStore st, CancellationToken ct) =>
    EditApi.Run(mst, h, st, s => CatalogEditor.RenameCategory(s, r.Code, r.Name), ct))
    .WithSummary("Đổi tên nhóm (ghi quy tắc, áp lại khi tạo lại)");
edits.MapPost("/undo", async (string mst, ICatalogStore store, MemoryService mem, CancellationToken ct) =>
{
    if (await store.UndoAsync(PartnerBuilder.NormalizeMst(mst), ct) is not { } u)
        return Results.BadRequest(new { error = "Không còn thao tác nào để hoàn tác." });
    mem.ReindexInBackground(u.snap);
    return Results.Ok(new { undone = u.undone, catalog = u.snap });
})
    .WithSummary("Hoàn tác thao tác / lần tạo gần nhất");
edits.MapGet("/", async (string mst, ICatalogStore store, CancellationToken ct) =>
{
    mst = PartnerBuilder.NormalizeMst(mst);
    if (await store.LoadAsync(mst, ct) is not { } s) return Results.NotFound();
    return Results.Ok(new
    {
        historyCount = await store.HistoryCountAsync(mst, ct),
        edits = s.Edits.AsEnumerable().Reverse().Take(200),
        s.CategoryRules,
        s.KeepApart,
    });
}).WithSummary("Nhật ký chỉnh sửa, quy tắc nhóm, luật để chi tiết, số bản hoàn tác được");
api.MapGet("/{mst}/preferences", async (string mst, ICatalogStore store, MemorySettings ms, CancellationToken ct) =>
    await store.LoadAsync(PartnerBuilder.NormalizeMst(mst), ct) is { } s
        ? Results.Ok(new
        {
            text = ms.Mode.Equals("Digest", StringComparison.OrdinalIgnoreCase)
                ? PreferenceDigest.Build(s) ?? ""
                : string.Join("\n", MemoryUnitBuilder.FromSnapshot(s).OrderByDescending(u => u.At).Select(u => u.Text)),
            edits = s.Edits.Count,
        })
        : Results.NotFound())
   .WithSummary("Thói quen AI đã học từ chỉnh sửa của người dùng (chèn vào prompt ở lần tạo sau)");

// ---------- Bộ nhớ thói quen (Zero-Mem) ----------
var memApi = api.MapGroup("/{mst}/memory").WithTags("Bộ nhớ thói quen");
memApi.MapGet("/", async (string mst, string? q, ICatalogStore store, MemoryService mem, CancellationToken ct) =>
{
    if (await store.LoadAsync(PartnerBuilder.NormalizeMst(mst), ct) is not { } s) return Results.NotFound();
    var (index, warning) = await mem.BuildAsync(s, ct);
    if (string.IsNullOrWhiteSpace(q))
        return Results.Ok(new
        {
            units = index.Units.Count, vectors = index.HasVectors, warning,
            byKind = index.Units.GroupBy(u => u.Kind).ToDictionary(g => g.Key, g => g.Count()),
            items = index.Units.OrderByDescending(u => u.At).Select(u => new { u.Id, u.Kind, u.Text, u.FamilyKey, u.AltFamilies, u.Axes, u.EpisodeId, u.WindowId, u.Entities }),
        });
    var qv = await mem.EmbedQueriesAsync(new[] { q }, ct);
    var hits = index.Retrieve(new MemoryQuery(q), qv?.GetValueOrDefault(q));
    return Results.Ok(new
    {
        query = q, vectors = qv != null, warning,
        hits = hits.Select(x => new { x.Unit.Kind, x.Unit.Text, score = Math.Round(x.Score, 3), graph = Math.Round(x.Graph, 3), hier = Math.Round(x.Hier, 3),
                                      dense = Math.Round(x.Dense, 3), lexical = Math.Round(x.Lexical, 3), x.Route, x.FromClosure, x.Reason }),
    });
}).WithSummary("Đơn vị bộ nhớ của MST; có q = tìm bằng chứng cho 1 tên mặt hàng (điểm từng cách nhìn, đường điều phối, lý do)");
memApi.MapPost("/reindex", async (string mst, ICatalogStore store, MemoryService mem, CancellationToken ct) =>
    await store.LoadAsync(PartnerBuilder.NormalizeMst(mst), ct) is { } s
        ? Results.Ok(new { units = await mem.ReindexAsync(s, ct) })
        : Results.NotFound())
   .WithSummary("Dựng lại bộ nhớ của MST và lưu vào aicat.mem_unit / mem_edge (PostgreSQL)");
// ---------- Mỗi kỳ hạch toán: tra mã cho dòng hóa đơn + duyệt thay đổi tự áp ----------
api.MapPost("/{mst}/map", async (string mst, MapRequest r, ICatalogStore store, MemoryService mem, CancellationToken ct) =>
{
    if (await store.LoadAsync(PartnerBuilder.NormalizeMst(mst), ct) is not { } s) return Results.NotFound(new { error = "Chưa có danh mục cho MST này." });
    var lines = (r.Lines ?? new()).Where(l => !string.IsNullOrWhiteSpace(l.Name)).Take(1000).ToList();
    var groups = lines.Select((l, i) => new ItemGroup
    {
        Id = "L" + i, Key = TextNormalizer.Key(l.Name) + "|" + TextNormalizer.NormalizeUnit(l.Unit), DisplayName = TextNormalizer.CleanDisplay(l.Name),
        Unit = TextNormalizer.NormalizeUnit(l.Unit), Codes = string.IsNullOrWhiteSpace(l.Code) ? new() : new() { l.Code.Trim() },
    }).ToList();
    var (index, _) = await mem.BuildAsync(s, ct);
    var qv = index.HasVectors ? await mem.EmbedQueriesAsync(groups.Select(g => g.DisplayName), ct) : null;
    var mapped = CatalogMapper.MapKnown(s, groups, index, qv);
    return Results.Ok(new
    {
        s.Mst,
        lines = mapped.Select((m, i) => new
        {
            input = lines[i].Name,
            match = m.Type,                                          // alias | name | habit | dormant | unknown
            productCode = m.Product?.Code ?? m.Dormant?.Code,
            productName = m.Product?.Name ?? m.Dormant?.Name,
            confidence = m.Confidence,
            needsReview = m.Type is "habit" or "unknown",
            evidence = m.Evidence?.Text,
            suggestions = m.Type == "unknown" ? CatalogMapper.Suggest(s, lines[i].Name).Select(x => new { x.product.Code, x.product.Name, score = Math.Round(x.score, 2) }) : null,
        }),
    });
}).WithTags("Hạch toán").WithSummary("Tra mã sản phẩm cho các dòng hóa đơn (khớp mã cũ / tên đã biết / thói quen — không gọi AI, không ghi gì)");

var reviews = api.MapGroup("/{mst}/reviews").WithTags("Hạch toán");
reviews.MapGet("/", async (string mst, string? status, ICatalogStore store, CancellationToken ct) =>
{
    if (await store.LoadAsync(PartnerBuilder.NormalizeMst(mst), ct) is not { } s) return Results.NotFound();
    var st = string.IsNullOrWhiteSpace(status) ? "pending" : status;
    var items = s.Reviews.Where(x => st == "all" || x.Status == st).OrderByDescending(x => x.At).Take(500).ToList();
    return Results.Ok(new { pending = s.Reviews.Count(x => x.Status == "pending"), items, runs = s.MappingRuns.AsEnumerable().Reverse().Take(20), s.UpdatedAt, s.UpdateKind });
}).WithSummary("Thay đổi hệ thống tự áp (theo thói quen / AI) — status = pending (mặc định) | accepted | rejected | all; kèm thống kê các lần cập nhật");
reviews.MapPost("/decide", (string mst, ReviewDecideReq r, HttpContext h, ICatalogStore st, CancellationToken ct) =>
    EditApi.Run(mst, h, st, s => CatalogEditor.DecideReviews(s, r.Ids ?? new(), r.Accept, h.Request.Headers["X-User"].FirstOrDefault()), ct))
    .WithSummary("Đồng ý / không đồng ý (accept=false: tách mặt hàng ra + ghi luật để riêng, lần sau không gộp như vậy)");
edits.MapPost("/approve", (string mst, CodesReq r, HttpContext h, ICatalogStore st, CancellationToken ct) =>
    EditApi.Run(mst, h, st, s => CatalogEditor.ApproveProducts(s, r.Codes ?? new(), h.Request.Headers["X-User"].FirstOrDefault()), ct))
    .WithSummary("Duyệt sản phẩm: khóa tên + nhóm như hiện tại (lần sau giữ nguyên), đồng ý các mục tự áp đang chờ của sản phẩm");

app.MapPost("/api/memory/nightly", async (MemoryNightlyJob job, CancellationToken ct) => Results.Ok(new { message = await job.RunOnceAsync(ct) }))
   .WithTags("Bộ nhớ thói quen").WithSummary("Chạy ngay job đêm (dựng lại bộ nhớ mọi MST)");

// ---------------- Master Data từ hóa đơn (docs/05_master-data.md) — cần Storage:Provider = Postgres ----------------
var md = app.MapGroup("/api/masterdata").WithTags("Master Data");
IResult NoPg() => Results.Problem("Master Data cần Storage:Provider = Postgres.", statusCode: 501);
md.MapPost("/{mst}/build", async (string mst, DateOnly? from, DateOnly? to, IServiceProvider sp, CancellationToken ct) =>
{
    if (sp.GetService<MasterDataService>() is not { } svc) return NoPg();
    var r = await svc.BuildAsync(PartnerBuilder.NormalizeMst(mst), from, to, ct);
    return Results.Ok(new { report = r.Report, months = r.Periods.Where(p => p.Kind == "thang"), quarters = r.Periods.Where(p => p.Kind == "quy") });
}).WithSummary("Dựng lại Master Data của MST từ hóa đơn đã lưu (không gọi nguồn / AI). from, to: yyyy-MM-dd (trống = mọi HĐ đã lưu)");
md.MapGet("/{mst}", async (string mst, IServiceProvider sp, CancellationToken ct) =>
    sp.GetService<MasterDataService>() is not { } svc ? NoPg()
    : await svc.Store.GetReportAsync(PartnerBuilder.NormalizeMst(mst), ct) is { } rep ? Results.Ok(rep) : Results.NotFound(new { error = "Chưa dựng master data cho MST này — gọi POST /build." }))
    .WithSummary("Báo cáo lần dựng gần nhất: phạm vi ngày, độ phủ từng nguồn, số cờ chất lượng, ghi chú");
md.MapGet("/{mst}/periods", async (string mst, string? kind, IServiceProvider sp, CancellationToken ct) =>
    sp.GetService<MasterDataService>() is not { } svc ? NoPg()
    : Results.Ok(await svc.Store.GetPeriodsAsync(PartnerBuilder.NormalizeMst(mst), kind is "quy" ? "quy" : "thang", ct)))
    .WithSummary("Chỉ tiêu chung theo kỳ (kind = thang | quy): bán ra / mua vào theo thuế suất, loại hàng, điều chỉnh, rủi ro thanh toán…");
md.MapGet("/{mst}/lines", async (string mst, string? period, string? direction, string? taxCategory, string? flag, string? status, string? productCode,
                                 string? q, int? skip, int? take, IServiceProvider sp, CancellationToken ct) =>
{
    if (sp.GetService<MasterDataService>() is not { } svc) return NoPg();
    var (total, items) = await svc.Store.GetLinesAsync(PartnerBuilder.NormalizeMst(mst),
        new Catalog.Storage.MdLineFilter(period, direction, taxCategory, flag, status, productCode, q, skip ?? 0, take ?? 200), ct);
    return Results.Ok(new { total, items });
}).WithSummary("Dòng master data (truy ngược tới hóa đơn): lọc theo kỳ (2026-10 hoặc 2026-Q4), chiều In/Out, nhóm thuế suất, cờ, trạng thái, mã SP, từ khóa");

md.MapPost("/{mst}/fetch", (string mst, CatalogJobRequest req, JobStore jobs, JobQueue queue, IServiceProvider sp) =>
{
    if (sp.GetService<MasterDataService>() is null) return NoPg();
    req.Mst = PartnerBuilder.NormalizeMst(mst);
    if (req.Mst.Length < 10) return Results.BadRequest(new { error = "MST không hợp lệ." });
    if (req.From is { } f && req.To is { } t && (f > t || t.DayNumber - f.DayNumber > 366))
        return Results.BadRequest(new { error = "Khoảng ngày không hợp lệ (from ≤ to, tối đa 1 năm)." });
    if (jobs.Active(req.Mst) is { } running)
        return Results.Accepted($"/api/catalog/jobs/{running.Id}", new { jobId = running.Id, state = running.State, reused = true });
    req.Mode = "masterdata";
    var job = jobs.Create(req);
    queue.Enqueue(job);
    return Results.Accepted($"/api/catalog/jobs/{job.Id}", new { jobId = job.Id, state = job.State, reused = false });
}).WithSummary("Job nền: lấy ĐỦ hóa đơn trong [from, to] (đầu ra WinInvoice + đầu vào HĐĐV kèm chi tiết mọi HĐ) rồi dựng lại Master Data. " +
               "Body giống POST /api/catalog/jobs (winInvoice, tct, includeInput) + from, to (yyyy-MM-dd; trống = từ đầu quý). Xem tiến độ: GET /api/catalog/jobs/{id}");

// Nhãn nghiệp vụ: AI gợi ý theo sản phẩm (mục đích mua vào / nhóm ngành bán ra), kế toán duyệt; "được khấu trừ" do luật code tính.
md.MapPost("/{mst}/labels/suggest", async (string mst, string? aiMode, bool? redo, IServiceProvider sp, AiOptions ai, CancellationToken ct) =>
{
    if (sp.GetService<MasterDataService>() is not { } svc) return NoPg();
    var mode = string.IsNullOrWhiteSpace(aiMode) ? ai.Mode : aiMode;
    ITaxLabeler labeler = mode.Equals("Llm", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(ai.Model) && !string.IsNullOrWhiteSpace(ai.ApiKey)
        ? sp.GetRequiredService<LlmTaxLabeler>() : new HeuristicTaxLabeler();
    var r = await svc.SuggestLabelsAsync(PartnerBuilder.NormalizeMst(mst), labeler, redo == true, new AiContext { Ct = ct });
    return Results.Ok(new { r.Items, r.Suggested, r.Inserted, r.ByValue, r.Engine, r.AiCalls, r.Tokens,
                            months = r.Build.Periods.Where(p => p.Kind == "thang"), report = r.Build.Report });
}).WithSummary("AI gợi ý nhãn cho sản phẩm chưa có nhãn → chờ duyệt; dựng lại master data. aiMode = Llm | Heuristic; redo = true gợi ý lại các nhãn đang chờ");
md.MapGet("/{mst}/labels", async (string mst, string? status, string? kind, IServiceProvider sp, CancellationToken ct) =>
    sp.GetService<MasterDataService>() is not { } svc ? NoPg()
    : Results.Ok(await svc.Store.GetLabelsAsync(PartnerBuilder.NormalizeMst(mst), ct, status, kind)))
    .WithSummary("Danh sách nhãn (status = pending | accepted; kind = purpose | industry), giá trị giao dịch lớn trước");
md.MapPost("/{mst}/labels/decide", async (string mst, LabelDecideReq req, HttpContext h, IServiceProvider sp, CancellationToken ct) =>
{
    if (sp.GetService<MasterDataService>() is not { } svc) return NoPg();
    var (n, err) = await svc.DecideLabelsAsync(PartnerBuilder.NormalizeMst(mst), req.Ids ?? new(), string.IsNullOrWhiteSpace(req.Value) ? null : req.Value.Trim(),
                                               h.Request.Headers["X-User"].FirstOrDefault(), ct);
    return err is null ? Results.Ok(new { updated = n }) : Results.BadRequest(new { error = err });
}).WithSummary("Duyệt nhãn: value trống = đồng ý giữ nhãn AI; có value = sửa nhãn (VD phuc_loi, dich_vu). Sau đó dựng lại master data");

app.Run();

public sealed record MergeProductsReq(List<string>? Codes, string? NewName, string? TargetCategory);
public sealed record SplitProductReq(string Code, List<string>? MemberKeys, string? NewName);
public sealed record MoveProductsReq(List<string>? Codes, string TargetCategory);
public sealed record RenameReq(string Code, string Name);
public sealed record MergeCategoriesReq(List<string>? Sources, string? Target, string? NewName, string? Parent);
public sealed record CodesReq(List<string>? Codes);
public sealed record ReviewDecideReq(List<string>? Ids, bool Accept);
public sealed record MapLine(string Name, string? Code, string? Unit);
public sealed record MapRequest(List<MapLine>? Lines);
public sealed record LabelDecideReq(List<string>? Ids, string? Value);

static class EditApi
{
    public static async Task<IResult> Run(string mst, HttpContext http, ICatalogStore store, Func<CatalogSnapshot, EditEntry> f, CancellationToken ct)
    {
        mst = PartnerBuilder.NormalizeMst(mst);
        var user = http.Request.Headers["X-User"].FirstOrDefault();
        try
        {
            CatalogSnapshot? saved = null;
            var res = await store.UpdateAsync(mst, snap =>
            {
                var e = f(snap);
                saved = snap;
                e.User = string.IsNullOrWhiteSpace(user) ? null : user.Trim();
                return Task.FromResult<object>(new { edit = e, catalog = snap });
            }, ct, keepHistory: true);
            if (res is null) return Results.NotFound(new { error = "Chưa có danh mục cho MST này." });
            if (saved != null) http.RequestServices.GetService<MemoryService>()?.ReindexInBackground(saved);
            return Results.Ok(res);
        }
        catch (EditException ex) { return Results.BadRequest(new { error = ex.Message }); }
    }
}
