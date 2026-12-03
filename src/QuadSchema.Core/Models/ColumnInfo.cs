namespace QuadSchema.Core.Models;

/// <summary>
/// Describes a single result column from an ad-hoc query.
/// </summary>
/// <remarks>
/// Distinct from <see cref="ColumnSchema"/>, which describes a persisted catalog
/// column. <see cref="ColumnInfo"/> only carries what the database returns about
/// a result-set column, which is a strict subset.
/// </remarks>
public class ColumnInfo
{
    /// <summary>Column name as the database reported it.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Native database type as the provider reports it (e.g. <c>VARCHAR</c>,
    /// <c>DECIMAL(15,2)</c>, <c>TIMESTAMP</c>). This is the default identity
    /// for a column.
    /// </summary>
    public string NativeType { get; set; } = string.Empty;

    /// <summary>
    /// Cross-platform normalized type (e.g. <c>string</c>, <c>decimal</c>,
    /// <c>datetime</c>). Populated only when
    /// <see cref="Abstractions.QueryRunnerOptions.IncludeNormalizedType"/> is true.
    /// </summary>
    public string? NormalizedType { get; set; }

    /// <summary>True if the column can return null values.</summary>
    public bool IsNullable { get; set; }
}
