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
using BclXmlSerializer = System.Xml.Serialization.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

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
        [Test]
        public void NullSerializesAsNilElement()
        {
            foreach (Type t in new[] { typeof(string), typeof(int?), typeof(WireColor?) })
            {
                string xml = SerializeNull(t);
                var doc = new XmlDocument();
                doc.LoadXml(xml);
                doc.DocumentElement!.GetAttribute("nil", Xsi).ShouldBe("true");
                doc.DocumentElement.InnerText.ShouldBe(string.Empty);
            }
        }

        // O3: reading an xsi:nil member into a nullable gives null.
        [Test]
        public void NilIntoNullableGivesNull() =>
            ReadHolder(typeof(NullableIntHolder), NilMemberXml).ShouldBeNull();


        // O2: reading an xsi:nil member into a non-nullable value type fails; the adapter's
        // shared nil semantics match this (InvalidOperationException through NilValue).
        [Test]
        public void NilIntoNonNullableValueTypeThrows() =>
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => ReadHolder(typeof(IntHolder), NilMemberXml));

        // O4: an empty (non-nil) member read into string yields the empty string; the
        // adapter's existing behavior already matches, so no special-casing is needed.
        [Test]
        public void EmptyElementIntoStringGivesEmptyString() =>
            ((string)ReadHolder(typeof(StringHolder), "<S/>")).ShouldBe(string.Empty);

        // O5: DateTime reading preserves the round-trip kind semantics of XmlConvert.
        [Test]
        public void DateTimeReadsMatchRoundtripKind()
        {
            foreach (string text in new[] { "2026-12-08T10:30:00Z", "2026-12-08T10:30:00+02:00", "2026-12-08T10:30:00" })
            {
                DateTime viaStock = (DateTime)ReadHolder(typeof(DateTimeHolder), "<D>" + text + "</D>");
                DateTime expected = XmlConvert.ToDateTime(text, XmlDateTimeSerializationMode.RoundtripKind);
                viaStock.Ticks.ShouldBe(expected.Ticks);
                viaStock.Kind.ShouldBe(expected.Kind);
            }
        }

        // O6: enum wire form is the member name.
        [Test]
        public void EnumWritesMemberName() => SerializeValue(WireColor.Red).ShouldContain(">Red<",Case.Sensitive);

        // O6b: enum reads are exact, case-sensitive member names; lowercase and numeric
        // text both fail. The adapter's Enum.Parse path matches this.
        [Test]
        public void EnumReadsExactMemberNamesOnly()
        {
            ReadHolder(typeof(WireColorHolder), "<E>Green</E>").ShouldBe(WireColor.Green);
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => ReadHolder(typeof(WireColorHolder), "<E>red</E>"));
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => ReadHolder(typeof(WireColorHolder), "<E>7</E>"));
        }

        // O7: char wire form is the decimal code point (BCL-compatible since the #253-era
        // change); padded text is accepted; out-of-range code points fail. The adapter's
        // code-point branch matches all three forms.
        [Test]
        public void CharWireFormMatchesCodePointContract()
        {
            SerializeValue('A').ShouldContain("<char>65</char>",Case.Sensitive);
            ((char)ReadHolder(typeof(CharHolder), "<C>65</C>")).ShouldBe('A');
            ((char)ReadHolder(typeof(CharHolder), "<C> 65 </C>")).ShouldBe('A');
            Should.Throw<Exception>(() => ReadHolder(typeof(CharHolder), "<C>70000</C>"));
        }
    }

    public class AdapterScalarConformanceTests
    {
        private const string Ns = "http://tempuri.org/";
        private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";

        private static readonly string NilPartXml =
            """<n xmlns="http://tempuri.org/" xmlns:i="http://www.w3.org/2001/XMLSchema-instance" i:nil="true"/>""";

        // ---- Serialization conformance ----

        [Test]
        public void NullStringPartSerializesAsNil()
        {
            string xml = SerializeSinglePart(typeof(string), null);
            var doc = new XmlDocument();
            doc.LoadXml(xml);
            XmlElement part = doc.DocumentElement!.FirstChild as XmlElement
                ?? throw new InvalidOperationException("The body must contain exactly one part element.");
            part.LocalName.ShouldBe("n");
            part.GetAttribute("nil", Xsi).ShouldBe("true");
            part.InnerText.ShouldBe(string.Empty);
        }

        [Test]
        public void UShortPartUsesPartNameAndBclText() =>
            SerializeSinglePart(typeof(ushort), (ushort)42).ShouldContain("""<n xmlns="http://tempuri.org/">42</n>""",Case.Sensitive);

        [Test]
        public void UIntPartUsesPartName() => SerializeSinglePart(typeof(uint), uint.MaxValue).ShouldContain(">4294967295<",Case.Sensitive);

        [Test]
        public void ULongPartUsesPartName() => SerializeSinglePart(typeof(ulong), ulong.MaxValue).ShouldContain(">18446744073709551615<",Case.Sensitive);

        [Test]
        public void SBytePartUsesPartName() => SerializeSinglePart(typeof(sbyte), sbyte.MinValue).ShouldContain(">-128<",Case.Sensitive);

        [Test]
        public void EnumPartWritesMemberName() => SerializeSinglePart(typeof(WireColor), WireColor.Red).ShouldContain(">Red<",Case.Sensitive);

        [Test]
        public void CharPartWritesCodePoint() => SerializeSinglePart(typeof(char), 'A').ShouldContain(">65<",Case.Sensitive);

        // ---- Deserialization conformance ----

        [Test]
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
            back[0].ShouldBeNull();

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
            header.GetAttribute("nil", Xsi).ShouldBe("true");

            using XmlDictionaryReader headerReader = ReaderAtRoot(headersXml);
            object[] headersBack = serializer.DeserializeHeaders(headerReader);
            headersBack[0].ShouldBeNull();
        }

        [Test]
        public void NilStringPartDeserializesToNull()
        {
            object[] parameters = DeserializeParts(typeof(string), NilPartXml);
            parameters[0].ShouldBeNull();
        }

        [Test]
        public void NilNullableIntPartDeserializesToNull()
        {
            object[] parameters = DeserializeParts(typeof(int?), NilPartXml);
            parameters[0].ShouldBeNull();
        }

        [Test]
        public void NilComplexPartDeserializesToNull()
        {
            object[] parameters = DeserializeParts(typeof(SimpleComplex), NilPartXml);
            parameters[0].ShouldBeNull();
        }

        [Test]
        public void NilIntoNonNullableValueType_ThrowsLikeStock()
        {
            // Stock throws InvalidOperationException for nil into a non-nullable value type
            // (recorded oracle behavior; the reviewer probe confirmed the type as well).
            object[] parameters = new object[1];
            using XmlDictionaryReader reader = ReaderAtRoot(NilPartXml);
            var serializer = new CoreXmlWcfSerializer(null, Ns, false, new[] { Part(typeof(int), "n") }, Array.Empty<CoreXmlWcfSerializer.PartInfo>(), false);
            Assert.Throws<InvalidOperationException>(() => serializer.DeserializeBody(reader, parameters));
        }

        [Test]
        public void DateTimePartPreservesRoundtripKind()
        {
            object[] parameters = DeserializeParts(typeof(DateTime), """<n xmlns="http://tempuri.org/">2026-12-08T10:30:00+02:00</n>""");
            DateTime expected = XmlConvert.ToDateTime("2026-12-08T10:30:00+02:00", XmlDateTimeSerializationMode.RoundtripKind);
            ((DateTime)parameters[0]!).Ticks.ShouldBe(expected.Ticks);
            ((DateTime)parameters[0]!).Kind.ShouldBe(expected.Kind);
        }

        [Test]
        public void EnumPartRoundTripsByName()
        {
            object[] parameters = DeserializeParts(typeof(WireColor), """<n xmlns="http://tempuri.org/">Green</n>""");
            parameters[0].ShouldBe(WireColor.Green);
        }

        [Test]
        public void CharPartRoundTripsByCodePoint()
        {
            object[] parameters = DeserializeParts(typeof(char), """<n xmlns="http://tempuri.org/">233</n>""");
            ((char)parameters[0]!).ShouldBe('\u00e9');
        }

        // ---- Reader advancement on an empty wrapper ----

        [Test]
        public void CharPartReadsStockForms()
        {
            // Padded code points are accepted and out-of-range values fail, matching the
            // recorded stock behavior (StockOraclePins.CharWireForm_RecordsStockBehavior).
            ((char)DeserializeParts(typeof(char), """<n xmlns="http://tempuri.org/"> 201 </n>""")[0]).ShouldBe('\u00C9');
            Should.Throw<Exception>(() => DeserializeParts(typeof(char), """<n xmlns="http://tempuri.org/">70000</n>"""));
        }

        [Test]
        public void EnumReadsRejectNonMemberNameTextOnAdapterPath()
        {
            // Stock accepts exact member names only. Enum.Parse would wrongly accept numeric
            // text and comma-separated combinations, so the adapter matches member names
            // directly; these are the negative adapter-path assertions for that contract.
            foreach (string text in new[] { "7", "0", "red", "Red, Green", "Red,Blue" })
            {
                string captured = text;
                ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(                    () => DeserializeParts(typeof(WireColor), $"""<n xmlns="http://tempuri.org/">{captured}</n>"""));
            }

            // Positive control: the exact member name still reads.
            DeserializeParts(typeof(WireColor), """<n xmlns="http://tempuri.org/">Green</n>""")[0].ShouldBe(WireColor.Green);
        }
        // ---- Complex-body enum delegation (#365 item 5): once core is stock-strict, the
        // adapter's complex members inherit that strictness; these assertions pin it through
        // the real SerializeBody/DeserializeBody part path.

        [Test]
        public void ComplexEnumMemberRoundTripsThroughAdapterBody()
        {
            string captured = SerializeSinglePart(typeof(EnumBodyHolder), new EnumBodyHolder { E = WireColor.Green });
            captured.ShouldContain(">Green<",Case.Sensitive);
            // True round-trip: extract the part element the adapter actually emitted (the capture context
            // wraps it in the SOAP body envelope) and deserialize THAT text.
            int start = captured.IndexOf("<n ", StringComparison.Ordinal);
            (start >= 0).ShouldBeTrue($"Captured opening part element not found in '{captured}'.");
            int end = captured.IndexOf("</n>", start, StringComparison.Ordinal);
            (end > start).ShouldBeTrue($"Captured closing part element not found in '{captured}'.");
            string emittedPart = captured.Substring(start, end + "</n>".Length - start);
            object[] parameters = DeserializeParts(typeof(EnumBodyHolder), emittedPart);
            ((EnumBodyHolder)parameters[0]).E.ShouldBe(WireColor.Green);
        }

        [Test]
        public void ComplexEnumMemberRejectsNonMemberNameText()
        {
            // Numeric and case-variant text inside a complex member delegate to the strict core codec.
            foreach (string text in new[] { "7", "green" })
                ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(                    () => DeserializeParts(typeof(EnumBodyHolder), $"""<n xmlns="http://tempuri.org/"><E>{text}</E></n>"""));
        }

        [Test]
        public void UndefinedEnumValueInComplexMemberThrowsOnAdapterWrite()
        {
            var ex = ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(                () => SerializeSinglePart(typeof(EnumBodyHolder), new EnumBodyHolder { E = (WireColor)9 }));
            ex.Message.ShouldStartWith("Instance validation error: '9' is not a valid value for",Case.Sensitive);
        }

        [Test]
        public void NilAcceptsSchemaBooleanLexicalForms()
        {
            // XML Schema booleans: "1" and whitespace-padded "true" are legal nil spellings;
            // stock unbinds them to null just like the canonical "true".
            DeserializeParts(typeof(int?), """<n xmlns="http://tempuri.org/" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xsi:nil="1"/>""")[0].ShouldBeNull();
            DeserializeParts(typeof(string), """<n xmlns="http://tempuri.org/" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xsi:nil=" true "/>""")[0].ShouldBeNull();

            // "false"/"0" are not nil: they unbind as ordinary (empty) content instead.
            DeserializeParts(typeof(string), """<n xmlns="http://tempuri.org/" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xsi:nil="0"/>""")[0].ShouldBe(string.Empty);
        }

        [Test]
        public void EmptyWrapperDeserializeAdvancesReader()
        {
            using XmlDictionaryReader reader = ReaderAtRoot("""<Ping xmlns="http://tempuri.org/"/>""");
            var serializer = new CoreXmlWcfSerializer("Ping", Ns, false, Array.Empty<CoreXmlWcfSerializer.PartInfo>(), Array.Empty<CoreXmlWcfSerializer.PartInfo>(), false);
            object result = serializer.DeserializeBody(reader, Array.Empty<object>());
            result.ShouldBeNull();
            reader.NodeType.ShouldBe(XmlNodeType.None);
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
