using System.CommandLine;
using QuadSchema.Core.Abstractions;
using QuadSchema.Core.Export;
using QuadSchema.Core.Services;
using QuadSchema.Provider.SqlServer;

var rootCommand = new RootCommand("quad-schema-sqlserver: Export SQL Server database schemas to JSON");

// ── shared options ──────────────────────────────────────────────

var serverOption = new Option<string>("--server") { Description = "SQL Server hostname or IP", Required = true };
var databaseOption = new Option<string>("--database") { Description = "Database name", Required = true };
var userOption = new Option<string?>("--user") { Description = "SQL Server username" };
var passwordEnvOption = new Option<string?>("--password-env") { Description = "Environment variable containing the password" };
var trustedOption = new Option<bool>("--trusted") { Description = "Use Windows integrated authentication" };
var trustServerCertificateOption = new Option<bool>("--trust-server-certificate") { Description = "Skip TLS certificate validation (only for local/dev servers with self-signed certificates)" };

// ── export command ──────────────────────────────────────────────

var exportCommand = new Command("export", "Read database schema and export to JSON or Mermaid ERD");

var formatOption = new Option<string>("--format") { Description = "Output format: json, mermaid, or mermaid-md", DefaultValueFactory = _ => "json" };
var schemaOption = new Option<string[]>("--schema") { Description = "Schema filter (comma-separated)", AllowMultipleArgumentsPerToken = true };
var tablesOption = new Option<string[]>("--tables") { Description = "Table name filter (comma-separated)", AllowMultipleArgumentsPerToken = true };
var tableFilterOption = new Option<string?>("--table-filter") { Description = "Table name wildcard pattern (e.g. Ord*)" };
var outputOption = new Option<string?>("--output") { Description = "Output file path" };
var outputDirOption = new Option<string?>("--output-dir") { Description = "Output directory (one file per schema)" };
var includeViewsOption = new Option<bool>("--include-views") { Description = "Include views in export", DefaultValueFactory = _ => true };
var includeIndexesOption = new Option<bool>("--include-indexes") { Description = "Include indexes in export", DefaultValueFactory = _ => true };
var includeRelationshipsOption = new Option<bool>("--include-relationships") { Description = "Include foreign key relationships", DefaultValueFactory = _ => true };
var includeStatsOption = new Option<bool>("--include-stats") { Description = "Include row counts and data sizes" };
var prettyOption = new Option<bool>("--pretty") { Description = "Pretty-print JSON output", DefaultValueFactory = _ => true };
var verboseOption = new Option<bool>("--verbose") { Description = "Verbose logging to stderr" };
var compactOption = new Option<bool>("--compact") { Description = "Mermaid compact mode: relationship lines and PK columns only" };

exportCommand.Add(serverOption);
exportCommand.Add(databaseOption);
exportCommand.Add(formatOption);
exportCommand.Add(schemaOption);
exportCommand.Add(tablesOption);
exportCommand.Add(tableFilterOption);
exportCommand.Add(userOption);
exportCommand.Add(passwordEnvOption);
exportCommand.Add(trustedOption);
exportCommand.Add(trustServerCertificateOption);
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
    var server = parseResult.GetValue(serverOption)!;
    var database = parseResult.GetValue(databaseOption)!;
    var format = parseResult.GetValue(formatOption) ?? "json";
    var schemas = parseResult.GetValue(schemaOption) ?? [];
    var tables = parseResult.GetValue(tablesOption) ?? [];
    var tableFilter = parseResult.GetValue(tableFilterOption);
    var user = parseResult.GetValue(userOption);
    var passwordEnv = parseResult.GetValue(passwordEnvOption);
    var trusted = parseResult.GetValue(trustedOption);
    var trustServerCertificate = parseResult.GetValue(trustServerCertificateOption);
    var output = parseResult.GetValue(outputOption);
    var outputDir = parseResult.GetValue(outputDirOption);
    var includeViews = parseResult.GetValue(includeViewsOption);
    var includeIndexes = parseResult.GetValue(includeIndexesOption);
    var includeRelationships = parseResult.GetValue(includeRelationshipsOption);
    var includeStats = parseResult.GetValue(includeStatsOption);
    var pretty = parseResult.GetValue(prettyOption);
    var verbose = parseResult.GetValue(verboseOption);
    var compact = parseResult.GetValue(compactOption);

    var connectionString = BuildConnectionString(server, database, user, passwordEnv, trusted, trustServerCertificate);
    if (connectionString is null)
        return 2;

    if (verbose)
        Console.Error.WriteLine($"Connecting to {server}/{database}...");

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

    // Pick exporter and default output path based on format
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

    using var reader = new SqlServerSchemaReader();
    var service = new SchemaExportService(reader, exporter);

    try
    {
        var schema = await service.ReadSchemaAsync(connectionString, readOptions, ct);
        schema.Metadata.SourceServer = server;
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
listSchemasCommand.Add(serverOption);
listSchemasCommand.Add(databaseOption);
listSchemasCommand.Add(userOption);
listSchemasCommand.Add(passwordEnvOption);
listSchemasCommand.Add(trustedOption);
listSchemasCommand.Add(trustServerCertificateOption);

listSchemasCommand.SetAction(async (parseResult, ct) =>
{
    var server = parseResult.GetValue(serverOption)!;
    var database = parseResult.GetValue(databaseOption)!;
    var user = parseResult.GetValue(userOption);
    var passwordEnv = parseResult.GetValue(passwordEnvOption);
    var trusted = parseResult.GetValue(trustedOption);
    var trustServerCertificate = parseResult.GetValue(trustServerCertificateOption);

    var connectionString = BuildConnectionString(server, database, user, passwordEnv, trusted, trustServerCertificate);
    if (connectionString is null)
        return 2;

    using var reader = new SqlServerSchemaReader();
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

rootCommand.Add(exportCommand);
rootCommand.Add(listSchemasCommand);

return await rootCommand.Parse(args).InvokeAsync();

// ── helpers ─────────────────────────────────────────────────────

static string? BuildConnectionString(string server, string database, string? user, string? passwordEnv, bool trusted, bool trustServerCertificate)
{
    // Use the builder so values containing ';', '=' or quotes are escaped
    // instead of being parsed as extra connection-string keywords.
    var builder = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder
    {
        DataSource = server,
        InitialCatalog = database,
        TrustServerCertificate = trustServerCertificate,
    };

    if (trusted)
    {
        builder.IntegratedSecurity = true;
        return builder.ConnectionString;
    }

    if (string.IsNullOrWhiteSpace(passwordEnv))
    {
        Console.Error.WriteLine("Error: provide --trusted or --password-env for authentication.");
        return null;
    }

    var password = Environment.GetEnvironmentVariable(passwordEnv);
    if (password is null)
    {
        Console.Error.WriteLine($"Error: environment variable '{passwordEnv}' is not set.");
        return null;
    }

    if (string.IsNullOrWhiteSpace(user))
    {
        Console.Error.WriteLine("Error: --user is required when not using --trusted.");
        return null;
    }

    builder.UserID = user;
    builder.Password = password;
    return builder.ConnectionString;
}
