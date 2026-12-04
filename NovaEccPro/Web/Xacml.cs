using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace NovaEccPro.Web;

/// <summary>
/// Builds and reads the XACML/CIXML payloads CUCM exchanges with an External Call Control
/// route server (CURRI), including every routing directive Unified CM supports:
/// continue (with greeting / name / number modification), divert and reject.
/// </summary>
public static class Xacml
{
    public const string CallingNumberAttribute = "urn:Cisco:uc:1.0:callingnumber";
    public const string TransformedCgpnAttribute = "urn:Cisco:uc:1.0:transformedcgpn";
    public const string CalledNumberAttribute = "urn:Cisco:uc:1.0:callednumber";
    public const string TransformedCdpnAttribute = "urn:Cisco:uc:1.0:transformedcdpn";

    public sealed record CallContext(string Caller, string Called, string RawCaller, string RawCalled);

    /// <summary>Calling number prefers the transformed CGPN; called number prefers the transformed CDPN.</summary>
    public static CallContext ExtractCallContext(string xml)
    {
        var document = XDocument.Parse(xml, LoadOptions.None);

        var caller = ExtractAttribute(document, TransformedCgpnAttribute)
                     ?? ExtractAttribute(document, CallingNumberAttribute)
                     ?? string.Empty;

        var called = ExtractAttribute(document, TransformedCdpnAttribute)
                     ?? ExtractAttribute(document, CalledNumberAttribute)
                     ?? string.Empty;

        var rawCaller = ExtractAttribute(document, CallingNumberAttribute)
                        ?? caller;
        var rawCalled = ExtractAttribute(document, CalledNumberAttribute)
                        ?? called;

        return new CallContext(caller, called, rawCaller, rawCalled);
    }

    public static string ExtractCaller(string xml) => ExtractCallContext(xml).Caller;

