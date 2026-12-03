# Samples

Everything here is synthetic. `bookstore/schema.sql` defines a small fictional
PostgreSQL schema (no data), and the other files are exactly what QuadSchema produced
from it.

| File | Command |
|---|---|
| `bookstore/bookstore.json` | `export` (JSON) |
| `bookstore/bookstore-erd.md` | `export --format mermaid-md` |
| `bookstore/bookstore-erd-compact.md` | `export --format mermaid-md --compact` |

## Regenerate

```bash
docker run --rm -d --name qs-sample -e POSTGRES_PASSWORD=postgres -p 5432:5432 postgres:17.6
docker exec qs-sample psql -U postgres -c "CREATE DATABASE bookstore_sample"
docker exec -i qs-sample psql -U postgres -d bookstore_sample < samples/bookstore/schema.sql

export PG_PASSWORD=postgres
for args in "--output samples/bookstore/bookstore.json" \
            "--format mermaid-md --output samples/bookstore/bookstore-erd.md" \
            "--format mermaid-md --compact --output samples/bookstore/bookstore-erd-compact.md"; do
  dotnet run --project src/QuadSchema.Cli.Postgres -- export \
    --host localhost --database bookstore_sample --user postgres --password-env PG_PASSWORD \
    --schema bookstore $args
done

docker stop qs-sample
```
