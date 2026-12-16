using System.Security.Cryptography;
using System.Text;

namespace NovaIvr.Telephony;

/// <summary>Builds a safe folder name from a SIP Call-ID and checks path containment.</summary>
internal static class RecordingPaths
{
    /// <summary>
    /// Turns a SIP Call-ID into a safe folder name. Only ASCII letters, digits, '-' and '_' are kept;
    /// every other character is replaced with '_'. The result is limited to 64 characters. When anything
    /// was replaced or the name was cut, a dash and the first 8 hex digits of the SHA-256 of the
    /// original are appended, so names stay unique. An empty Call-ID gets a generated name.
    /// </summary>
    public static string SafeCallIdFolder(string? callId)
    {
        if (string.IsNullOrWhiteSpace(callId))
        {
            return "call-" + Guid.NewGuid().ToString("N")[..12];
        }

        var original = callId;
        var sb = new StringBuilder();
        var replaced = false;
        foreach (var ch in original)
        {
            if ((ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z') || (ch >= '0' && ch <= '9') || ch == '-' || ch == '_')
            {
                sb.Append(ch);
            }
            else
            {
                sb.Append('_');
                replaced = true;
            }
        }

        var name = sb.ToString();
        var cut = false;
        if (name.Length > 64)
        {
            name = name[..64];
            cut = true;
        }

        if (string.IsNullOrEmpty(name))
        {
            name = "call";
            replaced = true;
        }

        if (replaced || cut)
        {
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(original));
            var hex = Convert.ToHexString(hash).ToLowerInvariant()[..8];
            name = name + "-" + hex;
        }

        return name;
    }

    /// <summary>True when <paramref name="fullPath"/> is inside <paramref name="root"/> (or equal).</summary>
    public static bool IsInside(string root, string fullPath)
    {
        var rootFull = Path.GetFullPath(root);
        var fileFull = Path.GetFullPath(fullPath);
        if (!rootFull.EndsWith(Path.DirectorySeparatorChar))
        {
            rootFull += Path.DirectorySeparatorChar;
        }

        return fileFull.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase);
    }
}
