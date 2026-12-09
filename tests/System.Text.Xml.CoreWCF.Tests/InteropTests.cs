// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
//
// Round-trip interop tests for the standalone System.Text.Xml.CoreWCF adapter.
//
// Configuration (the endpoint that uses STX is the server):
//   - Server: official CoreWCF 1.9.2 + this adapter, opted in via [UseSystemTextXml].
//   - Client: standard System.ServiceModel NuGet client (BCL XmlSerializer).
//
// This is the "standard client -> adapter (STX) server" direction. The reverse
// configuration (adapter client -> stock server) is NOT exercised in this suite.
// Each test makes one call through the STX-serialized server and asserts the value
// matches what was sent.
using System;
using System.IO;
using System.Net;
using System.ServiceModel;
using System.Text;
using System.Xml;
using global::CoreWCF.Configuration;
using global::CoreWCF.Description;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace System.Text.Xml.CoreWCF.Tests
{
    public class SystemTextXmlCoreWcfInteropTests : IDisposable
    {
        private readonly IWebHost _host;
        private readonly ChannelFactory<Client.ITypeService> _bodyFactory;
        private readonly Client.ITypeService _bodyClient;
        private readonly ChannelFactory<Client.IHeaderService> _headerFactory;
        private readonly Client.IHeaderService _headerClient;

        public SystemTextXmlCoreWcfInteropTests()
        {
            _host = StartHost();
            _bodyFactory = CreateFactory<Client.ITypeService>($"/BasicWcfService/basichttp.svc");
            _bodyClient = _bodyFactory.CreateChannel();
            _headerFactory = CreateFactory<Client.IHeaderService>($"/HeaderService/header.svc");
            _headerClient = _headerFactory.CreateChannel();
        }

        public void Dispose()
        {
            _bodyFactory.Close();
            _headerFactory.Close();
            _host.Dispose();
            GC.SuppressFinalize(this);
        }

        // ---- Body round-trips: standard client -> adapter (STX) server ----
        [Fact] public void ByteRoundTrip()      => Assert.Equal((byte)7, _bodyClient.GetByte((byte)7));
        [Fact] public void ShortRoundTrip()     => Assert.Equal((short)321, _bodyClient.GetShort((short)321));
        [Fact] public void IntRoundTrip()       => Assert.Equal(42, _bodyClient.GetInt(42));
        [Fact] public void LongRoundTrip()      => Assert.Equal(1234567890L, _bodyClient.GetLong(1234567890L));
        [Fact] public void FloatRoundTrip()     => Assert.Equal(1.5f, _bodyClient.GetFloat(1.5f));
        [Fact] public void DoubleRoundTrip()    => Assert.Equal(2.75, _bodyClient.GetDouble(2.75));
        [Fact] public void DecimalRoundTrip()   => Assert.Equal(3.14159m, _bodyClient.GetDecimal(3.14159m));
        [Fact] public void StringRoundTrip()    => Assert.Equal("hello world", _bodyClient.GetString("hello world"));
        [Fact] public void WhitespaceStringRoundTrip()
        {
            // A whitespace-padded string: the STX inbound copier must preserve the leading and
            // trailing whitespace so the service receives the exact value.
            const string value = "  hello  ";
            Assert.Equal(value, _bodyClient.GetString(value));
        }
        [Fact] public void BoolRoundTrip()      => Assert.True(_bodyClient.GetBool(true));
        [Fact] public void DateTimeRoundTrip()  => Assert.Equal(new DateTime(2024, 1, 15, 10, 30, 0, DateTimeKind.Utc), _bodyClient.GetDateTime(new DateTime(2024, 1, 15, 10, 30, 0, DateTimeKind.Utc)));
        [Fact] public void TimeSpanRoundTrip()  => Assert.Equal(new TimeSpan(1, 2, 3, 4, 5, 6), _bodyClient.GetTimeSpan(new TimeSpan(1, 2, 3, 4, 5, 6)));

        [Fact] public void SimpleComplexRoundTrip()
        {
            var result = _bodyClient.GetSimple(new SimpleComplex { A = 3, B = "hi" });
            Assert.Equal(3, result.A);
            Assert.Equal("hi", result.B);
        }

        [Fact] public void AllPrimitivesRoundTrip()
        {
            var expected = BuildAllPrimitives();
            var result = _bodyClient.GetAllPrimitives(expected);
            Assert.Equal(expected.Byte, result.Byte);
            Assert.Equal(expected.Short, result.Short);
            Assert.Equal(expected.Int, result.Int);
            Assert.Equal(expected.Long, result.Long);
            Assert.Equal(expected.Float, result.Float);
            Assert.Equal(expected.Double, result.Double);
            Assert.Equal(expected.Decimal, result.Decimal);
            Assert.Equal(expected.String, result.String);
            Assert.Equal(expected.Bool, result.Bool);
            Assert.Equal(expected.DateTime, result.DateTime);
            Assert.Equal(expected.TimeSpan, result.TimeSpan);
        }

        [Fact] public void NestedComplexRoundTrip()
        {
            var expected = new NestedComplex { Inner = new SimpleComplex { A = 3, B = "hi" }, Label = "nested", Count = 7, Ratio = 1.25 };
            var result = _bodyClient.GetNested(expected);
            Assert.Equal(expected.Inner.A, result.Inner.A);
            Assert.Equal(expected.Inner.B, result.Inner.B);
            Assert.Equal(expected.Label, result.Label);
            Assert.Equal(expected.Count, result.Count);
            Assert.Equal(expected.Ratio, result.Ratio);
        }

        [Fact] public void CombinedParamsRoundTrip()
        {
            Assert.Equal("3hi5", _bodyClient.GetCombined(new SimpleComplex { A = 3, B = "hi" }, 5));
        }

        // ---- Scalar wire-format regressions (stock-oracle-aligned) ----
        [Fact] public void PingRoundTrip() => Assert.Equal("pong", _bodyClient.Ping());
        [Fact] public void CharRoundTrip() => Assert.Equal('\u00C9', _bodyClient.GetChar('\u00C9'));
        [Fact] public void UShortRoundTrip() => Assert.Equal(ushort.MaxValue, _bodyClient.GetUShort(ushort.MaxValue));
        [Fact] public void UIntRoundTrip() => Assert.Equal(uint.MaxValue, _bodyClient.GetUInt(uint.MaxValue));
        [Fact] public void ULongRoundTrip() => Assert.Equal(ulong.MaxValue, _bodyClient.GetULong(ulong.MaxValue));
        [Fact] public void SByteRoundTrip() => Assert.Equal(sbyte.MinValue, _bodyClient.GetSByte(sbyte.MinValue));
        [Fact] public void EnumRoundTrip() => Assert.Equal(WireColor.Green, _bodyClient.GetColor(WireColor.Green));
        [Fact] public void NullableIntRoundTripWithValue() => Assert.Equal(7, _bodyClient.GetNullableInt(7));

        [Fact] public void NullableIntRoundTripWithNull() => Assert.Null(_bodyClient.GetNullableInt(null));

        [Fact] public void NullStringPartArrivesAsStockEmptyElement()
        {
            // CoreWCF's parameter writer emits an empty element (not xsi:nil) for a null
            // string, and the stock-compatible unbinding of an empty element into string is
            // "" (stock oracle O4). Nil handling - for when nil IS present on the wire (typed
            // messages, hand-built clients) - is pinned by NilRoundTripsThroughBodyAndHeaders.
            Assert.Equal(string.Empty, _bodyClient.GetString(null));
        }

        [Fact] public void NullHeaderArrivesAsStockEmptyElement()
        {
            // Same stock-compatible shape as the body case above for headers.
            var req = new Client.HeaderRequest { Text = "hello", APIKey = null };
            var resp = _headerClient.EchoHeader(req);
            Assert.Equal("hello", resp.Text);
            Assert.Equal(string.Empty, resp.EchoKey);
        }

        [Fact] public void OffsetDateTimeRoundTripsPreservingInstant()
        {
            // Regression (finding #8): offset-bearing values previously passed through Utc
            // conversion mode; RoundtripKind must preserve the instant exactly.
            DateTime sent = XmlConvert.ToDateTime("2026-12-08T10:30:00+02:00", XmlDateTimeSerializationMode.RoundtripKind);
            DateTime received = _bodyClient.GetDateTime(sent);
            Assert.Equal(sent.Ticks, received.Ticks);
        }

        [Fact] public async System.Threading.Tasks.Task TaskOperationHostStartsAndRoundTrips()
        {
            // Regression (finding #5): a TAP operation carries [XmlSerializerFormat] on its
            // TaskMethod (SyncMethod is null); format discovery must inspect all method shapes.
            IWebHost taskHost = null;
            try
            {
                taskHost = new WebHostBuilder()
                    .UseKestrel(options => options.Listen(IPAddress.Loopback, 0))
                    .UseStartup<TaskStartup>()
                    .Build();
                taskHost.Start();

                using (ChannelFactory<TaskClient.ITaskService> factory = CreateFactory<TaskClient.ITaskService>("/TaskService/task.svc", taskHost))
                {
                    TaskClient.ITaskService client = factory.CreateChannel();
                    Assert.Equal(84, await client.GetIntAsync(42));
                }
            }
            finally
            {
                taskHost?.Dispose();
            }
        }

        // ---- Header round-trip: standard client -> adapter (STX) server ----
        // Regression test for reading received headers via headers.GetReaderAtHeader(i)
        // (the received header is a MessageHeaderInfo, not a MessageHeader).
        [Fact] public void HeaderRoundTrip_EchoKey()
        {
            var req = new Client.HeaderRequest { Text = "hello", APIKey = "secret" };
            var resp = _headerClient.EchoHeader(req);
            Assert.Equal("hello", resp.Text);
            Assert.Equal("secret", resp.EchoKey);
        }

        // ---- Unsupported layouts: the adapter reports them, it does not silently drop ----
        // Each test builds an OperationDescription with an unsupported layout and verifies
        // the adapter's Validate rejects it with NotSupportedException. The adapter only
        // supports single body parts and headers with default settings.
        [Fact] public void UnsupportedHeaderSettingIsRejected()
        {
            var behavior = new UseSystemTextXmlAttribute();
            var operationDescription = BuildOperationWithMustUnderstandHeader();
            Assert.Throws<NotSupportedException>(() => behavior.Validate(operationDescription));
        }

        // Builds an operation whose request header carries whatever non-default setting the
        // caller configures; the adapter must reject all of them (Relay/Actor included).
        private static OperationDescription BuildOperationWithNonDefaultHeader(Action<MessageHeaderDescription> configure)
        {
            var contract = new ContractDescription("IHeaderService", "http://tempuri.org/");
            contract.ContractType = typeof(Server.IHeaderService);

            var operationDescription = new OperationDescription("EchoHeader", contract);
            var message = new MessageDescription("http://tempuri.org/EchoHeader", MessageDirection.Input);
            var header = new MessageHeaderDescription("DevKey", "http://EchoNamespace.org/Echo");
            configure(header);
            message.Headers.Add(header);
            operationDescription.Messages.Add(message);
            return operationDescription;
        }

        [Fact] public void RelayHeaderSettingIsRejected() =>
            Assert.Throws<NotSupportedException>(() => new UseSystemTextXmlAttribute().Validate(BuildOperationWithNonDefaultHeader(h => h.Relay = true)));

        [Fact] public void ActorHeaderSettingIsRejected() =>
            Assert.Throws<NotSupportedException>(() => new UseSystemTextXmlAttribute().Validate(BuildOperationWithNonDefaultHeader(h => h.Actor = "act")));

        [Fact] public void RepeatedBodyPartIsRejected()
        {
            var behavior = new UseSystemTextXmlAttribute();
            var operationDescription = BuildOperationWithRepeatedBodyPart();
            Assert.Throws<NotSupportedException>(() => behavior.Validate(operationDescription));
        }

        [Fact] public void CharBodyPartIsAccepted()
        {
            // Since the BCL code-point char change, STX and BCL write char with the same
            // wire form, so the adapter accepts (and round-trips) char body parts.
            var behavior = new UseSystemTextXmlAttribute();
            var operationDescription = BuildOperationWithCharBodyPart();
            behavior.Validate(operationDescription);
        }

        [Fact] public void RepeatedHeaderIsRejected()
        {
            var behavior = new UseSystemTextXmlAttribute();
            var operationDescription = BuildOperationWithRepeatedHeader();
            Assert.Throws<NotSupportedException>(() => behavior.Validate(operationDescription));
        }

        [Fact] public void CharHeaderIsAccepted()
        {
            var behavior = new UseSystemTextXmlAttribute();
            var operationDescription = BuildOperationWithCharHeader();
            behavior.Validate(operationDescription);
        }

        [Fact] public void EncodedOperationIsRejected()
        {
            // The encoded use is exposed by the attribute's surface but not implemented, so
            // validation must reject it at host start rather than silently mis-serializing.
            var behavior = new UseSystemTextXmlAttribute();
            var operationDescription = BuildEncodedOperation();
            NotSupportedException ex = Assert.Throws<NotSupportedException>(() => behavior.Validate(operationDescription));
            Assert.Contains("encoded", ex.Message);
        }

        // ---- Adapter activity: proves CoreWCF discovers and applies the adapter ----
        // The adapter is an IOperationBehavior discovered on the operation method. A service
        // whose header has a non-default MustUnderstand setting is rejected by the adapter's
        // Validate at host start. If the adapter were not active, the stock formatter would
        // process the header and no exception would be thrown. This is the only test in this
        // suite that proves the adapter is actually applied by CoreWCF.
        [Fact] public void AdapterIsAppliedByCoreWcf()
        {
            var host = new WebHostBuilder()
                .UseKestrel(options => options.Listen(IPAddress.Loopback, 0))
                .UseStartup<BadHeaderStartup>()
                .Build();
            try
            {
                Assert.Throws<NotSupportedException>(() => host.Start());
            }
            finally
            {
                host.Dispose();
            }
        }

        // Per-operation formatter selection: one operation is opted into the STX adapter
        // ([UseSystemTextXml]) and one is left on the stock formatter. This asserts the
        // formatter the adapter assigned on the running dispatch operations (it fails if the
        // dispatch.Formatter assignment is removed, or if the opt-in leaks to the stock
        // operation) and then calls both operations through the standard WCF client.
        [Fact] public void FormatterSelectedPerOperation()
        {
            UseSystemTextXmlAttribute.ClearConfiguredOperations();

            var host = new WebHostBuilder()
                .UseKestrel(options => options.Listen(IPAddress.Loopback, 0))
                .UseStartup<MixedStartup>()
                .Build();
            try
            {
                host.Start();

                var configured = UseSystemTextXmlAttribute.ConfiguredOperations;

                // The adapter configures exactly the opted-in operation; the stock operation
                // is not in the list, so the opt-in did not leak onto it.
                Assert.True(configured.Count == 1,
                    "Only the opted-in operation should be configured by the adapter (no leak to the stock operation).");

                // The configured operation is the opted-in one and uses the STX formatter.
                var dispatch = configured[0];
                Assert.True(dispatch.Action.Contains("GetOptedIn"),
                    "The configured operation should be the opted-in one (GetOptedIn).");
                Assert.True(dispatch.Formatter is StxOperationFormatter,
                    "The opted-in operation must use the STX formatter.");

                // Call both operations through the standard WCF client and verify the values.
                var port = GetHttpPort(host);
                var factory = new ChannelFactory<Client.IMixedService>(
                    new BasicHttpBinding(),
                    new EndpointAddress(new Uri($"http://localhost:{port}/Mixed/mixed.svc")));
                factory.Open();
                try
                {
                    var client = factory.CreateChannel();
                    Assert.Equal(42, client.GetOptedIn(42)); // routed through the STX adapter
                    Assert.Equal(7, client.GetStock(7));     // routed through the stock formatter
                }
                finally
                {
                    factory.Close();
                }
            }
            finally
            {
                host.Dispose();
            }
        }

        private static AllPrimitives BuildAllPrimitives()
        {
            return new AllPrimitives
            {
                Byte = 200, Short = 321, Int = 42, Long = 1234567890L, Float = 1.5f, Double = 2.75,
                Decimal = 3.14159m, String = "hello world", Bool = true,
                DateTime = new DateTime(2024, 1, 15, 10, 30, 0, DateTimeKind.Utc), TimeSpan = new TimeSpan(1, 2, 3, 4, 5, 6)
            };
        }

        // Builds an OperationDescription whose request message carries a header with a
        // non-default MustUnderstand setting. The adapter must reject it (NotSupportedException)
        // instead of silently dropping the setting.
        private static OperationDescription BuildOperationWithMustUnderstandHeader()
        {
            var contract = new ContractDescription("IHeaderService", "http://tempuri.org/");
            contract.ContractType = typeof(Server.IHeaderService);

            var operationDescription = new OperationDescription("EchoHeader", contract);
            var message = new MessageDescription("http://tempuri.org/EchoHeader", MessageDirection.Input);
            message.Headers.Add(new MessageHeaderDescription("DevKey", "http://EchoNamespace.org/Echo")
            {
                MustUnderstand = true
            });
            operationDescription.Messages.Add(message);
            return operationDescription;
        }

        // Builds an OperationDescription whose request message carries a repeated (collection)
        // body part. The adapter must reject it.
        private static OperationDescription BuildOperationWithRepeatedBodyPart()
        {
            var contract = new ContractDescription("ITypeService", "http://tempuri.org/");
            contract.ContractType = typeof(Server.ITypeService);

            var operationDescription = new OperationDescription("GetList", contract);
            var message = new MessageDescription("http://tempuri.org/GetList", MessageDirection.Input);
            message.Body.WrapperName = "GetList";
            message.Body.WrapperNamespace = "http://tempuri.org/";
            message.Body.Parts.Add(new MessagePartDescription("items", "http://tempuri.org/")
            {
                Type = typeof(int[]),
                Multiple = true,
                Index = 0
            });
            operationDescription.Messages.Add(message);
            return operationDescription;
        }

        // Builds an OperationDescription whose request message carries a char body part.
        // The adapter accepts it: BCL and STX now agree on the code-point char wire form.
        private static OperationDescription BuildOperationWithCharBodyPart()
        {
            var contract = new ContractDescription("ITypeService", "http://tempuri.org/");
            contract.ContractType = typeof(Server.ITypeService);

            var operationDescription = new OperationDescription("GetChar", contract);
            var message = new MessageDescription("http://tempuri.org/GetChar", MessageDirection.Input);
            message.Body.WrapperName = "GetChar";
            message.Body.WrapperNamespace = "http://tempuri.org/";
            message.Body.Parts.Add(new MessagePartDescription("c", "http://tempuri.org/")
            {
                Type = typeof(char),
                Index = 0
            });
            operationDescription.Messages.Add(message);
            return operationDescription;
        }

        // Builds an OperationDescription whose request message carries a repeated header.
        // The adapter must reject it.
        private static OperationDescription BuildOperationWithRepeatedHeader()
        {
            var contract = new ContractDescription("IHeaderService", "http://tempuri.org/");
            contract.ContractType = typeof(Server.IHeaderService);

            var operationDescription = new OperationDescription("EchoHeader", contract);
            var message = new MessageDescription("http://tempuri.org/EchoHeader", MessageDirection.Input);
            message.Headers.Add(new MessageHeaderDescription("DevKey", "http://EchoNamespace.org/Echo")
            {
                Multiple = true
            });
            operationDescription.Messages.Add(message);
            return operationDescription;
        }

        // Builds an OperationDescription whose request message carries a char header.
        // The adapter accepts it: BCL and STX now agree on the code-point char wire form.
        private static OperationDescription BuildOperationWithCharHeader()
        {
            var contract = new ContractDescription("IHeaderService", "http://tempuri.org/");
            contract.ContractType = typeof(Server.IHeaderService);

            var operationDescription = new OperationDescription("EchoHeader", contract);
            var message = new MessageDescription("http://tempuri.org/EchoHeader", MessageDirection.Input);
            message.Headers.Add(new MessageHeaderDescription("DevKey", "http://EchoNamespace.org/Echo")
            {
                Type = typeof(char)
            });
            operationDescription.Messages.Add(message);
            return operationDescription;
        }

        // Builds an OperationDescription whose contract declares the encoded use. The
        // adapter does not implement encoding contributions, so validation must reject it.
        private static OperationDescription BuildEncodedOperation()
        {
            var contract = new ContractDescription("IEncodedService", "http://tempuri.org/");
            contract.ContractType = typeof(EncodedContracts.IEncodedService);

            var operationDescription = new OperationDescription("Echo", contract);
            var message = new MessageDescription("http://tempuri.org/Echo", MessageDirection.Input);
            operationDescription.Messages.Add(message);
            return operationDescription;
        }

        private ChannelFactory<T> CreateFactory<T>(string path, IWebHost host = null) where T : class
        {
            var binding = new BasicHttpBinding();
            var factory = new ChannelFactory<T>(binding, new EndpointAddress(new Uri($"http://localhost:{GetHttpPort(host ?? _host)}{path}")));
            factory.Open();
            return factory;
        }

        // Mirrors UnitTests.Common's GetHttpPort (not referenced here - it is multi-TFM
        // and not buildable on this branch).
        private static int GetHttpPort(IWebHost webHost)
        {
            var uri = webHost.ServerFeatures.Get<IServerAddressesFeature>().Addresses
                .Select(a => new Uri(a))
                .FirstOrDefault(u => string.Equals(u.Scheme, "http", StringComparison.Ordinal));
            return uri?.Port ?? throw new NotSupportedException();
        }

        private static IWebHost StartHost()
        {
            var host = new WebHostBuilder()
                .UseKestrel(options => options.Listen(IPAddress.Loopback, 0))
                .UseStartup<Startup>()
                .Build();
            host.Start();
            return host;
        }
    }
}

