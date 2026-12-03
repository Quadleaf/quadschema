namespace QuadSchema.Core.Models;

/// <summary>
/// Represents a foreign key relationship between two tables at the database level.
/// Duplicates ForeignKeySchema data intentionally so each table's JSON block is self-contained.
/// </summary>
public class RelationshipSchema
{
    public string? ConstraintName { get; set; }
    public string PrimaryTable { get; set; } = string.Empty;
    public string? PrimarySchema { get; set; }
    public string PrimaryColumn { get; set; } = string.Empty;
    public string ForeignTable { get; set; } = string.Empty;
    public string? ForeignSchema { get; set; }
    public string ForeignColumn { get; set; } = string.Empty;
    public string RelationshipType { get; set; } = "OneToMany";
}
