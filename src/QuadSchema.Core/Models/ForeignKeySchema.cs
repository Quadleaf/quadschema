namespace QuadSchema.Core.Models;

/// <summary>
/// Represents a foreign key constraint on a table.
/// </summary>
public class ForeignKeySchema
{
    public string? ConstraintName { get; set; }
    public string ReferencedTable { get; set; } = string.Empty;
    public string? ReferencedSchema { get; set; }
    public List<ForeignKeyColumnPair> ColumnPairs { get; set; } = [];
}

/// <summary>
/// Maps a local column to the referenced column in a foreign key relationship.
/// </summary>
public class ForeignKeyColumnPair
{
    public string Column { get; set; } = string.Empty;
    public string ReferencedColumn { get; set; } = string.Empty;
}