namespace System.Text.Xml.CoreWCF.Tests
{
    // Wire-level tests for the adapter's body layout and inbound XML copier. These
    // exercise StxXmlSerializer directly so the exact output is asserted, independent of
    // how CoreWCF happens to build the message descriptions.
    public class StxXmlSerializerLayoutTests
    {
        // The wrapper is only written when the message declares one (WrapperName). When
        // there is no wrapper the body parts are written at the top level.
        [Fact] public void UnwrappedMessageHasNoWrapper()
        {
            var part = new StxXmlSerializer.PartInfo("n", typeof(int), 0, "http://tempuri.org/", "http://tempuri.org/");
            var serializer = new StxXmlSerializer(null, "http://tempuri.org/", false, new[] { part }, Array.Empty<StxXmlSerializer.PartInfo>(), false);

            var ms = new MemoryStream();
            string xml;
            using (var writer = XmlDictionaryWriter.CreateTextWriter(ms))
            {
                writer.WriteStartElement("Body", "http://schemas.xmlsoap.org/soap/envelope/");
                serializer.SerializeBody(writer, null, new object[] { 42 });
                writer.WriteEndElement();
                writer.Flush();
                ms.Position = 0;
                xml = new StreamReader(ms).ReadToEnd();
            }

            Assert.False(xml.Contains("GetInt"), "An unwrapped message must not contain a wrapper element.");
            Assert.True(xml.Contains("<n xmlns=\"http://tempuri.org/\">42</n>"), "The body part must be written.");
        }

