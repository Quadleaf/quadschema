using System.Text;
using QuadSchema.Core.Abstractions;
using QuadSchema.Core.Models;

namespace QuadSchema.Core.Export;

/// <summary>
/// Exports a DatabaseSchema as a Mermaid erDiagram.
/// Output is plain text (.mmd) or fenced markdown (.md).
/// </summary>
public class MermaidSchemaExporter : ISchemaExporter
{
    public bool WrapInMarkdown { get; set; }
    public bool Compact { get; set; }

    public async Task ExportAsync(DatabaseSchema schema, ExportOptions options, CancellationToken ct = default)
    {
        var mermaid = Generate(schema);

        if (!string.IsNullOrWhiteSpace(options.OutputDirectory))
        {
            Directory.CreateDirectory(options.OutputDirectory);
            foreach (var schemaName in schema.Metadata.SchemasIncluded)
            {
                var filtered = FilterBySchema(schema, schemaName);
                var content = Generate(filtered);
                var ext = WrapInMarkdown ? ".md" : ".mmd";
                var filePath = OutputFileNames.Combine(options.OutputDirectory, schemaName, ext);
                await File.WriteAllTextAsync(filePath, content, ct);
            }
        }
        else
        {
            var ext = WrapInMarkdown ? ".md" : ".mmd";
            var outputPath = options.OutputPath ?? $"schema{ext}";
            // If caller specified a path ending in .json, swap to the right extension
            if (outputPath.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                outputPath = Path.ChangeExtension(outputPath, ext);
            await File.WriteAllTextAsync(outputPath, mermaid, ct);
        }
    }

    public string Generate(DatabaseSchema schema)
    {
        var sb = new StringBuilder();

        if (WrapInMarkdown)
        {
            sb.AppendLine($"# {schema.Metadata.SourceDatabase} ERD");
            sb.AppendLine();
            sb.AppendLine($"Generated from **{schema.Metadata.SourcePlatform}** `{schema.Metadata.SourceServer}/{schema.Metadata.SourceDatabase}`");
            sb.AppendLine();
            sb.AppendLine("```mermaid");
        }

        sb.AppendLine("erDiagram");

        // Relationships first — Mermaid renders better when these come before entity blocks
        var renderedRelationships = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var table in schema.Tables)
        {
            foreach (var fk in table.ForeignKeys)
            {
                var key = $"{table.Name}->{fk.ReferencedTable}:{fk.ConstraintName}";
                if (!renderedRelationships.Add(key))
                    continue;

                var cardinality = DetermineCardinality(schema, table, fk);
                var label = SanitizeLabel(fk.ConstraintName ?? "fk");
                sb.AppendLine($"    {SanitizeName(fk.ReferencedTable)} {cardinality} {SanitizeName(table.Name)} : \"{label}\"");
            }
        }

        if (Compact)
        {
            // Compact mode: only show tables that have relationships, PK columns only
            var tablesInRelationships = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var table in schema.Tables)
            {
                if (table.ForeignKeys.Count > 0)
                {
                    tablesInRelationships.Add(table.Name);
                    foreach (var fk in table.ForeignKeys)
                        tablesInRelationships.Add(fk.ReferencedTable);
                }
            }

            foreach (var table in schema.Tables.Where(t => tablesInRelationships.Contains(t.Name)))
            {
                var pkCols = table.Columns.Where(c => c.IsPrimaryKey).ToList();
                if (pkCols.Count > 0)
                {
                    sb.AppendLine($"    {SanitizeName(table.Name)} {{");
                    foreach (var col in pkCols)
                    {
                        sb.AppendLine($"        {col.NormalizedType} {SanitizeName(col.Name)} PK");
                    }
                    sb.AppendLine("    }");
                }
            }

            // Tables with no relationships get listed as empty entities so they appear on the diagram
            foreach (var table in schema.Tables.Where(t => !tablesInRelationships.Contains(t.Name)))
            {
                sb.AppendLine($"    {SanitizeName(table.Name)} {{");
                sb.AppendLine("    }");
            }
        }
        else
        {
            // Full mode: all columns with types, annotations, and descriptions
            foreach (var table in schema.Tables)
            {
                sb.AppendLine($"    {SanitizeName(table.Name)} {{");
                foreach (var col in table.Columns)
                {
                    var type = SanitizeMermaidType(col.NormalizedType, col.NativeType, col.Length, col.NumericPrecision, col.NumericScale);
                    var annotations = GetColumnAnnotations(col);
                    var comment = !string.IsNullOrWhiteSpace(col.Description) ? $" \"{Escape(col.Description)}\"" : "";
                    sb.AppendLine($"        {type} {SanitizeName(col.Name)}{annotations}{comment}");
                }
                sb.AppendLine("    }");
            }

            // Views as separate entities
            foreach (var view in schema.Views)
            {
                sb.AppendLine($"    {SanitizeName(view.Name)} {{");
                foreach (var col in view.Columns)
                {
                    var type = SanitizeMermaidType(col.NormalizedType, col.NativeType, col.Length, col.NumericPrecision, col.NumericScale);
                    sb.AppendLine($"        {type} {SanitizeName(col.Name)}");
                }
                sb.AppendLine("    }");
            }
        }

