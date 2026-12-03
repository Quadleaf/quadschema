using Npgsql;
using QuadSchema.Core.Abstractions;
using QuadSchema.Core.Models;

namespace QuadSchema.Provider.Postgres.Tests;

/// <summary>
/// End-to-end checks of the read-only guarantees against a real server.
/// Several tests turn the string guard off on purpose to prove the
/// database-enforced layers hold on their own.
/// </summary>
public class PostgresQueryRunnerTests : IAsyncLifetime
{
    private readonly string _table = "qs_victim_" + Guid.NewGuid().ToString("N")[..12];

    public async Task InitializeAsync()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(PostgresFactAttribute.EnvVar)))
            return;
        await Admin($"CREATE TABLE {_table} (id int primary key, name text); INSERT INTO {_table} VALUES (1, 'a'), (2, 'b'), (3, 'c');");
    }

    public async Task DisposeAsync()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(PostgresFactAttribute.EnvVar)))
            return;
        await Admin($"DROP TABLE IF EXISTS {_table}");
    }

    [PostgresFact]
    public async Task Select_ReturnsRowsAndColumns()
    {
        using var runner = await Connect();
        var result = await runner.ExecuteAsync($"SELECT id, name FROM {_table} ORDER BY id", new QueryRunnerOptions());

        Assert.Equal(["id", "name"], result.Columns.Select(c => c.Name));
        Assert.Equal(3, result.RowCount);
        Assert.False(result.Truncated);
    }

    [PostgresFact]
    public async Task MaxRows_TruncatesResult()
    {
        using var runner = await Connect();
        var result = await runner.ExecuteAsync($"SELECT id FROM {_table}", new QueryRunnerOptions { MaxRows = 2 });

        Assert.Equal(2, result.RowCount);
        Assert.True(result.Truncated);
    }

    [PostgresFact]
    public async Task GuardRejects_QuotedIdentifierCommitBypass()
    {
        using var runner = await Connect();
        var sql = $"SELECT 1 AS \"a'\"; COMMIT; DROP TABLE {_table}; SELECT 'x'";

        var ex = await Assert.ThrowsAsync<QueryRejectedException>(() => runner.ExecuteAsync(sql, new QueryRunnerOptions()));
        Assert.Equal(QueryRejectionReason.MultipleStatements, ex.Reason);
        Assert.True(await TableExists());
    }

    [PostgresFact]
    public async Task WithoutGuard_ServerRejectsMultipleStatements_AndTableSurvives()
    {
        using var runner = await Connect();
        var sql = $"SELECT 1; COMMIT; DROP TABLE {_table}";

        var ex = await Assert.ThrowsAsync<PostgresException>(() => runner.ExecuteAsync(sql, new QueryRunnerOptions { RunStringGuard = false }));
        Assert.Equal(PostgresErrorCodes.SyntaxError, ex.SqlState); // 42601: cannot insert multiple commands
        Assert.True(await TableExists());
    }

    [PostgresFact]
    public async Task WithoutGuard_ReadOnlyTransactionBlocksDataModifyingCte()
    {
        using var runner = await Connect();
        var sql = $"WITH d AS (DELETE FROM {_table} RETURNING *) SELECT count(*) FROM d";

        var ex = await Assert.ThrowsAsync<PostgresException>(() => runner.ExecuteAsync(sql, new QueryRunnerOptions { RunStringGuard = false }));
        Assert.Equal(PostgresErrorCodes.ReadOnlySqlTransaction, ex.SqlState); // 25006
        Assert.Equal(3L, await Scalar($"SELECT count(*) FROM {_table}"));
    }

    [PostgresFact]
    public async Task WithoutGuard_ReadOnlyTransactionBlocksDdl()
    {
        using var runner = await Connect();

        var ex = await Assert.ThrowsAsync<PostgresException>(() =>
            runner.ExecuteAsync($"DROP TABLE {_table}", new QueryRunnerOptions { RunStringGuard = false }));
        Assert.Equal(PostgresErrorCodes.ReadOnlySqlTransaction, ex.SqlState);
        Assert.True(await TableExists());
    }

    [PostgresFact]
    public async Task ConnectionIsReusableAfterRejectedQuery()
    {
        using var runner = await Connect();
        await Assert.ThrowsAsync<PostgresException>(() =>
            runner.ExecuteAsync($"DROP TABLE {_table}", new QueryRunnerOptions { RunStringGuard = false }));

        var result = await runner.ExecuteAsync("SELECT 1", new QueryRunnerOptions());
        Assert.Equal(1, result.RowCount);
    }

    // ── helpers ──────────────────────────────────────────────────────

    private static async Task<PostgresQueryRunner> Connect()
    {
        var runner = new PostgresQueryRunner();
        await runner.ConnectAsync(PostgresFactAttribute.ConnectionString);
        return runner;
    }

    private async Task<bool> TableExists()
        => await Scalar($"SELECT to_regclass('{_table}') IS NOT NULL") is true;

    private static async Task<object?> Scalar(string sql)
    {
        await using var conn = new NpgsqlConnection(PostgresFactAttribute.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        return await cmd.ExecuteScalarAsync();
    }

    private static async Task Admin(string sql)
    {
        await using var conn = new NpgsqlConnection(PostgresFactAttribute.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        await cmd.ExecuteNonQueryAsync();
    }
}
