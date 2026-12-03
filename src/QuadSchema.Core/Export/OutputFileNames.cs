namespace QuadSchema.Core.Export;

/// <summary>
/// Turns database object names into safe file names for <c>--output-dir</c>.
/// Schema names come from the database, so they can contain path separators,
/// <c>..</c> or characters that are invalid on the local file system.
/// </summary>
internal static class OutputFileNames
{
    private static readonly char[] Invalid = Path.GetInvalidFileNameChars()
        .Concat(['/', '\\', ':', '*', '?', '"', '<', '>', '|'])
        .Distinct()
        .ToArray();

    public static string ForSchema(string schemaName, string extension)
    {
        var chars = schemaName.Select(c => Invalid.Contains(c) || char.IsControl(c) ? '_' : c).ToArray();
        var safe = new string(chars).Trim().TrimEnd('.');
        if (safe.Length == 0 || safe.All(c => c == '.'))
            safe = "_";
        return safe + extension;
    }

    /// <summary>
    /// Combines <paramref name="directory"/> and a sanitized file name and
    /// verifies the result stays inside <paramref name="directory"/>.
    /// </summary>
    public static string Combine(string directory, string schemaName, string extension)
    {
        var root = Path.GetFullPath(directory);
        var path = Path.GetFullPath(Path.Combine(root, ForSchema(schemaName, extension)));
        var rootWithSep = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
        if (!path.StartsWith(rootWithSep, StringComparison.Ordinal))
            throw new InvalidOperationException($"Refusing to write outside the output directory for schema '{schemaName}'.");
        return path;
    }
}
