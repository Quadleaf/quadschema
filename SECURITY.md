# Security policy

## Reporting a vulnerability

Please report security problems privately through GitHub's
[private vulnerability reporting](https://github.com/Quadleaf/quadschema/security/advisories/new)
("Report a vulnerability" on the Security tab). Don't open a public issue.

Include what you found, how to reproduce it, and which CLI / database platform is
affected. We'll acknowledge the report, keep you updated, and credit you in the fix
unless you'd rather stay anonymous.

## Scope

Of particular interest:

- Any input that makes the `query` command change data, schema, server state or files
  (a bypass of `QueryGuard` or of the Postgres read-only transaction)
- Credentials leaking to the command line, logs, output files or error messages
- Writing files outside the requested output path

Out of scope: problems that need an already-privileged database account to cause harm
on purpose (QuadSchema documents that a read-only account is the real boundary), and
vulnerabilities in third-party drivers, which should go to their maintainers.

## Supported versions

Only the latest commit on `main` is supported until versioned releases are published.
