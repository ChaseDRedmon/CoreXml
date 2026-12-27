using System.Globalization;
using System.Text;
using CoreXml.Catalogs;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Catalogs.Tests;

public sealed class CatalogRadixTrieTests
{
    [Test]
    public void RadixTrie_EmptyPrefixAndSuffix_MatchAndAreOverriddenByLongerEntries()
    {
        var prefixes = new List<(string Key, string Value)>
        {
            ("", "root-default"),
            ("abc", "abc-val"),
            ("abcdef", "abcdef-val"),
            ("a", "a-val"),
            ("abx", "abx-val"),
        };

        XmlCatalogRadixTrie fwd = XmlCatalogRadixTrie.BuildFirstMatch(prefixes, static e => e.Key, reversed: false);

        fwd.TryMatchLongest(ReadOnlySpan<char>.Empty, out int idx).ShouldBeTrue();
        prefixes[idx].Value.ShouldBe("root-default");

        fwd.TryMatchLongest("z".AsSpan(), out idx).ShouldBeTrue();
        prefixes[idx].Value.ShouldBe("root-default");

        fwd.TryMatchLongest("ab".AsSpan(), out idx).ShouldBeTrue();
        prefixes[idx].Value.ShouldBe("a-val");

        fwd.TryMatchLongest("abcde".AsSpan(), out idx).ShouldBeTrue();
        prefixes[idx].Value.ShouldBe("abc-val");

        fwd.TryMatchLongest("abcdefg".AsSpan(), out idx).ShouldBeTrue();
        prefixes[idx].Value.ShouldBe("abcdef-val");

        fwd.TryMatchLongest("abxyz".AsSpan(), out idx).ShouldBeTrue();
        prefixes[idx].Value.ShouldBe("abx-val");

        var suffixes = new List<(string Key, string Value)>
        {
            ("", "root-suffix"),
            (".xsd", "xsd-val"),
            ("common.xsd", "common-val"),
            ("v2/common.xsd", "v2-val"),
        };

        XmlCatalogRadixTrie rev = XmlCatalogRadixTrie.BuildFirstMatch(suffixes, static e => e.Key, reversed: true);

        rev.TryMatchLongestReversed(ReadOnlySpan<char>.Empty, out idx).ShouldBeTrue();
        suffixes[idx].Value.ShouldBe("root-suffix");

        rev.TryMatchLongestReversed("no-match.xml".AsSpan(), out idx).ShouldBeTrue();
        suffixes[idx].Value.ShouldBe("root-suffix");

        rev.TryMatchLongestReversed("a.xsd".AsSpan(), out idx).ShouldBeTrue();
        suffixes[idx].Value.ShouldBe("xsd-val");

        rev.TryMatchLongestReversed("x/common.xsd".AsSpan(), out idx).ShouldBeTrue();
        suffixes[idx].Value.ShouldBe("common-val");

        rev.TryMatchLongestReversed("http://a/v2/common.xsd".AsSpan(), out idx).ShouldBeTrue();
        suffixes[idx].Value.ShouldBe("v2-val");
    }

    [Test]
    public void RadixTrie_MultiLevelSplits_ExactMatch_AndDocumentOrderTies()
    {
        var entries = new List<(string Key, string Value)>
        {
            ("http://example.invalid/alpha/beta/gamma/", "gamma-first"),
            ("http://example.invalid/alpha/beta/delta/", "delta-first"),
            ("http://example.invalid/alpha/beta/", "beta-first"),
            ("http://example.invalid/alpha/beta/", "beta-second"),
            ("http://example.invalid/alpha/", "alpha-first"),
            ("http://example.invalid/alpha/beta/gamma/", "gamma-second"),
            ("http://example.invalid/alpha/b", "b-first"),
            ("http://example.invalid/", "root-http"),
        };

        XmlCatalogRadixTrie trie = XmlCatalogRadixTrie.BuildFirstMatch(entries, static e => e.Key, reversed: false);

        // Exact matches and tie-breaking (first in document order wins)
        trie.TryMatchLongest("http://example.invalid/alpha/beta/gamma/".AsSpan(), out int idx).ShouldBeTrue();
        entries[idx].Value.ShouldBe("gamma-first");

        trie.TryMatchLongest("http://example.invalid/alpha/beta/".AsSpan(), out idx).ShouldBeTrue();
        entries[idx].Value.ShouldBe("beta-first");

        // Split edge boundary (1 char short falls back to shorter prefix)
        trie.TryMatchLongest("http://example.invalid/alpha/bet".AsSpan(), out idx).ShouldBeTrue();
        entries[idx].Value.ShouldBe("b-first");

        trie.TryMatchLongest("http://example.invalid/alpha/a".AsSpan(), out idx).ShouldBeTrue();
        entries[idx].Value.ShouldBe("alpha-first");

        // Miss (shorter than shortest rule)
        trie.TryMatchLongest("http://example.invali".AsSpan(), out _).ShouldBeFalse();

        // Ordinal case sensitivity
        trie.TryMatchLongest("HTTP://example.invalid/".AsSpan(), out _).ShouldBeFalse();
    }

