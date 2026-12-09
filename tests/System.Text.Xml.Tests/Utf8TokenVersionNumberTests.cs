using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Internal.Reader;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using Xunit;
using R = System.Text.Xml.Utf8XmlReader;

namespace SystemTextXml.Tests;

public sealed class Utf8TokenVersionNumberTests
{
    [Theory]
    [InlineData("1.0")]
    [InlineData("1.1")]
    [InlineData("1.7")]
    [InlineData("1.00")]
    [InlineData("1.00017")]
    [InlineData("1.999999999999999999999999999999999999")]
    public async Task Opt_in_preserves_literal_declaration_and_xml10_payload_at_every_boundary(string version)
    {
        string declaration = $"version=\"{version}\" encoding='uTf-8' standalone='no'";
        foreach (bool bom in new[] { false, true })
        {
            byte[] bytes = Encoding.UTF8.GetBytes((bom ? "\uFEFF" : "") + $"<?xml {declaration}?><r a='\u0085\t&#13;'>é😀\u0085\u2028\r\n&#x85;</r>");
            R.Token[] expected = [new(R.TokenKind.XmlDeclaration, "xml", declaration),
                new(R.TokenKind.StartElement, "r", ""), new(R.TokenKind.Attribute, "a", "\u0085 \r"),
                new(R.TokenKind.Text, "", "é😀\u0085\u2028\n\u0085"), new(R.TokenKind.EndElement, "r", "")];
            await Check(bytes, expected);
        }
    }

    [Theory]
    [InlineData("1.1")]
    [InlineData("1.7")]
    [InlineData("1.00")]
    public async Task Original_constructor_and_explicit_false_keep_exact_version_policy(string version)
    {
        byte[] bytes = Encoding.UTF8.GetBytes($"<?xml version='{version}'?><r/>");
        AssertFailure(Xunit.Record.Exception(() => new R(null, false, true).Feed(bytes, true, out _)), typeof(R.PolicyException));
        await Check(bytes, error: typeof(R.PolicyException), allow: false);
        using var stream = new ShortReadStream(bytes, 1);
        using var reader = new Utf8XmlStreamReader(stream, 16, null, false, true);
        AssertFailure(await Xunit.Record.ExceptionAsync(async () => { await Drain(reader, bytes.Length); }), typeof(R.PolicyException));
    }

    [Theory]
    [InlineData("<?xml version=''?><r/>")]
    [InlineData("<?xml version='1.'?><r/>")]
    [InlineData("<?xml version='1.+7'?><r/>")]
    [InlineData("<?xml version='2.0'?><r/>")]
    [InlineData("<?xml version='1.7x'?><r/>")]
    [InlineData("<?xml version='1.７'?><r/>")]
    [InlineData("<?xml version='1.7.0'?><r/>")]
    [InlineData("<?xml version='1.7' encoding='UTF-8' standalone='maybe'?><r/>")]
    [InlineData("<?xml version='1.7' standalone='yes' encoding='UTF-8'?><r/>")]
    [InlineData("<?xml encoding='UTF-8' version='1.7'?><r/>")]
    [InlineData("<?xml version='1.7' version='1.0'?><r/>")]
    [InlineData("\uFEFF<?xml version='1.7' encoding='UTF-16' standalone='maybe'?><r/>")]
    [InlineData("\uFEFF<?xml version='1.7' encoding='UTF/16'?><r/>")]
    [InlineData("\uFEFF<?xml version='1.7' encoding='X-unknown' standalone='maybe'?><r/>")]
    [InlineData("<?xml version='1.7'encoding='UTF-8'?><r/>")]
    [InlineData("<?xml version='1.1'?><r>&#x1;</r>")]
    [InlineData("<?xml version='1.7'?><r>\u0001</r>")]
    public Task Opt_in_does_not_relax_syntax_or_enable_xml11_characters(string xml) =>
        Check(Encoding.UTF8.GetBytes(xml), error: typeof(FormatException));

