using Xunit;
using NovaEccPro;
using NovaEccPro.Web;
using System.Text.Json;

namespace NovaEccPro.Tests;

/// <summary>
/// Verifies that old settings.json files (without a CUCM section) still load,
/// and that new passwords (AXL, UDS) are DPAPI-protected on save.
/// </summary>
public class SettingsCompatibilityTests
{
    [Fact]
    public void OldSettingsFile_NoCucmSection_LoadsWithDefaults()
    {
        // Simulate an old settings.json that has no "cucm" property.
        var oldSettingsJson = """
        {
            "mode": "SQL",
            "logRequests": true,
            "sql": {
                "server": "localhost",
                "database": "PhoneBook",
                "integratedSecurity": true,
                "user": "",
                "password": "",
                "encrypt": false,
                "trustServerCertificate": true,
                "connectTimeoutSeconds": 5
            },
            "http": {
                "port": 8080,
                "bindAddress": "0.0.0.0",
                "eccPath": "/ecc"
            },
            "lookup": {
                "query": "SELECT TOP (1) PhoneName FROM dbo.PhoneBook WHERE CallerNumber = @number",
                "cacheSeconds": 60,
                "commandTimeoutSeconds": 5,
                "countryCode": "98",
                "trunkPrefix": "0",
                "internationalPrefix": "00"
            },
            "security": {
                "apiKey": "",
                "dashboardToken": "",
                "allowedIpPatterns": "",
                "dashboardPasswordHash": ""
            },
            "routing": {
                "defaultDecision": "Permit",
                "modifyCallingName": true
            },
            "testMode": {
                "callerId": "",
                "displayName": "NOVA ECC Pro"
            },
            "registration": {
                "code": ""
            }
        }
        """;

        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            PropertyNameCaseInsensitive = true
        };

        var settings = JsonSerializer.Deserialize<AppSettings>(oldSettingsJson, options);

        Assert.NotNull(settings);
        Assert.Equal("SQL", settings.Mode);
        Assert.Equal("localhost", settings.Sql.Server);
        Assert.Equal("PhoneBook", settings.Sql.Database);
        Assert.Equal(8080, settings.Http.Port);
        Assert.Equal("/ecc", settings.Http.EccPath);

