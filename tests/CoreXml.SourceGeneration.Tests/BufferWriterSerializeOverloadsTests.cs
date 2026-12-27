using System.Buffers;
using CoreXml;
using CoreXml.Serialization;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class BufferWriterSerializeOverloadsTests
{
    public sealed class BufferSample
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
    }

    [Test]
    public void Serialize_to_IBufferWriter_generic_and_untyped_options_match_SerializeToUtf8Bytes()
    {
        var sample = new BufferSample { Id = 42, Name = "alpha & β" };
        var opts = new XmlSerializerOptions { WriteIndented = false };
        byte[] expected = XmlSerializer.SerializeToUtf8Bytes(sample, opts);

        var genericBuf = new ArrayBufferWriter<byte>(64);
        XmlSerializer.Serialize(genericBuf, sample, opts);
        genericBuf.WrittenSpan.ToArray().ShouldBe(expected);

        var untypedBuf = new ArrayBufferWriter<byte>(64);
        XmlSerializer.Serialize(untypedBuf, sample, typeof(BufferSample), opts);
        untypedBuf.WrittenSpan.ToArray().ShouldBe(expected);

        // Indented fallback path (non-fast-write)
        var indentedOpts = new XmlSerializerOptions { WriteIndented = true };
        byte[] expectedIndented = XmlSerializer.SerializeToUtf8Bytes(sample, indentedOpts);
        var indentedBuf = new ArrayBufferWriter<byte>(64);
        XmlSerializer.Serialize(indentedBuf, sample, indentedOpts);
        indentedBuf.WrittenSpan.ToArray().ShouldBe(expectedIndented);

        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => XmlSerializer.Serialize<BufferSample>((IBufferWriter<byte>)null!, sample, opts));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => XmlSerializer.Serialize((IBufferWriter<byte>)null!, sample, typeof(BufferSample), opts));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => XmlSerializer.Serialize(genericBuf, sample, (Type)null!, opts));
    }

    [Test]
    public void Serialize_to_IBufferWriter_with_XmlSerializerContext_matches_SerializeToUtf8Bytes()
    {
        var model = new DcNoParamlessCtor("buf-ctx");
        P20DataContractGenContext ctx = P20DataContractGenContext.Default;
        byte[] expected = XmlSerializer.SerializeToUtf8Bytes(model, ctx);

        var genericBuf = new ArrayBufferWriter<byte>(64);
        XmlSerializer.Serialize(genericBuf, model, ctx);
        genericBuf.WrittenSpan.ToArray().ShouldBe(expected);

        var untypedBuf = new ArrayBufferWriter<byte>(64);
        XmlSerializer.Serialize(untypedBuf, model, typeof(DcNoParamlessCtor), ctx);
        untypedBuf.WrittenSpan.ToArray().ShouldBe(expected);

        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => XmlSerializer.Serialize<DcNoParamlessCtor>((IBufferWriter<byte>)null!, model, ctx));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => XmlSerializer.Serialize(genericBuf, model, (XmlSerializerContext)null!));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => XmlSerializer.Serialize(genericBuf, model, typeof(DcNoParamlessCtor), (XmlSerializerContext)null!));
    }
}
