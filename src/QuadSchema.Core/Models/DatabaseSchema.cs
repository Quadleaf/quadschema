namespace QuadSchema.Core.Models;

/// <summary>
/// Root document representing a complete database schema export.
/// </summary>
public class DatabaseSchema
{
    public SchemaMetadata Metadata { get; set; } = new();
    public List<TableSchema> Tables { get; set; } = [];
    public List<ViewSchema> Views { get; set; } = [];
    public List<RelationshipSchema> Relationships { get; set; } = [];
}
