// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
//
// Scalar wire semantics for the STX CoreWCF adapter, driven by independent oracles:
//   - StockOraclePins documents the BCL XmlSerializer behavior the adapter must match.
//     Reads go through property-holder types because top-level scalar deserialization
//     enforces the CLR type name as the root element; holders reproduce the part-shaped
//     context (named element + content) that WCF body parts and headers actually use.
//   - AdapterScalarConformance asserts the adapter produces and consumes exactly those
//     semantics through its public/internal surface (InternalsVisibleTo). Failures here
//     reproduce the review findings being fixed.
//
// Note: inside this namespace, unqualified XmlSerializer resolves to CoreXml's
// static serializer; the BCL oracle type is aliased explicitly below.

using System;
using System.IO;
using System.Text;
using System.Xml;
using Xunit;
using BclXmlSerializer = System.Xml.Serialization.XmlSerializer;

namespace CoreXml.CoreWCF.Tests
{
    // Holder types for stock reads (one member each, named element context).
    public class StringHolder { public string S { get; set; } }
    public class IntHolder { public int I { get; set; } }
    public class NullableIntHolder { public int? I { get; set; } }
    public class DateTimeHolder { public DateTime D { get; set; } }
    public class WireColorHolder { public WireColor E { get; set; } }
    public class CharHolder { public char C { get; set; } }

    public class StockOraclePins
    {
        private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";

        private static readonly string NilMemberXml =
            """<I xmlns:i="http://www.w3.org/2001/XMLSchema-instance" i:nil="true"/>""";

        // Deserializes through the holder and returns the single member's value (the
        // part-shaped semantics), not the holder instance.
        private static object ReadHolder(Type holderType, string memberXml)
        {
            string xml = "<" + holderType.Name + ">" + memberXml + "</" + holderType.Name + ">";
            object holder = new BclXmlSerializer(holderType).Deserialize(new StringReader(xml));
            System.Reflection.PropertyInfo[] properties = holderType.GetProperties();
            return properties.Length == 1 ? properties[0].GetValue(holder) : holder;
        }

        private static string SerializeNull(Type type)
        {
            var sw = new StringWriter();
            new BclXmlSerializer(type).Serialize(sw, null);
            return sw.ToString();
        }

        private static string SerializeValue(object value)
        {
            var sw = new StringWriter();
            new BclXmlSerializer(value.GetType()).Serialize(sw, value);
            return sw.ToString();
        }

        // O1: a null value serializes as an xsi:nil element with no text content.
        [Fact]
        public void NullSerializesAsNilElement()
        {
            foreach (Type t in new[] { typeof(string), typeof(int?), typeof(WireColor?) })
            {
                string xml = SerializeNull(t);
                var doc = new XmlDocument();
                doc.LoadXml(xml);
                Assert.Equal("true", doc.DocumentElement!.GetAttribute("nil", Xsi));
                Assert.Equal(string.Empty, doc.DocumentElement.InnerText);
            }
        }

        // O3: reading an xsi:nil member into a nullable gives null.
        [Fact]
        public void NilIntoNullableGivesNull() =>
            Assert.Null(ReadHolder(typeof(NullableIntHolder), NilMemberXml));


        // O2: reading an xsi:nil member into a non-nullable value type fails; the adapter's
        // shared nil semantics match this (InvalidOperationException through NilValue).
        [Fact]
        public void NilIntoNonNullableValueTypeThrows() =>
            Assert.Throws<InvalidOperationException>(() => ReadHolder(typeof(IntHolder), NilMemberXml));

        // O4: an empty (non-nil) member read into string yields the empty string; the
        // adapter's existing behavior already matches, so no special-casing is needed.
        [Fact]
        public void EmptyElementIntoStringGivesEmptyString() =>
            Assert.Equal(string.Empty, (string)ReadHolder(typeof(StringHolder), "<S/>"));

        // O5: DateTime reading preserves the round-trip kind semantics of XmlConvert.
        [Fact]
        public void DateTimeReadsMatchRoundtripKind()
        {
            foreach (string text in new[] { "2026-12-08T10:30:00Z", "2026-12-08T10:30:00+02:00", "2026-12-08T10:30:00" })
            {
                DateTime viaStock = (DateTime)ReadHolder(typeof(DateTimeHolder), "<D>" + text + "</D>");
                DateTime expected = XmlConvert.ToDateTime(text, XmlDateTimeSerializationMode.RoundtripKind);
                Assert.Equal(expected.Ticks, viaStock.Ticks);
                Assert.Equal(expected.Kind, viaStock.Kind);
            }
        }

        // O6: enum wire form is the member name.
        [Fact]
        public void EnumWritesMemberName() => Assert.Contains(">Red<", SerializeValue(WireColor.Red));