    [Test]
    public void RadixTrie_GroupedDelegate_WalksLongestToShortest_WithDocumentOrderTies()
    {
        var entries = new List<(string Key, string Value)>
        {
            ("", "empty-1"),
            ("http://a/", "a-1"),
            ("http://a/b/", "ab-1"),
            ("http://a/", "a-2"),
            ("http://a/b/c/", "abc-1"),
            ("http://a/b/", "ab-2"),
            ("http://a/b/c/d/", "abcd-unused"),
            ("", "empty-2"),
        };

        XmlCatalogRadixTrie trie = XmlCatalogRadixTrie.BuildGrouped(entries, static e => e.Key, out var packed);

        var visited = new List<string>();
        int term = trie.FindLastTerminal("http://a/b/c/item.xsd".AsSpan());
        while (term >= 0)
        {
            trie.GetTerminal(term, out int start, out int count, out int prev);
            for (int i = start; i < start + count; i++)
                visited.Add(packed[i].Value);
            term = prev;
        }

        visited.ShouldBe(["abc-1", "ab-1", "ab-2", "a-1", "a-2", "empty-1", "empty-2"]);
    }

    [Test]
    public void Catalog_DelegateFallback_DuplicatePrefixes_AndAnyDelegateMatchedBlocksNextCatalog()
    {
        var files = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal)
        {
            ["d-long.xml"] = Encoding.UTF8.GetBytes("""
                <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
                  <uri name="http://x/y/z/only-long" uri="from-long.xsd"/>
                </catalog>
                """),
            ["d-mid-1.xml"] = Encoding.UTF8.GetBytes("""
                <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
                  <uri name="http://x/y/z/shared" uri="from-mid-1.xsd"/>
                </catalog>
                """),
            ["d-mid-2.xml"] = Encoding.UTF8.GetBytes("""
                <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
                  <uri name="http://x/y/z/shared" uri="from-mid-2-should-not-win.xsd"/>
                  <uri name="http://x/y/z/mid-2-only" uri="from-mid-2.xsd"/>
                </catalog>
                """),
            ["d-short.xml"] = Encoding.UTF8.GetBytes("""
                <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
                  <uri name="http://x/y/z/short-only" uri="from-short.xsd"/>
                </catalog>
                """),
            ["d-pub-miss.xml"] = Encoding.UTF8.GetBytes("""
                <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog"/>
                """),
            ["next.xml"] = Encoding.UTF8.GetBytes("""
                <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
                  <uri name="http://x/y/z/blocked" uri="blocked-by-delegate.xsd"/>
                  <public publicId="-//Blocked//Pub//EN" uri="blocked-pub.dtd"/>
                  <system systemId="http://blocked-sys/a.xsd" uri="blocked-sys.xsd"/>
                  <uri name="http://unmatched/ok" uri="from-next.xsd"/>
                </catalog>
                """),
        };

        const string rootXml = """
            <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
              <delegateURI uriStartString="http://x/" catalog="d-short.xml"/>
              <delegateURI uriStartString="http://x/y/" catalog="d-mid-1.xml"/>
              <delegateURI uriStartString="http://x/y/" catalog="d-mid-2.xml"/>
              <delegateURI uriStartString="http://x/y/z/" catalog="d-long.xml"/>
              <delegatePublic publicIdStartString="-//Blocked//" catalog="d-pub-miss.xml"/>
              <delegateSystem systemIdStartString="http://blocked-sys/" catalog="d-pub-miss.xml"/>
              <nextCatalog catalog="next.xml"/>
            </catalog>
            """;

