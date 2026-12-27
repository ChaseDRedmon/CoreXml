using CoreXml;
using CoreXml.Serialization;
using System.Xml;
using System.Xml.Schema;
using IXmlSerializable = System.Xml.Serialization.IXmlSerializable;
using Serializer = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

[XmlRoot("Legacy")]
public sealed class P18LegacyPayload : IXmlSerializable
{
    public string? Code { get; set; }
    public string? Body { get; set; }
    public bool WasEmpty { get; set; }

    public XmlSchema? GetSchema() => null;

    public void ReadXml(XmlReader reader)
    {
        Code = reader.GetAttribute("code");
        if (reader.IsEmptyElement)
        {
            WasEmpty = true;
            reader.Read();
            return;
        }
        reader.ReadStartElement();
        while (reader.NodeType != XmlNodeType.EndElement)
        {
            if (reader.NodeType == XmlNodeType.Element && string.Equals(reader.LocalName, "Body", StringComparison.Ordinal))
                Body = reader.ReadElementContentAsString();
            else
                reader.Read();
        }
        reader.ReadEndElement();
    }

    public void WriteXml(XmlWriter writer)
    {
        if (Code is not null)
            writer.WriteAttributeString("code", Code);
        if (Body is not null)
            writer.WriteElementString("Body", Body);
    }
}

[XmlRoot("Envelope")]
public sealed class P18LegacyEnvelope
{
    [XmlAttribute("id")]
    public string? Id { get; set; }

    public P18LegacyPayload? Payload { get; set; }

    public string? After { get; set; }
}

[XmlSerializable(typeof(P18LegacyEnvelope))]
public sealed partial class P18LegacyContext : XmlSerializerContext;

public sealed class P18XmlSerializableBridgeTests
{
    public sealed class OverReadingLegacy : IXmlSerializable
    {
        public int ExtraNodesSeen { get; private set; }
        public XmlSchema? GetSchema() => null;
        public void ReadXml(XmlReader reader)
        {
            while (reader.Read())
                ExtraNodesSeen++;
        }
        public void WriteXml(XmlWriter writer) { }
    }

    public sealed class UnderReadingLegacy : IXmlSerializable
    {
        public XmlSchema? GetSchema() => null;
        public void ReadXml(XmlReader reader)
        {
            // Buggy: does not consume element at all
            _ = reader.GetAttribute("x");
        }
        public void WriteXml(XmlWriter writer) { }
    }

    public sealed class ClosingReaderLegacy : IXmlSerializable
    {
        public XmlSchema? GetSchema() => null;
        public void ReadXml(XmlReader reader)
        {
            reader.ReadStartElement();
            reader.ReadEndElement();
            reader.Close();
        }
        public void WriteXml(XmlWriter writer) { }
    }

    public sealed class AtomizedSearchLegacy : IXmlSerializable
    {
        public string? Found { get; private set; }
        public XmlSchema? GetSchema() => null;
        public void ReadXml(XmlReader reader)
        {
            if (reader.ReadToDescendant("Body", ""))
                Found = reader.ReadElementContentAsString();
            while (reader.Read()) { }
        }
        public void WriteXml(XmlWriter writer) { }
    }

    public sealed class OverClosingWriterLegacy : IXmlSerializable
    {
        public XmlSchema? GetSchema() => null;
        public void ReadXml(XmlReader reader) => reader.Read();
        public void WriteXml(XmlWriter writer) => writer.WriteEndElement();
    }

    public sealed class UnbalancedWriterLegacy : IXmlSerializable
    {
        public XmlSchema? GetSchema() => null;
        public void ReadXml(XmlReader reader) => reader.Read();
        public void WriteXml(XmlWriter writer) => writer.WriteStartElement("Unclosed");
    }

    public sealed class ForbiddenDocTypeWriterLegacy : IXmlSerializable
    {
        public XmlSchema? GetSchema() => null;
        public void ReadXml(XmlReader reader) => reader.Read();
        public void WriteXml(XmlWriter writer) => writer.WriteDocType("evil", null, null, null);
    }

    public sealed class DeepWriterLegacy(int depth) : IXmlSerializable
    {
        public DeepWriterLegacy() : this(10) { }
        public XmlSchema? GetSchema() => null;
        public void ReadXml(XmlReader reader) => reader.Read();
        public void WriteXml(XmlWriter writer)
        {
            for (int i = 0; i < depth; i++) writer.WriteStartElement("d");
            for (int i = 0; i < depth; i++) writer.WriteEndElement();
        }
    }

    public sealed class ThrowingLegacy : IXmlSerializable
    {
        public XmlSchema? GetSchema() => null;
        public void ReadXml(XmlReader reader) => throw new InvalidDataException("boom-read");
        public void WriteXml(XmlWriter writer) => throw new InvalidDataException("boom-write");
    }

    [XmlRoot("Envelope")]
    public sealed class Envelope<T>
    {
        public T? Inner { get; set; }
        public string? After { get; set; }
    }

