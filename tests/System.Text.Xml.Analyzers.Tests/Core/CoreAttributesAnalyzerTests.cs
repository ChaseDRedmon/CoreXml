using System.Text.Xml.Analyzers.Core;
using System.Text.Xml.CodeFixes.Core;
using Microsoft.CodeAnalysis;
using Xunit;

namespace System.Text.Xml.Analyzers.Tests.Core;

public sealed class CoreAttributesAnalyzerTests
{
    [Fact]
    public async Task STX1005_DetectsAndFixesLegacySerializationAttributes()
    {
        const string Source = """
            using System.Collections.Generic;
            using System.Text.Xml;

            [System.Xml.Serialization.XmlRoot(ElementName = "order", Namespace = "urn:demo")]
            public sealed class Order
            {
                [System.Xml.Serialization.XmlAttribute(AttributeName = "id")]
                public string Id { get; set; } = "";

                [System.Xml.Serialization.XmlElement(ElementName = "item", Order = 2)]
                public List<string> Items { get; set; } = [];
            }

            public static class Usage
            {
                public static string Run(Order o) => XmlSerializer.Serialize(o);
            }
            """;

        const string FixedAll = """
            using System.Collections.Generic;
            using System.Text.Xml;
            using System.Text.Xml.Serialization;

            [XmlRoot("order", Namespace = "urn:demo")]
            public sealed class Order
            {
                [XmlAttribute("id")]
                public string Id { get; set; } = "";

                [XmlElement("item", IsUnwrapped = true), XmlPropertyOrder(2)]
                public List<string> Items { get; set; } = [];
            }

            public static class Usage
            {
                public static string Run(Order o) => XmlSerializer.Serialize(o);
            }
            """;

        ExpectedDiagnostic[] expected =
        [
            new(DiagnosticIds.LegacySerializationAttributeIgnored, Line: 4, Column: 2, MessageContains: "XmlRootAttribute"),
            new(DiagnosticIds.LegacySerializationAttributeIgnored, Line: 7, Column: 6, MessageContains: "XmlAttributeAttribute"),
            new(DiagnosticIds.LegacySerializationAttributeIgnored, Line: 10, Column: 6, MessageContains: "XmlElementAttribute"),
        ];

        await AnalyzerTestHarness.VerifyFixAllAsync<CoreAttributesAnalyzer, CoreAttributeNamespaceCodeFixProvider>(
            Source, FixedAll, expected);
    }

    [Fact]
    public async Task STX1005_DoesNotFlagUnusedLegacyModel()
    {
        const string Source = """
            using System.Xml.Serialization;

            [XmlRoot("legacy")]
            public sealed class LegacyOnly
            {
                [XmlAttribute("id")]
                public string Id { get; set; } = "";
            }
            """;

        await AnalyzerTestHarness.VerifyAnalyzerAsync<CoreAttributesAnalyzer>(Source, []);
    }

    [Fact]
    public async Task STX1006_DetectsInvalidNCName_DuplicateXmlText_AndInvalidTypeAttributes()
    {
        const string Source = """
            using System.Collections.Generic;
            using System.Text.Xml;
            using System.Text.Xml.Serialization;

            [XmlRoot("123-bad")]
            [XmlIgnore]
            public sealed class BadModel
            {
                [XmlElement("ns:bad")]
                public string A { get; set; } = "";

                [XmlText]
                public string Text1 { get; set; } = "";

                [XmlText]
                public string Text2 { get; set; } = "";
            }

            [XmlUnmappedMemberHandling(XmlUnmappedMemberHandling.Disallow)]
            public sealed class BadCollection : List<string>
            {
            }
            """;

        ExpectedDiagnostic[] expected =
        [
            new(DiagnosticIds.InvalidSerializationAttributeOrName, Line: 5, Column: 2, MessageContains: "123-bad"),
            new(DiagnosticIds.InvalidSerializationAttributeOrName, Line: 6, Column: 2, MessageContains: "XmlIgnore"),
            new(DiagnosticIds.InvalidSerializationAttributeOrName, Line: 9, Column: 6, MessageContains: "ns:bad"),
            new(DiagnosticIds.InvalidSerializationAttributeOrName, Line: 15, Column: 6, MessageContains: "[XmlText]"),
            new(DiagnosticIds.InvalidSerializationAttributeOrName, Line: 19, Column: 2, MessageContains: "XmlUnmappedMemberHandling"),
        ];

        await AnalyzerTestHarness.VerifyAnalyzerAsync<CoreAttributesAnalyzer>(Source, expected);
    }