    [Theory]
    [InlineData("ISO-8859-1", true)]
    [InlineData("US-ASCII", true)]
    [InlineData("UTF-16", true)]
    [InlineData("UTF-16LE", true)]
    [InlineData("uTf-16bE", true)]
    [InlineData("UTF-32", true)]
    [InlineData("UTF-32LE", true)]
    [InlineData("UTF-32BE", true)]
    [InlineData("ASCII", true)]
    [InlineData("ISO_8859-1", true)]
    [InlineData("latin1", true)]
    [InlineData("l1", true)]
    [InlineData("IBM819", true)]
    [InlineData("CP819", true)]
    [InlineData("csISOLatin1", true)]
    [InlineData("unicode", true)]
    [InlineData("unicodeFFFE", true)]
    [InlineData("uCs-2", true)]
    [InlineData("iSo-10646-uCs-2", true)]
    [InlineData("uCs-4", true)]
    [InlineData("iSo-10646-uCs-4", true)]
    [InlineData("ISO-8859-2", true)]
    [InlineData("windows-1252", true)]
    [InlineData("UTF-7", true)]
    [InlineData("X-unknown", false)]
    [InlineData("UTF8", false)]
    public async Task Opt_in_applies_bom_conflicts_to_admitted_versions(string encoding, bool known)
    {
        foreach (string version in new[] { "1.1", "1.7", "1.00" })
        foreach (bool bom in new[] { false, true })
            await Check(Encoding.UTF8.GetBytes((bom ? "\uFEFF" : "") + $"<?xml version='{version}' encoding='{encoding}'?><r/>"),
                error: bom && known ? typeof(FormatException) : typeof(R.PolicyException));
    }

    [Fact]
    public void Opt_in_requires_lexical_mode_before_stream_callbacks()
    {
        Assert.Throws<ArgumentException>(() => new R(null, false, false, true));
        using var stream = new ShortReadStream("<r/>"u8.ToArray(), 1);
        Assert.Throws<ArgumentException>(() => new Utf8XmlStreamReader(stream, 16, null, false, false, true));
        Assert.Equal(0, stream.Reads);
        Assert.True(stream.CanRead);
    }

    [Fact]
    public void Constructors_keep_original_metadata_and_new_arguments_are_required()
    {
        Constructor(typeof(R), [typeof(R.Limits), typeof(bool), typeof(bool)],
            ["limits", "namespaceAware", "lexicalMode"], [null, false, false]);
        Constructor(typeof(Utf8XmlStreamReader), [typeof(Stream), typeof(int), typeof(R.Limits), typeof(bool), typeof(bool)],
            ["stream", "bufferSize", "limits", "namespaceAware", "lexicalMode"], [Missing.Value, 4096, null, false, false]);
        Constructor(typeof(R), [typeof(R.Limits), typeof(bool), typeof(bool), typeof(bool)],
            ["limits", "namespaceAware", "lexicalMode", "allowXml10VersionNumbers"], null);
        Constructor(typeof(Utf8XmlStreamReader), [typeof(Stream), typeof(int), typeof(R.Limits), typeof(bool), typeof(bool), typeof(bool)],
            ["stream", "bufferSize", "limits", "namespaceAware", "lexicalMode", "allowXml10VersionNumbers"], null);
    }

    private static void Constructor(Type type, Type[] signature, string[] names, object?[]? defaults)
    {
        var constructor = type.GetConstructor(signature);
        Assert.NotNull(constructor);
        var parameters = constructor.GetParameters();
        Assert.Equal(names, parameters.Select(p => p.Name).ToArray());
        for (int i = 0; i < parameters.Length; i++)
        {
            bool optional = defaults != null && !ReferenceEquals(defaults[i], Missing.Value);
            Assert.Equal(optional, parameters[i].IsOptional);
            Assert.Equal(optional, parameters[i].HasDefaultValue);
            if (optional) Assert.Equal(defaults![i], parameters[i].DefaultValue);
        }
    }

    [CorpusFact, Trait("Category", "Corpus")]
    public async Task Original_x_rmt_008b_reaches_unsupported_dtd_not_version_exclusion()
    {
        string root = CorpusRepository.CorpusRoot;
        Assert.True(Path.IsPathFullyQualified(root));
        byte[] bytes = File.ReadAllBytes(Path.Combine(root, "eduni/errata-4e/008.xml"));
        Assert.Equal(110, bytes.Length);
        Assert.Equal("47edc0a393831164e8d8003cb2581903dfd86f7d6639e4dd19a9b25fce013fbf",
            Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant());
        // This is NOT a token-reader corpus pass: the original DTD remains unsupported.
        await Check(bytes, error: typeof(R.PolicyException), message: "Unsupported declaration.");
        // Separate full-fixture decoded candidate control; no deletion of the DTD or version rewrite.
        using var text = new StringReader(new UTF8Encoding(false, true).GetString(bytes));
        using var candidate = new CandidateXmlReader(text, allowDtd: true, historicalExperimentalSemantics: true);
        var elements = new List<string>();
        while (candidate.Read())
            if (candidate.NodeType == CoreXmlNodeType.Element) elements.Add(candidate.Name);
        Assert.Equal(new[] { "foo" }, elements, StringComparer.Ordinal);
        Assert.Equal(CoreXmlReadState.EndOfFile, candidate.ReadState);
    }

