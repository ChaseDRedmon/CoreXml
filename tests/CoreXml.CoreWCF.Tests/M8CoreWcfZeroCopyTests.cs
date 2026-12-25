// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.IO;
using System.Runtime.Serialization;
using System.Text;
using CoreXml.Mtom;
using CoreXml.Serialization;
using System.Threading.Tasks;
using System.Xml;
using global::CoreWCF;
using global::CoreWCF.Channels;
using Xunit;

namespace CoreXml.CoreWCF.Tests;

[Collection(SequentialAllocationCollection.Name)]
public sealed class M8CoreWcfZeroCopyTests
{
    private static XmlDictionaryReader OpenElement(string xml, string transport)
    {
        XmlDictionaryReader reader;
        if (transport is "binary")
        {
            using var stream = new MemoryStream();
            using (var source = XmlReader.Create(new StringReader(xml)))
            using (var writer = XmlDictionaryWriter.CreateBinaryWriter(stream, null, null, false))
                writer.WriteNode(source, false);
            reader = XmlDictionaryReader.CreateBinaryReader(stream.ToArray(), XmlDictionaryReaderQuotas.Max);
        }
        else if (transport is "wrapped")
        {
            reader = XmlDictionaryReader.CreateDictionaryReader(XmlReader.Create(new StringReader(xml)));
        }
        else if (transport is "dom")
        {
            var document = new XmlDocument { PreserveWhitespace = true, XmlResolver = null };
            using (var source = XmlReader.Create(new StringReader(xml))) document.Load(source);
            reader = XmlDictionaryReader.CreateDictionaryReader(new XmlNodeReader(document));
        }
        else
        {
            reader = XmlDictionaryReader.CreateTextReader(Encoding.UTF8.GetBytes(xml), XmlDictionaryReaderQuotas.Max);
        }
        reader.MoveToContent();
        return reader;
    }

    [Theory]
    [InlineData("text")]
    [InlineData("wrapped")]
    [InlineData("binary")]
    [InlineData("dom")]
    public void ReadElementContentAsBoolean_MatchesXmlConvertParityAcrossTransports(string transport)
    {
        var coreReader = new XmlDictionaryCoreXmlReader();
        string[] values =
        [
            "true", "false", "1", "0", " true ", "\tfalse\r\n", " 1 ", " 0 ",
            "<!--ignored-->true", "<![CDATA[false]]>", "<!--a--> 1 <!--b-->",
            "", "  ", "TRUE", "False", "2", "-1", "yes", "true false"
        ];

        foreach (string val in values)
        {
            string xml = $"<r><b>{val}</b><sibling/></r>";
            using var refReader = OpenElement(xml, transport);
            refReader.ReadStartElement("r");
            string text = refReader.ReadElementContentAsString();

            Exception expectedErr = Record.Exception(() => XmlConvert.ToBoolean(text));
            bool expectedVal = expectedErr is null && XmlConvert.ToBoolean(text);

            using var srcReader = OpenElement(xml, transport);
            srcReader.ReadStartElement("r");
            coreReader.Reset(srcReader, new XmlSerializerOptions { MaxCharactersInDocument = Math.Max(16, text.Length + 32) });

            bool actualVal = false;
            Exception actualErr = Record.Exception(() => actualVal = coreReader.ReadElementContentAsBoolean());
            Assert.Equal(expectedErr?.GetType(), actualErr?.GetType());
            if (expectedErr is null)
                Assert.Equal(expectedVal, actualVal);
            Assert.True(srcReader.IsStartElement("sibling"));
            coreReader.Detach();
        }
    }

