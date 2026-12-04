using Xunit;
using NovaEccPro.Web;
using System.Linq;
using System.Xml.Linq;

namespace NovaEccPro.Tests;

/// <summary>
/// Unified CM receives the CIXML as escaped text inside AttributeValue. These tests parse the
/// response, take that text and parse it as XML, then compare what CURRI would see. A value is
/// escaped where it is inserted, and the whole CIXML is still escaped for the outer document, so
/// only a full round trip proves the value arrives intact.
/// </summary>
public class CixmlEscapingTests
{
    private const string Nasty = "A & B <\"x\"> 'y'";

    /// <summary>Builds the response, then returns the CIXML as parsed from AttributeValue's text.</summary>
    private static XElement CixmlFrom(string decision, CallDirective directive)
    {
        var xml = Xacml.Build(decision, directive);

        var document = XDocument.Parse(xml);
        var value = document.Descendants()
            .Single(element => element.Name.LocalName == "AttributeValue")
            .Value;

        return XElement.Parse(value);
    }

    private static string? ValueOf(XElement cixml, string elementName) =>
        cixml.Descendants().FirstOrDefault(e => e.Name.LocalName == elementName)?.Value;

    private static string? AttributeOf(XElement cixml, string elementName, string attributeName) =>
        (string?)cixml.Descendants()
            .FirstOrDefault(e => e.Name.LocalName == elementName)?
            .Attribute(attributeName);

    [Theory]
    [InlineData(Nasty)]
    [InlineData("Shahab Sadeghi")]
    [InlineData("Sadeghi @ IT(400)")]
    [InlineData("O'Connor & Sons")]
    public void Continue_CallingName_SurvivesTheRoundTrip(string name)
    {
        var cixml = CixmlFrom("Permit", new CallDirective { Kind = "continue", CallingName = name });

        Assert.Equal(name, AttributeOf(cixml, "modify", "callingname"));
    }

    [Theory]
    [InlineData(Nasty)]
    [InlineData("400")]
    public void Continue_Numbers_SurviveTheRoundTrip(string value)
    {
        var cixml = CixmlFrom("Permit", new CallDirective
        {
            Kind = "continue",
            CallingNumber = value,
            CalledNumber = value
        });

        Assert.Equal(value, AttributeOf(cixml, "modify", "callingnumber"));
        Assert.Equal(value, AttributeOf(cixml, "modify", "callednumber"));
    }

    [Fact]
    public void Divert_DestinationAndReason_SurviveTheRoundTrip()
    {
        var cixml = CixmlFrom("Permit", new CallDirective
        {
            Kind = "divert",
            Destination = Nasty,
            Reason = Nasty,
            ResetHistory = "resetAllHops"
        });

        Assert.Equal(Nasty, ValueOf(cixml, "destination"));
        Assert.Equal(Nasty, ValueOf(cixml, "reason"));
        Assert.Equal("resetAllHops", ValueOf(cixml, "resetCallHistory"));
    }

    [Fact]
    public void Reject_ReasonAndAnnouncement_SurviveTheRoundTrip()
    {
        var cixml = CixmlFrom("Deny", new CallDirective
        {
            Kind = "reject",
            Reason = Nasty,
            AnnouncementId = Nasty
        });

        Assert.Equal(Nasty, ValueOf(cixml, "reason"));
        Assert.Equal(Nasty, AttributeOf(cixml, "announce", "identification"));
    }

    [Fact]
    public void Continue_Greeting_SurvivesTheRoundTrip()
    {
        var cixml = CixmlFrom("Permit", new CallDirective
        {
            Kind = "continue",
            GreetingId = Nasty
        });

        Assert.Equal(Nasty, AttributeOf(cixml, "greeting", "identification"));
    }

    [Fact]
    public void ToCixml_EscapesEachValueBeforeTheOuterEscape()
    {
        var cixml = new CallDirective { Kind = "continue", CallingName = "A & B" }.ToCixml();

        // Insertion produces "A &amp; B" inside the attribute; the outer escape then turns its
        // ampersand into &amp;amp;, and the attribute quotes into &quot;.
        Assert.Contains("callingname=&quot;A &amp;amp; B&quot;", cixml);
    }

    [Fact]
    public void Build_EmitsTheExpectedDecision()
    {
        var xml = Xacml.Build("Deny", new CallDirective { Kind = "reject" });

        Assert.Contains("<Decision>Deny</Decision>", xml);
        Assert.Contains("ObligationId=\"urn:cisco:xacml:policy-attribute\"", xml);
    }

    [Fact]
    public void Xacml_Escape_Method_EscapesCorrectly()
    {
        var input = "Test & \" < > '";
        var escaped = Xacml.Escape(input);

        Assert.Equal("Test &amp; &quot; &lt; &gt; &apos;", escaped);
    }
}
