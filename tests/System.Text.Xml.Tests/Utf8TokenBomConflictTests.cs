using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Xml;
using System.Threading.Tasks;
using Xunit;
using R = System.Text.Xml.Utf8XmlReader;

namespace SystemTextXml.Tests;

public sealed class Utf8TokenBomConflictTests
{
    [Theory]
    [InlineData("ISO-8859-1")]
    [InlineData("US-ASCII")]
    [InlineData("UTF-16")]
    [InlineData("UTF-16LE")]
    [InlineData("UTF-16BE")]
    [InlineData("UTF-32")]
    [InlineData("UTF-32LE")]
    [InlineData("UTF-32BE")]
    [InlineData("ASCII")]
    [InlineData("ISO_8859-1")]
    [InlineData("latin1")]
    [InlineData("l1")]
    [InlineData("IBM819")]
    [InlineData("CP819")]
    [InlineData("csISOLatin1")]
    [InlineData("unicode")]
    [InlineData("unicodeFFFE")]
    [InlineData("ucs-2")]
    [InlineData("iso-10646-ucs-2")]
    [InlineData("ucs-4")]
    [InlineData("iso-10646-ucs-4")]
    [InlineData("ISO-8859-2")]
    [InlineData("windows-1252")]
    [InlineData("utf-7")]
    [InlineData("IsO-10646-UcS-4")]
    [InlineData("iSo-8859-1")]
    [InlineData("uS-aScIi")]
    [InlineData("uTf-16bE")]
    [InlineData("uTf-32lE")]
    public async Task Physical_bom_conflict_is_syntax_but_without_bom_is_policy(string encoding)
    {
        string xml = $"<?xml version='1.0' encoding='{encoding}'?><r/>";
        foreach (bool bom in new[] { false, true })
        {
            byte[] bytes = Bytes(xml, bom);
            Type expected = bom ? typeof(FormatException) : typeof(R.PolicyException);
            FailureAtEverySplit(bytes, expected);
            await StreamFailure(bytes, expected);
        }
    }

    [Theory]
    [InlineData("<?xml version='1.0' encoding='X-unknown'?><r/>")]
    [InlineData("<?xml version='1.0' encoding='UTF8'?><r/>")]
    [InlineData("<?xml version='1.1' encoding='ISO-8859-1'?><r/>")]
    [InlineData("<?xml version='1.1' encoding='UTF-8'?><r/>")]
    public void Unknown_names_and_xml11_remain_unsupported_even_with_bom(string xml)
    {
        foreach (bool bom in new[] { false, true })
            FailureAtEverySplit(Bytes(xml, bom), typeof(R.PolicyException));
    }

    [Theory]
    [InlineData("<?xml version='1.0' encoding=' ISO-8859-1'?><r/>")]
    [InlineData("<?xml version='1.0' encoding='UTF/16'?><r/>")]
    [InlineData("<?xml version='1.0' encoding='iso_8859-1:1987'?><r/>")]
    [InlineData("<?xml version='1.0' encoding=''?><r/>")]
    [InlineData("<?xml version='1.0' encoding='ISO-8859-1' standalone='maybe'?><r/>")]
    [InlineData("<?xml version='1.0' encoding='X-unknown' standalone='maybe'?><r/>")]
    [InlineData("<?xml version='1.1' encoding='UTF-16' standalone='maybe'?><r/>")]
    [InlineData("<?xml version='1.0' encoding='UTF-16' encoding='UTF-8'?><r/>")]
    [InlineData("<?xml version='1.0' standalone='yes' encoding='UTF-16'?><r/>")]
    public void Complete_declaration_syntax_precedes_encoding_classification(string xml)
    {
        foreach (bool bom in new[] { false, true })
            FailureAtEverySplit(Bytes(xml, bom), typeof(FormatException));
    }

