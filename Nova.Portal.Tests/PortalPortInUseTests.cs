using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Connections;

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
}
