using QuadSchema.Core.Abstractions;
using QuadSchema.Core.Models;
using QuadSchema.Core.Services;

namespace QuadSchema.Core.Tests;

/// <summary>
/// Regression tests for inputs that desynchronize a naive comment/literal
/// stripper from the database's own lexer. Each of these hid a second
/// statement or a side-effecting call from the guard in an earlier version.
/// </summary>
public class QueryGuardBypassTests
{
    private static string Reject(string sql, SqlDialect dialect)
        => Assert.Throws<QueryRejectedException>(() => QueryGuard.Validate(sql, dialect)).Reason;

    public static TheoryData<SqlDialect> AllDialects =>
        [SqlDialect.Generic, SqlDialect.Db2IBMi, SqlDialect.Postgres, SqlDialect.SqlServer];

    [Theory]
    [MemberData(nameof(AllDialects))]
    public void ApostropheInsideQuotedIdentifier_DoesNotHideSecondStatement(SqlDialect dialect)
    {
        // A ' inside "..." used to open a fake string literal that swallowed
        // "; COMMIT; DROP TABLE victim; SELECT ".
        var sql = "SELECT 1 AS \"a'\"; COMMIT; DROP TABLE victim; SELECT 'x'";
        Assert.Equal(QueryRejectionReason.MultipleStatements, Reject(sql, dialect));
    }

    [Theory]
    [MemberData(nameof(AllDialects))]
    public void DashesInsideQuotedIdentifier_DoNotStartComment(SqlDialect dialect)
    {
        var sql = "SELECT 1 AS \"--\"; DROP TABLE victim";
        Assert.Equal(QueryRejectionReason.MultipleStatements, Reject(sql, dialect));
    }

    [Theory]
    [MemberData(nameof(AllDialects))]
    public void ApostropheInsideQuotedIdentifier_DoesNotHideRoutineCall(SqlDialect dialect)
    {
        var sql = "SELECT \"a'\", QSYS2.QCMDEXC('CLRPFM MYLIB/MYFILE') FROM (VALUES 1) AS T(\"a'\")";
        Assert.Equal(QueryRejectionReason.SideEffectingRoutine, Reject(sql, dialect));
    }

    [Theory]
    [MemberData(nameof(AllDialects))]
    public void QuotedRoutineName_IsStillDetected(SqlDialect dialect)
    {
        Assert.Equal(QueryRejectionReason.SideEffectingRoutine,
            Reject("VALUES \"QSYS2\".\"QCMDEXC\"('DLTLIB X')", dialect));
    }

    [Theory]
    [MemberData(nameof(AllDialects))]
    public void CarriageReturn_EndsLineComment(SqlDialect dialect)
    {
        var sql = "SELECT 1 -- note\r; DROP TABLE victim";
        Assert.Equal(QueryRejectionReason.MultipleStatements, Reject(sql, dialect));
    }

    [Theory]
    [MemberData(nameof(AllDialects))]
    public void NestedBlockComment_IsRejectedAsAmbiguous(SqlDialect dialect)
    {
        // Postgres nests block comments, so it would run the DROP below while
        // a non-nesting scanner would think it is inside a string literal.
        var sql = "SELECT 1 /* /* */ 'x */ ; DROP TABLE victim; --'";
        Assert.Equal(QueryRejectionReason.MalformedQuery, Reject(sql, dialect));
    }

    [Theory]
    [InlineData("SELECT 'unterminated")]
    [InlineData("SELECT \"unterminated")]
    [InlineData("SELECT 1 /* unterminated")]
    public void UnterminatedTokens_AreRejected(string sql)
    {
        Assert.Equal(QueryRejectionReason.MalformedQuery, Reject(sql, SqlDialect.Generic));
    }

    [Fact]
    public void Postgres_DollarQuotedApostrophe_DoesNotHideSecondStatement()
    {
        var sql = "SELECT $$'$$; COMMIT; DROP TABLE victim; SELECT '$$'";
        Assert.Equal(QueryRejectionReason.MultipleStatements, Reject(sql, SqlDialect.Postgres));
    }

    [Fact]
    public void Postgres_TaggedDollarQuote_HidesOnlyItsBody()
    {
        QueryGuard.Validate("SELECT $body$ DROP TABLE x; $body$ AS txt", SqlDialect.Postgres);
        Assert.Equal(QueryRejectionReason.MultipleStatements,
            Reject("SELECT $q$x$q$; DROP TABLE victim", SqlDialect.Postgres));
    }

