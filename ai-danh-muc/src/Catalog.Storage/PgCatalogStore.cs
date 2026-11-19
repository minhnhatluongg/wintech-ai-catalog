using System.Text.Encodings.Web;
using System.Text.Json;
using Catalog.Core;
using Npgsql;
using NpgsqlTypes;

namespace Catalog.Storage;

/// <summary>
/// Danh mục trong PostgreSQL: aicat.catalog_version (mỗi lần tạo / sửa / hoàn tác = 1 phiên bản, bản lớn nhất là hiện tại)
/// + aicat.edit_event (nhật ký chỉnh sửa, chỉ thêm). Khóa theo MST bằng pg_advisory_xact_lock.
/// </summary>
public sealed class PgCatalogStore(PgDatabase db, StorageOptions opt, string jsonDir) : ICatalogStore
{
    public string Name => "postgres";
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    static async Task LockAsync(NpgsqlConnection c, NpgsqlTransaction tx, string mst, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("SELECT pg_advisory_xact_lock(hashtext('aicat:' || @m))", c, tx);
        cmd.Parameters.AddWithValue("m", mst);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    static async Task<(int version, CatalogSnapshot snap)?> CurrentAsync(NpgsqlConnection c, NpgsqlTransaction? tx, string mst, CancellationToken ct, int offset = 0)
    {
        await using var cmd = new NpgsqlCommand("SELECT version, data::text FROM aicat.catalog_version WHERE mst = @m ORDER BY version DESC LIMIT 1 OFFSET @o", c, tx);
        cmd.Parameters.AddWithValue("m", mst);
        cmd.Parameters.AddWithValue("o", offset);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) return null;
        var snap = JsonSerializer.Deserialize<CatalogSnapshot>(r.GetString(1), Json)!;
        return (r.GetInt32(0), snap);
    }

    static async Task InsertVersionAsync(NpgsqlConnection c, NpgsqlTransaction tx, CatalogSnapshot s, int version, string reason, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(
            "INSERT INTO aicat.catalog_version (mst, version, reason, products, categories, partners, data) VALUES (@m, @v, @r, @p, @c, @pa, @d)", c, tx);
        cmd.Parameters.AddWithValue("m", s.Mst);
        cmd.Parameters.AddWithValue("v", version);
        cmd.Parameters.AddWithValue("r", reason);
        cmd.Parameters.AddWithValue("p", s.Stats.Products);
        cmd.Parameters.AddWithValue("c", s.Stats.Categories);
        cmd.Parameters.AddWithValue("pa", s.Partners.Count);
        cmd.Parameters.Add(new NpgsqlParameter("d", NpgsqlDbType.Jsonb) { Value = JsonSerializer.Serialize(s, Json) });
        await cmd.ExecuteNonQueryAsync(ct);
    }