    [Fact]
    public async Task STX1006_AllowsTypeLevelWhenWriting_EmptyXmlElement_AndChecksXmlArrayElementName()
    {
        const string Source = """
            using System.Collections.Generic;
            using System.Text.Xml.Serialization;

            [XmlIgnore(Condition = XmlIgnoreCondition.WhenWriting)]
            public sealed class ValidAndBadArray
            {
                [XmlElement("")]
                public string DefaultNamed { get; set; } = "";

                [XmlArray(ElementName = "123-bad")]
                public List<string> Items { get; set; } = [];
            }
            """;

        ExpectedDiagnostic[] expected =
        [
            new(DiagnosticIds.InvalidSerializationAttributeOrName, Line: 10, Column: 6, MessageContains: "123-bad"),
        ];

        await AnalyzerTestHarness.VerifyAnalyzerAsync<CoreAttributesAnalyzer>(Source, expected);
    }

    [Fact]
    public async Task STX1005_PreservesXmlArrayIsNullable_AndSynthesizesMissingXmlAttributeName()
    {
        const string Source = """
            using System.Collections.Generic;
            using System.Text.Xml;

            public sealed class Envelope
            {
                [System.Xml.Serialization.XmlAttribute]
                public string Id { get; set; } = "";

                [System.Xml.Serialization.XmlArray("Items", IsNullable = false)]
                public List<string> Items { get; set; } = [];
            }

            public static class Usage
            {
                public static string Run(Envelope e) => XmlSerializer.Serialize(e);
            }
            """;

        const string FixedAll = """
            using System.Collections.Generic;
            using System.Text.Xml;
            using System.Text.Xml.Serialization;

            public sealed class Envelope
            {
                [XmlAttribute("Id")]
                public string Id { get; set; } = "";

                [XmlArray("Items", IsNullable = false)]
                public List<string> Items { get; set; } = [];
            }

            public static class Usage
            {
                public static string Run(Envelope e) => XmlSerializer.Serialize(e);
            }
            """;

        ExpectedDiagnostic[] expected =
        [
            new(DiagnosticIds.LegacySerializationAttributeIgnored, Line: 6, Column: 6),
            new(DiagnosticIds.LegacySerializationAttributeIgnored, Line: 9, Column: 6),
        ];

        await AnalyzerTestHarness.VerifyFixAllAsync<CoreAttributesAnalyzer, CoreAttributeNamespaceCodeFixProvider>(
            Source, FixedAll, expected);
    }

    [Fact]
    public async Task STX1005_RewritesXmlAnyElementWithPositionalOrNamedNameAndNamespace()
    {
        const string Source = """
            using System.Text.Xml;
            using System.Text.Xml.Nodes;

            public sealed class WildcardHolder
            {
                [System.Xml.Serialization.XmlAnyElement("foo", Namespace = "urn:ns")]
                public XmlElementNode? First { get; set; }

                [System.Xml.Serialization.XmlAnyElement(Name = "bar", Namespace = "urn:ns2")]
                public XmlElementNode? Second { get; set; }
            }

            public static class Usage
            {
                public static string Run(WildcardHolder w) => XmlSerializer.Serialize(w);
            }
            """;

        const string FixedAll = """
            using System.Text.Xml;
            using System.Text.Xml.Nodes;
            using System.Text.Xml.Serialization;

            public sealed class WildcardHolder
            {
                [XmlAnyElement("foo", "urn:ns")]
                public XmlElementNode? First { get; set; }

                [XmlAnyElement("bar", "urn:ns2")]
                public XmlElementNode? Second { get; set; }
            }

            public static class Usage
            {
                public static string Run(WildcardHolder w) => XmlSerializer.Serialize(w);
            }
            """;

        ExpectedDiagnostic[] expected =
        [
            new(DiagnosticIds.LegacySerializationAttributeIgnored, Line: 6, Column: 6),
            new(DiagnosticIds.LegacySerializationAttributeIgnored, Line: 9, Column: 6),
        ];

        await AnalyzerTestHarness.VerifyFixAllAsync<CoreAttributesAnalyzer, CoreAttributeNamespaceCodeFixProvider>(
            Source, FixedAll, expected);
    }
}