        // O6b: enum reads are exact, case-sensitive member names; lowercase and numeric
        // text both fail. The adapter's Enum.Parse path matches this.
        [Fact]
        public void EnumReadsExactMemberNamesOnly()
        {
            Assert.Equal(WireColor.Green, ReadHolder(typeof(WireColorHolder), "<E>Green</E>"));
            Assert.Throws<InvalidOperationException>(() => ReadHolder(typeof(WireColorHolder), "<E>red</E>"));
            Assert.Throws<InvalidOperationException>(() => ReadHolder(typeof(WireColorHolder), "<E>7</E>"));
        }

        // O7: char wire form is the decimal code point (BCL-compatible since the #253-era
        // change); padded text is accepted; out-of-range code points fail. The adapter's
        // code-point branch matches all three forms.
        [Fact]
        public void CharWireFormMatchesCodePointContract()
        {
            Assert.Contains("<char>65</char>", SerializeValue('A'));
            Assert.Equal('A', (char)ReadHolder(typeof(CharHolder), "<C>65</C>"));
            Assert.Equal('A', (char)ReadHolder(typeof(CharHolder), "<C> 65 </C>"));
            Assert.ThrowsAny<Exception>(() => ReadHolder(typeof(CharHolder), "<C>70000</C>"));
        }
    }

    public class AdapterScalarConformanceTests
    {
        private const string Ns = "http://tempuri.org/";
        private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";

        private static readonly string NilPartXml =
            """<n xmlns="http://tempuri.org/" xmlns:i="http://www.w3.org/2001/XMLSchema-instance" i:nil="true"/>""";

        // ---- Serialization conformance ----

        [Fact]
        public void NullStringPartSerializesAsNil()
        {
            string xml = SerializeSinglePart(typeof(string), null);
            var doc = new XmlDocument();
            doc.LoadXml(xml);
            XmlElement part = doc.DocumentElement!.FirstChild as XmlElement
                ?? throw new InvalidOperationException("The body must contain exactly one part element.");
            Assert.Equal("n", part.LocalName);
            Assert.Equal("true", part.GetAttribute("nil", Xsi));
            Assert.Equal(string.Empty, part.InnerText);
        }

        [Fact]
        public void UShortPartUsesPartNameAndBclText() =>
            Assert.Contains("""<n xmlns="http://tempuri.org/">42</n>""", SerializeSinglePart(typeof(ushort), (ushort)42));

        [Fact]
        public void UIntPartUsesPartName() => Assert.Contains(">4294967295<", SerializeSinglePart(typeof(uint), uint.MaxValue));

        [Fact]
        public void ULongPartUsesPartName() => Assert.Contains(">18446744073709551615<", SerializeSinglePart(typeof(ulong), ulong.MaxValue));

        [Fact]
        public void SBytePartUsesPartName() => Assert.Contains(">-128<", SerializeSinglePart(typeof(sbyte), sbyte.MinValue));

        [Fact]
        public void EnumPartWritesMemberName() => Assert.Contains(">Red<", SerializeSinglePart(typeof(WireColor), WireColor.Red));

        [Fact]
        public void CharPartWritesCodePoint() => Assert.Contains(">65<", SerializeSinglePart(typeof(char), 'A'));

        // ---- Deserialization conformance ----

        [Fact]
        public void NilRoundTripsThroughBodyAndHeaders()
        {
            // The write side emits xsi:nil for null scalars (stock wire form, oracle O1)
            // and the read side unbinds it back to null - body parts first.
            string bodyXml = SerializeSinglePart(typeof(string), null);
            var doc = new XmlDocument();
            doc.LoadXml(bodyXml);
            XmlElement part = doc.DocumentElement!.FirstChild as XmlElement
                ?? throw new InvalidOperationException("The body must contain exactly one part element.");
            object[] back = DeserializeParts(typeof(string), part.OuterXml);
            Assert.Null(back[0]);

            // Headers use the same shared semantics in both directions.
            var headerPart = new CoreXmlWcfSerializer.PartInfo("DevKey", typeof(string), 0, Ns, Ns);
            var serializer = new CoreXmlWcfSerializer(null, Ns, false, Array.Empty<CoreXmlWcfSerializer.PartInfo>(), new[] { headerPart }, false);
            var ms = new MemoryStream();
            using (var writer = XmlDictionaryWriter.CreateTextWriter(ms))
            {
                writer.WriteStartElement("Headers", Ns);
                serializer.SerializeHeaders(writer, new object[] { null });
                writer.WriteEndElement();
                writer.Flush();
            }
            string headersXml = Encoding.UTF8.GetString(ms.ToArray());
            var hdoc = new XmlDocument();
            hdoc.LoadXml(headersXml);
            XmlElement header = hdoc.DocumentElement!.FirstChild as XmlElement
                ?? throw new InvalidOperationException("The header container must contain one header.");
            Assert.Equal("true", header.GetAttribute("nil", Xsi));

            using XmlDictionaryReader headerReader = ReaderAtRoot(headersXml);
            object[] headersBack = serializer.DeserializeHeaders(headerReader);
            Assert.Null(headersBack[0]);
        }

