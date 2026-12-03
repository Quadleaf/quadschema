namespace QuadSchema.Core.Abstractions;

/// <summary>
/// Thrown by <see cref="Services.QueryGuard"/> when a query fails validation
/// before execution. The <see cref="Reason"/> is one of the stable string
/// codes from <see cref="Models.QueryRejectionReason"/>.
/// </summary>
public class QueryRejectedException : Exception
{
    public string Reason { get; }

    public QueryRejectedException(string reason, string message)
        : base(message)
    {
        Reason = reason;
    }
}
