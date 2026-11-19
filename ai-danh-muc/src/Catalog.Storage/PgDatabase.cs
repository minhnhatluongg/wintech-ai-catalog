using System.Globalization;
using System.Reflection;
using Npgsql;

namespace Catalog.Storage;

/// <summary>Cấu hình lưu trữ (section "Storage"). Provider = Json (file, dev) | Postgres (UAT / production).</summary>
public sealed class StorageOptions
{
    public string Provider { get; set; } = "Json";
    /// <summary>Thư mục dữ liệu khi dùng Json (tương đối với thư mục project API).</summary>
    public string Path { get; set; } = "App_Data";
    /// <summary>Npgsql: Host=…;Port=5432;Database=…;Username=…;Password=… — nên đặt qua biến môi trường Storage__ConnectionString hoặc file.</summary>
    public string ConnectionString { get; set; } = "";
    /// <summary>File chứa connection string (dùng khi ConnectionString trống), VD ../../AI_agent/pg_uat.txt.</summary>
    public string ConnectionStringFile { get; set; } = "";
    /// <summary>Số phiên bản danh mục giữ lại để hoàn tác.</summary>
    public int MaxHistory { get; set; } = 30;
    /// <summary>MST chưa có trong PostgreSQL nhưng có file JSON cũ trong App_Data/catalogs → nhập 1 lần.</summary>
    public bool ImportJsonOnFirstLoad { get; set; } = true;

    public bool UsePostgres => Provider.Equals("Postgres", StringComparison.OrdinalIgnoreCase) && ConnectionString.Length > 0;

    public void LoadConnectionString(string baseDir)
    {
        if (!string.IsNullOrWhiteSpace(ConnectionString) || string.IsNullOrWhiteSpace(ConnectionStringFile)) return;
        var f = System.IO.Path.IsPathRooted(ConnectionStringFile) ? ConnectionStringFile : System.IO.Path.GetFullPath(System.IO.Path.Combine(baseDir, ConnectionStringFile));
        if (File.Exists(f)) ConnectionString = File.ReadAllText(f).Trim();
    }
}

/// <summary>Nguồn kết nối PostgreSQL + migrate schema aicat khi khởi động.</summary>
public sealed class PgDatabase : IAsyncDisposable
{
    readonly NpgsqlDataSource _ds;
    public string VectorType { get; private set; } = "vector";
    public string? PgVectorVersion { get; private set; }
    public string? ServerVersion { get; private set; }
    public string Target { get; }

    public PgDatabase(string connectionString)
    {
        var b = new NpgsqlConnectionStringBuilder(connectionString);
        Target = $"{b.Host}:{b.Port}/{b.Database}";     // không lộ mật khẩu
        _ds = new NpgsqlDataSourceBuilder(connectionString).Build();
    }

    public ValueTask<NpgsqlConnection> OpenAsync(CancellationToken ct) => _ds.OpenConnectionAsync(ct);

