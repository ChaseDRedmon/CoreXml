using System.Buffers;
using System.Diagnostics;
using System.IO.Pipelines;
using System.Text;
using CoreXml;
using CoreXml.Serialization;
using StxSerializer = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.FuzzRegressions;

[XmlRoot("Leaf")]
public sealed class P30FuzzLeaf
{
    [XmlElement("Text")]
    public string? Text { get; set; }

    [XmlElement("NullableValue")]
    public string? NullableValue { get; set; }
}

[XmlRoot("H03Root")]
public sealed class P30FuzzH03Root
{
    [XmlAttribute("a")]
    public string? A { get; set; }

    [XmlElement("Child")]
    public string? Child { get; set; }
}

public sealed class P30CoreDosFuzzRegressions
{
    [Test]
    public async Task H02_AsyncStreaming_DeepWideXmlnsAndPrefixedAttributes_BoundedTime_StreamAndPipe()
    {
        var options = new XmlSerializerOptions { MaxDepth = 128 };
        await using (var warm = new MemoryStream("<P30FuzzDeepNode><Value>w</Value></P30FuzzDeepNode>"u8.ToArray()))
        {
            _ = await StxSerializer.DeserializeAsync<P30FuzzDeepNode>(warm, options);
        }

        // 63 ancestor elements x 256 xmlns declarations (16,128 active bindings) + depth-64 leaf with 256 prefixed attributes.
        byte[] typedPayload = BuildRecursiveDeepXml(depth: 64, xmlnsPerLevel: 256, leafPrefixedAttrs: 256);

        var swStream = Stopwatch.StartNew();
        await using (var ms = new MemoryStream(typedPayload, writable: false))
        {
            P30FuzzDeepNode? node = await StxSerializer.DeserializeAsync<P30FuzzDeepNode>(ms, options);
            swStream.Stop();
            node.ShouldNotBeNull();
            (swStream.ElapsedMilliseconds < 2_500).ShouldBeTrue($"Stream DeserializeAsync took {swStream.ElapsedMilliseconds} ms");
            P30FuzzDeepNode cur = node!;
            for (int d = 0; d < 63; d++)
            {
                cur.Child.ShouldNotBeNull();
                cur = cur.Child!;
            }
            cur.Value.ShouldBe("leaf-ok");
        }

        var pipe = new Pipe(new PipeOptions(pauseWriterThreshold: 0, resumeWriterThreshold: 0));
        await pipe.Writer.WriteAsync(typedPayload);
        await pipe.Writer.CompleteAsync();
        var swPipe = Stopwatch.StartNew();
        P30FuzzDeepNode? pipeNode = await StxSerializer.DeserializeAsync<P30FuzzDeepNode>(pipe.Reader, options);
        swPipe.Stop();
        pipeNode.ShouldNotBeNull();
        (swPipe.ElapsedMilliseconds < 2_500).ShouldBeTrue($"PipeReader DeserializeAsync took {swPipe.ElapsedMilliseconds} ms");
    }

    [Test]
    public async Task H02_AsyncStreaming_DuplicateExpandedAttrAndBindingCap_FailClosed()
    {
        byte[] dupXml = "<P30FuzzLeaf xmlns:a=\"urn:same\" xmlns:b=\"urn:same\" a:Dup=\"1\" b:Dup=\"2\"><Text>x</Text></P30FuzzLeaf>"u8.ToArray();
        await using (var ms = new MemoryStream(dupXml, writable: false))
        {
            await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () =>
                await StxSerializer.DeserializeAsync<P30FuzzLeaf>(ms));
        }

        // > 65,536 active namespace bindings (260 levels x 256 xmlns = 66,560)
        var sb = new StringBuilder(260 * 256 * 18);
        for (int d = 0; d < 260; d++)
        {
            sb.Append("<P30FuzzDeepNode");
            for (int i = 0; i < 256; i++)
                sb.Append(" xmlns:p").Append(d).Append('_').Append(i).Append("=\"u").Append(i).Append('"');
            sb.Append('>');
        }
        for (int d = 0; d < 260; d++)
            sb.Append("</P30FuzzDeepNode>");

