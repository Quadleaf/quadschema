using QuadSchema.Core.Abstractions;
using QuadSchema.Core.Models;
using QuadSchema.Core.Services;

namespace QuadSchema.Core.Tests;

public class QueryGuardTests
{
    // ── Allowed queries ─────────────────────────────────────────────────────

    [Theory]
    [InlineData("SELECT 1")]
    [InlineData("select 1")]
    [InlineData("SELECT * FROM Customers")]
    [InlineData("  SELECT * FROM Customers  ")]
    [InlineData("SELECT * FROM Customers;")]
    [InlineData("WITH cte AS (SELECT id FROM t) SELECT * FROM cte")]
    [InlineData("VALUES (1), (2), (3)")]
    [InlineData("SELECT 1 -- trailing comment")]
    [InlineData("-- leading comment\nSELECT 1")]
    [InlineData("SELECT 1 /* block comment */ FROM t")]
    [InlineData("/* leading */\nSELECT 1")]
    [InlineData("SELECT 'a string with INSERT keyword inside' AS x")]
    [InlineData("SELECT 'it''s a quote' AS x")]
    [InlineData("(SELECT 1)")]
    [InlineData("SELECT col FROM \"OrderLines\" WHERE \"ShippedYear\" = 0")]
    [InlineData("SELECT \"Update Date\", \"Delete Flag\" FROM \"Orders\"")]
    [InlineData("SELECT \"a;b\" FROM t")]
    public void Validate_AllowsReadOnlyQueries(string sql)
    {
        // Should not throw
        QueryGuard.Validate(sql);
    }

    // ── Empty / whitespace ──────────────────────────────────────────────────

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\n\t\r")]
    [InlineData("-- only a comment")]
    [InlineData("/* only a block comment */")]
    [InlineData("-- one\n-- two\n/* three */")]
    public void Validate_RejectsEmptyOrCommentsOnly(string sql)
    {
        var ex = Assert.Throws<QueryRejectedException>(() => QueryGuard.Validate(sql));
        Assert.Equal(QueryRejectionReason.EmptyQuery, ex.Reason);
    }

    // ── Multi-statement ─────────────────────────────────────────────────────

    [Theory]
    [InlineData("SELECT 1; SELECT 2")]
    [InlineData("SELECT 1; DROP TABLE foo")]
    [InlineData("SELECT 1;DROP TABLE foo")]
    [InlineData("SELECT 1; --comment\nSELECT 2")]
    public void Validate_RejectsMultiStatement(string sql)
    {
        var ex = Assert.Throws<QueryRejectedException>(() => QueryGuard.Validate(sql));
        Assert.Equal(QueryRejectionReason.MultipleStatements, ex.Reason);
    }

    [Fact]
    public void Validate_AllowsSemicolonsInsideStringLiterals()
    {
        // Should not be counted as a statement separator
        QueryGuard.Validate("SELECT 'a;b;c' AS x FROM t");
    }

    // ── Disallowed first keyword ────────────────────────────────────────────

    [Theory]
    [InlineData("INSERT INTO t VALUES (1)")]
    [InlineData("UPDATE t SET x = 1")]
    [InlineData("DELETE FROM t")]
    [InlineData("DROP TABLE t")]
    [InlineData("CREATE TABLE t (id INT)")]
    [InlineData("ALTER TABLE t ADD COLUMN y INT")]
    [InlineData("TRUNCATE TABLE t")]
    [InlineData("GRANT SELECT ON t TO public")]
    [InlineData("REVOKE SELECT ON t FROM public")]
    [InlineData("MERGE INTO t USING s ON ...")]
    [InlineData("CALL my_proc()")]
    [InlineData("EXEC my_proc")]
    [InlineData("EXECUTE my_proc")]
    [InlineData("SET SCHEMA DEFAULT")]
    [InlineData("USE mydb")]
    public void Validate_RejectsNonSelectStatementTypes(string sql)
    {
        var ex = Assert.Throws<QueryRejectedException>(() => QueryGuard.Validate(sql));
        Assert.Equal(QueryRejectionReason.DisallowedStatementType, ex.Reason);
    }

    // ── SELECT ... INTO ─────────────────────────────────────────────────────

    [Theory]
    [InlineData("SELECT * INTO new_table FROM old_table")]
    [InlineData("SELECT col1, col2 INTO #temp FROM t")]
    [InlineData("select id\n  into  archive\nfrom orders")]
    public void Validate_RejectsSelectInto(string sql)
    {
        var ex = Assert.Throws<QueryRejectedException>(() => QueryGuard.Validate(sql));
        Assert.Equal(QueryRejectionReason.SelectInto, ex.Reason);
    }

    // ── DB2 IBM i side-effecting routines ───────────────────────────────────

