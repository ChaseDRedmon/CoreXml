using System.Buffers;
using System.Runtime.InteropServices;
using System.Text;
using CoreXml.Internal;
using CoreXml.Internal.Writer;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

public sealed class WritePathRoutingTests
{
    public sealed class RoutingLeaf
    {
        [XmlAttribute("code")]
        public string Code { get; set; } = "";
        public int Count { get; set; }
        public string? Note { get; set; }
    }

    public sealed class RoutingEnvelope
    {
        public string Title { get; set; } = "";
        public RoutingLeaf? Primary { get; set; }
        public List<int> Numbers { get; set; } = [];
        public List<RoutingLeaf?> Items { get; set; } = [];
        public Dictionary<string, int> Metrics { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, List<int>> Buckets { get; set; } = new(StringComparer.Ordinal);
    }

    public sealed class RoutingEmpty
    {
        public string? Optional { get; set; }
    }

    public sealed class RoutingTextModel
    {
        [XmlAttribute("id")]
        public int Id { get; set; }
        [XmlText]
        public string Body { get; set; } = "";
    }

    public sealed class RoutingUnwrapped
    {
        [XmlElement("Entry")]
        public List<int> Entries { get; set; } = [];
    }

    [StructLayout(LayoutKind.Auto)]
    public struct RoutingPoint
    {
        public int X { get; set; }
        public int Y { get; set; }
    }

    [XmlPolymorphic]
    [XmlDerivedType(typeof(RoutingDerived), "derived")]
    public abstract class RoutingBase
    {
        public int Id { get; set; }
    }

    public sealed class RoutingDerived : RoutingBase
    {
        public string Label { get; set; } = "";
    }

    public sealed class RoutingChoiceHolder
    {
        [XmlElement("Text", typeof(string))]
        [XmlElement("Num", typeof(int))]
        public object? Choice { get; set; }

        [XmlArray("Mixed")]
        [XmlArrayItem("S", typeof(string))]
        [XmlArrayItem("N", typeof(int))]
        public List<object?> Ruled { get; set; } = [];
    }

    private sealed class DummyStringConverter : XmlConverter<string>
    {
        public override string? Read(CoreXmlReader reader, XmlSerializerOptions options) => reader.ReadElementContentAsString();
        public override void Write(CoreXmlWriter writer, string value, XmlSerializerOptions options) => writer.WriteString(value);
    }

    private sealed class TrackingNonMemoryStream(bool canWrite = true, bool throwOnWrite = false) : Stream
    {
        private readonly MemoryStream _inner = new();
        public int WriteCalls { get; private set; }
        public int FlushCalls { get; private set; }

        public byte[] ToArray() => _inner.ToArray();
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => canWrite;
        public override long Length => _inner.Length;
        public override long Position { get => _inner.Position; set => throw new NotSupportedException(); }
        public override void Flush() => FlushCalls++;
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count)
        {
            if (!canWrite) throw new NotSupportedException("Stream is not writable.");
            WriteCalls++;
            if (throwOnWrite) throw new IOException("simulated stream write failure");
            _inner.Write(buffer, offset, count);
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            if (!canWrite) throw new NotSupportedException("Stream is not writable.");
            WriteCalls++;
            if (throwOnWrite) throw new IOException("simulated stream write failure");
            _inner.Write(buffer);
        }
    }