        // A body part keeps its own namespace even when it differs from the wrapper's
        // namespace; the part is not forced into the wrapper namespace.
        [Fact] public void PartUsesOwnNamespace()
        {
            var part = new StxXmlSerializer.PartInfo("n", typeof(int), 0, "http://other.org/", "http://other.org/");
            var serializer = new StxXmlSerializer("GetInt", "http://tempuri.org/", false, new[] { part }, Array.Empty<StxXmlSerializer.PartInfo>(), false);

            var ms = new MemoryStream();
            string xml;
            using (var writer = XmlDictionaryWriter.CreateTextWriter(ms))
            {
                writer.WriteStartElement("Body", "http://schemas.xmlsoap.org/soap/envelope/");
                serializer.SerializeBody(writer, null, new object[] { 42 });
                writer.WriteEndElement();
                writer.Flush();
                ms.Position = 0;
                xml = new StreamReader(ms).ReadToEnd();
            }

            // The wrapper is in the contract namespace; the part carries its own namespace.
            Assert.True(xml.Contains("<GetInt xmlns=\"http://tempuri.org/\">"), "The wrapper must use its own namespace.");
            Assert.True(xml.Contains("<n xmlns=\"http://other.org/\">42</n>"), "The part must use its own namespace.");
        }

        // Inbound: a body part whose element name does not match the declared part is
        // rejected instead of being deserialized into the wrong part.
        [Fact] public void InboundMisnamedScalarPartIsRejected()
        {
            var part = new StxXmlSerializer.PartInfo("n", typeof(int), 0, "http://tempuri.org/", "http://tempuri.org/");
            var serializer = new StxXmlSerializer("GetInt", "http://tempuri.org/", false, new[] { part }, Array.Empty<StxXmlSerializer.PartInfo>(), false);

            const string xml = "<GetInt xmlns=\"http://tempuri.org/\"><wrong>42</wrong></GetInt>";
            using (var reader = CreateReaderAtRoot(xml))
            {
                Assert.Throws<XmlException>(() => serializer.DeserializeBody(reader, new object[1]));
            }
        }

