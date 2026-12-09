using System.Security.Cryptography;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Internal.Reader;
using System.Xml;
using XmlTools.Shared.HistoricalNativeReader;
using Xunit;
using Xunit.Abstractions;

namespace SystemTextXml.Tests;

/// <summary>Five original witnesses, not corpus conformance or general transport parity.</summary>
public sealed class CorpusTransportAgreementTests(ITestOutputHelper output)
{
    // Historical "production" labels below denote the nonshipping guarded native reader.
    // Frozen from original.zip (W3C 2013-09-23), bytes and catalog, before parser evaluation.
    // Catalog: sun/sun-not-wf.xml [42]/[81], eduni/misc/ht-bh.xml section 4.3.3.
    // All are TYPE=not-wf, DTD-free and physically UTF8. No canonical OUTPUT substitutes.
    private static readonly Pin[] Pins =
    [
        new("element00", "sun/not-wf/element00.xml", 35,
            "f9563abe795688eee11e9a539c0354d94cfa29cb4c5b8a61472a836d514be7b2",
            "XML 1.0 [42]: truncated end tag </ro", true),
        new("element01", "sun/not-wf/element01.xml", 37,
            "780843fa74b925d3e2acd01a7da7b57280269f59914e9998de820794c6c8ace3",
            "XML 1.0 [42]: missing > after </root", true),
        new("encoding01", "sun/not-wf/encoding01.xml", 48,
            "043f475ac7c359f65b90dbb2117137e1fe213e5a8ac5d32c57a785c9a840a20c",
            "XML 1.0 [81]: EncName cannot start with a space", false),
        new("hst-lhs-007", "eduni/misc/007.xml", 51,
            "0fcc1fc486096eda1651958a907dfaa8c10c9602ba2c0e506dd4db19853d68ce",
            "XML 1.0 4.3.3: UTF8 BOM conflicts with iso-8859-1 declaration", false)
    ];

    [CorpusFact, Trait("Category", "Corpus")]
    public void Original_negative_witnesses_preserve_transport_scope_and_syntax_expectations()
    {
        string configured = CorpusRepository.CorpusRoot;
        Assert.True(Path.IsPathFullyQualified(configured), "Corpus root must be absolute.");
        foreach (var pin in Pins)
        {
            byte[] bytes = File.ReadAllBytes(Path.Combine(configured, pin.Path));
            Assert.Equal(pin.Length, bytes.Length);
            Assert.Equal(pin.Sha256, Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant());
            bool encodingSensitive = string.Equals(pin.Id, "hst-lhs-007", StringComparison.Ordinal);
            int bom = bytes.AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }) ? 3 : 0;
            string text = new UTF8Encoding(false, true).GetString(bytes, bom, bytes.Length - bom);
            Assert.DoesNotContain("<!DOCTYPE", text);
            output.WriteLine($"{pin.Id}: normative=reject; {pin.Rule}; bytes={pin.Length}; sha256={pin.Sha256}");

            using var productionStream = new MemoryStream(bytes, writable: false);
            string production = Observe(() => HistoricalNativeReaderFactory.CreateReader(productionStream, SecureOptions()));
            Report(pin, "production encoding-aware Stream", production);
            Assert.Equal("reject", production);
            if (encodingSensitive)
            {
                // #148 explicitly migrates only this production expectation. Previous receipt
                // at 2f9ef3474f67b90fb56ba8c2de32f6d696e7ce47 pinned production=accept,
                // KNOWN ACCEPTANCE / NORMATIVE DISCREPANCY; normative=reject. Original
                // path, byte length, SHA256, rule and candidate InvalidEncoding pin stay intact.
                output.WriteLine($"{pin.Id}: #148 migrated previous production=accept known discrepancy to normative production=reject");
                // Keep a genuine native rejection, separate from normalized ordinary failures.
                using var nativeInput = new MemoryStream(bytes, writable: false);
                Assert.Throws<XmlException>(() =>
                {
                    using var reader = HistoricalNativeReaderFactory.CreateReader(nativeInput, SecureOptions());
                    while (reader.Read()) { }
                });
                Assert.True(nativeInput.CanRead);
                foreach (var options in new[] { XmlSerializerOptions.Default, new XmlSerializerOptions
                    { MaxCharactersInDocument = 4096, MaxCharactersFromEntities = 1024, MaxDepth = 16 } })
                {
                    using var ordinaryInput = new MemoryStream(bytes, writable: false);
                    var error = Assert.Throws<XmlProcessingException>(() =>
                    {
                        using var reader = options.CreateReader(ordinaryInput);
                        while (reader.Read()) { }
                    });
                    var cause = Assert.IsType<System.Text.Xml.Internal.Reader.ParserFailure>(error.InnerException);
                    Assert.Equal(System.Text.Xml.Internal.Reader.ParserErrorCode.InvalidEncoding, cause.Code);
                    Assert.Equal("XML encoding declaration contradicts the byte-order mark or signature.", cause.RawMessage);
                    Assert.Equal(cause.LineNumber, error.LineNumber);
                    Assert.Equal(cause.LinePosition, error.LinePosition);
                    Assert.True(error.LineNumber > 0); Assert.True(error.LinePosition > 0);
                    Assert.Equal(new XmlProcessingException(cause.RawMessage, cause, cause.LineNumber, cause.LinePosition).Message, error.Message);
                    Assert.True(ordinaryInput.CanRead);
                    Report(pin, "ordinary public Stream (normalized InvalidEncoding; borrowed input)", "reject");
                }
            }