    [Fact]
    public void XmlDictionaryCoreXmlReader_QuotaScalarReads_AllocateZeroBytes()
    {
        byte[] intBytes = Encoding.UTF8.GetBytes("<n>123456</n>");
        byte[] longBytes = Encoding.UTF8.GetBytes("<n>" + new string('0', 120) + "987654321</n>");
        byte[] decBytes = Encoding.UTF8.GetBytes("<n>-42.125</n>");
        byte[] boolBytes = Encoding.UTF8.GetBytes("<n>true</n>");

        var reader = new XmlDictionaryCoreXmlReader();
        var options = new XmlSerializerOptions();

        // Warmup once so static/JIT/pool structures are initialized.
        ReadOnce(intBytes, static r => r.ReadElementContentAsInt());
        ReadOnce(longBytes, static r => r.ReadElementContentAsLong());
        ReadOnce(decBytes, static r => r.ReadElementContentAsDecimal());
        ReadOnce(boolBytes, static r => r.ReadElementContentAsBoolean());
        ReadOnce(boolBytes, static r => r.ReadElementContentAsBoolean());

        using var intInput = XmlDictionaryReader.CreateTextReader(intBytes, XmlDictionaryReaderQuotas.Max);
        using var longInput = XmlDictionaryReader.CreateTextReader(longBytes, XmlDictionaryReaderQuotas.Max);
        using var decInput = XmlDictionaryReader.CreateTextReader(decBytes, XmlDictionaryReaderQuotas.Max);
        using var boolInput = XmlDictionaryReader.CreateTextReader(boolBytes, XmlDictionaryReaderQuotas.Max);

        // Pre-position each input so allocation measurement strictly covers XmlDictionaryCoreXmlReader.
        intInput.MoveToContent();
        longInput.MoveToContent();
        decInput.MoveToContent();
        boolInput.MoveToContent();

        long beforeInt = GC.GetAllocatedBytesForCurrentThread();
        reader.Reset(intInput, options);
        int i = reader.ReadElementContentAsInt();
        reader.Detach();
        long allocInt = GC.GetAllocatedBytesForCurrentThread() - beforeInt;

        long beforeLong = GC.GetAllocatedBytesForCurrentThread();
        reader.Reset(longInput, options);
        long l = reader.ReadElementContentAsLong();
        reader.Detach();
        long allocLong = GC.GetAllocatedBytesForCurrentThread() - beforeLong;

        long beforeDec = GC.GetAllocatedBytesForCurrentThread();
        reader.Reset(decInput, options);
        decimal d = reader.ReadElementContentAsDecimal();
        reader.Detach();
        long allocDec = GC.GetAllocatedBytesForCurrentThread() - beforeDec;

        long beforeBool = GC.GetAllocatedBytesForCurrentThread();
        reader.Reset(boolInput, options);
        bool b = reader.ReadElementContentAsBoolean();
        reader.Detach();
        long allocBool = GC.GetAllocatedBytesForCurrentThread() - beforeBool;

        Assert.Equal(123456, i);
        Assert.Equal(987654321L, l);
        Assert.Equal(-42.125m, d);
        Assert.True(b);
        Assert.True(
            allocInt == 0 && allocLong == 0 && allocDec == 0 && allocBool == 0,
            $"Expected 0 allocations, got int={allocInt}, long={allocLong}, dec={allocDec}, bool={allocBool}.");

        void ReadOnce<T>(byte[] xml, Func<XmlDictionaryCoreXmlReader, T> read)
        {
            using var input = XmlDictionaryReader.CreateTextReader(xml, XmlDictionaryReaderQuotas.Max);
            input.MoveToContent();
            reader.Reset(input, options);
            _ = read(reader);
            reader.Detach();
        }
    }

    [Fact]
    public void StxMtomXmlDictionaryWriter_WriteBase64_PoolsAttachmentBuffer_WithoutLargeHeapCopy()
    {
        const int payloadSize = 64 * 1024;
        byte[] source = new byte[payloadSize];
        for (int i = 0; i < source.Length; i++)
            source[i] = unchecked((byte)(i * 31 + 7));
        byte[] expected = source.ToArray();

        // Warmup once
        RunWriteBase64((byte[])source.Clone());

        byte[] working = (byte[])source.Clone();
        var resolver = new XmlInMemoryXopResolver();
        using var ms = new MemoryStream();
        using var inner = XmlDictionaryWriter.CreateTextWriter(ms, Encoding.UTF8, ownsStream: false);
        using var mtom = new CoreXmlMtomXmlDictionaryWriter(inner, resolver, thresholdBytes: 256);
        try
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            mtom.WriteStartElement("Root");
            mtom.WriteBase64(working, 0, working.Length);
            Array.Clear(working);
            mtom.WriteEndElement();
            mtom.Flush();
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

            string cid = Assert.Single(resolver.ContentIds);
            Assert.True(resolver.TryReadAttachmentBytes(cid, out ReadOnlyMemory<byte> stored));
            Assert.Equal(expected, stored.ToArray());
            // Must not allocate a 64 KiB byte[] copy.
            Assert.True(allocated < 4096, $"Expected pooled WriteBase64 without 64 KiB array copy, allocated {allocated} bytes.");
        }
        finally
        {
            mtom.ReturnRentedBuffers();
        }

