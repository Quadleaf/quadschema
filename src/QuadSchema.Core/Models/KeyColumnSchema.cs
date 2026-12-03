namespace QuadSchema.Core.Models;

/// <summary>
/// Represents a single column within a key or index.
/// </summary>
public class KeyColumnSchema
{
    public string ColumnName { get; set; } = string.Empty;
    public int Position { get; set; }
    public string SortOrder { get; set; } = "ASC";
}
