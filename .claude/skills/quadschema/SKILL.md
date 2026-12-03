---
description: Use when the user wants to run read-only SELECT queries, schema exports, or library/schema listings against IBM i (DB2), SQL Server, or Postgres databases via QuadSchema. Triggers include "QuadSchema", "quad-schema", "Quadschema", any ad-hoc SELECT request the user wants run safely against a production database, or any request for a database's schema as JSON or a Mermaid ERD.
when_to_use: User wants to inspect a database (look up specific records, see schema, list libraries/schemas) without going to a separate IDE; user pastes SQL and asks to run it; user wants a Mermaid ERD diagram of a schema; user wants a JSON schema document for downstream consumption (AI agents, code generators, migration tools). Note this tool is SELECT-only - for inserts/updates/DDL, redirect to the appropriate write path.
allowed-tools: Bash, Read, Write
---

# QuadSchema - read-only SQL + schema export CLI

QuadSchema is a .NET CLI tool family that exposes three databases (IBM i / DB2, SQL Server, Postgres) behind a uniform interface with **strict read-only guarantees**. Three CLIs ship, one per platform. All three have `export` and a discovery command (`list-libraries` / `list-schemas`); the IBM i and Postgres CLIs also have `query`. SQL Server does not have `query` yet.

Use this skill when the user wants to:
- Look up specific records (`query` command, single SELECT)
- Pull schema metadata as JSON or a Mermaid ERD (`export` command)
- See what libraries/schemas exist on a server (`list-libraries` / `list-schemas`)

**Do not use this skill for writes.** QuadSchema rejects anything that isn't a single `SELECT`/`WITH`/`VALUES` statement - see "Safety guard" below. For inserts/updates/DDL, point the user back at their normal write path.

---

## The three CLIs

| Platform | Project | Tool name (when installed) |
|---|---|---|
| IBM i / DB2 for i | `QuadSchema.Cli.Db2IBMi` | `quad-schema-db2ibmi` |
| SQL Server | `QuadSchema.Cli.SqlServer` | `quad-schema-sqlserver` |
| Postgres | `QuadSchema.Cli.Postgres` | `quad-schema-postgres` |

## Invocation

If installed as a dotnet global tool, use the tool name directly:

```bash
quad-schema-db2ibmi <command> --server ... --user ... --password-env DB2_PASSWORD
```

If not installed (running from source during development), invoke via `dotnet run` from the source repo:

```bash
dotnet run --project <repo-root>/src/QuadSchema.Cli.Db2IBMi -- <command> --server ... --user ... --password-env DB2_PASSWORD
```

Check first whether the user has the global tool or wants to run from source. When in doubt, ask.

## Connection & password handling - **non-negotiable**

- The password is **always passed via environment variable**, never inline. The CLI takes `--password-env <ENVVAR_NAME>` and reads the password from that variable.
- Before invoking, ensure the env var is set in the user's shell. PowerShell: `$env:DB2_PASSWORD = "..."`. Bash: `export DB2_PASSWORD="..."`.
- Never echo, log, or persist the password. Never include it in a script you commit. Never write it to a file.
- The internal connection string is `Server={server};Database={database};UserID={user};Password={password};` (varies by platform) - the CLI builds this; you don't.

## Common options across commands

| Option | Notes |
|---|---|
| `--server` | Hostname or IP (IBM i, SQL Server). IBM i can include a port: `ibmi.example.com:446`. Postgres uses `--host` and `--port` instead. |
| `--user` | Username. |
| `--password-env` | **Name** of the env var holding the password - not the password itself. |
| `--database` | Database name. IBM i default is `*LOCAL`. |
| `--library` (IBM i) / `--schema` (SQL Server, Postgres) | Library/schema filter (comma-separated, repeatable). |
| `--verbose` | Diagnostic info to stderr. Doesn't pollute stdout (JSON stays clean). |

---

## Command 1: `query` - run a read-only SELECT

The most-used command for ad-hoc lookups, debugging, and pulling small result sets as JSON.

### Signature

