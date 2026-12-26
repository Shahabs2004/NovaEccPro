namespace Nova.Portal.Tests;

/// <summary>Stands in for Active Directory: only the names the test maps are found.</summary>
public sealed class FakeGroupResolver : IGroupResolver
{
    public Dictionary<string, string> Map { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> Asked { get; } = new();

    public Task<GroupResolution> ResolveAsync(string name, CancellationToken cancellationToken)
    {
        Asked.Add(name);
        return Task.FromResult(Map.TryGetValue(name, out var sid)
            ? GroupResolution.Success(sid)
            : GroupResolution.Failure($"The name '{name}' was not found."));
    }
}
