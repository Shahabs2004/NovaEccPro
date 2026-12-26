using System.Security.Principal;

namespace Nova.Portal;

public sealed record GroupResolution(bool Ok, string? Sid, string? Error)
{
    public static GroupResolution Success(string sid) => new(true, sid, null);
    public static GroupResolution Failure(string error) => new(false, null, error);
}

public interface IGroupResolver
{
    Task<GroupResolution> ResolveAsync(string name, CancellationToken cancellationToken);
}

/// <summary>Turns DOMAIN\Group (or Group@domain) into a SID. No password is ever involved.</summary>
public sealed class NtAccountGroupResolver : IGroupResolver
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);
    private readonly Func<string, string> _translate;
    private readonly TimeSpan _timeout;

    public NtAccountGroupResolver(Func<string, string>? translate = null, TimeSpan? timeout = null)
    {
        _translate = translate ?? DefaultTranslate;
        _timeout = timeout ?? DefaultTimeout;
    }

    public async Task<GroupResolution> ResolveAsync(string name, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(name)) return GroupResolution.Failure("Enter a group name.");

        var normalized = NormalizeName(name);
        if (normalized.Length > PortalLimits.MaxNameLength)
            return GroupResolution.Failure("The group name is too long.");

        // The lookup can hang when a domain controller is slow, so a worker has a time limit.
        var work = Task.Run(() => _translate(normalized), cancellationToken);
        var finished = await Task.WhenAny(work, Task.Delay(_timeout, cancellationToken));
        if (finished != work)
        {
            _ = work.ContinueWith(task => _ = task.Exception, TaskScheduler.Default);
            return GroupResolution.Failure(
                $"The name '{normalized}' could not be checked in time. Check the name and try again.");
        }

        try
        {
            var sid = await work;
            return SidFormat.IsValid(sid)
                ? GroupResolution.Success(sid)
                : GroupResolution.Failure($"'{normalized}' is not a security group.");
        }
        catch (OperationCanceledException)
        {
            return GroupResolution.Failure("The check was cancelled.");
        }
        catch (Exception)
        {
            return GroupResolution.Failure($"The name '{normalized}' was not found. Use DOMAIN\\Group.");
        }
    }

    /// <summary>The Active Directory style "Group@domain" becomes the Windows style "domain\Group".</summary>
    internal static string NormalizeName(string name)
    {
        var trimmed = name.Trim();
        if (trimmed.Contains('@') && !trimmed.Contains('\\'))
        {
            var parts = trimmed.Split('@', 2);
            if (parts[0].Length > 0 && parts[1].Length > 0) return parts[1] + "\\" + parts[0];
        }

        return trimmed;
    }

    private static string DefaultTranslate(string name) =>
        new NTAccount(name).Translate(typeof(SecurityIdentifier)).Value;
}
