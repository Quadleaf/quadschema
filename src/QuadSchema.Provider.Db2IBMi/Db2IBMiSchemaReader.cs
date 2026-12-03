using IBM.Data.Db2;
using QuadSchema.Core.Abstractions;
using QuadSchema.Core.Mapping;
using QuadSchema.Core.Models;

namespace QuadSchema.Provider.Db2IBMi;

/// <summary>
/// Reads schema metadata from DB2 for IBM i using QSYS2 catalog views.
/// </summary>
public class Db2IBMiSchemaReader : ISchemaReader
{
    private DB2Connection? _connection;

    public string Platform => "Db2IBMi";

    public async Task<bool> ConnectAsync(string connectionString, CancellationToken ct = default)
    {
        _connection = new DB2Connection(connectionString);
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
            SELECT SCHEMA_NAME
            FROM QSYS2.SYSSCHEMAS
            ORDER BY SCHEMA_NAME
            """;

        await using var cmd = new DB2Command(sql, _connection);
        await using var reader = await cmd.ExecuteReaderAsync(ct);

        var schemas = new List<string>();
        while (await reader.ReadAsync(ct))
        {
            schemas.Add(reader.GetString(0).Trim());
        }
        return schemas;
    }

    public async Task<List<TableSchema>> GetTablesAsync(SchemaReaderOptions options, CancellationToken ct = default)
    {
        EnsureConnected();

        var tables = await ReadTablesAsync(options, ct);

        foreach (var table in tables)
        {
            table.Columns = await ReadColumnsAsync(table.SystemSchema ?? table.Schema, table.SystemName ?? table.Name, ct);

            if (options.IncludeIndexes)
            {
                var (pk, indexes) = await ReadIndexesAsync(table.Schema, table.Name, ct);
                table.PrimaryKey = pk;
                table.Indexes = indexes;

                // Mark PK columns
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

        // On IBM i, logical files and views appear in SYSPARTITIONINDEXES
        // We query views/logical files per table
        var views = new List<ViewSchema>();

        // Get all tables first to find their views
        var tables = await ReadTablesAsync(options, ct);

        foreach (var table in tables)
        {
            var tableViews = await ReadViewsForTableAsync(table, ct);
            views.AddRange(tableViews);
        }

        return views;
    }

    public async Task<List<RelationshipSchema>> GetRelationshipsAsync(SchemaReaderOptions options, CancellationToken ct = default)
    {
        EnsureConnected();

        // SYSIBM.SQLFOREIGNKEYS exposes FKTABLE_SCHEM as the LONG SQL schema name
        // (e.g. "OrderEntryData"), not the 10-char system library
        // (e.g. "ORDDTA"). Users pass --library with the system name, so filtering in
        // SQL on FKTABLE_SCHEM would never match. Instead we fetch all FKs and
        // post-filter in application code.
        const string sql = """
            SELECT
                PKTABLE_SCHEM,
                PKTABLE_NAME,
                PKCOLUMN_NAME,
                FKTABLE_SCHEM,
                FKTABLE_NAME,
                FKCOLUMN_NAME,
                FK_NAME
            FROM SYSIBM.SQLFOREIGNKEYS
            ORDER BY FK_NAME, KEY_SEQ
            """;

        await using var cmd = new DB2Command(sql, _connection);
        await using var reader = await cmd.ExecuteReaderAsync(ct);

        var relationships = new List<RelationshipSchema>();
        while (await reader.ReadAsync(ct))
        {
            relationships.Add(new RelationshipSchema
            {
                PrimarySchema = reader.GetString(0).Trim(),
                PrimaryTable = reader.GetString(1).Trim(),
                PrimaryColumn = reader.GetString(2).Trim(),
                ForeignSchema = reader.GetString(3).Trim(),
                ForeignTable = reader.GetString(4).Trim(),
                ForeignColumn = reader.GetString(5).Trim(),
                ConstraintName = reader.GetString(6).Trim(),
                RelationshipType = "OneToMany",
            });
        }

        // Post-filter to the requested libraries. The user-supplied --library is a
        // system library name; map it to long SQL schema names via the table list.
        if (options.Schemas.Count > 0)
        {
            var tables = await ReadTablesAsync(options, ct);
            var allowedLongSchemas = tables
                .Select(t => t.Schema)
                .Where(s => !string.IsNullOrEmpty(s))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            relationships = relationships
                .Where(r => r.ForeignSchema is not null && allowedLongSchemas.Contains(r.ForeignSchema))
                .ToList();
        }

        return relationships;
    }

    // ── Private helpers ──────────────────────────────────────────────

    private async Task<List<TableSchema>> ReadTablesAsync(SchemaReaderOptions options, CancellationToken ct)
    {
        var sql = """
            SELECT
                SysTables.TABLE_SCHEMA,
                SysTables.TABLE_NAME,
                SysTables.TABLE_TEXT,
                SysTables.TABLE_TYPE,
                SysTables.SYSTEM_TABLE_SCHEMA,
                SysTables.SYSTEM_TABLE_NAME,
                SysTableStat.NUMBER_ROWS,
                SysTableStat.DATA_SIZE
            FROM QSYS2.SYSTABLES AS SysTables
            LEFT JOIN QSYS2.SYSTABLESTAT AS SysTableStat
                ON SysTableStat.TABLE_SCHEMA = SysTables.TABLE_SCHEMA
                AND SysTableStat.TABLE_NAME = SysTables.TABLE_NAME
            WHERE SysTables.TABLE_TYPE IN ('P', 'T')
            """;

        // IBM i users specify the 10-char library name, which maps to SYSTEM_TABLE_SCHEMA
        var (whereClauses, parameters) = BuildLibraryAndTableFilter(options, "SysTables.SYSTEM_TABLE_SCHEMA", "SysTables.SYSTEM_TABLE_NAME");
        foreach (var clause in whereClauses)
            sql += " AND " + clause;

        sql += " ORDER BY SysTables.SYSTEM_TABLE_SCHEMA, SysTables.TABLE_NAME";

        await using var cmd = new DB2Command(sql, _connection);
        foreach (var p in parameters) cmd.Parameters.Add(p);
        await using var reader = await cmd.ExecuteReaderAsync(ct);

        var tables = new List<TableSchema>();
        while (await reader.ReadAsync(ct))
        {
            var tableType = reader.GetString(3).Trim();

            var table = new TableSchema
            {
                Schema = reader.GetString(0).Trim(),
                Name = reader.GetString(1).Trim(),
                Description = reader.IsDBNull(2) ? null : reader.GetString(2).Trim(),
                TableType = tableType switch
                {
                    "P" => "Physical",
                    "T" => "Table",
                    _ => tableType
                },
                SystemSchema = reader.IsDBNull(4) ? null : reader.GetString(4).Trim(),
                SystemName = reader.IsDBNull(5) ? null : reader.GetString(5).Trim(),
            };

            if (options.IncludeStatistics)
            {
                table.RowCount = reader.IsDBNull(6) ? null : Convert.ToInt64(reader.GetValue(6));
                table.DataSizeBytes = reader.IsDBNull(7) ? null : Convert.ToInt64(reader.GetValue(7));
            }

            tables.Add(table);
        }

        return tables;
    }

    private async Task<List<ColumnSchema>> ReadColumnsAsync(string systemSchema, string systemTable, CancellationToken ct)
    {
        const string sql = """
            SELECT
                COLUMN_NAME,
                ORDINAL_POSITION,
                DATA_TYPE,
                LENGTH,
                NUMERIC_SCALE,
                NUMERIC_PRECISION,
                COLUMN_TEXT,
                IS_NULLABLE,
                IS_IDENTITY
            FROM QSYS2.SYSCOLUMNS2
            WHERE SYSTEM_TABLE_SCHEMA = @schema
              AND SYSTEM_TABLE_NAME = @table
            ORDER BY ORDINAL_POSITION
            """;

        await using var cmd = new DB2Command(sql, _connection);
        cmd.Parameters.Add(new DB2Parameter("@schema", systemSchema));
        cmd.Parameters.Add(new DB2Parameter("@table", systemTable));
        await using var reader = await cmd.ExecuteReaderAsync(ct);

        var columns = new List<ColumnSchema>();
        while (await reader.ReadAsync(ct))
        {
            var nativeType = reader.GetString(2).Trim();

            var col = new ColumnSchema
            {
                Name = reader.GetString(0).Trim(),
                OrdinalPosition = Convert.ToInt32(reader.GetValue(1)),
                NativeType = nativeType,
                NormalizedType = NormalizedTypeMapper.Normalize(Platform, nativeType),
                IsNullable = !reader.IsDBNull(7) && reader.GetString(7).Trim() == "Y",
                IsIdentity = !reader.IsDBNull(8) && reader.GetString(8).Trim() == "YES",
                Description = reader.IsDBNull(6) ? null : reader.GetString(6).Trim(),
            };

            // Length / precision depends on type
            switch (nativeType)
            {
                case "INTEGER":
                case "SMALLINT":
                case "BIGINT":
                    col.NumericPrecision = reader.IsDBNull(5) ? null : Convert.ToInt32(reader.GetValue(5));
                    break;
                case "TIMESTMP":
                case "TIMESTAMP":
                case "DATE":
                case "TIME":
                    // datetime precision
                    break;
                default:
                    col.Length = reader.IsDBNull(3) ? null : Convert.ToInt32(reader.GetValue(3));
                    col.NumericScale = reader.IsDBNull(4) ? null : Convert.ToInt32(reader.GetValue(4));
                    col.NumericPrecision = reader.IsDBNull(5) ? null : Convert.ToInt32(reader.GetValue(5));
                    break;
            }

            columns.Add(col);
        }

        return columns;
    }

    private async Task<(PrimaryKeySchema? pk, List<IndexSchema> indexes)> ReadIndexesAsync(
        string schema, string tableName, CancellationToken ct)
    {
        const string sql = """
            SELECT
                SYSKEYS.INDEX_NAME,
                SYSINDEXES.IS_UNIQUE,
                SYSKEYS.COLUMN_NAME,
                SYSKEYS.ORDINAL_POSITION,
                SYSKEYS.ORDERING,
                SYSINDEXES.INDEX_TEXT
            FROM QSYS2.SYSKEYS AS SYSKEYS
            INNER JOIN QSYS2.SYSINDEXES AS SYSINDEXES
                ON SYSINDEXES.INDEX_SCHEMA = SYSKEYS.INDEX_SCHEMA
                AND SYSINDEXES.INDEX_NAME = SYSKEYS.INDEX_NAME
            WHERE SYSINDEXES.TABLE_SCHEMA = @schema
              AND SYSINDEXES.TABLE_NAME = @table
            ORDER BY SYSKEYS.INDEX_NAME, SYSKEYS.ORDINAL_POSITION
            """;

        await using var cmd = new DB2Command(sql, _connection);
        cmd.Parameters.Add(new DB2Parameter("@schema", schema));
        cmd.Parameters.Add(new DB2Parameter("@table", tableName));
        await using var reader = await cmd.ExecuteReaderAsync(ct);

        PrimaryKeySchema? pk = null;
        var indexMap = new Dictionary<string, IndexSchema>(StringComparer.OrdinalIgnoreCase);

        while (await reader.ReadAsync(ct))
        {
            var indexName = reader.GetString(0).Trim();
            var isUnique = !reader.IsDBNull(1) && reader.GetString(1).Trim() == "UNIQUE";
            var columnName = reader.GetString(2).Trim();
            var position = Convert.ToInt32(reader.GetValue(3));
            var ordering = reader.IsDBNull(4) ? "A" : reader.GetString(4).Trim();
            var description = reader.IsDBNull(5) ? null : reader.GetString(5).Trim();

            var keyCol = new KeyColumnSchema
            {
                ColumnName = columnName,
                Position = position,
                SortOrder = ordering == "D" ? "DESC" : "ASC",
            };

            // On IBM i, we don't have a clean "PRIMARY KEY" index type flag.
            // All indexes go into the indexes list; PK is detected via constraints.
            if (!indexMap.TryGetValue(indexName, out var index))
            {
                index = new IndexSchema
                {
                    Name = indexName,
                    Description = description,
                    IsUnique = isUnique,
                };
                indexMap[indexName] = index;
            }
            index.Columns.Add(keyCol);
        }

        // Detect primary key from constraints
        pk = await ReadPrimaryKeyAsync(schema, tableName, ct);

        return (pk, indexMap.Values.ToList());
    }

    private async Task<PrimaryKeySchema?> ReadPrimaryKeyAsync(string schema, string tableName, CancellationToken ct)
    {
        const string sql = """
            SELECT
                PK.COLUMN_NAME,
                PK.KEY_SEQ,
                PK.PK_NAME
            FROM SYSIBM.SQLPRIMARYKEYS AS PK
            WHERE PK.TABLE_SCHEM = @schema
              AND PK.TABLE_NAME = @table
            ORDER BY PK.KEY_SEQ
            """;

        await using var cmd = new DB2Command(sql, _connection);
        cmd.Parameters.Add(new DB2Parameter("@schema", schema));
        cmd.Parameters.Add(new DB2Parameter("@table", tableName));
        await using var reader = await cmd.ExecuteReaderAsync(ct);

        PrimaryKeySchema? pk = null;
        while (await reader.ReadAsync(ct))
        {
            pk ??= new PrimaryKeySchema
            {
                ConstraintName = reader.IsDBNull(2) ? null : reader.GetString(2).Trim()
            };
            pk.Columns.Add(new KeyColumnSchema
            {
                ColumnName = reader.GetString(0).Trim(),
                Position = Convert.ToInt32(reader.GetValue(1)),
                SortOrder = "ASC",
            });
        }

        return pk;
    }

    private async Task<List<ForeignKeySchema>> ReadForeignKeysAsync(string schema, string tableName, CancellationToken ct)
    {
        const string sql = """
            SELECT
                FK_NAME,
                PKTABLE_SCHEM,
                PKTABLE_NAME,
                FKCOLUMN_NAME,
                PKCOLUMN_NAME
            FROM SYSIBM.SQLFOREIGNKEYS
            WHERE FKTABLE_SCHEM = @schema
              AND FKTABLE_NAME = @table
            ORDER BY FK_NAME, KEY_SEQ
            """;

        await using var cmd = new DB2Command(sql, _connection);
        cmd.Parameters.Add(new DB2Parameter("@schema", schema));
        cmd.Parameters.Add(new DB2Parameter("@table", tableName));
        await using var reader = await cmd.ExecuteReaderAsync(ct);

        var fkMap = new Dictionary<string, ForeignKeySchema>(StringComparer.OrdinalIgnoreCase);

        while (await reader.ReadAsync(ct))
        {
            var constraintName = reader.GetString(0).Trim();
            if (!fkMap.TryGetValue(constraintName, out var fk))
            {
                fk = new ForeignKeySchema
                {
                    ConstraintName = constraintName,
                    ReferencedSchema = reader.GetString(1).Trim(),
                    ReferencedTable = reader.GetString(2).Trim(),
                };
                fkMap[constraintName] = fk;
            }

            fk.ColumnPairs.Add(new ForeignKeyColumnPair
            {
                Column = reader.GetString(3).Trim(),
                ReferencedColumn = reader.GetString(4).Trim(),
            });
        }

        return fkMap.Values.ToList();
    }

    private async Task<List<ViewSchema>> ReadViewsForTableAsync(TableSchema table, CancellationToken ct)
    {
        var sql = """
            SELECT
                Indexes.INDEX_NAME,
                Indexes.INDEX_TEXT,
                Indexes.INDEX_TYPE,
                Indexes.SYSTEM_INDEX_SCHEMA,
                Indexes.SYSTEM_INDEX_NAME,
                SysTables.SELECT_OMIT
            FROM QSYS2.SYSPARTITIONINDEXES AS Indexes
            LEFT JOIN QSYS2.SYSTABLES AS SysTables
                ON SysTables.TABLE_SCHEMA = Indexes.TABLE_SCHEMA
                AND SysTables.TABLE_NAME = Indexes.TABLE_NAME
            WHERE Indexes.SYSTEM_TABLE_SCHEMA = @schema
              AND Indexes.SYSTEM_TABLE_NAME = @table
              AND Indexes.SYSTEM_INDEX_NAME IS NOT NULL
            ORDER BY Indexes.INDEX_NAME
            """;

        await using var cmd = new DB2Command(sql, _connection);
        cmd.Parameters.Add(new DB2Parameter("@schema", table.SystemSchema ?? table.Schema));
        cmd.Parameters.Add(new DB2Parameter("@table", table.SystemName ?? table.Name));
        await using var reader = await cmd.ExecuteReaderAsync(ct);

        var views = new List<ViewSchema>();
        while (await reader.ReadAsync(ct))
        {
            var view = new ViewSchema
            {
                Name = reader.GetString(0).Trim(),
                Schema = table.Schema,
                Description = reader.IsDBNull(1) ? null : reader.GetString(1).Trim(),
                ViewType = reader.IsDBNull(2) ? "LogicalFile" : reader.GetString(2).Trim(),
                BasedOnTable = table.Name,
                LogicalLibrary = reader.IsDBNull(3) ? null : reader.GetString(3).Trim(),
                SelectOmitRule = reader.IsDBNull(5) ? null : reader.GetString(5).Trim(),
            };
            views.Add(view);
        }

        return views;
    }

    // ── Filter builders ──────────────────────────────────────────────

    private static (List<string> clauses, List<DB2Parameter> parameters) BuildLibraryFilter(
        SchemaReaderOptions options, string schemaColumn)
    {
        var clauses = new List<string>();
        var parameters = new List<DB2Parameter>();

        if (options.Schemas.Count == 1)
        {
            clauses.Add($"UPPER({schemaColumn}) = @libFilter");
            parameters.Add(new DB2Parameter("@libFilter", options.Schemas[0].ToUpperInvariant()));
        }
        else if (options.Schemas.Count > 1)
        {
            var inParams = options.Schemas.Select((s, i) => $"@lf{i}").ToList();
            clauses.Add($"UPPER({schemaColumn}) IN ({string.Join(", ", inParams)})");
            for (var i = 0; i < options.Schemas.Count; i++)
                parameters.Add(new DB2Parameter($"@lf{i}", options.Schemas[i].ToUpperInvariant()));
        }

        return (clauses, parameters);
    }

    private static (List<string> clauses, List<DB2Parameter> parameters) BuildLibraryAndTableFilter(
        SchemaReaderOptions options, string schemaColumn, string tableColumn)
    {
        var (clauses, parameters) = BuildLibraryFilter(options, schemaColumn);

        if (options.Tables.Count == 1)
        {
            clauses.Add($"UPPER({tableColumn}) = @tableFilter");
            parameters.Add(new DB2Parameter("@tableFilter", options.Tables[0].ToUpperInvariant()));
        }
        else if (options.Tables.Count > 1)
        {
            var inParams = options.Tables.Select((t, i) => $"@tf{i}").ToList();
            clauses.Add($"UPPER({tableColumn}) IN ({string.Join(", ", inParams)})");
            for (var i = 0; i < options.Tables.Count; i++)
                parameters.Add(new DB2Parameter($"@tf{i}", options.Tables[i].ToUpperInvariant()));
        }
        else if (!string.IsNullOrWhiteSpace(options.TableFilter))
        {
            clauses.Add($"UPPER({tableColumn}) LIKE @tablePattern");
            parameters.Add(new DB2Parameter("@tablePattern", options.TableFilter.Replace("*", "%").ToUpperInvariant()));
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
