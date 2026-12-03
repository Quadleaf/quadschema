using QuadSchema.Core.Models;

namespace QuadSchema.Core.Abstractions;

/// <summary>
/// Reads schema metadata from a specific database platform.
/// Each provider (SqlServer, Db2IBMi, Postgres) implements this interface.
/// </summary>
public interface ISchemaReader : IDisposable
{
    string Platform { get; }

    Task<bool> ConnectAsync(string connectionString, CancellationToken ct = default);
    Task DisconnectAsync();

    Task<List<string>> GetSchemasAsync(CancellationToken ct = default);
    Task<List<TableSchema>> GetTablesAsync(SchemaReaderOptions options, CancellationToken ct = default);
    Task<List<ViewSchema>> GetViewsAsync(SchemaReaderOptions options, CancellationToken ct = default);
    Task<List<RelationshipSchema>> GetRelationshipsAsync(SchemaReaderOptions options, CancellationToken ct = default);
}
