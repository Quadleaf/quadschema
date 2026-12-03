namespace QuadSchema.Core.Models;

/// <summary>
/// Represents a database view or IBM i logical file.
/// </summary>
public class ViewSchema
{
    public string Name { get; set; } = string.Empty;
    public string? Schema { get; set; }
    public string? Description { get; set; }
    public string ViewType { get; set; } = "View";

    // IBM i specific
    public string? BasedOnTable { get; set; }
    public string? LogicalLibrary { get; set; }
    public string? SelectOmitRule { get; set; }

    public List<ColumnSchema> Columns { get; set; } = [];
    public List<KeyColumnSchema> KeyColumns { get; set; } = [];
}
