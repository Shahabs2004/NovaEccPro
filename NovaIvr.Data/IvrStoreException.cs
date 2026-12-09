namespace NovaIvr.Data;

/// <summary>The IVR database could not be reached or a command failed.</summary>
public sealed class IvrStoreException : Exception
{
    public IvrStoreException(string message, Exception? inner = null)
        : base(message, inner)
    {
    }
}