            using var candidateStream = new MemoryStream(bytes, writable: false);
            if (encodingSensitive)
            {
                var failure = Assert.Throws<ParserFailure>(() =>
                {
                    using var reader = new CandidateXmlReader(candidateStream, allowDtd: false,
                        documentLimit: 4096, entityLimit: 1024, elementDepthLimit: 16, bufferSize: 1, historicalExperimentalSemantics: true);
                    while (reader.Read()) { }
                });
                Assert.Equal(ParserErrorCode.InvalidEncoding, failure.Code);
                Report(pin, "candidate Stream (InvalidEncoding)", "reject");
            }
            else
            {
                string candidate = Observe(() => new CandidateXmlReader(candidateStream, allowDtd: false,
                    documentLimit: 4096, entityLimit: 1024, elementDepthLimit: 16, bufferSize: 1, historicalExperimentalSemantics: true));
                Report(pin, "candidate Stream", candidate);
                Assert.Equal("reject", candidate);
            }

            if (encodingSensitive)
            {
                output.WriteLine($"{pin.Id}: production/candidate TextReader=N/A (BOM/declaration compatibility is a byte-level rule); Utf8XmlReader=N/A (non-UTF8 declared encoding outside shared grammar)");
                continue;
            }
            using var productionText = new StringReader(text);
            string decodedProduction = Observe(() => HistoricalNativeReaderFactory.CreateReader(productionText, SecureOptions()));
            Report(pin, "production decoded TextReader", decodedProduction);
            Assert.Equal("reject", decodedProduction);
            using var candidateText = new StringReader(text);
            string decodedCandidate = Observe(() => new CandidateXmlReader(candidateText, allowDtd: false,
                documentLimit: 4096, entityLimit: 1024, elementDepthLimit: 16, bufferSize: 1, historicalExperimentalSemantics: true));
            Report(pin, "candidate decoded TextReader", decodedCandidate);
            Assert.Equal("reject", decodedCandidate);

