using QuadSchema.Core.Abstractions;
using QuadSchema.Core.Models;

namespace QuadSchema.Core.Services;

/// <summary>
/// Domain service that orchestrates schema reading and export.
/// The reader (ISchemaReader) and exporter (ISchemaExporter) are injected —
/// this service does not know which database or output format it is working with.
/// </summary>
public class SchemaExportService
{
    private readonly ISchemaReader _reader;
    private readonly ISchemaExporter _exporter;

    public SchemaExportService(ISchemaReader reader, ISchemaExporter exporter)
    {
        _reader = reader;
        _exporter = exporter;
    }

    /// <summary>
    /// Reads the full schema from the connected database and returns the domain aggregate.
    /// </summary>
    public async Task<DatabaseSchema> ReadSchemaAsync(
        string connectionString,
        SchemaReaderOptions options,
        CancellationToken ct = default)
    {
        var connected = await _reader.ConnectAsync(connectionString, ct);
        if (!connected)
            throw new InvalidOperationException("Failed to connect to the database.");

        try
        {
            var tables = await _reader.GetTablesAsync(options, ct);

            var views = options.IncludeViews
                ? await _reader.GetViewsAsync(options, ct)
                : [];

            var relationships = options.IncludeRelationships
                ? await _reader.GetRelationshipsAsync(options, ct)
                : [];

            return new DatabaseSchema
            {
                Metadata = new SchemaMetadata
                {
                    ExportedAt = DateTimeOffset.UtcNow.ToString("o"),
                    SourcePlatform = _reader.Platform,
                    SchemasIncluded = options.Schemas.Count > 0
                        ? options.Schemas
                        : await _reader.GetSchemasAsync(ct),
                },
                Tables = tables,
                Views = views,
                Relationships = relationships,
            };
        }
        finally
        {
            await _reader.DisconnectAsync();
        }
    }

    /// <summary>
    /// Reads the schema and exports it in one step.
    /// </summary>
    public async Task ExportAsync(
        string connectionString,
        SchemaReaderOptions readOptions,
        ExportOptions exportOptions,
        CancellationToken ct = default)
    {
        var schema = await ReadSchemaAsync(connectionString, readOptions, ct);
        await _exporter.ExportAsync(schema, exportOptions, ct);
    }
}
