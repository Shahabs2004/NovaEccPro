namespace NovaCdr.Core.Cdr;

public record CdrRecord(
    string ClusterId,
    string Pkid,
    int CallManagerId,
    long CallId,
    DateTime OriginationUtc,
    DateTime? ConnectUtc,
    DateTime DisconnectUtc,
    int DurationSeconds,
    string Calling,
    string OriginalCalled,
    string FinalCalled,
    string LastRedirect,
    string CallingUser,
    string CalledUser,
    string OrigDevice,
    string DestDevice,
    int OrigCause,
    int DestCause,
    int LastRedirectReason,
    string HuntPilot);