        if (WrapInMarkdown)
            sb.AppendLine("```");

        return sb.ToString();
    }

    private static string DetermineCardinality(DatabaseSchema schema, TableSchema childTable, ForeignKeySchema fk)
    {
        // Check if the FK columns form a unique constraint or PK on the child table
        // If so, it's one-to-one; otherwise one-to-many
        var fkColumns = fk.ColumnPairs.Select(p => p.Column).ToHashSet(StringComparer.OrdinalIgnoreCase);

        // Check if FK columns are the PK
        if (childTable.PrimaryKey is not null)
        {
            var pkColumns = childTable.PrimaryKey.Columns.Select(c => c.ColumnName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (fkColumns.SetEquals(pkColumns))
                return "||--||";  // one-to-one
        }

        // Check if FK columns form a unique index
        foreach (var idx in childTable.Indexes)
        {
            if (idx.IsUnique)
            {
                var idxColumns = idx.Columns.Select(c => c.ColumnName).ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (fkColumns.SetEquals(idxColumns))
                    return "||--||";  // one-to-one
            }
        }

        return "||--o{";  // one-to-many (parent ||--o{ child)
    }

    private static string GetColumnAnnotations(ColumnSchema col)
    {
        // Mermaid erDiagram only supports a single key annotation: PK, FK, or UK
        if (col.IsPrimaryKey) return " PK";
        return "";
    }

    private static string SanitizeMermaidType(string normalizedType, string nativeType, int? length, int? precision, int? scale)
    {
        // Mermaid type names must be simple identifiers (no parens, no spaces)
        return normalizedType;
    }

    /// <summary>
    /// Mermaid identifiers can't contain spaces or special chars.
    /// </summary>
    private static string SanitizeName(string name)
    {
        // Mermaid identifiers only allow alphanumerics and underscores
        var sb = new StringBuilder(name.Length);
        foreach (var c in name)
        {
            sb.Append(char.IsLetterOrDigit(c) || c == '_' ? c : '_');
        }
        return sb.ToString();
    }

    private static string SanitizeLabel(string label)
    {
        // Trim common FK prefixes for cleaner labels
        if (label.StartsWith("FK_", StringComparison.OrdinalIgnoreCase))
            label = label[3..];
        return Escape(label);
    }

    private static string Escape(string text)
    {
        return text.Replace("\"", "'");
    }

    private static DatabaseSchema FilterBySchema(DatabaseSchema source, string schemaName)
    {
        return new DatabaseSchema
        {
            Metadata = new SchemaMetadata
            {
                ExportedAt = source.Metadata.ExportedAt,
                QuadSchemaVersion = source.Metadata.QuadSchemaVersion,
                SourceDatabase = source.Metadata.SourceDatabase,
                SourceServer = source.Metadata.SourceServer,
                SourcePlatform = source.Metadata.SourcePlatform,
                SchemasIncluded = [schemaName],
            },
            Tables = source.Tables
                .Where(t => string.Equals(t.Schema, schemaName, StringComparison.OrdinalIgnoreCase))
                .ToList(),
            Views = source.Views
                .Where(v => string.Equals(v.Schema, schemaName, StringComparison.OrdinalIgnoreCase))
                .ToList(),
            Relationships = source.Relationships
                .Where(r =>
                    string.Equals(r.PrimarySchema, schemaName, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(r.ForeignSchema, schemaName, StringComparison.OrdinalIgnoreCase))
                .ToList(),
        };
    }
}
