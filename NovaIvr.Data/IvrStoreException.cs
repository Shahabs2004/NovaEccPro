namespace NovaIvr.Data;

/// <summary>The IVR database could not be reached or a command failed.</summary>
public sealed class IvrStoreException : Exception
{
    public IvrStoreException(
        string message,
        Exception? inner = null,
        int? sqlErrorNumber = null,
        string? sqlErrorText = null)
        : base(message, inner)
    {
        SqlErrorNumber = sqlErrorNumber;
        SqlErrorText = sqlErrorText;
    }

    /// <summary>The SQL Server error number, when the cause was a SQL Server error.</summary>
    public int? SqlErrorNumber { get; }

    /// <summary>The redacted SQL Server error text, when the cause was a SQL Server error.</summary>
    public string? SqlErrorText { get; }
}

/// <summary>Removes secrets from error text before it is shown or logged.</summary>
internal static class IvrErrorText
{
    /// <summary>
    /// Replaces the whole connection string and the connection string password, when present in
    /// the text, with "***". Everything else stays visible.
    /// </summary>
    public static string Redact(string? text, string? connectionString, string? password)
    {
        var result = text ?? "";
        if (!string.IsNullOrEmpty(connectionString))
        {
            result = result.Replace(connectionString, "***", StringComparison.Ordinal);
        }

        if (!string.IsNullOrEmpty(password))
        {
            result = result.Replace(password, "***", StringComparison.Ordinal);
        }

        return result;
    }
}
