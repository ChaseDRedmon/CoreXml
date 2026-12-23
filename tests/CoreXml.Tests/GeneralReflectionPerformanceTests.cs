using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.Runtime.Serialization;
using System.Text;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using Xunit;

namespace CoreXml.Tests;

public sealed class GeneralReflectionPerformanceTests
{
    public enum GeneralSlotMode
    {
        Idle = 0,
        Active = 1,
        [XmlEnum("custom-draining")]
        Draining = 2,
        [XmlEnum("a & \"b\" < c")]
        SpecialChars = 3,
    }

    [Flags]
    public enum GeneralSlotFlags
    {
        None = 0,
        Read = 1,
        Write = 2,
        Execute = 4,
    }

    [DataContract(Namespace = "urn:corexml:dc:1228")]
    public enum GeneralDcStatus
    {
        [EnumMember(Value = "dc-pending")]
        Pending = 0,
        [EnumMember(Value = "dc-completed")]
        Completed = 1,
    }

    // Include a [XmlAnyElement] wildcard bucket so ReflectionFastWrite & ReflectionFastRead decline
    // and XmlSerializer general WriteObjectBody / ReadObject + TypedScalarSlot execute directly.
    public sealed class WildcardForcedGeneralScalarDto
    {
        [XmlAttribute("label")]
        public string? LabelAttr { get; set; }

        [XmlAttribute("token")]
        public byte[]? TokenAttr { get; set; }

        [XmlAttribute("ch")]
        public char CharAttr { get; set; }

        [XmlAttribute("mode")]
        public GeneralSlotMode ModeAttr { get; set; }

        [XmlIncludeMember]
        public string? FieldTitle;

        [XmlIncludeMember]
        public int FieldCount;

        [XmlIncludeMember]
        public Guid? FieldCorrelationId;

        public string? Description { get; set; }
        public byte[]? Payload { get; set; }
        public char Grade { get; set; }
        public char? OptionalGrade { get; set; }
        public Half Ratio { get; set; }
        public Int128 BigSigned { get; set; }
        public UInt128 BigUnsigned { get; set; }
        public DateOnly EffectiveDate { get; set; }
        public TimeOnly EffectiveTime { get; set; }
        public XmlHexBinary Digest { get; set; }
        public GeneralSlotMode Mode { get; set; }
        public GeneralSlotFlags Permissions { get; set; }

        [XmlAnyElement]
        public List<CoreXml.Nodes.XmlElementNode>? ExtraElements { get; set; }
    }

    [DataContract(Name = "DcGeneralOrder", Namespace = "urn:corexml:dc:1228")]
    public sealed class DcGeneralDtoWithOffsetAndEnum : IExtensibleDataObject
    {
        public ExtensionDataObject? ExtensionData { get; set; }

        [DataMember(Order = 1)]
        public string? Name { get; set; }

        [DataMember(Order = 2)]
        public GeneralDcStatus Status { get; set; }

        [DataMember(Order = 3)]
        public DateTimeOffset CreatedAt { get; set; }

        [DataMember(Order = 4)]
        public int Quantity { get; set; }
    }

    public sealed class GeneralCollectionsDto
    {
        public int[]? IntArray { get; set; }
        public ImmutableArray<string> Tags { get; set; } = [];
        public Collection<long>? LongCollection { get; set; }
        public HashSet<int>? UniqueIds { get; set; }
        public ISet<string>? InterfaceSet { get; set; }
        public SortedSet<int>? SortedScores { get; set; }
        public Queue<string>? WorkQueue { get; set; }
        public Stack<int>? LifoStack { get; set; }
        public LinkedList<string>? Chain { get; set; }
        public ConcurrentQueue<int>? ConcurrentWork { get; set; }
        public ConcurrentStack<string>? ConcurrentLifo { get; set; }
        public Dictionary<XmlExpandedName, string>? ExpandedKeyMap { get; set; }
    }

