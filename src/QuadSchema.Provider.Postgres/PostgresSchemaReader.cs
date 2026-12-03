using Npgsql;
using QuadSchema.Core.Abstractions;
using QuadSchema.Core.Mapping;
using QuadSchema.Core.Models;

namespace QuadSchema.Provider.Postgres;

/// <summary>
/// Reads schema metadata from PostgreSQL using information_schema and pg_catalog.
/// </summary>
public class PostgresSchemaReader : ISchemaReader
{
    private NpgsqlConnection? _connection;

    public string Platform => "Postgres";

    public async Task<bool> ConnectAsync(string connectionString, CancellationToken ct = default)
    {
        _connection = new NpgsqlConnection(connectionString);
        await _connection.OpenAsync(ct);
        return _connection.State == System.Data.ConnectionState.Open;
    }

    public async Task DisconnectAsync()
    {
        if (_connection is not null)
        {
            await _connection.CloseAsync();
            await _connection.DisposeAsync();
            _connection = null;
        }
    }

    public async Task<List<string>> GetSchemasAsync(CancellationToken ct = default)
    {
        EnsureConnected();

        const string sql = """
            SELECT schema_name
            FROM information_schema.schemata
            WHERE schema_name NOT IN ('pg_catalog', 'information_schema', 'pg_toast')
              AND schema_name NOT LIKE 'pg_temp_%'
              AND schema_name NOT LIKE 'pg_toast_temp_%'
            ORDER BY schema_name
            """;

        await using var cmd = new NpgsqlCommand(sql, _connection);
        await using var reader = await cmd.ExecuteReaderAsync(ct);

        var schemas = new List<string>();
        while (await reader.ReadAsync(ct))
        {
            schemas.Add(reader.GetString(0));
        }
        return schemas;
    }

    public async Task<List<TableSchema>> GetTablesAsync(SchemaReaderOptions options, CancellationToken ct = default)
    {
        EnsureConnected();

        var tables = await ReadTablesAsync(options, ct);

        foreach (var table in tables)
        {
            table.Columns = await ReadColumnsAsync(table.Schema, table.Name, ct);

            if (options.IncludeIndexes)
            {
                var (pk, indexes) = await ReadIndexesAsync(table.Schema, table.Name, ct);
                table.PrimaryKey = pk;
                table.Indexes = indexes;

                if (table.PrimaryKey is not null)
                {
                    var pkColumns = table.PrimaryKey.Columns.Select(k => k.ColumnName).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    foreach (var col in table.Columns.Where(c => pkColumns.Contains(c.Name)))
                        col.IsPrimaryKey = true;
                }
            }

            table.ForeignKeys = options.IncludeRelationships
                ? await ReadForeignKeysAsync(table.Schema, table.Name, ct)
                : [];
        }

        return tables;
    }

    public async Task<List<ViewSchema>> GetViewsAsync(SchemaReaderOptions options, CancellationToken ct = default)
    {
        EnsureConnected();

        var sql = """
            SELECT table_schema, table_name
            FROM information_schema.views
            WHERE table_schema NOT IN ('pg_catalog', 'information_schema')
            """;

        var (whereClauses, parameters) = BuildSchemaFilter(options, "table_schema");
        foreach (var clause in whereClauses)
            sql += " AND " + clause;
        sql += " ORDER BY table_schema, table_name";

        await using var cmd = new NpgsqlCommand(sql, _connection);
        foreach (var p in parameters) cmd.Parameters.Add(p);
        await using var reader = await cmd.ExecuteReaderAsync(ct);

        var views = new List<ViewSchema>();
        while (await reader.ReadAsync(ct))
        {
            views.Add(new ViewSchema
            {
                Schema = reader.GetString(0),
                Name = reader.GetString(1),
                ViewType = "View",
            });
        }

        await reader.CloseAsync();

        foreach (var view in views)
        {
            view.Columns = await ReadColumnsAsync(view.Schema!, view.Name, ct);
        }

        return views;
    }