        static void RunWriteBase64(byte[] working)
        {
            var resolver = new XmlInMemoryXopResolver();
            using var ms = new MemoryStream();
            using var inner = XmlDictionaryWriter.CreateTextWriter(ms, Encoding.UTF8, ownsStream: false);
            using var mtom = new CoreXmlMtomXmlDictionaryWriter(inner, resolver, thresholdBytes: 256);
            try
            {
                mtom.WriteStartElement("Root");
                mtom.WriteBase64(working, 0, working.Length);
                mtom.WriteEndElement();
                mtom.Flush();
            }
            finally
            {
                mtom.ReturnRentedBuffers();
            }
        }
    }

    [Fact]
    public async Task StxMtomEncoder_WriteMessageAndAsync_KeepPooledAttachmentsValidUntilComplete()
    {
        var binding = new CoreXmlMtomMessageEncodingBindingElement(MessageVersion.Soap12WSAddressing10, Encoding.UTF8)
        {
            MtomThresholdBytes = 128
        };
        MessageEncoder encoder = binding.CreateMessageEncoderFactory().Encoder;
        var bufferManager = BufferManager.CreateBufferManager(1024 * 1024, 512 * 1024);

        byte[] part1 = new byte[2048];
        byte[] part2 = new byte[4096];
        Array.Fill(part1, (byte)0x3C);
        Array.Fill(part2, (byte)0xA5);

        using Message syncMsg = Message.CreateMessage(
            MessageVersion.Soap12WSAddressing10,
            "urn:test",
            new MutatingMultiAttachmentBodyWriter(part1, part2));
        ArraySegment<byte> syncWire = encoder.WriteMessage(syncMsg, maxMessageSize: 64 * 1024, bufferManager, messageOffset: 0);
        try
        {
            using var syncStream = new MemoryStream(syncWire.Array!, syncWire.Offset, syncWire.Count, writable: false);
            using XmlMtomPackageReader syncPkg = XmlMtomPackageReader.Read(syncStream, encoder.ContentType, binding.Limits);
            string[] syncCids = [.. syncPkg.AttachmentContentIds];
            Assert.Equal(2, syncCids.Length);
            Assert.True(syncPkg.Resolver.TryReadAttachmentBytes(syncCids[0], out ReadOnlyMemory<byte> s1));
            Assert.True(syncPkg.Resolver.TryReadAttachmentBytes(syncCids[1], out ReadOnlyMemory<byte> s2));
            Assert.Equal(part1, s1.ToArray());
            Assert.Equal(part2, s2.ToArray());
        }
        finally
        {
            bufferManager.ReturnBuffer(syncWire.Array!);
        }

        using Message asyncMsg = Message.CreateMessage(
            MessageVersion.Soap12WSAddressing10,
            "urn:test",
            new MutatingMultiAttachmentBodyWriter(part1, part2));
        using var asyncStream = new MemoryStream();
        await encoder.WriteMessageAsync(asyncMsg, asyncStream);
        asyncStream.Position = 0;
        using XmlMtomPackageReader asyncPkg = await XmlMtomPackageReader.ReadAsync(asyncStream, encoder.ContentType, binding.Limits);
        string[] asyncCids = [.. asyncPkg.AttachmentContentIds];
        Assert.Equal(2, asyncCids.Length);
        Assert.True(asyncPkg.Resolver.TryReadAttachmentBytes(asyncCids[0], out ReadOnlyMemory<byte> a1));
        Assert.True(asyncPkg.Resolver.TryReadAttachmentBytes(asyncCids[1], out ReadOnlyMemory<byte> a2));
        Assert.Equal(part1, a1.ToArray());
        Assert.Equal(part2, a2.ToArray());

        // Zero maxMessageSize fails closed with QuotaExceededException.
        using Message zeroMsg = Message.CreateMessage(MessageVersion.Soap12WSAddressing10, "urn:test", new MutatingMultiAttachmentBodyWriter(part1, part2));
        Assert.Throws<QuotaExceededException>(() => encoder.WriteMessage(zeroMsg, maxMessageSize: 0, bufferManager, messageOffset: 0));
    }

    [Fact]
    public async Task StxMtomEncoder_NonMtomReadMessage_ZeroCopy_And_DefersBufferReturnUntilClose()
    {
        var binding = new CoreXmlMtomMessageEncodingBindingElement(MessageVersion.Soap12WSAddressing10, Encoding.UTF8);
        binding.ReaderQuotas.MaxStringContentLength = 128 * 1024;
        MessageEncoder encoder = binding.CreateMessageEncoderFactory().Encoder;
        var bufferManager = new TrackingBufferManager();

        string pad = new('a', 64 * 1024);
        byte[] soapBytes = Encoding.UTF8.GetBytes(
            "<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\"><s:Body><Echo>" +
            pad +
            "</Echo></s:Body></s:Envelope>");

        // Warmup ReadMessage
        using (RunSyncRead(soapBytes, bufferManager)) { }
        bufferManager.ResetCounts();

        byte[] rented = bufferManager.TakeBuffer(soapBytes.Length + 16);
        Buffer.BlockCopy(soapBytes, 0, rented, 8, soapBytes.Length);
        var segment = new ArraySegment<byte>(rented, 8, soapBytes.Length);

        long beforeSync = GC.GetAllocatedBytesForCurrentThread();
        Message msg = encoder.ReadMessage(segment, bufferManager, "application/soap+xml; charset=utf-8");
        long syncAllocated = GC.GetAllocatedBytesForCurrentThread() - beforeSync;

        // Buffer must NOT be returned until Message is closed.
        Assert.Equal(0, bufferManager.ReturnCount);
        Assert.True(syncAllocated < 16 * 1024, $"Expected zero-copy ReadMessage without 64 KiB buffer copy, allocated {syncAllocated} bytes.");
        using (msg)
        {
            using XmlDictionaryReader bodyReader = msg.GetReaderAtBodyContents();
            Assert.Equal("Echo", bodyReader.LocalName);
            Assert.Equal(pad, bodyReader.ReadElementContentAsString());
        }
        Assert.Equal(1, bufferManager.ReturnCount);

        // Non-MTOM ReadMessageAsync uses bounded XmlPooledBufferWriter without MemoryStream double-buffering.
        using var stream = new MemoryStream(soapBytes, writable: false);
        using Message asyncMsg = await encoder.ReadMessageAsync(stream, maxSizeOfHeaders: 4096, contentType: "application/soap+xml; charset=utf-8");
        using (XmlDictionaryReader bodyReader = asyncMsg.GetReaderAtBodyContents())
        {
            Assert.Equal("Echo", bodyReader.LocalName);
            Assert.Equal(pad, bodyReader.ReadElementContentAsString());
        }

        Message RunSyncRead(byte[] payload, BufferManager manager)
        {
            byte[] buf = manager.TakeBuffer(payload.Length + 16);
            Buffer.BlockCopy(payload, 0, buf, 8, payload.Length);
            return encoder.ReadMessage(new ArraySegment<byte>(buf, 8, payload.Length), manager, "application/soap+xml; charset=utf-8");
        }
    }

    [Fact]
    public void StxXmlSerializer_ReusesFrozenContextOptionsWhenInvariantsMatch_AndZeroAllocEmptyParts()
    {
        // 1. Context already configured with SOAP invariants: GetContextPartOptions reuses context.Options directly.
        var matchingOptions = new XmlSerializerOptions
        {
            UseXsiTypeDiscriminator = true,
            WriteIndented = false,
            AllowDtd = false,
            ExternalDtdResolver = null,
            TypeDiscriminatorAttribute = null,
        };
        var matchingContext = new P23CoreWcfTestContext(matchingOptions);

        // Warmup context.Options and GetContextPartOptions past Tier-1 JIT threshold
        for (int i = 0; i < 40; i++)
            _ = CoreXmlWcfSerializer.GetContextPartOptions(matchingContext);

        long beforeOpts = GC.GetAllocatedBytesForCurrentThread();
        XmlSerializerOptions resolvedMatching = CoreXmlWcfSerializer.GetContextPartOptions(matchingContext);
        long optsAllocated = GC.GetAllocatedBytesForCurrentThread() - beforeOpts;

        Assert.Same(matchingContext.Options, resolvedMatching);
        Assert.Equal(0, optsAllocated);

        // 2. Context with non-matching defaults does NOT mutate caller options and enforces SOAP invariants on clone.
        var defaultContext = new P23CoreWcfTestContext();
        Assert.False(defaultContext.Options.UseXsiTypeDiscriminator);
        XmlSerializerOptions resolvedDefault = CoreXmlWcfSerializer.GetContextPartOptions(defaultContext);
        Assert.NotSame(defaultContext.Options, resolvedDefault);
        Assert.True(resolvedDefault.UseXsiTypeDiscriminator);
        Assert.False(defaultContext.Options.UseXsiTypeDiscriminator);

        // 3. Empty body/headers deserialization uses cached empty arrays (0-byte allocation for results array).
        var serializer = new CoreXmlWcfSerializer(
            rootName: "Ping",
            rootNamespace: "http://tempuri.org/",
            hasReturnValue: false,
            bodyParts: null,
            headerParts: null,
            isTypedMessage: false,
            matchingContext);

        byte[] emptyBodyXml = Encoding.UTF8.GetBytes("<Ping xmlns=\"http://tempuri.org/\"></Ping>");
        byte[] emptyHdrXml = Encoding.UTF8.GetBytes("<Headers xmlns=\"http://tempuri.org/\"></Headers>");

        using var bodyReader = XmlDictionaryReader.CreateTextReader(emptyBodyXml, XmlDictionaryReaderQuotas.Max);
        bodyReader.MoveToContent();
        Assert.Null(serializer.DeserializeBody(bodyReader, []));

        using var hdrReader = XmlDictionaryReader.CreateTextReader(emptyHdrXml, XmlDictionaryReaderQuotas.Max);
        hdrReader.MoveToContent();
        object[] headers = serializer.DeserializeHeaders(hdrReader);
        Assert.Same(Array.Empty<object>(), headers);
    }

    [Fact]
    public void DataContractDateTimeOffsetConverter_RoundTripsUtcUnspecifiedAndOffsetForms()
    {
        var dto = new DateTimeOffset(2026, 8, 20, 9, 45, 12, 345, TimeSpan.FromHours(-5));
        using var ms = new MemoryStream();
        using (var xw = XmlDictionaryWriter.CreateTextWriter(ms, Encoding.UTF8, ownsStream: false))
        {
            using (var cw = new XmlDictionaryCoreXmlWriter())
            {
                cw.Reset(xw);
                cw.WriteStartElement(null, "PlacedAt", "urn:test");
                DataContractDateTimeOffsetConverter.Instance.Write(cw, dto, new XmlSerializerOptions());
                cw.WriteEndElement();
                cw.Detach();
            }
            xw.Flush();
        }

        ms.Position = 0;
        using (var xr = XmlDictionaryReader.CreateTextReader(ms, XmlDictionaryReaderQuotas.Max))
        {
            xr.MoveToContent();
            using var cr = new XmlDictionaryCoreXmlReader();
            cr.Reset(xr);
            DateTimeOffset roundTrip = DataContractDateTimeOffsetConverter.Instance.Read(cr, new XmlSerializerOptions());
            Assert.Equal(dto, roundTrip);
            Assert.Equal(dto.Offset, roundTrip.Offset);
        }

        // Also test unspecified DateTime and explicit +02:00 offset inside <DateTime> element.
        const string dcNs = "http://schemas.datacontract.org/2004/07/System";
        string[] cases =
        [
            $"<PlacedAt><DateTime xmlns=\"{dcNs}\">2026-08-20T14:45:00</DateTime><OffsetMinutes xmlns=\"{dcNs}\">120</OffsetMinutes></PlacedAt>",
            $"<PlacedAt><DateTime xmlns=\"{dcNs}\">2026-08-20T16:45:00+02:00</DateTime><OffsetMinutes xmlns=\"{dcNs}\">120</OffsetMinutes></PlacedAt>"
        ];
        foreach (string xml in cases)
        {
            using var xr = XmlDictionaryReader.CreateTextReader(Encoding.UTF8.GetBytes(xml), XmlDictionaryReaderQuotas.Max);
            xr.MoveToContent();
            using var cr = new XmlDictionaryCoreXmlReader();
            cr.Reset(xr);
            DateTimeOffset parsed = DataContractDateTimeOffsetConverter.Instance.Read(cr, new XmlSerializerOptions());
            Assert.Equal(new DateTimeOffset(2026, 8, 20, 16, 45, 0, TimeSpan.FromHours(2)), parsed);
        }
    }

    private sealed class TrackingBufferManager : BufferManager
    {
        public int ReturnCount { get; private set; }
        public void ResetCounts() => ReturnCount = 0;
        public override void Clear() { }
        public override void ReturnBuffer(byte[] buffer) => ReturnCount++;
        public override byte[] TakeBuffer(int bufferSize) => new byte[bufferSize];
    }

    private sealed class MutatingMultiAttachmentBodyWriter(byte[] first, byte[] second) : BodyWriter(isBuffered: true)
    {
        protected override void OnWriteBodyContents(XmlDictionaryWriter writer)
        {
            byte[] scratch = new byte[Math.Max(first.Length, second.Length)];
            writer.WriteStartElement("Payload", "urn:test");

            writer.WriteStartElement("Part1", "urn:test");
            Buffer.BlockCopy(first, 0, scratch, 0, first.Length);
            writer.WriteBase64(scratch, 0, first.Length);
            writer.WriteEndElement();

            // Overwrite scratch before writing second part to detect premature buffer reuse.
            writer.WriteStartElement("Part2", "urn:test");
            Buffer.BlockCopy(second, 0, scratch, 0, second.Length);
            writer.WriteBase64(scratch, 0, second.Length);
            writer.WriteEndElement();

            Array.Clear(scratch);
            writer.WriteEndElement();
        }
    }
}
