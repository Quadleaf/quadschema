using System.Data;
using System.Data.Common;
using System.Diagnostics;
using IBM.Data.Db2;
using QuadSchema.Core.Abstractions;
using QuadSchema.Core.Mapping;
using QuadSchema.Core.Models;

namespace QuadSchema.Provider.Db2IBMi;

/// <summary>
/// Executes ad-hoc, read-only queries against DB2 for IBM i.
/// </summary>
/// <remarks>
/// The only QuadSchema-side safety layer is
/// <see cref="QuadSchema.Core.Services.QueryGuard"/>, which runs before the
/// query is sent to the database. It is best effort: user-defined functions
/// and IBM-supplied services not on its denylist can still have side effects
/// inside a SELECT. Connect with a user profile that has read-only (*USE)
/// authority to the objects you query. We deliberately do not wrap
/// execution in <c>BEGIN TRANSACTION</c> / <c>SET TRANSACTION READ ONLY</c>:
/// on IBM i, transactions require commitment control, which requires every
/// referenced object to be journaled. System catalog views (QSYS2.*) are not
/// journaled, so a transaction wrap would block legitimate catalog reads with
/// SQL0525N bind-time errors.
///
/// The command construction below intentionally mirrors
/// <see cref="Db2IBMiSchemaReader"/> exactly — same 2-arg <c>DB2Command</c>
/// constructor, no CommandTimeout property touched. Touching either of those
/// can switch the IBM driver onto a different internal DRDA package which may
/// not be bound on the server.
/// </remarks>
public class Db2IBMiQueryRunner : IQueryRunner
{
    private DB2Connection? _connection;

    public string Platform => "Db2IBMi";

    public async Task<bool> ConnectAsync(string connectionString, CancellationToken ct = default)
    {
        _connection = new DB2Connection(connectionString);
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
        if (options.RunStringGuard)
            Core.Services.QueryGuard.Validate(sql, SqlDialect.Db2IBMi);

        if (_connection is null || _connection.State != ConnectionState.Open)
            throw new InvalidOperationException("Not connected. Call ConnectAsync first.");

        var stopwatch = Stopwatch.StartNew();

        await using var cmd = new DB2Command(sql, _connection);

        await using var reader = await cmd.ExecuteReaderAsync(ct);

        var columns = ReadColumnSchema(reader, options.IncludeNormalizedType);
        var rows = await ReadRowsAsync(reader, columns.Count, options.MaxRows, ct);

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
                column.NormalizedType = NormalizedTypeMapper.Normalize("Db2IBMi", nativeType);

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
                // DB2 string fields are blank-padded; trim trailing whitespace for cleaner output.
                if (value is string s) value = s.TrimEnd();
                row.Add(value);
            }
            rows.Add(row);
        }

        return (rows, truncated);
    }
}
