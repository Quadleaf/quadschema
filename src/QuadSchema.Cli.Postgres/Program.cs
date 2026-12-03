using System.CommandLine;
using System.Text.Json;
using QuadSchema.Core.Abstractions;
using QuadSchema.Core.Export;
using QuadSchema.Core.Services;
using QuadSchema.Provider.Postgres;

var rootCommand = new RootCommand("quad-schema-postgres: Export PostgreSQL database schemas to JSON");

// ── shared options ──────────────────────────────────────────────

var hostOption = new Option<string>("--host") { Description = "PostgreSQL hostname or IP", Required = true };
var portOption = new Option<int>("--port") { Description = "PostgreSQL port", DefaultValueFactory = _ => 5432 };
var databaseOption = new Option<string>("--database") { Description = "Database name", Required = true };
var userOption = new Option<string>("--user") { Description = "PostgreSQL username", Required = true };
var passwordEnvOption = new Option<string>("--password-env") { Description = "Environment variable containing the password", Required = true };

// ── export command ──────────────────────────────────────────────

var exportCommand = new Command("export", "Read database schema and export to JSON or Mermaid ERD");

var formatOption = new Option<string>("--format") { Description = "Output format: json, mermaid, or mermaid-md", DefaultValueFactory = _ => "json" };
var schemaOption = new Option<string[]>("--schema") { Description = "Schema filter (comma-separated, default: public)", AllowMultipleArgumentsPerToken = true };
var tablesOption = new Option<string[]>("--tables") { Description = "Table name filter (comma-separated)", AllowMultipleArgumentsPerToken = true };
var tableFilterOption = new Option<string?>("--table-filter") { Description = "Table name wildcard pattern (e.g. user*)" };
var outputOption = new Option<string?>("--output") { Description = "Output file path" };
var outputDirOption = new Option<string?>("--output-dir") { Description = "Output directory (one file per schema)" };
var includeViewsOption = new Option<bool>("--include-views") { Description = "Include views in export", DefaultValueFactory = _ => true };
var includeIndexesOption = new Option<bool>("--include-indexes") { Description = "Include indexes in export", DefaultValueFactory = _ => true };
var includeRelationshipsOption = new Option<bool>("--include-relationships") { Description = "Include foreign key relationships", DefaultValueFactory = _ => true };
var includeStatsOption = new Option<bool>("--include-stats") { Description = "Include row counts and data sizes" };
var prettyOption = new Option<bool>("--pretty") { Description = "Pretty-print JSON output", DefaultValueFactory = _ => true };
var verboseOption = new Option<bool>("--verbose") { Description = "Verbose logging to stderr" };
var compactOption = new Option<bool>("--compact") { Description = "Mermaid compact mode: relationship lines and PK columns only" };

exportCommand.Add(hostOption);
exportCommand.Add(portOption);
exportCommand.Add(databaseOption);
exportCommand.Add(userOption);
exportCommand.Add(passwordEnvOption);
exportCommand.Add(formatOption);
exportCommand.Add(schemaOption);
exportCommand.Add(tablesOption);
exportCommand.Add(tableFilterOption);
exportCommand.Add(outputOption);
exportCommand.Add(outputDirOption);
exportCommand.Add(includeViewsOption);
exportCommand.Add(includeIndexesOption);
exportCommand.Add(includeRelationshipsOption);
exportCommand.Add(includeStatsOption);
exportCommand.Add(prettyOption);
exportCommand.Add(verboseOption);
exportCommand.Add(compactOption);