    [CorpusFact]
    public async Task Original_hst_lhs_007_bytes_are_pinned_and_rejected_at_every_split()
    {
        // Original corpus bytes, not decoded/re-encoded text or canonical output.
        string root = Environment.GetEnvironmentVariable("STX_XML5_CORPUS_ROOT")!;
        Assert.True(Path.IsPathFullyQualified(root));
        byte[] bytes = File.ReadAllBytes(Path.Combine(root, "eduni/misc/007.xml"));
        Assert.Equal(51, bytes.Length);
        Assert.Equal("0fcc1fc486096eda1651958a907dfaa8c10c9602ba2c0e506dd4db19853d68ce",
            Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant());
        Assert.True(bytes.AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }));
        FailureAtEverySplit(bytes, typeof(FormatException));
        await StreamFailure(bytes, typeof(FormatException));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Mixed_case_utf8_declaration_remains_happy(bool bom)
    {
        const string declaration = "version='1.0' encoding='uTf-8'";
        byte[] bytes = Bytes($"<?xml {declaration}?><r>é😀</r>", bom);
        var expected = new[] {
            new R.Token(R.TokenKind.XmlDeclaration, "xml", declaration),
            new R.Token(R.TokenKind.StartElement, "r", ""),
            new R.Token(R.TokenKind.Text, "", "é😀"),
            new R.Token(R.TokenKind.EndElement, "r", "") };
        for (int split = 0; split <= bytes.Length; split++)
        {
            var reader = new R(lexicalMode: true);
            var actual = new List<R.Token>(reader.Feed(bytes.AsSpan(0, split), false, out int first));
            actual.AddRange(reader.Feed(bytes.AsSpan(split), true, out int second));
            Assert.Equal(split, first);
            Assert.Equal(bytes.Length - split, second);
            Assert.Equal(expected, actual.ToArray());
            reader = new R(lexicalMode: true);
            var sequence = Sequence(bytes, split);
            Assert.Equal(expected, reader.Feed(sequence, true, out var consumed));
            Assert.Equal(sequence.End, consumed);
        }
        foreach (int size in new[] { 1, 2, 7 })
        {
            using var stream = new MemoryStream(bytes, writable: false);
            using var reader = new Utf8XmlStreamReader(stream, size, lexicalMode: true);
            var actual = new List<R.Token>();
            bool eof = false;
            for (int call = 0; call <= bytes.Length + 1; call++)
            {
                var batch = await reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
                if (batch is null) { eof = true; break; }
                actual.AddRange(batch);
            }
            Assert.True(eof, "Stream reader must reach EOF within the finite call bound.");
            Assert.Equal(expected, actual.ToArray());
            Assert.Null(await reader.ReadAsync());
            Assert.True(stream.CanRead);
        }
    }

    private static byte[] Bytes(string xml, bool bom) => Encoding.UTF8.GetBytes((bom ? "\uFEFF" : "") + xml);

    private static void FailureAtEverySplit(byte[] bytes, Type expected)
    {
        // Classification occurs after the complete declaration, including ?>.
        int detection = Encoding.UTF8.GetString(bytes).IndexOf("?>", StringComparison.Ordinal);
        detection = Encoding.UTF8.GetByteCount(Encoding.UTF8.GetString(bytes).AsSpan(0, detection + 2));
        for (int split = 0; split <= bytes.Length; split++)
        {
            var reader = new R(lexicalMode: true);
            int first = 0, second = 0;
            Exception? error = Xunit.Record.Exception(() => reader.Feed(bytes.AsSpan(0, split), false, out first));
            if (error is null)
            {
                Assert.Equal(split, first);
                error = Xunit.Record.Exception(() => reader.Feed(bytes.AsSpan(split), true, out second));
            }
            AssertFailure(error, expected);
            Assert.Equal(detection, first + second);
            Assert.Throws<InvalidOperationException>(() => reader.Feed(ReadOnlySpan<byte>.Empty, true, out _));

            reader = new R(lexicalMode: true);
            var sequence = Sequence(bytes, split);
            SequencePosition consumed = default;
            error = Xunit.Record.Exception(() => reader.Feed(sequence, true, out consumed));
            AssertFailure(error, expected);
            Assert.Equal((long)detection, sequence.Slice(0, consumed).Length);
            Assert.Throws<InvalidOperationException>(() => reader.Feed(sequence, false, out _));
        }
    }

    private static void AssertFailure(Exception? error, Type expected)
    {
        Assert.NotNull(error);
        Assert.Equal(expected, error.GetType()); // PolicyException derives from FormatException: exact type matters.
        if (error is R.PolicyException policy) Assert.Equal(R.FailureKind.Unsupported, policy.Kind);
    }

    private static async Task StreamFailure(byte[] bytes, Type expected)
    {
        foreach (int size in new[] { 1, 2, 7 })
        {
            using var stream = new MemoryStream(bytes, writable: false);
            using var reader = new Utf8XmlStreamReader(stream, size, lexicalMode: true);
            var error = await Xunit.Record.ExceptionAsync(async () =>
            {
                for (int call = 0; call <= bytes.Length + 1; call++)
                    if (await reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10)) is null) return;
                Assert.Fail("Stream reader exceeded finite call bound.");
            });
            AssertFailure(error, expected);
            await Assert.ThrowsAsync<InvalidOperationException>(() => reader.ReadAsync().AsTask());
            Assert.True(stream.CanRead);
        }
    }

    private static ReadOnlySequence<byte> Sequence(byte[] bytes, int split)
    {
        var first = new Segment(new byte[] { 99 });
        var last = first.Add(ReadOnlyMemory<byte>.Empty).Add(bytes.AsMemory(0, split))
            .Add(ReadOnlyMemory<byte>.Empty).Add(bytes.AsMemory(split))
            .Add(ReadOnlyMemory<byte>.Empty).Add(new byte[] { 99 });
        return new ReadOnlySequence<byte>(first, 1, last, 0);
    }

    private sealed class Segment : ReadOnlySequenceSegment<byte>
    {
        public Segment(ReadOnlyMemory<byte> memory) { Memory = memory; }
        public Segment Add(ReadOnlyMemory<byte> memory)
        {
            var next = new Segment(memory) { RunningIndex = RunningIndex + Memory.Length };
            Next = next;
            return next;
        }
    }
}