        XmlCatalog root = XmlCatalog.Parse(
            Encoding.UTF8.GetBytes(rootXml),
            new XmlCatalogOptions(),
            baseUri: "root.xml",
            externalCatalogLoader: key => files.TryGetValue(key, out ReadOnlyMemory<byte> b) ? (ReadOnlyMemory<byte>?)b : null);

        root.TryResolveUri("http://x/y/z/only-long", out string? r1).ShouldBeTrue();
        r1.ShouldBe("from-long.xsd");

        root.TryResolveUri("http://x/y/z/shared", out string? r2).ShouldBeTrue();
        r2.ShouldBe("from-mid-1.xsd");

        root.TryResolveUri("http://x/y/z/mid-2-only", out string? r3).ShouldBeTrue();
        r3.ShouldBe("from-mid-2.xsd");

        root.TryResolveUri("http://x/y/z/short-only", out string? r4).ShouldBeTrue();
        r4.ShouldBe("from-short.xsd");

        // Matched delegates with no hit MUST block nextCatalog (OASIS §7.1.2).
        root.TryResolveUri("http://x/y/z/blocked", out _).ShouldBeFalse();
        root.TryResolvePublic("-//Blocked//Pub//EN", out _).ShouldBeFalse();
        root.TryResolveSystem("http://blocked-sys/a.xsd", out _).ShouldBeFalse();

