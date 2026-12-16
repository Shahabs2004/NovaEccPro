using NovaIvr.Engine;
using NovaIvr.Telephony;
using NovaIvr.Workflow;

namespace NovaIvr.Engine.Tests;

public sealed class EngineAdapterTests
{
    private static DigitCollectorResult Digits(DigitCollectorOutcome outcome, string digits = "", string failure = "")
        => new()
        {
            Outcome = outcome,
            Digits = digits,
            LastFailureReason = failure,
        };

    private static VoiceRecordingResult Record(
        VoiceRecordingOutcome outcome,
        string verdict = "",
        string filePath = "",
        double durationSeconds = 0)
    {
        var result = new VoiceRecordingResult { Outcome = outcome };
        if (verdict.Length > 0 || filePath.Length > 0 || durationSeconds > 0)
        {
            result.Attempts.Add(new VoiceRecordingAttemptResult
            {
                Attempt = 1,
                Verdict = verdict,
                FilePath = filePath,
                Duration = TimeSpan.FromSeconds(durationSeconds),
            });
        }

        return result;
    }

    [Fact]
    public void DMap1_SuccessWithValidLength_IsReceivedDigits()
    {
        var result = EngineCallChannel.MapDigits(Digits(DigitCollectorOutcome.Success, "1856"), 4, 4);

        Assert.Equal(DigitsOutcome.Received, result.Outcome);
        Assert.Equal("1856", result.Digits);
    }

    [Fact]
    public void DMap2_SuccessWithWrongLength_IsReceivedEmpty()
    {
        var shortCode = EngineCallChannel.MapDigits(Digits(DigitCollectorOutcome.Success, "12"), 4, 4);
        var longCode = EngineCallChannel.MapDigits(Digits(DigitCollectorOutcome.Success, "12345"), 4, 4);

        Assert.Equal(DigitsOutcome.Received, shortCode.Outcome);
        Assert.Equal("", shortCode.Digits);
        Assert.Equal(DigitsOutcome.Received, longCode.Outcome);
        Assert.Equal("", longCode.Digits);
    }

    [Fact]
    public void DMap3_CallEnded_IsCallerHungUp()
    {
        var result = EngineCallChannel.MapDigits(Digits(DigitCollectorOutcome.CallEnded), 4, 4);

        Assert.Equal(DigitsOutcome.CallerHungUp, result.Outcome);
    }

    [Fact]
    public void DMap4_RetryLimit_NoInputIsTimedOut_EverythingElseIsInvalid()
    {
        var noInput = EngineCallChannel.MapDigits(
            Digits(DigitCollectorOutcome.RetryLimitReached, failure: "NoInput"), 4, 4);
        var partialTimeout = EngineCallChannel.MapDigits(
            Digits(DigitCollectorOutcome.RetryLimitReached, failure: "Timeout"), 4, 4);
        var invalid = EngineCallChannel.MapDigits(
            Digits(DigitCollectorOutcome.RetryLimitReached, failure: "Invalid"), 4, 4);
        var failed = EngineCallChannel.MapDigits(Digits(DigitCollectorOutcome.Failed), 4, 4);

        Assert.Equal(DigitsOutcome.TimedOut, noInput.Outcome);
        Assert.Equal(DigitsOutcome.Received, partialTimeout.Outcome);
        Assert.Equal("", partialTimeout.Digits);
        Assert.Equal(DigitsOutcome.Received, invalid.Outcome);
        Assert.Equal("", invalid.Digits);
        Assert.Equal(DigitsOutcome.Received, failed.Outcome);
        Assert.Equal("", failed.Digits);
    }

    [Fact]
    public void RMap1_SuccessWithPath_IsRecorded()
    {
        var result = EngineCallChannel.MapRecord(
            Record(VoiceRecordingOutcome.Success, "Valid", @"C:\rec\attempt-1.wav", 1.5));

        Assert.Equal(RecordOutcome.Recorded, result.Outcome);
        Assert.Equal(@"C:\rec\attempt-1.wav", result.RecordingPath);
        Assert.Equal(1.5, result.DurationSeconds, 3);
    }

    [Fact]
    public void RMap2_SuccessWithEmptyPath_IsFailedNeverRecorded()
    {
        var result = EngineCallChannel.MapRecord(Record(VoiceRecordingOutcome.Success, "Valid", "", 0));

        Assert.Equal(RecordOutcome.Failed, result.Outcome);
        Assert.NotEqual(RecordOutcome.Recorded, result.Outcome);
    }

    [Fact]
    public void RMap3_SilenceAndTooShort_AreSilent()
    {
        var silent = EngineCallChannel.MapRecord(
            Record(VoiceRecordingOutcome.RetryLimitReached, "Silent"));
        var tooShort = EngineCallChannel.MapRecord(
            Record(VoiceRecordingOutcome.RetryLimitReached, "TooShort"));

        Assert.Equal(RecordOutcome.Silent, silent.Outcome);
        Assert.Equal(RecordOutcome.Silent, tooShort.Outcome);
    }

    [Fact]
    public void RMap4_FailedOutcomes_AreFailed()
    {
        var failed = EngineCallChannel.MapRecord(Record(VoiceRecordingOutcome.Failed));
        var failedVerdict = EngineCallChannel.MapRecord(
            Record(VoiceRecordingOutcome.RetryLimitReached, "Failed"));

        Assert.Equal(RecordOutcome.Failed, failed.Outcome);
        Assert.Equal(RecordOutcome.Failed, failedVerdict.Outcome);
    }

    [Fact]
    public void RMap5_CallEnded_IsCallerHungUp()
    {
        var result = EngineCallChannel.MapRecord(Record(VoiceRecordingOutcome.CallEnded));

        Assert.Equal(RecordOutcome.CallerHungUp, result.Outcome);
    }

    [Fact]
    public void RMap6_RecordedOutcomeAlwaysHasAPath()
    {
        var all = new[]
        {
            Record(VoiceRecordingOutcome.Success, "Valid", "", 0),
            Record(VoiceRecordingOutcome.Success, "Valid", @"C:\rec\a.wav", 2),
            Record(VoiceRecordingOutcome.RetryLimitReached, "Silent"),
            Record(VoiceRecordingOutcome.Failed),
            Record(VoiceRecordingOutcome.CallEnded),
        };

        foreach (var input in all)
        {
            var result = EngineCallChannel.MapRecord(input);
            if (result.Outcome == RecordOutcome.Recorded)
            {
                Assert.False(string.IsNullOrWhiteSpace(result.RecordingPath));
            }
        }
    }
}
