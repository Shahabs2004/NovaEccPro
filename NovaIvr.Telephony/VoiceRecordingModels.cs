namespace NovaIvr.Telephony;

/// <summary>How the whole recording ended.</summary>
public enum VoiceRecordingOutcome
{
    /// <summary>A valid attempt was recorded.</summary>
    Success,

    /// <summary>All attempts were used without a valid recording.</summary>
    RetryLimitReached,

    /// <summary>The caller hung up, or the call was cancelled or reached maxCallSeconds.</summary>
    CallEnded,

    /// <summary>A disk, folder or path problem. The call keeps going.</summary>
    Failed,
}

/// <summary>Settings for one recording.</summary>
public sealed class VoiceRecordingOptions
{
    /// <summary>Prompt played before each attempt. Not interruptible.</summary>
    public string? InstructionPromptFile { get; set; }

    /// <summary>Prompt played before each repeat attempt. Not interruptible.</summary>
    public string? RetryPromptFile { get; set; }

    /// <summary>Play a 200 ms 1 kHz beep after the prompt. Default true.</summary>
    public bool StartBeep { get; set; } = true;

    /// <summary>Maximum length of one attempt, in seconds. Default 60.</summary>
    public int MaxSeconds { get; set; } = 60;

    /// <summary>Minimum length of a valid recording, in seconds. Default 1.0.</summary>
    public double MinSeconds { get; set; } = 1.0;

    /// <summary>End the attempt after this much silence following speech. Default 3.</summary>
    public double SilenceTimeoutSeconds { get; set; } = 3;

    /// <summary>No speech at all in this time is a Silent attempt. Default 6.</summary>
    public double InitialSilenceTimeoutSeconds { get; set; } = 6;

    /// <summary>Silence threshold in dBFS RMS of a 20 ms frame. Default -45.</summary>
    public double SilenceThresholdDb { get; set; } = -45;

    /// <summary>The key that ends the attempt early: '#', '*' or empty for none. Default '#'.</summary>
    public string EndKey { get; set; } = "#";

    /// <summary>Repeat attempts after a failed one. Default 2, so 3 attempts in total.</summary>
    public int Retries { get; set; } = 2;

    /// <summary>Recordings folder (relative or absolute).</summary>
    public string RecordingsFolder { get; set; } = "Recordings";

    /// <summary>Minimum free disk space in megabytes.</summary>
    public int MinFreeDiskMegabytes { get; set; } = 200;

    /// <summary>First attempt number used for file naming. Default 1. Lets numbering continue across a call.</summary>
    public int FirstAttemptNumber { get; set; } = 1;

    public bool HasEndKey => EndKey == "#" || EndKey == "*";
    public char EndKeyChar => string.IsNullOrEmpty(EndKey) ? '\0' : EndKey[0];
}

/// <summary>What one attempt did.</summary>
public sealed class VoiceRecordingAttemptResult
{
    public int Attempt { get; set; }
    public string EndReason { get; set; } = "";
    public string Verdict { get; set; } = "";
    public string FileName { get; set; } = "";
    public string FilePath { get; set; } = "";
    public TimeSpan Duration { get; set; }
    public double PeakDbfs { get; set; }
    public double AverageDbfs { get; set; }
    public int PacketsLost { get; set; }
    public int PacketsDropped { get; set; }
    public int FilledMilliseconds { get; set; }
}

/// <summary>What the recording did.</summary>
public sealed class VoiceRecordingResult
{
    public VoiceRecordingOutcome Outcome { get; set; } = VoiceRecordingOutcome.Failed;
    public int AttemptsUsed { get; set; }
    public List<VoiceRecordingAttemptResult> Attempts { get; set; } = new();
    public TimeSpan TotalElapsed { get; set; }
    public string? FailureReason { get; set; }
}
