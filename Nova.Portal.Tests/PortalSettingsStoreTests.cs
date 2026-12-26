using System.Text.Json;

namespace Nova.Portal.Tests;

public class PortalSettingsStoreTests
{
    private static string NewFolder()
    {
        var folder = Path.Combine(Path.GetTempPath(), "novaportal-store-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        return folder;
    }

    private static PortalSettings Sample() => new()
    {
        Port = 9443,
        EmergencyGroupName = TestData.EmergencyGroupName,
        EmergencyGroupSid = TestData.EmergencySid,
        AllowedDomainGroups = new() { new GroupEntry(TestData.GroupName, TestData.GroupSid) }
    };

    [Fact]
    public void RoundTripSaveAndLoad()
    {
        var folder = NewFolder();
        new PortalSettingsStore(folder).Save(Sample());

        var reopened = new PortalSettingsStore(folder);

        Assert.Null(reopened.Problem);
        Assert.Equal(9443, reopened.Current.Port);
        Assert.Equal(TestData.EmergencyGroupName, reopened.Current.EmergencyGroupName);
        Assert.Equal(TestData.EmergencySid, reopened.Current.EmergencyGroupSid);
        var group = Assert.Single(reopened.Current.AllowedDomainGroups);
        Assert.Equal(TestData.GroupName, group.Name);
        Assert.Equal(TestData.GroupSid, group.Sid);
    }

    [Fact]
    public void SaveWritesTempThenReplace()
    {
        var folder = NewFolder();
        var store = new PortalSettingsStore(folder);

        store.Save(Sample());

        Assert.True(File.Exists(Path.Combine(folder, "settings.json")));
        Assert.False(File.Exists(Path.Combine(folder, "settings.json.tmp")));
    }

    [Fact]
    public void MissingFileReturnsDefaultSettings()
    {
        var store = new PortalSettingsStore(NewFolder());

        Assert.Null(store.Problem);
        Assert.Equal(8443, store.Current.Port);
        Assert.Equal("NovaPortalAdmins", store.Current.EmergencyGroupName);
        Assert.Empty(store.Current.AllowedDomainGroups);
        Assert.Equal("", store.Current.EmergencyGroupSid);
    }

    [Fact]
    public void CorruptJsonFallsBackToBootstrapOnly()
    {
        var folder = NewFolder();
        File.WriteAllText(Path.Combine(folder, "settings.json"), "{ this is not json");

        var store = new PortalSettingsStore(folder);

        Assert.NotNull(store.Problem);
        Assert.Empty(store.Current.AllowedDomainGroups);
        Assert.Equal("", store.Current.EmergencyGroupSid);
    }

    [Fact]
    public void InvalidPortFallsBackToBootstrapOnly()
    {
        var folder = NewFolder();
        File.WriteAllText(Path.Combine(folder, "settings.json"), """{ "Port": 0 }""");

        var store = new PortalSettingsStore(folder);

        Assert.NotNull(store.Problem);
        Assert.Equal(8443, store.Current.Port);
    }

    [Fact]
    public void InvalidSidInFileFallsBackToBootstrapOnly()
    {
        var folder = NewFolder();
        File.WriteAllText(Path.Combine(folder, "settings.json"),
            """{ "Port": 8443, "AllowedDomainGroups": [ { "Name": "DOMAIN\\NovaAdmins", "Sid": "not-a-sid" } ] }""");

        var store = new PortalSettingsStore(folder);

        Assert.NotNull(store.Problem);
        Assert.Empty(store.Current.AllowedDomainGroups);
    }

    [Fact]
    public void FallbackLogsClearError()
    {
        var folder = NewFolder();
        File.WriteAllText(Path.Combine(folder, "settings.json"), "broken");
        var messages = new List<string>();

        _ = new PortalSettingsStore(folder, messages.Add);

        var message = Assert.Single(messages);
        Assert.Contains("settings.json", message);
        Assert.Contains("bootstrap", message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void FallbackNeverOpensAccess()
    {
        var folder = NewFolder();
        File.WriteAllText(Path.Combine(folder, "settings.json"), "broken");
        var store = new PortalSettingsStore(folder);

        var context = new AccessContext(true, TestData.UserName, new[] { TestData.EmergencySid },
            System.Net.IPAddress.Parse(TestData.OtherAddress), System.Net.IPAddress.Loopback);
        var decision = AccessEvaluator.Evaluate(context, AccessSettings.From(store.Current));

        Assert.False(decision.Allowed);
        Assert.Empty(store.Current.AllowedDomainGroups);
        Assert.Equal("", store.Current.EmergencyGroupSid);
    }

    [Fact]
    public void SaveDoesNotContainSecrets()
    {
        var folder = NewFolder();
        new PortalSettingsStore(folder).Save(Sample());

        var text = File.ReadAllText(Path.Combine(folder, "settings.json")).ToLowerInvariant();

        Assert.DoesNotContain("password", text);
        Assert.DoesNotContain("token", text);
        Assert.DoesNotContain("cookie", text);
    }

    [Fact]
    public void TooManyGroupsIsRejected()
    {
        var store = new PortalSettingsStore(NewFolder());
        var settings = new PortalSettings
        {
            AllowedDomainGroups = Enumerable.Range(0, PortalLimits.MaxGroups + 1)
                .Select(i => new GroupEntry($"{TestData.GroupName}{i}", $"S-1-5-21-1-2-3-{i}")).ToList()
        };

        Assert.Throws<InvalidDataException>(() => store.Save(settings));
    }

    [Fact]
    public void NameTooLongIsRejected()
    {
        var store = new PortalSettingsStore(NewFolder());
        var settings = new PortalSettings
        {
            AllowedDomainGroups = new()
            {
                new GroupEntry(new string('x', PortalLimits.MaxNameLength + 1), TestData.GroupSid)
            }
        };

        Assert.Throws<InvalidDataException>(() => store.Save(settings));
    }

    [Fact]
    public void EmptyGroupNameIsRejected()
    {
        var store = new PortalSettingsStore(NewFolder());
        var settings = new PortalSettings
        {
            AllowedDomainGroups = new() { new GroupEntry("  ", TestData.GroupSid) }
        };

        Assert.Throws<InvalidDataException>(() => store.Save(settings));
    }

    [Fact]
    public void SavedFileIsReadableJson()
    {
        var folder = NewFolder();
        new PortalSettingsStore(folder).Save(Sample());

        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "settings.json")));

        Assert.Equal(9443, document.RootElement.GetProperty("Port").GetInt32());
    }
}