        // Inbound: the XML copier preserves the attribute's namespace. A prefix-only copy
        // (without the namespace URI) would drop the namespace.
        [Fact] public void InboundCopierPreservesAttributeNamespace()
        {
            const string xml = "<n xmlns:foo=\"http://example.com/\" foo:attr=\"value\">42</n>";
            using (var reader = CreateReaderAtRoot(xml))
            {
                var copied = StxXmlSerializer.ReadElementToString(reader);
                var doc = new XmlDocument();
                doc.Load(new StringReader(copied));
                bool preserved = false;
                foreach (XmlAttribute a in doc.DocumentElement.Attributes)
                {
                    if (string.Equals(a.LocalName, "attr", StringComparison.Ordinal) && string.Equals(a.NamespaceURI, "http://example.com/", StringComparison.Ordinal) && string.Equals(a.Value, "value", StringComparison.Ordinal))
                    {
                        preserved = true;
                        break;
                    }
                }
                Assert.True(preserved, "The attribute's namespace must be preserved by the copier.");
            }
        }

        // Inbound: the XML copier preserves CDATA text content.
        [Fact] public void InboundCopierPreservesContent()
        {
            const string xml = "<n><![CDATA[<hello>]]></n>";
            using (var reader = CreateReaderAtRoot(xml))
            {
                var copied = StxXmlSerializer.ReadElementToString(reader);
                var doc = new XmlDocument();
                doc.Load(new StringReader(copied));
                Assert.Equal("<hello>", doc.DocumentElement.InnerText);
            }
        }