    [Test]
    public void OptIn_Factory_And_AotSafe_Factory_RoundTrip_Root_Nested_Empty_And_Nil()
    {
        // Reflection factory
        var reflOpts = new XmlSerializerOptions();
        reflOpts.Converters.Add(new XmlSerializableConverterFactory());

        var payload = new P18LegacyPayload { Code = "A1", Body = "hello <world>" };
        string rootXml = Serializer.Serialize(payload, reflOpts);
        rootXml.ShouldBe("<P18LegacyPayload code=\"A1\"><Body>hello &lt;world&gt;</Body></P18LegacyPayload>");
        P18LegacyPayload? rootBack = Serializer.Deserialize<P18LegacyPayload>(rootXml, reflOpts);
        ((rootBack!.Code, rootBack.Body, rootBack.WasEmpty)).ShouldBe(("A1", "hello <world>", false));

        // Empty self-closing element
        P18LegacyPayload? emptyBack = Serializer.Deserialize<P18LegacyPayload>("<P18LegacyPayload code=\"E\" />", reflOpts);
        ((emptyBack!.Code, emptyBack.Body, emptyBack.WasEmpty)).ShouldBe(("E", null, true));

        // AOT-safe factory bound to source-generated context
        var aotOpts = new XmlSerializerOptions();
        aotOpts.Converters.Add(XmlSerializableConverterFactory.CreateAotSafe().Register<P18LegacyPayload>());
        var ctx = new P18LegacyContext(aotOpts);

        var env = new P18LegacyEnvelope { Id = "env-1", Payload = payload, After = "preserved" };
        string envXml = Serializer.Serialize(env, ctx);
        P18LegacyEnvelope? envBack = Serializer.Deserialize<P18LegacyEnvelope>(envXml, ctx);
        envBack.ShouldNotBeNull();
        envBack!.Id.ShouldBe("env-1");
        envBack.Payload!.Code.ShouldBe("A1");
        envBack.Payload.Body.ShouldBe("hello <world>");
        envBack.After.ShouldBe("preserved");

        // xsi:nil="true" on nested IXmlSerializable property
        P18LegacyEnvelope? nilEnv = Serializer.Deserialize<P18LegacyEnvelope>(
            "<Envelope id=\"env-2\"><Payload xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xsi:nil=\"true\" /><After>ok</After></Envelope>",
            ctx);
        nilEnv!.Payload.ShouldBeNull();
        nilEnv.After.ShouldBe("ok");
    }

    [Test]
    public void Subtree_Isolation_Prevents_OverRead_UnderRead_And_OuterReaderClose()
    {
        var opts = new XmlSerializerOptions();
        opts.Converters.Add(new XmlSerializableConverterFactory());

        // 1. Over-reading ReadXml cannot escape into sibling <After>
        Envelope<OverReadingLegacy>? over = Serializer.Deserialize<Envelope<OverReadingLegacy>>(
            "<Envelope><Inner><Child>1</Child></Inner><After>secret-sibling</After></Envelope>",
            opts);
        over.ShouldNotBeNull();
        over!.After.ShouldBe("secret-sibling");

        // 2. Under-reading ReadXml fails deterministically
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            Serializer.Deserialize<Envelope<UnderReadingLegacy>>(
                "<Envelope><Inner x=\"1\"><Child>1</Child></Inner><After>ok</After></Envelope>",
                opts));

        // 3. Closing reader inside ReadXml does not close outer CoreXmlReader
        Envelope<ClosingReaderLegacy>? closed = Serializer.Deserialize<Envelope<ClosingReaderLegacy>>(
            "<Envelope><Inner></Inner><After>still-alive</After></Envelope>",
            opts);
        closed!.After.ShouldBe("still-alive");

        // 4. NameTable atomization works with BCL XmlReader.ReadToDescendant
        Envelope<AtomizedSearchLegacy>? atomized = Serializer.Deserialize<Envelope<AtomizedSearchLegacy>>(
            "<Envelope><Inner><Skip/><Body>atomized-ok</Body></Inner><After>tail</After></Envelope>",
            opts);
        atomized!.Inner!.Found.ShouldBe("atomized-ok");
        atomized.After.ShouldBe("tail");
    }

    [Test]
    public void Writer_Isolation_Quotas_DtdProhibition_And_ErrorPropagation()
    {
        var opts = new XmlSerializerOptions { MaxDepth = 4, MaxCharactersInDocument = 128 };
        opts.Converters.Add(new XmlSerializableConverterFactory());

        // 1. Writer over-close, unbalanced open element, forbidden DOCTYPE
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => Serializer.Serialize(new OverClosingWriterLegacy(), opts));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Serialize(new UnbalancedWriterLegacy(), opts));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => Serializer.Serialize(new ForbiddenDocTypeWriterLegacy(), opts));

        // 2. MaxDepth enforced on write & read
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Serialize(new DeepWriterLegacy(6), opts));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<P18LegacyPayload>(
            "<P18LegacyPayload><a><b><c><d><e /></d></c></b></a></P18LegacyPayload>", opts));

        // 3. MaxCharactersInDocument enforced on read
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<P18LegacyPayload>(
            "<P18LegacyPayload><Body>" + new string('x', 200) + "</Body></P18LegacyPayload>", opts));

        // 4. DTD prohibited even if caller attempts AllowDtd = true
        var dtdOpts = new XmlSerializerOptions { AllowDtd = true };
        dtdOpts.Converters.Add(XmlSerializableConverterFactory.CreateConverter<P18LegacyPayload>());
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => Serializer.Deserialize<P18LegacyPayload>("<P18LegacyPayload />", dtdOpts));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<P18LegacyPayload>("<!DOCTYPE P18LegacyPayload><P18LegacyPayload />", opts));

        // 5. User exceptions propagate cleanly
        ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => Serializer.Deserialize<ThrowingLegacy>("<ThrowingLegacy />", opts));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => Serializer.Serialize(new ThrowingLegacy(), opts));
    }
}
