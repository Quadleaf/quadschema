namespace QuadSchema.Core.Abstractions;

/// <summary>
/// Options controlling a single ad-hoc query execution.
/// </summary>
public class QueryRunnerOptions
{
    /// <summary>
    /// Maximum rows to materialize into the result. Additional rows from the
    /// reader are discarded and <see cref="Models.QueryResult.Truncated"/> is set.
    /// </summary>
    public int MaxRows { get; set; } = 1000;

    /// <summary>
    /// Command timeout in seconds. Applied by the Postgres runner. The DB2 for
    /// IBM i runner ignores it on purpose: setting CommandTimeout can switch the
    /// IBM driver onto a different internal DRDA package that may not be bound
    /// on the server.
    /// </summary>
    public int TimeoutSeconds { get; set; } = 30;

    /// <summary>
    /// When true, the <see cref="Services.QueryGuard"/> is run before the
    /// query is sent to the database. Disable only for testing.
    /// </summary>
    public bool RunStringGuard { get; set; } = true;

    /// <summary>
    /// When true, each <see cref="Models.ColumnInfo"/> in the result also
    /// includes the cross-platform <see cref="Models.ColumnInfo.NormalizedType"/>
    /// derived from <see cref="Mapping.NormalizedTypeMapper"/>. Off by default —
    /// most consumers only need the native type the database reported.
    /// </summary>
    public bool IncludeNormalizedType { get; set; }
}