        byte[] overCapXml = Encoding.UTF8.GetBytes(sb.ToString());
        await using var overMs = new MemoryStream(overCapXml, writable: false);
        XmlProcessingException ex = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () =>
            await StxSerializer.DeserializeAsync<P30FuzzDeepNode>(overMs, new XmlSerializerOptions { MaxDepth = 300 }));
        ex.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxNamespaceDeclarationsExceeded);
    }

    [Test]
    public void H03_FiftyThousandXmlnsAndXsiNil_BoundedLinearTimeAndExactSemantics()
    {
        var sbAttrs = new StringBuilder(50_000 * 18 + 64);
        sbAttrs.Append("<H03Root a=\"1\"");
        for (int i = 0; i < 50_000; i++)
            sbAttrs.Append(" xmlns:p").Append(i).Append("=\"u\"");
        sbAttrs.Append("><Child>ok</Child></H03Root>");
        byte[] manyXmlns = Encoding.UTF8.GetBytes(sbAttrs.ToString());

        var sw1 = Stopwatch.StartNew();
        P30FuzzH03Root? res1 = StxSerializer.Deserialize<P30FuzzH03Root>(manyXmlns);
        sw1.Stop();
        res1.ShouldNotBeNull();
        res1!.A.ShouldBe("1");
        res1.Child.ShouldBe("ok");
        (sw1.ElapsedMilliseconds < 2_500).ShouldBeTrue($"50k xmlns deserialize took {sw1.ElapsedMilliseconds} ms");

        // 50,000 xmlns:xN="http://www.w3.org/2001/XMLSchema-instance" + x49999:nil="true"
        var sbNil = new StringBuilder(50_000 * 60 + 128);
        sbNil.Append("<Leaf");
        for (int i = 0; i < 50_000; i++)
            sbNil.Append(" xmlns:x").Append(i).Append("=\"http://www.w3.org/2001/XMLSchema-instance\"");
        sbNil.Append("><NullableValue x49999:nil=\"true\"/></Leaf>");
        byte[] nilBytes = Encoding.UTF8.GetBytes(sbNil.ToString());

        var sw2 = Stopwatch.StartNew();
        P30FuzzLeaf? res2 = StxSerializer.Deserialize<P30FuzzLeaf>(nilBytes);
        sw2.Stop();
        res2.ShouldNotBeNull();
        res2!.NullableValue.ShouldBeNull();
        (sw2.ElapsedMilliseconds < 2_500).ShouldBeTrue($"50k xsi:nil deserialize took {sw2.ElapsedMilliseconds} ms");
    }

    [Test]
    public async Task Issue1258_UnifiedQuotas_AcrossSyncByteReader_StandardXmlReader_AsyncStream_And_NamespaceResolver()
    {
        using var defaultResolver = new Utf8XmlNamespaceResolver();
        defaultResolver.MaxBindings.ShouldBe(65_536);

        // 1. 50,000 xmlns declarations + 1 ordinary attribute succeeds on async Stream DeserializeAsync too
        var sb50k = new StringBuilder(50_000 * 18 + 64);
        sb50k.Append("<H03Root a=\"1\"");
        for (int i = 0; i < 50_000; i++)
            sb50k.Append(" xmlns:p").Append(i).Append("=\"u\"");
        sb50k.Append("><Child>ok</Child></H03Root>");
        byte[] manyXmlns = Encoding.UTF8.GetBytes(sb50k.ToString());
        await using (var ms50k = new MemoryStream(manyXmlns, writable: false))
        {
            P30FuzzH03Root? asyncRes = await StxSerializer.DeserializeAsync<P30FuzzH03Root>(ms50k);
            asyncRes.ShouldNotBeNull();
            asyncRes!.A.ShouldBe("1");
            asyncRes.Child.ShouldBe("ok");
        }

        // 2. > 65,536 active namespace bindings throws MaxNamespaceDeclarationsExceeded on sync byte[], Stream, and TextReader
        var sbNs = new StringBuilder(260 * 256 * 18);
        for (int d = 0; d < 260; d++)
        {
            sbNs.Append("<P30FuzzDeepNode");
            for (int i = 0; i < 256; i++)
                sbNs.Append(" xmlns:p").Append(d).Append('_').Append(i).Append("=\"u").Append(i).Append('"');
            sbNs.Append('>');
        }
        for (int d = 0; d < 260; d++)
            sbNs.Append("</P30FuzzDeepNode>");
        string overNsStr = sbNs.ToString();
        byte[] overNsBytes = Encoding.UTF8.GetBytes(overNsStr);
        var deepOpts = new XmlSerializerOptions { MaxDepth = 300 };

        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => StxSerializer.Deserialize<P30FuzzDeepNode>(overNsBytes, deepOpts)).FailureKind.ShouldBe(            XmlProcessingFailureKind.MaxNamespaceDeclarationsExceeded);
        using (var sr = new StringReader(overNsStr))
        using (var trReader = deepOpts.CreateReader(sr))
        {
            XmlProcessingException trEx = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => { while (trReader.Read()) { } });
            trEx.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxNamespaceDeclarationsExceeded);
        }

        // 3. > 256 ordinary non-xmlns attributes throws MaxAttributesExceeded across sync byte[], TextReader, and async Stream
        var sbAttrs = new StringBuilder(260 * 10 + 64);
        sbAttrs.Append("<H03Root");
        for (int i = 0; i < 257; i++)
            sbAttrs.Append(" a").Append(i).Append("=\"1\"");
        sbAttrs.Append("><Child>x</Child></H03Root>");
        string overAttrsStr = sbAttrs.ToString();
        byte[] overAttrsBytes = Encoding.UTF8.GetBytes(overAttrsStr);

        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => StxSerializer.Deserialize<P30FuzzH03Root>(overAttrsBytes)).FailureKind.ShouldBe(            XmlProcessingFailureKind.MaxAttributesExceeded);
        using (var srAttr = new StringReader(overAttrsStr))
        using (var trAttr = new XmlSerializerOptions().CreateReader(srAttr))
        {
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => { while (trAttr.Read()) { } }).FailureKind.ShouldBe(                XmlProcessingFailureKind.MaxAttributesExceeded);
        }
        await using (var msAttr = new MemoryStream(overAttrsBytes, writable: false))
        {
            XmlProcessingException asyncAttrEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () =>
                await StxSerializer.DeserializeAsync<P30FuzzH03Root>(msAttr));
            asyncAttrEx.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxAttributesExceeded);
        }

        // 4. > 4096-byte name throws MaxNameLengthExceeded across sync byte[], string/Stream, and async Stream serializer readers
        string hugeName = new('a', 4097);
        string overNameStr = $"<H03Root {hugeName}=\"1\"><Child>x</Child></H03Root>";
        byte[] overNameBytes = Encoding.UTF8.GetBytes(overNameStr);

        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => StxSerializer.Deserialize<P30FuzzH03Root>(overNameBytes)).FailureKind.ShouldBe(            XmlProcessingFailureKind.MaxNameLengthExceeded);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => StxSerializer.Deserialize<P30FuzzH03Root>(overNameStr)).FailureKind.ShouldBe(            XmlProcessingFailureKind.MaxNameLengthExceeded);
        using (var msSyncName = new MemoryStream(overNameBytes, writable: false))
        {
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => StxSerializer.Deserialize<P30FuzzH03Root>(msSyncName)).FailureKind.ShouldBe(                XmlProcessingFailureKind.MaxNameLengthExceeded);
        }
        await using (var msName = new MemoryStream(overNameBytes, writable: false))
        {
            XmlProcessingException asyncNameEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () =>
                await StxSerializer.DeserializeAsync<P30FuzzH03Root>(msName));
            asyncNameEx.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxNameLengthExceeded);
        }
    }

    [Test]
    public async Task Issue1253_DripIncompleteTokens_LinearTimeExponentialBackoff_And_LiveOpenPipeImmediateYield()
    {
        // Build a 1.5 MiB comment body filled with adversarial single-byte XML delimiters ('>', '\'', '"', '<', '/', ' ')
        // that must NOT prematurely defeat comment '--' retry backoff.
        const int bodyBytes = 1_536 * 1024;
        var commentBodyBuilder = new StringBuilder(bodyBytes);
        while (commentBodyBuilder.Length < bodyBytes)
            commentBodyBuilder.Append("x > ' \" < / y ");
        string commentBody = commentBodyBuilder.ToString(0, bodyBytes);

        byte[] validCommentDoc = Encoding.UTF8.GetBytes($"<H03Root a=\"1\"><!--{commentBody}--><Child>ok</Child></H03Root>");
        byte[] unclosedCommentDoc = Encoding.UTF8.GetBytes($"<H03Root a=\"1\"><!--{commentBody}");

        // 1. Async PipeReader drip (128-byte chunks = ~12,000 drips) completes valid & unclosed docs in bounded linear time (< 2 s)
        var swValidPipe = Stopwatch.StartNew();
        P30FuzzH03Root? pipeRes = await RunDrippedPipeAsync(
            validCommentDoc,
            chunkSize: 128,
            reader => StxSerializer.DeserializeAsync<P30FuzzH03Root>(reader).AsTask());
        swValidPipe.Stop();
        pipeRes.ShouldNotBeNull();
        pipeRes!.Child.ShouldBe("ok");
        (swValidPipe.ElapsedMilliseconds < 2_000).ShouldBeTrue($"Dripped valid PipeReader took {swValidPipe.ElapsedMilliseconds} ms");

        var swUnclosedPipe = Stopwatch.StartNew();
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() =>
            RunDrippedPipeAsync(
                unclosedCommentDoc,
                chunkSize: 128,
                reader => StxSerializer.DeserializeAsync<P30FuzzH03Root>(reader).AsTask()));
        swUnclosedPipe.Stop();
        (swUnclosedPipe.ElapsedMilliseconds < 2_000).ShouldBeTrue($"Dripped unclosed PipeReader took {swUnclosedPipe.ElapsedMilliseconds} ms");

        // 2. UTF-16LE Stream drip through DeserializeDecodedAsync also runs in linear time
        byte[] utf16Valid = [0xFF, 0xFE, .. Encoding.Unicode.GetBytes($"<H03Root a=\"1\"><!--{commentBody[..524_288]}--><Child>utf16-ok</Child></H03Root>")];
        await using (var drip16 = new DripMemoryStream(utf16Valid, maxChunk: 256))
        {
            var sw16 = Stopwatch.StartNew();
            P30FuzzH03Root? res16 = await StxSerializer.DeserializeAsync<P30FuzzH03Root>(drip16);
            sw16.Stop();
            res16.ShouldNotBeNull();
            res16!.Child.ShouldBe("utf16-ok");
            (sw16.ElapsedMilliseconds < 2_000).ShouldBeTrue($"Dripped UTF-16LE Stream took {sw16.ElapsedMilliseconds} ms");
        }

        // 3. FramedDocuments (0x1E) incremental separator scan + Live open-pipe WrappedDocument immediate yield without EOF
        byte[] framedPayload =
        [
            0x1E,
            .. Encoding.UTF8.GetBytes($"<H03Root a=\"f1\"><!--{commentBody[..524_288]}--><Child>one</Child></H03Root>"),
            0x1E,
            .. Encoding.UTF8.GetBytes("<H03Root a=\"f2\"><Child>two</Child></H03Root>"),
        ];
        var swFramed = Stopwatch.StartNew();
        List<P30FuzzH03Root?> framedItems = await RunDrippedPipeAsync(
            framedPayload,
            chunkSize: 128,
            async reader =>
            {
                var list = new List<P30FuzzH03Root?>();
                await foreach (P30FuzzH03Root? item in StxSerializer.DeserializeAsyncEnumerable<P30FuzzH03Root>(reader, XmlAsyncSequenceMode.FramedDocuments))
                    list.Add(item);
                return list;
            });
        swFramed.Stop();
        framedItems.Count.ShouldBe(2);
        framedItems[0]!.Child.ShouldBe("one");
        framedItems[1]!.Child.ShouldBe("two");
        (swFramed.ElapsedMilliseconds < 2_000).ShouldBeTrue($"Dripped FramedDocuments took {swFramed.ElapsedMilliseconds} ms");

        // Live open duplex pipe: Item 1 (5,200 bytes > 4,096 backoff threshold, < 8,192 next doubling threshold) MUST yield immediately BEFORE pipe completion!
        var livePipe = new Pipe(new PipeOptions(pauseWriterThreshold: 0, resumeWriterThreshold: 0));
        await using IAsyncEnumerator<P30FuzzH03Root?> liveEnum =
            StxSerializer.DeserializeAsyncEnumerable<P30FuzzH03Root>(livePipe.Reader, XmlAsyncSequenceMode.WrappedDocument)
                .GetAsyncEnumerator();
        ValueTask<bool> firstMove = liveEnum.MoveNextAsync();

        byte[] firstItemStart = Encoding.UTF8.GetBytes("<List><Item a=\"live\"><!--" + new string('z', 4500));
        await livePipe.Writer.WriteAsync(firstItemStart);
        await livePipe.Writer.FlushAsync();

        byte[] firstItemFinish = Encoding.UTF8.GetBytes(new string('z', 700) + "--><Child>live-ok</Child></Item>");
        await livePipe.Writer.WriteAsync(firstItemFinish);
        await livePipe.Writer.FlushAsync();

        (await firstMove.AsTask().WaitAsync(TimeSpan.FromSeconds(2))).ShouldBeTrue();
        liveEnum.Current!.Child.ShouldBe("live-ok");

        // Item 2: exact chunk-boundary split right between "--" and ">" of "-->" below _retryAt (2-byte lookback regression)!
        ValueTask<bool> secondMove = liveEnum.MoveNextAsync();
        await livePipe.Writer.WriteAsync(Encoding.UTF8.GetBytes("<Item a=\"split2\"><!--" + new string('z', 5000) + "--"));
        await livePipe.Writer.FlushAsync();
        await livePipe.Writer.WriteAsync("><Child>split-dash-ok</Child></Item>"u8.ToArray());
        await livePipe.Writer.FlushAsync();
        (await secondMove.AsTask().WaitAsync(TimeSpan.FromSeconds(2))).ShouldBeTrue();
        liveEnum.Current!.Child.ShouldBe("split-dash-ok");

        // Item 3: multi-segment split of "]]>" ("]" + "]" + ">") and "?>" ("?" + ">") below _retryAt on live open pipe!
        ValueTask<bool> thirdMove = liveEnum.MoveNextAsync();
        await livePipe.Writer.WriteAsync(Encoding.UTF8.GetBytes("<Item a=\"split3\"><?pi " + new string('z', 4600) + "?"));
        await livePipe.Writer.FlushAsync();
        await livePipe.Writer.WriteAsync(Encoding.UTF8.GetBytes("><Child><![CDATA[" + new string('z', 4600) + "]"));
        await livePipe.Writer.FlushAsync();
        await livePipe.Writer.WriteAsync("]"u8.ToArray());
        await livePipe.Writer.FlushAsync();
        await livePipe.Writer.WriteAsync(">-cdata-ok</Child></Item>"u8.ToArray());
        await livePipe.Writer.FlushAsync();
        (await thirdMove.AsTask().WaitAsync(TimeSpan.FromSeconds(2))).ShouldBeTrue();
        liveEnum.Current!.Child.ShouldEndWith("-cdata-ok",Case.Sensitive);

        await livePipe.Writer.WriteAsync("</List>"u8.ToArray());
        await livePipe.Writer.CompleteAsync();
        (await liveEnum.MoveNextAsync()).ShouldBeFalse();

        // 4. Utf8XmlStreamBuffer (both TryFill() and TryFill(minBytes: 32768)) + Utf8XmlReader over 128-byte DripMemoryStream runs in linear time
        foreach (int minFillBytes in new[] { 0, 32768 })
        {
            using var dripBufStream = new DripMemoryStream(validCommentDoc, maxChunk: 128);
            using var streamBuffer = new Utf8XmlStreamBuffer(dripBufStream, initialBufferSize: 8192, maxBufferBytes: 4 * 1024 * 1024);
            var bufReaderState = new Utf8XmlReaderState(new Utf8XmlReaderOptions());
            var swBuf = Stopwatch.StartNew();
            int tokens = 0;
            while (true)
            {
                bool isFinal = streamBuffer.IsEndOfStream;
                var r = new Utf8XmlReader(streamBuffer.Buffer, isFinal, bufReaderState);
                while (r.Read())
                    tokens++;
                bufReaderState = r.CurrentState;
                streamBuffer.Advance((int)r.BytesConsumed);
                if (isFinal)
                    break;
                if (!streamBuffer.TryFill(minFillBytes) && streamBuffer.IsBufferLimitReached)
                    throw new InvalidOperationException("Buffer limit unexpectedly reached.");
            }
            swBuf.Stop();
            (tokens >= 5).ShouldBeTrue();
            (swBuf.ElapsedMilliseconds < 2_000).ShouldBeTrue($"Utf8XmlStreamBuffer TryFill({minFillBytes}) drip took {swBuf.ElapsedMilliseconds} ms");
        }

        // 5. Dripped CDATA, PI, XML 1.1 NEL (\u0085) / LS (\u2028) InStartTag quoted attributes with stuffed '>' / '\'' / '"', and >4100-byte attribute names
        string attrDoubleQuoteBody = commentBody[..524_288].Replace("<", "=", StringComparison.Ordinal).Replace("\"", "&quot;", StringComparison.Ordinal);
        byte[] xml11AttrDoc = Encoding.UTF8.GetBytes(
            $"<?xml version=\"1.1\"?><H03Root\u0085a\u2028=\u0085\"{attrDoubleQuoteBody}\"><Child>xml11-ok</Child></H03Root>");
        var xml11Opts = new XmlSerializerOptions { XmlVersion = XmlVersion.Xml11 };
        var swXml11 = Stopwatch.StartNew();
        P30FuzzH03Root? xml11Res = await RunDrippedPipeAsync(
            xml11AttrDoc,
            chunkSize: 128,
            reader => StxSerializer.DeserializeAsync<P30FuzzH03Root>(reader, xml11Opts).AsTask());
        swXml11.Stop();
        xml11Res!.Child.ShouldBe("xml11-ok");
        (swXml11.ElapsedMilliseconds < 2_000).ShouldBeTrue($"Dripped XML 1.1 NEL/LS attribute took {swXml11.ElapsedMilliseconds} ms");

        string longAttrName = new('n', 4600);
        string attrSingleQuoteBody = commentBody[..524_288].Replace("<", "=", StringComparison.Ordinal).Replace("'", "&apos;", StringComparison.Ordinal);
        byte[] longAttrBufDoc = Encoding.UTF8.GetBytes(
            $"<H03Root {longAttrName}='{attrSingleQuoteBody}'><Child>ok</Child></H03Root>");
        using (var longNameStream = new DripMemoryStream(longAttrBufDoc, maxChunk: 128))
        using (var longNameBuf = new Utf8XmlStreamBuffer(longNameStream, initialBufferSize: 8192, maxBufferBytes: 4 * 1024 * 1024))
        {
            var longNameState = new Utf8XmlReaderState(new Utf8XmlReaderOptions { MaxNameLength = 8192 });
            var swLongName = Stopwatch.StartNew();
            int lnTokens = 0;
            while (true)
            {
                bool isFinal = longNameBuf.IsEndOfStream;
                var r = new Utf8XmlReader(longNameBuf.Buffer, isFinal, longNameState);
                while (r.Read())
                    lnTokens++;
                longNameState = r.CurrentState;
                longNameBuf.Advance((int)r.BytesConsumed);
                if (isFinal)
                    break;
                longNameBuf.TryFill(32768);
            }
            swLongName.Stop();
            (lnTokens >= 4).ShouldBeTrue();
            (swLongName.ElapsedMilliseconds < 2_000).ShouldBeTrue($"Dripped 4600-byte attr name took {swLongName.ElapsedMilliseconds} ms");
        }

        // 6. AllowLatin1AndWindows1252 dripped unclosed "<?xml " declaration runs in O(N) & caller-owned PipeReader leaves clean state on ShouldDefer quota failure
        byte[] unclosedDecl = Encoding.UTF8.GetBytes("<?xml version=\"1.0\" " + new string(' ', 524_288));
        var legacyOpts = new XmlSerializerOptions { AllowLatin1AndWindows1252 = true };
        var swDecl = Stopwatch.StartNew();
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() =>
            RunDrippedPipeAsync(
                unclosedDecl,
                chunkSize: 128,
                reader => StxSerializer.DeserializeAsync<P30FuzzH03Root>(reader, legacyOpts).AsTask()));
        swDecl.Stop();
        (swDecl.ElapsedMilliseconds < 2_000).ShouldBeTrue($"Dripped unclosed XML declaration took {swDecl.ElapsedMilliseconds} ms");

        var quotaPipe = new Pipe(new PipeOptions(pauseWriterThreshold: 0, resumeWriterThreshold: 0));
        var smallQuotaOpts = new XmlSerializerOptions { MaxCharactersInDocument = 2_000 }; // 3 * 2000 = 6000 < _retryAt (9012)
        Task<P30FuzzH03Root?> quotaTask = StxSerializer.DeserializeAsync<P30FuzzH03Root>(quotaPipe.Reader, smallQuotaOpts).AsTask();
        await quotaPipe.Writer.WriteAsync(Encoding.UTF8.GetBytes("<H03Root><!--" + new string('z', 4500)));
        await quotaPipe.Writer.FlushAsync();
        await quotaPipe.Writer.WriteAsync(Encoding.UTF8.GetBytes(new string('z', 2000)));
        await quotaPipe.Writer.FlushAsync();
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => quotaTask);
        // Caller-owned PipeReader must NOT throw InvalidOperationException ("Reading is already in progress") after quota exception!
        ReadResult postThrowRead = await quotaPipe.Reader.ReadAsync();
        quotaPipe.Reader.AdvanceTo(postThrowRead.Buffer.End);
        await quotaPipe.Writer.CompleteAsync();
        await quotaPipe.Reader.CompleteAsync();
    }

    private static async Task<TResult> RunDrippedPipeAsync<TResult>(byte[] payload, int chunkSize, Func<PipeReader, Task<TResult>> consume)
    {
        var pipe = new Pipe(new PipeOptions(pauseWriterThreshold: 0, resumeWriterThreshold: 0));
        Task<TResult> consumerTask = consume(pipe.Reader);
        try
        {
            for (int offset = 0; offset < payload.Length; offset += chunkSize)
            {
                int len = Math.Min(chunkSize, payload.Length - offset);
                FlushResult flush = await pipe.Writer.WriteAsync(payload.AsMemory(offset, len));
                if (flush.IsCompleted)
                    break;
            }
            await pipe.Writer.CompleteAsync();
        }
        catch
        {
            await pipe.Writer.CompleteAsync();
        }
        return await consumerTask;
    }

    private sealed class DripMemoryStream(byte[] data, int maxChunk) : Stream
    {
        private int _pos;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_pos >= data.Length) return 0;
            int n = Math.Min(Math.Min(count, maxChunk), data.Length - _pos);
            data.AsSpan(_pos, n).CopyTo(buffer.AsSpan(offset, n));
            _pos += n;
            return n;
        }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_pos >= data.Length) return ValueTask.FromResult(0);
            int n = Math.Min(Math.Min(buffer.Length, maxChunk), data.Length - _pos);
            data.AsMemory(_pos, n).CopyTo(buffer);
            _pos += n;
            return ValueTask.FromResult(n);
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private static byte[] BuildRecursiveDeepXml(int depth, int xmlnsPerLevel, int leafPrefixedAttrs)
    {
        int xmlnsLevels = depth - 1;
        var sb = new StringBuilder(xmlnsLevels * xmlnsPerLevel * 20 + leafPrefixedAttrs * 24 + 256);
        for (int d = 0; d < depth; d++)
        {
            sb.Append("<P30FuzzDeepNode");
            if (d < xmlnsLevels)
            {
                for (int i = 0; i < xmlnsPerLevel; i++)
                    sb.Append(" xmlns:p").Append(d).Append('_').Append(i).Append("=\"urn:d").Append(d).Append(':').Append(i).Append('"');
                sb.Append('>');
            }
            else
            {
                for (int i = 0; i < leafPrefixedAttrs; i++)
                {
                    int srcDepth = (i * 17) % xmlnsLevels;
                    int srcIdx = (i * 13) % xmlnsPerLevel;
                    sb.Append(" p").Append(srcDepth).Append('_').Append(srcIdx).Append(":attr").Append(i).Append("=\"v").Append(i).Append('"');
                }
                sb.Append("><Value>leaf-ok</Value>");
            }
        }

        for (int d = depth - 1; d >= 0; d--)
            sb.Append("</P30FuzzDeepNode>");
        return Encoding.UTF8.GetBytes(sb.ToString());
    }
}

public sealed class P30FuzzDeepNode
{
    [XmlElement("P30FuzzDeepNode")]
    public P30FuzzDeepNode? Child { get; set; }

    [XmlElement("Value")]
    public string? Value { get; set; }
}
