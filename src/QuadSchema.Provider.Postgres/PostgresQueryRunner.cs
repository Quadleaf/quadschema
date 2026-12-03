using System.Data;
using System.Data.Common;
using System.Diagnostics;
using Npgsql;
using QuadSchema.Core.Abstractions;
using QuadSchema.Core.Mapping;
using QuadSchema.Core.Models;

namespace QuadSchema.Provider.Postgres;

/// <summary>
/// Executes ad-hoc, read-only queries against PostgreSQL.
/// </summary>
/// <remarks>
/// Non-destructive guarantees are layered:
/// <list type="number">
///   <item>
///     <see cref="QuadSchema.Core.Services.QueryGuard"/> runs first with
///     <see cref="SqlDialect.Postgres"/> lexing rules (dollar quotes, E''
///     strings). It rejects anything that is not a single SELECT/WITH/VALUES
///     statement, forbidden keywords, and known side-effecting functions such
///     as <c>dblink_exec</c> or <c>pg_terminate_backend</c>.
///   </item>
///   <item>
///     The statement is sent as a single <see cref="NpgsqlBatchCommand"/>
///     without parameters, which Npgsql sends as one extended-protocol Parse
///     message. The server rejects more than one statement in that message
///     (<c>42601 cannot insert multiple commands into a prepared statement</c>),
///     so a <c>COMMIT</c> smuggled past the string guard cannot end the
///     read-only transaction.
///   </item>
///   <item>
///     Execution happens inside a <c>READ ONLY</c> transaction, and the session
///     default is also read-only (<c>default_transaction_read_only=on</c>), so
///     DML and DDL fail server-side with <c>25006 read_only_sql_transaction</c>.
///     The transaction is always rolled back.
///   </item>
/// </list>
/// Functions that act outside the transaction (e.g. <c>dblink</c> to another
/// connection, <c>pg_terminate_backend</c>) are only covered by the guard's
/// denylist. Use a database role with read-only privileges for a hard
/// boundary.
/// </remarks>
public class PostgresQueryRunner : IQueryRunner
{
    private NpgsqlConnection? _connection;

    public string Platform => "Postgres";

    public async Task<bool> ConnectAsync(string connectionString, CancellationToken ct = default)
    {
        var builder = new NpgsqlConnectionStringBuilder(connectionString);
        // Belt and braces: every transaction on this session defaults to
        // read-only, not just the one ExecuteAsync opens explicitly.
        builder.Options = string.IsNullOrWhiteSpace(builder.Options)
            ? "-c default_transaction_read_only=on"
            : builder.Options + " -c default_transaction_read_only=on";

        _connection = new NpgsqlConnection(builder.ConnectionString);
        await _connection.OpenAsync(ct);
        return _connection.State == ConnectionState.Open;
    }

    public async Task DisconnectAsync()
    {
        if (_connection is not null)
        {
            await _connection.CloseAsync();
            await _connection.DisposeAsync();
            _connection = null;
        }
    }

    public async Task<QueryResult> ExecuteAsync(string sql, QueryRunnerOptions options, CancellationToken ct = default)
    {
        if (_connection is null || _connection.State != ConnectionState.Open)
            throw new InvalidOperationException("Not connected. Call ConnectAsync first.");

        // The guard lexes plain '...' literals without backslash escapes, which
        // is only how the server reads them when standard_conforming_strings
        // is on (the default since PostgreSQL 9.1).
        if (!string.Equals(_connection.PostgresParameters.GetValueOrDefault("standard_conforming_strings"), "on", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("standard_conforming_strings must be 'on' to run ad-hoc queries safely.");

        if (options.RunStringGuard)
            Core.Services.QueryGuard.Validate(sql, SqlDialect.Postgres);

        var stopwatch = Stopwatch.StartNew();

        // Database-enforced read-only boundary. Anything that mutates state
        // (and slipped past the string guard) fails here with SQLSTATE 25006.
        await using var tx = await _connection.BeginTransactionAsync(ct);
        await using (var setReadOnly = new NpgsqlCommand("SET TRANSACTION READ ONLY", _connection, tx))
        {
            await setReadOnly.ExecuteNonQueryAsync(ct);
        }

        // One batch command with no parameters: Npgsql does not rewrite or
        // split the SQL, and the server enforces a single statement.
        await using var batch = new NpgsqlBatch(_connection, tx)
        {
            Timeout = options.TimeoutSeconds,
        };
        batch.BatchCommands.Add(new NpgsqlBatchCommand(sql));

        await using var reader = await batch.ExecuteReaderAsync(ct);

        var columns = ReadColumnSchema(reader, options.IncludeNormalizedType);
        var rows = await ReadRowsAsync(reader, columns.Count, options.MaxRows, ct);

        await reader.CloseAsync();
        // Read-only transaction: nothing to commit, always roll back.
        await tx.RollbackAsync(ct);

        stopwatch.Stop();

        return new QueryResult
        {
            Columns = columns,
            Rows = rows.Rows,
            RowCount = rows.Rows.Count,
            Truncated = rows.Truncated,
            ElapsedMs = stopwatch.ElapsedMilliseconds,
        };
    }

    public void Dispose()
    {
        _connection?.Dispose();
        _connection = null;
    }

    // ── Private helpers ──────────────────────────────────────────────

    private static List<ColumnInfo> ReadColumnSchema(DbDataReader reader, bool includeNormalizedType)
    {
        var schemaTable = reader.GetSchemaTable();
        var columns = new List<ColumnInfo>(reader.FieldCount);

        for (var i = 0; i < reader.FieldCount; i++)
        {
            var name = reader.GetName(i);
            var nativeType = reader.GetDataTypeName(i);
            var nullable = schemaTable?.Rows[i]["AllowDBNull"] is bool b && b;

            var column = new ColumnInfo
            {
                Name = name,
                NativeType = nativeType,
                IsNullable = nullable,
            };

            if (includeNormalizedType)
                column.NormalizedType = NormalizedTypeMapper.Normalize("Postgres", nativeType);

            columns.Add(column);
        }

        return columns;
    }

    private static async Task<(List<List<object?>> Rows, bool Truncated)> ReadRowsAsync(
        DbDataReader reader,
        int columnCount,
        int maxRows,
        CancellationToken ct)
    {
        var rows = new List<List<object?>>();
        var truncated = false;

        while (await reader.ReadAsync(ct))
        {
            if (rows.Count >= maxRows)
            {
                truncated = true;
                break;
            }

            var row = new List<object?>(columnCount);
            for (var i = 0; i < columnCount; i++)
            {
                var value = reader.IsDBNull(i) ? null : reader.GetValue(i);
                row.Add(value);
            }
            rows.Add(row);
        }

        return (rows, truncated);
    }
}