    static async Task UpdateVersionAsync(NpgsqlConnection c, NpgsqlTransaction tx, CatalogSnapshot s, int version, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(
            "UPDATE aicat.catalog_version SET data = @d, products = @p, categories = @c, partners = @pa WHERE mst = @m AND version = @v", c, tx);
        cmd.Parameters.AddWithValue("m", s.Mst);
        cmd.Parameters.AddWithValue("v", version);
        cmd.Parameters.AddWithValue("p", s.Stats.Products);
        cmd.Parameters.AddWithValue("c", s.Stats.Categories);
        cmd.Parameters.AddWithValue("pa", s.Partners.Count);
        cmd.Parameters.Add(new NpgsqlParameter("d", NpgsqlDbType.Jsonb) { Value = JsonSerializer.Serialize(s, Json) });
        await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <summary>Ghi các thao tác chỉnh sửa chưa có vào aicat.edit_event (trùng Id thì bỏ qua).</summary>
    static async Task InsertEditsAsync(NpgsqlConnection c, NpgsqlTransaction tx, CatalogSnapshot s, IEnumerable<EditEntry> edits, CancellationToken ct)
    {
        EditIds.EnsureIds(s);
        var list = edits.ToList();
        foreach (var chunk in list.Chunk(200))
        {
            await using var batch = new NpgsqlBatch(c, tx);
            foreach (var e in chunk)
            {
                var cmd = new NpgsqlBatchCommand(
                    "INSERT INTO aicat.edit_event (id, mst, at, username, op, action, detail, payload) VALUES ($1, $2, $3, $4, $5, $6, $7, $8) ON CONFLICT (id) DO NOTHING");
                cmd.Parameters.AddWithValue(e.Id);
                cmd.Parameters.AddWithValue(s.Mst);
                cmd.Parameters.AddWithValue(DateTime.SpecifyKind(e.At, DateTimeKind.Local).ToUniversalTime());
                cmd.Parameters.AddWithValue((object?)e.User ?? DBNull.Value);
                cmd.Parameters.AddWithValue(e.Op);
                cmd.Parameters.AddWithValue(e.Action);
                cmd.Parameters.AddWithValue(e.Detail);
                cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Jsonb, Value = JsonSerializer.Serialize(e, Json) });
                batch.BatchCommands.Add(cmd);
            }
            await batch.ExecuteNonQueryAsync(ct);
        }
    }

    async Task PruneAsync(NpgsqlConnection c, NpgsqlTransaction tx, string mst, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(
            "DELETE FROM aicat.catalog_version WHERE mst = @m AND version <= (SELECT max(version) FROM aicat.catalog_version WHERE mst = @m) - @n", c, tx);
        cmd.Parameters.AddWithValue("m", mst);
        cmd.Parameters.AddWithValue("n", Math.Max(1, opt.MaxHistory));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<CatalogSnapshot?> LoadAsync(string mst, CancellationToken ct)
    {
        await using var c = await db.OpenAsync(ct);
        if (await CurrentAsync(c, null, mst, ct) is { } cur) return cur.snap;
        return await ImportJsonAsync(c, mst, ct);
    }

    /// <summary>MST chưa có trong PostgreSQL nhưng có file JSON cũ → nhập làm phiên bản 1.</summary>
    async Task<CatalogSnapshot?> ImportJsonAsync(NpgsqlConnection c, string mst, CancellationToken ct)
    {
        if (!opt.ImportJsonOnFirstLoad) return null;
        var f = Path.Combine(jsonDir, new string(mst.Where(ch => char.IsDigit(ch) || ch == '-').ToArray()) + ".json");
        if (!File.Exists(f)) return null;
        CatalogSnapshot? snap;
        await using (var fs = File.OpenRead(f)) snap = await JsonSerializer.DeserializeAsync<CatalogSnapshot>(fs, Json, ct);
        if (snap is null) return null;
        await using var tx = await c.BeginTransactionAsync(ct);
        await LockAsync(c, tx, mst, ct);
        if (await CurrentAsync(c, tx, mst, ct) is { } raced) { await tx.CommitAsync(ct); return raced.snap; }
        EditIds.EnsureIds(snap);
        await InsertVersionAsync(c, tx, snap, 1, "import", ct);
        await InsertEditsAsync(c, tx, snap, snap.Edits, ct);
        await tx.CommitAsync(ct);
        return snap;
    }

    public async Task SaveAsync(CatalogSnapshot snap, CancellationToken ct, string reason = "generate")
    {
        await using var c = await db.OpenAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        await LockAsync(c, tx, snap.Mst, ct);
        var cur = await CurrentAsync(c, tx, snap.Mst, ct);
        EditIds.EnsureIds(snap);
        await InsertVersionAsync(c, tx, snap, (cur?.version ?? 0) + 1, reason, ct);
        await InsertEditsAsync(c, tx, snap, snap.Edits, ct);
        await PruneAsync(c, tx, snap.Mst, ct);
        await tx.CommitAsync(ct);
    }

    public async Task<T?> UpdateAsync<T>(string mst, Func<CatalogSnapshot, Task<T>> change, CancellationToken ct, bool keepHistory = false) where T : class
    {
        await using var c = await db.OpenAsync(ct);
        if (await CurrentAsync(c, null, mst, ct) is null && await ImportJsonAsync(c, mst, ct) is null) return null;
        await using var tx = await c.BeginTransactionAsync(ct);
        await LockAsync(c, tx, mst, ct);
        if (await CurrentAsync(c, tx, mst, ct) is not { } cur) return null;
        var snap = cur.snap;
        EditIds.EnsureIds(snap);
        int before = snap.Edits.Count;
        var lastId = snap.Edits.LastOrDefault()?.Id;
        var r = await change(snap);                     // lỗi → không commit
        if (keepHistory) await InsertVersionAsync(c, tx, snap, cur.version + 1, "edit", ct);
        else await UpdateVersionAsync(c, tx, snap, cur.version, ct);
        int start = lastId is null ? 0 : snap.Edits.FindIndex(e => e.Id == lastId) + 1;
        await InsertEditsAsync(c, tx, snap, snap.Edits.Skip(Math.Max(0, Math.Min(start, before))), ct);
        await PruneAsync(c, tx, mst, ct);
        await tx.CommitAsync(ct);
        return r;
    }

    public async Task<IReadOnlyList<string>> ListMstAsync(CancellationToken ct)
    {
        var res = new List<string>();
        await using var c = await db.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand("SELECT DISTINCT mst FROM aicat.catalog_version ORDER BY mst", c);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) res.Add(r.GetString(0));
        return res;
    }

    public async Task<int> HistoryCountAsync(string mst, CancellationToken ct)
    {
        await using var c = await db.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand("SELECT greatest(count(*) - 1, 0) FROM aicat.catalog_version WHERE mst = @m", c);
        cmd.Parameters.AddWithValue("m", mst);
        return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct));
    }

    public async Task<(CatalogSnapshot snap, string undone)?> UndoAsync(string mst, CancellationToken ct)
    {
        await using var c = await db.OpenAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        await LockAsync(c, tx, mst, ct);
        if (await CurrentAsync(c, tx, mst, ct) is not { } cur || await CurrentAsync(c, tx, mst, ct, offset: 1) is not { } prev) return null;
        var lastEdit = cur.snap.Edits.LastOrDefault(e => e.Op != "undo");      // thao tác thật gần nhất (bỏ qua bản ghi hoàn tác)
        var sysAt = cur.snap.UpdatedAt ?? cur.snap.GeneratedAt;
        bool wasEdit = lastEdit != null && lastEdit.At >= sysAt;
        var undone = wasEdit ? $"{lastEdit!.Action}: {lastEdit.Detail}"
            : cur.snap.UpdateKind == "incremental" ? $"Cập nhật hóa đơn mới lúc {sysAt:dd/MM/yyyy HH:mm}" : $"Tạo danh mục lúc {cur.snap.GeneratedAt:dd/MM/yyyy HH:mm}";
        var restored = prev.snap;
        var entry = new EditEntry { Id = Guid.NewGuid().ToString("N"), At = DateTime.Now, Op = "undo", Action = "Hoàn tác", Detail = undone, UndoneId = wasEdit ? lastEdit!.Id : null };
        restored.Edits.Add(entry);
        await using (var del = new NpgsqlCommand("DELETE FROM aicat.catalog_version WHERE mst = @m AND version = @v", c, tx))
        {
            del.Parameters.AddWithValue("m", mst);
            del.Parameters.AddWithValue("v", cur.version);
            await del.ExecuteNonQueryAsync(ct);
        }
        await UpdateVersionAsync(c, tx, restored, prev.version, ct);
        if (wasEdit)
        {
            await using var mark = new NpgsqlCommand("UPDATE aicat.edit_event SET undone_at = now() WHERE id = @id", c, tx);
            mark.Parameters.AddWithValue("id", lastEdit!.Id);
            await mark.ExecuteNonQueryAsync(ct);
        }
        await InsertEditsAsync(c, tx, restored, new[] { entry }, ct);
        await tx.CommitAsync(ct);
        return (restored, undone);
    }
}
