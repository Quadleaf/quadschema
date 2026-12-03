namespace QuadSchema.Core.Models;

/// <summary>
/// Represents a primary key constraint on a table.
/// </summary>
public class PrimaryKeySchema
{
    public string? ConstraintName { get; set; }
    public List<KeyColumnSchema> Columns { get; set; } = [];
}
