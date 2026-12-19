using NovaIvr.Data;
using NovaIvr.Telephony;

namespace NovaIvr.Engine.Tests;

/// <summary>An in-memory call store for the engine tests. It can delay or fail each write.</summary>
internal sealed class FakeCallStore : ICallStore, IWorkflowStore
{
    private readonly object _sync = new();
    private readonly List<string> _order = new();

    public HashSet<string> Blacklist { get; } = new(StringComparer.Ordinal);

    public Exception? BlacklistFailure { get; set; }

    public int BlacklistCalls { get; private set; }

    public Exception? StartFailure { get; set; }

    public Exception? FinishFailure { get; set; }

    public Exception? SaveFailure { get; set; }

    public TimeSpan StartDelay { get; set; }

    public TimeSpan FinishDelay { get; set; }

    public TimeSpan SaveDelay { get; set; }

    public int StartCalls { get; private set; }

    public int FinishCalls { get; private set; }

    public int SaveCalls { get; private set; }

    public IReadOnlyList<string> Order
    {
        get
        {
            lock (_sync)
            {
                return _order.ToArray();
            }
        }
    }

    public CallData? Started { get; private set; }

    public CallData? Finished { get; private set; }

    public CallData? Saved { get; private set; }

    public CallData? CompletedCall => Finished ?? Saved;

    public async Task<Guid> StartCallAsync(CallData call, CancellationToken cancellationToken = default)
    {
        lock (_sync)
        {
            _order.Add("start");
            StartCalls++;
        }

        if (StartDelay > TimeSpan.Zero)
        {
            await Task.Delay(StartDelay, cancellationToken).ConfigureAwait(false);
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (StartFailure != null)
        {
            throw StartFailure;
        }

        Started = Clone(call);
        return call.Id;
    }

    public async Task FinishCallAsync(CallData call, CancellationToken cancellationToken = default)
    {
        lock (_sync)
        {
            _order.Add("finish");
            FinishCalls++;
        }

        if (FinishDelay > TimeSpan.Zero)
        {
            await Task.Delay(FinishDelay, cancellationToken).ConfigureAwait(false);
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (FinishFailure != null)
        {
            throw FinishFailure;
        }

        Finished = Clone(call);
    }

    public async Task<Guid> SaveCallAsync(CallData call, CancellationToken cancellationToken = default)
    {
        lock (_sync)
        {
            _order.Add("save");
            SaveCalls++;
        }

        if (SaveDelay > TimeSpan.Zero)
        {
            await Task.Delay(SaveDelay, cancellationToken).ConfigureAwait(false);
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (SaveFailure != null)
        {
            throw SaveFailure;
        }

        Saved = Clone(call);
        return call.Id;
    }

    public Task<bool> IsBlacklistedAsync(string? number, CancellationToken cancellationToken = default)
    {
        BlacklistCalls++;
        if (BlacklistFailure != null)
        {
            throw BlacklistFailure;
        }

        if (string.IsNullOrWhiteSpace(number))
        {
            return Task.FromResult(false);
        }

        return Task.FromResult(Blacklist.Contains(number.Trim()));
    }

    public Task<PublishedWorkflow?> GetPublishedByNameAsync(string name, CancellationToken cancellationToken = default)
        => Task.FromResult<PublishedWorkflow?>(null);

    public Task<bool> WorkflowExistsByNameAsync(string name, CancellationToken cancellationToken = default)
        => Task.FromResult(true);

    public Task<bool> HasExpectedSchemaAsync(CancellationToken cancellationToken = default)
        => Task.FromResult(true);

    public IReadOnlyList<EntryPoint> EntryPoints { get; set; } = Array.Empty<EntryPoint>();

    public Task<IReadOnlyList<EntryPoint>> ListEntryPointsAsync(CancellationToken cancellationToken = default)
        => Task.FromResult(EntryPoints);

    public Task<int?> GetPublishedVersionNumberAsync(string name, CancellationToken cancellationToken = default)
        => Task.FromResult<int?>(null);

    private static CallData Clone(CallData call)
        => new()
        {
            Id = call.Id,
            SipCallId = call.SipCallId,
            CallerNumber = call.CallerNumber,
            CalledNumber = call.CalledNumber,
            StartUtc = call.StartUtc,
            AnswerUtc = call.AnswerUtc,
            EndUtc = call.EndUtc,
            DurationSeconds = call.DurationSeconds,
            Status = call.Status,
            EndReason = call.EndReason,
            WorkflowId = call.WorkflowId,
            WorkflowVersion = call.WorkflowVersion,
            Variables = call.Variables.ToList(),
            Events = call.Events.ToList(),
        };
}

/// <summary>A call context for handler tests: no SIP and no real audio unless a test asks for it.</summary>
internal sealed class FakeCallContext : ICallContext
{
    public string CallId { get; set; } = "fake-call-id-abc@test";

    public string? CallerId { get; set; } = "5551";

    public string? CalledNumber { get; set; } = "1000";

    public ICallMedia Media { get; set; } = new FakeCallMedia();

    public SipLog Log { get; set; } = new SipLog(null, "None");
}

internal sealed class FakeCallMedia : ICallMedia
{
    public FakePromptPlayer Player { get; set; } = new();

    public FakeAudioInput Audio { get; set; } = new();

    public KeyInput Keys { get; set; } = new();

    public bool IsHeld { get; set; }

    public PromptLibrary Prompts { get; set; } = new("", 120);

    IPromptPlayer ICallMedia.Player => Player;

    IAudioInput ICallMedia.Audio => Audio;

    IKeyInput ICallMedia.Keys => Keys;

    IPromptMediaSink ICallMedia.Sink => new FakeMediaSink();

    public void SetRecordingActive(bool active)
    {
    }

    private sealed class FakeMediaSink : IPromptMediaSink
    {
        public byte PayloadType => 0;

        public void SendPromptFrame(short[] samples, int offset, int count, bool marker)
        {
        }
    }
}

internal sealed class FakePromptPlayer : IPromptPlayer
{
    private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public List<string> PlayedPrompts { get; } = new();

    public bool BlockUntilCancelled { get; set; }

    public bool IsPaused { get; set; }

    /// <summary>Completes when a prompt starts playing.</summary>
    public Task Started => _started.Task;

    public async Task<PromptPlaybackResult> PlayAsync(string fileName, bool interruptOnKey, CancellationToken cancellationToken)
    {
        PlayedPrompts.Add(fileName);
        _started.TrySetResult();

        if (BlockUntilCancelled)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
        }

        cancellationToken.ThrowIfCancellationRequested();
        return new PromptPlaybackResult { Outcome = PromptOutcome.Completed };
    }

    public void OfferKey(char digit)
    {
    }
}

/// <summary>Feeds loud speech packets to the voice recorder, then stops.</summary>
internal sealed class FakeAudioInput : IAudioInput
{
    private int _sent;

    public int SpeechPackets { get; set; } = 200;

    public bool IsHeld => false;

    public Task<AudioPacket?> ReadAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_sent >= SpeechPackets)
        {
            return Task.FromResult<AudioPacket?>(null);
        }

        var payload = new byte[160];
        Array.Fill(payload, (byte)0x00); // mu-law loud speech
        var sequence = (ushort)(_sent + 1);
        var packet = new AudioPacket(payload, (uint)(_sent * 160), sequence, DateTimeOffset.UtcNow, 0);
        _sent++;
        return Task.FromResult<AudioPacket?>(packet);
    }

    public int DrainPending() => 0;
}
