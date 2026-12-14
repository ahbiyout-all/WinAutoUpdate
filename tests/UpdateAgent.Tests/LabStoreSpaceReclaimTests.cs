using Microsoft.Data.Sqlite;
using UpdateAgent.LabManager.Storage;

namespace UpdateAgent.Tests;

/// <summary>
/// 보존 정리로 행을 지운 뒤 SQLite 파일 공간을 회수하는 규칙을 고정한다.
/// 회수하지 않으면 DB 파일이 한 번 커진 크기로 영원히 남는다.
/// </summary>
public sealed class LabStoreSpaceReclaimTests : IDisposable
{
    private readonly string _root;
    private readonly string _dbPath;

    public LabStoreSpaceReclaimTests()
    {
        _root = Path.Combine(
            Path.GetTempPath(), "UpdateAgentLabStoreReclaim", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        _dbPath = Path.Combine(_root, "lab.db");
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch
        {
            // 연결 풀이 파일을 잡고 있으면 정리를 건너뛴다.
        }
    }

    [Fact]
    public async Task ReclaimSpace_VacuumsOnlyWhenFreePagesDominate()
    {
        var store = new LabStore(_dbPath);
        await store.InitializeAsync();

        await using var connection = new SqliteConnection($"Data Source={_dbPath}");
        await connection.OpenAsync();

        async Task<long> ScalarAsync(string sql)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            return Convert.ToInt64(await command.ExecuteScalarAsync() ?? 0L);
        }

        await using (var create = connection.CreateCommand())
        {
            create.CommandText = "CREATE TABLE probe(payload BLOB);";
            await create.ExecuteNonQueryAsync();
        }
        for (var i = 0; i < 128; i++)
        {
            await using var insert = connection.CreateCommand();
            insert.CommandText = "INSERT INTO probe(payload) VALUES (zeroblob(8192));";
            await insert.ExecuteNonQueryAsync();
        }
        var before = await ScalarAsync("PRAGMA page_count;");
        await using (var delete = connection.CreateCommand())
        {
            delete.CommandText = "DELETE FROM probe;";
            await delete.ExecuteNonQueryAsync();
        }
        Assert.True(await ScalarAsync("PRAGMA freelist_count;") > 0);

        Assert.True(await store.TryReclaimSpaceAsync(connection, default, minPages: 0));

        Assert.True(await ScalarAsync("PRAGMA page_count;") < before);
        Assert.Equal(0L, await ScalarAsync("PRAGMA freelist_count;"));
        // 회수할 여유 페이지가 없으면 다시 압축하지 않는다.
        Assert.False(await store.TryReclaimSpaceAsync(connection, default, minPages: 0));
    }
}