        [Fact]
        public void NilStringPartDeserializesToNull()
        {
            object[] parameters = DeserializeParts(typeof(string), NilPartXml);
            Assert.Null(parameters[0]);
        }

        [Fact]
        public void NilNullableIntPartDeserializesToNull()
        {
            object[] parameters = DeserializeParts(typeof(int?), NilPartXml);
            Assert.Null(parameters[0]);
        }

        [Fact]
        public void NilComplexPartDeserializesToNull()
        {
            object[] parameters = DeserializeParts(typeof(SimpleComplex), NilPartXml);
            Assert.Null(parameters[0]);
        }

        [Fact]
        public void NilIntoNonNullableValueType_ThrowsLikeStock()
        {
            // Stock throws InvalidOperationException for nil into a non-nullable value type
            // (recorded oracle behavior; the reviewer probe confirmed the type as well).
            object[] parameters = new object[1];
            using XmlDictionaryReader reader = ReaderAtRoot(NilPartXml);
            var serializer = new CoreXmlWcfSerializer(null, Ns, false, new[] { Part(typeof(int), "n") }, Array.Empty<CoreXmlWcfSerializer.PartInfo>(), false);
            Assert.Throws<InvalidOperationException>(() => serializer.DeserializeBody(reader, parameters));
        }

        [Fact]
        public void DateTimePartPreservesRoundtripKind()
        {
            object[] parameters = DeserializeParts(typeof(DateTime), """<n xmlns="http://tempuri.org/">2026-12-08T10:30:00+02:00</n>""");
            DateTime expected = XmlConvert.ToDateTime("2026-12-08T10:30:00+02:00", XmlDateTimeSerializationMode.RoundtripKind);
            Assert.Equal(expected.Ticks, ((DateTime)parameters[0]!).Ticks);
            Assert.Equal(expected.Kind, ((DateTime)parameters[0]!).Kind);
        }

        [Fact]
        public void EnumPartRoundTripsByName()
        {
            object[] parameters = DeserializeParts(typeof(WireColor), """<n xmlns="http://tempuri.org/">Green</n>""");
            Assert.Equal(WireColor.Green, parameters[0]);
        }

        [Fact]
        public void CharPartRoundTripsByCodePoint()
        {
            object[] parameters = DeserializeParts(typeof(char), """<n xmlns="http://tempuri.org/">233</n>""");
            Assert.Equal('\u00e9', (char)parameters[0]!);
        }

        // ---- Reader advancement on an empty wrapper ----

        [Fact]
        public void CharPartReadsStockForms()
        {
            // Padded code points are accepted and out-of-range values fail, matching the
            // recorded stock behavior (StockOraclePins.CharWireForm_RecordsStockBehavior).
            Assert.Equal('\u00C9', (char)DeserializeParts(typeof(char), """<n xmlns="http://tempuri.org/"> 201 </n>""")[0]);
            Assert.ThrowsAny<Exception>(() => DeserializeParts(typeof(char), """<n xmlns="http://tempuri.org/">70000</n>"""));
        }

        [Fact]
        public void EnumReadsRejectNonMemberNameTextOnAdapterPath()
        {
            // Stock accepts exact member names only. Enum.Parse would wrongly accept numeric
            // text and comma-separated combinations, so the adapter matches member names
            // directly; these are the negative adapter-path assertions for that contract.
            foreach (string text in new[] { "7", "0", "red", "Red, Green", "Red,Blue" })
            {
                string captured = text;
                Assert.Throws<InvalidOperationException>(
                    () => DeserializeParts(typeof(WireColor), $"""<n xmlns="http://tempuri.org/">{captured}</n>"""));
            }

            // Positive control: the exact member name still reads.
            Assert.Equal(WireColor.Green, DeserializeParts(typeof(WireColor), """<n xmlns="http://tempuri.org/">Green</n>""")[0]);
        }
        // ---- Complex-body enum delegation (#365 item 5): once core is stock-strict, the
        // adapter's complex members inherit that strictness; these assertions pin it through
        // the real SerializeBody/DeserializeBody part path.