        // Inbound: the XML copier preserves whitespace text, including the xml:space="preserve"
        // case (a SignificantWhitespace node) and plain whitespace (a Whitespace node), so a
        // whitespace-only or whitespace-padded string value is not truncated by the copy.
        [Fact] public void InboundCopierPreservesWhitespace()
        {
            Assert.True("<n xml:space=\"preserve\">   </n>".Equals(StxXmlSerializer.ReadElementToString(CreateReaderAtRoot("<n xml:space=\"preserve\">   </n>")), StringComparison.Ordinal),
                "The copier must preserve xml:space=\"preserve\" whitespace content.");
            Assert.True("<n>   </n>".Equals(StxXmlSerializer.ReadElementToString(CreateReaderAtRoot("<n>   </n>")), StringComparison.Ordinal),
                "The copier must preserve plain whitespace content.");
            Assert.True("<n>  hello  </n>".Equals(StxXmlSerializer.ReadElementToString(CreateReaderAtRoot("<n>  hello  </n>")), StringComparison.Ordinal),
                "The copier must preserve leading and trailing whitespace around content.");
        }

        // Outbound/inbound fidelity through the adapter's rebuilt part options: lifecycle
        // callbacks declared by the contract type must survive the namespace rebuild in
        // CreatePartOptions (finding #7 regression - the legacy 5-arg metadata dropped them).
        [Fact] public void ComplexPartPreservesLifecycleCallbacks()
        {
            LifecycleComplex.CallbackTotal = 0;
            var part = new StxXmlSerializer.PartInfo("c", typeof(LifecycleComplex), 0, "http://tempuri.org/", "http://tempuri.org/");
            var serializer = new StxXmlSerializer(null, "http://tempuri.org/", false, new[] { part }, Array.Empty<StxXmlSerializer.PartInfo>(), false);

            var ms = new MemoryStream();
            string xml;
            using (var writer = XmlDictionaryWriter.CreateTextWriter(ms))
            {
                writer.WriteStartElement("Body", "http://schemas.xmlsoap.org/soap/envelope/");
                serializer.SerializeBody(writer, null, new object[] { new LifecycleComplex { Value = 7 } });
                writer.WriteEndElement();
                writer.Flush();
                ms.Position = 0;
                xml = new StreamReader(ms).ReadToEnd();
            }
            Assert.Equal(2, LifecycleComplex.CallbackTotal); // OnSerializing + OnSerialized ran.

            var doc = new XmlDocument();
            doc.LoadXml(xml);
            XmlElement partElement = doc.DocumentElement!.FirstChild as XmlElement
                ?? throw new InvalidOperationException("The body must contain the complex part.");
            Assert.Contains(">7<", partElement.OuterXml);

            using (XmlDictionaryReader reader = CreateReaderAtRoot(partElement.OuterXml))
            {
                object[] parameters = new object[1];
                serializer.DeserializeBody(reader, parameters);
                var value = (LifecycleComplex)parameters[0];
                Assert.Equal(7, value.Value);
            }
            Assert.Equal(4, LifecycleComplex.CallbackTotal); // + OnDeserializing + OnDeserialized.
        }

