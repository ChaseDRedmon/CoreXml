using System.Text;
using CoreXml;
using Xunit;

namespace CoreXml.Tests;

[Collection(SequentialAllocationCollection.Name)]
public sealed class Utf8XmlNamespaceResolverTests
{
    [Fact]
    public void ScopePushDeclareShadowUndeclareAndPop_MatchesNamespacesInXml10()
    {
        using var ns = new Utf8XmlNamespaceResolver();
        Assert.Equal(0, ns.CurrentDepth);
        Assert.Equal(0, ns.BindingCount);
        Assert.False(ns.HasBindings);

        // Depth 1: default namespace + prefix p
        ns.PushScope();
        Assert.Equal(1, ns.CurrentDepth);
        Assert.True(ns.TryDeclare(ReadOnlySpan<byte>.Empty, "xmlns"u8, "urn:default:1"u8));
        Assert.True(ns.TryDeclare("xmlns"u8, "p"u8, "urn:p:1"u8));
        Assert.False(ns.TryDeclare(ReadOnlySpan<byte>.Empty, "id"u8, "x1"u8));
        Assert.Equal(2, ns.BindingCount);
        Assert.True(ns.HasBindings);

        // Unprefixed element inherits default namespace; unprefixed attribute is ALWAYS empty namespace
        Assert.Equal("urn:default:1", Encoding.UTF8.GetString(ns.LookupNamespace(ReadOnlySpan<byte>.Empty, isAttribute: false)));
        Assert.True(ns.LookupNamespace(ReadOnlySpan<byte>.Empty, isAttribute: true).IsEmpty);
        Assert.Equal("urn:p:1", Encoding.UTF8.GetString(ns.LookupNamespace("p"u8, isAttribute: false)));
        Assert.Equal("urn:p:1", Encoding.UTF8.GetString(ns.LookupNamespace("p"u8, isAttribute: true)));
        Assert.Equal("http://www.w3.org/XML/1998/namespace", Encoding.UTF8.GetString(ns.LookupNamespace("xml"u8, isAttribute: true)));

        // Depth 2: undeclare default namespace (xmlns=""), shadow p -> urn:p:2
        ns.PushScope();
        ns.Declare(ReadOnlySpan<byte>.Empty, ReadOnlySpan<byte>.Empty);
        ns.Declare("p"u8, "urn:p:2"u8);
        Assert.Equal(4, ns.BindingCount);
        Assert.True(ns.LookupNamespace(ReadOnlySpan<byte>.Empty, isAttribute: false).IsEmpty);
        Assert.Equal("urn:p:2", Encoding.UTF8.GetString(ns.LookupNamespace("p"u8)));

        // TryLookupPrefix skips shadowed urn:p:1 and finds urn:p:2 -> "p", empty -> ""
        Assert.False(ns.TryLookupPrefix("urn:p:1"u8, out _));
        Assert.True(ns.TryLookupPrefix("urn:p:2"u8, out ReadOnlySpan<byte> pfx2));
        Assert.True(pfx2.SequenceEqual("p"u8));
        Assert.True(ns.TryLookupPrefix(ReadOnlySpan<byte>.Empty, out ReadOnlySpan<byte> emptyPfx));
        Assert.True(emptyPfx.IsEmpty);
        Assert.True(ns.TryLookupPrefix(Utf8XmlNamespaceResolver.XmlNamespaceUtf8, out ReadOnlySpan<byte> xmlPfx));
        Assert.True(xmlPfx.SequenceEqual("xml"u8));

        // GetBinding inspection
        ns.GetBinding(1, out int bDepth, out ReadOnlySpan<byte> bPfx, out ReadOnlySpan<byte> bUri);
        Assert.Equal(1, bDepth);
        Assert.True(bPfx.SequenceEqual("p"u8));
        Assert.True(bUri.SequenceEqual("urn:p:1"u8));
        Assert.Throws<ArgumentOutOfRangeException>(() => ns.GetBinding(-1, out _, out _, out _));
        Assert.Throws<ArgumentOutOfRangeException>(() => ns.GetBinding(4, out _, out _, out _));

        // Pop depth 2 -> depth 1 bindings restored
        ns.PopScope();
        Assert.Equal(1, ns.CurrentDepth);
        Assert.Equal(2, ns.BindingCount);
        Assert.Equal("urn:default:1", Encoding.UTF8.GetString(ns.LookupNamespace(ReadOnlySpan<byte>.Empty)));
        Assert.Equal("urn:p:1", Encoding.UTF8.GetString(ns.LookupNamespace("p"u8)));
        Assert.False(ns.TryLookupPrefix(ReadOnlySpan<byte>.Empty, out _));

        // Pop depth 1 -> empty
        ns.PopScope();
        Assert.Equal(0, ns.CurrentDepth);
        Assert.Equal(0, ns.BindingCount);
        Assert.False(ns.HasBindings);
    }