    public async Task<List<RelationshipSchema>> GetRelationshipsAsync(SchemaReaderOptions options, CancellationToken ct = default)
    {
        EnsureConnected();

        var sql = """
            SELECT
                ccu.table_schema AS primary_schema,
                ccu.table_name AS primary_table,
                ccu.column_name AS primary_column,
                kcu.table_schema AS foreign_schema,
                kcu.table_name AS foreign_table,
                kcu.column_name AS foreign_column,
                tc.constraint_name
            FROM information_schema.table_constraints tc
            JOIN information_schema.key_column_usage kcu
                ON tc.constraint_name = kcu.constraint_name
                AND tc.table_schema = kcu.table_schema
            JOIN information_schema.constraint_column_usage ccu
                ON tc.constraint_name = ccu.constraint_name
                AND tc.table_schema = ccu.table_schema
            WHERE tc.constraint_type = 'FOREIGN KEY'
            """;

        var (whereClauses, parameters) = BuildSchemaFilter(options, "kcu.table_schema");
        foreach (var clause in whereClauses)
            sql += " AND " + clause;
        sql += " ORDER BY tc.constraint_name, kcu.ordinal_position";

        await using var cmd = new NpgsqlCommand(sql, _connection);
        foreach (var p in parameters) cmd.Parameters.Add(p);
        await using var reader = await cmd.ExecuteReaderAsync(ct);

        var relationships = new List<RelationshipSchema>();
        while (await reader.ReadAsync(ct))
        {
            relationships.Add(new RelationshipSchema
            {
                PrimarySchema = reader.GetString(0),
                PrimaryTable = reader.GetString(1),
                PrimaryColumn = reader.GetString(2),
                ForeignSchema = reader.GetString(3),
                ForeignTable = reader.GetString(4),
                ForeignColumn = reader.GetString(5),
                ConstraintName = reader.GetString(6),
                RelationshipType = "OneToMany",
            });
        }

        return relationships;
    }

    // ── Private helpers ──────────────────────────────────────────────

    private async Task<List<TableSchema>> ReadTablesAsync(SchemaReaderOptions options, CancellationToken ct)
    {
        var sql = """
            SELECT
                t.table_schema,
                t.table_name,
                obj_description(c.oid) AS table_description
            FROM information_schema.tables t
            LEFT JOIN pg_catalog.pg_class c
                ON c.relname = t.table_name
            LEFT JOIN pg_catalog.pg_namespace n
                ON n.nspname = t.table_schema AND n.oid = c.relnamespace
            WHERE t.table_type = 'BASE TABLE'
              AND t.table_schema NOT IN ('pg_catalog', 'information_schema')
            """;

        var (whereClauses, parameters) = BuildSchemaAndTableFilter(options, "t.table_schema", "t.table_name");
        foreach (var clause in whereClauses)
            sql += " AND " + clause;

        sql += " ORDER BY t.table_schema, t.table_name";

        await using var cmd = new NpgsqlCommand(sql, _connection);
        foreach (var p in parameters) cmd.Parameters.Add(p);
        await using var reader = await cmd.ExecuteReaderAsync(ct);

        var tables = new List<TableSchema>();
        while (await reader.ReadAsync(ct))
        {
            tables.Add(new TableSchema
            {
                Schema = reader.GetString(0),
                Name = reader.GetString(1),
                Description = reader.IsDBNull(2) ? null : reader.GetString(2),
                TableType = "Table",
            });
        }

        if (options.IncludeStatistics)
        {
            await reader.CloseAsync();
            await LoadTableStatisticsAsync(tables, ct);
        }

        return tables;
    }

    private async Task LoadTableStatisticsAsync(List<TableSchema> tables, CancellationToken ct)
    {
        const string sql = """
            SELECT
                schemaname,
                relname,
                n_live_tup,
                pg_total_relation_size(schemaname || '.' || relname)
            FROM pg_stat_user_tables
            """;

        await using var cmd = new NpgsqlCommand(sql, _connection);
        await using var reader = await cmd.ExecuteReaderAsync(ct);

        var stats = new Dictionary<(string schema, string table), (long rows, long size)>();
        while (await reader.ReadAsync(ct))
        {
            var schema = reader.GetString(0);
            var table = reader.GetString(1);
            var rows = reader.GetInt64(2);
            var size = reader.GetInt64(3);
            stats[(schema, table)] = (rows, size);
        }

        foreach (var table in tables)
        {
            if (stats.TryGetValue((table.Schema, table.Name), out var s))
            {
                table.RowCount = s.rows;
                table.DataSizeBytes = s.size;
            }
        }
    }

