using Microsoft.Data.SqlClient;
using QuadSchema.Core.Abstractions;
using QuadSchema.Core.Mapping;
using QuadSchema.Core.Models;

namespace QuadSchema.Provider.SqlServer;

/// <summary>
/// Reads schema metadata from SQL Server using INFORMATION_SCHEMA and sys.* catalog views.
/// </summary>
public class SqlServerSchemaReader : ISchemaReader
{
    private SqlConnection? _connection;

    public string Platform => "SqlServer";

    public async Task<bool> ConnectAsync(string connectionString, CancellationToken ct = default)
    {
        _connection = new SqlConnection(connectionString);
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

        const string sql = "SELECT SCHEMA_NAME FROM INFORMATION_SCHEMA.SCHEMATA ORDER BY SCHEMA_NAME";
        await using var cmd = new SqlCommand(sql, _connection);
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
            }

            table.ForeignKeys = options.IncludeRelationships
                ? await ReadForeignKeysAsync(table.Schema, table.Name, ct)
                : [];

            // Mark primary key columns
            if (table.PrimaryKey is not null)
            {
                var pkColumns = table.PrimaryKey.Columns.Select(k => k.ColumnName).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var col in table.Columns.Where(c => pkColumns.Contains(c.Name)))
                {
                    col.IsPrimaryKey = true;
                }
            }
        }

        return tables;
    }

    public async Task<List<ViewSchema>> GetViewsAsync(SchemaReaderOptions options, CancellationToken ct = default)
    {
        EnsureConnected();

        var sql = """
            SELECT TABLE_SCHEMA, TABLE_NAME
            FROM INFORMATION_SCHEMA.VIEWS
            """;
        var (whereClauses, parameters) = BuildSchemaFilter(options, "TABLE_SCHEMA");
        if (whereClauses.Count > 0)
            sql += " WHERE " + string.Join(" AND ", whereClauses);
        sql += " ORDER BY TABLE_SCHEMA, TABLE_NAME";

        await using var cmd = new SqlCommand(sql, _connection);
        foreach (var p in parameters) cmd.Parameters.Add(p);
        await using var reader = await cmd.ExecuteReaderAsync(ct);

        var views = new List<ViewSchema>();
        while (await reader.ReadAsync(ct))
        {
            var view = new ViewSchema
            {
                Schema = reader.GetString(0),
                Name = reader.GetString(1),
                ViewType = "View",
            };
            views.Add(view);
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
                fk.name AS ConstraintName,
                ps.name AS PrimarySchema,
                pt.name AS PrimaryTable,
                pc.name AS PrimaryColumn,
                fs.name AS ForeignSchema,
                ft.name AS ForeignTable,
                fc.name AS ForeignColumn
            FROM sys.foreign_key_columns fkc
            INNER JOIN sys.foreign_keys fk ON fkc.constraint_object_id = fk.object_id
            INNER JOIN sys.tables pt ON fkc.referenced_object_id = pt.object_id
            INNER JOIN sys.schemas ps ON pt.schema_id = ps.schema_id
            INNER JOIN sys.columns pc ON fkc.referenced_object_id = pc.object_id AND fkc.referenced_column_id = pc.column_id
            INNER JOIN sys.tables ft ON fkc.parent_object_id = ft.object_id
            INNER JOIN sys.schemas fs ON ft.schema_id = fs.schema_id
            INNER JOIN sys.columns fc ON fkc.parent_object_id = fc.object_id AND fkc.parent_column_id = fc.column_id
            """;

        var (whereClauses, parameters) = BuildSchemaFilter(options, "fs.name");
        if (whereClauses.Count > 0)
            sql += " WHERE " + string.Join(" AND ", whereClauses);
        sql += " ORDER BY fk.name, fkc.constraint_column_id";

        await using var cmd = new SqlCommand(sql, _connection);
        foreach (var p in parameters) cmd.Parameters.Add(p);
        await using var reader = await cmd.ExecuteReaderAsync(ct);

        var relationships = new List<RelationshipSchema>();
        while (await reader.ReadAsync(ct))
        {
            relationships.Add(new RelationshipSchema
            {
                ConstraintName = reader.GetString(0),
                PrimarySchema = reader.GetString(1),
                PrimaryTable = reader.GetString(2),
                PrimaryColumn = reader.GetString(3),
                ForeignSchema = reader.GetString(4),
                ForeignTable = reader.GetString(5),
                ForeignColumn = reader.GetString(6),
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
                t.TABLE_SCHEMA,
                t.TABLE_NAME,
                ep.value AS TableDescription
            FROM INFORMATION_SCHEMA.TABLES t
            LEFT JOIN sys.tables st ON st.name = t.TABLE_NAME
            LEFT JOIN sys.schemas ss ON ss.name = t.TABLE_SCHEMA AND ss.schema_id = st.schema_id
            LEFT JOIN sys.extended_properties ep ON ep.major_id = st.object_id AND ep.minor_id = 0 AND ep.name = 'MS_Description'
            WHERE t.TABLE_TYPE = 'BASE TABLE'
            """;

        var (whereClauses, parameters) = BuildSchemaAndTableFilter(options, "t.TABLE_SCHEMA", "t.TABLE_NAME");
        foreach (var clause in whereClauses)
            sql += " AND " + clause;

        sql += " ORDER BY t.TABLE_SCHEMA, t.TABLE_NAME";

        await using var cmd = new SqlCommand(sql, _connection);
        foreach (var p in parameters) cmd.Parameters.Add(p);
        await using var reader = await cmd.ExecuteReaderAsync(ct);

        var tables = new List<TableSchema>();
        while (await reader.ReadAsync(ct))
        {
            tables.Add(new TableSchema
            {
                Schema = reader.GetString(0),
                Name = reader.GetString(1),
                Description = reader.IsDBNull(2) ? null : reader.GetValue(2)?.ToString(),
                TableType = "Table",
            });
        }

        // Optionally load row counts and data sizes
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
                s.name AS SchemaName,
                t.name AS TableName,
                p.[rows] AS [RowCount],
                SUM(a.total_pages) * 8 * 1024 AS DataSizeBytes
            FROM sys.tables t
            INNER JOIN sys.schemas s ON t.schema_id = s.schema_id
            INNER JOIN sys.indexes i ON t.object_id = i.object_id
            INNER JOIN sys.partitions p ON i.object_id = p.object_id AND i.index_id = p.index_id
            INNER JOIN sys.allocation_units a ON p.partition_id = a.container_id
            WHERE i.index_id <= 1
            GROUP BY s.name, t.name, p.rows
            """;

        await using var cmd = new SqlCommand(sql, _connection);
        await using var reader = await cmd.ExecuteReaderAsync(ct);

        var stats = new Dictionary<(string schema, string table), (long rows, long size)>(
            EqualityComparer<(string, string)>.Create(
                (a, b) => StringComparer.OrdinalIgnoreCase.Equals(a.Item1, b.Item1) &&
                          StringComparer.OrdinalIgnoreCase.Equals(a.Item2, b.Item2),
                obj => HashCode.Combine(
                    StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Item1),
                    StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Item2))));

        while (await reader.ReadAsync(ct))
        {
            var schema = reader.GetString(0);
            var table = reader.GetString(1);
            var rows = Convert.ToInt64(reader.GetValue(2));
            var size = Convert.ToInt64(reader.GetValue(3));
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
                c.COLUMN_NAME,
                c.ORDINAL_POSITION,
                c.DATA_TYPE,
                c.CHARACTER_MAXIMUM_LENGTH,
                c.NUMERIC_PRECISION,
                c.NUMERIC_SCALE,
                c.IS_NULLABLE,
                c.COLUMN_DEFAULT,
                COLUMNPROPERTY(OBJECT_ID(c.TABLE_SCHEMA + '.' + c.TABLE_NAME), c.COLUMN_NAME, 'IsIdentity') AS IsIdentity,
                COLUMNPROPERTY(OBJECT_ID(c.TABLE_SCHEMA + '.' + c.TABLE_NAME), c.COLUMN_NAME, 'IsComputed') AS IsComputed,
                (SELECT TOP 1 CAST(ep.value AS NVARCHAR(MAX))
                 FROM sys.extended_properties ep
                 INNER JOIN sys.columns sc ON ep.major_id = sc.object_id AND ep.minor_id = sc.column_id
                 WHERE sc.object_id = OBJECT_ID(c.TABLE_SCHEMA + '.' + c.TABLE_NAME)
                   AND sc.name = c.COLUMN_NAME
                   AND ep.name = 'MS_Description') AS ColumnDescription
            FROM INFORMATION_SCHEMA.COLUMNS c
            WHERE c.TABLE_SCHEMA = @schema AND c.TABLE_NAME = @tableName
            ORDER BY c.ORDINAL_POSITION
            """;

        await using var cmd = new SqlCommand(sql, _connection);
        cmd.Parameters.AddWithValue("@schema", schema);
        cmd.Parameters.AddWithValue("@tableName", tableName);
        await using var reader = await cmd.ExecuteReaderAsync(ct);

        var columns = new List<ColumnSchema>();
        while (await reader.ReadAsync(ct))
        {
            var nativeType = reader.GetString(2);

            var col = new ColumnSchema
            {
                Name = reader.GetString(0),
                OrdinalPosition = Convert.ToInt32(reader.GetValue(1)),
                NativeType = nativeType,
                NormalizedType = NormalizedTypeMapper.Normalize(Platform, nativeType),
                Length = reader.IsDBNull(3) ? null : Convert.ToInt32(reader.GetValue(3)),
                NumericPrecision = reader.IsDBNull(4) ? null : Convert.ToInt32(reader.GetValue(4)),
                NumericScale = reader.IsDBNull(5) ? null : Convert.ToInt32(reader.GetValue(5)),
                IsNullable = reader.GetString(6) == "YES",
                DefaultValue = reader.IsDBNull(7) ? null : reader.GetValue(7)?.ToString(),
                IsIdentity = !reader.IsDBNull(8) && Convert.ToBoolean(reader.GetValue(8)),
                IsComputed = !reader.IsDBNull(9) && Convert.ToBoolean(reader.GetValue(9)),
                Description = reader.IsDBNull(10) ? null : reader.GetValue(10)?.ToString(),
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
                i.name AS IndexName,
                i.is_unique,
                i.is_primary_key,
                i.type_desc AS IndexType,
                c.name AS ColumnName,
                ic.key_ordinal AS KeyPosition,
                CASE WHEN ic.is_descending_key = 1 THEN 'DESC' ELSE 'ASC' END AS SortOrder
            FROM sys.indexes i
            INNER JOIN sys.index_columns ic ON i.object_id = ic.object_id AND i.index_id = ic.index_id
            INNER JOIN sys.columns c ON ic.object_id = c.object_id AND ic.column_id = c.column_id
            INNER JOIN sys.tables t ON i.object_id = t.object_id
            INNER JOIN sys.schemas s ON t.schema_id = s.schema_id
            WHERE s.name = @schema AND t.name = @tableName
                AND ic.key_ordinal > 0
            ORDER BY i.index_id, ic.key_ordinal
            """;

        await using var cmd = new SqlCommand(sql, _connection);
        cmd.Parameters.AddWithValue("@schema", schema);
        cmd.Parameters.AddWithValue("@tableName", tableName);
        await using var reader = await cmd.ExecuteReaderAsync(ct);

        PrimaryKeySchema? pk = null;
        var indexMap = new Dictionary<string, IndexSchema>(StringComparer.OrdinalIgnoreCase);

        while (await reader.ReadAsync(ct))
        {
            var indexName = reader.IsDBNull(0) ? null : reader.GetString(0);
            var isUnique = reader.GetBoolean(1);
            var isPrimaryKey = reader.GetBoolean(2);
            var indexType = reader.GetString(3);
            var columnName = reader.GetString(4);
            var keyPosition = Convert.ToInt32(reader.GetValue(5));
            var sortOrder = reader.GetString(6);

            var keyCol = new KeyColumnSchema
            {
                ColumnName = columnName,
                Position = keyPosition,
                SortOrder = sortOrder,
            };

            if (isPrimaryKey)
            {
                pk ??= new PrimaryKeySchema { ConstraintName = indexName };
                pk.Columns.Add(keyCol);
            }
            else if (indexName is not null)
            {
                if (!indexMap.TryGetValue(indexName, out var index))
                {
                    index = new IndexSchema
                    {
                        Name = indexName,
                        IsUnique = isUnique,
                        IndexType = indexType,
                    };
                    indexMap[indexName] = index;
                }
                index.Columns.Add(keyCol);
            }
        }

        return (pk, indexMap.Values.ToList());
    }

    private async Task<List<ForeignKeySchema>> ReadForeignKeysAsync(
        string schema, string tableName, CancellationToken ct)
    {
        const string sql = """
            SELECT
                fk.name AS ConstraintName,
                ps.name AS ReferencedSchema,
                pt.name AS ReferencedTable,
                fc.name AS ColumnName,
                pc.name AS ReferencedColumn
            FROM sys.foreign_key_columns fkc
            INNER JOIN sys.foreign_keys fk ON fkc.constraint_object_id = fk.object_id
            INNER JOIN sys.tables ft ON fkc.parent_object_id = ft.object_id
            INNER JOIN sys.schemas fs ON ft.schema_id = fs.schema_id
            INNER JOIN sys.columns fc ON fkc.parent_object_id = fc.object_id AND fkc.parent_column_id = fc.column_id
            INNER JOIN sys.tables pt ON fkc.referenced_object_id = pt.object_id
            INNER JOIN sys.schemas ps ON pt.schema_id = ps.schema_id
            INNER JOIN sys.columns pc ON fkc.referenced_object_id = pc.object_id AND fkc.referenced_column_id = pc.column_id
            WHERE fs.name = @schema AND ft.name = @tableName
            ORDER BY fk.name, fkc.constraint_column_id
            """;

        await using var cmd = new SqlCommand(sql, _connection);
        cmd.Parameters.AddWithValue("@schema", schema);
        cmd.Parameters.AddWithValue("@tableName", tableName);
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

    private static (List<string> clauses, List<SqlParameter> parameters) BuildSchemaFilter(
        SchemaReaderOptions options, string schemaColumn)
    {
        var clauses = new List<string>();
        var parameters = new List<SqlParameter>();

        if (options.Schemas.Count == 1)
        {
            clauses.Add($"{schemaColumn} = @schemaFilter");
            parameters.Add(new SqlParameter("@schemaFilter", options.Schemas[0]));
        }
        else if (options.Schemas.Count > 1)
        {
            var inParams = options.Schemas.Select((s, i) => $"@sf{i}").ToList();
            clauses.Add($"{schemaColumn} IN ({string.Join(", ", inParams)})");
            for (var i = 0; i < options.Schemas.Count; i++)
                parameters.Add(new SqlParameter($"@sf{i}", options.Schemas[i]));
        }

        return (clauses, parameters);
    }

    private static (List<string> clauses, List<SqlParameter> parameters) BuildSchemaAndTableFilter(
        SchemaReaderOptions options, string schemaColumn, string tableColumn)
    {
        var (clauses, parameters) = BuildSchemaFilter(options, schemaColumn);

        if (options.Tables.Count == 1)
        {
            clauses.Add($"{tableColumn} = @tableFilter");
            parameters.Add(new SqlParameter("@tableFilter", options.Tables[0]));
        }
        else if (options.Tables.Count > 1)
        {
            var inParams = options.Tables.Select((t, i) => $"@tf{i}").ToList();
            clauses.Add($"{tableColumn} IN ({string.Join(", ", inParams)})");
            for (var i = 0; i < options.Tables.Count; i++)
                parameters.Add(new SqlParameter($"@tf{i}", options.Tables[i]));
        }
        else if (!string.IsNullOrWhiteSpace(options.TableFilter))
        {
            clauses.Add($"{tableColumn} LIKE @tablePattern");
            parameters.Add(new SqlParameter("@tablePattern", options.TableFilter.Replace("*", "%")));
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