    [Fact]
    public void ReservationAndIllegalBindings_RejectPerNamespacesInXml10()
    {
        using var ns = new Utf8XmlNamespaceResolver();

        // Depth 0 guards
        Assert.Throws<InvalidOperationException>(() => ns.PopScope());
        Assert.Throws<InvalidOperationException>(() => ns.Declare("p"u8, "urn:x"u8));

        ns.PushScope();

        // Explicit legal xml binding is allowed
        ns.Declare("xml"u8, Utf8XmlNamespaceResolver.XmlNamespaceUtf8);

        // Illegal bindings
        Assert.Throws<FormatException>(() => ns.Declare("xmlns"u8, "urn:any"u8));
        Assert.Throws<FormatException>(() => ns.Declare("xmlns"u8, Utf8XmlNamespaceResolver.XmlnsNamespaceUtf8));
        Assert.Throws<FormatException>(() => ns.Declare("p"u8, Utf8XmlNamespaceResolver.XmlnsNamespaceUtf8));
        Assert.Throws<FormatException>(() => ns.Declare(ReadOnlySpan<byte>.Empty, Utf8XmlNamespaceResolver.XmlnsNamespaceUtf8));
        Assert.Throws<FormatException>(() => ns.Declare("xml"u8, "urn:wrong"u8));
        Assert.Throws<FormatException>(() => ns.Declare("other"u8, Utf8XmlNamespaceResolver.XmlNamespaceUtf8));
        Assert.Throws<FormatException>(() => ns.Declare(ReadOnlySpan<byte>.Empty, Utf8XmlNamespaceResolver.XmlNamespaceUtf8));
        Assert.Throws<FormatException>(() => ns.Declare("p"u8, ReadOnlySpan<byte>.Empty)); // XML 1.0 prefix undeclaration illegal

        // Undeclared / reserved prefix lookups fail closed
        Assert.False(ns.TryLookupNamespace("missing"u8, isAttribute: false, out _));
        Assert.False(ns.TryLookupNamespace("xmlns"u8, isAttribute: false, out _));
        Assert.False(ns.TryLookupNamespace("xmlns"u8, isAttribute: true, out _));
        Assert.Throws<FormatException>(() => ns.LookupNamespace("missing"u8));
        Assert.Throws<FormatException>(() => ns.LookupNamespace("xmlns"u8));
    }

