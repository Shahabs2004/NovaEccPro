using NovaIvr.Telephony;

namespace NovaIvr.Engine;

/// <summary>The immutable settings that one call channel needs. One copy is shared by all calls.</summary>
public sealed record EngineCallSettings
{
    public bool LogKeyValues { get; init; }

    public bool RecordStartBeep { get; init; } = true;

    public double RecordInitialSilenceTimeoutSeconds { get; init; } = 6;

    public double RecordSilenceThresholdDb { get; init; } = -45;

    public string RecordingsFolder { get; init; } = "Recordings";

    public int MinFreeDiskMegabytes { get; init; } = 200;

    public string UnknownNumberBehavior { get; init; } = "Default";

    public static EngineCallSettings FromSipSettings(SipTestSettings settings)
        => new()
        {
            LogKeyValues = settings.LogKeyValues,
            RecordStartBeep = settings.RecordStartBeep,
            RecordInitialSilenceTimeoutSeconds = settings.RecordInitialSilenceTimeoutSeconds,
            RecordSilenceThresholdDb = settings.RecordSilenceThresholdDb,
            RecordingsFolder = settings.RecordingsFolder,
            MinFreeDiskMegabytes = settings.MinFreeDiskMegabytes,
        };
}
