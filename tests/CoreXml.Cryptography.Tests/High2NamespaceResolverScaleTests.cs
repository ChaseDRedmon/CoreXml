using System.Diagnostics;
using System.Globalization;
using System.Text;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Cryptography.Tests;

public sealed class High2NamespaceResolverScaleTests
{
    [Test]
    public void Issue1298_NamespaceResolver_16384Bindings_RepeatedScopesAndReset_ScaleCorrectly()
    {
        const int bindingCount = 16_384;
        using var resolver = new Utf8XmlNamespaceResolver(maxBindings: 65_536);

        byte[][] prefixes = new byte[bindingCount][];
        byte[][] uris = new byte[bindingCount][];
        for (int i = 0; i < bindingCount; i++)
        {
            prefixes[i] = Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"ns{i}"));
            uris[i] = Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"urn:crypto:scale:{i}"));
        }

        var sw = Stopwatch.StartNew();

        for (int round = 0; round < 2; round++)
        {
            resolver.PushScope();
            resolver.Declare(ReadOnlySpan<byte>.Empty, "urn:crypto:default:outer"u8);
            for (int i = 0; i < bindingCount; i++)
                resolver.Declare(prefixes[i], uris[i]);

            // Nested scope rebinds default and a few prefixes
            resolver.PushScope();
            resolver.Declare(ReadOnlySpan<byte>.Empty, "urn:crypto:default:inner"u8);
            resolver.Declare(prefixes[1], "urn:crypto:shadow:1"u8);
            resolver.Declare(prefixes[bindingCount / 2], "urn:crypto:shadow:mid"u8);

            for (int i = 0; i < 8_192; i++)
            {
                resolver.TryLookupNamespace(ReadOnlySpan<byte>.Empty, isAttribute: false, out ReadOnlySpan<byte> defUri).ShouldBeTrue();
                defUri.SequenceEqual("urn:crypto:default:inner"u8).ShouldBeTrue();

                int idx = i * 2;
                resolver.TryLookupNamespace(prefixes[idx], isAttribute: false, out ReadOnlySpan<byte> uri).ShouldBeTrue();
                uri.SequenceEqual(idx == bindingCount / 2 ? "urn:crypto:shadow:mid"u8 : uris[idx]).ShouldBeTrue();
            }

            resolver.TryLookupPrefix(uris[1], out _).ShouldBeFalse();
            resolver.TryLookupPrefix(uris[bindingCount / 2], out _).ShouldBeFalse();
            resolver.TryLookupPrefix("urn:crypto:shadow:1"u8, out ReadOnlySpan<byte> p1).ShouldBeTrue();
            p1.SequenceEqual(prefixes[1]).ShouldBeTrue();

            resolver.PopScope();

            resolver.TryLookupNamespace(ReadOnlySpan<byte>.Empty, isAttribute: false, out ReadOnlySpan<byte> outerDef).ShouldBeTrue();
            outerDef.SequenceEqual("urn:crypto:default:outer"u8).ShouldBeTrue();
            resolver.TryLookupNamespace(prefixes[1], isAttribute: false, out ReadOnlySpan<byte> restored1).ShouldBeTrue();
            restored1.SequenceEqual(uris[1]).ShouldBeTrue();
            resolver.TryLookupPrefix(uris[1], out ReadOnlySpan<byte> rev1).ShouldBeTrue();
            rev1.SequenceEqual(prefixes[1]).ShouldBeTrue();

            resolver.Reset();
            resolver.BindingCount.ShouldBe(0);
            resolver.CurrentDepth.ShouldBe(0);
        }

        sw.Stop();
        (sw.Elapsed < TimeSpan.FromSeconds(10)).ShouldBeTrue($"Namespace resolver scale loop elapsed {sw.Elapsed}.");
    }

    [Test]
    public void Issue1298_CanonicalizerAndPreflight_ManyActiveNamespaceBindings_CompleteQuickly()
    {
        const int nsCount = 1_000;
        const int elemCount = 512;

        var sb = new StringBuilder(nsCount * 40 + elemCount * 24);
        sb.Append("<root xmlns=\"urn:crypto:root\"");
        for (int i = 0; i < nsCount; i++)
        {
            sb.Append(" xmlns:p").Append(i.ToString(CultureInfo.InvariantCulture))
              .Append("=\"urn:crypto:p:").Append(i.ToString(CultureInfo.InvariantCulture)).Append('"');
        }
        sb.Append('>');
        for (int i = 0; i < elemCount; i++)
        {
            int nsIdx = i % nsCount;
            sb.Append("<item><p").Append(nsIdx.ToString(CultureInfo.InvariantCulture))
              .Append(":leaf/></item>");
        }
        sb.Append("</root>");

        byte[] utf8 = Encoding.UTF8.GetBytes(sb.ToString());
        var highLimits = new XmlSecurityLimits
        {
            MaxAttributesPerElement = 1_024,
            MaxNamespaceBindings = 1_024,
            MaxExpandedCanonicalBytes = 8 * 1024 * 1024,
            MaxAggregateWorkUnits = 2_000_000,
        };

        var sw = Stopwatch.StartNew();
        _ = XmlSecurityPreflight.Analyze(utf8, XmlTargetSelector.WholeDocument, limits: highLimits);
        byte[] canonical = Utf8Canonicalizer.CanonicalizeToUtf8Bytes(utf8, new XmlCanonicalizationOptions
        {
            Algorithm = XmlCanonicalizationAlgorithm.ExclusiveC14n10WithoutComments,
            Limits = highLimits,
        });
        sw.Stop();

        string canonicalText = Encoding.UTF8.GetString(canonical);
        canonicalText.ShouldStartWith("<root xmlns=\"urn:crypto:root\">",Shouldly.Case.Sensitive);
        canonicalText.ShouldContain("<p0:leaf xmlns:p0=\"urn:crypto:p:0\"></p0:leaf>",Shouldly.Case.Sensitive);
        (sw.Elapsed < TimeSpan.FromSeconds(10)).ShouldBeTrue($"Canonicalization with {nsCount} bindings elapsed {sw.Elapsed}.");
    }
}
