using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using NovaIvr.Data;

namespace NovaIvr.Engine;

/// <summary>
/// Builds the short error text for the engine log. When the cause is a SQL Server error, the text
/// has the SQL error number and the redacted SQL Server error text only. It never has the server
/// name, the login name of the connection or a password.
/// </summary>
internal static class EngineDatabaseError
{
    private static readonly Regex PasswordPattern =
        new(@"(?i)\b(password|pwd)\s*=\s*[^;]*", RegexOptions.Compiled);

    private static readonly Regex UserIdPattern =
        new(@"(?i)\b(user\s*id|uid)\s*=\s*[^;]*", RegexOptions.Compiled);

    public static string Describe(Exception? exception)
    {
        if (exception == null)
        {
            return "unknown error";
        }

        var chain = Flatten(exception);

        foreach (var item in chain)
        {
            if (item is IvrStoreException { SqlErrorNumber: int number } storeError)
            {
                return $"SQL error {number}: {Redact(storeError.SqlErrorText)}";
            }
        }

        foreach (var item in chain)
        {
            if (item is SqlException sqlError)
            {
                return $"SQL error {sqlError.Number}: {Redact(sqlError.Message)}";
            }
        }

        foreach (var item in chain)
        {
            if (item is IvrStoreException storeError)
            {
                return Redact(storeError.Message);
            }
        }

        return $"{exception.GetType().Name}: {Redact(exception.Message)}";
    }

    /// <summary>Replaces connection-string password and user values in text with "***".</summary>
    public static string Redact(string? text)
    {
        var result = text ?? "";
        result = PasswordPattern.Replace(result, match => match.Groups[1].Value + "=***");
        result = UserIdPattern.Replace(result, match => match.Groups[1].Value + "=***");
        return result;
    }

    private static List<Exception> Flatten(Exception root)
    {
        var list = new List<Exception>();
        var queue = new Queue<Exception>();
        var seen = new HashSet<Exception>(ReferenceEqualityComparer.Instance);
        queue.Enqueue(root);

        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            if (!seen.Add(current))
            {
                continue;
            }

            list.Add(current);
            if (current is AggregateException aggregate)
            {
                foreach (var inner in aggregate.InnerExceptions)
                {
                    queue.Enqueue(inner);
                }
            }

            if (current.InnerException != null)
            {
                queue.Enqueue(current.InnerException);
            }
        }

        return list;
    }
}