        // Finding #7 second leg: the creator plan must survive the metadata rebuild - a
        // parameterized constructor with member-matching parameters binds on read.
        [Fact] public void ComplexPartPreservesCreatorPlan()
        {
            var part = new StxXmlSerializer.PartInfo("c", typeof(CtorComplex), 0, "http://tempuri.org/", "http://tempuri.org/");
            var serializer = new StxXmlSerializer(null, "http://tempuri.org/", false, new[] { part }, Array.Empty<StxXmlSerializer.PartInfo>(), false);
            var ms = new MemoryStream();
            string xml;
            using (var writer = XmlDictionaryWriter.CreateTextWriter(ms))
            {
                writer.WriteStartElement("Body", "http://schemas.xmlsoap.org/soap/envelope/");
                serializer.SerializeBody(writer, null, new object[] { new CtorComplex(7, "x") });
                writer.WriteEndElement();
                writer.Flush();
                ms.Position = 0;
                xml = new StreamReader(ms).ReadToEnd();
            }

            var doc = new XmlDocument();
            doc.LoadXml(xml);
            XmlElement partElement = doc.DocumentElement!.FirstChild as XmlElement
                ?? throw new InvalidOperationException("The body must contain the complex part.");

            using (XmlDictionaryReader reader = CreateReaderAtRoot(partElement.OuterXml))
            {
                object[] parameters = new object[1];
                serializer.DeserializeBody(reader, parameters);
                var value = (CtorComplex)parameters[0];
                Assert.Equal(7, value.Known);
                Assert.Equal("x", value.Label);
            }
        }

