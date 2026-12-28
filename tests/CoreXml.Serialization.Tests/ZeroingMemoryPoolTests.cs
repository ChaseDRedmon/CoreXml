using System.Buffers;
using System.Runtime.InteropServices;
using System.Text;
using CoreXml.Internal;
using CoreXml.Serialization;
using CoreXml.TestSupport;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Serialization.Tests;

[TestFixture]
public sealed class ZeroingMemoryPoolTests
{
    [Test]
    public void Rent_And_Dispose_Zeros_Rented_Bytes_And_Handles_Edge_Sizes()
    {
        ZeroingMemoryPool pool = ZeroingMemoryPool.Instance;
        pool.MaxBufferSize.ShouldBe(Array.MaxLength);

        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => pool.Rent(-2));

        using (IMemoryOwner<byte> empty = pool.Rent(0))
        {
            empty.Memory.Length.ShouldBe(0);
        }

        using (IMemoryOwner<byte> def = pool.Rent(-1))
        {
            def.Memory.Length.ShouldBeGreaterThanOrEqualTo(4096);
        }

        foreach (int size in new[] { 128, 4096, 8192 })
        {
            IMemoryOwner<byte> owner = pool.Rent(size);
            Memory<byte> mem = owner.Memory;
            mem.Length.ShouldBeGreaterThanOrEqualTo(size);
            MemoryMarshal.TryGetArray((ReadOnlyMemory<byte>)mem, out ArraySegment<byte> seg).ShouldBeTrue();
            seg.Array.ShouldNotBeNull();

            byte[] backing = seg.Array;
            backing.AsSpan().Fill(0xA5);

            owner.Dispose();
            owner.Dispose(); // double-dispose must be safe

            ShouldlyTestExtensions.ShouldThrowExact<ObjectDisposedException>(() => _ = owner.Memory);

            for (int i = 0; i < backing.Length; i++)
                backing[i].ShouldBe((byte)0, $"Expected rented array byte {i} to be zeroed on Dispose for size {size}.");
        }
    }

    [XmlRoot("SamplePayload")]
    public sealed class SamplePayload
    {
        public string? Secret { get; set; }
    }

    [Test]
    public async Task DeserializeAsync_Utf16Le_Valid_And_Malformed_Work_With_ZeroingMemoryPool()
    {
        byte[] validUtf16 = Encoding.Unicode.GetBytes("<?xml version=\"1.0\" encoding=\"utf-16\"?><SamplePayload><Secret>PHI-TEST-VALUE-9988</Secret></SamplePayload>");
        using (var ms = new MemoryStream())
        {
            ms.Write(Encoding.Unicode.GetPreamble());
            ms.Write(validUtf16);
            ms.Position = 0;

            SamplePayload? result = await XmlSerializer.DeserializeAsync<SamplePayload>(ms);
            result.ShouldNotBeNull();
            result.Secret.ShouldBe("PHI-TEST-VALUE-9988");
        }

        byte[] invalidUtf16 = Encoding.Unicode.GetBytes("<?xml version=\"1.0\" encoding=\"utf-16\"?><SamplePayload><Secret>UNCLOSED");
        using (var badMs = new MemoryStream())
        {
            badMs.Write(Encoding.Unicode.GetPreamble());
            badMs.Write(invalidUtf16);
            badMs.Position = 0;

            await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () =>
                await XmlSerializer.DeserializeAsync<SamplePayload>(badMs));
        }
    }
}