    private static async Task Check(byte[] bytes, R.Token[]? expected = null, Type? error = null, bool allow = true, string? message = null)
    {
        for (int split = 0; split <= bytes.Length; split++)
        {
            var reader = new R(null, false, true, allow);
            var actual = new List<R.Token>();
            var failure = Xunit.Record.Exception(() =>
            {
                actual.AddRange(reader.Feed(bytes.AsSpan(0, split), false, out int first));
                Assert.Equal(split, first);
                actual.AddRange(reader.Feed(bytes.AsSpan(split), true, out int second));
                Assert.Equal(bytes.Length - split, second);
            });
            Result(failure, actual, expected, error, message);
            if (error != null) Assert.Throws<InvalidOperationException>(() => reader.Feed(ReadOnlySpan<byte>.Empty, true, out _));
            reader = new R(null, false, true, allow);
            var firstSegment = new Segment(new byte[] { 99 });
            var last = firstSegment.Add(ReadOnlyMemory<byte>.Empty).Add(bytes.AsMemory(0, split))
                .Add(ReadOnlyMemory<byte>.Empty).Add(bytes.AsMemory(split)).Add(ReadOnlyMemory<byte>.Empty).Add(new byte[] { 99 });
            var sequence = new ReadOnlySequence<byte>(firstSegment, 1, last, 0);
            actual.Clear();
            failure = Xunit.Record.Exception(() =>
            {
                actual.AddRange(reader.Feed(sequence, true, out var consumed));
                Assert.Equal(sequence.End, consumed);
            });
            Result(failure, actual, expected, error, message);
        }
        foreach (int shortRead in new[] { 1, 2, 7 })
        {
            using var stream = new ShortReadStream(bytes, shortRead);
            using (var reader = new Utf8XmlStreamReader(stream, 32, null, false, true, allow))
            {
                var actual = new List<R.Token>();
                var failure = await Xunit.Record.ExceptionAsync(async () => actual.AddRange(await Drain(reader, bytes.Length)));
                Result(failure, actual, expected, error, message);
                if (error != null) await Assert.ThrowsAsync<InvalidOperationException>(() => reader.ReadAsync().AsTask());
                else Assert.Null(await reader.ReadAsync());
            }
            Assert.True(stream.CanRead); // Adapter borrows even on failure and disposal.
        }
    }

    private static async Task<R.Token[]> Drain(Utf8XmlStreamReader reader, int length)
    {
        var actual = new List<R.Token>();
        for (int call = 0; call <= length + 1; call++)
        {
            var batch = await reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
            if (batch is null) return actual.ToArray();
            actual.AddRange(batch);
        }
        Assert.Fail("Stream reader exceeded finite EOF bound.");
        return [];
    }

    private static void Result(Exception? failure, List<R.Token> actual, R.Token[]? expected, Type? error, string? message)
    {
        if (error is null) { Assert.Null(failure); Assert.Equal(expected, actual.ToArray()); }
        else
        {
            AssertFailure(failure, error);
            if (message != null) Assert.Contains(message, failure!.Message);
        }
    }

    private static void AssertFailure(Exception? failure, Type expected)
    {
        Assert.NotNull(failure);
        Assert.Equal(expected, failure.GetType());
        if (failure is R.PolicyException policy) Assert.Equal(R.FailureKind.Unsupported, policy.Kind);
    }

    private sealed class ShortReadStream(byte[] bytes, int maximum) : MemoryStream(bytes, writable: false)
    {
        public int Reads { get; private set; }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Reads++;
            return base.ReadAsync(buffer[..Math.Min(buffer.Length, maximum)], cancellationToken);
        }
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
