namespace QuadSchema.Provider.Postgres.Tests;

/// <summary>
/// A fact that runs only when <c>QUADSCHEMA_TEST_PG</c> holds a connection
/// string to a disposable PostgreSQL database. CI sets it; locally, start one
/// with e.g. <c>docker run --rm -e POSTGRES_PASSWORD=postgres -p 5432:5432 postgres:17.6</c>.
/// </summary>
public sealed class PostgresFactAttribute : FactAttribute
{
    public const string EnvVar = "QUADSCHEMA_TEST_PG";

    public PostgresFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(EnvVar)))
            Skip = $"Set {EnvVar} to a PostgreSQL connection string to run integration tests.";
    }

    public static string ConnectionString => Environment.GetEnvironmentVariable(EnvVar)!;
}
