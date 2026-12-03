using System.Text;
using System.Text.RegularExpressions;
using QuadSchema.Core.Abstractions;
using QuadSchema.Core.Models;

namespace QuadSchema.Core.Services;

/// <summary>
/// Validates an ad-hoc SQL string against a default-deny allowlist before it
/// is sent to the database.
/// </summary>
/// <remarks>
/// <para>
/// This is a defense-in-depth layer, not a complete security boundary. Each
/// <see cref="IQueryRunner"/> documents what else it relies on (for example
/// the Postgres runner adds a server-enforced read-only transaction and a
/// server-enforced single-statement check). The strongest boundary on every
/// platform is a database account that only has read permissions.
/// </para>
/// <para>Strategy:</para>
/// <list type="number">
///   <item>Lex the input with the quoting rules of the target
///         <see cref="SqlDialect"/>: comments, string literals, quoted
///         identifiers, and (Postgres) escape strings and dollar-quoted
///         strings. Anything the lexer cannot classify unambiguously
///         (unterminated quotes or comments, nested block comments) is
///         rejected rather than guessed at, so the guard fails closed.</item>
///   <item>Reject if more than one top-level statement (semicolons outside
///         literals, identifiers and comments).</item>
///   <item>Require the first keyword to be <c>SELECT</c>, <c>WITH</c> or
///         <c>VALUES</c>.</item>
///   <item>Reject by-keyword patterns that bypass the first-token check
///         (e.g. <c>SELECT ... INTO target_table</c>, data-change table
///         references) and references to known side-effecting routines
///         (e.g. <c>QSYS2.QCMDEXC</c>, <c>dblink_exec</c>).</item>
/// </list>
/// </remarks>
public static class QueryGuard
{
    /// <summary>Maximum allowed input length (characters), pre-stripping.</summary>
    public const int MaxInputLength = 50_000;

