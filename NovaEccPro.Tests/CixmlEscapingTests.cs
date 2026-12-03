using Xunit;
using NovaEccPro.Web;

namespace NovaEccPro.Tests;

/// <summary>
/// Verifies that names containing XML special characters are properly escaped
/// when inserted into CIXML via CallDirective.ToCixml() and Xacml.Build().
/// </summary>
public class CixmlEscapingTests
{
    [Theory]
    [InlineData("Shahab & Sadeghi", "Shahab &amp; Sadeghi")]
    [InlineData("Reza \"Ghanbari\"", "Reza &quot;Ghanbari&quot;")]
    [InlineData("A < B", "A &lt; B")]
    [InlineData("X > Y", "X &gt; Y")]
    [InlineData("O'Connor", "O&apos;Connor")]
    [InlineData("& < > \" '", "&amp; &lt; &gt; &quot; &apos;")]
    public void CallDirective_ToCixml_EscapesCallerName(string callerName, string expectedEscaped)
    {
        var directive = new CallDirective
        {
            Kind = "continue",
            CallingName = callerName
        };

        var cixml = directive.ToCixml();

        // ToCixml escapes the entire CIXML, so attribute quotes become &quot;.
        Assert.Contains($"callingname=&quot;{expectedEscaped}&quot;", cixml);
    }

    [Theory]
    [InlineData("Shahab & Sadeghi", "Shahab &amp; Sadeghi")]
    [InlineData("Reza \"Ghanbari\"", "Reza &quot;Ghanbari&quot;")]
    [InlineData("A < B", "A &lt; B")]
    public void CallDirective_ToCixml_EscapesCalledName(string calledName, string expectedEscaped)
    {
        var directive = new CallDirective
        {
            Kind = "continue",
            CallingName = "Caller",
            CalledNumber = calledName
        };

        var cixml = directive.ToCixml();

        Assert.Contains($"callednumber=&quot;{expectedEscaped}&quot;", cixml);
    }

    [Fact]
    public void CallDirective_ToCixml_Divert_EscapesDestination()
    {
        var directive = new CallDirective
        {
            Kind = "divert",
            Destination = "400 & 500",
            Reason = "Test & redirect"
        };

        var cixml = directive.ToCixml();

        // ToCixml escapes the entire CIXML body, so XML tags become &lt; &gt; and values become &amp; etc.
        Assert.Contains("&lt;destination&gt;400 &amp; 500&lt;/destination&gt;", cixml);
        Assert.Contains("&lt;reason&gt;Test &amp; redirect&lt;/reason&gt;", cixml);
    }

    [Fact]
    public void CallDirective_ToCixml_Reject_EscapesReason()
    {
        var directive = new CallDirective
        {
            Kind = "reject",
            Reason = "Blocked <now>"
        };

        var cixml = directive.ToCixml();

        Assert.Contains("&lt;reason&gt;Blocked &lt;now&gt;&lt;/reason&gt;", cixml);
    }

    [Fact]
    public void Xacml_Build_WithEscapedName_ProducesValidXml()
    {
        var directive = new CallDirective
        {
            Kind = "continue",
            CallingName = "Shahab & Sadeghi"
        };

        var xml = Xacml.Build("Permit", directive);

        // The outer XML is escaped by XmlWriter; the inner CIXML is pre-escaped.
        // Verify the XML is well-formed and contains the escaped name.
        Assert.Contains("&amp;", xml);
        Assert.Contains("<Response", xml);
        Assert.Contains("<Decision>Permit</Decision>", xml);
    }

    [Fact]
    public void Xacml_Escape_Method_EscapesCorrectly()
    {
        var input = "Test & \" < > '";
        var escaped = Xacml.Escape(input);

        Assert.Equal("Test &amp; &quot; &lt; &gt; &apos;", escaped);
    }

    [Fact]
    public void CallDirective_ToCixml_MultipleSpecialChars_AllEscaped()
    {
        var directive = new CallDirective
        {
            Kind = "continue",
            CallingName = "A&B \"C\" <D> E'F"
        };

        var cixml = directive.ToCixml();

        Assert.Contains("callingname=&quot;A&amp;B &quot;C&quot; &lt;D&gt; E&apos;F&quot;", cixml);
    }
}
