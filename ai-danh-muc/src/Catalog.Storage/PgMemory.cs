using System.Security.Cryptography;
using System.Text;
using Catalog.Core;
using Npgsql;

namespace Catalog.Storage;

/// <summary>Cache vector BGE-M3 trong aicat.embedding (khóa = model + SHA-256 nội dung), dùng chung mọi MST.</summary>
public sealed class PgEmbeddingCache(PgDatabase db) : IEmbeddingCache
{
    static byte[] Hash(string t) => SHA256.HashData(Encoding.UTF8.GetBytes(t));

    public async Task<Dictionary<string, float[]>> GetAsync(string model, IReadOnlyCollection<string> texts, CancellationToken ct)
    {
        var res = new Dictionary<string, float[]>();
        if (texts.Count == 0) return res;
        var byHash = texts.Distinct().ToDictionary(t => Convert.ToHexString(Hash(t)), t => t);
        await using var c = await db.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand("SELECT encode(text_hash, 'hex'), embedding::text FROM aicat.embedding WHERE model = @m AND text_hash = ANY(@h)", c);
        cmd.Parameters.AddWithValue("m", model);
        cmd.Parameters.AddWithValue("h", byHash.Keys.Select(Convert.FromHexString).ToArray());
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            if (byHash.TryGetValue(r.GetString(0).ToUpperInvariant(), out var t)) res[t] = PgDatabase.ParseVector(r.GetString(1));
        return res;
    }

    public async Task PutAsync(string model, IReadOnlyDictionary<string, float[]> vectors, CancellationToken ct)
    {
        if (vectors.Count == 0) return;
        await using var c = await db.OpenAsync(ct);
        foreach (var chunk in vectors.Chunk(100))
        {
            await using var batch = new NpgsqlBatch(c);
            foreach (var (t, v) in chunk)
            {
                var cmd = new NpgsqlBatchCommand($"INSERT INTO aicat.embedding (model, text_hash, text, dim, embedding) VALUES ($1, $2, $3, $4, $5::{db.VectorType}) ON CONFLICT DO NOTHING");
                cmd.Parameters.AddWithValue(model);
                cmd.Parameters.AddWithValue(Hash(t));
                cmd.Parameters.AddWithValue(t);
                cmd.Parameters.AddWithValue(v.Length);
                cmd.Parameters.AddWithValue(PgDatabase.VectorLiteral(v));
                batch.BatchCommands.Add(cmd);
            }
            await batch.ExecuteNonQueryAsync(ct);
        }
    }
}

/// <summary>
/// Lưu bộ nhớ Zero-Mem của 1 MST vào aicat.mem_unit (đơn vị + vector) và aicat.mem_edge (đồ thị thực thể ↔ đơn vị).
/// Dựng lại toàn bộ mỗi lần (vài trăm dòng / MST) — sau mỗi chỉnh sửa, sau mỗi lần tạo danh mục và theo lịch đêm.
/// </summary>
public sealed class PgMemoryRepository(PgDatabase db)
{
    public async Task<int> SaveAsync(string mst, IReadOnlyList<MemoryUnit> units, ITextEmbedder? embedder, CancellationToken ct)
    {
        Dictionary<string, float[]> vec = new();
        if (embedder != null && units.Count > 0)
        {
            var texts = units.Select(Representative).Distinct().ToList();
            var vs = await embedder.EmbedAsync(texts, ct);
            for (int i = 0; i < texts.Count; i++) vec[texts[i]] = vs[i];
        }
        await using var c = await db.OpenAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        foreach (var sql in new[] { "DELETE FROM aicat.mem_edge WHERE mst = @m", "DELETE FROM aicat.mem_unit WHERE mst = @m" })
        {
            await using var del = new NpgsqlCommand(sql, c, tx);
            del.Parameters.AddWithValue("m", mst);
            await del.ExecuteNonQueryAsync(ct);
        }
        foreach (var chunk in units.Chunk(50))
        {
            await using var batch = new NpgsqlBatch(c, tx);
            foreach (var u in chunk)
            {
                var cmd = new NpgsqlBatchCommand(
                    "INSERT INTO aicat.mem_unit (mst, unit_id, kind, text, result_name, result_code, result_path, family_key, axes, sentences, episode_id, window_id, at, username, edit_id, dim, embedding) " +
                    $"VALUES ($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,$12,$13,$14,$15,$16,$17::{db.VectorType})");
                float[]? vv = vec.TryGetValue(Representative(u), out var found) ? found : null;
                foreach (var p in new object?[] { mst, u.Id, u.Kind, u.Text, u.ResultName, u.ResultCode, u.ResultPath, u.FamilyKey, u.Axes.ToArray(), u.Sentences.ToArray(),
                                                   u.EpisodeId, u.WindowId, DateTime.SpecifyKind(u.At, DateTimeKind.Local).ToUniversalTime(), u.User, u.EditId,
                                                   vv?.Length, vv is null ? null : PgDatabase.VectorLiteral(vv) })
                    cmd.Parameters.Add(new NpgsqlParameter { Value = p ?? DBNull.Value });
                batch.BatchCommands.Add(cmd);
                double sum = Math.Max(1, u.Entities.Count);
                foreach (var e in u.Entities)
                {
                    var ec = new NpgsqlBatchCommand("INSERT INTO aicat.mem_edge (mst, unit_id, entity, weight) VALUES ($1,$2,$3,$4) ON CONFLICT DO NOTHING");
                    ec.Parameters.AddWithValue(mst);
                    ec.Parameters.AddWithValue(u.Id);
                    ec.Parameters.AddWithValue(e);
                    ec.Parameters.AddWithValue((float)(1 / sum));
                    batch.BatchCommands.Add(ec);
                }
            }
            await batch.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct);
        return units.Count;
    }

    static string Representative(MemoryUnit u) => u.ResultName ?? u.Sentences.FirstOrDefault() ?? u.Text;
}