    [Theory]
    [InlineData("SELECT * FROM TABLE(QSYS2.QCMDEXC('CRTLIB FOO'))")]
    [InlineData("select * from table(qsys2.qcmdexc('...'))")]
    [InlineData("SELECT QSYS2 . QCMDEXC ('CHGLIBL ...') FROM SYSIBM.SYSDUMMY1")]
    [InlineData("SELECT QCMDEXC('...') FROM SYSIBM.SYSDUMMY1")]
    [InlineData("SELECT * FROM TABLE(SYSPROC.QCMDEXC('STRSQL'))")]
    public void Validate_RejectsSideEffectingRoutines(string sql)
    {
        var ex = Assert.Throws<QueryRejectedException>(() => QueryGuard.Validate(sql));
        Assert.Equal(QueryRejectionReason.SideEffectingRoutine, ex.Reason);
    }

    // ── Forbidden keywords inside otherwise-allowed statements ──────────────

    [Theory]
    [InlineData("WITH cte AS (DELETE FROM t RETURNING *) SELECT * FROM cte")]
    [InlineData("WITH cte AS (UPDATE t SET x = 1 RETURNING *) SELECT * FROM cte")]
    [InlineData("WITH cte AS (INSERT INTO t VALUES (1) RETURNING *) SELECT * FROM cte")]
    public void Validate_RejectsForbiddenKeywordsInsideCTE(string sql)
    {
        var ex = Assert.Throws<QueryRejectedException>(() => QueryGuard.Validate(sql));
        Assert.Equal(QueryRejectionReason.ForbiddenKeyword, ex.Reason);
    }

    // ── Comment-disguised bypass attempts ───────────────────────────────────

    [Theory]
    [InlineData("/* SELECT 1 */ DROP TABLE foo")]
    [InlineData("-- SELECT 1\nDROP TABLE foo")]
    public void Validate_RejectsCommentDisguisedDestructiveStatements(string sql)
    {
        // The first real statement is DROP — the comment-as-SELECT shouldn't fool us.
        var ex = Assert.Throws<QueryRejectedException>(() => QueryGuard.Validate(sql));
        Assert.Equal(QueryRejectionReason.DisallowedStatementType, ex.Reason);
    }

    // ── Input length ────────────────────────────────────────────────────────

    [Fact]
    public void Validate_RejectsExcessivelyLongInput()
    {
        var huge = "SELECT '" + new string('x', QueryGuard.MaxInputLength) + "' FROM t";
        var ex = Assert.Throws<QueryRejectedException>(() => QueryGuard.Validate(huge));
        Assert.Equal(QueryRejectionReason.InputTooLong, ex.Reason);
    }

    // ── StripCommentsAndLiterals unit tests ─────────────────────────────────

    [Fact]
    public void Strip_RemovesLineComments()
    {
        var result = QueryGuard.StripCommentsAndLiterals("SELECT 1 -- ignore this\nFROM t");
        Assert.DoesNotContain("ignore", result);
        Assert.Contains("SELECT", result);
        Assert.Contains("FROM", result);
    }

    [Fact]
    public void Strip_RemovesBlockComments()
    {
        var result = QueryGuard.StripCommentsAndLiterals("SELECT /* DROP TABLE foo */ 1");
        Assert.DoesNotContain("DROP", result);
    }

    [Fact]
    public void Strip_NeutralizesStringLiteralContents()
    {
        var result = QueryGuard.StripCommentsAndLiterals("SELECT 'DROP TABLE foo'");
        Assert.DoesNotContain("DROP", result);
        Assert.Equal("SELECT 'DROP TABLE foo'".Length, result.Length); // positions preserved
    }

    [Fact]
    public void Strip_HandlesEscapedQuotes()
    {
        var result = QueryGuard.StripCommentsAndLiterals("SELECT 'it''s a quote'");
        // Should not terminate at the doubled quote — entire string content is stripped
        Assert.DoesNotContain("quote", result);
    }

    [Fact]
    public void Lex_BlanksQuotedIdentifiersStructurallyButKeepsThemForRoutineScan()
    {
        var result = QueryGuard.Lex("SELECT \"DROP TABLE foo\" FROM t", SqlDialect.Generic);
        // Quoted identifiers are names, not keywords: the keyword scan must not see them...
        Assert.DoesNotContain("DROP", result.Structural);
        // ...but the routine denylist must, so "QSYS2"."QCMDEXC"(...) is still caught.
        Assert.Contains("DROP TABLE foo", result.RoutineScan);
    }

    [Fact]
    public void ReadFirstKeyword_HandlesLeadingWhitespaceAndParens()
    {
        Assert.Equal("SELECT", QueryGuard.ReadFirstKeyword("  SELECT 1"));
        Assert.Equal("SELECT", QueryGuard.ReadFirstKeyword("(SELECT 1)"));
        Assert.Equal("WITH", QueryGuard.ReadFirstKeyword("\n\tWITH cte AS ..."));
    }
}
