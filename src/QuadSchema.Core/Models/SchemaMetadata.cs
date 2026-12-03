namespace QuadSchema.Core.Models;

/// <summary>
/// Metadata about the schema export: when, from where, and with what version.
/// </summary>
public class SchemaMetadata
{
    public string ExportedAt { get; set; } = DateTimeOffset.UtcNow.ToString("o");
    public string QuadSchemaVersion { get; set; } = "1.0.0";
    public string SourceDatabase { get; set; } = string.Empty;
    public string SourceServer { get; set; } = string.Empty;
    public string SourcePlatform { get; set; } = string.Empty;
    public List<string> SchemasIncluded { get; set; } = [];
}
