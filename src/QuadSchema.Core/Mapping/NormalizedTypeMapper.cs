namespace QuadSchema.Core.Mapping;

/// <summary>
/// Maps platform-specific native database types to a cross-platform normalized type string.
/// Providers call this after reading native type info from the catalog.
/// </summary>
public static class NormalizedTypeMapper
{
    private static readonly Dictionary<string, string> SqlServerMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["bit"] = "boolean",
        ["tinyint"] = "int16",
        ["smallint"] = "int16",
        ["int"] = "int32",
        ["bigint"] = "int64",
        ["decimal"] = "decimal",
        ["numeric"] = "decimal",
        ["money"] = "decimal",
        ["smallmoney"] = "decimal",
        ["real"] = "float32",
        ["float"] = "float64",
        ["char"] = "string",
        ["nchar"] = "string",
        ["varchar"] = "string",
        ["nvarchar"] = "string",
        ["text"] = "text",
        ["ntext"] = "text",
        ["date"] = "date",
        ["time"] = "time",
        ["datetime"] = "datetime",
        ["datetime2"] = "datetime",
        ["datetimeoffset"] = "datetime",
        ["smalldatetime"] = "datetime",
        ["binary"] = "binary",
        ["varbinary"] = "binary",
        ["image"] = "binary",
        ["uniqueidentifier"] = "uuid",
        ["xml"] = "xml",
    };

    private static readonly Dictionary<string, string> Db2IBMiMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["SMALLINT"] = "int16",
        ["INTEGER"] = "int32",
        ["INT"] = "int32",
        ["BIGINT"] = "int64",
        ["DECIMAL"] = "decimal",
        ["NUMERIC"] = "decimal",
        ["REAL"] = "float32",
        ["DOUBLE"] = "float64",
        ["FLOAT"] = "float64",
        ["CHAR"] = "string",
        ["CHARACTER"] = "string",
        ["VARCHAR"] = "string",
        ["CLOB"] = "text",
        ["GRAPHIC"] = "string",
        ["VARGRAPHIC"] = "string",
        ["DBCLOB"] = "text",
        ["BINARY"] = "binary",
        ["VARBINARY"] = "binary",
        ["BLOB"] = "binary",
        ["DATE"] = "date",
        ["TIME"] = "time",
        ["TIMESTAMP"] = "datetime",
        ["XML"] = "xml",
    };

    private static readonly Dictionary<string, string> PostgresMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["boolean"] = "boolean",
        ["bool"] = "boolean",
        ["smallint"] = "int16",
        ["int2"] = "int16",
        ["integer"] = "int32",
        ["int4"] = "int32",
        ["bigint"] = "int64",
        ["int8"] = "int64",
        ["decimal"] = "decimal",
        ["numeric"] = "decimal",
        ["real"] = "float32",
        ["float4"] = "float32",
        ["double precision"] = "float64",
        ["float8"] = "float64",
        ["char"] = "string",
        ["character"] = "string",
        ["varchar"] = "string",
        ["character varying"] = "string",
        ["text"] = "text",
        ["date"] = "date",
        ["time"] = "time",
        ["timestamp"] = "datetime",
        ["timestamptz"] = "datetime",
        ["timestamp with time zone"] = "datetime",
        ["timestamp without time zone"] = "datetime",
        ["bytea"] = "binary",
        ["uuid"] = "uuid",
        ["xml"] = "xml",
        ["json"] = "text",
        ["jsonb"] = "text",
    };

    private static readonly Dictionary<string, Dictionary<string, string>> PlatformMaps = new(StringComparer.OrdinalIgnoreCase)
    {
        ["SqlServer"] = SqlServerMap,
        ["Db2IBMi"] = Db2IBMiMap,
        ["Postgres"] = PostgresMap,
    };

    /// <summary>
    /// Returns the normalized type for a given native type and platform.
    /// Falls back to "string" if the native type is not recognized.
    /// </summary>
    public static string Normalize(string platform, string nativeType)
    {
        if (string.IsNullOrWhiteSpace(nativeType))
            return "string";

        // Strip parenthesized length/precision — e.g. "varchar(50)" → "varchar"
        var baseType = nativeType.Contains('(')
            ? nativeType[..nativeType.IndexOf('(')].Trim()
            : nativeType.Trim();

        if (PlatformMaps.TryGetValue(platform, out var map) &&
            map.TryGetValue(baseType, out var normalized))
        {
            return normalized;
        }

        return "string";
    }
}