            if (!pin.SharedGrammar)
            {
                output.WriteLine($"{pin.Id}: Utf8XmlReader=N/A (XML declaration outside this base-grammar comparison)");
                continue;
            }
            // Every two-part split, including empty first and empty final blocks. Only syntax
            // rejection is compared: provisional events before failure are not a document oracle.
            for (int split = 0; split <= bytes.Length; split++)
            {
                var reader = new Utf8XmlReader();
                Action feed = () =>
                {
                    reader.Feed(bytes.AsSpan(0, split), false, out _);
                    reader.Feed(bytes.AsSpan(split), true, out _);
                };
                Assert.Throws<FormatException>(feed); // PolicyException must NOT qualify as syntax.
                Assert.Throws<InvalidOperationException>(() => reader.Feed(ReadOnlySpan<byte>.Empty, true, out _));
            }
            output.WriteLine($"{pin.Id}: Utf8XmlReader syntax reject at all {bytes.Length + 1} splits, including bounds");
        }
    }

    [CorpusFact, Trait("Category", "Corpus")]
    public void Original_invalid_no_prolog_witness_is_accepted_nonvalidating_with_ordered_events()
    {
        string root = CorpusRepository.CorpusRoot;
        Assert.True(Path.IsPathFullyQualified(root), "Corpus root must be absolute.");
        byte[] bytes = File.ReadAllBytes(Path.Combine(root, "oasis/p01pass1.xml"));
        Assert.Equal(33, bytes.Length);
        Assert.Equal("e0bfacb4b8b716ada376d5802561c258da58c56795d3ba1255430f7c8052491d",
            Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant());
        Assert.Equal("<doc>\r\n<a><b><c/></b></a>\r\n</doc>", Encoding.UTF8.GetString(bytes));
        // Original oasis/oasis.xml: o-p01pass1, TYPE=invalid, section 2.1 [1],
        // 'no prolog'. Invalid means accept for these nonvalidating readers, not not-wf.
        // Literal oracle is independent of every parser and retains text/event order.
        Utf8XmlReader.Token[] expected =
        [
            new(Utf8XmlReader.TokenKind.StartElement, "doc", ""),
            new(Utf8XmlReader.TokenKind.Text, "", "\n"),
            new(Utf8XmlReader.TokenKind.StartElement, "a", ""),
            new(Utf8XmlReader.TokenKind.StartElement, "b", ""),
            new(Utf8XmlReader.TokenKind.StartElement, "c", ""),
            new(Utf8XmlReader.TokenKind.EndElement, "c", ""),
            new(Utf8XmlReader.TokenKind.EndElement, "b", ""),
            new(Utf8XmlReader.TokenKind.EndElement, "a", ""),
            new(Utf8XmlReader.TokenKind.Text, "", "\n"),
            new(Utf8XmlReader.TokenKind.EndElement, "doc", "")
        ];
        string text = new UTF8Encoding(false, true).GetString(bytes);
        using var nativeStream = new MemoryStream(bytes, writable: false);
        using var nativeText = new StringReader(text);
        using var candidateStream = new MemoryStream(bytes, writable: false);
        using var candidateText = new StringReader(text);
        using var ns = HistoricalNativeReaderFactory.CreateReader(nativeStream, SecureOptions());
        using var nt = HistoricalNativeReaderFactory.CreateReader(nativeText, SecureOptions());
        using var cs = new CandidateXmlReader(candidateStream, allowDtd: false,
            documentLimit: 4096, entityLimit: 1024, elementDepthLimit: 16, bufferSize: 1, historicalExperimentalSemantics: true);
        using var ct = new CandidateXmlReader(candidateText, allowDtd: false,
            documentLimit: 4096, entityLimit: 1024, elementDepthLimit: 16, bufferSize: 1, historicalExperimentalSemantics: true);
        foreach (var reader in new CoreXmlReader[] { ns, nt, cs, ct })
            Assert.Equal(expected, StructuralEvents(reader));
        for (int split = 0; split <= bytes.Length; split++)
        {
            var reader = new Utf8XmlReader();
            var first = reader.Feed(bytes.AsSpan(0, split), false, out int consumedFirst);
            var last = reader.Feed(bytes.AsSpan(split), true, out int consumedLast);
            Assert.Equal(split, consumedFirst);
            Assert.Equal(bytes.Length - split, consumedLast);
            Assert.Equal(expected, first.Concat(last).ToArray());
        }
        output.WriteLine("o-p01pass1: TYPE=invalid; expected=accept (nonvalidating); four reader routes and all 34 token splits; ordered structural events and CRLF normalization");
    }

    private static Utf8XmlReader.Token[] StructuralEvents(CoreXmlReader reader)
    {
        var events = new List<Utf8XmlReader.Token>();
        while (reader.Read())
        {
            switch (reader.NodeType)
            {
                case CoreXmlNodeType.Element:
                    Assert.Equal(0, reader.AttributeCount);
                    events.Add(new(Utf8XmlReader.TokenKind.StartElement, reader.Name, ""));
                    if (reader.IsEmptyElement)
                        events.Add(new(Utf8XmlReader.TokenKind.EndElement, reader.Name, ""));
                    break;
                case CoreXmlNodeType.EndElement:
                    events.Add(new(Utf8XmlReader.TokenKind.EndElement, reader.Name, ""));
                    break;
                case CoreXmlNodeType.Text:
                case CoreXmlNodeType.Whitespace:
                case CoreXmlNodeType.SignificantWhitespace:
                    events.Add(new(Utf8XmlReader.TokenKind.Text, "", reader.Value));
                    break;
                default:
                    Assert.Fail($"Unexpected node: {reader.NodeType}");
                    break;
            }
        }
        return events.ToArray();
    }

    private static XmlSerializerOptions SecureOptions() => new()
    {
        AllowDtd = false, MaxCharactersInDocument = 4096, MaxCharactersFromEntities = 1024, MaxDepth = 16
    };

    private static string Observe(Func<CoreXmlReader> create)
    {
        try
        {
            using var reader = create();
            while (reader.Read()) { }
            return "accept";
        }
        catch (ParserFailure e) when (e.Code is ParserErrorCode.MalformedDocument or ParserErrorCode.TruncatedToken
            or ParserErrorCode.InvalidEncoding or ParserErrorCode.MalformedSubset) { return "reject"; }
        catch (XmlException) { return "reject"; }
        // Unsupported/policy/quota, decoder and harness errors propagate, never masquerading as rejection.
    }

    private void Report(Pin pin, string route, string actual) =>
        output.WriteLine($"{pin.Id}: {route}; expected=reject; actual={actual}; status={(string.Equals(actual, "reject", StringComparison.Ordinal) ? "syntax agreement" : "NORMATIVE DISCREPANCY")}");

    private sealed record Pin(string Id, string Path, int Length, string Sha256, string Rule, bool SharedGrammar);
}
