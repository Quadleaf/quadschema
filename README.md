# QuadSchema

[![CI](https://github.com/Quadleaf/quadschema/actions/workflows/ci.yml/badge.svg)](https://github.com/Quadleaf/quadschema/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-green.svg)](LICENSE)

QuadSchema is a family of small .NET command-line tools that read a database's schema
and write it out as a structured JSON document or a Mermaid ER diagram. Two of the
tools can also run ad-hoc, read-only `SELECT` queries and return the rows as JSON.

Supported databases:

| Database | CLI | Commands |
|---|---|---|
| SQL Server | `quad-schema-sqlserver` | `export`, `list-schemas` |
| PostgreSQL | `quad-schema-postgres` | `export`, `query`, `list-schemas` |
| DB2 for IBM i | `quad-schema-db2ibmi` | `export`, `query`, `list-libraries` |

All three share one core library, so the JSON format is the same whichever database
it came from. Each column keeps its native type and also gets a normalized type
(`int32`, `string`, `decimal`, ...) so consumers don't need to know every platform's
type names.

Typical uses:

- Give an AI agent or code generator an accurate, machine-readable picture of a schema
- Commit schema snapshots to git and diff them over time
- Drop a Mermaid ERD into a wiki or pull request
- Look up a few rows in a database without opening an IDE, with guard rails against
  accidental writes

See [`samples/bookstore`](samples/bookstore) for real output generated from a small
synthetic schema.

---

## Requirements

- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- Network access to the database you want to read
- For DB2 for IBM i: see [IBM i notes](#ibm-i-db2-notes) (Windows only today, and an
  IBM Db2 Connect license)

NuGet / `dotnet tool` packages are not published yet. Build from source:

```bash
git clone https://github.com/Quadleaf/quadschema.git
cd quadschema
dotnet build
dotnet test
```

## Quick start

Passwords are never passed on the command line. `--password-env` takes the **name** of
an environment variable that holds the password:

```bash
export PG_PASSWORD='...'          # PowerShell: $env:PG_PASSWORD = '...'
```

Export a PostgreSQL schema to JSON:

```bash
dotnet run --project src/QuadSchema.Cli.Postgres -- export \
  --host localhost --database app --user app_reader --password-env PG_PASSWORD \
  --schema public --output ./app-schema.json
```

Render it as a Mermaid ERD wrapped in Markdown:

```bash
dotnet run --project src/QuadSchema.Cli.Postgres -- export \
  --host localhost --database app --user app_reader --password-env PG_PASSWORD \
  --schema public --format mermaid-md --output ./app-erd.md
```

Run a read-only query:

```bash
dotnet run --project src/QuadSchema.Cli.Postgres -- query \
  --host localhost --database app --user app_reader --password-env PG_PASSWORD \
  --sql "SELECT id, name FROM customers ORDER BY id LIMIT 10"
```

SQL Server (SQL login, or `--trusted` for Windows integrated auth):

```bash
dotnet run --project src/QuadSchema.Cli.SqlServer -- export \
  --server localhost --database Northwind --user reader --password-env MSSQL_PASSWORD \
  --schema dbo --output ./northwind.json
```

DB2 for IBM i:

```bash
dotnet run --project src/QuadSchema.Cli.Db2IBMi -- export \
  --server ibmi.example.com --library MYLIB --user QUSER --password-env DB2_PASSWORD \
  --format mermaid-md --output ./mylib-erd.md
```

Run any CLI with `--help` (or `<command> --help`) for the full option list.

---

## Commands

### Connection options

| Option | SQL Server | PostgreSQL | IBM i |
|---|---|---|---|
| Host | `--server` | `--host`, `--port` (default 5432) | `--server` (`host` or `host:446`) |
| Database | `--database` (required) | `--database` (required) | `--database` (default `*LOCAL`) |
| User | `--user` | `--user` | `--user` |
| Password | `--password-env` | `--password-env` | `--password-env` |
| Other | `--trusted` (Windows auth), `--trust-server-certificate` | | |

SQL Server connections validate the server's TLS certificate by default. Pass
`--trust-server-certificate` only for local or development servers that use a
self-signed certificate.

### `export`

```
export <connection options>
  [--schema <s1,s2>]            # SQL Server / Postgres (Postgres default: public)
  [--library <LIB1,LIB2>]       # IBM i (required)
  [--format json|mermaid|mermaid-md]   # default json
  [--tables <T1,T2>] [--table-filter "ORD*"]
  [--output <file>] | [--output-dir <dir>]   # --output-dir writes one file per schema
  [--include-views] [--include-indexes] [--include-relationships]   # all default true
  [--include-stats]             # row counts and sizes (can be slow on big databases)
  [--compact]                   # Mermaid: relationship lines and key columns only
  [--pretty] [--verbose]
```

### `query` (PostgreSQL and IBM i)

```
query <connection options>
  --sql "<SELECT ...>" | --sql-file <path> | (SQL piped on stdin)
  [--max-rows 1000]
  [--timeout 30]                # seconds; Postgres only, ignored on IBM i
  [--include-normalized-type]
  [--current-schema <LIB>]      # IBM i only, see notes below
  [--output <file>] [--pretty] [--verbose]
```

Exit codes: `0` success, `1` runtime or database error, `2` missing input (no SQL,
password variable not set), `3` query rejected by the guard.

### `list-schemas` / `list-libraries`

Prints one schema (or IBM i library) name per line.

---

## How "read-only" is enforced

`query` is meant for looking at data, not changing it. Protection is layered, and the
layers differ by platform:

**1. `QueryGuard` (all platforms).** Before anything is sent to the database, the SQL is
lexed with the target platform's quoting rules (string literals, quoted identifiers,
comments, and on Postgres `E'...'` and `$tag$...$tag$` strings). It is rejected unless it
is a single statement starting with `SELECT`, `WITH` or `VALUES`, with no DML/DDL
keywords anywhere (including inside CTEs), no `SELECT ... INTO`, and no calls to known
side-effecting routines such as IBM i's `QSYS2.QCMDEXC` or Postgres's `dblink_exec`. Input
the guard can't classify unambiguously (an unterminated quote, a nested block comment)
is rejected rather than guessed at.

Rejections are written to stderr as JSON with a stable reason code: `empty-query`,
`multiple-statements`, `disallowed-statement-type`, `select-into`,
`side-effecting-routine`, `forbidden-keyword`, `input-too-long`, `malformed-query`.

**2. PostgreSQL: database-enforced.** The query runs inside a `READ ONLY` transaction
that is always rolled back, on a session whose default transaction mode is also
read-only, so any write fails on the server with SQLSTATE `25006`. The SQL is sent as a
single extended-protocol message, so the server itself refuses a second statement
(such as a `COMMIT` that would end the read-only transaction). Integration tests run
these checks with the guard switched off to prove they hold on their own.

**3. IBM i: guard only.** A read-only transaction on IBM i needs commitment control,
which needs every referenced object to be journaled, and the system catalogs are not.
So on IBM i the guard is the only QuadSchema-side protection. It can't see inside
user-defined functions, and its routine denylist is best effort.

**Limitations, and what to do about them.** No string check can prove arbitrary SQL is
side-effect free. On every platform, the reliable boundary is a database account that
can only read:

- PostgreSQL: a role with only `SELECT` (e.g. membership in `pg_read_all_data`), no
  `dblink`/`adminpack` access
- SQL Server: a login in `db_datareader` only
- IBM i: a user profile with `*USE` authority to the objects it queries

The guard is also conservative: it rejects some harmless queries, for example a
column named `set` that isn't quoted, or a `SELECT ... FOR UPDATE`. Quote the
identifier or restructure the query.

---

## Output formats

### `export` (`DatabaseSchema`)

```json
{
  "metadata": {
    "exportedAt": "2026-12-03T21:53:08Z",
    "quadSchemaVersion": "1.0.0",
    "sourceDatabase": "bookstore_sample",
    "sourceServer": "localhost:5432",
    "sourcePlatform": "Postgres",
    "schemasIncluded": ["bookstore"]
  },
  "tables": [
    {
      "name": "author",
      "schema": "bookstore",
      "description": "People who write books",
      "columns": [
        { "name": "author_id", "nativeType": "int4", "normalizedType": "int32", "isNullable": false, "isPrimaryKey": true, "isIdentity": true }
      ],
      "primaryKey": { "...": "..." },
      "foreignKeys": [],
      "indexes": []
    }
  ],
  "views": [],
  "relationships": []
}
```

Full example: [`samples/bookstore/bookstore.json`](samples/bookstore/bookstore.json).

### `query` (`QueryResult`)

```json
{
  "Columns": [
    { "Name": "order_id", "NativeType": "int8", "NormalizedType": "int64" },
    { "Name": "status",   "NativeType": "varchar", "NormalizedType": "string" }
  ],
  "Rows": [
    [1001, "open"],
    [1002, "shipped"]
  ],
  "RowCount": 2,
  "Truncated": false,
  "ElapsedMs": 12
}
```

Rows are positional arrays aligned with `Columns`. `NormalizedType` appears only with
`--include-normalized-type`. `Truncated` is true when more than `--max-rows` rows were
available.

### Type normalization

| NormalizedType | SQL Server | DB2 for IBM i | PostgreSQL |
|---|---|---|---|
| `string` | varchar, nvarchar, char, nchar | CHAR, VARCHAR | varchar, char |
| `int32` | int | INTEGER | integer |
| `int64` | bigint | BIGINT | bigint |
| `decimal` | decimal, numeric | DECIMAL, NUMERIC | numeric |
| `float64` | float | DOUBLE | double precision |
| `boolean` | bit | | boolean |
| `date` | date | DATE | date |
| `datetime` | datetime, datetime2 | TIMESTAMP | timestamp |
| `binary` | varbinary, binary, image | BINARY, VARBINARY, BLOB | bytea |
| `uuid` | uniqueidentifier | | uuid |
| `text` | text, ntext | CLOB, DBCLOB | text, json, jsonb |

The native type is always kept in `nativeType`. Platform-specific details are kept too,
for example the 10-character system names and logical files on IBM i.

---

## IBM i (DB2) notes

- **Driver and license.** The IBM i provider uses IBM's
  [`Net.IBM.Data.Db2`](https://www.nuget.org/packages/Net.IBM.Data.Db2) package, which
  is licensed by IBM under its own terms (not MIT). It is restored from NuGet at build
  time and is not included in this repository. Connecting to Db2 for IBM i with this
  driver requires an IBM Db2 Connect license. Check IBM's terms before redistributing
  any build output that contains the driver.
- **Platform.** The referenced package is the Windows build of the driver. On Linux
  and macOS, IBM publishes `Net.IBM.Data.Db2-lnx` and `Net.IBM.Data.Db2-osx`; the IBM i
  CLI does not switch packages per OS yet.
- **Mixed-case schema names.** `--current-schema` only works for short uppercase
  system names because the driver uppercases it. For long mixed-case SQL names,
  qualify the table and alias it to its own name:
  `FROM "OrderEntryData"."MyTable" AS "MyTable"`.
- **Ports.** The driver uses DRDA on port 446. If name resolution alone fails, pass
  `--server host:446`.

---

## Claude Code skill

The repo includes a [Claude Code](https://claude.com/claude-code) skill at
[`.claude/skills/quadschema/SKILL.md`](.claude/skills/quadschema/SKILL.md). Claude Code
picks it up automatically inside this repo. To use it everywhere, copy it to
`~/.claude/skills/quadschema/SKILL.md`.

---

## Project layout

```
src/
  QuadSchema.Core/                 models, interfaces, QueryGuard, JSON and Mermaid exporters
  QuadSchema.Provider.SqlServer/   SQL Server schema reader
  QuadSchema.Provider.Postgres/    PostgreSQL schema reader and query runner
  QuadSchema.Provider.Db2IBMi/     DB2 for IBM i schema reader and query runner
  QuadSchema.Cli.SqlServer/        quad-schema-sqlserver
  QuadSchema.Cli.Postgres/         quad-schema-postgres
  QuadSchema.Cli.Db2IBMi/          quad-schema-db2ibmi
tests/
  QuadSchema.Core.Tests/           QueryGuard unit and bypass-regression tests
  QuadSchema.Provider.Postgres.Tests/   integration tests against a real PostgreSQL
samples/bookstore/                 synthetic schema and the output generated from it
```

The core library has no database driver dependencies. Each provider implements
`ISchemaReader` (and `IQueryRunner` where supported), and each CLI wires one provider
to the shared export service. Adding a platform means adding a provider and a CLI.

---

## Contributing

Issues and pull requests are welcome. See [CONTRIBUTING.md](CONTRIBUTING.md). To report
a security problem, see [SECURITY.md](SECURITY.md), and please don't open a public
issue for it.

## License

[MIT](LICENSE). Third-party dependencies keep their own licenses; notably the IBM Db2
driver is proprietary (see [IBM i notes](#ibm-i-db2-notes)).
