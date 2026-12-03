# Contributing to QuadSchema

Thanks for helping. Bug reports, fixes, new database providers and documentation
improvements are all welcome.

## Getting started

```bash
git clone https://github.com/Quadleaf/quadschema.git
cd quadschema
dotnet build
dotnet test
```

You need the .NET 10 SDK (see `global.json`).

### Postgres integration tests

`tests/QuadSchema.Provider.Postgres.Tests` runs against a real, disposable PostgreSQL
database. The tests are skipped unless `QUADSCHEMA_TEST_PG` is set:

```bash
docker run --rm -d --name qs-pg -e POSTGRES_PASSWORD=postgres -p 5432:5432 postgres:17.6
export QUADSCHEMA_TEST_PG="Host=localhost;Port=5432;Database=postgres;Username=postgres;Password=postgres"
dotnet test
```

The tests create and drop their own tables. Never point them at a database you care
about. CI runs them on every pull request.

## Guidelines

- **Read-only is the core promise.** Changes to `QueryGuard` or to a query runner need
  tests for both directions: queries that must still pass, and bypass attempts that
  must be rejected. If you find a bypass, report it privately first (see
  [SECURITY.md](SECURITY.md)).
- **No real data in the repository.** Samples, tests and docs must use synthetic names
  and schemas. Don't commit exports from real databases, connection strings, host
  names or credentials.
- **Passwords only via `--password-env`.** Never add an option that takes a password
  value directly, and never print a connection string.
- **New providers** go in `src/QuadSchema.Provider.<Name>` with a matching
  `src/QuadSchema.Cli.<Name>`, implement `ISchemaReader` (and `IQueryRunner` if the
  platform can enforce read-only), and pass their `SqlDialect` to `QueryGuard`.
- Keep pull requests focused, and describe what you tested.

## Code of conduct

This project follows the [Code of Conduct](CODE_OF_CONDUCT.md).