    /// <summary>Tạo / cập nhật schema aicat (idempotent). Trả về mô tả ngắn.</summary>
    public async Task<string> MigrateAsync(CancellationToken ct)
    {
        await using var c = await OpenAsync(ct);
        ServerVersion = c.PostgreSqlVersion.ToString();
        await using (var cmd = new NpgsqlCommand("SELECT extversion FROM pg_extension WHERE extname = 'vector'", c))
            PgVectorVersion = (string?)await cmd.ExecuteScalarAsync(ct);
        if (PgVectorVersion is null)
        {
            await using var create = new NpgsqlCommand("CREATE EXTENSION IF NOT EXISTS vector", c);
            await create.ExecuteNonQueryAsync(ct);
            await using var again = new NpgsqlCommand("SELECT extversion FROM pg_extension WHERE extname = 'vector'", c);
            PgVectorVersion = (string?)await again.ExecuteScalarAsync(ct);
        }
        VectorType = Version.TryParse(PgVectorVersion, out var v) && v >= new Version(0, 7) ? "halfvec" : "vector";

        // Bảng đã tạo trước đó thì giữ đúng kiểu cũ.
        await using (var cmd = new NpgsqlCommand(
            "SELECT format_type(atttypid, atttypmod) FROM pg_attribute WHERE attrelid = to_regclass('aicat.embedding') AND attname = 'embedding'", c))
            if (await cmd.ExecuteScalarAsync(ct) is string existing) VectorType = existing.StartsWith("halfvec") ? "halfvec" : "vector";

        var asm = Assembly.GetExecutingAssembly();
        var name = asm.GetManifestResourceNames().Single(n => n.EndsWith("001_init.sql"));
        string sql;
        using (var s = new StreamReader(asm.GetManifestResourceStream(name)!)) sql = await s.ReadToEndAsync(ct);
        sql = sql.Replace("{{VEC}}", VectorType);
        await using (var cmd = new NpgsqlCommand(sql, c)) await cmd.ExecuteNonQueryAsync(ct);

        // v2: bỏ cố định 1024 chiều (để dùng model embedding bất kỳ của Nexa); chỉ mục HNSW riêng cho vector 1024 chiều.
        var ops = VectorType == "halfvec" ? "halfvec_cosine_ops" : "vector_cosine_ops";
        bool v2;
        await using (var cmd = new NpgsqlCommand("SELECT EXISTS (SELECT 1 FROM aicat.schema_version WHERE version = 2)", c))
            v2 = (bool)(await cmd.ExecuteScalarAsync(ct))!;
        var steps = new List<string>();
        if (!v2)
            steps.AddRange(new[]
            {
                "DROP INDEX IF EXISTS aicat.ix_embedding_hnsw",
                "DROP INDEX IF EXISTS aicat.ix_mem_unit_hnsw",
                $"ALTER TABLE aicat.embedding ALTER COLUMN embedding TYPE {VectorType}",
                $"ALTER TABLE aicat.mem_unit ALTER COLUMN embedding TYPE {VectorType}",
                "ALTER TABLE aicat.embedding ADD COLUMN IF NOT EXISTS dim int",
                "ALTER TABLE aicat.mem_unit ADD COLUMN IF NOT EXISTS dim int",
                "INSERT INTO aicat.schema_version (version, note) VALUES (2, 'vector không cố định số chiều + cột dim') ON CONFLICT DO NOTHING",
            });
        steps.Add($"CREATE INDEX IF NOT EXISTS ix_embedding_hnsw_1024 ON aicat.embedding USING hnsw ((embedding::{VectorType}(1024)) {ops}) WHERE dim = 1024");
        steps.Add($"CREATE INDEX IF NOT EXISTS ix_mem_unit_hnsw_1024 ON aicat.mem_unit USING hnsw ((embedding::{VectorType}(1024)) {ops}) WHERE dim = 1024");
        foreach (var st in steps)
        {
            await using var cmd = new NpgsqlCommand(st, c);
            await cmd.ExecuteNonQueryAsync(ct);
        }

        // v3: Master Data (field thuế của hóa đơn + bảng md_*).
        var v3 = asm.GetManifestResourceNames().Single(n => n.EndsWith("002_master_data.sql"));
        using (var s = new StreamReader(asm.GetManifestResourceStream(v3)!)) sql = await s.ReadToEndAsync(ct);
        await using (var cmd = new NpgsqlCommand(sql, c)) await cmd.ExecuteNonQueryAsync(ct);
        return $"PostgreSQL {ServerVersion} · pgvector {PgVectorVersion} · kiểu {VectorType} · {Target}";
    }

    public static string VectorLiteral(float[] v) =>
        "[" + string.Join(",", v.Select(x => x.ToString("G7", CultureInfo.InvariantCulture))) + "]";

    public static float[] ParseVector(string s) =>
        s.Trim('[', ']', ' ').Split(',', StringSplitOptions.RemoveEmptyEntries).Select(x => float.Parse(x, CultureInfo.InvariantCulture)).ToArray();

    public ValueTask DisposeAsync() => _ds.DisposeAsync();
}
