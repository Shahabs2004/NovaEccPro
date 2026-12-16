namespace NovaIvr.Telephony;

/// <summary>One answered call, as a call handler sees it.</summary>
public interface ICallContext
{
    string CallId { get; }

    string? CallerId { get; }

    string? CalledNumber { get; }

    /// <summary>The media of this call: prompts, player, audio input, keys and recording capture.</summary>
    ICallMedia Media { get; }

    /// <summary>The log of the server.</summary>
    SipLog Log { get; }
}

/// <summary>The media objects of one call. Every object belongs to this call only.</summary>
public interface ICallMedia
{
    /// <summary>The audio folder with the prompts.</summary>
    PromptLibrary Prompts { get; }

    /// <summary>The prompt player of this call.</summary>
    IPromptPlayer Player { get; }

    /// <summary>The caller audio input of this call.</summary>
    IAudioInput Audio { get; }

    /// <summary>The keypad input of this call.</summary>
    IKeyInput Keys { get; }

    /// <summary>The sink for prompt frames and beeps of this call.</summary>
    IPromptMediaSink Sink { get; }

    /// <summary>True while the caller is on hold.</summary>
    bool IsHeld { get; }

    /// <summary>Starts or stops collecting caller audio packets for the voice recorder.</summary>
    void SetRecordingActive(bool active);
}

/// <summary>
/// Runs the IVR flow of one answered call. The server runs the handler once per call,
/// after the ACK and the media start. When the handler returns and the call is still active,
/// the server ends the call with BYE. When the handler throws, the server logs the error,
/// ends the call with BYE and keeps running.
/// </summary>
public interface ICallHandler
{
    Task HandleAsync(ICallContext call, CancellationToken cancellationToken);
}
