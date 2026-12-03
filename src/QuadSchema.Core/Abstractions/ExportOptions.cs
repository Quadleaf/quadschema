namespace QuadSchema.Core.Abstractions;

/// <summary>
/// Options controlling how and where schema data is exported.
/// </summary>
public class ExportOptions
{
    public string? OutputPath { get; set; }
    public string? OutputDirectory { get; set; }
    public bool PrettyPrint { get; set; } = true;
}
