using System.Buffers;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class BufferWriterSerializeOverloadsTests
{
    public sealed class BufferSample
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
    }

    [Fact]
    public void Serialize_to_IBufferWriter_generic_and_untyped_options_match_SerializeToUtf8Bytes()
    {
        var sample = new BufferSample { Id = 42, Name = "alpha & β" };
        var opts = new XmlSerializerOptions { WriteIndented = false };
        byte[] expected = XmlSerializer.SerializeToUtf8Bytes(sample, opts);

        var genericBuf = new ArrayBufferWriter<byte>(64);
        XmlSerializer.Serialize(genericBuf, sample, opts);
        Assert.Equal(expected, genericBuf.WrittenSpan.ToArray());

        var untypedBuf = new ArrayBufferWriter<byte>(64);
        XmlSerializer.Serialize(untypedBuf, sample, typeof(BufferSample), opts);
        Assert.Equal(expected, untypedBuf.WrittenSpan.ToArray());

        // Indented fallback path (non-fast-write)
        var indentedOpts = new XmlSerializerOptions { WriteIndented = true };
        byte[] expectedIndented = XmlSerializer.SerializeToUtf8Bytes(sample, indentedOpts);
        var indentedBuf = new ArrayBufferWriter<byte>(64);
        XmlSerializer.Serialize(indentedBuf, sample, indentedOpts);
        Assert.Equal(expectedIndented, indentedBuf.WrittenSpan.ToArray());

        Assert.Throws<ArgumentNullException>(() => XmlSerializer.Serialize<BufferSample>((IBufferWriter<byte>)null!, sample, opts));
        Assert.Throws<ArgumentNullException>(() => XmlSerializer.Serialize((IBufferWriter<byte>)null!, sample, typeof(BufferSample), opts));
        Assert.Throws<ArgumentNullException>(() => XmlSerializer.Serialize(genericBuf, sample, (Type)null!, opts));
    }

    [Fact]
    public void Serialize_to_IBufferWriter_with_XmlSerializerContext_matches_SerializeToUtf8Bytes()
    {
        var model = new DcNoParamlessCtor("buf-ctx");
        P20DataContractGenContext ctx = P20DataContractGenContext.Default;
        byte[] expected = XmlSerializer.SerializeToUtf8Bytes(model, ctx);

        var genericBuf = new ArrayBufferWriter<byte>(64);
        XmlSerializer.Serialize(genericBuf, model, ctx);
        Assert.Equal(expected, genericBuf.WrittenSpan.ToArray());

        var untypedBuf = new ArrayBufferWriter<byte>(64);
        XmlSerializer.Serialize(untypedBuf, model, typeof(DcNoParamlessCtor), ctx);
        Assert.Equal(expected, untypedBuf.WrittenSpan.ToArray());

        Assert.Throws<ArgumentNullException>(() => XmlSerializer.Serialize<DcNoParamlessCtor>((IBufferWriter<byte>)null!, model, ctx));
        Assert.Throws<ArgumentNullException>(() => XmlSerializer.Serialize(genericBuf, model, (XmlSerializerContext)null!));
        Assert.Throws<ArgumentNullException>(() => XmlSerializer.Serialize(genericBuf, model, typeof(DcNoParamlessCtor), (XmlSerializerContext)null!));
    }
}