exportCommand.SetAction(async (parseResult, ct) =>
{
    var host = parseResult.GetValue(hostOption)!;
    var port = parseResult.GetValue(portOption);
    var database = parseResult.GetValue(databaseOption)!;
    var user = parseResult.GetValue(userOption)!;
    var passwordEnv = parseResult.GetValue(passwordEnvOption)!;
    var format = parseResult.GetValue(formatOption) ?? "json";
    var schemas = parseResult.GetValue(schemaOption) ?? [];
    var tables = parseResult.GetValue(tablesOption) ?? [];
    var tableFilter = parseResult.GetValue(tableFilterOption);
    var output = parseResult.GetValue(outputOption);
    var outputDir = parseResult.GetValue(outputDirOption);
    var includeViews = parseResult.GetValue(includeViewsOption);
    var includeIndexes = parseResult.GetValue(includeIndexesOption);
    var includeRelationships = parseResult.GetValue(includeRelationshipsOption);
    var includeStats = parseResult.GetValue(includeStatsOption);
    var pretty = parseResult.GetValue(prettyOption);
    var verbose = parseResult.GetValue(verboseOption);
    var compact = parseResult.GetValue(compactOption);

    // Default to public schema if none specified
    if (schemas.Length == 0)
        schemas = ["public"];

    var connectionString = BuildConnectionString(host, port, database, user, passwordEnv);
    if (connectionString is null)
        return 2;

    if (verbose)
        Console.Error.WriteLine($"Connecting to {host}:{port}/{database}...");

    var readOptions = new SchemaReaderOptions
    {
        Schemas = schemas.ToList(),
        Tables = tables.ToList(),
        TableFilter = tableFilter,
        IncludeViews = includeViews,
        IncludeIndexes = includeIndexes,
        IncludeRelationships = includeRelationships,
        IncludeStatistics = includeStats,
    };

    ISchemaExporter exporter;
    string defaultOutput;
    switch (format.ToLowerInvariant())
    {
        case "mermaid":
            exporter = new MermaidSchemaExporter { Compact = compact };
            defaultOutput = "schema.mmd";
            break;
        case "mermaid-md":
            exporter = new MermaidSchemaExporter { WrapInMarkdown = true, Compact = compact };
            defaultOutput = "schema.md";
            break;
        default:
            exporter = new JsonSchemaExporter();
            defaultOutput = "schema.json";
            break;
    }

    var exportOptions = new ExportOptions
    {
        OutputPath = output ?? defaultOutput,
        OutputDirectory = outputDir,
        PrettyPrint = pretty,
    };

    using var reader = new PostgresSchemaReader();
    var service = new SchemaExportService(reader, exporter);

    try
    {
        var schema = await service.ReadSchemaAsync(connectionString, readOptions, ct);
        schema.Metadata.SourceServer = $"{host}:{port}";
        schema.Metadata.SourceDatabase = database;

        await exporter.ExportAsync(schema, exportOptions, ct);

        var outputPath = outputDir ?? exportOptions.OutputPath;
        if (verbose)
        {
            Console.Error.WriteLine($"Exported {schema.Tables.Count} tables, {schema.Views.Count} views, {schema.Relationships.Count} relationships");
            Console.Error.WriteLine($"Output: {outputPath}");
        }
        else
        {
            Console.WriteLine($"Exported {schema.Tables.Count} tables, {schema.Views.Count} views, {schema.Relationships.Count} relationships → {outputPath}");
        }
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"Error: {ex.Message}");
        return 1;
    }

    return 0;
});

// ── list-schemas command ────────────────────────────────────────

var listSchemasCommand = new Command("list-schemas", "List available schemas in the database");
listSchemasCommand.Add(hostOption);
listSchemasCommand.Add(portOption);
listSchemasCommand.Add(databaseOption);
listSchemasCommand.Add(userOption);
listSchemasCommand.Add(passwordEnvOption);

listSchemasCommand.SetAction(async (parseResult, ct) =>
{
    var host = parseResult.GetValue(hostOption)!;
    var port = parseResult.GetValue(portOption);
    var database = parseResult.GetValue(databaseOption)!;
    var user = parseResult.GetValue(userOption)!;
    var passwordEnv = parseResult.GetValue(passwordEnvOption)!;

    var connectionString = BuildConnectionString(host, port, database, user, passwordEnv);
    if (connectionString is null)
        return 2;

    using var reader = new PostgresSchemaReader();
    try
    {
        await reader.ConnectAsync(connectionString, ct);
        var schemas = await reader.GetSchemasAsync(ct);
        foreach (var schema in schemas)
            Console.WriteLine(schema);
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"Error: {ex.Message}");
        return 1;
    }

    return 0;
});

// ── query command ───────────────────────────────────────────────

var queryCommand = new Command("query", "Run a single read-only SQL query and emit JSON results");
queryCommand.Add(hostOption);
queryCommand.Add(portOption);
queryCommand.Add(databaseOption);
queryCommand.Add(userOption);
queryCommand.Add(passwordEnvOption);

var sqlOption = new Option<string?>("--sql") { Description = "SQL query text. If omitted, reads from stdin." };
var sqlFileOption = new Option<string?>("--sql-file") { Description = "Path to a file containing the SQL query." };
var maxRowsOption = new Option<int>("--max-rows") { Description = "Maximum rows to return (default 1000).", DefaultValueFactory = _ => 1000 };
var queryTimeoutOption = new Option<int>("--timeout") { Description = "Command timeout in seconds (default 30).", DefaultValueFactory = _ => 30 };
var includeNormalizedOption = new Option<bool>("--include-normalized-type") { Description = "Include cross-platform normalized type alongside the native type." };
var queryOutputOption = new Option<string?>("--output") { Description = "Output file path. Writes to stdout if omitted." };
var queryPrettyOption = new Option<bool>("--pretty") { Description = "Pretty-print JSON output.", DefaultValueFactory = _ => true };
var queryVerboseOption = new Option<bool>("--verbose") { Description = "Verbose logging to stderr." };

