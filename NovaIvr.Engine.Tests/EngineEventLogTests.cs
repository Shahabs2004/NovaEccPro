using NovaIvr.Engine;

namespace NovaIvr.Engine.Tests;

public sealed class EngineEventLogTests
{
    [Fact]
    public void WriteMethods_DoNotThrowWhenSourceAbsent()
    {
        EngineEventLog.WriteInformation("info");
        EngineEventLog.WriteWarning("warn");
        EngineEventLog.WriteError("err");
    }
}