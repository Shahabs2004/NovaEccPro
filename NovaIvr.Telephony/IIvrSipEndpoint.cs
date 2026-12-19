using System.Net;

namespace NovaIvr.Telephony;

/// <summary>
/// The SIP side of the program, behind an interface.
/// Later steps use this to run a workflow against a fake call instead of a real one.
/// This step has one implementation: <see cref="SipTestServer"/>.
/// </summary>
public interface IIvrSipEndpoint : IDisposable
{
    /// <summary>The UDP address and port the endpoint listens on.</summary>
    IPEndPoint LocalEndPoint { get; }

    /// <summary>All calls that have ended, oldest first.</summary>
    IReadOnlyList<CallRecord> Calls { get; }

    /// <summary>Raised once when a call has ended, for any reason.</summary>
    event Action<CallRecord>? CallCompleted;

    /// <summary>Binds the SIP port and starts to listen. Throws <see cref="SipTestConfigurationException"/> when the port cannot be bound.</summary>
    void Start();

    /// <summary>Stops accepting new calls. Existing calls keep running. OPTIONS keep being answered.</summary>
    void BeginStop();

    /// <summary>Stops listening and ends the active calls.</summary>
    Task StopAsync();
}