    private async Task<List<ColumnSchema>> ReadColumnsAsync(string schema, string tableName, CancellationToken ct)
    {
        const string sql = """
            SELECT
                c.column_name,
                c.ordinal_position,
                c.udt_name,
                c.character_maximum_length,
                c.numeric_precision,
                c.numeric_scale,
                c.is_nullable,
                c.column_default,
                c.is_identity,
                c.is_generated,
                col_description(pgc.oid, c.ordinal_position) AS column_description
            FROM information_schema.columns c
            LEFT JOIN pg_catalog.pg_class pgc
                ON pgc.relname = c.table_name
            LEFT JOIN pg_catalog.pg_namespace pgn
                ON pgn.nspname = c.table_schema AND pgn.oid = pgc.relnamespace
            WHERE c.table_schema = @schema AND c.table_name = @table
            ORDER BY c.ordinal_position
            """;

        await using var cmd = new NpgsqlCommand(sql, _connection);
        cmd.Parameters.AddWithValue("@schema", schema);
        cmd.Parameters.AddWithValue("@table", tableName);
        await using var reader = await cmd.ExecuteReaderAsync(ct);

        var columns = new List<ColumnSchema>();
        while (await reader.ReadAsync(ct))
        {
            var nativeType = reader.GetString(2);

            var col = new ColumnSchema
            {
                Name = reader.GetString(0),
                OrdinalPosition = reader.GetInt32(1),
                NativeType = nativeType,
                NormalizedType = NormalizedTypeMapper.Normalize(Platform, nativeType),
                Length = reader.IsDBNull(3) ? null : reader.GetInt32(3),
                NumericPrecision = reader.IsDBNull(4) ? null : reader.GetInt32(4),
                NumericScale = reader.IsDBNull(5) ? null : reader.GetInt32(5),
                IsNullable = reader.GetString(6) == "YES",
                DefaultValue = reader.IsDBNull(7) ? null : reader.GetString(7),
                IsIdentity = !reader.IsDBNull(8) && reader.GetString(8) == "YES",
                IsComputed = !reader.IsDBNull(9) && reader.GetString(9) != "NEVER",
                Description = reader.IsDBNull(10) ? null : reader.GetString(10),
            };

            columns.Add(col);
        }

        return columns;
    }

    private async Task<(PrimaryKeySchema? pk, List<IndexSchema> indexes)> ReadIndexesAsync(
        string schema, string tableName, CancellationToken ct)
    {
        const string sql = """
            SELECT
                i.relname AS index_name,
                ix.indisunique,
                ix.indisprimary,
                a.attname AS column_name,
                array_position(ix.indkey, a.attnum) AS key_position,
                am.amname AS index_type,
                obj_description(i.oid) AS index_description
            FROM pg_catalog.pg_index ix
            JOIN pg_catalog.pg_class t ON t.oid = ix.indrelid
            JOIN pg_catalog.pg_class i ON i.oid = ix.indexrelid
            JOIN pg_catalog.pg_namespace n ON n.oid = t.relnamespace
            JOIN pg_catalog.pg_am am ON am.oid = i.relam
            JOIN pg_catalog.pg_attribute a ON a.attrelid = t.oid AND a.attnum = ANY(ix.indkey)
            WHERE n.nspname = @schema AND t.relname = @table
            ORDER BY i.relname, array_position(ix.indkey, a.attnum)
            """;

        await using var cmd = new NpgsqlCommand(sql, _connection);
        cmd.Parameters.AddWithValue("@schema", schema);
        cmd.Parameters.AddWithValue("@table", tableName);
        await using var reader = await cmd.ExecuteReaderAsync(ct);

        PrimaryKeySchema? pk = null;
        var indexMap = new Dictionary<string, IndexSchema>(StringComparer.OrdinalIgnoreCase);

        while (await reader.ReadAsync(ct))
        {
            var indexName = reader.GetString(0);
            var isUnique = reader.GetBoolean(1);
            var isPrimary = reader.GetBoolean(2);
            var columnName = reader.GetString(3);
            var keyPosition = reader.GetInt32(4);
            var indexType = reader.GetString(5);
            var description = reader.IsDBNull(6) ? null : reader.GetString(6);

            var keyCol = new KeyColumnSchema
            {
                ColumnName = columnName,
                Position = keyPosition,
                SortOrder = "ASC", // pg_index doesn't expose per-column sort in a simple way
            };

            if (isPrimary)
            {
                pk ??= new PrimaryKeySchema { ConstraintName = indexName };
                pk.Columns.Add(keyCol);
            }
            else
            {
                if (!indexMap.TryGetValue(indexName, out var index))
                {
                    index = new IndexSchema
                    {
                        Name = indexName,
                        Description = description,
                        IsUnique = isUnique,
                        IndexType = indexType,  // btree, hash, gin, gist, etc.
                    };
                    indexMap[indexName] = index;
                }
                index.Columns.Add(keyCol);
            }
        }

        return (pk, indexMap.Values.ToList());
    }