        // Finding #7 third leg: type-level XmlUnmappedMemberHandling policies must survive the
        // metadata rebuild. The engine default is lenient, so the discriminating pair is an
        // explicitly Skip-typed reader (ignores unknown members) against a Disallow-typed one
        // (rejects them); if the rebuild dropped the attributes, Disallow would go silent.
        [Fact] public void ComplexPartPreservesUnmappedPolicy()
        {
            const string withUnknown = """<c xmlns="http://tempuri.org/"><Known>7</Known><Extra>x</Extra></c>""";

            var lenientPart = new StxXmlSerializer.PartInfo("c", typeof(LenientComplex), 0, "http://tempuri.org/", "http://tempuri.org/");
            var lenient = new StxXmlSerializer(null, "http://tempuri.org/", false, new[] { lenientPart }, Array.Empty<StxXmlSerializer.PartInfo>(), false);
            using (XmlDictionaryReader reader = CreateReaderAtRoot(withUnknown))
            {
                object[] parameters = new object[1];
                lenient.DeserializeBody(reader, parameters);
                Assert.Equal(7, ((LenientComplex)parameters[0]).Known);
            }

            var strictPart = new StxXmlSerializer.PartInfo("c", typeof(StrictComplex), 0, "http://tempuri.org/", "http://tempuri.org/");
            var strict = new StxXmlSerializer(null, "http://tempuri.org/", false, new[] { strictPart }, Array.Empty<StxXmlSerializer.PartInfo>(), false);
            using (XmlDictionaryReader reader = CreateReaderAtRoot(withUnknown))
            {
                object[] parameters = new object[1];
                Assert.ThrowsAny<Exception>(() => strict.DeserializeBody(reader, parameters));
            }
        }