queryCommand.Add(sqlOption);
queryCommand.Add(sqlFileOption);
queryCommand.Add(maxRowsOption);
queryCommand.Add(queryTimeoutOption);
queryCommand.Add(includeNormalizedOption);
queryCommand.Add(queryOutputOption);
queryCommand.Add(queryPrettyOption);
queryCommand.Add(queryVerboseOption);

queryCommand.SetAction(async (parseResult, ct) =>
{
    var host = parseResult.GetValue(hostOption)!;
    var port = parseResult.GetValue(portOption);
    var database = parseResult.GetValue(databaseOption)!;
    var user = parseResult.GetValue(userOption)!;
    var passwordEnv = parseResult.GetValue(passwordEnvOption)!;
    var sqlInline = parseResult.GetValue(sqlOption);
    var sqlFile = parseResult.GetValue(sqlFileOption);
    var maxRows = parseResult.GetValue(maxRowsOption);
    var timeout = parseResult.GetValue(queryTimeoutOption);
    var includeNormalized = parseResult.GetValue(includeNormalizedOption);
    var output = parseResult.GetValue(queryOutputOption);
    var pretty = parseResult.GetValue(queryPrettyOption);
    var verbose = parseResult.GetValue(queryVerboseOption);

    if (maxRows < 1)
    {
        Console.Error.WriteLine("Error: --max-rows must be at least 1.");
        return 2;
    }

    string? sql;
    try
    {
        sql = await ResolveSqlAsync(sqlInline, sqlFile, ct);
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
    {
        Console.Error.WriteLine($"Error: {ex.Message}");
        return 2;
    }

    if (string.IsNullOrWhiteSpace(sql))
    {
        Console.Error.WriteLine("Error: no SQL provided. Pass --sql, --sql-file, or pipe SQL on stdin.");
        return 2;
    }

    var connectionString = BuildConnectionString(host, port, database, user, passwordEnv);
    if (connectionString is null)
        return 2;

    if (verbose)
        Console.Error.WriteLine($"Connecting to {host}:{port}/{database}...");

    using var runner = new PostgresQueryRunner();
    try
    {
        await runner.ConnectAsync(connectionString, ct);

        var options = new QueryRunnerOptions
        {
            MaxRows = maxRows,
            TimeoutSeconds = timeout,
            IncludeNormalizedType = includeNormalized,
        };

        var result = await runner.ExecuteAsync(sql, options, ct);

        if (verbose)
            Console.Error.WriteLine($"Returned {result.RowCount} rows ({result.ElapsedMs}ms){(result.Truncated ? " — truncated" : "")}");

        var json = JsonSerializer.Serialize(result, new JsonSerializerOptions
        {
            WriteIndented = pretty,
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        });

        if (output is null)
            Console.WriteLine(json);
        else
            await File.WriteAllTextAsync(output, json, ct);
    }
    catch (QueryRejectedException ex)
    {
        var rejection = new { error = "query-rejected", reason = ex.Reason, message = ex.Message };
        Console.Error.WriteLine(JsonSerializer.Serialize(rejection, new JsonSerializerOptions { WriteIndented = true }));
        return 3;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"Error: {ex.Message}");
        return 1;
    }
    finally
    {
        await runner.DisconnectAsync();
    }

    return 0;
});

rootCommand.Add(exportCommand);
rootCommand.Add(listSchemasCommand);
rootCommand.Add(queryCommand);

return await rootCommand.Parse(args).InvokeAsync();

// ── helpers ─────────────────────────────────────────────────────

static string? BuildConnectionString(string host, int port, string database, string user, string passwordEnv)
{
    var password = Environment.GetEnvironmentVariable(passwordEnv);
    if (password is null)
    {
        Console.Error.WriteLine($"Error: environment variable '{passwordEnv}' is not set.");
        return null;
    }

    // Use the builder so values containing ';', '=' or quotes are escaped
    // instead of being parsed as extra connection-string keywords.
    var builder = new Npgsql.NpgsqlConnectionStringBuilder
    {
        Host = host,
        Port = port,
        Database = database,
        Username = user,
        Password = password,
    };
    return builder.ConnectionString;
}

static async Task<string?> ResolveSqlAsync(string? inline, string? file, CancellationToken ct)
{
    if (!string.IsNullOrWhiteSpace(inline)) return inline;

    if (!string.IsNullOrWhiteSpace(file))
    {
        if (!File.Exists(file))
            throw new FileNotFoundException($"SQL file not found: {file}", file);
        return await File.ReadAllTextAsync(file, ct);
    }

    // Read from stdin if it's not a console (i.e. content is piped in).
    if (Console.IsInputRedirected)
        return await Console.In.ReadToEndAsync(ct);

    return null;
}