    private static string SerializeViaGeneralCoreWriter(object value, Type type, XmlSerializerOptions options)
    {
        // Force Tier 3 WriteRoot by wrapping options with a harmless XmlVersion/IgnoreReferenceCycles-free path:
        // Use a fresh CoreUtf8XmlWriter and compare with SerializeToUtf8Bytes (which uses FastUtf8Buffer) and
        // also check indented formatting consistency.
        var fallbackOpts = new XmlSerializerOptions(options) { IgnoreReferenceCycles = true };
        fallbackOpts.MakeReadOnly();
        using var ms = new MemoryStream();
        using (var writer = CoreUtf8XmlWriter.Create(ms, fallbackOpts))
        {
            XmlSerializer.Serialize(writer, value, type, fallbackOpts);
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    [Test]
    public void PrecomputedFastPathFlags_MatchBeforeAndAfterMakeReadOnly_AcrossConfigurations()
    {
        var defaults = new XmlSerializerOptions();
        uint mutableDefault = defaults.FastPathFlags;
        defaults.MakeReadOnly();
        defaults.FastPathFlags.ShouldBe(mutableDefault);
        (defaults.FastPathFlags & XmlFastPathOptionFlags.FastWriteDataContractEligible).ShouldNotBe(0u);
        (defaults.FastPathFlags & XmlFastPathOptionFlags.FastWriteStrictEligible).ShouldNotBe(0u);
        (defaults.FastPathFlags & XmlFastPathOptionFlags.SimpleFastWriteCacheEligible).ShouldNotBe(0u);
        (defaults.FastPathFlags & XmlFastPathOptionFlags.FastReadEligible).ShouldNotBe(0u);
        (defaults.FastPathFlags & XmlFastPathOptionFlags.SimpleFastReadCacheEligible).ShouldNotBe(0u);

        var xml11 = new XmlSerializerOptions { XmlVersion = XmlVersion.Xml11 };
        xml11.MakeReadOnly();
        (xml11.FastPathFlags & XmlFastPathOptionFlags.FastWriteDataContractEligible).ShouldBe(0u);
        (xml11.FastPathFlags & XmlFastPathOptionFlags.FastReadEligible).ShouldBe(0u);

        var dcOpts = DataContractXmlTypeInfoResolver.CreateOptions();
        dcOpts.MakeReadOnly();
        (dcOpts.FastPathFlags & XmlFastPathOptionFlags.FastWriteDataContractEligible).ShouldNotBe(0u);
        (dcOpts.FastPathFlags & XmlFastPathOptionFlags.HasDataContractDateTimeOffset).ShouldNotBe(0u);
        (dcOpts.FastPathFlags & XmlFastPathOptionFlags.HasDataContractEnumConverter).ShouldNotBe(0u);
        (dcOpts.FastPathFlags & XmlFastPathOptionFlags.FastWriteStrictEligible).ShouldBe(0u);
        (dcOpts.FastPathFlags & XmlFastPathOptionFlags.FastReadEligible).ShouldNotBe(0u);

        var customConv = new XmlSerializerOptions();
        customConv.Converters.Add(new DummyStringConverter());
        customConv.MakeReadOnly();
        (customConv.FastPathFlags & XmlFastPathOptionFlags.HasCustomConverters).ShouldNotBe(0u);
        (customConv.FastPathFlags & XmlFastPathOptionFlags.FastWriteDataContractEligible).ShouldNotBe(0u);
        (customConv.FastPathFlags & XmlFastPathOptionFlags.FastWriteStrictEligible).ShouldBe(0u);

        var preserve = new XmlSerializerOptions { ReferenceHandler = XmlReferenceHandler.Preserve };
        preserve.MakeReadOnly();
        (preserve.FastPathFlags & XmlFastPathOptionFlags.FastWriteDataContractEligible).ShouldBe(0u);
        (preserve.FastPathFlags & XmlFastPathOptionFlags.FastReadEligible).ShouldBe(0u);

        var withNs = new XmlSerializerOptions { Namespaces = new XmlSerializerNamespaces([new KeyValuePair<string, string>("p", "urn:p")]) };
        withNs.MakeReadOnly();
        (withNs.FastPathFlags & XmlFastPathOptionFlags.HasNamespacePrefixes).ShouldNotBe(0u);
        (withNs.FastPathFlags & XmlFastPathOptionFlags.SimpleFastWriteCacheEligible).ShouldBe(0u);
        (withNs.FastPathFlags & XmlFastPathOptionFlags.FastWriteDataContractEligible).ShouldNotBe(0u);
    }

    [Test]
    public void BufferWriterFastPath_SupportsWriteIndented_WithExactParity()
    {
        var indentedOpts = new XmlSerializerOptions
        {
            WriteIndented = true,
            NewLine = "\n",
            IndentSize = 2,
            IndentCharacter = ' ',
            UseXsiTypeDiscriminator = true,
        };
        indentedOpts.MakeReadOnly();

        var sample = new RoutingEnvelope
        {
            Title = "Indented",
            Primary = new RoutingLeaf { Code = "A1", Count = 3, Note = "ok" },
            Numbers = [1, 2, 3],
            Items = [new RoutingLeaf { Code = "B2", Count = 4 }, null],
            Metrics = new Dictionary<string, int>(StringComparer.Ordinal) { ["x"] = 10, ["y"] = 20 },
            Buckets = new Dictionary<string, List<int>>(StringComparer.Ordinal) { ["odd"] = [1, 3] },
        };

        var bw = new ArrayBufferWriter<byte>();
        ReflectionFastWrite.TrySerializeToBufferWriterBounded(sample, typeof(RoutingEnvelope), indentedOpts, rootInfo: null, bw, int.MaxValue).ShouldBeTrue();
        string actual = Encoding.UTF8.GetString(bw.WrittenSpan);
        string expected = SerializeViaGeneralCoreWriter(sample, typeof(RoutingEnvelope), indentedOpts);
        actual.ShouldBe(expected);

        // Bounded maxBytes != int.MaxValue must still decline WriteIndented so budget estimator stays conservative.
        var boundedBw = new ArrayBufferWriter<byte>();
        ReflectionFastWrite.TrySerializeToBufferWriterBounded(sample, typeof(RoutingEnvelope), indentedOpts, rootInfo: null, boundedBw, maxBytes: 4096).ShouldBeFalse();

        // Struct typed overload
        var pt = new RoutingPoint { X = 11, Y = 22 };
        var ptBw = new ArrayBufferWriter<byte>();
        ReflectionFastWrite.TrySerializeToBufferWriterBounded(in pt, indentedOpts, rootInfo: null, ptBw, int.MaxValue).ShouldBeTrue();
        Encoding.UTF8.GetString(ptBw.WrittenSpan).ShouldBe(SerializeViaGeneralCoreWriter(pt, typeof(RoutingPoint), indentedOpts));

        // Root collection
        var rootList = new List<int> { 7, 8, 9 };
        var listBw = new ArrayBufferWriter<byte>();
        ReflectionFastWrite.TrySerializeToBufferWriterBounded(rootList, typeof(List<int>), indentedOpts, rootInfo: null, listBw, int.MaxValue).ShouldBeTrue();
        Encoding.UTF8.GetString(listBw.WrittenSpan).ShouldBe(SerializeViaGeneralCoreWriter(rootList, typeof(List<int>), indentedOpts));

        // Root override with WriteIndented
        var ovBw = new ArrayBufferWriter<byte>();
        var ov = new XmlRootOverride { RootName = "CustomRoot", RootNamespace = "urn:custom" };
        ReflectionFastWrite.TrySerializeRootOverrideToBufferWriter(sample.Primary, typeof(RoutingLeaf), ov, indentedOpts, ovBw).ShouldBeTrue();
        var fallbackOpts = new XmlSerializerOptions(indentedOpts) { IgnoreReferenceCycles = true };
        var ovExpectedBw = new ArrayBufferWriter<byte>();
        XmlSerializer.Serialize(ovExpectedBw, sample.Primary, typeof(RoutingLeaf), ov, fallbackOpts);
        Encoding.UTF8.GetString(ovBw.WrittenSpan).ShouldBe(Encoding.UTF8.GetString(ovExpectedBw.WrittenSpan));
    }

    [Test]
    public void CoreWriterFastPath_SupportsWriteIndented_AcrossAllShapes_WithExactParity()
    {
        var indentedOpts = new XmlSerializerOptions
        {
            WriteIndented = true,
            NewLine = "\n",
            IndentSize = 4,
            IndentCharacter = ' ',
            UseXsiTypeDiscriminator = true,
            DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull,
        };
        indentedOpts.MakeReadOnly();

        object[] cases =
        [
            new RoutingEnvelope
            {
                Title = "CW",
                Primary = new RoutingLeaf { Code = "K1", Count = 9, Note = null },
                Numbers = [5, 6],
                Items = [new RoutingLeaf { Code = "K2", Count = 1, Note = "n" }, null],
                Metrics = new Dictionary<string, int>(StringComparer.Ordinal) { ["a"] = 1, ["b"] = 2 },
                Buckets = new Dictionary<string, List<int>>(StringComparer.Ordinal) { ["empty"] = [], ["vals"] = [4, 5] },
            },
            new RoutingEmpty { Optional = null },
            new RoutingTextModel { Id = 42, Body = "hello" },
            new RoutingUnwrapped { Entries = [10, 20] },
            new RoutingUnwrapped { Entries = [] },
            new RoutingChoiceHolder { Choice = "picked", Ruled = ["s1", 99] },
        ];

        foreach (object item in cases)
        {
            Type type = item.GetType();
            using var ms = new MemoryStream();
            using (var writer = CoreUtf8XmlWriter.Create(ms, indentedOpts))
            {
                ReflectionFastWrite.TrySerializeToCoreWriter(writer, item, type, indentedOpts, rootInfo: null).ShouldBeTrue($"CoreWriter fast path declined {type.Name}");
            }
            string actual = Encoding.UTF8.GetString(ms.ToArray());
            string expected = SerializeViaGeneralCoreWriter(item, type, indentedOpts);
            actual.ShouldBe(expected, $"Indented CoreWriter mismatch for {type.Name}");
        }

        // Polymorphic base declared type
        RoutingBase poly = new RoutingDerived { Id = 7, Label = "sub" };
        using var polyMs = new MemoryStream();
        using (var writer = CoreUtf8XmlWriter.Create(polyMs, indentedOpts))
        {
            ReflectionFastWrite.TrySerializeToCoreWriter(writer, poly, typeof(RoutingBase), indentedOpts, rootInfo: null).ShouldBeTrue();
        }
        Encoding.UTF8.GetString(polyMs.ToArray()).ShouldBe(SerializeViaGeneralCoreWriter(poly, typeof(RoutingBase), indentedOpts));

        // Explicit XmlTypeInfo overloads on XmlSerializer.Serialize(CoreXmlWriter, ..., XmlTypeInfo)
        XmlTypeInfo<RoutingLeaf> typedInfo = indentedOpts.GetTypeInfo<RoutingLeaf>();
        var leaf = new RoutingLeaf { Code = "TI", Count = 5, Note = "info" };
        using var tiMs1 = new MemoryStream();
        using (var writer = CoreUtf8XmlWriter.Create(tiMs1, indentedOpts))
            XmlSerializer.Serialize(writer, leaf, indentedOpts, typedInfo);
        Encoding.UTF8.GetString(tiMs1.ToArray()).ShouldBe(SerializeViaGeneralCoreWriter(leaf, typeof(RoutingLeaf), indentedOpts));

        using var tiMs2 = new MemoryStream();
        using (var writer = CoreUtf8XmlWriter.Create(tiMs2, indentedOpts))
            XmlSerializer.Serialize(writer, (object)leaf, indentedOpts, (XmlTypeInfo)typedInfo);
        Encoding.UTF8.GetString(tiMs2.ToArray()).ShouldBe(SerializeViaGeneralCoreWriter(leaf, typeof(RoutingLeaf), indentedOpts));
    }

    [Test]
    public void NonMemoryStreamFastPath_EngagesForBoundedPayloads_AndFallsBackSafely()
    {
        var opts = new XmlSerializerOptions { DefaultBufferSize = 4096 };
        opts.MakeReadOnly();

        var small = new RoutingLeaf { Code = "S1", Count = 12, Note = "bounded" };
        using var smallStream = new TrackingNonMemoryStream();
        ReflectionFastWrite.TrySerializeToStream(smallStream, small, typeof(RoutingLeaf), opts, rootInfo: null).ShouldBeTrue();
        smallStream.WriteCalls.ShouldBe(1);
        Encoding.UTF8.GetString(smallStream.ToArray()).ShouldBe(XmlSerializer.Serialize(small, opts));

        // End-to-end Serialize(Stream) flushes once
        using var e2eStream = new TrackingNonMemoryStream();
        XmlSerializer.Serialize(e2eStream, small, opts);
        e2eStream.WriteCalls.ShouldBe(1);
        e2eStream.FlushCalls.ShouldBe(1);
        Encoding.UTF8.GetString(e2eStream.ToArray()).ShouldBe(XmlSerializer.Serialize(small, opts));

        // Struct + nullable struct null on non-MemoryStream
        var pt = new RoutingPoint { X = 3, Y = 4 };
        using var ptStream = new TrackingNonMemoryStream();
        ReflectionFastWrite.TrySerializeToStream(ptStream, in pt, opts, rootInfo: null).ShouldBeTrue();
        ptStream.WriteCalls.ShouldBe(1);
        Encoding.UTF8.GetString(ptStream.ToArray()).ShouldBe(XmlSerializer.Serialize(pt, opts));

        RoutingPoint? nullPt = null;
        using var nullPtStream = new TrackingNonMemoryStream();
        ReflectionFastWrite.TrySerializeToStream(nullPtStream, in nullPt, opts, rootInfo: null).ShouldBeTrue();
        Encoding.UTF8.GetString(nullPtStream.ToArray()).ShouldBe(XmlSerializer.Serialize(nullPt, opts));

        // Exceeding DefaultBufferSize declines Tier-1 single-flush and falls back cleanly
        var tinyBufOpts = new XmlSerializerOptions { DefaultBufferSize = 16 };
        tinyBufOpts.MakeReadOnly();
        using var chunkedStream = new TrackingNonMemoryStream();
        ReflectionFastWrite.TrySerializeToStream(chunkedStream, small, typeof(RoutingLeaf), tinyBufOpts, rootInfo: null).ShouldBeFalse();
        XmlSerializer.Serialize(chunkedStream, small, tinyBufOpts);
        chunkedStream.WriteCalls.ShouldBeGreaterThan(1);
        Encoding.UTF8.GetString(chunkedStream.ToArray()).ShouldBe(XmlSerializer.Serialize(small, opts));

        // Non-writable stream declines fast path and throws via general writer
        using var readOnlyStream = new TrackingNonMemoryStream(canWrite: false);
        ReflectionFastWrite.TrySerializeToStream(readOnlyStream, small, typeof(RoutingLeaf), opts, rootInfo: null).ShouldBeFalse();
        Should.Throw<NotSupportedException>(() => XmlSerializer.Serialize(readOnlyStream, small, opts));

        // Write fault propagates IOException without calling Flush
        using var faultingStream = new TrackingNonMemoryStream(throwOnWrite: true);
        Should.Throw<IOException>(() => XmlSerializer.Serialize(faultingStream, small, opts));
        faultingStream.WriteCalls.ShouldBe(1);
        faultingStream.FlushCalls.ShouldBe(0);
    }
}