    public sealed class StringKeyedDictionariesDto
    {
        public Dictionary<string, int> Counts { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, int?> NullableCounts { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, string?> Labels { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, byte[]?> Blobs { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, GeneralSlotMode> Modes { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, XmlHexBinary> Hashes { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, char> Codes { get; set; } = new(StringComparer.Ordinal);
    }

    [Fact]
    public void TypedScalarSlots_GeneralPath_AllExpandedScalarsAndFields_RoundTripAndRespectIgnoreRules()
    {
        var dto = new WildcardForcedGeneralScalarDto
        {
            LabelAttr = "alpha & \"beta\"",
            TokenAttr = [1, 2, 3, 4],
            CharAttr = 'Z',
            ModeAttr = GeneralSlotMode.Draining,
            FieldTitle = "field-value-<escaped>",
            FieldCount = 42,
            FieldCorrelationId = Guid.Parse("11111111-2222-3333-4444-555555555555"),
            Description = "unicode-é-🚀 & text",
            Payload = [10, 20, 30, 40, 50],
            Grade = 'A',
            OptionalGrade = '?',
            Ratio = (Half)1.5f,
            BigSigned = ((Int128)long.MaxValue * 7) - 12345,
            BigUnsigned = ((UInt128)ulong.MaxValue * 11) + 99,
            EffectiveDate = new DateOnly(2026, 12, 23),
            EffectiveTime = new TimeOnly(14, 35, 12, 250),
            Digest = new XmlHexBinary(new byte[] { 0xDE, 0xAD, 0xBE, 0xEF }),
            Mode = GeneralSlotMode.Draining,
            Permissions = GeneralSlotFlags.Read | GeneralSlotFlags.Execute,
        };

        foreach (bool indented in new[] { false, true })
        {
            var options = new XmlSerializerOptions
            {
                TypeInfoResolver = new ReflectionXmlTypeInfoResolver(),
                WriteIndented = indented,
            };

            byte[] utf8 = XmlSerializer.SerializeToUtf8Bytes(dto, options);
            var parsed = XmlSerializer.Deserialize<WildcardForcedGeneralScalarDto>(utf8, options);

            Assert.NotNull(parsed);
            Assert.Equal(dto.LabelAttr, parsed!.LabelAttr);
            Assert.Equal(dto.TokenAttr, parsed.TokenAttr);
            Assert.Equal(dto.CharAttr, parsed.CharAttr);
            Assert.Equal(dto.ModeAttr, parsed.ModeAttr);
            Assert.Equal(dto.FieldTitle, parsed.FieldTitle);
            Assert.Equal(dto.FieldCount, parsed.FieldCount);
            Assert.Equal(dto.FieldCorrelationId, parsed.FieldCorrelationId);
            Assert.Equal(dto.Description, parsed.Description);
            Assert.Equal(dto.Payload, parsed.Payload);
            Assert.Equal(dto.Grade, parsed.Grade);
            Assert.Equal(dto.OptionalGrade, parsed.OptionalGrade);
            Assert.Equal(dto.Ratio, parsed.Ratio);
            Assert.Equal(dto.BigSigned, parsed.BigSigned);
            Assert.Equal(dto.BigUnsigned, parsed.BigUnsigned);
            Assert.Equal(dto.EffectiveDate, parsed.EffectiveDate);
            Assert.Equal(dto.EffectiveTime, parsed.EffectiveTime);
            Assert.Equal(dto.Digest.Bytes.ToArray(), parsed.Digest.Bytes.ToArray());
            Assert.Equal(dto.Mode, parsed.Mode);
            Assert.Equal(dto.Permissions, parsed.Permissions);
        }
    }

    [Fact]
    public void TypedScalarSlots_CharRejectsLeadingPlus_MatchingUnsignedScalarContract()
    {
        var options = new XmlSerializerOptions
        {
            TypeInfoResolver = new ReflectionXmlTypeInfoResolver(),
        };
        byte[] invalidXml = "<WildcardForcedGeneralScalarDto><Grade>+65</Grade></WildcardForcedGeneralScalarDto>"u8.ToArray();
        Assert.Throws<FormatException>(() => XmlSerializer.Deserialize<WildcardForcedGeneralScalarDto>(invalidXml, options));
    }

    [Fact]
    public void TypedScalarSlots_XmlEnumWithSpecialCharacters_EscapesExactlyOnceOnElementsAttributesAndDictionaries()
    {
        var dto = new WildcardForcedGeneralScalarDto
        {
            ModeAttr = GeneralSlotMode.SpecialChars,
            Mode = GeneralSlotMode.SpecialChars,
            Grade = 'A',
        };
        var options = new XmlSerializerOptions
        {
            TypeInfoResolver = new ReflectionXmlTypeInfoResolver(),
        };

        string xml = XmlSerializer.Serialize(dto, options);
        Assert.Contains("mode=\"a &amp; &quot;b&quot; &lt; c\"", xml, StringComparison.Ordinal);
        Assert.Contains("<Mode>a &amp; \"b\" &lt; c</Mode>", xml, StringComparison.Ordinal);
        Assert.DoesNotContain("&amp;amp;", xml, StringComparison.Ordinal);
        Assert.DoesNotContain("&amp;quot;", xml, StringComparison.Ordinal);

        var parsed = XmlSerializer.Deserialize<WildcardForcedGeneralScalarDto>(Encoding.UTF8.GetBytes(xml), options);
        Assert.NotNull(parsed);
        Assert.Equal(GeneralSlotMode.SpecialChars, parsed!.ModeAttr);
        Assert.Equal(GeneralSlotMode.SpecialChars, parsed.Mode);

        var dictDto = new StringKeyedDictionariesDto
        {
            Modes = { ["sp"] = GeneralSlotMode.SpecialChars },
        };
        string dictXml = XmlSerializer.Serialize(dictDto);
        Assert.Contains("<Entry key=\"sp\"><Value>a &amp; \"b\" &lt; c</Value></Entry>", dictXml, StringComparison.Ordinal);
        Assert.DoesNotContain("&amp;amp;", dictXml, StringComparison.Ordinal);
        var parsedDict = XmlSerializer.Deserialize<StringKeyedDictionariesDto>(Encoding.UTF8.GetBytes(dictXml));
        Assert.Equal(GeneralSlotMode.SpecialChars, parsedDict!.Modes["sp"]);
    }

    [Theory]
    [InlineData("<WildcardForcedGeneralScalarDto><Description>foo]]>bar</Description></WildcardForcedGeneralScalarDto>")]
    [InlineData("<WildcardForcedGeneralScalarDto><Description>foo]]>bar &amp; baz</Description></WildcardForcedGeneralScalarDto>")]
    [InlineData("<WildcardForcedGeneralScalarDto><Description>foo]]>é</Description></WildcardForcedGeneralScalarDto>")]
    public void TypedScalarSlots_StringSlotRejectsLiteralCdataCloseSequence(string invalidXml)
    {
        var options = new XmlSerializerOptions
        {
            TypeInfoResolver = new ReflectionXmlTypeInfoResolver(),
        };
        Assert.Throws<XmlProcessingException>(() =>
            XmlSerializer.Deserialize<WildcardForcedGeneralScalarDto>(Encoding.UTF8.GetBytes(invalidXml), options));
    }

    [Theory]
    [InlineData("<StringKeyedDictionariesDto><Labels><Entry key=\"k\"><Value>foo]]>bar</Value></Entry></Labels></StringKeyedDictionariesDto>")]
    [InlineData("<StringKeyedDictionariesDto><Labels><Entry key=\"k\"><Value>foo]]>bar &amp; baz</Value></Entry></Labels></StringKeyedDictionariesDto>")]
    public void StringKeyedDictionaries_RejectLiteralCdataCloseSequenceInElementText(string invalidXml)
    {
        Assert.Throws<XmlProcessingException>(() =>
            XmlSerializer.Deserialize<StringKeyedDictionariesDto>(Encoding.UTF8.GetBytes(invalidXml)));
    }

    [Fact]
    public void TypedScalarSlots_DataContractGeneralPath_PreservesEnumMemberAndDateTimeOffsetAdapter()
    {
        // ExtensionDataObject forces general WriteObjectBody / ReadObject while DataContract options
        // carry DataContractEnumConverter and DataContractDateTimeOffsetConverter.
        var options = DataContractXmlTypeInfoResolver.CreateOptions();
        var dto = new DcGeneralDtoWithOffsetAndEnum
        {
            Name = "invoice-99",
            Status = GeneralDcStatus.Completed,
            CreatedAt = new DateTimeOffset(2026, 12, 23, 16, 0, 0, TimeSpan.FromHours(-5)),
            Quantity = 17,
        };

        string xml = XmlSerializer.Serialize(dto, options);
        Assert.Contains("dc-completed", xml, StringComparison.Ordinal);
        Assert.Contains(">-300</OffsetMinutes>", xml, StringComparison.Ordinal);

        var roundTrip = XmlSerializer.Deserialize<DcGeneralDtoWithOffsetAndEnum>(xml, options);
        Assert.NotNull(roundTrip);
        Assert.Equal(dto.Name, roundTrip!.Name);
        Assert.Equal(GeneralDcStatus.Completed, roundTrip.Status);
        Assert.Equal(dto.CreatedAt, roundTrip.CreatedAt);
        Assert.Equal(dto.Quantity, roundTrip.Quantity);
    }

    [Fact]
    public void TypedCollectionShapes_AllZeroBoxingBuilders_RoundTripExactOrderAndContents()
    {
        var dto = new GeneralCollectionsDto
        {
            IntArray = [10, 20, 30, 40],
            Tags = ["one", "two", "three"],
            LongCollection = new Collection<long>([100L, 200L, 300L]),
            UniqueIds = [7, 14, 21],
            InterfaceSet = new HashSet<string>(["alpha", "beta"], StringComparer.Ordinal),
            SortedScores = [90, 50, 70],
            WorkQueue = new Queue<string>(["first", "second", "third"]),
            LifoStack = new Stack<int>([1, 2, 3]), // Enumerates 3, 2, 1; Stack builder preserves LIFO order!
            Chain = new LinkedList<string>(["n1", "n2", "n3"]),
            ConcurrentWork = new ConcurrentQueue<int>([11, 22, 33]),
            ConcurrentLifo = new ConcurrentStack<string>(["a", "b", "c"]),
            ExpandedKeyMap = new Dictionary<XmlExpandedName, string>
            {
                [new XmlExpandedName("k1")] = "v1",
                [new XmlExpandedName("k2")] = "v2",
            },
        };

        byte[] utf8 = XmlSerializer.SerializeToUtf8Bytes(dto);
        var parsed = XmlSerializer.Deserialize<GeneralCollectionsDto>(utf8);

        Assert.NotNull(parsed);
        Assert.Equal(dto.IntArray, parsed!.IntArray);
        Assert.Equal(dto.Tags.AsSpan().ToArray(), parsed.Tags.AsSpan().ToArray());
        Assert.Equal(dto.LongCollection, parsed.LongCollection);
        Assert.True(parsed.UniqueIds!.SetEquals(dto.UniqueIds));
        Assert.True(parsed.InterfaceSet!.SetEquals(dto.InterfaceSet));
        Assert.Equal([50, 70, 90], parsed.SortedScores!.ToArray());
        Assert.Equal(["first", "second", "third"], parsed.WorkQueue!.ToArray());
        Assert.Equal(dto.LifoStack.Reverse().ToArray(), parsed.LifoStack!.ToArray());
        Assert.Equal(["n1", "n2", "n3"], parsed.Chain!.ToArray());
        Assert.Equal([11, 22, 33], parsed.ConcurrentWork!.ToArray());
        Assert.Equal(dto.ConcurrentLifo.Reverse().ToArray(), parsed.ConcurrentLifo!.ToArray());
        Assert.Equal(dto.ExpandedKeyMap, parsed.ExpandedKeyMap);
    }

    [Fact]
    public void StringKeyedDictionaries_Large4096NilEmptyEscapedAndIndented_MatchGeneralOracleByteForByte()
    {
        var dto = new StringKeyedDictionariesDto();
        for (int i = 0; i < 4096; i++)
        {
            string key = i % 17 == 0 ? $"k-{i}-&-\"-<" : $"k{i}";
            dto.Counts[key] = (i * 31) - 1000;
            dto.NullableCounts[key] = (i % 9 == 0) ? null : i;
            dto.Labels[key] = (i % 11 == 0)
                ? null
                : (i % 13 == 0)
                    ? string.Empty
                    : (i % 7 == 0) ? $"val-{i}-&-<->-é" : $"val-{i}";
        }
        dto.Blobs["empty"] = [];
        dto.Blobs["nil"] = null;
        dto.Blobs["data"] = [0x01, 0x02, 0xFE, 0xFF];
        dto.Modes["m0"] = GeneralSlotMode.Idle;
        dto.Modes["m2"] = GeneralSlotMode.Draining;
        dto.Modes["m3"] = GeneralSlotMode.SpecialChars;
        dto.Hashes["hEmpty"] = new XmlHexBinary(Array.Empty<byte>());
        dto.Hashes["hVal"] = new XmlHexBinary(new byte[] { 0xCA, 0xFE });
        dto.Codes["cA"] = 'A';
        dto.Codes["cNull"] = '\0';

        // Compare compact raw UTF-8 fast path byte-for-byte against general WriteDictionaryEntry oracle
        // (adding a non-matching dummy converter sets hasConverters = true, bypassing rawDictWriter!).
        byte[] fastUtf8 = XmlSerializer.SerializeToUtf8Bytes(dto);
        var generalOracleOpts = new XmlSerializerOptions();
        generalOracleOpts.Converters.Add(new DummyUnmatchedConverter());
        byte[] generalOracleUtf8 = XmlSerializer.SerializeToUtf8Bytes(dto, generalOracleOpts);
        Assert.Equal(Encoding.UTF8.GetString(generalOracleUtf8), Encoding.UTF8.GetString(fastUtf8));

        var sb = new StringBuilder();
        var defaultOpts = XmlSerializer.PrepareOptions(null);
        using (var sw = new StringWriter(sb))
        using (var charWriter = defaultOpts.CreateCandidateWriter(sw))
        {
            XmlSerializer.Serialize(charWriter, dto);
        }
        string charOracleXml = sb.ToString();
        // Strip XML declaration from StringWriter oracle if emitted, or compare via deserialized equivalence + round-trip.
        var fromFast = XmlSerializer.Deserialize<StringKeyedDictionariesDto>(fastUtf8);
        var fromIndented = XmlSerializer.Deserialize<StringKeyedDictionariesDto>(
            XmlSerializer.SerializeToUtf8Bytes(dto, new XmlSerializerOptions { WriteIndented = true }));
        var fromCharReader = XmlSerializer.Deserialize<StringKeyedDictionariesDto>(charOracleXml);

        foreach (var parsed in new[] { fromFast, fromIndented, fromCharReader })
        {
            Assert.NotNull(parsed);
            Assert.Equal(dto.Counts, parsed!.Counts);
            Assert.Equal(dto.NullableCounts, parsed.NullableCounts);
            Assert.Equal(dto.Labels, parsed.Labels);
            Assert.Equal(3, parsed.Blobs.Count);
            Assert.Empty(parsed.Blobs["empty"]!);
            Assert.Null(parsed.Blobs["nil"]);
            Assert.Equal(dto.Blobs["data"], parsed.Blobs["data"]);
            Assert.Equal(dto.Modes, parsed.Modes);
            Assert.Empty(parsed.Hashes["hEmpty"].Bytes.ToArray());
            Assert.Equal([0xCA, 0xFE], parsed.Hashes["hVal"].Bytes.ToArray());
            Assert.Equal(dto.Codes, parsed.Codes);
        }
    }

    [Fact]
    public void StringKeyedDictionaries_DuplicateKey_PreservesExactExceptionLineAndPosition()
    {
        const string duplicateXml =
            "<StringKeyedDictionariesDto>\n" +
            "  <Counts>\n" +
            "    <Entry key=\"dup\"><Value>1</Value></Entry>\n" +
            "    <Entry key=\"dup\"><Value>2</Value></Entry>\n" +
            "  </Counts>\n" +
            "</StringKeyedDictionariesDto>";

        var utf8Ex = Assert.Throws<XmlProcessingException>(() =>
            XmlSerializer.Deserialize<StringKeyedDictionariesDto>(Encoding.UTF8.GetBytes(duplicateXml)));
        var defaultOpts = XmlSerializer.PrepareOptions(null);
        using var sr = new StringReader(duplicateXml);
        using var charReader = defaultOpts.CreateReader(sr);
        var charEx = Assert.Throws<XmlProcessingException>(() =>
            XmlSerializer.Deserialize<StringKeyedDictionariesDto>(charReader));

        Assert.Contains("Duplicate dictionary key 'dup'", utf8Ex.Message, StringComparison.Ordinal);
        Assert.Equal(charEx.LineNumber, utf8Ex.LineNumber);
        Assert.Equal(charEx.LinePosition, utf8Ex.LinePosition);
        Assert.Equal(4, utf8Ex.LineNumber);
    }

    [Fact]
    public void StringKeyedDictionaries_RespectMaxDepthAndDictionaryKeyPolicy()
    {
        var dto = new StringKeyedDictionariesDto
        {
            Counts = { ["FirstName"] = 10 },
        };

        // StringKeyedDictionariesDto (depth 0) -> Counts (depth 1) -> Entry (depth 2) -> Value (depth 3).
        // MaxDepth = 3 must reject depth 3!
        var tightDepthOptions = new XmlSerializerOptions { MaxDepth = 3 };
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.SerializeToUtf8Bytes(dto, tightDepthOptions));

        byte[] validUtf8 = XmlSerializer.SerializeToUtf8Bytes(dto);
        Assert.Throws<XmlProcessingException>(() =>
            XmlSerializer.Deserialize<StringKeyedDictionariesDto>(validUtf8, tightDepthOptions));

        var camelPolicyOptions = new XmlSerializerOptions
        {
            DictionaryKeyPolicy = XmlNamingPolicy.CamelCase,
        };
        string camelXml = XmlSerializer.Serialize(dto, camelPolicyOptions);
        Assert.Contains("<Entry key=\"firstName\"><Value>10</Value></Entry>", camelXml, StringComparison.Ordinal);

        // Custom user dictionary implementations implementing non-generic IDictionary must fall back to the
        // non-generic IDictionary enumerator bridge rather than calling IEnumerable<KeyValuePair<string, int>>.
        IReadOnlyDictionary<string, int> bridgeDict = new CustomIDictionaryBridge();
        string bridgeXml = XmlSerializer.Serialize(bridgeDict);
        Assert.Contains("<Entry key=\"bridged\"><Value>42</Value></Entry>", bridgeXml, StringComparison.Ordinal);
    }

    private sealed class CustomIDictionaryBridge : IReadOnlyDictionary<string, int>, System.Collections.IDictionary
    {
        public int this[string key] => throw new NotSupportedException();
        public IEnumerable<string> Keys => throw new NotSupportedException();
        public IEnumerable<int> Values => throw new NotSupportedException();
        public int Count => 1;
        public bool ContainsKey(string key) => throw new NotSupportedException();
        public bool TryGetValue(string key, out int value) => throw new NotSupportedException();
        public IEnumerator<KeyValuePair<string, int>> GetEnumerator() =>
            throw new InvalidOperationException("Generic GetEnumerator must not be called when IDictionary is implemented.");
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();

        object? System.Collections.IDictionary.this[object key] { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        System.Collections.ICollection System.Collections.IDictionary.Keys => throw new NotSupportedException();
        System.Collections.ICollection System.Collections.IDictionary.Values => throw new NotSupportedException();
        bool System.Collections.IDictionary.IsReadOnly => true;
        bool System.Collections.IDictionary.IsFixedSize => true;
        bool System.Collections.ICollection.IsSynchronized => false;
        object System.Collections.ICollection.SyncRoot => this;
        void System.Collections.ICollection.CopyTo(Array array, int index) => throw new NotSupportedException();
        bool System.Collections.IDictionary.Contains(object key) => throw new NotSupportedException();
        void System.Collections.IDictionary.Add(object key, object? value) => throw new NotSupportedException();
        void System.Collections.IDictionary.Clear() => throw new NotSupportedException();
        void System.Collections.IDictionary.Remove(object key) => throw new NotSupportedException();
        System.Collections.IDictionaryEnumerator System.Collections.IDictionary.GetEnumerator() =>
            new System.Collections.Hashtable { ["bridged"] = 42 }.GetEnumerator();
    }

    private sealed class DummyUnmatchedConverter : XmlConverter<Uri>
    {
        public override Uri? Read(CoreXmlReader reader, XmlSerializerOptions options) => throw new NotSupportedException();
        public override void Write(CoreXmlWriter writer, Uri value, XmlSerializerOptions options) => throw new NotSupportedException();
    }
}
