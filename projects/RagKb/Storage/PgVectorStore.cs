using Npgsql;
using Pgvector;
using RagKb.Ingestion;

namespace RagKb.Storage;

/// <summary>一条检索结果。Distance 是余弦距离，越小越像。</summary>
public record SearchHit(int ChunkIndex, string Content, double Distance, string Section);

/// <summary>
/// pgvector 存储层。
///
/// 三件事：建表、写入、按相似度检索。
/// 表结构在 EnsureSchemaAsync 里用 IF NOT EXISTS 建 —— 程序自己保证表存在，
/// 不依赖手动跑 SQL，换台机器直接跑就行。
/// </summary>
public sealed class PgVectorStore : IAsyncDisposable
{
    private readonly NpgsqlDataSource _dataSource;

    public PgVectorStore(string connectionString)
    {
        var builder = new NpgsqlDataSourceBuilder(connectionString);

        // 不加这行，Vector 类型的参数会被 Npgsql 当成 unknown type 报错。
        // 它做的事是注册 pgvector 的类型映射（vector ↔ float[]）。
        builder.UseVector();

        _dataSource = builder.Build();
    }

    public async Task EnsureSchemaAsync(CancellationToken ct = default)
    {
        await using var conn = await _dataSource.OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();

        // 维度写死 1024（bge-m3 的输出）。
        // 换 embedding 模型 = 这张表要重建，这是 RAG 里最容易踩的"换模型"代价。
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS chunks (
                id          SERIAL PRIMARY KEY,
                doc_id      TEXT NOT NULL,
                chunk_index INT  NOT NULL,
                content     TEXT NOT NULL,
                section     TEXT NOT NULL DEFAULT '',
                embedding   vector(1024) NOT NULL,
                created_at  TIMESTAMP DEFAULT now()
            );

            -- 旧表没有 section 列时补上。
            -- CREATE TABLE IF NOT EXISTS 只是"表存在就跳过"，不会给已有表加字段。
            ALTER TABLE chunks ADD COLUMN IF NOT EXISTS section TEXT NOT NULL DEFAULT '';

            CREATE UNIQUE INDEX IF NOT EXISTS ux_chunks_doc_idx
                ON chunks (doc_id, chunk_index);
            """;

        await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <summary>
    /// 写入或更新。用 (doc_id, chunk_index) 做冲突键，
    /// 所以重复跑不会产生重复行 —— 文档改了重跑一次就更新了。
    /// </summary>
    public async Task<int> UpsertAsync(
        string docId,
        IReadOnlyList<Chunk> chunks,
        IReadOnlyList<float[]> vectors,
        CancellationToken ct = default)
    {
        if (chunks.Count != vectors.Count)
            throw new ArgumentException(
                $"chunk 数 {chunks.Count} 与向量数 {vectors.Count} 不一致，插入会错位");

        await using var conn = await _dataSource.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        int affected = 0;
        for (int i = 0; i < chunks.Count; i++)
        {
            await using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO chunks (doc_id, chunk_index, content, embedding)
                VALUES ($1, $2, $3, $4)
                ON CONFLICT (doc_id, chunk_index)
                DO UPDATE SET content   = EXCLUDED.content,
                              embedding = EXCLUDED.embedding
                """;

            cmd.Parameters.AddWithValue(docId);
            cmd.Parameters.AddWithValue(chunks[i].Index);
            cmd.Parameters.AddWithValue(chunks[i].Content);
            cmd.Parameters.AddWithValue(new Vector(vectors[i]));

            affected += await cmd.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        return affected;
    }

