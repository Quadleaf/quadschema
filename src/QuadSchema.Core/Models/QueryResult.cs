namespace QuadSchema.Core.Models;

/// <summary>
/// Materialized result of an ad-hoc query. Rows are stored as
/// <c>object?[]</c> so consumers can serialize them generically (e.g. as
/// JSON 2D arrays) without needing typed entities.
/// </summary>
public class QueryResult
{
    /// <summary>Column metadata in result-set order.</summary>
    public List<ColumnInfo> Columns { get; set; } = [];

    /// <summary>
    /// Row data. Each inner list has the same length as <see cref="Columns"/>.
    /// Null cells are stored as C# null (not <c>DBNull.Value</c>).
    /// </summary>
    public List<List<object?>> Rows { get; set; } = [];

    /// <summary>Count of rows actually returned (== Rows.Count).</summary>
    public int RowCount { get; set; }

    /// <summary>
    /// True if the underlying reader produced more rows than
    /// <see cref="Abstractions.QueryRunnerOptions.MaxRows"/>. Additional rows
    /// were discarded.
    /// </summary>
    public bool Truncated { get; set; }

    /// <summary>Wall-clock time spent inside ExecuteAsync, in milliseconds.</summary>
    public long ElapsedMs { get; set; }
}