```bash
quad-schema-db2ibmi query \
  --server <host> \
  --user <user> \
  --password-env <ENVVAR> \
  [--database <db>] \
  [--sql "SELECT ..."]            # OR --sql-file path/to/q.sql OR pipe SQL on stdin
  [--max-rows 1000]               # default 1000
  [--timeout 30]                  # seconds, default 30
  [--include-normalized-type]     # off by default
  [--output result.json]          # default: stdout
  [--pretty]                      # default true
  [--verbose]
```

### Three ways to supply the SQL

1. **Inline:** `--sql "SELECT * FROM ..."` - for short queries
2. **File:** `--sql-file ./query.sql` - for longer queries kept in a file (prefer this for anything more than one line; commits well to git)
3. **Stdin:** pipe SQL in - useful when generating SQL from another tool

### Output format

A `QueryResult` JSON object:

```json
{
  "Columns": [
    { "Name": "OrderId", "NativeType": "INTEGER", "NormalizedType": "int32" },
    { "Name": "CustomerName", "NativeType": "VARCHAR", "NormalizedType": "string" }
  ],
  "Rows": [
    [ 1001, "ACME Corp" ],
    [ 1002, "Globex" ]
  ],
  "RowCount": 2,
  "Truncated": false,
  "ElapsedMs": 142
}
```

Notes:
- Rows are positional `object?[]` aligned to `Columns`. Null cells come through as JSON `null`.
- `Truncated: true` means more rows existed but were discarded because `RowCount == MaxRows`. Bump `--max-rows` and rerun.
- `NormalizedType` only appears when `--include-normalized-type` is passed.

### Safety guard (`QueryGuard`)

Every query passes through a string-based guard before execution. The guard rejects anything that isn't a single read. You will see exit code **3** and a JSON error to stderr if rejected. Rejection reasons (stable string codes - useful for branching in tool consumers):