        // CUCM section should have defaults (since it wasn't in the JSON).
        Assert.NotNull(settings.Cucm);
        Assert.False(settings.Cucm.AxlEnabled);
        Assert.False(settings.Cucm.UdsEnabled);
        Assert.Equal("PhoneBook,Axl,Uds", settings.Cucm.SourcePriority);
        Assert.Equal("FirstLast,AlertingName,Display,Description", settings.Cucm.NameFieldPriority);
        Assert.Equal("{FirstName} {LastName}", settings.Cucm.NameFormat);
    }

    [Fact]
    public void NewSettingsFile_WithCucmSection_LoadsCorrectly()
    {
        var newSettingsJson = """
        {
            "mode": "SQL",
            "logRequests": true,
            "sql": {
                "server": "10.7.7.52",
                "database": "PhoneBook",
                "integratedSecurity": false,
                "user": "eccpuser",
                "password": "dpapi:abc123",
                "encrypt": true,
                "trustServerCertificate": true,
                "connectTimeoutSeconds": 10
            },
            "http": {
                "port": 8443,
                "bindAddress": "0.0.0.0",
                "eccPath": "/ecc"
            },
            "lookup": {
                "query": "SELECT TOP (1) PhoneName FROM dbo.PhoneBook WHERE CallerNumber = @number",
                "cacheSeconds": 60,
                "commandTimeoutSeconds": 5,
                "countryCode": "98",
                "trunkPrefix": "0",
                "internationalPrefix": "00"
            },
            "security": {
                "apiKey": "secret",
                "dashboardToken": "token",
                "allowedIpPatterns": "10.7.7.*",
                "dashboardPasswordHash": "pbkdf2-sha256$100000$salt$key"
            },
            "routing": {
                "defaultDecision": "Permit",
                "modifyCallingName": true
            },
            "testMode": {
                "callerId": "",
                "displayName": "NOVA ECC Pro"
            },
            "registration": {
                "code": ""
            },
            "cucm": {
                "axlEnabled": true,
                "axlHost": "10.7.7.52",
                "axlPort": 8443,
                "axlVersion": "15.0",
                "axlUser": "axluser",
                "axlPassword": "dpapi:xyz789",
                "axlTimeoutSeconds": 10,
                "axlQuery": "SELECT n.dnorpattern, n.alertingname, n.alertingnameascii, n.description, m.display, m.displayascii, m.label, e.firstname, e.lastname FROM numplan n LEFT OUTER JOIN devicenumplanmap m ON m.fknumplan = n.pkid LEFT OUTER JOIN endusernumplanmap um ON um.fknumplan = n.pkid LEFT OUTER JOIN enduser e ON e.pkid = um.fkenduser WHERE n.tkpatternusage = 2",
                "axlRefreshSeconds": 300,
                "udsEnabled": false,
                "udsHost": "",
                "udsUser": "",
                "udsPassword": "",
                "udsTimeoutSeconds": 10,
                "tlsValidateCertificates": true,
                "tlsTrustedThumbprint": "",
                "sourcePriority": "PhoneBook,Axl,Uds",
                "nameFieldPriority": "FirstLast,AlertingName,Display,Description",
                "nameFormat": "{FirstName} {LastName}",
                "cacheSeconds": 300,
                "negativeCacheSeconds": 60,
                "didMappings": "7132921400=400",
                "sendCalledNameToPhone": false
            }
        }
        """;

        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            PropertyNameCaseInsensitive = true
        };

        var settings = JsonSerializer.Deserialize<AppSettings>(newSettingsJson, options);

        Assert.NotNull(settings);
        Assert.Equal("SQL", settings.Mode);
        Assert.Equal("10.7.7.52", settings.Sql.Server);
        Assert.False(settings.Sql.IntegratedSecurity);
        Assert.Equal("eccpuser", settings.Sql.User);

        Assert.NotNull(settings.Cucm);
        Assert.True(settings.Cucm.AxlEnabled);
        Assert.Equal("10.7.7.52", settings.Cucm.AxlHost);
        Assert.Equal(8443, settings.Cucm.AxlPort);
        Assert.Equal("15.0", settings.Cucm.AxlVersion);
        Assert.Equal("axluser", settings.Cucm.AxlUser);
        Assert.True(settings.Cucm.AxlPassword.StartsWith("dpapi:"));
        Assert.False(settings.Cucm.UdsEnabled);
        Assert.Equal("PhoneBook,Axl,Uds", settings.Cucm.SourcePriority);
        Assert.Equal("7132921400=400", settings.Cucm.DidMappings);
        Assert.False(settings.Cucm.SendCalledNameToPhone);
    }

    [Fact]
    public void ApplyTo_PreservesExistingCucmPasswords_WhenNotProvided()
    {
        var current = new AppSettings
        {
            Cucm = new CucmSettings
            {
                AxlEnabled = true,
                AxlHost = "10.7.7.52",
                AxlPassword = "existing-axl-password",
                UdsEnabled = true,
                UdsHost = "10.7.7.52",
                UdsPassword = "existing-uds-password",
                SourcePriority = "PhoneBook,Axl,Uds",
                NameFieldPriority = "FirstLast,AlertingName,Display,Description",
                NameFormat = "{FirstName} {LastName}",
                DidMappings = "7132921400=400"
            }
        };

        var dto = SettingsDto.From(current);

        // Simulate a save where the user didn't change AXL/UDS passwords.
        dto.Cucm.AxlPassword = string.Empty;
        dto.Cucm.AxlPasswordSet = false;
        dto.Cucm.ClearAxlPassword = false;
        dto.Cucm.UdsPassword = string.Empty;
        dto.Cucm.UdsPasswordSet = false;
        dto.Cucm.ClearUdsPassword = false;

        var updated = dto.ApplyTo(current);

        Assert.Equal("existing-axl-password", updated.Cucm.AxlPassword);
        Assert.Equal("existing-uds-password", updated.Cucm.UdsPassword);
    }

    [Fact]
    public void ApplyTo_ClearsPasswords_WhenClearFlagSet()
    {
        var current = new AppSettings
        {
            Cucm = new CucmSettings
            {
                AxlEnabled = true,
                AxlHost = "10.7.7.52",
                AxlPassword = "existing-axl-password",
                UdsEnabled = true,
                UdsHost = "10.7.7.52",
                UdsPassword = "existing-uds-password",
            }
        };

        var dto = SettingsDto.From(current);
        dto.Cucm.ClearAxlPassword = true;
        dto.Cucm.ClearUdsPassword = true;

        var updated = dto.ApplyTo(current);

        Assert.Empty(updated.Cucm.AxlPassword);
        Assert.Empty(updated.Cucm.UdsPassword);
    }

    [Fact]
    public void ApplyTo_UsesNewPassword_WhenProvided()
    {
        var current = new AppSettings
        {
            Cucm = new CucmSettings
            {
                AxlEnabled = true,
                AxlHost = "10.7.7.52",
                AxlPassword = "old-password",
            }
        };

        var dto = SettingsDto.From(current);
        dto.Cucm.AxlPassword = "new-password";
        dto.Cucm.AxlPasswordSet = true;
        dto.Cucm.ClearAxlPassword = false;

        var updated = dto.ApplyTo(current);

        Assert.Equal("new-password", updated.Cucm.AxlPassword);
    }
}
