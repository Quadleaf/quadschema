namespace QuadSchema.Core.Models;

/// <summary>
/// Lexical rules <see cref="Services.QueryGuard"/> applies when it scans a
/// query. Each query runner passes the dialect of its platform so quoting
/// constructs are classified the same way the database will classify them.
/// </summary>
public enum SqlDialect
{
    /// <summary>ANSI rules only: '...' literals and "..." identifiers, doubled-quote escapes.</summary>
    Generic = 0,

    /// <summary>DB2 for IBM i. Same quoting rules as <see cref="Generic"/>.</summary>
    Db2IBMi,

    /// <summary>PostgreSQL: adds E'...' escape strings and $tag$...$tag$ dollar quoting.</summary>
    Postgres,

    /// <summary>SQL Server: adds [bracketed] identifiers.</summary>
    SqlServer,
}
