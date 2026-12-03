using QuadSchema.Core.Models;

namespace QuadSchema.Core.Abstractions;

/// <summary>
/// Exports a DatabaseSchema to a specific output format.
/// </summary>
public interface ISchemaExporter
{
    Task ExportAsync(DatabaseSchema schema, ExportOptions options, CancellationToken ct = default);
}