    [Fact]
    public void Postgres_EscapeString_BackslashQuoteDoesNotCloseLiteral()
    {
        // E'\'' is one literal containing a quote. A scanner without escape
        // support would close it early and treat the rest as code (or vice versa).
        QueryGuard.Validate("SELECT E'it\\'s; fine' AS x", SqlDialect.Postgres);
        Assert.Equal(QueryRejectionReason.MultipleStatements,
            Reject("SELECT E'\\''; DROP TABLE victim; SELECT 'x'", SqlDialect.Postgres));
    }

    [Fact]
    public void Postgres_UnterminatedDollarQuote_IsRejected()
    {
        Assert.Equal(QueryRejectionReason.MalformedQuery, Reject("SELECT $$abc", SqlDialect.Postgres));
    }

    [Fact]
    public void Postgres_UnicodeEscapedIdentifier_IsRejected()
    {
        Assert.Equal(QueryRejectionReason.MalformedQuery,
            Reject("SELECT U&\"\\0070g_terminate_backend\"(1)", SqlDialect.Postgres));
    }

    [Theory]
    [InlineData("SELECT $1")]
    [InlineData("SELECT a$b FROM t")]
    public void Postgres_DollarThatIsNotAQuote_IsAllowed(string sql)
    {
        QueryGuard.Validate(sql, SqlDialect.Postgres);
    }

    [Theory]
    [InlineData("SELECT dblink_exec('host=x', 'DROP TABLE t')")]
    [InlineData("SELECT * FROM dblink('host=x', 'SELECT 1') AS t(a int)")]
    [InlineData("SELECT pg_terminate_backend(123)")]
    [InlineData("SELECT pg_catalog.pg_reload_conf()")]
    [InlineData("SELECT lo_export(1, '/tmp/x')")]
    [InlineData("SELECT pg_read_file('/etc/passwd')")]
    [InlineData("SELECT set_config('default_transaction_read_only', 'off', false)")]
    [InlineData("SELECT \"pg_terminate_backend\"(1)")]
    public void Postgres_SideEffectingFunctions_AreRejected(string sql)
    {
        Assert.Equal(QueryRejectionReason.SideEffectingRoutine, Reject(sql, SqlDialect.Postgres));
    }

    [Theory]
    [InlineData("VALUES QSYS2.GENERATE_SPREADSHEET('/tmp/x', 'MYLIB', 'MYFILE', 'csv')")]
    [InlineData("SELECT QSYS2.HTTP_POST('https://example.com', 'x') FROM SYSIBM.SYSDUMMY1")]
    [InlineData("SELECT SYSTOOLS.HTTPPOSTCLOB('https://example.com', '', '') FROM SYSIBM.SYSDUMMY1")]
    public void Db2_SideEffectingServices_AreRejected(string sql)
    {
        Assert.Equal(QueryRejectionReason.SideEffectingRoutine, Reject(sql, SqlDialect.Db2IBMi));
    }

    [Fact]
    public void Db2_DollarIsAnIdentifierCharacter()
    {
        // Db2 has no dollar quoting; '$' is just part of a name.
        QueryGuard.Validate("SELECT * FROM MY$LIB.ORD$HDR", SqlDialect.Db2IBMi);
    }

    [Fact]
    public void Db2_NextValueFor_IsRejected()
    {
        Assert.Equal(QueryRejectionReason.ForbiddenKeyword,
            Reject("VALUES NEXT VALUE FOR MYLIB.ORDER_SEQ", SqlDialect.Db2IBMi));
    }

    [Fact]
    public void SqlServer_BracketedIdentifierWithApostrophe_DoesNotHideSecondStatement()
    {
        var sql = "SELECT 1 AS [a']; DROP TABLE victim; SELECT 'x'";
        Assert.Equal(QueryRejectionReason.MultipleStatements, Reject(sql, SqlDialect.SqlServer));
    }

    [Theory]
    [InlineData("SELECT * FROM OPENQUERY(remote, 'DELETE FROM t')")]
    [InlineData("SELECT * FROM OPENROWSET('SQLNCLI', 'x', 'SELECT 1')")]
    public void SqlServer_RemoteExecution_IsRejected(string sql)
    {
        Assert.Equal(QueryRejectionReason.SideEffectingRoutine, Reject(sql, SqlDialect.SqlServer));
    }
}
