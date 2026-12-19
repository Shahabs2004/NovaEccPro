namespace NovaIvr.Telephony;

/// <summary>
/// Tracks recordings that are currently being written by a running call, so the
/// recordings-retention cleanup never deletes a file that is in use.
/// Paths are compared case-insensitively on their normalized full path.
/// </summary>
public interface IRecordingActivityTracker
{
    void Register(string path);
    void Unregister(string path);
    bool IsActive(string path);
}