    /// <summary>Returns the trimmed attribute value, or null when the attribute is absent or empty.</summary>
    public static string? ExtractAttribute(XDocument document, string attributeId)
    {
        var attribute = document
            .Descendants()
            .FirstOrDefault(element =>
                string.Equals(element.Name.LocalName, "Attribute", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(GetAttribute(element, "AttributeId"), attributeId, StringComparison.OrdinalIgnoreCase));

        var value = attribute?
            .Descendants()
            .FirstOrDefault(element =>
                string.Equals(element.Name.LocalName, "AttributeValue", StringComparison.OrdinalIgnoreCase))
            ?.Value;

        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    [Obsolete("Use ExtractCallContext so the called number is available for routing rules.")]
    public static string Build(string? callingName) => Build("Permit", new CallDirective { CallingName = callingName });

    /// <summary>
    /// Permit + continue, or Deny + reject, or Permit + divert — with the CIXML obligation
    /// escaped exactly the way Unified CM expects it.
    /// </summary>
    public static string Build(string decision, CallDirective directive)
    {
        var cixml = directive.ToCixml();

        using var buffer = new MemoryStream();
        var settings = new XmlWriterSettings
        {
            OmitXmlDeclaration = false,
            Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            ConformanceLevel = ConformanceLevel.Document
        };

        using (var writer = XmlWriter.Create(buffer, settings))
        {
            writer.WriteStartElement("Response");
            writer.WriteStartElement("Result");
            writer.WriteElementString("Decision", decision);
            writer.WriteStartElement("Status");
            writer.WriteFullEndElement();
            writer.WriteStartElement("Obligations");
            writer.WriteStartElement("Obligation");
            writer.WriteAttributeString("FulfillOn", decision);
            writer.WriteAttributeString("ObligationId", "urn:cisco:xacml:policy-attribute");
            writer.WriteStartElement("AttributeAssignment");
            writer.WriteAttributeString("AttributeId", directive.ObligationAttributeId);
            writer.WriteStartElement("AttributeValue");
            writer.WriteAttributeString("DataType", "http://www.w3.org/2001/XMLSchema#string");
            writer.WriteRaw(cixml);
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    public static string Escape(string value) => value
        .Replace("&", "&amp;", StringComparison.Ordinal)
        .Replace("<", "&lt;", StringComparison.Ordinal)
        .Replace(">", "&gt;", StringComparison.Ordinal)
        .Replace("\"", "&quot;", StringComparison.Ordinal)
        .Replace("'", "&apos;", StringComparison.Ordinal);

    /// <summary>Case-insensitive attribute lookup (CURRI samples differ in casing between versions).</summary>
    private static string? GetAttribute(XElement element, string name) => element
        .Attributes()
        .FirstOrDefault(attribute => string.Equals(attribute.Name.LocalName, name, StringComparison.OrdinalIgnoreCase))
        ?.Value;
}

/// <summary>The CIXML call instruction Unified CM applies to a route request.</summary>
public sealed record CallDirective
{
    /// <summary>continue | divert | reject</summary>
    public string Kind { get; init; } = "continue";

    public string? Destination { get; init; }
    public string? Reason { get; init; }

    /// <summary>Announcement id played before the call is cleared (reject).</summary>
    public string? AnnouncementId { get; init; }

    /// <summary>Announcement id played before the call is routed (continue).</summary>
    public string? GreetingId { get; init; }

    public string? CallingName { get; init; }
    public string? CallingNumber { get; init; }
    public string? CalledNumber { get; init; }

    /// <summary>resetLastHop | resetAllHops (divert only).</summary>
    public string? ResetHistory { get; init; }

    public string ObligationAttributeId => Kind.ToLowerInvariant() switch
    {
        "divert" => "Policy:divert",
        "reject" => "Policy:reject",
        _ => "Policy:simplecontinue"
    };

    /// <summary>
    /// Builds the CIXML. Every inserted value is escaped here, and the finished CIXML is escaped
    /// again at the end: Unified CM receives it as escaped text inside AttributeValue, so both
    /// passes are required. A single pass leaves quotes and '&lt;' in values as raw markup, which
    /// breaks the CIXML the route server parses.
    /// </summary>
    public string ToCixml()
    {
        var builder = new StringBuilder("<cixml ver=\"1.0\">");

        switch (Kind.ToLowerInvariant())
        {
            case "divert":
                builder.Append("<divert>");

                if (!string.IsNullOrWhiteSpace(Destination))
                    builder.Append("<destination>").Append(EscapeValue(Destination.Trim())).Append("</destination>");

                if (!string.IsNullOrWhiteSpace(Reason))
                    builder.Append("<reason>").Append(EscapeValue(Reason.Trim())).Append("</reason>");

                if (!string.IsNullOrWhiteSpace(ResetHistory))
                    builder.Append("<resetCallHistory>").Append(EscapeValue(ResetHistory.Trim())).Append("</resetCallHistory>");

                AppendModify(builder);
                builder.Append("</divert>");
                break;

            case "reject":
                builder.Append("<reject>");

                if (!string.IsNullOrWhiteSpace(AnnouncementId))
                    builder.Append("<announce identification=\"").Append(EscapeValue(AnnouncementId.Trim())).Append("\"/>");

                if (!string.IsNullOrWhiteSpace(Reason))
                    builder.Append("<reason>").Append(EscapeValue(Reason.Trim())).Append("</reason>");

                builder.Append("</reject>");
                break;

            default:
                builder.Append("<continue>");

                if (!string.IsNullOrWhiteSpace(GreetingId))
                    builder.Append("<greeting identification=\"").Append(EscapeValue(GreetingId.Trim())).Append("\"/>");

                AppendModify(builder);
                builder.Append("</continue>");
                break;
        }

        builder.Append("</cixml>");
        return Xacml.Escape(builder.ToString());
    }

    private static string EscapeValue(string value) => Xacml.Escape(value);

    private void AppendModify(StringBuilder builder)
    {
        var hasName = !string.IsNullOrWhiteSpace(CallingName);
        var hasCalling = !string.IsNullOrWhiteSpace(CallingNumber);
        var hasCalled = !string.IsNullOrWhiteSpace(CalledNumber);

        if (!hasName && !hasCalling && !hasCalled) return;

        builder.Append("<modify");

        if (hasName)
            builder.Append(" callingname=\"").Append(EscapeValue(CallingName!.Trim())).Append('"');

        if (hasCalling)
            builder.Append(" callingnumber=\"").Append(EscapeValue(CallingNumber!.Trim())).Append('"');

        if (hasCalled)
            builder.Append(" callednumber=\"").Append(EscapeValue(CalledNumber!.Trim())).Append('"');

        builder.Append("/>");
    }
}
