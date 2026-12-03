namespace QuadSchema.Core.Models;

/// <summary>
/// Reason codes returned by <see cref="Services.QueryGuard"/> when a query
/// is rejected before execution. Stable string values so tool-call consumers
/// (MCP, CLIs, dashboards) can branch on them.
/// </summary>
public static class QueryRejectionReason
{
    /// <summary>Input was empty, whitespace-only, or pure comments.</summary>
    public const string EmptyQuery = "empty-query";

    /// <summary>
    /// More than one statement detected (e.g. <c>SELECT 1; DROP TABLE foo</c>).
    /// Only single-statement queries are permitted.
    /// </summary>
    public const string MultipleStatements = "multiple-statements";

    /// <summary>
    /// First token is not in the allowlist (<c>SELECT</c>, <c>WITH</c>, <c>VALUES</c>).
    /// </summary>
    public const string DisallowedStatementType = "disallowed-statement-type";

    /// <summary>
    /// A SELECT contains an <c>INTO</c> target table — that's a write, not a read.
    /// </summary>
    public const string SelectInto = "select-into";

    /// <summary>
    /// Query references a known side-effecting routine (e.g. DB2 IBM i's
    /// <c>QSYS2.QCMDEXC</c>, which runs CL commands inside a SELECT).
    /// </summary>
    public const string SideEffectingRoutine = "side-effecting-routine";

    /// <summary>
    /// Query contains a forbidden keyword that bypasses the statement-type check
    /// (e.g. an <c>UPDATE</c> inside a CTE in dialects that allow it).
    /// </summary>
    public const string ForbiddenKeyword = "forbidden-keyword";

    /// <summary>Input exceeded the maximum allowed length.</summary>
    public const string InputTooLong = "input-too-long";

    /// <summary>
    /// The query could not be lexed unambiguously (unterminated string,
    /// identifier or comment, nested block comment, or an unsupported quoting
    /// construct). The guard rejects rather than guesses.
    /// </summary>
    public const string MalformedQuery = "malformed-query";
}
