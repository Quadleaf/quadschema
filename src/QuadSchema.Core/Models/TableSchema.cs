namespace QuadSchema.Core.Models;

/// <summary>
/// Represents a database table with its columns, keys, indexes, and foreign keys.
/// </summary>
public class TableSchema
{
    public string Name { get; set; } = string.Empty;
    public string Schema { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string? LongComment { get; set; }
    public string TableType { get; set; } = "Table";

    // IBM i specific (null for other platforms)
    public string? SystemName { get; set; }
    public string? SystemSchema { get; set; }

    // Statistics (when available)
    public long? RowCount { get; set; }
    public long? DataSizeBytes { get; set; }

    public List<ColumnSchema> Columns { get; set; } = [];
    public PrimaryKeySchema? PrimaryKey { get; set; }
    public List<IndexSchema> Indexes { get; set; } = [];
    public List<ForeignKeySchema> ForeignKeys { get; set; } = [];
}