    private async Task<List<ForeignKeySchema>> ReadForeignKeysAsync(string schema, string tableName, CancellationToken ct)
    {
        const string sql = """
            SELECT
                tc.constraint_name,
                ccu.table_schema AS referenced_schema,
                ccu.table_name AS referenced_table,
                kcu.column_name,
                ccu.column_name AS referenced_column
            FROM information_schema.table_constraints tc
            JOIN information_schema.key_column_usage kcu
                ON tc.constraint_name = kcu.constraint_name
                AND tc.table_schema = kcu.table_schema
            JOIN information_schema.constraint_column_usage ccu
                ON tc.constraint_name = ccu.constraint_name
                AND tc.table_schema = ccu.table_schema
            WHERE tc.constraint_type = 'FOREIGN KEY'
              AND tc.table_schema = @schema
              AND tc.table_name = @table
            ORDER BY tc.constraint_name, kcu.ordinal_position
            """;

        await using var cmd = new NpgsqlCommand(sql, _connection);
        cmd.Parameters.AddWithValue("@schema", schema);
        cmd.Parameters.AddWithValue("@table", tableName);
        await using var reader = await cmd.ExecuteReaderAsync(ct);

        var fkMap = new Dictionary<string, ForeignKeySchema>(StringComparer.OrdinalIgnoreCase);

        while (await reader.ReadAsync(ct))
        {
            var constraintName = reader.GetString(0);
            if (!fkMap.TryGetValue(constraintName, out var fk))
            {
                fk = new ForeignKeySchema
                {
                    ConstraintName = constraintName,
                    ReferencedSchema = reader.GetString(1),
                    ReferencedTable = reader.GetString(2),
                };
                fkMap[constraintName] = fk;
            }

            fk.ColumnPairs.Add(new ForeignKeyColumnPair
            {
                Column = reader.GetString(3),
                ReferencedColumn = reader.GetString(4),
            });
        }

        return fkMap.Values.ToList();
    }

    // ── Filter builders ──────────────────────────────────────────────

    private static (List<string> clauses, List<NpgsqlParameter> parameters) BuildSchemaFilter(
        SchemaReaderOptions options, string schemaColumn)
    {
        var clauses = new List<string>();
        var parameters = new List<NpgsqlParameter>();

        if (options.Schemas.Count == 1)
        {
            clauses.Add($"{schemaColumn} = @schemaFilter");
            parameters.Add(new NpgsqlParameter("@schemaFilter", options.Schemas[0]));
        }
        else if (options.Schemas.Count > 1)
        {
            var inParams = options.Schemas.Select((s, i) => $"@sf{i}").ToList();
            clauses.Add($"{schemaColumn} IN ({string.Join(", ", inParams)})");
            for (var i = 0; i < options.Schemas.Count; i++)
                parameters.Add(new NpgsqlParameter($"@sf{i}", options.Schemas[i]));
        }

        return (clauses, parameters);
    }

    private static (List<string> clauses, List<NpgsqlParameter> parameters) BuildSchemaAndTableFilter(
        SchemaReaderOptions options, string schemaColumn, string tableColumn)
    {
        var (clauses, parameters) = BuildSchemaFilter(options, schemaColumn);

        if (options.Tables.Count == 1)
        {
            clauses.Add($"{tableColumn} = @tableFilter");
            parameters.Add(new NpgsqlParameter("@tableFilter", options.Tables[0]));
        }
        else if (options.Tables.Count > 1)
        {
            var inParams = options.Tables.Select((t, i) => $"@tf{i}").ToList();
            clauses.Add($"{tableColumn} IN ({string.Join(", ", inParams)})");
            for (var i = 0; i < options.Tables.Count; i++)
                parameters.Add(new NpgsqlParameter($"@tf{i}", options.Tables[i]));
        }
        else if (!string.IsNullOrWhiteSpace(options.TableFilter))
        {
            clauses.Add($"{tableColumn} LIKE @tablePattern");
            parameters.Add(new NpgsqlParameter("@tablePattern", options.TableFilter.Replace("*", "%")));
        }

        return (clauses, parameters);
    }

    private void EnsureConnected()
    {
        if (_connection is null || _connection.State != System.Data.ConnectionState.Open)
            throw new InvalidOperationException("Not connected. Call ConnectAsync first.");
    }

    public void Dispose()
    {
        _connection?.Dispose();
        _connection = null;
    }
}