    /// <summary>
    /// 全量替换一篇文档的向量。
    ///
    /// 为什么不是单纯的 upsert：切分参数一改，段数和每段内容都变了，
    /// upsert 只会覆盖 1..N，超出旧行数的部分会留着 —— 表里就成了新旧混杂。
    /// 所以先删后插，一个事务里完成。
    /// </summary>
    public async Task<int> ReplaceAsync(
        string docId,
        IReadOnlyList<Chunk> chunks,
        IReadOnlyList<float[]> vectors,
        CancellationToken ct = default)
    {
        if (chunks.Count != vectors.Count)
            throw new ArgumentException(
                $"chunk 数 {chunks.Count} 与向量数 {vectors.Count} 不一致，插入会错位");

        await using var conn = await _dataSource.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        // 先删这篇文档的所有旧向量
        await using (var del = conn.CreateCommand())
        {
            del.Transaction = tx;
            del.CommandText = "DELETE FROM chunks WHERE doc_id = $1";
            del.Parameters.AddWithValue(docId);
            await del.ExecuteNonQueryAsync(ct);
        }

        int inserted = 0;
        for (int i = 0; i < chunks.Count; i++)
        {
            await using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO chunks (doc_id, chunk_index, content, section, embedding)
                VALUES ($1, $2, $3, $4, $5)
                """;

            cmd.Parameters.AddWithValue(docId);
            cmd.Parameters.AddWithValue(chunks[i].Index);
            cmd.Parameters.AddWithValue(chunks[i].Content);
            cmd.Parameters.AddWithValue(chunks[i].Section);
            cmd.Parameters.AddWithValue(new Vector(vectors[i]));

            inserted += await cmd.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        return inserted;
    }

    /// <summary>纯向量检索，不做任何后处理。</summary>
    public async Task<IReadOnlyList<SearchHit>> SearchRawAsync(
        float[] queryVector, int take, CancellationToken ct = default)
    {
        await using var conn = await _dataSource.OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();

        // <=> 是余弦距离：0 = 完全相同，1 = 正交。
        // ORDER BY 必须升序 —— 加 DESC 会把最不相关的排到最前面。
        cmd.CommandText = """
            SELECT chunk_index, content, embedding <=> $1 AS distance, section
            FROM chunks
            ORDER BY embedding <=> $1
            LIMIT $2
            """;

        cmd.Parameters.AddWithValue(new Vector(queryVector));
        cmd.Parameters.AddWithValue(take);

        var hits = new List<SearchHit>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            hits.Add(new SearchHit(
                reader.GetInt32(0),
                reader.GetString(1),
                reader.GetDouble(2),
                reader.GetString(3)));
        }

        return hits;
    }

    /// <summary>
    /// 带章节惩罚的检索。
    ///
    /// 为什么在 C# 里做、不写进 SQL：
    ///   1. 惩罚值要反复试（0.03 / 0.05 / 0.08），改配置比改 SQL 快
    ///   2. 章节列表是动态的，拼进 SQL 容易出错
    ///
    /// 为什么多取候选：降权会改变顺序。只取 topK 条候选的话，
    /// 原本排第 8 名的正确段根本没机会被重新排上来。
    /// </summary>
    public async Task<IReadOnlyList<SearchHit>> SearchAsync(
        float[] queryVector,
        int topK = 3,
        IReadOnlyCollection<string>? penalizedSections = null,
        double penalty = 0.0,
        CancellationToken ct = default)
    {
        bool needRerank = penalizedSections is { Count: > 0 } && penalty > 0;

        int take = needRerank ? Math.Max(topK * 3, 15) : topK;
        var candidates = await SearchRawAsync(queryVector, take, ct);

        if (!needRerank)
            return candidates.Take(topK).ToList();

        // 注意：返回的 Distance 仍是原始距离（不加惩罚），
        // 惩罚只影响排序 —— 否则日志里的距离就没法用来判断语义相似度了
        return candidates
            .Select(h => (Hit: h, Score: h.Distance + (penalizedSections!.Contains(h.Section) ? penalty : 0)))
            .OrderBy(x => x.Score)
            .Take(topK)
            .Select(x => x.Hit)
            .ToList();
    }

    public async Task<int> CountAsync(CancellationToken ct = default)
    {
        await using var conn = await _dataSource.OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT count(*) FROM chunks";

        var result = await cmd.ExecuteScalarAsync(ct);
        return Convert.ToInt32(result);
    }

    public ValueTask DisposeAsync() => _dataSource.DisposeAsync();
}