| Reason | Means |
|---|---|
| `empty-query` | Whitespace-only or pure comments |
| `disallowed-statement-type` | First token isn't `SELECT`, `WITH`, or `VALUES` |
| `multiple-statements` | Contains a `;` separator with more SQL after |
| `select-into` | `SELECT ... INTO target_table` - that's a write |
| `side-effecting-routine` | References a known dangerous routine (e.g. DB2 IBM i's `QSYS2.QCMDEXC`) |
| `forbidden-keyword` | Contains `UPDATE`/`INSERT`/`DELETE`/DDL even inside a CTE |
| `input-too-long` | Exceeded max input length |
| `malformed-query` | Unterminated quote or comment, nested block comment, or another construct the guard can't classify safely |

If a legitimate read gets rejected, the fix is in the query, not the guard - restructure to a plain `SELECT`.

**What enforces read-only, per platform:**

- **Postgres:** the guard, plus server-side enforcement: the query runs in a `READ ONLY` transaction (always rolled back) on a session whose default is read-only, and it is sent as a single protocol message so the server refuses a second statement. Functions that act outside the transaction (e.g. `dblink`) are only covered by the guard's denylist.
- **IBM i (DB2):** the guard only. A database-side read-only transaction would need journaling on every referenced object, including the unjournaled system catalogs. User-defined functions with side effects are not detected. Use a user profile with read-only (`*USE`) authority.

On any platform, the strongest boundary is a database account that can only read. Recommend one when the user is pointing at production.

### Useful idioms for DB2 / IBM i

These are quirks of DB2 for IBM i, not of QuadSchema itself, but they bite often enough to be worth recording:

- **Prefer long mixed-case SQL aliases over short system names** - DBAs typically maintain the long aliases as the application-facing surface and want application SQL to use them. The 10-char system names exist for the OS and catalog queries; application SQL should stick to the long aliases.
- **Mixed-case SQL identifiers must be double-quoted.** Unquoted schema / table / column names get uppercased by the SQL parser. Errors you'll see when this is wrong: `SQL0204N "..." is undefined` (table/schema) or `SQL0205N column "..." is not defined` (column). When writing multi-line SQL, **prefer a `--sql-file` over `--sql`** so the quotes stay readable; nested escaping for shell + JSON + SQL quickly becomes a tangle.
- **`CHGLIBL` is not available via QuadSchema's `query` command.** The conventional IBM i pattern is `SET SCHEMA DEFAULT; CALL QSYS2.QCMDEXC('CHGLIBL LIBL(...)');` followed by unqualified table references. QuadSchema's `QueryGuard` blocks `QSYS2.QCMDEXC` as a `side-effecting-routine`, so this pattern fails immediately. QuadSchema's `query` command has a `--current-schema` flag that injects `CurrentSchema=...` into the connection string - but the `Net.IBM.Data.Db2` driver uppercases that value before resolving, so it only works for **short uppercase schemas** (e.g. `MYLIB`), not for long mixed-case SQL aliases. **Workaround for long mixed-case schemas**: qualify the FROM clause and alias the table TO its own unqualified name:
  ```sql
  FROM "MySchema"."MyTable" AS "MyTable"
  ```
  This way unqualified column refs like `"MyTable"."Column"` resolve to the alias instead of falling back to `QSYS`. Within that workaround the rest of the conventional pattern still applies - no short character aliases, full table names repeated in JOIN ON clauses.
- **DRDA port `:446` may need to be explicit.** The `Net.IBM.Data.Db2` driver QuadSchema uses defaults to DRDA on port 446. If the default resolution fails with `SQL30081N ... protocol error 10061 Connection refused`, pass the port explicitly: `--server <host>:446`. (Some IBM i partitions also expose IBM i Access services on port 8471 - that's a different protocol used by the older `IBM.Data.DB2.iSeries` driver and is NOT what QuadSchema uses.)
- **Multi-join queries with long quoted schema prefixes must alias every table.** Bare table names in `ON` clauses resolve to `QSYS` and fail with `SQL0204`. Use short aliases (`t`, `d`, `p`, ...) everywhere.
- **`VARCHAR FOR BIT DATA` columns** (often UUID / system-generated IDs) come back as base64 or hex in `QueryResult`. If the user needs to compare a `BIT DATA` value, ask them for the binary form, not a string interpretation.
- **SQL errors are diagnostic - read what they re-qualify.** When an `SQL0204` / `SQL0205` reports a different qualified name than what you submitted (e.g. you wrote `"MyLongSchema"."MyTable"` but the error says `MYLIB.MyTable` is the missing column), the parser is telling you that your mixed-case SQL schema resolved correctly and is an alias for the system library `MYLIB`. Useful confirmation that you're hitting the right place; the remaining fix is usually on the column you got wrong.
- **User IDs are case-insensitive on IBM i but stored uppercase.** Authentication will accept `jdoe` or `JDOE`. SQL identifier comparisons normalize to upper. Connection-refused errors before auth (`10060` / `10061` / `SQL30081N`) are network or port issues, not credential issues.
- **Cross-environment safety**: when the user mentions production, confirm before running anything that could be misinterpreted. The QueryGuard prevents writes, but a runaway full-table scan against a hot production table can still cause concurrency pressure.

### Worked example

User: *"can we see the most recent five orders for customer 1042?"*

Approach:
1. Confirm env var is set: `$env:DB_PASSWORD` (or whatever name the user prefers).
2. For one-liners, use `--sql` inline. For anything multi-line, write the SQL to a file under the project's `sql/` directory (better than inline; lives in git; reproducible).
3. Invoke.

```bash
# PowerShell
$env:DB_PASSWORD = "<set out-of-band>"
quad-schema-postgres query `
  --host localhost `
  --database salesdb `
  --user report_reader `
  --password-env DB_PASSWORD `
  --sql "SELECT order_id, ordered_at, total FROM sales.orders WHERE customer_id = 1042 ORDER BY ordered_at DESC LIMIT 5"
```

For larger queries kept in a file:

```bash
quad-schema-db2ibmi query `
  --server ibmi.example.com `
  --user QUSER `
  --password-env DB2_PASSWORD `
  --sql-file ./sql/recent-orders-by-customer.sql `
  --max-rows 100 `
  --output ./runs/recent-orders.json
```

---

## Command 2: `export` - read schema → JSON or Mermaid ERD

Use when the user wants the schema metadata (tables, columns, indexes, FKs, relationships) of a library/schema as a structured document.

```bash
quad-schema-db2ibmi export \
  --server <host> --library MYLIB --user QUSER --password-env DB2_PASSWORD \
  [--format json|mermaid|mermaid-md] \    # default json
  [--tables T1,T2] [--table-filter "ORD*"] \
  [--output schema.json | --output-dir schemas/] \
  [--include-views] [--include-indexes] [--include-relationships] \
  [--include-stats]                       # row counts + sizes; off by default
```

Format options:
- `json` - full `DatabaseSchema` document with metadata, tables, views, relationships
- `mermaid` - raw Mermaid `erDiagram` text suitable for piping into a renderer
- `mermaid-md` - Mermaid wrapped in a markdown code fence; drop directly into a wiki / GitHub doc

Use JSON when you need columns, types, descriptions, foreign keys for downstream consumption. Use Mermaid when the user wants a diagram for a slide or design document.

Don't run `--include-stats` against very large libraries - it does full row counts.

### Compact ERD mode

For large schemas where a full ERD becomes unreadable, add `--compact` to the Mermaid output. Compact mode shows relationship lines and primary-key columns only, skipping non-key column lists.

## Command 3: `list-libraries` (IBM i) / `list-schemas` (SQL Server, Postgres)

Cheap discovery. Use when you don't yet know what libraries the user has access to.

```bash
quad-schema-db2ibmi list-libraries --server ibmi.example.com --user QUSER --password-env DB2_PASSWORD
```

Returns one library name per line to stdout. Good first call before an `export` or a `query` against an unfamiliar partition.

---

## Output handling

- **For ad-hoc exploration**, let JSON go to stdout and read it inline (or pipe through `jq` etc.).
- **For structured artifacts**, write to `--output <path>`. Suggested destinations:
  - The project's `sql/` directory for queries committed to git
  - The project's `runs/` directory for query result artifacts (use a `.gitignore` if outputs shouldn't be committed)
  - A scratch path under the user's temp directory if truly throwaway
- **Treat outputs as you would the source data.** If you queried sensitive tables, the JSON output is just as sensitive. Don't write it to a path that could be committed or shared without scrubbing first.

## Debugging a query that's misbehaving

| Symptom | Likely cause | Fix |
|---|---|---|
| Exit code 3 with `disallowed-statement-type` | Statement starts with `DECLARE`, `CREATE`, `--` followed by SQL, or something else not `SELECT`/`WITH`/`VALUES` | Strip comment-prefix or restructure as plain SELECT |
| Exit code 3 with `multiple-statements` | Got a stray semicolon mid-query | Remove inner `;` or split into separate query files |
| `SQL0204` from server (DB2 for i) | Bare table names with long quoted schema prefixes | Add aliases on every table |
| `Truncated: true` in output | Hit `--max-rows` | Bump `--max-rows` or narrow `WHERE` |
| Hang / timeout | `--timeout` exceeded (default 30s; Postgres only, the IBM i CLI ignores it) | Increase `--timeout`, or rewrite query to avoid full-table scan |
| Empty result on a known-populated table | Wrong library/schema on path | Verify with `list-libraries`/`list-schemas` first |

## What this skill does NOT do

- **No writes.** Inserts/updates/DDL are blocked by the QueryGuard. If the user needs to mutate data, redirect them.
- **No direct DB access from inside Claude.** QuadSchema runs in the user's shell using their credentials and network. Claude can write the command but the user (or Claude via the `Bash` tool with their env vars set) executes it.
- **No password discovery.** The user is responsible for setting their chosen env var (e.g., `$env:DB_PASSWORD`) out-of-band before any invocation.

## Reference paths (in this repo)

- Source: `src/QuadSchema.Cli.Db2IBMi/`, `src/QuadSchema.Cli.SqlServer/`, `src/QuadSchema.Cli.Postgres/`
- Domain models: `src/QuadSchema.Core/Models/`
- Safety guard implementation: `src/QuadSchema.Core/Services/QueryGuard.cs`
- Sample exported schemas: `samples/`
