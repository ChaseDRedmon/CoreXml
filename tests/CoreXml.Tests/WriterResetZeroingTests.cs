using System.Buffers;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

[TestFixture]
public sealed class WriterResetZeroingTests
{
    [Test]
    public void Utf8XmlStreamWriter_Stage_Reset_Zeros_Written_And_Reserved_Scratch_Bytes()
    {
        using var stage = new Utf8XmlStreamWriter.Stage(8192);
        Span<byte> span = stage.GetSpan(128);
        "SENSITIVE-PAYLOAD-TOKEN-123456"u8.CopyTo(span);
        stage.Advance(30);

        // Also write into reserved scratch beyond sizeHint without advancing.
        Span<byte> scratch = stage.GetSpan(0);
        "UNADVANCED-SCRATCH-SECRET-BEYOND-SIZEHINT"u8.CopyTo(scratch[128..]);

        MemoryMarshal.TryGetArray(stage.WrittenMemory, out ArraySegment<byte> seg).ShouldBeTrue();
        byte[] backing = seg.Array!;

        stage.Reset();
        stage.Count.ShouldBe(0);

        for (int i = 0; i < 200; i++)
            backing[i].ShouldBe((byte)0, $"Expected Stage byte {i} to be zeroed after Reset().");
    }

    [Test]
    public void Utf8XmlStreamWriter_Stage_GetSpan_CapsExposedSlice_ToRequestedSizeHint()
    {
        using var stage = new Utf8XmlStreamWriter.Stage(65536);
        Span<byte> exact = stage.GetSpan(32);
        exact.Length.ShouldBe(32);
        "SECRET-32-BYTE-PAYLOAD-123456789"u8.CopyTo(exact);
        stage.Advance(32);

        MemoryMarshal.TryGetArray(stage.WrittenMemory, out ArraySegment<byte> seg).ShouldBeTrue();
        byte[] backing = seg.Array!;
        backing.Length.ShouldBeGreaterThanOrEqualTo(4096);

        // Sentinel outside exposed slice verifies Reset() does not scrub untouched full 4 KiB+ capacity.
        backing[1024] = 0xA5;

        stage.Reset();
        stage.Count.ShouldBe(0);
        for (int i = 0; i < 32; i++)
            backing[i].ShouldBe((byte)0, $"Expected exposed Stage byte {i} to be zeroed after Reset().");
        backing[1024].ShouldBe((byte)0xA5);

        // Default sizeHint=0 exposes a bounded 256-byte scratch slice rather than full 64 KiB capacity.
        Span<byte> defaultSlice = stage.GetSpan(0);
        defaultSlice.Length.ShouldBe(256);
        stage.Reset();
    }

    [Test]
    public void Utf8XmlWriter_Reset_Zeros_Element_And_Pending_Attribute_Arenas_And_Allows_Reuse()
    {
        var sink = new ArrayBufferWriter<byte>();
        var opts = new XmlWriterOptions { NamespaceMode = true };
        using var writer = new Utf8XmlWriter(sink, opts);

        writer.StartElement("p:Envelope");
        writer.Attribute("xmlns:p", "urn:test:secret");
        writer.AttributeUtf8("patientId", "SECRET-MRN-987654321"u8);
        writer.StartElement("p:Child");
        writer.AttributeUtf8("note", "SENSITIVE-DIAGNOSIS-NOTE"u8);
        writer.EndElement();
        writer.EndElement();
        writer.Complete();

        FieldInfo elemArenaField = typeof(Utf8XmlWriter).GetField("_elementNameArena", BindingFlags.NonPublic | BindingFlags.Instance)!;
        FieldInfo attrArenaField = typeof(Utf8XmlWriter).GetField("_pendingAttrArena", BindingFlags.NonPublic | BindingFlags.Instance)!;

        byte[]? elemArena = (byte[]?)elemArenaField.GetValue(writer);
        byte[]? attrArena = (byte[]?)attrArenaField.GetValue(writer);

        writer.Reset();

        if (elemArena is not null)
        {
            for (int i = 0; i < elemArena.Length; i++)
                elemArena[i].ShouldBe((byte)0, $"Expected _elementNameArena[{i}] to be zeroed after Reset().");
        }
        if (attrArena is not null)
        {
            for (int i = 0; i < attrArena.Length; i++)
                attrArena[i].ShouldBe((byte)0, $"Expected _pendingAttrArena[{i}] to be zeroed after Reset().");
        }

        // Reuse writer cleanly for a second document.
        sink.Clear();
        writer.StartElement("p:Ok");
        writer.Attribute("xmlns:p", "urn:test:ok");
        writer.Attribute("id", "2");
        writer.EndElement();
        writer.Complete();

        Encoding.UTF8.GetString(sink.WrittenSpan).ShouldBe("<p:Ok xmlns:p=\"urn:test:ok\" id=\"2\"/>");
    }
}