    [Fact]
    public void ExpandedAttributeUniqueness_DetectsDuplicatesInLinearAndWideHashPaths()
    {
        using var ns = new Utf8XmlNamespaceResolver();
        ns.PushScope();
        ns.Declare("a"u8, "urn:shared"u8);
        ns.Declare("b"u8, "urn:shared"u8);

        // Small element (linear path <= 32)
        ns.BeginAttributeCheck();
        Assert.True(ns.TryAddExpandedAttribute(ReadOnlySpan<byte>.Empty, "id"u8));
        Assert.True(ns.TryAddExpandedAttribute(ns.LookupNamespace("a"u8, isAttribute: true), "id"u8));
        Assert.False(ns.TryAddExpandedAttribute(ns.LookupNamespace("b"u8, isAttribute: true), "id"u8));
        Assert.Throws<FormatException>(() => ns.AddExpandedAttribute(ns.LookupNamespace("b"u8, isAttribute: true), "id"u8));

        // Wide element (> 32 attributes -> open-addressed hash table path + resize > 64)
        ns.BeginAttributeCheck();
        for (int i = 0; i < 90; i++)
        {
            byte[] local = Encoding.UTF8.GetBytes($"attr{i}");
            Assert.True(ns.TryAddExpandedAttribute("urn:shared"u8, local));
        }

        // Duplicate of early, boundary, and late attributes detected in O(1)
        Assert.False(ns.TryAddExpandedAttribute("urn:shared"u8, "attr0"u8));
        Assert.False(ns.TryAddExpandedAttribute("urn:shared"u8, "attr32"u8));
        Assert.False(ns.TryAddExpandedAttribute("urn:shared"u8, "attr89"u8));
        Assert.True(ns.TryAddExpandedAttribute("urn:other"u8, "attr0"u8));

        // Subsequent BeginAttributeCheck clears hash state cleanly
        ns.BeginAttributeCheck();
        Assert.True(ns.TryAddExpandedAttribute("urn:shared"u8, "attr0"u8));
    }

