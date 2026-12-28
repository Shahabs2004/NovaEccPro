using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Connections;
using Microsoft.Extensions.Logging;

namespace Nova.Portal.Tests;

public class PortalPortInUseTests
{
    [Fact]
    public void ReturnsMessageForSocketError10048()
    {
        var ex = new SocketException(10048);
        Assert.NotNull(PortalPortInUse.GetMessage(ex));
    }

    [Fact]
    public void ReturnsMessageForSocketError10013()
    {
        var ex = new SocketException(10013);
        Assert.NotNull(PortalPortInUse.GetMessage(ex));
    }

    [Theory]
    [InlineData(10013)]
    [InlineData(10048)]
    public void ReturnsMessageForIOExceptionWrappingSocketException(int code)
    {
        var ex = new IOException("bind failed", new SocketException(code));
        Assert.NotNull(PortalPortInUse.GetMessage(ex));
    }

    [Fact]
    public void ReturnsMessageForNestedIOExceptionWrappingSocketException()
    {
        var ex = new IOException("outer", new IOException("inner", new SocketException(10013)));
        Assert.NotNull(PortalPortInUse.GetMessage(ex));
    }

    [Fact]
    public void ReturnsMessageForAddressInUseException()
    {
        var ex = new AddressInUseException("in use");
        Assert.NotNull(PortalPortInUse.GetMessage(ex));
    }

    [Fact]
    public void ReturnsNullForOtherException()
    {
        Assert.Null(PortalPortInUse.GetMessage(new InvalidOperationException("nope")));
    }

    private sealed class CapturingLogger : ILogger
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception)));
    }

    private sealed class ThrowingLogger : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull =>
            throw new ObjectDisposedException("EventLogInternal");
        public bool IsEnabled(LogLevel logLevel) => throw new ObjectDisposedException("EventLogInternal");
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            throw new ObjectDisposedException("EventLogInternal");
    }

    [Fact]
    public void ReportStartupFailureSwallowsThrowingLoggerAndReturnsOne()
    {
        var writer = new StringWriter();
        var message = PortalPortInUse.GetMessage(new SocketException(10048));

        var result = PortalPortInUse.ReportStartupFailure(new SocketException(10048), new ThrowingLogger(), writer);

        Assert.Equal(1, result);
        Assert.Equal(message, writer.ToString().Trim());
    }

    [Fact]
    public void ReportStartupFailureLogsOneCriticalAndWritesSameMessage()
    {
        var logger = new CapturingLogger();
        var writer = new StringWriter();
        var message = PortalPortInUse.GetMessage(new SocketException(10048));

        var result = PortalPortInUse.ReportStartupFailure(new SocketException(10048), logger, writer);

        Assert.Equal(1, result);
        var entry = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Critical, entry.Level);
        Assert.Equal(message, entry.Message);
        Assert.Equal(message, writer.ToString().Trim());
    }

    [Fact]
    public void ReportStartupFailureReturnsNotHandledAndWritesNothingForOtherException()
    {
        var logger = new CapturingLogger();
        var writer = new StringWriter();

        var result = PortalPortInUse.ReportStartupFailure(new InvalidOperationException("nope"), logger, writer);

        Assert.Null(result);
        Assert.Empty(logger.Entries);
        Assert.Equal("", writer.ToString());
    }
}
