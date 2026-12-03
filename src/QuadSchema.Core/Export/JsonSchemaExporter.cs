using System.Text.Json;
using System.Text.Json.Serialization;
using QuadSchema.Core.Abstractions;
using QuadSchema.Core.Models;

namespace QuadSchema.Core.Export;

/// <summary>
/// Exports a DatabaseSchema as a JSON file.
/// </summary>
public class JsonSchemaExporter : ISchemaExporter
{
    private static readonly JsonSerializerOptions PrettyOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private static readonly JsonSerializerOptions CompactOptions = new()
    {
        WriteIndented = false,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public async Task ExportAsync(DatabaseSchema schema, ExportOptions options, CancellationToken ct = default)
    {
        var jsonOptions = options.PrettyPrint ? PrettyOptions : CompactOptions;

        if (!string.IsNullOrWhiteSpace(options.OutputDirectory))
        {
            Directory.CreateDirectory(options.OutputDirectory);

            foreach (var schemaName in schema.Metadata.SchemasIncluded)
            {
                var filtered = FilterBySchema(schema, schemaName);
                var filePath = OutputFileNames.Combine(options.OutputDirectory, schemaName, ".json");
                var json = JsonSerializer.Serialize(filtered, jsonOptions);
                await File.WriteAllTextAsync(filePath, json, ct);
            }
        }
        else
        {
            var outputPath = options.OutputPath ?? "schema.json";
            var json = JsonSerializer.Serialize(schema, jsonOptions);
            await File.WriteAllTextAsync(outputPath, json, ct);
        }
    }

    private static DatabaseSchema FilterBySchema(DatabaseSchema source, string schemaName)
    {
        return new DatabaseSchema
        {
            Metadata = new SchemaMetadata
            {
                ExportedAt = source.Metadata.ExportedAt,
                QuadSchemaVersion = source.Metadata.QuadSchemaVersion,
                SourceDatabase = source.Metadata.SourceDatabase,
                SourceServer = source.Metadata.SourceServer,
                SourcePlatform = source.Metadata.SourcePlatform,
                SchemasIncluded = [schemaName],
            },
            Tables = source.Tables
                .Where(t => string.Equals(t.Schema, schemaName, StringComparison.OrdinalIgnoreCase))
                .ToList(),
            Views = source.Views
                .Where(v => string.Equals(v.Schema, schemaName, StringComparison.OrdinalIgnoreCase))
                .ToList(),
            Relationships = source.Relationships
                .Where(r =>
                    string.Equals(r.PrimarySchema, schemaName, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(r.ForeignSchema, schemaName, StringComparison.OrdinalIgnoreCase))
                .ToList(),
        };
    }
}
