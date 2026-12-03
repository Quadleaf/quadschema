namespace QuadSchema.Core.Abstractions;

/// <summary>
/// Options controlling what schema objects to read and how to filter them.
/// </summary>
public class SchemaReaderOptions
{
    public List<string> Schemas { get; set; } = [];
    public List<string> Tables { get; set; } = [];
    public string? TableFilter { get; set; }
    public bool IncludeViews { get; set; } = true;
    public bool IncludeIndexes { get; set; } = true;
    public bool IncludeRelationships { get; set; } = true;
    public bool IncludeStatistics { get; set; }
}