        [Fact]
        public void ComplexEnumMemberRoundTripsThroughAdapterBody()
        {
            string captured = SerializeSinglePart(typeof(EnumBodyHolder), new EnumBodyHolder { E = WireColor.Green });
            Assert.Contains(">Green<", captured);
            // True round-trip: extract the part element the adapter actually emitted (the capture context
            // wraps it in the SOAP body envelope) and deserialize THAT text.
            int start = captured.IndexOf("<n ", StringComparison.Ordinal);
            Assert.True(start >= 0, $"Captured opening part element not found in '{captured}'.");
            int end = captured.IndexOf("</n>", start, StringComparison.Ordinal);
            Assert.True(end > start, $"Captured closing part element not found in '{captured}'.");
            string emittedPart = captured.Substring(start, end + "</n>".Length - start);
            object[] parameters = DeserializeParts(typeof(EnumBodyHolder), emittedPart);
            Assert.Equal(WireColor.Green, ((EnumBodyHolder)parameters[0]).E);
        }

        [Fact]
        public void ComplexEnumMemberRejectsNonMemberNameText()
        {
            // Numeric and case-variant text inside a complex member delegate to the strict core codec.
            foreach (string text in new[] { "7", "green" })
                Assert.Throws<InvalidOperationException>(
                    () => DeserializeParts(typeof(EnumBodyHolder), $"""<n xmlns="http://tempuri.org/"><E>{text}</E></n>"""));
        }

        [Fact]
        public void UndefinedEnumValueInComplexMemberThrowsOnAdapterWrite()
        {
            var ex = Assert.Throws<InvalidOperationException>(
                () => SerializeSinglePart(typeof(EnumBodyHolder), new EnumBodyHolder { E = (WireColor)9 }));
            Assert.StartsWith("Instance validation error: '9' is not a valid value for", ex.Message);
        }

        [Fact]
        public void NilAcceptsSchemaBooleanLexicalForms()
        {
            // XML Schema booleans: "1" and whitespace-padded "true" are legal nil spellings;
            // stock unbinds them to null just like the canonical "true".
            Assert.Null(DeserializeParts(typeof(int?), """<n xmlns="http://tempuri.org/" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xsi:nil="1"/>""")[0]);
            Assert.Null(DeserializeParts(typeof(string), """<n xmlns="http://tempuri.org/" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xsi:nil=" true "/>""")[0]);

            // "false"/"0" are not nil: they unbind as ordinary (empty) content instead.
            Assert.Equal(string.Empty, DeserializeParts(typeof(string), """<n xmlns="http://tempuri.org/" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xsi:nil="0"/>""")[0]);
        }

        [Fact]
        public void EmptyWrapperDeserializeAdvancesReader()
        {
            using XmlDictionaryReader reader = ReaderAtRoot("""<Ping xmlns="http://tempuri.org/"/>""");
            var serializer = new CoreXmlWcfSerializer("Ping", Ns, false, Array.Empty<CoreXmlWcfSerializer.PartInfo>(), Array.Empty<CoreXmlWcfSerializer.PartInfo>(), false);
            object result = serializer.DeserializeBody(reader, Array.Empty<object>());
            Assert.Null(result);
            Assert.Equal(XmlNodeType.None, reader.NodeType);
        }

        // ---- Helpers (same wire-capture pattern as the interop layout tests) ----

        private static CoreXmlWcfSerializer.PartInfo Part(Type type, string name) => new(name, type, 0, Ns, Ns);

        private static string SerializeSinglePart(Type partType, object value)
        {
            var serializer = new CoreXmlWcfSerializer(null, Ns, false, new[] { Part(partType, "n") }, Array.Empty<CoreXmlWcfSerializer.PartInfo>(), false);
            var ms = new MemoryStream();
            using (var writer = XmlDictionaryWriter.CreateTextWriter(ms))
            {
                // WritePart writes raw part fragments, so the capture context must have an
                // open element - exactly like CoreWCF's SOAP body provides in production.
                writer.WriteStartElement("Body", "http://schemas.xmlsoap.org/soap/envelope/");
                serializer.SerializeBody(writer, null, new object[] { value });
                writer.WriteEndElement();
                writer.Flush();
            }
            return Encoding.UTF8.GetString(ms.ToArray());
        }

        private static object[] DeserializeParts(Type partType, string partXml)
        {
            var serializer = new CoreXmlWcfSerializer(null, Ns, false, new[] { Part(partType, "n") }, Array.Empty<CoreXmlWcfSerializer.PartInfo>(), false);
            object[] parameters = new object[1];
            using XmlDictionaryReader reader = ReaderAtRoot(partXml);
            serializer.DeserializeBody(reader, parameters);
            return parameters;
        }

        private static XmlDictionaryReader ReaderAtRoot(string xml)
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
