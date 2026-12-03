namespace QuadSchema.Core.Models;

/// <summary>
/// Represents an index on a table.
/// </summary>
public class IndexSchema
{
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public bool IsUnique { get; set; }
    public string? IndexType { get; set; }
    public List<KeyColumnSchema> Columns { get; set; } = [];

    // IBM i specific
    public string? LogicalFileName { get; set; }
    public string? SelectOmitRule { get; set; }
}
