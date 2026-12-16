using System.Net;
using NovaIvr.Telephony;

namespace NovaIvr.Telephony.Tests;

public sealed class SipTestSettingsTests
{
    [Fact]
    public void TheDefaultsAreTheServerValues()
    {
        var settings = new SipTestSettings();

        Assert.Equal("0.0.0.0", settings.ListenIp);
        Assert.Equal(5060, settings.SipPort);
        Assert.Equal("udp", settings.Transport);
        Assert.Equal("10.7.7.14", settings.MediaIp);
        Assert.Equal(20000, settings.RtpPortStart);
        Assert.Equal(20100, settings.RtpPortEnd);
        Assert.Equal(new[] { "10.7.7.0/24" }, settings.AllowedPeers);
        Assert.Equal(new[] { "888" }, settings.AcceptedNumbers);
        Assert.Equal("Silence", settings.MediaMode);
        Assert.True(settings.SilenceMedia);
        Assert.Equal("Audio", settings.AudioFolder);
        Assert.Equal("greeting.wav", settings.DemoPrompt);
        Assert.Equal(120, settings.MaxPromptSeconds);
        Assert.False(settings.LogKeyValues);
        Assert.Equal(440, settings.ToneFrequency);
        Assert.Equal(1000, settings.ToneOnMilliseconds);
        Assert.Equal(1000, settings.ToneOffMilliseconds);
        Assert.Equal(60, settings.MaxCallSeconds);
        Assert.Equal(30, settings.MaxConcurrentCalls);
        Assert.Equal("Information", settings.LogLevel);
        Assert.True(settings.HangUpAfterGoodbye);
        Assert.Equal(500, settings.HangUpDelayMilliseconds);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(5001)]
    public void AHangUpDelayOutsideTheRangeIsRejected(int delay)
    {
        var settings = new SipTestSettings { HangUpDelayMilliseconds = delay };
        var error = Assert.Throws<SipTestConfigurationException>(settings.Validate);

        Assert.Contains("hangUpDelayMilliseconds", error.Message);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5000)]
    public void AHangUpDelayOnTheEdgesIsAccepted(int delay)
    {
        var settings = new SipTestSettings { HangUpDelayMilliseconds = delay };
        settings.Validate();
    }

    [Fact]
    public void TheShippedAppSettingsFileHoldsTheServerValues()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
        Assert.True(File.Exists(path), $"The settings file was not copied to the output: {path}");

        var settings = SipTestSettings.Load(path);
        settings.Validate();

        var json = File.ReadAllText(path);
        Assert.Contains("\"hangUpAfterGoodbye\"", json);
        Assert.Contains("\"hangUpDelayMilliseconds\"", json);

        Assert.Equal("10.7.7.14", settings.MediaIp);
        Assert.Equal("Record", settings.MediaMode);
        Assert.True(settings.RecordMedia);
        Assert.Equal("Audio", settings.AudioFolder);
        Assert.Equal("code.wav", settings.CollectPrompt);
        Assert.Equal("problem.wav", settings.CollectRetryPrompt);
        Assert.Equal("goodbye.wav", settings.GoodbyePrompt);
        Assert.Equal(1, settings.CollectMinDigits);
        Assert.Equal(10, settings.CollectMaxDigits);
        Assert.Equal("#", settings.CollectEndKey);
        Assert.Equal(10, settings.CollectFirstDigitTimeoutSeconds);
        Assert.Equal(5, settings.CollectInterDigitTimeoutSeconds);
        Assert.Equal(2, settings.CollectRetries);
        Assert.Equal(300, settings.MaxCallSeconds);
        Assert.True(settings.HangUpAfterGoodbye);
        Assert.Equal(500, settings.HangUpDelayMilliseconds);
        Assert.Equal("greeting.wav", settings.DemoPrompt);
        Assert.Equal(120, settings.MaxPromptSeconds);
        Assert.True(settings.LogKeyValues, "The server settings file must log the key values for the real test.");
        Assert.True(settings.IsAllowedPeer(IPAddress.Parse("10.7.7.10")));
        Assert.True(settings.IsAcceptedNumber("888"));
        Assert.False(settings.IsAcceptedNumber("999"));
    }

    [Theory]
    [InlineData("10.7.7.0/24", "10.7.7.10", true)]
    [InlineData("10.7.7.0/24", "10.7.7.255", true)]
    [InlineData("10.7.7.0/24", "10.7.8.1", false)]
    [InlineData("10.7.7.14", "10.7.7.14", true)]
    [InlineData("10.7.7.14", "10.7.7.15", false)]
    [InlineData("192.0.2.128/25", "192.0.2.200", true)]
    [InlineData("192.0.2.128/25", "192.0.2.100", false)]
    public void AllowedPeersAcceptsAddressesAndSubnets(string entry, string address, bool allowed)
    {
        var settings = new SipTestSettings { AllowedPeers = new List<string> { entry } };

        Assert.Equal(allowed, settings.IsAllowedPeer(IPAddress.Parse(address)));
    }

    [Theory]
    [InlineData("Silence", true)]
    [InlineData("silence", true)]
    [InlineData("TestTone", false)]
    [InlineData("testtone", false)]
    [InlineData("Prompt", false)]
    [InlineData("prompt", false)]
    public void MediaModeSelectsSilenceOrTheTestTone(string mode, bool silence)
    {
        var settings = new SipTestSettings { MediaMode = mode };
        settings.Validate();

        Assert.Equal(silence, settings.SilenceMedia);
    }

    [Theory]
    [InlineData("Prompt", true)]
    [InlineData("Silence", false)]
    [InlineData("TestTone", false)]
    public void PromptModeIsItsOwnMediaMode(string mode, bool prompt)
    {
        var settings = new SipTestSettings { MediaMode = mode };
        settings.Validate();

        Assert.Equal(prompt, settings.PromptMedia);
    }

    [Fact]
    public void ADemoPromptWithAPathIsRejected()
    {
        var settings = new SipTestSettings { MediaMode = "Prompt", DemoPrompt = "C:\\Audio\\greeting.wav" };
        var error = Assert.Throws<SipTestConfigurationException>(settings.Validate);

        Assert.Contains("demoPrompt", error.Message);
    }

    [Fact]
    public void AnEmptyAudioFolderIsRejected()
    {
        var settings = new SipTestSettings { AudioFolder = "  " };
        var error = Assert.Throws<SipTestConfigurationException>(settings.Validate);

        Assert.Contains("audioFolder", error.Message);
    }

    [Fact]
    public void AnUnknownMediaModeIsRejected()
    {
        var settings = new SipTestSettings { MediaMode = "Music" };
        var error = Assert.Throws<SipTestConfigurationException>(settings.Validate);

        Assert.Contains("mediaMode", error.Message);
        Assert.Contains("Silence", error.Message);
        Assert.Contains("TestTone", error.Message);
    }

    [Fact]
    public void ABadSettingGivesAClearMessage()
    {
        var settings = new SipTestSettings { AllowedPeers = new List<string> { "cucm.example.local" } };
        var error = Assert.Throws<SipTestConfigurationException>(settings.Validate);

        Assert.Contains("allowedPeers", error.Message);
    }

    [Fact]
    public void AnEmptyAllowedPeersListStopsTheProgram()
    {
        var settings = new SipTestSettings { AllowedPeers = new List<string>() };
        Assert.Throws<SipTestConfigurationException>(settings.Validate);
    }

    [Fact]
    public void TheLogIsOneFilePerDayAndOldFilesAreRemoved()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"novasip-log-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var old = Path.Combine(directory, $"nova-ivr-siptest-{DateTime.Today.AddDays(-20):yyyyMMdd}.log");
        var recent = Path.Combine(directory, $"nova-ivr-siptest-{DateTime.Today.AddDays(-3):yyyyMMdd}.log");
        File.WriteAllText(old, "old");
        File.WriteAllText(recent, "recent");

        try
        {
            using (var log = new SipLog(directory, "Information"))
            {
                log.Info("hello");
                Assert.Equal(Path.Combine(directory, $"nova-ivr-siptest-{DateTime.Today:yyyyMMdd}.log"), log.FilePath);
            }

            Assert.False(File.Exists(old), "A log file older than 14 days was not removed.");
            Assert.True(File.Exists(recent));
            Assert.Contains("hello", File.ReadAllText(Path.Combine(directory, $"nova-ivr-siptest-{DateTime.Today:yyyyMMdd}.log")));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void TheLogLevelHidesLowerLevels()
    {
        using var log = new SipLog(logDirectory: null, "Warning");
        log.Info("this line must not appear");
        log.Warn("this line must appear");

        // No file, no assertion on the console: only that the level parses and nothing throws.
        Assert.Equal(SipLogLevel.Warning, SipLog.ParseLevel("warning"));
        Assert.Throws<SipTestConfigurationException>(() => SipLog.ParseLevel("loud"));
    }
}
