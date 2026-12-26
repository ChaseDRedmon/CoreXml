// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Net;
using System.Net.Http;
using System.ServiceModel;
using System.Text;
using System.Threading.Tasks;
using System.Xml;
using global::CoreWCF.Configuration;
using global::CoreWCF.Description;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CoreXml.CoreWCF.Tests
{
    public class AttributedOrder
    {
        [global::CoreXml.Serialization.XmlAttribute("id")]
        [global::System.Xml.Serialization.XmlAttribute("id")]
        public string Id { get; set; }

        [global::CoreXml.Serialization.XmlAttribute("tag", Namespace = "http://other.org/")]
        [global::System.Xml.Serialization.XmlAttribute("tag", Namespace = "http://other.org/")]
        public string Tag { get; set; }

        public int Total { get; set; }
    }

    public class AttributedNote
    {
        [global::CoreXml.Serialization.XmlAttribute("id")]
        [global::System.Xml.Serialization.XmlAttribute("id")]
        public string Id { get; set; }

        [global::CoreXml.Serialization.XmlText]
        [global::System.Xml.Serialization.XmlText]
        public string Body { get; set; }
    }

    public class NestedAttributedEnvelope
    {
        [global::CoreXml.Serialization.XmlAttribute("envId")]
        [global::System.Xml.Serialization.XmlAttribute("envId")]
        public string EnvId { get; set; }

        [global::CoreXml.Serialization.XmlElement("Order")]
        [global::System.Xml.Serialization.XmlElement("Order")]
        public AttributedOrder Order { get; set; }

        [global::CoreXml.Serialization.XmlElement("Note")]
        [global::System.Xml.Serialization.XmlElement("Note")]
        public AttributedNote Note { get; set; }

        [global::CoreXml.Serialization.XmlElement("Explicit", Namespace = "http://explicit.org/")]
        [global::System.Xml.Serialization.XmlElement("Explicit", Namespace = "http://explicit.org/")]
        public string Explicit { get; set; }
    }

    public class CtorAttributedOrder
    {
        public CtorAttributedOrder(string id, int total)
        {
            Id = id;
            Total = total;
        }

        [global::CoreXml.Serialization.XmlAttribute("id")]
        public string Id { get; }

        public int Total { get; }
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
    public struct PointStruct
    {
        public int X { get; set; }
        public int Y { get; set; }
    }

    [Flags]
    public enum WireFlags
    {
        None = 0,
        Read = 1,
        Write = 2,
        Execute = 4,
        ReadWrite = Read | Write
    }

    [Flags]
    public enum WireFlagsNoZero
    {
        Alpha = 1,
        Beta = 2
    }

    public class ComplexHeaderPayload
    {
        [global::CoreXml.Serialization.XmlAttribute("version")]
        [global::System.Xml.Serialization.XmlAttribute("version")]
        public int Version { get; set; }

        public string Token { get; set; }
    }

    namespace S5Server
    {
        [global::CoreWCF.MessageContract]
        public class ComplexHeaderRequest
        {
            [global::CoreWCF.MessageBodyMember] public string Body { get; set; }
            [global::CoreWCF.MessageHeader(Name = "Auth", Namespace = "http://EchoNamespace.org/Echo")] public ComplexHeaderPayload Auth { get; set; }
        }

        [global::CoreWCF.MessageContract]
        public class ComplexHeaderResponse
        {
            [global::CoreWCF.MessageBodyMember] public string Result { get; set; }
            [global::CoreWCF.MessageHeader(Name = "AuthOut", Namespace = "http://EchoNamespace.org/Echo")] public ComplexHeaderPayload AuthOut { get; set; }
        }

        [global::CoreWCF.ServiceContract(Namespace = "http://tempuri.org/")]
        [global::CoreWCF.XmlSerializerFormat]
        public interface IS5Service
        {
            [UseCoreXml]
            [global::CoreWCF.OperationContract] AttributedOrder EchoOrder(AttributedOrder order);

            [UseCoreXml]
            [global::CoreWCF.OperationContract] string EchoString(string s);

            [UseCoreXml]
            [global::CoreWCF.OperationContract] ComplexHeaderResponse EchoComplexHeader(ComplexHeaderRequest req);

            [UseCoreXml]
            [global::CoreWCF.OperationContract(IsOneWay = true)] void NotifyOneWay(string msg);
        }

        public class StxS5Service : IS5Service
        {
            public static string LastOneWayMessage;
            public static readonly TaskCompletionSource<string> OneWayReceived = new(TaskCreationOptions.RunContinuationsAsynchronously);

            public AttributedOrder EchoOrder(AttributedOrder order) => order;
            public string EchoString(string s) => s;
            public ComplexHeaderResponse EchoComplexHeader(ComplexHeaderRequest req) =>
                new ComplexHeaderResponse { Result = req.Body, AuthOut = req.Auth };

            public void NotifyOneWay(string msg)
            {
                LastOneWayMessage = msg;
                OneWayReceived.TrySetResult(msg);
            }
        }
    }

    namespace S5Client
    {
        [System.ServiceModel.MessageContract]
        public class ComplexHeaderRequest
        {
            [System.ServiceModel.MessageBodyMember] public string Body { get; set; }
            [System.ServiceModel.MessageHeader(Name = "Auth", Namespace = "http://EchoNamespace.org/Echo")] public ComplexHeaderPayload Auth { get; set; }
        }

        [System.ServiceModel.MessageContract]
        public class ComplexHeaderResponse
        {
            [System.ServiceModel.MessageBodyMember] public string Result { get; set; }
            [System.ServiceModel.MessageHeader(Name = "AuthOut", Namespace = "http://EchoNamespace.org/Echo")] public ComplexHeaderPayload AuthOut { get; set; }
        }

        [System.ServiceModel.ServiceContract(Namespace = "http://tempuri.org/")]
        [System.ServiceModel.XmlSerializerFormat]
        public interface IS5Service
        {
            [System.ServiceModel.OperationContract] AttributedOrder EchoOrder(AttributedOrder order);
            [System.ServiceModel.OperationContract] string EchoString(string s);
            [System.ServiceModel.OperationContract] ComplexHeaderResponse EchoComplexHeader(ComplexHeaderRequest req);
            [System.ServiceModel.OperationContract(IsOneWay = true)] void NotifyOneWay(string msg);
        }
    }

    internal sealed class S5Startup
    {
        public void ConfigureServices(IServiceCollection services) => services.AddServiceModelServices();

        public void Configure(IApplicationBuilder app)
        {
            app.UseServiceModel(builder =>
            {
                builder.AddService<S5Server.StxS5Service>();
                builder.AddServiceEndpoint<S5Server.StxS5Service, S5Server.IS5Service>(
                    new global::CoreWCF.BasicHttpBinding(), "/S5Service/s5.svc");
                builder.AddService<Server.StxHeaderService>();
                builder.AddServiceEndpoint<Server.StxHeaderService, Server.IHeaderService>(
                    new global::CoreWCF.BasicHttpBinding(), "/HeaderService/header.svc");
            });
        }
    }

    [Collection(ConfiguredOperationsCollection.Name)]
    public class RegressionTestsS5
    {
        private const string Ns = "http://tempuri.org/";
        private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";

        // ---- #435: Namespace propagation only to XmlMemberKind.Element ----

        [Fact]
        public void CreatePartOptions_PropagatesNamespaceOnlyToElementMembers()
        {
            var part = new CoreXmlWcfSerializer.PartInfo("order", typeof(AttributedOrder), 0, Ns, Ns);
            var serializer = new CoreXmlWcfSerializer(null, Ns, false, new[] { part }, Array.Empty<CoreXmlWcfSerializer.PartInfo>(), false);

            var input = new AttributedOrder { Id = "A1", Tag = "vip", Total = 42 };
            string xml = SerializeBodyText(serializer, null, new object[] { input });

            var doc = new XmlDocument();
            doc.LoadXml(xml);
            XmlElement orderEl = (XmlElement)doc.DocumentElement!.FirstChild!;
            Assert.Equal("A1", orderEl.GetAttribute("id", ""));
            Assert.Equal("vip", orderEl.GetAttribute("tag", "http://other.org/"));
            Assert.Equal(string.Empty, orderEl.GetAttribute("id", Ns));

            using var reader = CreateTextReaderAtRoot("<order xmlns=\"http://tempuri.org/\" id=\"A1\" xmlns:o=\"http://other.org/\" o:tag=\"vip\"><Total>42</Total></order>");
            object[] parameters = new object[1];
            serializer.DeserializeBody(reader, parameters);
            var roundTripped = (AttributedOrder)parameters[0];
            Assert.Equal("A1", roundTripped.Id);
            Assert.Equal("vip", roundTripped.Tag);
            Assert.Equal(42, roundTripped.Total);
        }

        [Fact]
        public void CreatePartOptions_PreservesUnqualifiedAttributeAndXmlText()
        {
            var part = new CoreXmlWcfSerializer.PartInfo("note", typeof(AttributedNote), 0, Ns, Ns);
            var serializer = new CoreXmlWcfSerializer(null, Ns, false, new[] { part }, Array.Empty<CoreXmlWcfSerializer.PartInfo>(), false);

            var note = new AttributedNote { Id = "7", Body = "hello" };
            string xml = SerializeBodyText(serializer, null, new object[] { note });

            var doc = new XmlDocument();
            doc.LoadXml(xml);
            XmlElement noteEl = (XmlElement)doc.DocumentElement!.FirstChild!;
            Assert.Equal("7", noteEl.GetAttribute("id", ""));
            Assert.Equal("hello", noteEl.InnerText);

            using var reader = CreateTextReaderAtRoot("<note xmlns=\"http://tempuri.org/\" id=\"7\">hello</note>");
            object[] parameters = new object[1];
            serializer.DeserializeBody(reader, parameters);
            var roundTripped = (AttributedNote)parameters[0];
            Assert.Equal("7", roundTripped.Id);
            Assert.Equal("hello", roundTripped.Body);
        }

        // ---- #436: Whitespace-only strings preserved across body parts & headers ----

        [Theory]
        [InlineData("   ")]
        [InlineData("\t")]
        [InlineData("\n")]
        [InlineData("  \t\n  ")]
        public void WhitespaceOnlyStrings_RoundTripThroughScalarBodyAndHeaders(string value)
        {
            var bodyPart = new CoreXmlWcfSerializer.PartInfo("s", typeof(string), 0, Ns, Ns);
            var bodySerializer = new CoreXmlWcfSerializer("Echo", Ns, false, new[] { bodyPart }, Array.Empty<CoreXmlWcfSerializer.PartInfo>(), false);
            string bodyXml = SerializeBodyText(bodySerializer, null, new object[] { value });

            using (var reader = CreateTextReaderAtElement(bodyXml, "Echo", Ns))
            {
                object[] parameters = new object[1];
                bodySerializer.DeserializeBody(reader, parameters);
                Assert.Equal(value, parameters[0]);
            }

            var headerPart = new CoreXmlWcfSerializer.PartInfo("Hdr", typeof(string), 0, Ns, Ns);
            var headerSerializer = new CoreXmlWcfSerializer("Echo", Ns, false, Array.Empty<CoreXmlWcfSerializer.PartInfo>(), new[] { headerPart }, false);
            var ms = new MemoryStream();
            using (var writer = XmlDictionaryWriter.CreateTextWriter(ms))
            {
                writer.WriteStartElement("Headers", Ns);
                headerSerializer.SerializeHeaders(writer, new object[] { value });
                writer.WriteEndElement();
                writer.Flush();
            }
            using var headerReader = CreateTextReaderAtRoot(Encoding.UTF8.GetString(ms.ToArray()));
            object[] headersBack = headerSerializer.DeserializeHeaders(headerReader);
            Assert.Equal(value, headersBack[0]);
        }

        [Fact]
        public void WhitespaceOnlyString_RoundTripsInsideComplexPart()
        {
            var part = new CoreXmlWcfSerializer.PartInfo("c", typeof(SimpleComplex), 0, Ns, Ns);
            var serializer = new CoreXmlWcfSerializer("Op", Ns, false, new[] { part }, Array.Empty<CoreXmlWcfSerializer.PartInfo>(), false);

            var input = new SimpleComplex { A = 5, B = "   " };
            string xml = SerializeBodyText(serializer, null, new object[] { input });
            using var reader = CreateTextReaderAtElement(xml, "Op", Ns);
            object[] parameters = new object[1];
            serializer.DeserializeBody(reader, parameters);
            var back = (SimpleComplex)parameters[0];
            Assert.Equal(5, back.A);
            Assert.Equal("   ", back.B);
        }

        // ---- #437: Skipping xmlns attributes in WriteElement & XmlElementHeader ----

        [Fact]
        public void WriteElement_SkipsXmlnsAttributesOnPrefixedElementWithDefaultReset()
        {
            const string xml = """<p:Order xmlns:p="http://tempuri.org/" xmlns="" id="42"><p:Id>1</p:Id><p:Empty xmlns="" a="2"/></p:Order>""";
            using var reader = CreateTextReaderAtRoot(xml);
            string copied = LegacyElementCopy.ReadElementToString(reader);
            Assert.Equal(XmlNodeType.None, reader.NodeType);

            var doc = new XmlDocument();
            doc.LoadXml(copied);
            Assert.Equal("Order", doc.DocumentElement!.LocalName);
            Assert.Equal(Ns, doc.DocumentElement.NamespaceURI);
            Assert.Equal("42", doc.DocumentElement.GetAttribute("id"));
            Assert.Equal("1", doc.DocumentElement.ChildNodes[0]!.InnerText);
            Assert.Equal("2", ((XmlElement)doc.DocumentElement.ChildNodes[1]!).GetAttribute("a"));
        }

        [Fact]
        public void DeserializeBody_AcceptsPrefixedElementWithDefaultNamespaceReset()
        {
            const string xml = """<p:Op xmlns:p="http://tempuri.org/" xmlns=""><p:c xmlns=""><p:A>9</p:A><p:B>ok</p:B></p:c></p:Op>""";
            var part = new CoreXmlWcfSerializer.PartInfo("c", typeof(SimpleComplex), 0, Ns, Ns);
            var serializer = new CoreXmlWcfSerializer("Op", Ns, false, new[] { part }, Array.Empty<CoreXmlWcfSerializer.PartInfo>(), false);

            using var reader = CreateTextReaderAtRoot(xml);
            object[] parameters = new object[1];
            serializer.DeserializeBody(reader, parameters);
            var c = (SimpleComplex)parameters[0];
            Assert.Equal(9, c.A);
            Assert.Equal("ok", c.B);
            Assert.Equal(XmlNodeType.None, reader.NodeType);
        }

        [Fact]
        public void XmlElementHeader_SkipsXmlnsAndPreservesCommentsAndPIs_TextAndBinary()
        {
            var doc = new XmlDocument { PreserveWhitespace = true };
            doc.LoadXml("""<p:DevKey xmlns:p="http://tempuri.org/" xmlns="" tag="v"><!--note--><p:Sub>hello</p:Sub></p:DevKey>""");
            var header = new XmlElementHeader(doc.DocumentElement!, false, null, false);

            // Text XmlDictionaryWriter
            byte[] textBytes;
            using (var ms = new MemoryStream())
            using (var writer = XmlDictionaryWriter.CreateTextWriter(ms))
            {
                header.WriteHeader(writer, global::CoreWCF.Channels.MessageVersion.Soap11);
                writer.Flush();
                textBytes = ms.ToArray();
            }
            string textXml = Encoding.UTF8.GetString(textBytes);
            Assert.Contains("<!--note-->", textXml);
            Assert.DoesNotContain("&lt;!--", textXml);

            // Binary XmlDictionaryWriter
            byte[] binBytes;
            using (var ms = new MemoryStream())
            using (var writer = XmlDictionaryWriter.CreateBinaryWriter(ms))
            {
                header.WriteHeader(writer, global::CoreWCF.Channels.MessageVersion.Soap11);
                writer.Flush();
                binBytes = ms.ToArray();
            }
            using var binReader = XmlDictionaryReader.CreateBinaryReader(binBytes, XmlDictionaryReaderQuotas.Max);
            binReader.MoveToContent();
            Assert.Equal("DevKey", binReader.LocalName);
            Assert.Equal(Ns, binReader.NamespaceURI);
            Assert.Equal("v", binReader.GetAttribute("tag"));
            binReader.ReadStartElement();
            Assert.Equal(XmlNodeType.Comment, binReader.NodeType);
            Assert.Equal("note", binReader.Value);
            binReader.Read();
            Assert.Equal("Sub", binReader.LocalName);
            Assert.Equal("hello", binReader.ReadElementContentAsString());

            // Processing instruction is structurally written via node.WriteTo(writer) rather than escaped as text.
            var piDoc = new XmlDocument { PreserveWhitespace = true };
            piDoc.LoadXml("""<DevKey xmlns="http://tempuri.org/"><?app arg?></DevKey>""");
            var piHeader = new XmlElementHeader(piDoc.DocumentElement!, false, null, false);
            using var sw = new StringWriter();
            using (var xw = XmlWriter.Create(sw, new XmlWriterSettings { OmitXmlDeclaration = true }))
            using (var dw = XmlDictionaryWriter.CreateDictionaryWriter(xw))
            {
                piHeader.WriteHeader(dw, global::CoreWCF.Channels.MessageVersion.Soap11);
                dw.Flush();
            }
            string piXml = sw.ToString();
            Assert.Contains("<?app arg?>", piXml);
            Assert.DoesNotContain("&lt;?app", piXml);
        }

        // ---- #438: Wrapper EndElement, Omitted Parts, All STX Scalars, [Flags] Enums, Collections ----

        [Fact]
        public void DeserializeBody_ConsumesWrapperEndElement()
        {
            var part = new CoreXmlWcfSerializer.PartInfo("n", typeof(int), 0, Ns, Ns);
            var serializer = new CoreXmlWcfSerializer("GetInt", Ns, false, new[] { part }, Array.Empty<CoreXmlWcfSerializer.PartInfo>(), false);

            const string xml = """<Envelope><GetInt xmlns="http://tempuri.org/"><n>42</n></GetInt><Next/></Envelope>""";
            using var reader = CreateTextReaderAtElement(xml, "GetInt", Ns);
            object[] parameters = new object[1];
            serializer.DeserializeBody(reader, parameters);
            Assert.Equal(42, parameters[0]);
            Assert.Equal(XmlNodeType.Element, reader.NodeType);
            Assert.Equal("Next", reader.LocalName);
        }

        [Fact]
        public void DeserializeBody_HandlesOmittedOptionalAndValueTypeParts()
        {
            var parts = new[]
            {
                new CoreXmlWcfSerializer.PartInfo("a", typeof(string), 0, Ns, Ns),
                new CoreXmlWcfSerializer.PartInfo("b", typeof(int), 1, Ns, Ns),
                new CoreXmlWcfSerializer.PartInfo("c", typeof(bool), 2, Ns, Ns)
            };
            var serializer = new CoreXmlWcfSerializer("Send", Ns, false, parts, Array.Empty<CoreXmlWcfSerializer.PartInfo>(), false);

            // First optional part omitted; reader is already on <b>.
            using (var reader = CreateTextReaderAtRoot("""<Send xmlns="http://tempuri.org/"><b>5</b></Send>"""))
            {
                object[] parameters = new object[3];
                serializer.DeserializeBody(reader, parameters);
                Assert.Null(parameters[0]);
                Assert.Equal(5, parameters[1]);
                Assert.False((bool)parameters[2]);
                Assert.Equal(XmlNodeType.None, reader.NodeType);
            }

            // Empty wrapper initializes omitted value-type parts to default(T).
            using (var reader = CreateTextReaderAtRoot("""<Send xmlns="http://tempuri.org/"/>"""))
            {
                object[] parameters = new object[3];
                serializer.DeserializeBody(reader, parameters);
                Assert.Null(parameters[0]);
                Assert.Equal(0, parameters[1]);
                Assert.False((bool)parameters[2]);
                Assert.Equal(XmlNodeType.None, reader.NodeType);
            }
        }

        [Fact]
        public void AllStxScalarTypes_RoundTripThroughAdapter()
        {
            AssertScalarRoundTrip(typeof(byte[]), new byte[] { 1, 2, 3, 255 });
            AssertScalarRoundTrip(typeof(DateTimeOffset), new DateTimeOffset(2026, 12, 8, 10, 30, 0, TimeSpan.FromHours(2)));
            AssertScalarRoundTrip(typeof(DateTimeOffset), new DateTimeOffset(2026, 12, 8, 10, 30, 0, TimeSpan.Zero));
            AssertScalarRoundTrip(typeof(Uri), new Uri("https://example.org/path?q=1"));
            AssertScalarRoundTrip(typeof(Uri), new Uri("relative/path", UriKind.Relative));
            AssertScalarRoundTrip(typeof(DateOnly), new DateOnly(2026, 12, 8));
            AssertScalarRoundTrip(typeof(TimeOnly), new TimeOnly(14, 5, 9, 123));
            AssertScalarRoundTrip(typeof(Half), (Half)1.5f);
            AssertScalarRoundTrip(typeof(Int128), Int128.Parse("-170141183460469231731687303715884105728", System.Globalization.CultureInfo.InvariantCulture));
            AssertScalarRoundTrip(typeof(UInt128), UInt128.Parse("340282366920938463463374607431768211455", System.Globalization.CultureInfo.InvariantCulture));
            AssertScalarRoundTrip(typeof(Version), new Version(1, 2, 3, 4));
            AssertScalarRoundTrip(typeof(Memory<byte>), new Memory<byte>(new byte[] { 10, 20, 30 }),
                (a, b) => Assert.True(((Memory<byte>)a).Span.SequenceEqual(((Memory<byte>)b).Span)));
            AssertScalarRoundTrip(typeof(ReadOnlyMemory<byte>), new ReadOnlyMemory<byte>(new byte[] { 40, 50, 60 }),
                (a, b) => Assert.True(((ReadOnlyMemory<byte>)a).Span.SequenceEqual(((ReadOnlyMemory<byte>)b).Span)));
        }

        [Fact]
        public void FlagsEnum_RoundTripsSpaceSeparatedCombinationsAndRejectsInvalidTokens()
        {
            var part = new CoreXmlWcfSerializer.PartInfo("f", typeof(WireFlags), 0, Ns, Ns);
            var serializer = new CoreXmlWcfSerializer("Op", Ns, false, new[] { part }, Array.Empty<CoreXmlWcfSerializer.PartInfo>(), false);

            string xml = SerializeBodyText(serializer, null, new object[] { WireFlags.Read | WireFlags.Execute });
            Assert.Contains(">Read Execute<", xml);

            using (var reader = CreateTextReaderAtElement(xml, "Op", Ns))
            {
                object[] parameters = new object[1];
                serializer.DeserializeBody(reader, parameters);
                Assert.Equal(WireFlags.Read | WireFlags.Execute, parameters[0]);
            }

            // Defined composite emits its declared name and parses space-separated combinations.
            string rwXml = SerializeBodyText(serializer, null, new object[] { WireFlags.ReadWrite });
            Assert.Contains(">ReadWrite<", rwXml);

            // Zero value on [Flags] enum without a zero member writes empty and reads back as 0.
            var noZeroPart = new CoreXmlWcfSerializer.PartInfo("f", typeof(WireFlagsNoZero), 0, Ns, Ns);
            var noZeroSerializer = new CoreXmlWcfSerializer("Op", Ns, false, new[] { noZeroPart }, Array.Empty<CoreXmlWcfSerializer.PartInfo>(), false);
            string zeroXml = SerializeBodyText(noZeroSerializer, null, new object[] { (WireFlagsNoZero)0 });
            using (var reader = CreateTextReaderAtElement(zeroXml, "Op", Ns))
            {
                object[] parameters = new object[1];
                noZeroSerializer.DeserializeBody(reader, parameters);
                Assert.Equal((WireFlagsNoZero)0, parameters[0]);
            }

            // Invalid tokens and nil into non-nullable flags enum throw InvalidOperationException.
            foreach (string bad in new[] { "1", "Read, Write", "read", "Read Unknown" })
            {
                using var reader = CreateTextReaderAtRoot($"""<Op xmlns="http://tempuri.org/"><f>{bad}</f></Op>""");
                Assert.Throws<InvalidOperationException>(() => serializer.DeserializeBody(reader, new object[1]));
            }
            using (var reader = CreateTextReaderAtRoot($"""<Op xmlns="http://tempuri.org/"><f xmlns:xsi="{Xsi}" xsi:nil="true"/></Op>"""))
            {
                Assert.Throws<InvalidOperationException>(() => serializer.DeserializeBody(reader, new object[1]));
            }
        }

        [Fact]
        public void CollectionParts_RoundTripArraysListsAndComplexItems()
        {
            // Primitive array
            var arrPart = new CoreXmlWcfSerializer.PartInfo("items", typeof(int[]), 0, Ns, Ns);
            var arrSerializer = new CoreXmlWcfSerializer("Op", Ns, false, new[] { arrPart }, Array.Empty<CoreXmlWcfSerializer.PartInfo>(), false);
            string arrXml = SerializeBodyText(arrSerializer, null, new object[] { new[] { 10, 20, 30 } });
            Assert.Contains("<items>", arrXml);
            Assert.Contains("<Item", arrXml);
            using (var reader = CreateTextReaderAtElement(arrXml, "Op", Ns))
            {
                object[] parameters = new object[1];
                arrSerializer.DeserializeBody(reader, parameters);
                Assert.Equal(new[] { 10, 20, 30 }, (int[])parameters[0]);
            }

            // List<string> with null, "", and whitespace-only string
            var listPart = new CoreXmlWcfSerializer.PartInfo("names", typeof(List<string>), 0, Ns, Ns);
            var listSerializer = new CoreXmlWcfSerializer("Op", Ns, false, new[] { listPart }, Array.Empty<CoreXmlWcfSerializer.PartInfo>(), false);
            var names = new List<string> { "alpha", null, "", "   " };
            string listXml = SerializeBodyText(listSerializer, null, new object[] { names });
            using (var reader = CreateTextReaderAtElement(listXml, "Op", Ns))
            {
                object[] parameters = new object[1];
                listSerializer.DeserializeBody(reader, parameters);
                Assert.Equal(names, (List<string>)parameters[0]);
            }

            // List<SimpleComplex> with null element
            var complexListPart = new CoreXmlWcfSerializer.PartInfo("objs", typeof(List<SimpleComplex>), 0, Ns, Ns);
            var complexListSerializer = new CoreXmlWcfSerializer("Op", Ns, false, new[] { complexListPart }, Array.Empty<CoreXmlWcfSerializer.PartInfo>(), false);
            var objs = new List<SimpleComplex> { new SimpleComplex { A = 1, B = "x" }, null };
            string complexListXml = SerializeBodyText(complexListSerializer, null, new object[] { objs });
            using (var reader = CreateTextReaderAtElement(complexListXml, "Op", Ns))
            {
                object[] parameters = new object[1];
                complexListSerializer.DeserializeBody(reader, parameters);
                var back = (List<SimpleComplex>)parameters[0];
                Assert.Equal(2, back.Count);
                Assert.Equal(1, back[0].A);
                Assert.Equal("x", back[0].B);
                Assert.Null(back[1]);
            }

            // Nil collection wrapper
            using (var reader = CreateTextReaderAtRoot($"""<Op xmlns="http://tempuri.org/"><items xmlns:xsi="{Xsi}" xsi:nil="true"/></Op>"""))
            {
                object[] parameters = new object[1];
                arrSerializer.DeserializeBody(reader, parameters);
                Assert.Null(parameters[0]);
            }

            // Nil into non-nullable ImmutableArray<int> throws InvalidOperationException
            var immPart = new CoreXmlWcfSerializer.PartInfo("imm", typeof(ImmutableArray<int>), 0, Ns, Ns);
            var immSerializer = new CoreXmlWcfSerializer("Op", Ns, false, new[] { immPart }, Array.Empty<CoreXmlWcfSerializer.PartInfo>(), false);
            using (var reader = CreateTextReaderAtRoot($"""<Op xmlns="http://tempuri.org/"><imm xmlns:xsi="{Xsi}" xsi:nil="true"/></Op>"""))
            {
                Assert.Throws<InvalidOperationException>(() => immSerializer.DeserializeBody(reader, new object[1]));
            }
        }

        // ---- #439: Binary XmlDictionaryWriter, One-Way, MustUnderstand, Complex Headers ----

        [Fact]
        public void BinaryXmlDictionaryWriter_RoundTripsBodyAndHeaders()
        {
            var bodyParts = new[]
            {
                new CoreXmlWcfSerializer.PartInfo("s", typeof(string), 0, Ns, Ns),
                new CoreXmlWcfSerializer.PartInfo("c", typeof(SimpleComplex), 1, Ns, Ns),
                new CoreXmlWcfSerializer.PartInfo("arr", typeof(int[]), 2, Ns, Ns)
            };
            var headerParts = new[]
            {
                new CoreXmlWcfSerializer.PartInfo("ws", typeof(string), 0, Ns, Ns),
                new CoreXmlWcfSerializer.PartInfo("hdr", typeof(ComplexHeaderPayload), 1, Ns, Ns)
            };
            var serializer = new CoreXmlWcfSerializer("Op", Ns, false, bodyParts, headerParts, false);

            byte[] bodyBytes;
            using (var ms = new MemoryStream())
            using (var writer = XmlDictionaryWriter.CreateBinaryWriter(ms))
            {
                writer.WriteStartElement("Body", "http://schemas.xmlsoap.org/soap/envelope/");
                serializer.SerializeBody(writer, null, new object[]
                {
                    "   ",
                    new SimpleComplex { A = 7, B = "\t" },
                    new[] { 1, 2 }
                });
                writer.WriteEndElement();
                writer.Flush();
                bodyBytes = ms.ToArray();
            }

            using (var binReader = XmlDictionaryReader.CreateBinaryReader(bodyBytes, XmlDictionaryReaderQuotas.Max))
            {
                while (!binReader.IsStartElement("Op", Ns)) binReader.Read();
                object[] parameters = new object[3];
                serializer.DeserializeBody(binReader, parameters);
                Assert.Equal("   ", parameters[0]);
                var c = (SimpleComplex)parameters[1];
                Assert.Equal(7, c.A);
                Assert.Equal("\t", c.B);
                Assert.Equal(new[] { 1, 2 }, (int[])parameters[2]);
            }

            byte[] headerBytes;
            using (var ms = new MemoryStream())
            using (var writer = XmlDictionaryWriter.CreateBinaryWriter(ms))
            {
                writer.WriteStartElement("Headers", Ns);
                serializer.SerializeHeaders(writer, new object[]
                {
                    "\n",
                    new ComplexHeaderPayload { Version = 3, Token = "abc" }
                });
                writer.WriteEndElement();
                writer.Flush();
                headerBytes = ms.ToArray();
            }

            using (var binReader = XmlDictionaryReader.CreateBinaryReader(headerBytes, XmlDictionaryReaderQuotas.Max))
            {
                binReader.MoveToContent();
                object[] headersBack = serializer.DeserializeHeaders(binReader);
                Assert.Equal("\n", headersBack[0]);
                var hdr = (ComplexHeaderPayload)headersBack[1];
                Assert.Equal(3, hdr.Version);
                Assert.Equal("abc", hdr.Token);
            }
        }

        [Fact]
        public void UseSystemTextXmlAttribute_SetsOneWayReplyFlags()
        {
            var contract = new ContractDescription("IS5Service", Ns) { ContractType = typeof(S5Server.IS5Service) };

            var oneWayOp = new OperationDescription("NotifyOneWay", contract);
            oneWayOp.SyncMethod = typeof(S5Server.IS5Service).GetMethod(nameof(S5Server.IS5Service.NotifyOneWay));
            oneWayOp.Messages.Add(new MessageDescription("http://tempuri.org/IS5Service/NotifyOneWay", MessageDirection.Input));
            Assert.True(oneWayOp.IsOneWay);

            var twoWayOp = new OperationDescription("EchoString", contract);
            twoWayOp.SyncMethod = typeof(S5Server.IS5Service).GetMethod(nameof(S5Server.IS5Service.EchoString));
            twoWayOp.Messages.Add(new MessageDescription("http://tempuri.org/IS5Service/EchoString", MessageDirection.Input));
            twoWayOp.Messages.Add(new MessageDescription("http://tempuri.org/IS5Service/EchoStringResponse", MessageDirection.Output));
            Assert.False(twoWayOp.IsOneWay);

            var attr = new UseCoreXmlAttribute();
            var clientRuntime = (global::CoreWCF.Dispatcher.ClientRuntime)Activator.CreateInstance(typeof(global::CoreWCF.Dispatcher.ClientRuntime), System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic, null, new object[] { "IS5Service", Ns }, null)!;

            var oneWayClientOp = new global::CoreWCF.Dispatcher.ClientOperation(clientRuntime, oneWayOp.Name, oneWayOp.Messages[0].Action);
            attr.ApplyClientBehavior(oneWayOp, oneWayClientOp);
            Assert.False(oneWayClientOp.DeserializeReply);
            Assert.True(oneWayClientOp.SerializeRequest);

            var twoWayClientOp = new global::CoreWCF.Dispatcher.ClientOperation(clientRuntime, twoWayOp.Name, twoWayOp.Messages[0].Action);
            attr.ApplyClientBehavior(twoWayOp, twoWayClientOp);
            Assert.True(twoWayClientOp.DeserializeReply);
            Assert.True(twoWayClientOp.SerializeRequest);
        }

        [Fact]
        public async Task LiveHost_S5Interop_AttributedOrder_Whitespace_ComplexHeader_OneWay_And_MustUnderstand()
        {
            S5Server.StxS5Service.LastOneWayMessage = null;
            using var host = new WebHostBuilder()
                .UseKestrel(options => options.Listen(IPAddress.Loopback, 0))
                .UseStartup<S5Startup>()
                .Build();
            host.Start();

            var configured = UseCoreXmlAttribute.ConfiguredOperations;
            var oneWayDispatch = System.Linq.Enumerable.Last(configured, d => d.Action.Contains("IS5Service/NotifyOneWay"));
            Assert.False(oneWayDispatch.SerializeReply);
            var twoWayDispatch = System.Linq.Enumerable.Last(configured, d => d.Action.Contains("IS5Service/EchoString"));
            Assert.True(twoWayDispatch.SerializeReply);

            int port = GetHttpPort(host);

            using (var factory = new ChannelFactory<S5Client.IS5Service>(
                new BasicHttpBinding(),
                new EndpointAddress($"http://localhost:{port}/S5Service/s5.svc")))
            {
                factory.Open();
                var client = factory.CreateChannel();

                // #435: [XmlAttribute] round-trip
                var order = client.EchoOrder(new AttributedOrder { Id = "ORD-9", Tag = "urgent", Total = 15 });
                Assert.Equal("ORD-9", order.Id);
                Assert.Equal("urgent", order.Tag);
                Assert.Equal(15, order.Total);

                // #436: whitespace-only strings over live CoreWCF
                Assert.Equal("   ", client.EchoString("   "));
                Assert.Equal("\t", client.EchoString("\t"));
                Assert.Equal("\n", client.EchoString("\n"));

                // #439: complex header round-trip
                var hdrResp = client.EchoComplexHeader(new S5Client.ComplexHeaderRequest
                {
                    Body = "payload",
                    Auth = new ComplexHeaderPayload { Version = 2, Token = "tok" }
                });
                Assert.Equal("payload", hdrResp.Result);
                Assert.Equal(2, hdrResp.AuthOut.Version);
                Assert.Equal("tok", hdrResp.AuthOut.Token);

                // #439: one-way operation
                client.NotifyOneWay("ping-one-way");
                string received = await S5Server.StxS5Service.OneWayReceived.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Equal("ping-one-way", received);
            }

            // #439: mustUnderstand="1" on header with default MustUnderstand=false succeeds via UnderstoodHeaders
            using var http = new HttpClient();
            const string soapWithMustUnderstand = """
                <s:Envelope xmlns:s="http://schemas.xmlsoap.org/soap/envelope/">
                  <s:Header>
                    <h:DevKey xmlns:h="http://EchoNamespace.org/Echo" s:mustUnderstand="1">mu-secret</h:DevKey>
                  </s:Header>
                  <s:Body>
                    <HeaderRequest xmlns="http://tempuri.org/">
                      <Text>hi</Text>
                    </HeaderRequest>
                  </s:Body>
                </s:Envelope>
                """;
            using var content = new StringContent(soapWithMustUnderstand, Encoding.UTF8, "text/xml");
            content.Headers.Add("SOAPAction", "\"http://tempuri.org/IHeaderService/EchoHeader\"");
            using HttpResponseMessage resp = await http.PostAsync($"http://localhost:{port}/HeaderService/header.svc", content);
            string respBody = await resp.Content.ReadAsStringAsync();
            Assert.True(resp.IsSuccessStatusCode, $"Expected 200 OK for mustUnderstand=1, got {(int)resp.StatusCode}: {respBody}");
            Assert.Contains("mu-secret", respBody);
        }

        // ---- Adversarial Gate 2 Probes ----

        [Fact]
        public void Adversarial_435_NestedAttributedEnvelope_StockBclAndStxInterop()
        {
            var part = new CoreXmlWcfSerializer.PartInfo("env", typeof(NestedAttributedEnvelope), 0, Ns, Ns);
            var serializer = new CoreXmlWcfSerializer(null, Ns, false, new[] { part }, Array.Empty<CoreXmlWcfSerializer.PartInfo>(), false);

            var input = new NestedAttributedEnvelope
            {
                EnvId = "E1",
                Order = new AttributedOrder { Id = "A1", Tag = "vip", Total = 42 },
                Note = new AttributedNote { Id = "N1", Body = "hello text" },
                Explicit = "exp"
            };

            // STX write -> Stock BCL XmlSerializer read
            string stxBody = SerializeBodyText(serializer, null, new object[] { input });
            var doc = new XmlDocument();
            doc.LoadXml(stxBody);
            string partOuter = doc.DocumentElement!.FirstChild!.OuterXml;

            var bcl = new global::System.Xml.Serialization.XmlSerializer(
                typeof(NestedAttributedEnvelope),
                new global::System.Xml.Serialization.XmlRootAttribute("env") { Namespace = Ns });
            using (var sr = new StringReader(partOuter))
            {
                var bclRead = (NestedAttributedEnvelope)bcl.Deserialize(sr)!;
                Assert.Equal("E1", bclRead.EnvId);
                Assert.Equal("A1", bclRead.Order.Id);
                Assert.Equal("vip", bclRead.Order.Tag);
                Assert.Equal(42, bclRead.Order.Total);
                Assert.Equal("N1", bclRead.Note.Id);
                Assert.Equal("hello text", bclRead.Note.Body);
                Assert.Equal("exp", bclRead.Explicit);
            }

            // Stock BCL XmlSerializer write -> STX read
            using var bclMs = new MemoryStream();
            using (var xw = XmlWriter.Create(bclMs, new XmlWriterSettings { OmitXmlDeclaration = true, Encoding = new UTF8Encoding(false) }))
            {
                bcl.Serialize(xw, input);
            }
            using var reader = CreateTextReaderAtRoot(Encoding.UTF8.GetString(bclMs.ToArray()));
            object[] parameters = new object[1];
            serializer.DeserializeBody(reader, parameters);
            var stxRead = (NestedAttributedEnvelope)parameters[0];
            Assert.Equal("E1", stxRead.EnvId);
            Assert.Equal("A1", stxRead.Order.Id);
            Assert.Equal("vip", stxRead.Order.Tag);
            Assert.Equal(42, stxRead.Order.Total);
            Assert.Equal("N1", stxRead.Note.Id);
            Assert.Equal("hello text", stxRead.Note.Body);
            Assert.Equal("exp", stxRead.Explicit);
        }

        [Fact]
        public void Adversarial_435_CtorAttributedOrder_RoundTrips()
        {
            var part = new CoreXmlWcfSerializer.PartInfo("order", typeof(CtorAttributedOrder), 0, Ns, Ns);
            var serializer = new CoreXmlWcfSerializer(null, Ns, false, new[] { part }, Array.Empty<CoreXmlWcfSerializer.PartInfo>(), false);
            string xml = SerializeBodyText(serializer, null, new object[] { new CtorAttributedOrder("C9", 77) });
            var doc = new XmlDocument();
            doc.LoadXml(xml);
            string partOuter = doc.DocumentElement!.FirstChild!.OuterXml;
            using var reader = CreateTextReaderAtRoot(partOuter);
            object[] parameters = new object[1];
            serializer.DeserializeBody(reader, parameters);
            var back = (CtorAttributedOrder)parameters[0];
            Assert.Equal("C9", back.Id);
            Assert.Equal(77, back.Total);
        }

        [Theory]
        [InlineData("   ")]
        [InlineData("\t")]
        [InlineData("\r\n")]
        [InlineData("")]
        [InlineData(null)]
        public void Adversarial_436_WhitespaceEmptyAndNullStrings_TextAndBinary(string value)
        {
            var bodyPart = new CoreXmlWcfSerializer.PartInfo("s", typeof(string), 0, Ns, Ns);
            var complexPart = new CoreXmlWcfSerializer.PartInfo("c", typeof(SimpleComplex), 1, Ns, Ns);
            var headerPart = new CoreXmlWcfSerializer.PartInfo("Hdr", typeof(string), 0, Ns, Ns);
            var serializer = new CoreXmlWcfSerializer("Echo", Ns, false, new[] { bodyPart, complexPart }, new[] { headerPart }, false);

            var complexIn = new SimpleComplex { A = 3, B = value };

            // Text XmlDictionaryWriter / Reader
            string bodyXml = SerializeBodyText(serializer, null, new object[] { value, complexIn });
            using (var reader = CreateTextReaderAtElement(bodyXml, "Echo", Ns))
            {
                object[] parameters = new object[2];
                serializer.DeserializeBody(reader, parameters);
                Assert.True(string.Equals(value, (string)parameters[0], StringComparison.Ordinal), $"Text scalar body mismatch for {Escape(value)}: got {Escape((string)parameters[0])}, wire={Escape(bodyXml)}");
                var c = (SimpleComplex)parameters[1];
                Assert.True(string.Equals(value, c.B, StringComparison.Ordinal), $"Text complex body mismatch for {Escape(value)}: got {Escape(c.B)}, wire={Escape(bodyXml)}");
            }

            byte[] textHeaderBytes;
            using (var ms = new MemoryStream())
            using (var writer = XmlDictionaryWriter.CreateTextWriter(ms))
            {
                writer.WriteStartElement("Headers", Ns);
                serializer.SerializeHeaders(writer, new object[] { value });
                writer.WriteEndElement();
                writer.Flush();
                textHeaderBytes = ms.ToArray();
            }
            using (var headerReader = CreateTextReaderAtRoot(Encoding.UTF8.GetString(textHeaderBytes)))
            {
                var got = (string)serializer.DeserializeHeaders(headerReader)[0];
                Assert.True(string.Equals(value, got, StringComparison.Ordinal), $"Text header mismatch for {Escape(value)}: got {Escape(got)}");
            }

            // Binary XmlDictionaryWriter / Reader
            byte[] binBodyBytes;
            using (var ms = new MemoryStream())
            using (var writer = XmlDictionaryWriter.CreateBinaryWriter(ms))
            {
                writer.WriteStartElement("Body", "http://schemas.xmlsoap.org/soap/envelope/");
                serializer.SerializeBody(writer, null, new object[] { value, complexIn });
                writer.WriteEndElement();
                writer.Flush();
                binBodyBytes = ms.ToArray();
            }
            using (var binReader = XmlDictionaryReader.CreateBinaryReader(binBodyBytes, XmlDictionaryReaderQuotas.Max))
            {
                while (!binReader.IsStartElement("Echo", Ns)) binReader.Read();
                object[] parameters = new object[2];
                serializer.DeserializeBody(binReader, parameters);
                Assert.True(string.Equals(value, (string)parameters[0], StringComparison.Ordinal), $"Binary scalar body mismatch for {Escape(value)}: got {Escape((string)parameters[0])}");
                var c = (SimpleComplex)parameters[1];
                Assert.True(string.Equals(value, c.B, StringComparison.Ordinal), $"Binary complex body mismatch for {Escape(value)}: got {Escape(c.B)}");
            }

            byte[] binHeaderBytes;
            using (var ms = new MemoryStream())
            using (var writer = XmlDictionaryWriter.CreateBinaryWriter(ms))
            {
                writer.WriteStartElement("Headers", Ns);
                serializer.SerializeHeaders(writer, new object[] { value });
                writer.WriteEndElement();
                writer.Flush();
                binHeaderBytes = ms.ToArray();
            }
            using (var binHeaderReader = XmlDictionaryReader.CreateBinaryReader(binHeaderBytes, XmlDictionaryReaderQuotas.Max))
            {
                binHeaderReader.MoveToContent();
                var gotBin = (string)serializer.DeserializeHeaders(binHeaderReader)[0];
                Assert.True(string.Equals(value, gotBin, StringComparison.Ordinal), $"Binary header mismatch for {Escape(value)}: got {Escape(gotBin)}");
            }
        }

        [Fact]
        public async Task Adversarial_436_LiveHost_CrLf_ScalarAndComplexHeader()
        {
            using var host = new WebHostBuilder()
                .UseKestrel(options => options.Listen(IPAddress.Loopback, 0))
                .UseStartup<S5Startup>()
                .Build();
            host.Start();
            int port = GetHttpPort(host);
            using var factory = new ChannelFactory<S5Client.IS5Service>(
                new BasicHttpBinding(),
                new EndpointAddress($"http://localhost:{port}/S5Service/s5.svc"));
            factory.Open();
            var client = factory.CreateChannel();

            // Scalar string "\r\n" over live HTTP SOAP
            Assert.Equal("\r\n", client.EchoString("\r\n"));

            // Complex header <h:Token>&#xD;\n</h:Token> over live HTTP SOAP (bypasses client header quirks)
            using var http = new HttpClient();
            const string soap = "<s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\">" +
                "<s:Header><h:Auth xmlns:h=\"http://EchoNamespace.org/Echo\" version=\"1\"><h:Token>&#xD;\n</h:Token></h:Auth></s:Header>" +
                "<s:Body><ComplexHeaderRequest xmlns=\"http://tempuri.org/\"><Body>ok</Body></ComplexHeaderRequest></s:Body></s:Envelope>";
            using var content = new StringContent(soap, Encoding.UTF8, "text/xml");
            content.Headers.Add("SOAPAction", "\"http://tempuri.org/IS5Service/EchoComplexHeader\"");
            using HttpResponseMessage resp = await http.PostAsync($"http://localhost:{port}/S5Service/s5.svc", content);
            string respBody = await resp.Content.ReadAsStringAsync();
            Assert.True(respBody.Contains("<Token>&#xD;\n</Token>"), $"Live complex header CrLf mismatch: {Escape(respBody)}");
        }

        [Fact]
        public void Adversarial_436_ReadElementToString_PreservesCrLf()
        {
            const string xml = "<n>&#xD;\n</n>";
            using var reader = CreateTextReaderAtRoot(xml);
            string copied = LegacyElementCopy.ReadElementToString(reader);
            var doc = new XmlDocument { PreserveWhitespace = true };
            doc.LoadXml(copied);
            Assert.True(string.Equals(doc.DocumentElement!.InnerText, "\r\n", StringComparison.Ordinal), $"ReadElementToString CrLf mismatch: got {Escape(doc.DocumentElement.InnerText)}, xml={Escape(copied)}");
        }

        [Fact]
        public void Adversarial_437_PrefixedDefaultReset_WithUnqualifiedLocalAndNestedSelfClosingAndXmlSpace()
        {
            const string xml = """<p:Order xmlns:p="http://tempuri.org/" xmlns="" xmlns:q="http://q.org/" q:attr="qv"><p:Id>1</p:Id><Local>x</Local><Nested xmlns="http://nested.org/" xmlns:r="http://r.org/" r:k="rv" xml:space="preserve"/><LocalEmpty xmlns="" a="2"/></p:Order>""";
            using var reader = CreateTextReaderAtRoot(xml);
            string copied = LegacyElementCopy.ReadElementToString(reader);
            Assert.Equal(XmlNodeType.None, reader.NodeType);

            var doc = new XmlDocument { PreserveWhitespace = true };
            doc.LoadXml(copied);
            Assert.Equal("Order", doc.DocumentElement!.LocalName);
            Assert.Equal(Ns, doc.DocumentElement.NamespaceURI);
            Assert.Equal("qv", doc.DocumentElement.GetAttribute("attr", "http://q.org/"));

            var id = (XmlElement)doc.DocumentElement.ChildNodes[0]!;
            Assert.Equal("Id", id.LocalName);
            Assert.Equal(Ns, id.NamespaceURI);
            Assert.Equal("1", id.InnerText);

            var local = (XmlElement)doc.DocumentElement.ChildNodes[1]!;
            Assert.Equal("Local", local.LocalName);
            Assert.Equal(string.Empty, local.NamespaceURI);
            Assert.Equal("x", local.InnerText);

            var nested = (XmlElement)doc.DocumentElement.ChildNodes[2]!;
            Assert.Equal("Nested", nested.LocalName);
            Assert.Equal("http://nested.org/", nested.NamespaceURI);
            Assert.Equal("rv", nested.GetAttribute("k", "http://r.org/"));
            Assert.Equal("preserve", nested.GetAttribute("space", "http://www.w3.org/XML/1998/namespace"));

            var localEmpty = (XmlElement)doc.DocumentElement.ChildNodes[3]!;
            Assert.Equal("LocalEmpty", localEmpty.LocalName);
            Assert.Equal(string.Empty, localEmpty.NamespaceURI);
            Assert.Equal("2", localEmpty.GetAttribute("a"));

            // Also test XmlElementHeader with nested xmlns="", xmlns:q, q:attr, CData, Comment, PI, Whitespace
            var hdrDoc = new XmlDocument { PreserveWhitespace = true };
            hdrDoc.LoadXml("""<p:DevKey xmlns:p="http://tempuri.org/" xmlns="" xmlns:q="http://q.org/" q:a="1"><!--c--><![CDATA[<cd>]]>   <Local>x</Local><p:Sub xmlns="" b="2"/><?pi arg?></p:DevKey>""");
            var header = new XmlElementHeader(hdrDoc.DocumentElement!, false, null, false);
            using var sw = new StringWriter();
            using (var xw = XmlWriter.Create(sw, new XmlWriterSettings { OmitXmlDeclaration = true }))
            using (var dw = XmlDictionaryWriter.CreateDictionaryWriter(xw))
            {
                header.WriteHeader(dw, global::CoreWCF.Channels.MessageVersion.Soap11);
                dw.Flush();
            }
            string hdrXml = sw.ToString();
            Assert.Contains("<!--c-->", hdrXml);
            Assert.Contains("<?pi arg?>", hdrXml);
            var outDoc = new XmlDocument { PreserveWhitespace = true };
            outDoc.LoadXml(hdrXml);
            Assert.Equal("1", outDoc.DocumentElement!.GetAttribute("a", "http://q.org/"));
            Assert.Equal("<cd>   ", outDoc.DocumentElement.ChildNodes[1]!.Value + outDoc.DocumentElement.ChildNodes[2]!.Value);
            Assert.Equal("", ((XmlElement)outDoc.DocumentElement.ChildNodes[3]!).NamespaceURI);

            // BinaryWriter with XmlElementHeader (Comment, CData, Whitespace, xmlns="", q:a)
            var binDoc = new XmlDocument { PreserveWhitespace = true };
            binDoc.LoadXml("""<p:DevKey xmlns:p="http://tempuri.org/" xmlns="" xmlns:q="http://q.org/" q:a="1"><!--c--><![CDATA[<cd>]]>   <Local>x</Local><p:Sub xmlns="" b="2"/></p:DevKey>""");
            var binHeader = new XmlElementHeader(binDoc.DocumentElement!, false, null, false);
            byte[] binBytes;
            using (var ms = new MemoryStream())
            using (var bw = XmlDictionaryWriter.CreateBinaryWriter(ms))
            {
                binHeader.WriteHeader(bw, global::CoreWCF.Channels.MessageVersion.Soap11);
                bw.Flush();
                binBytes = ms.ToArray();
            }
            using var br = XmlDictionaryReader.CreateBinaryReader(binBytes, XmlDictionaryReaderQuotas.Max);
            br.MoveToContent();
            Assert.Equal("DevKey", br.LocalName);
            Assert.Equal("1", br.GetAttribute("a", "http://q.org/"));
        }

        [Theory]
        [InlineData("<Body xmlns=\"http://schemas.xmlsoap.org/soap/envelope/\"><Op xmlns=\"http://tempuri.org/\"/></Body>", 0)]
        [InlineData("<Body xmlns=\"http://schemas.xmlsoap.org/soap/envelope/\"><Op xmlns=\"http://tempuri.org/\"></Op></Body>", 0)]
        [InlineData("<Body xmlns=\"http://schemas.xmlsoap.org/soap/envelope/\"><Op xmlns=\"http://tempuri.org/\">   </Op></Body>", 0)]
        [InlineData("<Body xmlns=\"http://schemas.xmlsoap.org/soap/envelope/\"><Op xmlns=\"http://tempuri.org/\"><a>7</a></Op></Body>", 7)]
        public void Adversarial_438_DeserializeBody_PositionsReaderAtBodyEndElement(string soapBodyXml, int expectedA)
        {
            var part = new CoreXmlWcfSerializer.PartInfo("a", typeof(int), 0, Ns, Ns);
            var serializer = new CoreXmlWcfSerializer("Op", Ns, false, new[] { part }, Array.Empty<CoreXmlWcfSerializer.PartInfo>(), false);
            using var reader = CreateTextReaderAtElement(soapBodyXml, "Op", Ns);
            object[] parameters = new object[1];
            serializer.DeserializeBody(reader, parameters);
            Assert.Equal(expectedA, parameters[0]);
            Assert.Equal(XmlNodeType.EndElement, reader.NodeType);
            Assert.Equal("Body", reader.LocalName);
        }

        [Fact]
        public void Adversarial_438_OmittedOptionalAndValueTypeParts_AndInvalidOrderRejected()
        {
            var parts = new[]
            {
                new CoreXmlWcfSerializer.PartInfo("s1", typeof(string), 0, Ns, Ns),
                new CoreXmlWcfSerializer.PartInfo("n", typeof(int), 1, Ns, Ns),
                new CoreXmlWcfSerializer.PartInfo("g", typeof(Guid), 2, Ns, Ns),
                new CoreXmlWcfSerializer.PartInfo("dt", typeof(DateTime), 3, Ns, Ns),
                new CoreXmlWcfSerializer.PartInfo("pt", typeof(PointStruct), 4, Ns, Ns),
                new CoreXmlWcfSerializer.PartInfo("clr", typeof(WireColor), 5, Ns, Ns),
                new CoreXmlWcfSerializer.PartInfo("s2", typeof(string), 6, Ns, Ns)
            };
            var serializer = new CoreXmlWcfSerializer("Op", Ns, false, parts, Array.Empty<CoreXmlWcfSerializer.PartInfo>(), false);

            // (null, 5, omitted, omitted, omitted, omitted, "hi")
            using (var reader = CreateTextReaderAtRoot($"""<Op xmlns="{Ns}"><n>5</n><s2>hi</s2></Op>"""))
            {
                object[] parameters = new object[7];
                serializer.DeserializeBody(reader, parameters);
                Assert.Null(parameters[0]);
                Assert.Equal(5, parameters[1]);
                Assert.Equal(default(Guid), parameters[2]);
                Assert.Equal(default(DateTime), parameters[3]);
                Assert.Equal(default(PointStruct), parameters[4]);
                Assert.Equal(default(WireColor), parameters[5]);
                Assert.Equal("hi", parameters[6]);
            }

            // All omitted (<Op></Op>)
            using (var reader = CreateTextReaderAtRoot($"""<Op xmlns="{Ns}"></Op>"""))
            {
                object[] parameters = new object[7];
                serializer.DeserializeBody(reader, parameters);
                Assert.Null(parameters[0]);
                Assert.Equal(0, parameters[1]);
                Assert.Equal(default(Guid), parameters[2]);
                Assert.Equal(default(DateTime), parameters[3]);
                Assert.Equal(default(PointStruct), parameters[4]);
                Assert.Equal(default(WireColor), parameters[5]);
                Assert.Null(parameters[6]);
            }

            // Out-of-order rejected
            using (var reader = CreateTextReaderAtRoot($"""<Op xmlns="{Ns}"><s2>hi</s2><n>5</n></Op>"""))
            {
                Assert.Throws<XmlException>(() => serializer.DeserializeBody(reader, new object[7]));
            }

            // Unexpected extra element rejected
            using (var reader = CreateTextReaderAtRoot($"""<Op xmlns="{Ns}"><s2>hi</s2><extra>1</extra></Op>"""))
            {
                Assert.Throws<XmlException>(() => serializer.DeserializeBody(reader, new object[7]));
            }

            // Unwrapped unexpected element rejected
            var unwrapped = new CoreXmlWcfSerializer(null, Ns, false, new[] { new CoreXmlWcfSerializer.PartInfo("a", typeof(int), 0, Ns, Ns) }, Array.Empty<CoreXmlWcfSerializer.PartInfo>(), false);
            using (var reader = CreateTextReaderAtRoot($"""<wrong xmlns="{Ns}">1</wrong>"""))
            {
                Assert.Throws<XmlException>(() => unwrapped.DeserializeBody(reader, new object[1]));
            }
        }

        [Fact]
        public void Adversarial_438_ClientReplyWithReturnAndOutParam_OmittedParts()
        {
            var parts = new[]
            {
                new CoreXmlWcfSerializer.PartInfo("TryGetResult", typeof(int), 0, Ns, Ns),
                new CoreXmlWcfSerializer.PartInfo("a", typeof(string), 0, Ns, Ns),
                new CoreXmlWcfSerializer.PartInfo("b", typeof(Guid), 1, Ns, Ns)
            };
            var serializer = new CoreXmlWcfSerializer("TryGetResponse", Ns, true, parts, Array.Empty<CoreXmlWcfSerializer.PartInfo>(), false);
            using (var r = CreateTextReaderAtRoot($"""<TryGetResponse xmlns="{Ns}"><TryGetResult>9</TryGetResult><b>{Guid.Empty}</b></TryGetResponse>"""))
            {
                object[] parameters = new object[2];
                object ret = serializer.DeserializeBody(r, parameters);
                Assert.Equal(9, ret);
                Assert.Null(parameters[0]);
                Assert.Equal(Guid.Empty, parameters[1]);
            }
            using (var r = CreateTextReaderAtRoot($"""<TryGetResponse xmlns="{Ns}"/>"""))
            {
                object[] parameters = new object[2];
                object ret = serializer.DeserializeBody(r, parameters);
                Assert.Equal(0, ret);
                Assert.Null(parameters[0]);
                Assert.Equal(Guid.Empty, parameters[1]);
            }
        }

        [Flags]
        private enum ByteFlags : byte { None = 0, A = 1, B = 2 }

        [Fact]
        public void Adversarial_438_ByteFlagsEnum_RoundTrips()
        {
            var part = new CoreXmlWcfSerializer.PartInfo("f", typeof(ByteFlags), 0, Ns, Ns);
            var serializer = new CoreXmlWcfSerializer("Op", Ns, false, new[] { part }, Array.Empty<CoreXmlWcfSerializer.PartInfo>(), false);
            string xml = SerializeBodyText(serializer, null, new object[] { ByteFlags.A | ByteFlags.B });
            Assert.Contains(">A B<", xml);
            using var r = CreateTextReaderAtElement(xml, "Op", Ns);
            object[] p = new object[1];
            serializer.DeserializeBody(r, p);
            Assert.Equal(ByteFlags.A | ByteFlags.B, p[0]);
        }

        [Fact]
        public void Adversarial_438_AllScalarsAndNullables_TextAndBinary()
        {
            AssertScalarRoundTripTextAndBinary(typeof(byte[]), Array.Empty<byte>(), (a, b) => Assert.Empty((byte[])b));
            AssertScalarRoundTripTextAndBinary(typeof(byte[]), null);
            AssertScalarRoundTripTextAndBinary(typeof(DateTimeOffset), new DateTimeOffset(2026, 12, 8, 10, 30, 0, TimeSpan.FromHours(-5)));
            AssertScalarRoundTripTextAndBinary(typeof(Uri), new Uri("https://example.org/p?a=1&b=2"));
            AssertScalarRoundTripTextAndBinary(typeof(Uri), null);
            AssertScalarRoundTripTextAndBinary(typeof(DateOnly), new DateOnly(2026, 1, 2));
            AssertScalarRoundTripTextAndBinary(typeof(TimeOnly), new TimeOnly(8, 9, 10));
            AssertScalarRoundTripTextAndBinary(typeof(TimeOnly), new TimeOnly(23, 59, 59, 999));
            AssertScalarRoundTripTextAndBinary(typeof(Half), Half.NaN);
            AssertScalarRoundTripTextAndBinary(typeof(Half), Half.PositiveInfinity);
            AssertScalarRoundTripTextAndBinary(typeof(Half), Half.NegativeInfinity);
            AssertScalarRoundTripTextAndBinary(typeof(float), -0f, (a, b) => Assert.True(float.IsNegative((float)b) && (float)b == 0f));
            AssertScalarRoundTripTextAndBinary(typeof(float), float.NaN);
            AssertScalarRoundTripTextAndBinary(typeof(double), double.NegativeInfinity);
            AssertScalarRoundTripTextAndBinary(typeof(double), double.NaN);
            AssertScalarRoundTripTextAndBinary(typeof(Int128), Int128.MaxValue);
            AssertScalarRoundTripTextAndBinary(typeof(UInt128), UInt128.MinValue);
            AssertScalarRoundTripTextAndBinary(typeof(Version), new Version(2, 5));
            AssertScalarRoundTripTextAndBinary(typeof(Version), null);
            AssertScalarRoundTripTextAndBinary(typeof(Memory<byte>), Memory<byte>.Empty, (a, b) => Assert.Equal(0, ((Memory<byte>)b).Length));
            AssertScalarRoundTripTextAndBinary(typeof(ReadOnlyMemory<byte>), ReadOnlyMemory<byte>.Empty, (a, b) => Assert.Equal(0, ((ReadOnlyMemory<byte>)b).Length));
            AssertScalarRoundTripTextAndBinary(typeof(char), 'Z');
            AssertScalarRoundTripTextAndBinary(typeof(decimal), 123456.789m);

            // Nullable scalars
            AssertScalarRoundTripTextAndBinary(typeof(int?), null);
            AssertScalarRoundTripTextAndBinary(typeof(int?), 42);
            AssertScalarRoundTripTextAndBinary(typeof(DateOnly?), null);
            AssertScalarRoundTripTextAndBinary(typeof(DateOnly?), new DateOnly(2026, 5, 6));
            AssertScalarRoundTripTextAndBinary(typeof(WireFlags?), null);
            AssertScalarRoundTripTextAndBinary(typeof(WireFlags?), WireFlags.Read | WireFlags.Execute);
            AssertScalarRoundTripTextAndBinary(typeof(Memory<byte>?), null);
            AssertScalarRoundTripTextAndBinary(typeof(Memory<byte>?), new Memory<byte>(new byte[] { 7, 8 }),
                (a, b) => Assert.True(((Memory<byte>?)a)!.Value.Span.SequenceEqual(((Memory<byte>?)b)!.Value.Span)));
        }

        [Fact]
        public void Adversarial_438_CollectionParts_EmptyNullDictionaryImmutableAndAttributed()
        {
            // Empty & null List<string>
            var listPart = new CoreXmlWcfSerializer.PartInfo("names", typeof(List<string>), 0, Ns, Ns);
            var listSerializer = new CoreXmlWcfSerializer("Op", Ns, false, new[] { listPart }, Array.Empty<CoreXmlWcfSerializer.PartInfo>(), false);
            string emptyXml = SerializeBodyText(listSerializer, null, new object[] { new List<string>() });
            using (var r = CreateTextReaderAtElement(emptyXml, "Op", Ns))
            {
                object[] p = new object[1];
                listSerializer.DeserializeBody(r, p);
                Assert.Empty((List<string>)p[0]);
            }
            string nullXml = SerializeBodyText(listSerializer, null, new object[] { null });
            using (var r = CreateTextReaderAtElement(nullXml, "Op", Ns))
            {
                object[] p = new object[1];
                listSerializer.DeserializeBody(r, p);
                Assert.Null(p[0]);
            }

            // Empty int[]
            var arrPart = new CoreXmlWcfSerializer.PartInfo("arr", typeof(int[]), 0, Ns, Ns);
            var arrSerializer = new CoreXmlWcfSerializer("Op", Ns, false, new[] { arrPart }, Array.Empty<CoreXmlWcfSerializer.PartInfo>(), false);
            string emptyArrXml = SerializeBodyText(arrSerializer, null, new object[] { Array.Empty<int>() });
            using (var r = CreateTextReaderAtElement(emptyArrXml, "Op", Ns))
            {
                object[] p = new object[1];
                arrSerializer.DeserializeBody(r, p);
                Assert.Empty((int[])p[0]);
            }

            // Dictionary<string, int>
            var dictPart = new CoreXmlWcfSerializer.PartInfo("dict", typeof(Dictionary<string, int>), 0, Ns, Ns);
            var dictSerializer = new CoreXmlWcfSerializer("Op", Ns, false, new[] { dictPart }, Array.Empty<CoreXmlWcfSerializer.PartInfo>(), false);
            var dict = new Dictionary<string, int>(StringComparer.Ordinal) { ["k1"] = 10, ["k2"] = 20 };
            string dictXml = SerializeBodyText(dictSerializer, null, new object[] { dict });
            using (var r = CreateTextReaderAtElement(dictXml, "Op", Ns))
            {
                object[] p = new object[1];
                dictSerializer.DeserializeBody(r, p);
                Assert.Equal(dict, (Dictionary<string, int>)p[0]);
            }

            // Populated ImmutableArray<int>
            var immPart = new CoreXmlWcfSerializer.PartInfo("imm", typeof(ImmutableArray<int>), 0, Ns, Ns);
            var immSerializer = new CoreXmlWcfSerializer("Op", Ns, false, new[] { immPart }, Array.Empty<CoreXmlWcfSerializer.PartInfo>(), false);
            var imm = ImmutableArray.Create(4, 5, 6);
            string immXml = SerializeBodyText(immSerializer, null, new object[] { imm });
            using (var r = CreateTextReaderAtElement(immXml, "Op", Ns))
            {
                object[] p = new object[1];
                immSerializer.DeserializeBody(r, p);
                Assert.True(imm.AsSpan().SequenceEqual(((ImmutableArray<int>)p[0]).AsSpan()));
            }

            // List<AttributedOrder>
            var attrListPart = new CoreXmlWcfSerializer.PartInfo("orders", typeof(List<AttributedOrder>), 0, Ns, Ns);
            var attrListSerializer = new CoreXmlWcfSerializer("Op", Ns, false, new[] { attrListPart }, Array.Empty<CoreXmlWcfSerializer.PartInfo>(), false);
            var orders = new List<AttributedOrder> { new AttributedOrder { Id = "O1", Tag = "t1", Total = 9 } };
            string ordersXml = SerializeBodyText(attrListSerializer, null, new object[] { orders });
            using (var r = CreateTextReaderAtElement(ordersXml, "Op", Ns))
            {
                object[] p = new object[1];
                attrListSerializer.DeserializeBody(r, p);
                var back = (List<AttributedOrder>)p[0];
                Assert.Single(back);
                Assert.Equal("O1", back[0].Id);
                Assert.Equal("t1", back[0].Tag);
                Assert.Equal(9, back[0].Total);
            }
        }

        [Fact]
        public async Task Adversarial_439_LiveHost_MustUnderstandAcceptedAndUndeclaredRejected()
        {
            using var host = new WebHostBuilder()
                .UseKestrel(options => options.Listen(IPAddress.Loopback, 0))
                .ConfigureServices(s => s.AddServiceModelServices())
                .Configure(app => app.UseServiceModel(builder =>
                {
                    builder.AddService<S5Server.StxS5Service>(o => o.DebugBehavior.IncludeExceptionDetailInFaults = true);
                    builder.AddServiceEndpoint<S5Server.StxS5Service, S5Server.IS5Service>(
                        new global::CoreWCF.BasicHttpBinding(), "/S5Service/s5.svc");
                    builder.AddService<Server.StxHeaderService>(o => o.DebugBehavior.IncludeExceptionDetailInFaults = true);
                    builder.AddServiceEndpoint<Server.StxHeaderService, Server.IHeaderService>(
                        new global::CoreWCF.BasicHttpBinding(), "/HeaderService/header.svc");
                }))
                .Build();
            host.Start();
            int port = GetHttpPort(host);
            using var http = new HttpClient();

            // 1. Declared complex header with s:mustUnderstand="1" is accepted and added to UnderstoodHeaders
            const string declaredComplexMu = """
                <s:Envelope xmlns:s="http://schemas.xmlsoap.org/soap/envelope/">
                  <s:Header>
                    <h:Auth xmlns:h="http://EchoNamespace.org/Echo" s:mustUnderstand="1" version="5"><h:Token>t5</h:Token></h:Auth>
                  </s:Header>
                  <s:Body>
                    <ComplexHeaderRequest xmlns="http://tempuri.org/">
                      <Body>hello</Body>
                    </ComplexHeaderRequest>
                  </s:Body>
                </s:Envelope>
                """;
            using (var content = new StringContent(declaredComplexMu, Encoding.UTF8, "text/xml"))
            {
                content.Headers.Add("SOAPAction", "\"http://tempuri.org/IS5Service/EchoComplexHeader\"");
                using HttpResponseMessage resp = await http.PostAsync($"http://localhost:{port}/S5Service/s5.svc", content);
                string respBody = await resp.Content.ReadAsStringAsync();
                Assert.True(resp.IsSuccessStatusCode, $"Expected 200 OK for declared complex mustUnderstand=1, got {(int)resp.StatusCode}: {respBody}");
                Assert.Contains("t5", respBody);
            }

            // 2. Undeclared header with s:mustUnderstand="1" MUST fail with MustUnderstandSoapException
            const string undeclaredMu = """
                <s:Envelope xmlns:s="http://schemas.xmlsoap.org/soap/envelope/">
                  <s:Header>
                    <h:DevKey xmlns:h="http://EchoNamespace.org/Echo" s:mustUnderstand="1">mu-secret</h:DevKey>
                    <x:Undeclared xmlns:x="http://unknown.org/" s:mustUnderstand="1">boom</x:Undeclared>
                  </s:Header>
                  <s:Body>
                    <HeaderRequest xmlns="http://tempuri.org/">
                      <Text>hi</Text>
                    </HeaderRequest>
                  </s:Body>
                </s:Envelope>
                """;
            using (var content = new StringContent(undeclaredMu, Encoding.UTF8, "text/xml"))
            {
                content.Headers.Add("SOAPAction", "\"http://tempuri.org/IHeaderService/EchoHeader\"");
                using HttpResponseMessage resp = await http.PostAsync($"http://localhost:{port}/HeaderService/header.svc", content);
                string respBody = await resp.Content.ReadAsStringAsync();
                Assert.Equal(HttpStatusCode.InternalServerError, resp.StatusCode);
                Assert.Contains("MustUnderstand", respBody);
            }
        }

        [Fact]
        public void Adversarial_439_GetHeadersFromMessage_ThrowsCleanlyOnBadHeaderAndPopulatesUnderstoodOnSuccess()
        {
            var contract = new ContractDescription("IHeaderService", Ns) { ContractType = typeof(Server.IHeaderService) };
            var op = new OperationDescription("EchoHeader", contract);
            var reqMsg = new MessageDescription("http://tempuri.org/IHeaderService/EchoHeader", MessageDirection.Input);
            reqMsg.Body.WrapperName = "HeaderRequest";
            reqMsg.Body.WrapperNamespace = Ns;
            reqMsg.Headers.Add(new MessageHeaderDescription("CountHdr", Ns) { Type = typeof(int), Index = 0 });
            op.Messages.Add(reqMsg);

            var formatter = new CoreXmlOperationFormatter(op, false, false);

            const string badSoap = """
                <s:Envelope xmlns:s="http://schemas.xmlsoap.org/soap/envelope/">
                  <s:Header>
                    <CountHdr xmlns="http://tempuri.org/" s:mustUnderstand="1">not-an-int</CountHdr>
                  </s:Header>
                  <s:Body>
                    <HeaderRequest xmlns="http://tempuri.org/"/>
                  </s:Body>
                </s:Envelope>
                """;
            using (var reader = CreateTextReaderAtRoot(badSoap))
            using (var msg = global::CoreWCF.Channels.Message.CreateMessage(reader, int.MaxValue, global::CoreWCF.Channels.MessageVersion.Soap11))
            {
                var ex = Assert.Throws<global::CoreWCF.Dispatcher.NetDispatcherFaultException>(() => formatter.DeserializeRequest(msg, new object[1]));
                Assert.IsType<FormatException>(ex.InnerException);
                Assert.Empty(msg.Headers.UnderstoodHeaders);
            }

            const string goodSoap = """
                <s:Envelope xmlns:s="http://schemas.xmlsoap.org/soap/envelope/">
                  <s:Header>
                    <CountHdr xmlns="http://tempuri.org/" s:mustUnderstand="1">42</CountHdr>
                  </s:Header>
                  <s:Body>
                    <HeaderRequest xmlns="http://tempuri.org/"/>
                  </s:Body>
                </s:Envelope>
                """;
            using (var reader = CreateTextReaderAtRoot(goodSoap))
            using (var msg = global::CoreWCF.Channels.Message.CreateMessage(reader, int.MaxValue, global::CoreWCF.Channels.MessageVersion.Soap11))
            {
                object[] parameters = new object[1];
                formatter.DeserializeRequest(msg, parameters);
                Assert.Equal(42, parameters[0]);
                Assert.Single(msg.Headers.UnderstoodHeaders);
            }
        }

        [Fact]
        public void Adversarial_439_FullSoapMessage_BinaryWriterAndReaderRoundTrip()
        {
            var contract = new ContractDescription("IS5Service", Ns) { ContractType = typeof(S5Server.IS5Service) };
            var op = new OperationDescription("EchoComplexHeader", contract);
            var reqMsg = new MessageDescription("http://tempuri.org/IS5Service/EchoComplexHeader", MessageDirection.Input);
            reqMsg.Body.WrapperName = "ComplexHeaderRequest";
            reqMsg.Body.WrapperNamespace = Ns;
            reqMsg.Body.Parts.Add(new MessagePartDescription("Body", Ns) { Type = typeof(string), Index = 0 });
            reqMsg.Headers.Add(new MessageHeaderDescription("Auth", "http://EchoNamespace.org/Echo") { Type = typeof(ComplexHeaderPayload), Index = 1 });
            op.Messages.Add(reqMsg);

            var formatter = new CoreXmlOperationFormatter(op, false, false);
            var version = global::CoreWCF.Channels.MessageVersion.Soap12WSAddressing10;
            using global::CoreWCF.Channels.Message outMsg = formatter.SerializeRequest(version, new object[]
            {
                "   ",
                new ComplexHeaderPayload { Version = 9, Token = "\t" }
            });

            byte[] binaryBytes;
            using (var ms = new MemoryStream())
            using (var bw = XmlDictionaryWriter.CreateBinaryWriter(ms))
            {
                outMsg.WriteMessage(bw);
                bw.Flush();
                binaryBytes = ms.ToArray();
            }

            using var brMs = new MemoryStream(binaryBytes);
            using var br = XmlDictionaryReader.CreateBinaryReader(brMs, XmlDictionaryReaderQuotas.Max);
            using global::CoreWCF.Channels.Message inMsg = global::CoreWCF.Channels.Message.CreateMessage(br, int.MaxValue, version);
            object[] parameters = new object[2];
            formatter.DeserializeRequest(inMsg, parameters);
            Assert.Equal("   ", parameters[0]);
            var auth = (ComplexHeaderPayload)parameters[1];
            Assert.Equal(9, auth.Version);
            Assert.Equal("\t", auth.Token);
        }


        private static string Escape(string s) => s is null ? "<null>" : s.Replace("\r", "\\r").Replace("\n", "\\n").Replace("\t", "\\t");

        private static void AssertScalarRoundTripTextAndBinary(Type scalarType, object value, Action<object, object> assertEqual = null)
        {
            var part = new CoreXmlWcfSerializer.PartInfo("v", scalarType, 0, Ns, Ns);
            var serializer = new CoreXmlWcfSerializer("Op", Ns, false, new[] { part }, Array.Empty<CoreXmlWcfSerializer.PartInfo>(), false);

            // Text
            string xml = SerializeBodyText(serializer, null, new[] { value });
            using (var reader = CreateTextReaderAtElement(xml, "Op", Ns))
            {
                object[] parameters = new object[1];
                serializer.DeserializeBody(reader, parameters);
                if (assertEqual != null) assertEqual(value, parameters[0]);
                else Assert.Equal(value, parameters[0]);
            }

            // Binary
            byte[] binBytes;
            using (var ms = new MemoryStream())
            using (var bw = XmlDictionaryWriter.CreateBinaryWriter(ms))
            {
                bw.WriteStartElement("Body", "http://schemas.xmlsoap.org/soap/envelope/");
                serializer.SerializeBody(bw, null, new[] { value });
                bw.WriteEndElement();
                bw.Flush();
                binBytes = ms.ToArray();
            }
            using (var br = XmlDictionaryReader.CreateBinaryReader(binBytes, XmlDictionaryReaderQuotas.Max))
            {
                while (!br.IsStartElement("Op", Ns)) br.Read();
                object[] parameters = new object[1];
                serializer.DeserializeBody(br, parameters);
                if (assertEqual != null) assertEqual(value, parameters[0]);
                else Assert.Equal(value, parameters[0]);
            }
        }

        // ---- #254/#255/#257: CoreWCF adapter interop with XmlArrayItem, XmlInclude xsi:type, and same-namespace suppression ----

        [global::CoreXml.Serialization.XmlInclude(typeof(WcfDerivedItem))]
        public abstract class WcfBaseItem
        {
            public string Name { get; set; }
        }

        public sealed class WcfDerivedItem : WcfBaseItem
        {
            public int Code { get; set; }
        }

        public sealed class WcfInteropContainer
        {
            [global::CoreXml.Serialization.XmlArrayItem("Entry")]
            public List<int> Numbers { get; set; } = new();

            public WcfBaseItem Featured { get; set; }
        }

        [Fact]
        public void StxXmlSerializer_PreservesXmlArrayItem_XmlIncludeXsiType_AndSuppressesRedundantXmlns()
        {
            // Same-namespace scalar reply has no redundant xmlns on child part
            var replyPart = new CoreXmlWcfSerializer.PartInfo("GetIntResult", typeof(int), 0, Ns, Ns);
            var replySerializer = new CoreXmlWcfSerializer("GetIntResponse", Ns, true, new[] { replyPart }, Array.Empty<CoreXmlWcfSerializer.PartInfo>(), false);
            string replyXml = SerializeBodyText(replySerializer, 5, Array.Empty<object>());
            Assert.Contains("<GetIntResponse xmlns=\"http://tempuri.org/\"><GetIntResult>5</GetIntResult></GetIntResponse>", replyXml);

            // Complex part with [XmlArrayItem] and [XmlInclude] + xsi:type
            var part = new CoreXmlWcfSerializer.PartInfo("container", typeof(WcfInteropContainer), 0, Ns, Ns);
            var serializer = new CoreXmlWcfSerializer("Op", Ns, false, new[] { part }, Array.Empty<CoreXmlWcfSerializer.PartInfo>(), false);
            var input = new WcfInteropContainer
            {
                Numbers = new List<int> { 7, 8 },
                Featured = new WcfDerivedItem { Name = "alpha", Code = 99 }
            };
            string bodyXml = SerializeBodyText(serializer, null, new object[] { input });
            Assert.Contains("<Entry xmlns=\"\">7</Entry>", bodyXml);
            Assert.Contains("<container><Numbers>", bodyXml);
            Assert.Contains(":type=\"WcfDerivedItem\"", bodyXml);

            using var reader = CreateTextReaderAtElement(bodyXml, "Op", Ns);
            object[] parameters = new object[1];
            serializer.DeserializeBody(reader, parameters);
            var round = Assert.IsType<WcfInteropContainer>(parameters[0]);
            Assert.Equal(new[] { 7, 8 }, round.Numbers);
            var derived = Assert.IsType<WcfDerivedItem>(round.Featured);
            Assert.Equal("alpha", derived.Name);
            Assert.Equal(99, derived.Code);
        }

        [Fact]
        public void StxXmlSerializer_PolymorphicCollectionPart_UsesXsiTypeDiscriminator()
        {
            var part = new CoreXmlWcfSerializer.PartInfo("items", typeof(List<WcfBaseItem>), 0, Ns, Ns);
            var serializer = new CoreXmlWcfSerializer("Op", Ns, false, new[] { part }, Array.Empty<CoreXmlWcfSerializer.PartInfo>(), false);
            var input = new List<WcfBaseItem>
            {
                new WcfDerivedItem { Name = "first", Code = 11 },
                new WcfDerivedItem { Name = "second", Code = 22 }
            };
            string bodyXml = SerializeBodyText(serializer, null, new object[] { input });
            Assert.Contains(":type=\"WcfDerivedItem\"", bodyXml);

            using var reader = CreateTextReaderAtElement(bodyXml, "Op", Ns);
            object[] parameters = new object[1];
            serializer.DeserializeBody(reader, parameters);
            var round = Assert.IsType<List<WcfBaseItem>>(parameters[0]);
            Assert.Equal(2, round.Count);
            var first = Assert.IsType<WcfDerivedItem>(round[0]);
            Assert.Equal("first", first.Name);
            Assert.Equal(11, first.Code);
            var second = Assert.IsType<WcfDerivedItem>(round[1]);
            Assert.Equal("second", second.Name);
            Assert.Equal(22, second.Code);
        }

        // ---- Helpers ----

        private static void AssertScalarRoundTrip(Type scalarType, object value, Action<object, object> assertEqual = null)
        {
            var part = new CoreXmlWcfSerializer.PartInfo("v", scalarType, 0, Ns, Ns);
            var serializer = new CoreXmlWcfSerializer("Op", Ns, false, new[] { part }, Array.Empty<CoreXmlWcfSerializer.PartInfo>(), false);
            string xml = SerializeBodyText(serializer, null, new[] { value });
            using var reader = CreateTextReaderAtElement(xml, "Op", Ns);
            object[] parameters = new object[1];
            serializer.DeserializeBody(reader, parameters);
            if (assertEqual != null)
            {
                assertEqual(value, parameters[0]);
            }
            else
            {
                Assert.Equal(value, parameters[0]);
            }
        }

        private static string SerializeBodyText(CoreXmlWcfSerializer serializer, object returnValue, object[] parameters)
        {
            using var ms = new MemoryStream();
            using (var writer = XmlDictionaryWriter.CreateTextWriter(ms))
            {
                writer.WriteStartElement("Body", "http://schemas.xmlsoap.org/soap/envelope/");
                serializer.SerializeBody(writer, returnValue, parameters);
                writer.WriteEndElement();
                writer.Flush();
            }
            return Encoding.UTF8.GetString(ms.ToArray());
        }

        private static XmlDictionaryReader CreateTextReaderAtRoot(string xml)
        {
            var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
            var reader = XmlDictionaryReader.CreateTextReader(stream, XmlDictionaryReaderQuotas.Max);
            while (reader.NodeType != XmlNodeType.Element)
            {
                reader.Read();
            }
            return reader;
        }

        private static XmlDictionaryReader CreateTextReaderAtElement(string xml, string localName, string ns)
        {
            var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
            var reader = XmlDictionaryReader.CreateTextReader(stream, XmlDictionaryReaderQuotas.Max);
            while (!reader.IsStartElement(localName, ns))
            {
                if (!reader.Read())
                {
                    throw new InvalidOperationException($"Element '{{{ns}}}{localName}' not found in '{xml}'.");
                }
            }
            return reader;
        }

        private static int GetHttpPort(IWebHost webHost)
        {
            foreach (string addr in webHost.ServerFeatures.Get<IServerAddressesFeature>().Addresses)
            {
                var uri = new Uri(addr);
                if (string.Equals(uri.Scheme, "http", StringComparison.Ordinal)) return uri.Port;
            }
            throw new NotSupportedException();
        }
    }
}