    private static readonly HashSet<string> AllowedFirstKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "SELECT", "WITH", "VALUES",
    };

    /// <summary>
    /// Keywords whose presence anywhere in the statement (outside literals,
    /// quoted identifiers and comments) is a rejection. These are positional
    /// bypasses: they can appear inside a WITH/SELECT and still cause writes
    /// in some dialects.
    /// </summary>
    private static readonly Regex[] ForbiddenKeywordPatterns = Compile(
    [
        @"\bINSERT\b",
        @"\bUPDATE\b",
        @"\bDELETE\b",
        @"\bMERGE\b",
        @"\bUPSERT\b",
        @"\bDROP\b",
        @"\bCREATE\b",
        @"\bALTER\b",
        @"\bTRUNCATE\b",
        @"\bRENAME\b",
        @"\bGRANT\b",
        @"\bREVOKE\b",
        @"\bCALL\b",
        @"\bEXEC\b",
        @"\bEXECUTE\b",
        @"\bDECLARE\b",
        @"\bLOCK\b",
        @"\bCOMMENT\s+ON\b",
        @"\bSET\b",
        @"\bREORG\b",
        @"\bCOMMIT\b",
        @"\bROLLBACK\b",
        @"\bSAVEPOINT\b",
        @"\bCOPY\b",
        @"\bNEXT\s+VALUE\s+FOR\b",
        @"\bNEXTVAL\s+FOR\b",
    ]);

    /// <summary>
    /// Routines that have side effects outside the current transaction (run
    /// OS or CL commands, write files, make network calls, signal other
    /// sessions). Matched by name followed by an opening parenthesis, with or
    /// without a schema qualifier, and also when the name is written as a
    /// quoted identifier. The list is best effort; it does not replace a
    /// read-only database account.
    /// </summary>
    private static readonly Regex[] SideEffectingRoutinePatterns = Compile(
    [
        // DB2 for IBM i
        RoutineCall(@"QCMDEXC\w*"),
        RoutineCall(@"LPRINTF"),
        RoutineCall(@"GENERATE_SPREADSHEET"),
        RoutineCall(@"IFS_WRITE\w*"),
        RoutineCall(@"HTTP_?(?:POST|PUT|DELETE|PATCH)\w*"),
        // PostgreSQL
        RoutineCall(@"dblink\w*"),
        RoutineCall(@"pg_terminate_backend"),
        RoutineCall(@"pg_cancel_backend"),
        RoutineCall(@"pg_reload_conf"),
        RoutineCall(@"pg_rotate_logfile"),
        RoutineCall(@"pg_switch_wal"),
        RoutineCall(@"pg_promote"),
        RoutineCall(@"pg_create_restore_point"),
        RoutineCall(@"pg_\w*replication_slot\w*"),
        RoutineCall(@"pg_logical_emit_message"),
        RoutineCall(@"pg_file_\w+"),
        RoutineCall(@"pg_read_file"),
        RoutineCall(@"pg_read_binary_file"),
        RoutineCall(@"pg_ls_\w+"),
        RoutineCall(@"pg_stat_file"),
        RoutineCall(@"lo_\w+"),
        RoutineCall(@"set_config"),
        // SQL Server
        RoutineCall(@"xp_\w+"),
        RoutineCall(@"sp_\w+"),
        RoutineCall(@"OPENQUERY"),
        RoutineCall(@"OPENROWSET"),
        RoutineCall(@"OPENDATASOURCE"),
    ]);

    private static readonly Regex SelectIntoPattern = new(
        @"\bSELECT\b[\s\S]*?\bINTO\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex DollarQuoteOpener = new(
        @"\G\$(?<tag>[A-Za-z_\u0080-￿][A-Za-z0-9_\u0080-￿]*)?\$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>
    /// Validates <paramref name="sql"/> using generic (ANSI) quoting rules.
    /// Prefer <see cref="Validate(string, SqlDialect)"/> with the target
    /// platform's dialect.
    /// </summary>
    public static void Validate(string sql) => Validate(sql, SqlDialect.Generic);

    /// <summary>
    /// Validates <paramref name="sql"/> for the given <paramref name="dialect"/>.
    /// Returns normally if the query is allowed; throws
    /// <see cref="QueryRejectedException"/> with a stable reason code if not.
    /// </summary>
    public static void Validate(string sql, SqlDialect dialect)
    {
        if (string.IsNullOrWhiteSpace(sql))
            throw new QueryRejectedException(QueryRejectionReason.EmptyQuery,
                "Query is empty or whitespace only.");

        if (sql.Length > MaxInputLength)
            throw new QueryRejectedException(QueryRejectionReason.InputTooLong,
                $"Query exceeds maximum length of {MaxInputLength} characters.");

        var lexed = Lex(sql, dialect);
        var structural = lexed.Structural;

        if (string.IsNullOrWhiteSpace(structural) && !lexed.HasQuotedContent)
            throw new QueryRejectedException(QueryRejectionReason.EmptyQuery,
                "Query contains no executable SQL after comments were stripped.");

        // Multi-statement check. Semicolons inside literals, quoted
        // identifiers and comments are already neutralized.
        var statements = structural.Split(';')
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .ToList();

        if (statements.Count > 1)
            throw new QueryRejectedException(QueryRejectionReason.MultipleStatements,
                $"Only single-statement queries are permitted; found {statements.Count}.");

        // A statement that is only a quoted literal (e.g. "'x'") has no
        // structural text left; treat it as having no leading keyword.
        var statement = statements.Count == 1 ? statements[0] : string.Empty;

        var firstKeyword = ReadFirstKeyword(statement);
        if (firstKeyword is null || !AllowedFirstKeywords.Contains(firstKeyword))
            throw new QueryRejectedException(QueryRejectionReason.DisallowedStatementType,
                $"Query must begin with SELECT, WITH, or VALUES; got '{firstKeyword ?? "(none)"}'.");

        // SELECT ... INTO target_table is a write masquerading as a read.
        if (SelectIntoPattern.IsMatch(statement))
            throw new QueryRejectedException(QueryRejectionReason.SelectInto,
                "SELECT ... INTO is not permitted (creates or populates a target table).");

        // Side-effecting routines are matched against text that keeps quoted
        // identifier contents, so "QSYS2"."QCMDEXC"(...) is still caught.
        foreach (var pattern in SideEffectingRoutinePatterns)
        {
            if (pattern.IsMatch(lexed.RoutineScan))
                throw new QueryRejectedException(QueryRejectionReason.SideEffectingRoutine,
                    "Query references a side-effecting routine (e.g. QSYS2.QCMDEXC, dblink_exec) that can change state from within a SELECT.");
        }

        foreach (var pattern in ForbiddenKeywordPatterns)
        {
            if (pattern.IsMatch(statement))
                throw new QueryRejectedException(QueryRejectionReason.ForbiddenKeyword,
                    $"Query contains a forbidden keyword pattern: {pattern}.");
        }
    }

    /// <summary>
    /// Returns the input with comments, string literals and quoted identifiers
    /// replaced by spaces (generic dialect). Kept for callers and tests that
    /// want to inspect what the keyword scan sees.
    /// </summary>
    internal static string StripCommentsAndLiterals(string sql, SqlDialect dialect = SqlDialect.Generic)
        => Lex(sql, dialect).Structural;

    internal readonly record struct LexResult(string Structural, string RoutineScan, bool HasQuotedContent);

    /// <summary>
    /// Lexes <paramref name="sql"/> into two same-length views:
    /// <list type="bullet">
    ///   <item><c>Structural</c>: comments, literals and quoted identifiers
    ///         become spaces. Used for statement splitting and keyword scans.</item>
    ///   <item><c>RoutineScan</c>: like Structural, but quoted identifier
    ///         contents are kept (quotes become spaces). Used for the routine
    ///         denylist.</item>
    /// </list>
    /// Throws <see cref="QueryRejectedException"/> with
    /// <see cref="QueryRejectionReason.MalformedQuery"/> on anything ambiguous.
    /// </summary>
    internal static LexResult Lex(string sql, SqlDialect dialect)
    {
        var structural = new StringBuilder(sql.Length);
        var routine = new StringBuilder(sql.Length);
        var hasQuoted = false;
        var i = 0;

        void Blank(int count)
        {
            structural.Append(' ', count);
            routine.Append(' ', count);
        }

        while (i < sql.Length)
        {
            var c = sql[i];
            var next = i + 1 < sql.Length ? sql[i + 1] : '\0';

            // Line comment: -- ... end of line (\n or \r).
            if (c == '-' && next == '-')
            {
                var start = i;
                while (i < sql.Length && sql[i] != '\n' && sql[i] != '\r') i++;
                Blank(i - start);
                continue;
            }

            // Block comment. Nesting rules differ by platform (Postgres and
            // SQL Server nest, others may not), so a nested opener is
            // ambiguous and rejected.
            if (c == '/' && next == '*')
            {
                var start = i;
                i += 2;
                var closed = false;
                while (i < sql.Length)
                {
                    if (sql[i] == '*' && i + 1 < sql.Length && sql[i + 1] == '/')
                    {
                        i += 2;
                        closed = true;
                        break;
                    }
                    if (sql[i] == '/' && i + 1 < sql.Length && sql[i + 1] == '*')
                        throw Malformed("Nested block comments are not supported.");
                    i++;
                }
                if (!closed)
                    throw Malformed("Unterminated block comment.");
                Blank(i - start);
                continue;
            }

            // String literal. Postgres E'...' strings allow backslash escapes;
            // everywhere else a quote is escaped only by doubling it.
            if (c == '\'')
            {
                var backslashEscapes = dialect == SqlDialect.Postgres && IsEscapeStringPrefix(sql, i);
                var start = i;
                i++;
                var closed = false;
                while (i < sql.Length)
                {
                    if (backslashEscapes && sql[i] == '\\')
                    {
                        i += 2;
                        continue;
                    }
                    if (sql[i] == '\'')
                    {
                        if (i + 1 < sql.Length && sql[i + 1] == '\'')
                        {
                            i += 2;
                            continue;
                        }
                        i++;
                        closed = true;
                        break;
                    }
                    i++;
                }
                if (!closed || i > sql.Length)
                    throw Malformed("Unterminated string literal.");
                hasQuoted = true;
                Blank(i - start);
                continue;
            }

            // Quoted identifier: "..." with "" as the escaped quote.
            if (c == '"')
            {
                if (dialect == SqlDialect.Postgres && i >= 2 && sql[i - 1] == '&' && (sql[i - 2] == 'U' || sql[i - 2] == 'u'))
                    throw Malformed("Unicode-escaped identifiers (U&\"...\") are not supported.");

                var start = i;
                var content = new StringBuilder();
                i++;
                var closed = false;
                while (i < sql.Length)
                {
                    if (sql[i] == '"')
                    {
                        if (i + 1 < sql.Length && sql[i + 1] == '"')
                        {
                            content.Append('"');
                            i += 2;
                            continue;
                        }
                        i++;
                        closed = true;
                        break;
                    }
                    content.Append(sql[i]);
                    i++;
                }
                if (!closed)
                    throw Malformed("Unterminated quoted identifier.");
                hasQuoted = true;
                AppendIdentifier(start, i, content.ToString());
                continue;
            }

            // SQL Server bracketed identifier: [...] with ]] as the escape.
            if (c == '[' && dialect == SqlDialect.SqlServer)
            {
                var start = i;
                var content = new StringBuilder();
                i++;
                var closed = false;
                while (i < sql.Length)
                {
                    if (sql[i] == ']')
                    {
                        if (i + 1 < sql.Length && sql[i + 1] == ']')
                        {
                            content.Append(']');
                            i += 2;
                            continue;
                        }
                        i++;
                        closed = true;
                        break;
                    }
                    content.Append(sql[i]);
                    i++;
                }
                if (!closed)
                    throw Malformed("Unterminated bracketed identifier.");
                hasQuoted = true;
                AppendIdentifier(start, i, content.ToString());
                continue;
            }

            // Postgres dollar-quoted string: $tag$ ... $tag$. A '$' that
            // continues an identifier (e.g. a$b) or starts a positional
            // parameter ($1) is not a quote.
            if (c == '$' && dialect == SqlDialect.Postgres && (i == 0 || !IsIdentifierPart(sql[i - 1])))
            {
                var m = DollarQuoteOpener.Match(sql, i);
                if (m.Success)
                {
                    var delimiter = m.Value;
                    var bodyStart = i + delimiter.Length;
                    var end = sql.IndexOf(delimiter, bodyStart, StringComparison.Ordinal);
                    if (end < 0)
                        throw Malformed("Unterminated dollar-quoted string.");
                    var stop = end + delimiter.Length;
                    hasQuoted = true;
                    Blank(stop - i);
                    i = stop;
                    continue;
                }
            }

            structural.Append(c);
            routine.Append(c);
            i++;
        }

        return new LexResult(structural.ToString(), routine.ToString(), hasQuoted);

        void AppendIdentifier(int start, int end, string content)
        {
            var length = end - start;
            structural.Append(' ', length);
            // Keep the identifier text for the routine scan, padded to the
            // original length so positions line up. Semicolons are irrelevant
            // here (statement splitting uses the structural view).
            var text = (" " + content + " ");
            if (text.Length > length) text = text[..length];
            routine.Append(text.PadRight(length));
        }
    }

    /// <summary>
    /// Reads the first identifier-shaped token (letters/digits/underscore)
    /// from <paramref name="text"/>, skipping whitespace and opening
    /// parentheses. Returns null if no token is found.
    /// </summary>
    internal static string? ReadFirstKeyword(string text)
    {
        var i = 0;
        while (i < text.Length && (char.IsWhiteSpace(text[i]) || text[i] == '('))
            i++;

        if (i >= text.Length) return null;
        if (!char.IsLetter(text[i]) && text[i] != '_') return null;

        var start = i;
        while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] == '_')) i++;
        return text[start..i];
    }

    private static bool IsEscapeStringPrefix(string sql, int quoteIndex)
    {
        if (quoteIndex < 1) return false;
        var p = sql[quoteIndex - 1];
        if (p != 'E' && p != 'e') return false;
        return quoteIndex < 2 || !IsIdentifierPart(sql[quoteIndex - 2]);
    }

    /// <summary>
    /// Characters that can continue an identifier on any supported platform
    /// ($, # and @ are valid in DB2 for i system names; $ in Postgres).
    /// </summary>
    private static bool IsIdentifierPart(char c)
        => char.IsLetterOrDigit(c) || c == '_' || c == '$' || c == '#' || c == '@';

    private static string RoutineCall(string name)
        => $@"(?<![A-Za-z0-9_$#@]){name}\s*\(";

    private static Regex[] Compile(string[] patterns)
        => patterns
            .Select(p => new Regex(p, RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant))
            .ToArray();

    private static QueryRejectedException Malformed(string message)
        => new(QueryRejectionReason.MalformedQuery, message);
}