        // Finding #4 regression: re-emitting a header must carry the element's own attributes -
        // xsi:nil marks a null value and namespaced attributes survive prefix rebinding.
        [Fact] public void HeaderReEmitPreservesElementAttributes()
        {
            var doc = new XmlDocument();
            doc.LoadXml("""<DevKey xmlns="http://tempuri.org/" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xmlns:a="http://contoso.org/a" xsi:nil="true" a:Tag="v"/>""");
            var header = new XmlElementHeader(doc.DocumentElement!, false, null, false);

            var ms = new MemoryStream();
            string emitted;
            using (XmlDictionaryWriter writer = XmlDictionaryWriter.CreateTextWriter(ms))
            {
                header.WriteHeader(writer, global::CoreWCF.Channels.MessageVersion.Soap11);
                writer.Flush();
                // Capture inside the using: disposing the writer closes the stream.
                ms.Position = 0;
                emitted = new StreamReader(ms).ReadToEnd();
            }

            var outDoc = new XmlDocument();
            outDoc.LoadXml($"<H xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xmlns:a=\"http://contoso.org/a\">{emitted}</H>");
            bool sawNil = false, sawTag = false;
            foreach (XmlAttribute attribute in outDoc.SelectNodes("//*/@*")!)
            {
                if (string.Equals(attribute.LocalName, "nil", StringComparison.Ordinal) && string.Equals(attribute.NamespaceURI, "http://www.w3.org/2001/XMLSchema-instance", StringComparison.Ordinal) && string.Equals(attribute.Value, "true", StringComparison.Ordinal))
                {
                    sawNil = true;
                }
                if (string.Equals(attribute.LocalName, "Tag", StringComparison.Ordinal) && string.Equals(attribute.NamespaceURI, "http://contoso.org/a", StringComparison.Ordinal) && string.Equals(attribute.Value, "v", StringComparison.Ordinal))
                {
                    sawTag = true;
                }
            }
            Assert.True(sawNil, "The re-emitted header lost xsi:nil.");
            Assert.True(sawTag, "The re-emitted header lost the namespaced attribute.");
        }

        private static XmlDictionaryReader CreateReaderAtRoot(string xml)
        {
            var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
            var reader = XmlDictionaryReader.CreateTextReader(stream, new XmlDictionaryReaderQuotas());
            while (reader.NodeType != XmlNodeType.Element)
            {
                reader.Read();
            }
            return reader;
        }
    }
}

namespace System.Text.Xml.CoreWCF.Tests
{
    // ASP.NET Core host wiring the CoreWCF service model. The adapter is opted in on each
    // operation method via [UseSystemTextXml].
    internal sealed class Startup
    {
        public void ConfigureServices(IServiceCollection services)
        {
            services.AddServiceModelServices();
        }

        public void Configure(IApplicationBuilder app)
        {
            app.UseServiceModel(builder =>
            {
                builder.AddService<Server.StxTypeService>();
                builder.AddServiceEndpoint<Server.StxTypeService, Server.ITypeService>(
                    new global::CoreWCF.BasicHttpBinding(), "/BasicWcfService/basichttp.svc");
                builder.AddService<Server.StxHeaderService>();
                builder.AddServiceEndpoint<Server.StxHeaderService, Server.IHeaderService>(
                    new global::CoreWCF.BasicHttpBinding(), "/HeaderService/header.svc");
            });
        }
    }

    // Host for the AdapterIsAppliedByCoreWcf test. Registers a service with a non-default
    // header setting; the adapter (if active) rejects it at host start.
    internal sealed class BadHeaderStartup
    {
        public void ConfigureServices(IServiceCollection services)
        {
            services.AddServiceModelServices();
        }

        public void Configure(IApplicationBuilder app)
        {
            app.UseServiceModel(builder =>
            {
                builder.AddService<Server.StxBadHeaderService>();
                builder.AddServiceEndpoint<Server.StxBadHeaderService, Server.IBadHeaderService>(
                    new global::CoreWCF.BasicHttpBinding(), "/BadHeaderService/badhttp.svc");
            });
        }
    }

    // Host for the FormatterSelectedPerOperation test. Registers a service with one operation
    // opted into the STX adapter and one left on the stock formatter.
    internal sealed class MixedStartup
    {
        public void ConfigureServices(IServiceCollection services)
        {
            services.AddServiceModelServices();
        }

        public void Configure(IApplicationBuilder app)
        {
            app.UseServiceModel(builder =>
            {
                builder.AddService<Server.MixedService>();
                builder.AddServiceEndpoint<Server.MixedService, Server.IMixedService>(
                    new global::CoreWCF.BasicHttpBinding(), "/Mixed/mixed.svc");
            });
        }
    }

    // Host for the TaskOperationHostStartsAndRoundTrips test. The service's only operation
    // is TAP; [XmlSerializerFormat] sits on the method (TaskMethod), not the contract.
    internal sealed class TaskStartup
    {
        public void ConfigureServices(IServiceCollection services)
        {
            services.AddServiceModelServices();
        }

        public void Configure(IApplicationBuilder app)
        {
            app.UseServiceModel(builder =>
            {
                builder.AddService<TaskServer.StxTaskService>();
                builder.AddServiceEndpoint<TaskServer.StxTaskService, TaskServer.ITaskService>(
                    new global::CoreWCF.BasicHttpBinding(), "/TaskService/task.svc");
            });
        }
    }
}
