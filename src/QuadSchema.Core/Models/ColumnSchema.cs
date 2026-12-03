namespace QuadSchema.Core.Models;

/// <summary>
/// Represents a single column in a table or view.
/// </summary>
public class ColumnSchema
{
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public int OrdinalPosition { get; set; }

    // Type information
    public string NativeType { get; set; } = string.Empty;
    public string NormalizedType { get; set; } = string.Empty;
    public int? Length { get; set; }
    public int? NumericPrecision { get; set; }
    public int? NumericScale { get; set; }

    // Constraints
    public bool IsNullable { get; set; }
    public bool IsPrimaryKey { get; set; }
    public bool IsIdentity { get; set; }
    public bool IsComputed { get; set; }

    // Default
    public string? DefaultValue { get; set; }

    // Domain hints (derived from type/metadata analysis)
    public string? DateFormat { get; set; }
    public bool? IsYesNo { get; set; }
}
