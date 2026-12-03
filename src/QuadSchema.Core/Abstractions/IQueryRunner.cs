using QuadSchema.Core.Models;

namespace QuadSchema.Core.Abstractions;

/// <summary>
/// Executes a single ad-hoc, read-only query against a specific database platform.
/// Each provider (SqlServer, Db2IBMi, Postgres) implements this interface.
/// </summary>
/// <remarks>
/// Every implementation runs <see cref="Services.QueryGuard"/> with its own
/// <see cref="SqlDialect"/> before execution. Implementations add whatever
/// database-enforced protection their platform supports (the Postgres runner
/// uses a read-only transaction and a single-statement protocol message; DB2
/// for IBM i cannot use a read-only transaction without journaling every
/// referenced object). The guard is a defense-in-depth layer, not a
/// replacement for a database account with read-only permissions.
/// </remarks>
public interface IQueryRunner : IDisposable
{
    string Platform { get; }

    Task<bool> ConnectAsync(string connectionString, CancellationToken ct = default);
    Task DisconnectAsync();

    /// <summary>
    /// Executes <paramref name="sql"/> and materializes up to
    /// <see cref="QueryRunnerOptions.MaxRows"/> rows into a
    /// <see cref="QueryResult"/>.
    /// </summary>
    /// <exception cref="QueryRejectedException">
    /// Thrown when the string guard rejects the query before execution.
    /// </exception>
    Task<QueryResult> ExecuteAsync(string sql, QueryRunnerOptions options, CancellationToken ct = default);
}