        // Unmatched prefix falls through to nextCatalog.
        root.TryResolveUri("http://unmatched/ok", out string? r5).ShouldBeTrue();
        r5.ShouldBe("from-next.xsd");
    }

    [Test]
    public void Catalog_RewriteAndSuffix_UnicodeAndSurrogates_AndDocumentOrderTies()
    {
        const string xml = """
            <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
              <rewriteURI uriStartString="http://example.invalid/r/" rewritePrefix="first/"/>
              <rewriteURI uriStartString="http://example.invalid/r/" rewritePrefix="second/"/>
              <uriSuffix uriSuffix="&#x1F600;.xsd" uri="emoji-full.xsd"/>
              <uriSuffix uriSuffix="&#x1F601;.xsd" uri="emoji-grin.xsd"/>
              <uriSuffix uriSuffix="caf&#x00E9;.xsd" uri="nfc.xsd"/>
              <uriSuffix uriSuffix="cafe&#x0301;.xsd" uri="nfd.xsd"/>
              <uriSuffix uriSuffix=".xsd" uri="dot-xsd-first.xsd"/>
              <uriSuffix uriSuffix=".xsd" uri="dot-xsd-second.xsd"/>
              <systemSuffix systemIdSuffix="a/b.dtd" uri="sys-long.dtd"/>
              <systemSuffix systemIdSuffix="b.dtd" uri="sys-short.dtd"/>
            </catalog>
            """;

        XmlCatalog catalog = XmlCatalog.Parse(xml);

        // Exact prefix match and document-order tie
        catalog.TryResolveUri("http://example.invalid/r/", out string? exactRw).ShouldBeTrue();
        exactRw.ShouldBe("first/");
        catalog.TryResolveUri("http://example.invalid/r/sub.xsd", out string? remRw).ShouldBeTrue();
        remRw.ShouldBe("first/sub.xsd");

        // Surrogate pair matching (ordinal char-unit reversal)
        catalog.TryResolveUri("http://u/\uD83D\uDE00.xsd", out string? emoji).ShouldBeTrue();
        emoji.ShouldBe("emoji-full.xsd");
        catalog.TryResolveUri("http://u/\uD83D\uDE01.xsd", out string? grinEmoji).ShouldBeTrue();
        grinEmoji.ShouldBe("emoji-grin.xsd");
        catalog.TryResolveUri("http://u/\uD83D\uDE02.xsd", out string? otherEmoji).ShouldBeTrue();
        otherEmoji.ShouldBe("dot-xsd-first.xsd");

        // Direct trie test for lone low surrogate vs full surrogate pair (cannot appear in valid XML 1.0)
        var rawSuffixes = new List<(string Key, string Value)>
        {
            ("\uD83D\uDE00.xsd", "pair"),
            ("\uDE00.xsd", "low-only"),
        };
        XmlCatalogRadixTrie rawTrie = XmlCatalogRadixTrie.BuildFirstMatch(rawSuffixes, static e => e.Key, reversed: true);
        rawTrie.TryMatchLongestReversed("http://u/\uD83D\uDE00.xsd".AsSpan(), out int rawIdx).ShouldBeTrue();
        rawSuffixes[rawIdx].Value.ShouldBe("pair");
        rawTrie.TryMatchLongestReversed("http://u/x\uDE00.xsd".AsSpan(), out rawIdx).ShouldBeTrue();
        rawSuffixes[rawIdx].Value.ShouldBe("low-only");
        rawTrie.TryMatchLongestReversed("http://u/\uD83D\uDE01.xsd".AsSpan(), out _).ShouldBeFalse();

        // Ordinal combining-mark distinction
        catalog.TryResolveUri("http://u/caf\u00E9.xsd", out string? nfc).ShouldBeTrue();
        nfc.ShouldBe("nfc.xsd");
        catalog.TryResolveUri("http://u/cafe\u0301.xsd", out string? nfd).ShouldBeTrue();
        nfd.ShouldBe("nfd.xsd");

        // System suffix
        catalog.TryResolveSystem("http://s/a/b.dtd", out string? sysLong).ShouldBeTrue();
        sysLong.ShouldBe("sys-long.dtd");
        catalog.TryResolveSystem("http://s/x/b.dtd", out string? sysShort).ShouldBeTrue();
        sysShort.ShouldBe("sys-short.dtd");
    }

    [Test]
    public void RadixTrie_DeepChain_AndHighFanOut_MatchOracle()
    {
        // Deep single chain (2,000 levels) must build & freeze iteratively with zero stack overflow.
        const int depth = 2_000;
        var sbKey = new StringBuilder(depth);
        var deepEntries = new List<(string Key, string Value)>(depth);
        for (int i = 0; i < depth; i++)
        {
            sbKey.Append((char)('a' + (i % 26)));
            deepEntries.Add((sbKey.ToString(), $"d{i}"));
        }

        XmlCatalogRadixTrie deepFwd = XmlCatalogRadixTrie.BuildFirstMatch(deepEntries, static e => e.Key, reversed: false);
        deepFwd.TryMatchLongest(sbKey.ToString().AsSpan(), out int idx).ShouldBeTrue();
        deepEntries[idx].Value.ShouldBe($"d{depth - 1}");
        deepFwd.TryMatchLongest(sbKey.ToString().AsSpan(0, 1234), out idx).ShouldBeTrue();
        deepEntries[idx].Value.ShouldBe("d1233");

        XmlCatalogRadixTrie deepDel = XmlCatalogRadixTrie.BuildGrouped(deepEntries, static e => e.Key, out var packed);
        int count = 0;
        int term = deepDel.FindLastTerminal(sbKey.ToString().AsSpan());
        while (term >= 0)
        {
            deepDel.GetTerminal(term, out int start, out int cnt, out int prev);
            cnt.ShouldBe(1);
            packed[start].Value.ShouldBe($"d{depth - 1 - count}");
            count++;
            term = prev;
        }
        count.ShouldBe(depth);

        // High fan-out (> LinearScanThreshold) triggers binary search path.
        var fanOutEntries = new List<(string Key, string Value)>(500);
        for (int i = 0; i < 500; i++)
            fanOutEntries.Add((((char)(0x0100 + i)).ToString() + "/item", $"f{i}"));

        XmlCatalogRadixTrie fanOut = XmlCatalogRadixTrie.BuildFirstMatch(fanOutEntries, static e => e.Key, reversed: false);
        for (int i = 0; i < 500; i++)
        {
            string probe = ((char)(0x0100 + i)).ToString() + "/item/x";
            fanOut.TryMatchLongest(probe.AsSpan(), out idx).ShouldBeTrue();
            fanOutEntries[idx].Value.ShouldBe($"f{i}");
        }
        fanOut.TryMatchLongest(((char)(0x0100 + 501)).ToString() + "/item", out _).ShouldBeFalse();
    }

    [Test]
    public void ThousandPlusRules_MatchBruteForceReferenceOracle()
    {
        var rng = new Random(12345);
        var rewriteRules = new List<(string Prefix, string Rewrite, int Order)>(1_200);
        var suffixRules = new List<(string Suffix, string Uri, int Order)>(1_200);
        var delegateRules = new List<(string Prefix, string CatUri, int Order)>(600);
        var delegateFiles = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal);

        var sb = new StringBuilder(256_000);
        sb.Append("<catalog xmlns=\"urn:oasis:names:tc:entity:xmlns:xml:catalog\">");

        string[] segments = ["a", "ab", "b", "api", "v1", "v2", "ns", "schema", "common", "types", "sub", "item"];

        for (int i = 0; i < 1_200; i++)
        {
            int segCount = 1 + (i % 5);
            var keySb = new StringBuilder("http://oracle.invalid/");
            for (int s = 0; s < segCount; s++)
            {
                keySb.Append(segments[rng.Next(segments.Length)]);
                keySb.Append('/');
            }
            if (i % 7 == 0)
                keySb.Append(i % 23);

            string prefix = keySb.ToString();
            string rewrite = $"rw-{i}/";
            rewriteRules.Add((prefix, rewrite, i));
            sb.Append(CultureInfo.InvariantCulture, $"<rewriteURI uriStartString=\"{prefix}\" rewritePrefix=\"{rewrite}\"/>");
        }

        for (int i = 0; i < 1_200; i++)
        {
            int segCount = 1 + (i % 4);
            var keySb = new StringBuilder();
            for (int s = 0; s < segCount; s++)
            {
                keySb.Append(segments[rng.Next(segments.Length)]);
                keySb.Append('/');
            }
            keySb.Append(CultureInfo.InvariantCulture, $"{i % 40}.xsd");

            string suffix = keySb.ToString();
            string uri = $"suf-{i}.xsd";
            suffixRules.Add((suffix, uri, i));
            sb.Append(CultureInfo.InvariantCulture, $"<uriSuffix uriSuffix=\"{suffix}\" uri=\"{uri}\"/>");
        }

        // Delegate catalog keyed by urn:del:
        for (int i = 0; i < 600; i++)
        {
            int segCount = 1 + (i % 4);
            var keySb = new StringBuilder("urn:del:");
            for (int s = 0; s < segCount; s++)
            {
                keySb.Append(segments[rng.Next(segments.Length)]);
                keySb.Append(':');
            }
            string prefix = keySb.ToString();
            string catFile = $"del-{i}.xml";
            delegateRules.Add((prefix, catFile, i));
            // Only every 5th delegate actually resolves a target so fallback chains are exercised.
            if (i % 5 == 0)
            {
                delegateFiles[catFile] = Encoding.UTF8.GetBytes(
                    $"<catalog xmlns=\"urn:oasis:names:tc:entity:xmlns:xml:catalog\"><rewriteURI uriStartString=\"urn:del:\" rewritePrefix=\"hit-{i}/\"/></catalog>");
            }
            else
            {
                delegateFiles[catFile] = Encoding.UTF8.GetBytes(
                    "<catalog xmlns=\"urn:oasis:names:tc:entity:xmlns:xml:catalog\"/>");
            }
            sb.Append(CultureInfo.InvariantCulture, $"<delegateURI uriStartString=\"{prefix}\" catalog=\"{catFile}\"/>");
        }

        sb.Append("</catalog>");

        XmlCatalog catalog = XmlCatalog.Parse(
            Encoding.UTF8.GetBytes(sb.ToString()),
            new XmlCatalogOptions { MaxEntries = 10_000 },
            baseUri: "oracle.xml",
            externalCatalogLoader: key => delegateFiles.TryGetValue(key, out ReadOnlyMemory<byte> b) ? (ReadOnlyMemory<byte>?)b : null);

        // Sort oracle copies by (Length DESC, Order ASC)
        var rewriteOracle = rewriteRules.OrderByDescending(static r => r.Prefix.Length).ThenBy(static r => r.Order).ToArray();
        var suffixOracle = suffixRules.OrderByDescending(static r => r.Suffix.Length).ThenBy(static r => r.Order).ToArray();
        var delegateOracle = delegateRules.OrderByDescending(static r => r.Prefix.Length).ThenBy(static r => r.Order).ToArray();

        // Check 500 rewriteURI queries (mix of hits, exact prefixes, and misses)
        for (int q = 0; q < 500; q++)
        {
            string input = q < 200
                ? rewriteRules[rng.Next(rewriteRules.Count)].Prefix
                : q < 450
                    ? rewriteRules[rng.Next(rewriteRules.Count)].Prefix + "leaf/" + q + ".xsd"
                    : "http://miss.invalid/" + q;

            string? expected = null;
            foreach (var r in rewriteOracle)
            {
                if (input.StartsWith(r.Prefix, StringComparison.Ordinal))
                {
                    expected = r.Rewrite + input[r.Prefix.Length..];
                    break;
                }
            }

            bool matched = catalog.TryResolveUri(input, out string? actual);
            matched.ShouldBe(expected is not null);
            actual.ShouldBe(expected);
        }

        // Check 500 uriSuffix queries
        for (int q = 0; q < 500; q++)
        {
            string input = q < 400
                ? "http://other.invalid/" + segments[rng.Next(segments.Length)] + "/" + suffixRules[rng.Next(suffixRules.Count)].Suffix
                : "http://other.invalid/miss/" + q + ".xml";

            string? expected = null;
            foreach (var s in suffixOracle)
            {
                if (input.EndsWith(s.Suffix, StringComparison.Ordinal))
                {
                    expected = s.Uri;
                    break;
                }
            }

            bool matched = catalog.TryResolveUri(input, out string? actual);
            matched.ShouldBe(expected is not null);
            actual.ShouldBe(expected);
        }

        // Check 300 delegateURI queries (verifies longest-to-shortest fallback order matches oracle)
        for (int q = 0; q < 300; q++)
        {
            string input = q < 250
                ? delegateRules[rng.Next(delegateRules.Count)].Prefix + "leaf"
                : "urn:nomatch:" + q;

            string? expected = null;
            foreach (var d in delegateOracle)
            {
                if (input.StartsWith(d.Prefix, StringComparison.Ordinal))
                {
                    if (d.Order % 5 == 0)
                    {
                        expected = $"hit-{d.Order}/" + input["urn:del:".Length..];
                        break;
                    }
                }
            }

            bool matched = catalog.TryResolveUri(input, out string? actual);
            matched.ShouldBe(expected is not null);
            actual.ShouldBe(expected);
        }
    }

    [Test]
    public void ReadBoundedStream_EnforcesLimits_SeekableNonSeekable_AndAboveArrayMaxLength()
    {
        byte[] payload = Encoding.UTF8.GetBytes("""<catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog"><uri name="urn:a" uri="a.xsd"/></catalog>""");

        // Exact limit succeeds (seekable and non-seekable).
        var exactOpts = new XmlCatalogOptions { MaxCatalogBytes = payload.Length };
        using (var ms = new MemoryStream(payload))
            XmlCatalog.Parse(ms, exactOpts).EntryCount.ShouldBe(1);
        using (var ns = new NonSeekableStream(payload))
            XmlCatalog.Parse(ns, exactOpts).EntryCount.ShouldBe(1);

        // Limit - 1 fails with LimitExceeded: default options are privacy-safe, and explicit opt-out preserves exact error messages.
        var defaultTightOpts = new XmlCatalogOptions { MaxCatalogBytes = payload.Length - 1 };
        defaultTightOpts.PrivacySafeDiagnostics.ShouldBeTrue();
        using (var ms = new MemoryStream(payload))
        {
            var ex = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() => XmlCatalog.Parse(ms, defaultTightOpts, "/secret/cat.xml"));
            ex.FailureKind.ShouldBe(XmlCatalogFailureKind.LimitExceeded);
            ex.Message.ShouldBe($"Catalog stream exceeds MaxCatalogBytes ({payload.Length - 1}).");
            ex.CatalogUri.ShouldBeNull();
        }

        var tightOpts = new XmlCatalogOptions { MaxCatalogBytes = payload.Length - 1, PrivacySafeDiagnostics = false };
        using (var ms = new MemoryStream(payload))
        {
            var ex = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() => XmlCatalog.Parse(ms, tightOpts, "cat.xml"));
            ex.FailureKind.ShouldBe(XmlCatalogFailureKind.LimitExceeded);
            ex.Message.ShouldBe($"Catalog stream 'cat.xml' exceeds MaxCatalogBytes ({payload.Length - 1}).");
        }

        using (var ns = new NonSeekableStream(payload))
        {
            var ex = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() => XmlCatalog.Parse(ns, tightOpts, "cat.xml"));
            ex.FailureKind.ShouldBe(XmlCatalogFailureKind.LimitExceeded);
            ex.Message.ShouldBe($"Catalog stream 'cat.xml' exceeds MaxCatalogBytes ({payload.Length - 1}).");
        }

        var privacyOpts = new XmlCatalogOptions { MaxCatalogBytes = payload.Length - 1, PrivacySafeDiagnostics = true };
        using (var ns = new NonSeekableStream(payload))
        {
            var ex = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() => XmlCatalog.Parse(ns, privacyOpts, "/secret/cat.xml"));
            ex.FailureKind.ShouldBe(XmlCatalogFailureKind.LimitExceeded);
            ex.Message.ShouldBe($"Catalog stream exceeds MaxCatalogBytes ({payload.Length - 1}).");
        }

        // Resource path message wording preserved via internal helper when PrivacySafeDiagnostics is explicitly disabled.
        using (var ns = new NonSeekableStream(payload))
        {
            var ex = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() =>
                XmlCatalogPathGuard.ReadBoundedStream(ns, payload.Length - 1, tightOpts, "res.xsd", isCatalogStream: false));
            ex.FailureKind.ShouldBe(XmlCatalogFailureKind.LimitExceeded);
            ex.Message.ShouldBe($"Resource 'res.xsd' exceeds MaxCatalogBytes ({payload.Length - 1}).");
        }

        // MaxCatalogBytes > Array.MaxLength works without overflow.
        var hugeOpts = new XmlCatalogOptions { MaxCatalogBytes = (long)Array.MaxLength + 4096 };
        using (var ns = new NonSeekableStream(payload))
            XmlCatalog.Parse(ns, hugeOpts).EntryCount.ShouldBe(1);
    }

    [Test]
    public void IdentifierAndPathGuard_LongPoolAndDeepSegmentEdgeCases()
    {
        // Public ID > 256 chars exercises ArrayPool<char>.Shared path.
        string longRaw = "  -//Test//" + new string('A', 200) + "   \t  " + new string('B', 200) + "//EN  ";
        string longExpected = "-//Test//" + new string('A', 200) + " " + new string('B', 200) + "//EN";
        XmlCatalogIdentifier.NormalizePublicId(longRaw).ShouldBe(longExpected);

        // URN publicid > 256 chars exercises ArrayPool<char>.Shared path.
        string longUrn = "urn:publicid:-:Test:" + new string('X', 200) + "+" + new string('Y', 200) + ":EN";
        string longUrnExpected = "-//Test//" + new string('X', 200) + " " + new string('Y', 200) + "//EN";
        XmlCatalogIdentifier.UnwrapUrnPublicId(longUrn).ShouldBe(longUrnExpected);

        // Deep path (> 64 segments) exercises ArrayPool<int>.Shared growth in both RemoveDotSegments and NormalizeVirtualPath.
        var deepRel = string.Join('/', Enumerable.Range(0, 80).Select(static i => $"d{i}")) + "/../end.xsd";
        var expectedRel = string.Join('/', Enumerable.Range(0, 79).Select(static i => $"d{i}")) + "/end.xsd";
        XmlCatalogIdentifier.RemoveDotSegments(deepRel).ShouldBe(expectedRel);
        XmlCatalogPathGuard.NormalizeVirtualPath(deepRel.Replace('/', '\\'), new XmlCatalogOptions()).ShouldBe(expectedRel);

        // Traversal rejection on virtual path
        var ex = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() =>
            XmlCatalogPathGuard.NormalizeVirtualPath(@"a\b\..\..\..\secret.xsd", new XmlCatalogOptions()));
        ex.FailureKind.ShouldBe(XmlCatalogFailureKind.PathTraversal);

        // Trailing slash preservation and root handling in RemoveDotSegments
        XmlCatalogIdentifier.RemoveDotSegments("/a/b/../..").ShouldBe("/");
        XmlCatalogIdentifier.RemoveDotSegments("a/b/../").ShouldBe("a/");
        XmlCatalogIdentifier.RemoveDotSegments("../a/../..").ShouldBe("../..");
    }

    private sealed class NonSeekableStream(byte[] data) : Stream
    {
        private int _pos;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override int Read(Span<byte> buffer)
        {
            int n = Math.Min(buffer.Length, data.Length - _pos);
            if (n <= 0)
                return 0;
            data.AsSpan(_pos, n).CopyTo(buffer);
            _pos += n;
            return n;
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
