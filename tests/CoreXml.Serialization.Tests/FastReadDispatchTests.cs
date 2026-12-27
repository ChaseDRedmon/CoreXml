using System.Text;
using CoreXml.Serialization;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class FastReadDispatchTests
{
    public enum PriorityLevel
    {
        Low = 0,
        Normal = 1,
        High = 2,
        Urgent = 3
    }

    // Wide DTO (20+ properties) covering length buckets, duplicate lengths, same-name different-ns,
    // unwrapped collections, required properties, and an overflow-length property (> minLen + 64).
    public sealed class WideDispatchDto
    {
        public int A { get; set; }
        public int B { get; set; }
        public int Id { get; set; }
        [XmlElement("Id", Namespace = "urn:alt")]
        public int AltId { get; set; }
        public string? Name { get; set; }
        public bool Flag { get; set; }
        public long Code { get; set; }
        public double Rate { get; set; }
        public decimal Price { get; set; }
        public float Ratio { get; set; }
        public byte Level { get; set; }
        public sbyte Delta { get; set; }
        public short Count { get; set; }
        public ushort Ports { get; set; }
        public uint Mask { get; set; }
        public ulong SequenceNumber { get; set; }
        public Guid CorrelationId { get; set; }
        public DateTime CreatedUtc { get; set; }
        public TimeSpan ElapsedDuration { get; set; }
        public PriorityLevel Priority { get; set; }
        public int? OptionalScore { get; set; }
        [XmlElement("Tag", IsUnwrapped = true)]
        public List<string>? Tags { get; set; }
        [XmlElement("VeryLongPropertyNameDesignedToExceedTheSixtyFourByteJumpTableSpanBucketLimit")]
        public int VeryLongOverflowField { get; set; }
    }

    // Attribute-dense DTO (12 attributes covering all scalar types, enums, nullable, byte[], strings, required)
    public sealed class AttributeDenseDto
    {
        [XmlAttribute("a")] public int A { get; set; }
        [XmlAttribute("b")] public bool B { get; set; }
        [XmlAttribute("id")] public long Id { get; set; }
        [XmlAttribute("tag")] public string? Tag { get; set; }
        [XmlAttribute("rate")] public double Rate { get; set; }
        [XmlAttribute("price")] public decimal Price { get; set; }
        [XmlAttribute("ratio")] public float Ratio { get; set; }
        [XmlAttribute("flags")] public ushort Flags { get; set; }
        [XmlAttribute("guid")] public Guid CorrelationId { get; set; }
        [XmlAttribute("when")] public DateTime When { get; set; }
        [XmlAttribute("span")] public TimeSpan Span { get; set; }
        [XmlAttribute("prio")] public PriorityLevel Prio { get; set; }
        [XmlAttribute("opt")] public int? Opt { get; set; }
        [XmlAttribute("raw")] public byte[]? Raw { get; set; }
        public string? Body { get; set; }
    }

    public sealed class RequiredDispatchDto
    {
        [XmlAttribute("key")]
        [XmlRequired]
        public int Key { get; set; }

        [XmlRequired]
        public string Name { get; set; } = string.Empty;

        public int Extra { get; set; }
    }

    private static WideDispatchDto CreateWideSample() => new()
    {
        A = 1,
        B = 2,
        Id = 100,
        AltId = 200,
        Name = "alpha",
        Flag = true,
        Code = 9876543210L,
        Rate = 1.25,
        Price = 99.95m,
        Ratio = -0.5f,
        Level = 7,
        Delta = -12,
        Count = -300,
        Ports = 8080,
        Mask = 0xDEADBEEFU,
        SequenceNumber = 12345678901234567UL,
        CorrelationId = Guid.Parse("11223344-5566-7788-99aa-bbccddeeff00"),
        CreatedUtc = new DateTime(2026, 5, 1, 12, 30, 0, DateTimeKind.Utc),
        ElapsedDuration = TimeSpan.FromMinutes(45),
        Priority = PriorityLevel.Urgent,
        OptionalScore = 42,
        Tags = ["one", "two", "three"],
        VeryLongOverflowField = 777
    };

    private static void AssertWideEqual(WideDispatchDto expected, WideDispatchDto actual)
    {
        actual.A.ShouldBe(expected.A);
        actual.B.ShouldBe(expected.B);
        actual.Id.ShouldBe(expected.Id);
        actual.AltId.ShouldBe(expected.AltId);
        actual.Name.ShouldBe(expected.Name);
        actual.Flag.ShouldBe(expected.Flag);
        actual.Code.ShouldBe(expected.Code);
        actual.Rate.ShouldBe(expected.Rate);
        actual.Price.ShouldBe(expected.Price);
        actual.Ratio.ShouldBe(expected.Ratio);
        actual.Level.ShouldBe(expected.Level);
        actual.Delta.ShouldBe(expected.Delta);
        actual.Count.ShouldBe(expected.Count);
        actual.Ports.ShouldBe(expected.Ports);
        actual.Mask.ShouldBe(expected.Mask);
        actual.SequenceNumber.ShouldBe(expected.SequenceNumber);
        actual.CorrelationId.ShouldBe(expected.CorrelationId);
        actual.CreatedUtc.ShouldBe(expected.CreatedUtc);
        actual.ElapsedDuration.ShouldBe(expected.ElapsedDuration);
        actual.Priority.ShouldBe(expected.Priority);
        actual.OptionalScore.ShouldBe(expected.OptionalScore);
        actual.Tags.ShouldBe(expected.Tags);
        actual.VeryLongOverflowField.ShouldBe(expected.VeryLongOverflowField);
    }

    [Test]
    public void WideDto_InOrderReversedSparseAndUnknownInterleaved_HitsCompiledReaderWithExactParity()
    {
        var opts = new XmlSerializerOptions();
        WideDispatchDto sample = CreateWideSample();
        byte[] inOrder = XmlSerializer.SerializeToUtf8Bytes(sample, opts);

        // Run >= 4 iterations so HitCount >= 2 compiles the DynamicMethod and exercises both interpreted and compiled paths.
        for (int iter = 0; iter < 5; iter++)
        {
            WideDispatchDto? rt = XmlSerializer.Deserialize<WideDispatchDto>(inOrder.AsSpan(), opts);
            rt.ShouldNotBeNull();
            AssertWideEqual(sample, rt!);
        }

        // Verify CompiledReader is actually active
        var plan = opts.GetTypeInfoCore(typeof(WideDispatchDto)).FastReadPlan.ShouldBeOfType<Internal.ReflectionFastRead.FastReadPlan>();
        plan.CompiledReader.ShouldNotBeNull();

        // Reversed + unknown elements interleaved + repeating unwrapped elements + overflow-length element
        byte[] reversedAndUnknown = Encoding.UTF8.GetBytes(
            """
            <WideDispatchDto>
              <UnknownFirst>ignored</UnknownFirst>
              <VeryLongPropertyNameDesignedToExceedTheSixtyFourByteJumpTableSpanBucketLimit>777</VeryLongPropertyNameDesignedToExceedTheSixtyFourByteJumpTableSpanBucketLimit>
              <Tag>one</Tag>
              <UnknownBetween><Nested>skip</Nested></UnknownBetween>
              <Tag>two</Tag>
              <Tag>three</Tag>
              <OptionalScore>42</OptionalScore>
              <Priority>Urgent</Priority>
              <ElapsedDuration>PT45M</ElapsedDuration>
              <CreatedUtc>2026-05-01T12:30:00Z</CreatedUtc>
              <CorrelationId>11223344-5566-7788-99aa-bbccddeeff00</CorrelationId>
              <SequenceNumber>12345678901234567</SequenceNumber>
              <Mask>3735928559</Mask>
              <Ports>8080</Ports>
              <Count>-300</Count>
              <Delta>-12</Delta>
              <Level>7</Level>
              <Ratio>-0.5</Ratio>
              <Price>99.95</Price>
              <Rate>1.25</Rate>
              <Code>9876543210</Code>
              <Flag>true</Flag>
              <Name>alpha</Name>
              <Id xmlns="urn:alt">200</Id>
              <Id>100</Id>
              <B>2</B>
              <A>1</A>
              <Z>unknown-1-char</Z>
            </WideDispatchDto>
            """);

        WideDispatchDto? rev = XmlSerializer.Deserialize<WideDispatchDto>(reversedAndUnknown.AsSpan(), opts);
        rev.ShouldNotBeNull();
        AssertWideEqual(sample, rev!);

        // Sparse subset (only 3 elements present, out of order)
        byte[] sparse = Encoding.UTF8.GetBytes("<WideDispatchDto><Price>12.50</Price><Id xmlns=\"urn:alt\">9</Id><A>3</A></WideDispatchDto>");
        WideDispatchDto? sp = XmlSerializer.Deserialize<WideDispatchDto>(sparse.AsSpan(), opts);
        sp.ShouldNotBeNull();
        sp!.A.ShouldBe(3);
        sp.Id.ShouldBe(0);
        sp.AltId.ShouldBe(9);
        sp.Price.ShouldBe(12.50m);
        sp.Tags.ShouldBeNull();
    }

    [Test]
    public void WideDto_DuplicateElement_ThrowsXmlProcessingException()
    {
        var opts = new XmlSerializerOptions();
        byte[] warm = Encoding.UTF8.GetBytes("<WideDispatchDto><A>1</A><B>2</B></WideDispatchDto>");
        for (int i = 0; i < 4; i++)
            _ = XmlSerializer.Deserialize<WideDispatchDto>(warm.AsSpan(), opts);

        byte[] dup = Encoding.UTF8.GetBytes("<WideDispatchDto><A>1</A><B>2</B><A>3</A></WideDispatchDto>");
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<WideDispatchDto>(dup.AsSpan(), opts));
    }

    [Test]
    public void AttributeDenseDto_InOrderReversedSparseUnknownEntitiesAndWhitespace_ExactParity()
    {
        var opts = new XmlSerializerOptions();
        var sample = new AttributeDenseDto
        {
            A = -7,
            B = true,
            Id = 999999999999L,
            Tag = "hello & <world>",
            Rate = 2.5,
            Price = 123.45m,
            Ratio = -0.25f,
            Flags = 4096,
            CorrelationId = Guid.Parse("abcdef01-2345-6789-abcd-ef0123456789"),
            When = new DateTime(2026, 6, 15, 8, 0, 0, DateTimeKind.Utc),
            Span = TimeSpan.FromSeconds(75),
            Prio = PriorityLevel.High,
            Opt = 88,
            Raw = [1, 2, 3, 4],
            Body = "content"
        };

        byte[] inOrder = XmlSerializer.SerializeToUtf8Bytes(sample, opts);
        for (int iter = 0; iter < 5; iter++)
        {
            AttributeDenseDto? rt = XmlSerializer.Deserialize<AttributeDenseDto>(inOrder.AsSpan(), opts);
            rt.ShouldNotBeNull();
            AssertAttrDenseEqual(sample, rt!);
        }

        var plan = opts.GetTypeInfoCore(typeof(AttributeDenseDto)).FastReadPlan.ShouldBeOfType<Internal.ReflectionFastRead.FastReadPlan>();
        plan.CompiledReader.ShouldNotBeNull();

        // Reversed order + unknown attrs + entity-escaped numeric & string attrs + whitespace-padded attrs + braced Guid + xmlns decls
        byte[] reversedAndEscaped = Encoding.UTF8.GetBytes(
            """
            <AttributeDenseDto xmlns:extra="urn:ignored" extra:skip="1" unknownFirst="abc"
                               raw="AQIDBA=="
                               opt=" 88 "
                               prio="High"
                               span="PT1M15S"
                               when="2026-06-15T08:00:00Z"
                               guid="{abcdef01-2345-6789-abcd-ef0123456789}"
                               flags="&#x34;096"
                               ratio="-0.25"
                               price="&#9;123.45&#10;"
                               rate="2.5"
                               tag="hello &amp; &lt;world&gt;"
                               id="999999999999"
                               b="1"
                               unknownMid="zzz"
                               a="-7"><Body>content</Body></AttributeDenseDto>
            """);

        AttributeDenseDto? rev = XmlSerializer.Deserialize<AttributeDenseDto>(reversedAndEscaped.AsSpan(), opts);
        rev.ShouldNotBeNull();
        AssertAttrDenseEqual(sample, rev!);

        // Invalid attribute value (whitespace-padded enum or unsigned leading '+') declines cleanly to general path and throws
        byte[] paddedEnum = Encoding.UTF8.GetBytes("<AttributeDenseDto prio=\" High \" />");
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => XmlSerializer.Deserialize<AttributeDenseDto>(paddedEnum.AsSpan(), opts));

        byte[] plusUshort = Encoding.UTF8.GetBytes("<AttributeDenseDto flags=\"+5\" />");
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => XmlSerializer.Deserialize<AttributeDenseDto>(plusUshort.AsSpan(), opts));

        byte[] emptyOpt = Encoding.UTF8.GetBytes("<AttributeDenseDto opt=\"\" />");
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => XmlSerializer.Deserialize<AttributeDenseDto>(emptyOpt.AsSpan(), opts));
    }

    [Test]
    public void RequiredAttributeAndElement_EnforcedAfterCompilation()
    {
        var opts = new XmlSerializerOptions();
        byte[] valid = Encoding.UTF8.GetBytes("<RequiredDispatchDto key=\"10\"><Name>ok</Name><Extra>5</Extra></RequiredDispatchDto>");
        for (int i = 0; i < 5; i++)
        {
            RequiredDispatchDto? ok = XmlSerializer.Deserialize<RequiredDispatchDto>(valid.AsSpan(), opts);
            ok.ShouldNotBeNull();
            ok!.Key.ShouldBe(10);
            ok.Name.ShouldBe("ok");
            ok.Extra.ShouldBe(5);
        }

        byte[] missingAttr = Encoding.UTF8.GetBytes("<RequiredDispatchDto><Name>ok</Name></RequiredDispatchDto>");
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<RequiredDispatchDto>(missingAttr.AsSpan(), opts));

        byte[] missingElem = Encoding.UTF8.GetBytes("<RequiredDispatchDto key=\"10\"><Extra>5</Extra></RequiredDispatchDto>");
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<RequiredDispatchDto>(missingElem.AsSpan(), opts));
    }

    private static void AssertAttrDenseEqual(AttributeDenseDto expected, AttributeDenseDto actual)
    {
        actual.A.ShouldBe(expected.A);
        actual.B.ShouldBe(expected.B);
        actual.Id.ShouldBe(expected.Id);
        actual.Tag.ShouldBe(expected.Tag);
        actual.Rate.ShouldBe(expected.Rate);
        actual.Price.ShouldBe(expected.Price);
        actual.Ratio.ShouldBe(expected.Ratio);
        actual.Flags.ShouldBe(expected.Flags);
        actual.CorrelationId.ShouldBe(expected.CorrelationId);
        actual.When.ShouldBe(expected.When);
        actual.Span.ShouldBe(expected.Span);
        actual.Prio.ShouldBe(expected.Prio);
        actual.Opt.ShouldBe(expected.Opt);
        actual.Raw.ShouldBe(expected.Raw);
        actual.Body.ShouldBe(expected.Body);
    }
}