    [Fact]
    public void MaxBindings_ResetZeroAllocReuse_And_DisposeSafety()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new Utf8XmlNamespaceResolver(-1));

        using (var zero = new Utf8XmlNamespaceResolver(maxBindings: 0))
        {
            zero.PushScope();
            var ex = Assert.Throws<XmlProcessingException>(() => zero.Declare("p"u8, "urn:x"u8));
            Assert.Equal(XmlProcessingFailureKind.MaxSizeExceeded, ex.FailureKind);
        }

        var resolver = new Utf8XmlNamespaceResolver(maxBindings: 4);
        Assert.Equal(4, resolver.MaxBindings);

        // Warmup so pooled buffers are rented and Tier-1 JIT compiles
        for (int i = 0; i < 40; i++)
            RunDocumentCycle(resolver);

        // Steady-state repeated Reset() + sibling Push/Declare/Lookup/AttrCheck/Pop allocates 0 bytes
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 200; i++)
            RunDocumentCycle(resolver);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0L, allocated);

        // Dispose is idempotent and subsequent operations throw ObjectDisposedException
        resolver.Dispose();
        resolver.Dispose();
        Assert.Throws<ObjectDisposedException>(() => resolver.PushScope());
        Assert.Throws<ObjectDisposedException>(() => resolver.Reset());
        Assert.Throws<ObjectDisposedException>(() => resolver.TryDeclare(ReadOnlySpan<byte>.Empty, "id"u8, "v"u8));
        Assert.Throws<ObjectDisposedException>(() => resolver.TryLookupNamespace("p"u8, isAttribute: false, out _));
        Assert.Throws<ObjectDisposedException>(() => _ = resolver.BindingCount);

        static void RunDocumentCycle(Utf8XmlNamespaceResolver r)
        {
            r.Reset();
            r.PushScope();
            r.Declare(ReadOnlySpan<byte>.Empty, "urn:root"u8);
            r.Declare("ns"u8, "urn:child"u8);
            r.BeginAttributeCheck();
            r.AddExpandedAttribute(ReadOnlySpan<byte>.Empty, "id"u8);
            r.AddExpandedAttribute(r.LookupNamespace("ns"u8, isAttribute: true), "id"u8);
            for (int j = 0; j < 20; j++)
            {
                r.PushScope();
                r.Declare("tmp"u8, "urn:temp:namespace:uri"u8);
                _ = r.LookupNamespace("tmp"u8);
                _ = r.LookupNamespace("ns"u8);
                r.PopScope();
            }
            r.PopScope();
        }
    }

    [Fact]
    public void CharSpanOverloads_StackAndPoolPaths_AndZeroSteadyStateAllocations()
    {
        using var resolver = new Utf8XmlNamespaceResolver();
        resolver.PushScope();

        // Short stackalloc path: Declare, TryDeclare, TryLookupNamespace (byte span & string), LookupNamespace, TryAddExpandedAttribute
        resolver.Declare(ReadOnlySpan<char>.Empty, "urn:default".AsSpan());
        resolver.Declare("p"u8, "urn:prefix-utf8".AsSpan());
        Assert.True(resolver.TryDeclare("xmlns".AsSpan(), "s".AsSpan(), "urn:soap".AsSpan()));
        Assert.False(resolver.TryDeclare("s".AsSpan(), "attr".AsSpan(), "val".AsSpan()));

        Assert.True(resolver.TryLookupNamespace(ReadOnlySpan<char>.Empty, isAttribute: false, out string? defNs));
        Assert.Equal("urn:default", defNs);
        Assert.True(resolver.TryLookupNamespace(ReadOnlySpan<char>.Empty, isAttribute: true, out string? attrDefNs));
        Assert.Equal(string.Empty, attrDefNs);
        Assert.Equal("urn:prefix-utf8", resolver.LookupNamespace("p".AsSpan()));
        Assert.True(resolver.TryLookupNamespace("s".AsSpan(), isAttribute: true, out ReadOnlySpan<byte> soapUtf8));
        Assert.True(soapUtf8.SequenceEqual("urn:soap"u8));
        Assert.False(resolver.TryLookupNamespace("missing".AsSpan(), isAttribute: false, out string? missing));
        Assert.Null(missing);
        Assert.Throws<FormatException>(() => resolver.LookupNamespace("missing".AsSpan()));

        // Duplicate expanded attribute check via char spans
        resolver.BeginAttributeCheck();
        Assert.True(resolver.TryAddExpandedAttribute("urn:soap".AsSpan(), "id".AsSpan()));
        Assert.False(resolver.TryAddExpandedAttribute("urn:soap".AsSpan(), "id".AsSpan()));
        Assert.True(resolver.TryAddExpandedAttribute(ReadOnlySpan<char>.Empty, "id".AsSpan()));

        // Long (> 256 byte) prefix & URI exercise ArrayPool fallback cleanly
        string longPrefix = "p" + new string('a', 120);
        string longUri = "urn:long:" + new string('u', 400);
        resolver.Declare(longPrefix.AsSpan(), longUri.AsSpan());
        Assert.Equal(longUri, resolver.LookupNamespace(longPrefix.AsSpan()));
        Assert.True(resolver.TryAddExpandedAttribute(longUri.AsSpan(), longPrefix.AsSpan()));
        Assert.False(resolver.TryAddExpandedAttribute(longUri.AsSpan(), longPrefix.AsSpan()));

        resolver.PopScope();

        // Warmup + steady-state zero-allocation check for ReadOnlySpan<char> Declare/TryLookupNamespace(out ReadOnlySpan<byte>)/TryAddExpandedAttribute
        for (int i = 0; i < 40; i++)
            RunCharCycle(resolver);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++)
            RunCharCycle(resolver);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0L, allocated);

        static void RunCharCycle(Utf8XmlNamespaceResolver r)
        {
            r.Reset();
            r.PushScope();
            r.Declare("ns".AsSpan(), "urn:zero-alloc".AsSpan());
            Assert.True(r.TryLookupNamespace("ns".AsSpan(), isAttribute: false, out ReadOnlySpan<byte> uri));
            Assert.True(uri.SequenceEqual("urn:zero-alloc"u8));
            r.BeginAttributeCheck();
            Assert.True(r.TryAddExpandedAttribute("urn:zero-alloc".AsSpan(), "id".AsSpan()));
            r.PopScope();
        }
    }
}
