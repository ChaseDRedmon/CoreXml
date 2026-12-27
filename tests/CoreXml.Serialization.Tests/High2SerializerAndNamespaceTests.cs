using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.Serialization;
using System.Text;
using CoreXml.Internal;
using CoreXml.Serialization;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public record class High2CyclicRecordNode
{
    public string? Name { get; set; }
    public High2CyclicRecordNode? Next { get; set; }
    public HashSet<High2CyclicRecordNode>? Friends { get; set; }
}

public record class High2ComparableRecordNode : IComparable<High2ComparableRecordNode>
{
    public string? Name { get; set; }
    public High2ComparableRecordNode? Next { get; set; }

    public int CompareTo(High2ComparableRecordNode? other)
    {
        if (other is null) return 1;
        int cmp = string.CompareOrdinal(Name, other.Name);
        if (cmp != 0) return cmp;
        if (Next is null && other.Next is null) return 0;
        if (Next is null) return -1;
        if (other.Next is null) return 1;
        return Next.CompareTo(other.Next);
    }
}

public sealed class High2SetHost
{
    public HashSet<High2CyclicRecordNode>? HashItems { get; set; }
    public SortedSet<High2ComparableRecordNode>? SortedItems { get; set; }
    public ImmutableHashSet<High2CyclicRecordNode>? ImmutableHashItems { get; set; }
    public ImmutableSortedSet<High2ComparableRecordNode>? ImmutableSortedItems { get; set; }

    [XmlElement("Unwrapped", IsUnwrapped = true)]
    public HashSet<High2CyclicRecordNode>? UnwrappedSet { get; set; }
}

public sealed class High2PlainClassNode
{
    public string? Name { get; set; }
    public High2PlainClassNode? Next { get; set; }
}

public sealed class High2PlainSetHost
{
    public HashSet<High2PlainClassNode>? Items { get; set; }
}

[DataContract(IsReference = true, Namespace = "urn:high2:dc")]
public record class High2DcRecordNode
{
    [DataMember(Order = 0)]
    public string? Name { get; set; }

    [DataMember(Order = 1)]
    public High2DcRecordNode? Next { get; set; }
}

[DataContract(IsReference = true, Namespace = "urn:high2:dc")]
public record class High2DcComparableRecord : IComparable<High2DcComparableRecord>
{
    [DataMember(Order = 0)]
    public string? Name { get; set; }

    [DataMember(Order = 1)]
    public High2DcComparableRecord? Next { get; set; }

    public int CompareTo(High2DcComparableRecord? other)
    {
        if (other is null) return 1;
        int cmp = string.CompareOrdinal(Name, other.Name);
        if (cmp != 0) return cmp;
        if (Next is null && other.Next is null) return 0;
        if (Next is null) return -1;
        if (other.Next is null) return 1;
        return Next.CompareTo(other.Next);
    }
}

[DataContract(Namespace = "urn:high2:dc")]
public sealed class High2DcMapHost
{
    [DataMember(Order = 0)]
    public Dictionary<High2DcRecordNode, string>? Map { get; set; }

    [DataMember(Order = 1)]
    public HashSet<High2DcRecordNode>? Set { get; set; }
}

[DataContract(Namespace = "urn:high2:dc")]
public sealed class High2DcSortedMapHost
{
    [DataMember(Order = 0)]
    public SortedDictionary<High2DcComparableRecord, string>? Map { get; set; }
}

[DataContract(IsReference = true, Namespace = "urn:high2:dc")]
public record class High2DcMidConstructHost
{
    [DataMember(Order = 0)]
    public Dictionary<High2DcMidConstructHost, string>? Map { get; set; }

    [DataMember(Order = 1)]
    public string? Name { get; set; }
}

public record class High2RecordWithImmutableArray
{
    public string? Name { get; set; }
    public ImmutableArray<High2CyclicRecordNode> Nodes { get; set; }
}

public sealed class High2DefaultImmutableArrayHost
{
    public HashSet<High2RecordWithImmutableArray>? Items { get; set; }
}

[DataContract(Namespace = "urn:high2:dc")]
public record struct High2DcCyclicStructKey
{
    [DataMember(Order = 0)]
    public string? Label { get; set; }

    [DataMember(Order = 1)]
    public High2DcRecordNode? Node { get; set; }
}

[DataContract(Namespace = "urn:high2:dc")]
public sealed class High2DcStructDictHost
{
    [DataMember(Order = 0)]
    public Dictionary<High2DcCyclicStructKey, string>? Map { get; set; }

    [DataMember(Order = 1)]
    public HashSet<High2DcCyclicStructKey>? Keys { get; set; }
}

public sealed class High2CustomListSet<T> : List<T>, ISet<T>
{
    private readonly HashSet<T> _set = [];

    public new bool Add(T item)
    {
        if (!_set.Add(item))
            return false;
        base.Add(item);
        return true;
    }

    void ICollection<T>.Add(T item) => _ = Add(item);
    public void ExceptWith(IEnumerable<T> other) => throw new NotSupportedException();
    public void IntersectWith(IEnumerable<T> other) => throw new NotSupportedException();
    public bool IsProperSubsetOf(IEnumerable<T> other) => throw new NotSupportedException();
    public bool IsProperSupersetOf(IEnumerable<T> other) => throw new NotSupportedException();
    public bool IsSubsetOf(IEnumerable<T> other) => throw new NotSupportedException();
    public bool IsSupersetOf(IEnumerable<T> other) => throw new NotSupportedException();
    public bool Overlaps(IEnumerable<T> other) => throw new NotSupportedException();
    public bool SetEquals(IEnumerable<T> other) => throw new NotSupportedException();
    public void SymmetricExceptWith(IEnumerable<T> other) => throw new NotSupportedException();
    public void UnionWith(IEnumerable<T> other) => throw new NotSupportedException();
}

public sealed class High2CustomListSetHost
{
    public High2CustomListSet<High2CyclicRecordNode>? Items { get; set; }
}

public sealed class High2CustomRefResolver : XmlReferenceResolver
{
    private readonly Dictionary<object, string> _toId = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, object> _toObj = new(StringComparer.Ordinal);
    private int _seq;

    public override void AddReference(string referenceId, object value) => _toObj.Add(referenceId, value);

    public override string GetReference(object value, out bool alreadyExists)
    {
        if (_toId.TryGetValue(value, out string? existing))
        {
            alreadyExists = true;
            return existing;
        }
        alreadyExists = false;
        string id = string.Create(CultureInfo.InvariantCulture, $"c{++_seq}");
        _toId.Add(value, id);
        return id;
    }

    public override object ResolveReference(string referenceId) => _toObj[referenceId];
}

[XmlSerializable(typeof(High2CyclicRecordNode))]
[XmlSerializable(typeof(High2SetHost))]
[XmlSerializable(typeof(High2PlainSetHost))]
[XmlSerializable(typeof(High2DefaultImmutableArrayHost))]
public partial class High2StandardRefContext : XmlSerializerContext;

[XmlSourceGenerationOptions(UseDataContractAttributes = true, PreserveObjectReferences = true)]
[XmlSerializable(typeof(High2DcMapHost))]
[XmlSerializable(typeof(High2DcSortedMapHost))]
[XmlSerializable(typeof(High2DcMidConstructHost))]
[XmlSerializable(typeof(High2DcStructDictHost))]
public partial class High2DcRefContext : XmlSerializerContext;

[XmlSourceGenerationOptions(UseDataContractAttributes = true, PreserveObjectReferences = false)]
[XmlSerializable(typeof(High2DcMapHost))]
[XmlSerializable(typeof(High2DcMidConstructHost))]
public partial class High2DcIsRefContext : XmlSerializerContext;

public sealed class High2CoreReaderModel
{
    public int Value { get; set; }
    public List<int>? Items { get; set; }
}

public sealed class High2CoreReaderTextModel
{
    [XmlText]
    public string Text { get; set; } = string.Empty;
}

public sealed class High2CoreReaderBase64TextModel
{
    [XmlText]
    public byte[] Data { get; set; } = [];
}

[XmlSerializable(typeof(High2CoreReaderModel))]
[XmlSerializable(typeof(High2CoreReaderTextModel))]
[XmlSerializable(typeof(High2CoreReaderBase64TextModel))]
public partial class High2CoreReaderContext : XmlSerializerContext;

[DataContract(Namespace = "urn:high2:dc")]
public sealed class High2DcTimestampHost
{
    [DataMember]
    public DateTimeOffset Timestamp { get; set; }
}

[DataContract(Namespace = "urn:high2:dc")]
public sealed class High2DcStringDictHost
{
    [DataMember]
    public Dictionary<string, string>? Entries { get; set; }
}

public sealed class High2NullableCollectionsModelA
{
    public int?[]? IntArray { get; set; }
    public List<int?>? IntList { get; set; }
}

public sealed class High2NullableCollectionsModelB
{
    public int?[]? IntArray { get; set; }
    public List<int?>? IntList { get; set; }
}

public sealed class High2SerializerAndNamespaceTests
{
    private const string RefNs = XmlReferenceHandler.ReferenceNamespace;
    private const string DcRefNs = XmlReferenceHandler.DataContractReferenceNamespace;
    private const string DcArraysNs = "http://schemas.microsoft.com/2003/10/Serialization/Arrays";
    private const string DcSystemNs = "http://schemas.datacontract.org/2004/07/System";
    private const string XsiNs = "http://www.w3.org/2001/XMLSchema-instance";

    private sealed class UnboundedCustomCoreXmlReader(CoreXmlReader inner, bool allowBinaryContent = true) : CoreXmlReader
    {
        public override CoreXmlNodeType NodeType => inner.NodeType;
        public override string Name => inner.Name;
        public override string LocalName => inner.LocalName;
        public override string Prefix => inner.Prefix;
        public override string NamespaceURI => inner.NamespaceURI;
        public override string Value => inner.Value;
        public override string BaseURI => inner.BaseURI;
        public override int Depth => inner.Depth;
        public override int AttributeCount => inner.AttributeCount;
        public override bool HasValue => inner.HasValue;
        public override bool IsEmptyElement => inner.IsEmptyElement;
        public override bool IsDefault => inner.IsDefault;
        public override char QuoteChar => inner.QuoteChar;
        public override string XmlLang => inner.XmlLang;
        public override CoreXmlSpace XmlSpace => inner.XmlSpace;
        public override bool EOF => inner.EOF;
        public override CoreXmlReadState ReadState => inner.ReadState;
        public override CoreXmlNameTable NameTable => inner.NameTable;
        public override CoreXmlReaderSettings? Settings => null;
        public override bool CanReadBinaryContent => allowBinaryContent && inner.CanReadBinaryContent;
        public override string? GetAttribute(string name) => inner.GetAttribute(name);
        public override string? GetAttribute(string name, string? namespaceURI) => inner.GetAttribute(name, namespaceURI);
        public override string GetAttribute(int i) => inner.GetAttribute(i);
        public override bool MoveToAttribute(string name) => inner.MoveToAttribute(name);
        public override bool MoveToAttribute(string name, string? ns) => inner.MoveToAttribute(name, ns);
        public override void MoveToAttribute(int i) => inner.MoveToAttribute(i);
        public override bool MoveToFirstAttribute() => inner.MoveToFirstAttribute();
        public override bool MoveToNextAttribute() => inner.MoveToNextAttribute();
        public override bool MoveToElement() => inner.MoveToElement();
        public override bool ReadAttributeValue() => inner.ReadAttributeValue();
        public override bool Read() => inner.Read();
        public override Task<bool> ReadAsync() => inner.ReadAsync();
        public override void Close() => inner.Close();
        public override string? LookupNamespace(string prefix) => inner.LookupNamespace(prefix);
        public override string? LookupPrefix(string namespaceName) => inner.LookupPrefix(namespaceName);
        public override IDictionary<string, string> GetNamespacesInScope(CoreXmlNamespaceScope scope) => inner.GetNamespacesInScope(scope);
        public override int ReadContentAsBase64(byte[] buffer, int index, int count) => inner.ReadContentAsBase64(buffer, index, count);
        public override int ReadElementContentAsBase64(byte[] buffer, int index, int count) => inner.ReadElementContentAsBase64(buffer, index, count);

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                inner.Dispose();
            base.Dispose(disposing);
        }
    }

    private static UnboundedCustomCoreXmlReader CreateCustomReader(string xml, int innerMaxDepth = 512, bool allowBinaryContent = true)
    {
        var opts = new XmlSerializerOptions { MaxDepth = innerMaxDepth };
        CoreXmlReader inner = opts.CreateReader(new StringReader(xml));
        return new UnboundedCustomCoreXmlReader(inner, allowBinaryContent);
    }

    private static string BuildNestedElement(string tag, int depth)
    {
        var sb = new StringBuilder(depth * (tag.Length * 2 + 5));
        for (int i = 0; i < depth; i++)
            sb.Append('<').Append(tag).Append('>');
        for (int i = 0; i < depth; i++)
            sb.Append("</").Append(tag).Append('>');
        return sb.ToString();
    }

    // ---- Issue #1298: Utf8XmlNamespaceResolver O(1) lookup & scale ----

    [Test]
    public void Issue1298_Scale16384PrefixedBindings_UnprefixedPrefixedAndReverseLookups_FastAndExact()
    {
        const int count = 16_384;
        using var resolver = new Utf8XmlNamespaceResolver(maxBindings: 65_536);
        resolver.PushScope();
        resolver.Declare(ReadOnlySpan<byte>.Empty, "urn:default:root"u8);

        byte[][] prefixes = new byte[count][];
        byte[][] uris = new byte[count][];
        for (int i = 0; i < count; i++)
        {
            prefixes[i] = Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"p{i}"));
            uris[i] = Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"urn:ns:{i}"));
            resolver.Declare(prefixes[i], uris[i]);
        }

        // Shadow a subset in an inner scope so TryLookupPrefix verifies O(1) shadowing check.
        resolver.PushScope();
        resolver.Declare(ReadOnlySpan<byte>.Empty, "urn:default:inner"u8);
        resolver.Declare(prefixes[0], "urn:ns:shadowed:0"u8);
        resolver.Declare(prefixes[count - 1], "urn:ns:shadowed:last"u8);

        var sw = Stopwatch.StartNew();

        // Thousands of unprefixed lookups (element + attribute)
        for (int i = 0; i < count; i++)
        {
            resolver.TryLookupNamespace(ReadOnlySpan<byte>.Empty, isAttribute: false, out ReadOnlySpan<byte> elemDefault).ShouldBeTrue();
            elemDefault.SequenceEqual("urn:default:inner"u8).ShouldBeTrue();

            resolver.TryLookupNamespace(ReadOnlySpan<byte>.Empty, isAttribute: true, out ReadOnlySpan<byte> attrDefault).ShouldBeTrue();
            attrDefault.IsEmpty.ShouldBeTrue();
        }

        // Thousands of prefixed lookups
        for (int i = 0; i < count; i++)
        {
            resolver.TryLookupNamespace(prefixes[i], isAttribute: false, out ReadOnlySpan<byte> resolved).ShouldBeTrue();
            if (i == 0)
                resolved.SequenceEqual("urn:ns:shadowed:0"u8).ShouldBeTrue();
            else if (i == count - 1)
                resolved.SequenceEqual("urn:ns:shadowed:last"u8).ShouldBeTrue();
            else
                resolved.SequenceEqual(uris[i]).ShouldBeTrue();
        }

        resolver.TryLookupNamespace("missing_prefix"u8, isAttribute: false, out _).ShouldBeFalse();

        // Reverse lookups on shadowed and unshadowed URIs
        resolver.TryLookupPrefix("urn:default:root"u8, out _).ShouldBeFalse();
        resolver.TryLookupPrefix("urn:default:inner"u8, out ReadOnlySpan<byte> defPrefix).ShouldBeTrue();
        defPrefix.IsEmpty.ShouldBeTrue();

        resolver.TryLookupPrefix(uris[0], out _).ShouldBeFalse();
        resolver.TryLookupPrefix(uris[count - 1], out _).ShouldBeFalse();
        resolver.TryLookupPrefix("urn:ns:shadowed:0"u8, out ReadOnlySpan<byte> p0).ShouldBeTrue();
        p0.SequenceEqual(prefixes[0]).ShouldBeTrue();

        for (int i = 1; i < count - 1; i += 256)
        {
            resolver.TryLookupPrefix(uris[i], out ReadOnlySpan<byte> rev).ShouldBeTrue();
            rev.SequenceEqual(prefixes[i]).ShouldBeTrue();
        }

        sw.Stop();
        (sw.Elapsed < TimeSpan.FromSeconds(10)).ShouldBeTrue($"Scale lookup elapsed {sw.Elapsed} exceeded threshold.");

        // Pop inner scope and verify exact O(1) restoration
        resolver.PopScope();
        resolver.TryLookupNamespace(ReadOnlySpan<byte>.Empty, isAttribute: false, out ReadOnlySpan<byte> restoredDefault).ShouldBeTrue();
        restoredDefault.SequenceEqual("urn:default:root"u8).ShouldBeTrue();
        resolver.TryLookupNamespace(prefixes[0], isAttribute: false, out ReadOnlySpan<byte> restored0).ShouldBeTrue();
        restored0.SequenceEqual(uris[0]).ShouldBeTrue();
        resolver.TryLookupNamespace(prefixes[count - 1], isAttribute: false, out ReadOnlySpan<byte> restoredLast).ShouldBeTrue();
        restoredLast.SequenceEqual(uris[count - 1]).ShouldBeTrue();
        resolver.TryLookupPrefix(uris[0], out ReadOnlySpan<byte> rev0).ShouldBeTrue();
        rev0.SequenceEqual(prefixes[0]).ShouldBeTrue();
    }

    [Test]
    public void Issue1298_Shadowing_ThresholdTransitions_PopScopeAndReset_RestoreExactBindings()
    {
        using var resolver = new Utf8XmlNamespaceResolver(maxBindings: 1024);

        // Linear mode (<= 16 prefixed bindings) + default unbinding
        resolver.PushScope();
        resolver.Declare(ReadOnlySpan<byte>.Empty, "urn:d1"u8);
        for (int i = 0; i < 16; i++)
            resolver.Declare(Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"a{i}")), Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"urn:a:{i}")));

        resolver.TryLookupNamespace(ReadOnlySpan<byte>.Empty, false, out ReadOnlySpan<byte> d1).ShouldBeTrue();
        d1.SequenceEqual("urn:d1"u8).ShouldBeTrue();
        resolver.TryLookupNamespace("a15"u8, false, out ReadOnlySpan<byte> a15).ShouldBeTrue();
        a15.SequenceEqual("urn:a:15"u8).ShouldBeTrue();

        // Cross threshold into hash table (> 16) and also rebind same prefix twice in same scope
        resolver.PushScope();
        resolver.Declare(ReadOnlySpan<byte>.Empty, ReadOnlySpan<byte>.Empty);
        resolver.Declare("a5"u8, "urn:override:1"u8);
        resolver.Declare("a5"u8, "urn:override:2"u8);
        for (int i = 16; i < 80; i++)
            resolver.Declare(Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"a{i}")), Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"urn:a:{i}")));

        resolver.TryLookupNamespace(ReadOnlySpan<byte>.Empty, false, out ReadOnlySpan<byte> unboundDefault).ShouldBeTrue();
        unboundDefault.IsEmpty.ShouldBeTrue();
        resolver.TryLookupPrefix(ReadOnlySpan<byte>.Empty, out ReadOnlySpan<byte> emptyPrefix).ShouldBeTrue();
        emptyPrefix.IsEmpty.ShouldBeTrue();
        resolver.TryLookupPrefix("urn:d1"u8, out _).ShouldBeFalse();

        resolver.TryLookupNamespace("a5"u8, false, out ReadOnlySpan<byte> a5Inner).ShouldBeTrue();
        a5Inner.SequenceEqual("urn:override:2"u8).ShouldBeTrue();
        resolver.TryLookupPrefix("urn:a:5"u8, out _).ShouldBeFalse();
        resolver.TryLookupPrefix("urn:override:1"u8, out _).ShouldBeFalse();
        resolver.TryLookupPrefix("urn:override:2"u8, out ReadOnlySpan<byte> a5Rev).ShouldBeTrue();
        a5Rev.SequenceEqual("a5"u8).ShouldBeTrue();

        // PopScope restores both default and LIFO bucket heads
        resolver.PopScope();
        resolver.TryLookupNamespace(ReadOnlySpan<byte>.Empty, false, out ReadOnlySpan<byte> d1Back).ShouldBeTrue();
        d1Back.SequenceEqual("urn:d1"u8).ShouldBeTrue();
        resolver.TryLookupNamespace("a5"u8, false, out ReadOnlySpan<byte> a5Back).ShouldBeTrue();
        a5Back.SequenceEqual("urn:a:5"u8).ShouldBeTrue();
        resolver.TryLookupNamespace("a79"u8, false, out _).ShouldBeFalse();
        resolver.TryLookupPrefix("urn:a:5"u8, out ReadOnlySpan<byte> a5RevBack).ShouldBeTrue();
        a5RevBack.SequenceEqual("a5"u8).ShouldBeTrue();

        // Reset clears all bindings and allows clean reuse across both linear and hashed regimes
        resolver.Reset();
        resolver.CurrentDepth.ShouldBe(0);
        resolver.BindingCount.ShouldBe(0);
        resolver.TryLookupNamespace(ReadOnlySpan<byte>.Empty, false, out ReadOnlySpan<byte> afterResetDefault).ShouldBeTrue();
        afterResetDefault.IsEmpty.ShouldBeTrue();
        resolver.TryLookupNamespace("a5"u8, false, out _).ShouldBeFalse();

        resolver.PushScope();
        resolver.Declare("fresh"u8, "urn:fresh"u8);
        resolver.TryLookupNamespace("fresh"u8, false, out ReadOnlySpan<byte> freshUri).ShouldBeTrue();
        freshUri.SequenceEqual("urn:fresh"u8).ShouldBeTrue();
        resolver.TryLookupNamespace("a0"u8, false, out _).ShouldBeFalse();

        for (int i = 0; i < 40; i++)
            resolver.Declare(Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"b{i}")), Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"urn:b:{i}")));
        resolver.TryLookupNamespace("b39"u8, false, out ReadOnlySpan<byte> b39).ShouldBeTrue();
        b39.SequenceEqual("urn:b:39"u8).ShouldBeTrue();
        resolver.TryLookupNamespace("fresh"u8, false, out ReadOnlySpan<byte> freshStill).ShouldBeTrue();
        freshStill.SequenceEqual("urn:fresh"u8).ShouldBeTrue();
    }

    [Test]
    public void Issue1298_Xml11PrefixedUndeclaration_ShadowingAndPopScope()
    {
        using var resolver = new Utf8XmlNamespaceResolver(maxBindings: 1024, XmlVersion.Xml11);
        resolver.PushScope();
        for (int i = 0; i < 32; i++)
            resolver.Declare(Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"x{i}")), Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"urn:x:{i}")));

        resolver.PushScope();
        resolver.Declare("x5"u8, ReadOnlySpan<byte>.Empty);
        resolver.Declare("x6"u8, "urn:x:rebound"u8);

        resolver.TryLookupNamespace("x5"u8, false, out _).ShouldBeFalse();
        resolver.TryLookupPrefix("urn:x:5"u8, out _).ShouldBeFalse();
        resolver.TryLookupPrefix("urn:x:6"u8, out _).ShouldBeFalse();
        resolver.TryLookupPrefix("urn:x:rebound"u8, out ReadOnlySpan<byte> reboundPrefix).ShouldBeTrue();
        reboundPrefix.SequenceEqual("x6"u8).ShouldBeTrue();

        resolver.PopScope();
        resolver.TryLookupNamespace("x5"u8, false, out ReadOnlySpan<byte> x5Restored).ShouldBeTrue();
        x5Restored.SequenceEqual("urn:x:5"u8).ShouldBeTrue();
        resolver.TryLookupPrefix("urn:x:5"u8, out ReadOnlySpan<byte> rev5).ShouldBeTrue();
        rev5.SequenceEqual("x5"u8).ShouldBeTrue();
        resolver.TryLookupNamespace("x6"u8, false, out ReadOnlySpan<byte> x6Restored).ShouldBeTrue();
        x6Restored.SequenceEqual("urn:x:6"u8).ShouldBeTrue();
    }

    [Test]
    public void Issue1298_OnePrefixedAnd16384DefaultBindings_PromotesToBucketsAndStaysFast()
    {
        const int defaultCount = 16_384;
        using var resolver = new Utf8XmlNamespaceResolver(maxBindings: 65_536);

        // Case 1: 1 prefixed binding followed by 16,384 default bindings
        resolver.PushScope();
        resolver.Declare("p0"u8, "urn:prefixed:0"u8);
        for (int i = 0; i < defaultCount; i++)
            resolver.Declare(ReadOnlySpan<byte>.Empty, Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"urn:def:{i}")));

        var sw = Stopwatch.StartNew();
        for (int i = 0; i < defaultCount; i++)
        {
            resolver.TryLookupNamespace("p0"u8, isAttribute: false, out ReadOnlySpan<byte> p0Uri).ShouldBeTrue();
            p0Uri.SequenceEqual("urn:prefixed:0"u8).ShouldBeTrue();
            resolver.TryLookupNamespace("missing"u8, isAttribute: false, out _).ShouldBeFalse();
        }
        sw.Stop();
        (sw.Elapsed < TimeSpan.FromSeconds(5)).ShouldBeTrue($"Mixed 1-prefixed + {defaultCount}-default lookup elapsed {sw.Elapsed}.");

        resolver.TryLookupNamespace(ReadOnlySpan<byte>.Empty, isAttribute: false, out ReadOnlySpan<byte> lastDef).ShouldBeTrue();
        lastDef.SequenceEqual(Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"urn:def:{defaultCount - 1}"))).ShouldBeTrue();
        resolver.TryLookupPrefix("urn:prefixed:0"u8, out ReadOnlySpan<byte> revP0).ShouldBeTrue();
        revP0.SequenceEqual("p0"u8).ShouldBeTrue();

        // Case 2: Reset, then 16,384 default bindings followed by 1 prefixed binding
        resolver.Reset();
        resolver.PushScope();
        for (int i = 0; i < defaultCount; i++)
            resolver.Declare(ReadOnlySpan<byte>.Empty, Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"urn:d2:{i}")));
        resolver.Declare("pLate"u8, "urn:prefixed:late"u8);

        for (int i = 0; i < 4_096; i++)
        {
            resolver.TryLookupNamespace("pLate"u8, isAttribute: false, out ReadOnlySpan<byte> lateUri).ShouldBeTrue();
            lateUri.SequenceEqual("urn:prefixed:late"u8).ShouldBeTrue();
        }

        resolver.PopScope();
        resolver.BindingCount.ShouldBe(0);
        resolver.TryLookupNamespace("pLate"u8, isAttribute: false, out _).ShouldBeFalse();
    }

    // ---- Issue #1297: Prevent StackOverflowException & premature hash corruption ----

    private static XmlSerializerOptions CreateStandardRefOptions(bool useContext)
    {
        var opts = new XmlSerializerOptions { ReferenceHandler = XmlReferenceHandler.Preserve };
        if (useContext)
            opts.TypeInfoResolver = High2StandardRefContext.Default;
        return opts;
    }
    [TestCase(false)]
    [TestCase(true)]
    public void Issue1297_CyclicRecordInHashedAndOrderedSets_ThrowsCatchableException(bool useContext)
    {
        XmlSerializerOptions opts = CreateStandardRefOptions(useContext);

        string cyclicHashSetXml =
            $"<High2SetHost xmlns:z=\"{RefNs}\">" +
            "<HashItems><Item z:id=\"1\"><Name>loop</Name><Next z:ref=\"1\" /></Item></HashItems>" +
            "</High2SetHost>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<High2SetHost>(cyclicHashSetXml, opts));

        string cyclicImmutableHashSetXml =
            $"<High2SetHost xmlns:z=\"{RefNs}\">" +
            "<ImmutableHashItems><Item z:id=\"1\"><Name>loop</Name><Next z:ref=\"1\" /></Item></ImmutableHashItems>" +
            "</High2SetHost>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<High2SetHost>(cyclicImmutableHashSetXml, opts));

        string cyclicUnwrappedHashSetXml =
            $"<High2SetHost xmlns:z=\"{RefNs}\">" +
            "<Unwrapped z:id=\"1\"><Name>loop</Name><Next z:ref=\"1\" /></Unwrapped>" +
            "</High2SetHost>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<High2SetHost>(cyclicUnwrappedHashSetXml, opts));

        string cyclicSortedSetXml =
            $"<High2SetHost xmlns:z=\"{RefNs}\">" +
            "<SortedItems>" +
            "<Item z:id=\"1\"><Name>a</Name><Next z:ref=\"1\" /></Item>" +
            "<Item z:id=\"2\"><Name>a</Name><Next z:ref=\"2\" /></Item>" +
            "</SortedItems>" +
            "</High2SetHost>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<High2SetHost>(cyclicSortedSetXml, opts));

        string cyclicImmutableSortedSetXml =
            $"<High2SetHost xmlns:z=\"{RefNs}\">" +
            "<ImmutableSortedItems>" +
            "<Item z:id=\"1\"><Name>a</Name><Next z:ref=\"1\" /></Item>" +
            "<Item z:id=\"2\"><Name>a</Name><Next z:ref=\"2\" /></Item>" +
            "</ImmutableSortedItems>" +
            "</High2SetHost>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<High2SetHost>(cyclicImmutableSortedSetXml, opts));
    }
    [TestCase(false)]
    [TestCase(true)]
    public void Issue1297_MidConstructionBackReferenceInSet_FailsClosed(bool useContext)
    {
        XmlSerializerOptions opts = CreateStandardRefOptions(useContext);

        // Direct mid-construction self-reference into HashSet before Name is populated
        string directMidConstructXml =
            $"<High2CyclicRecordNode xmlns:z=\"{RefNs}\" z:id=\"1\">" +
            "<Friends><Item z:ref=\"1\" /></Friends>" +
            "<Name>alice</Name>" +
            "</High2CyclicRecordNode>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<High2CyclicRecordNode>(directMidConstructXml, opts));

        // Indirect mid-construction reference: child node points to in-construction parent
        string indirectMidConstructXml =
            $"<High2CyclicRecordNode xmlns:z=\"{RefNs}\" z:id=\"1\">" +
            "<Friends><Item z:id=\"2\"><Name>bob</Name><Next z:ref=\"1\" /></Item></Friends>" +
            "<Name>alice</Name>" +
            "</High2CyclicRecordNode>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<High2CyclicRecordNode>(indirectMidConstructXml, opts));
    }
    [TestCase(false,true)]
    [TestCase(true,true)]
    [TestCase(false,false)]
    [TestCase(true,false)]
    public void Issue1297_CyclicAndMidConstructionRecordInDataContractDictionaryAndSet_FailsClosed(bool useSourceGen, bool preserveAll)
    {
        XmlSerializerOptions opts = useSourceGen
            ? (preserveAll ? High2DcRefContext.Default.Options : High2DcIsRefContext.Default.Options)
            : DataContractXmlTypeInfoResolver.CreateOptions(new XmlDataContractOptions { PreserveObjectReferences = preserveAll });

        // Cyclic record key in DataContract Dictionary<High2DcRecordNode, string>
        string cyclicDictXml =
            $"<High2DcMapHost xmlns=\"urn:high2:dc\" xmlns:z=\"{DcRefNs}\" xmlns:a=\"{DcArraysNs}\">" +
            "<Map>" +
            "<a:KeyValueOfHigh2DcRecordNodestring>" +
            "<a:Key z:Id=\"i1\"><Name>loop</Name><Next z:Ref=\"i1\" /></a:Key>" +
            "<a:Value>v</a:Value>" +
            "</a:KeyValueOfHigh2DcRecordNodestring>" +
            "</Map>" +
            "</High2DcMapHost>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<High2DcMapHost>(cyclicDictXml, opts));

        // Cyclic record in DataContract HashSet<High2DcRecordNode>
        string cyclicSetXml =
            $"<High2DcMapHost xmlns=\"urn:high2:dc\" xmlns:z=\"{DcRefNs}\">" +
            "<Set><High2DcRecordNode z:Id=\"i1\"><Name>loop</Name><Next z:Ref=\"i1\" /></High2DcRecordNode></Set>" +
            "</High2DcMapHost>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<High2DcMapHost>(cyclicSetXml, opts));

        // Mid-construction back-reference as DataContract Dictionary key
        string midConstructDictXml =
            $"<High2DcMidConstructHost xmlns=\"urn:high2:dc\" xmlns:z=\"{DcRefNs}\" xmlns:a=\"{DcArraysNs}\" z:Id=\"i1\">" +
            "<Map>" +
            "<a:KeyValueOfHigh2DcMidConstructHoststring>" +
            "<a:Key z:Ref=\"i1\" />" +
            "<a:Value>self</a:Value>" +
            "</a:KeyValueOfHigh2DcMidConstructHoststring>" +
            "</Map>" +
            "<Name>alice</Name>" +
            "</High2DcMidConstructHost>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<High2DcMidConstructHost>(midConstructDictXml, opts));
    }
    [TestCase(false)]
    [TestCase(true)]
    public void Issue1297_CyclicRecordInDataContractSortedDictionary_FailsClosed(bool useSourceGen)
    {
        XmlSerializerOptions opts = useSourceGen
            ? High2DcRefContext.Default.Options
            : DataContractXmlTypeInfoResolver.CreateOptions(new XmlDataContractOptions { PreserveObjectReferences = true });

        string cyclicSortedDictXml =
            $"<High2DcSortedMapHost xmlns=\"urn:high2:dc\" xmlns:z=\"{DcRefNs}\" xmlns:a=\"{DcArraysNs}\">" +
            "<Map>" +
            "<a:KeyValueOfHigh2DcComparableRecordstring>" +
            "<a:Key z:Id=\"i1\"><Name>k</Name><Next z:Ref=\"i1\" /></a:Key>" +
            "<a:Value>v1</a:Value>" +
            "</a:KeyValueOfHigh2DcComparableRecordstring>" +
            "<a:KeyValueOfHigh2DcComparableRecordstring>" +
            "<a:Key z:Id=\"i2\"><Name>k</Name><Next z:Ref=\"i2\" /></a:Key>" +
            "<a:Value>v2</a:Value>" +
            "</a:KeyValueOfHigh2DcComparableRecordstring>" +
            "</Map>" +
            "</High2DcSortedMapHost>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<High2DcSortedMapHost>(cyclicSortedDictXml, opts));
    }
    [TestCase(false)]
    [TestCase(true)]
    public void Issue1297_ValidAcyclicRecordDag_InSetsAndDataContractDictionary_Succeeds(bool useSourceGen)
    {
        // Standard serializer: shared acyclic diamond DAG in HashSet + SortedSet + ImmutableHashSet
        XmlSerializerOptions stdOpts = CreateStandardRefOptions(useSourceGen);
        string dagSetXml =
            $"<High2SetHost xmlns:z=\"{RefNs}\">" +
            "<HashItems>" +
            "<Item z:id=\"1\"><Name>leaf</Name></Item>" +
            "<Item z:id=\"2\"><Name>left</Name><Next z:ref=\"1\" /></Item>" +
            "<Item z:id=\"3\"><Name>right</Name><Next z:ref=\"1\" /></Item>" +
            "</HashItems>" +
            "<ImmutableHashItems>" +
            "<Item z:ref=\"2\" />" +
            "<Item z:ref=\"3\" />" +
            "</ImmutableHashItems>" +
            "<SortedItems>" +
            "<Item z:id=\"10\"><Name>leaf</Name></Item>" +
            "<Item z:id=\"11\"><Name>branch</Name><Next z:ref=\"10\" /></Item>" +
            "</SortedItems>" +
            "</High2SetHost>";

        High2SetHost? stdResult = XmlSerializer.Deserialize<High2SetHost>(dagSetXml, stdOpts);
        (stdResult?.HashItems).ShouldNotBeNull();
        stdResult.HashItems.Count.ShouldBe(3);
        High2CyclicRecordNode leaf = stdResult.HashItems.Where(n => string.Equals(n.Name, "leaf", StringComparison.Ordinal)).ShouldHaveSingleItem();
        High2CyclicRecordNode left = stdResult.HashItems.Where(n => string.Equals(n.Name, "left", StringComparison.Ordinal)).ShouldHaveSingleItem();
        High2CyclicRecordNode right = stdResult.HashItems.Where(n => string.Equals(n.Name, "right", StringComparison.Ordinal)).ShouldHaveSingleItem();
        left.Next.ShouldBeSameAs(leaf);
        right.Next.ShouldBeSameAs(leaf);
        stdResult.ImmutableHashItems.ShouldNotBeNull();
        stdResult.ImmutableHashItems.Count.ShouldBe(2);
        stdResult.SortedItems.ShouldNotBeNull();
        stdResult.SortedItems.Count.ShouldBe(2);

        // DataContract serializer: shared acyclic diamond DAG in Dictionary<High2DcRecordNode, string> + HashSet
        XmlSerializerOptions dcOpts = useSourceGen
            ? High2DcRefContext.Default.Options
            : DataContractXmlTypeInfoResolver.CreateOptions(new XmlDataContractOptions { PreserveObjectReferences = true });
        string dagDcXml =
            $"<High2DcMapHost xmlns=\"urn:high2:dc\" xmlns:z=\"{DcRefNs}\" xmlns:a=\"{DcArraysNs}\">" +
            "<Map>" +
            "<a:KeyValueOfHigh2DcRecordNodestring>" +
            "<a:Key z:Id=\"i1\"><Name>shared</Name></a:Key>" +
            "<a:Value>root</a:Value>" +
            "</a:KeyValueOfHigh2DcRecordNodestring>" +
            "<a:KeyValueOfHigh2DcRecordNodestring>" +
            "<a:Key z:Id=\"i2\"><Name>childA</Name><Next z:Ref=\"i1\" /></a:Key>" +
            "<a:Value>a</a:Value>" +
            "</a:KeyValueOfHigh2DcRecordNodestring>" +
            "<a:KeyValueOfHigh2DcRecordNodestring>" +
            "<a:Key z:Id=\"i3\"><Name>childB</Name><Next z:Ref=\"i1\" /></a:Key>" +
            "<a:Value>b</a:Value>" +
            "</a:KeyValueOfHigh2DcRecordNodestring>" +
            "</Map>" +
            "<Set>" +
            "<High2DcRecordNode z:Ref=\"i1\" />" +
            "<High2DcRecordNode z:Ref=\"i2\" />" +
            "</Set>" +
            "</High2DcMapHost>";

        High2DcMapHost? dcResult = XmlSerializer.Deserialize<High2DcMapHost>(dagDcXml, dcOpts);
        (dcResult?.Map).ShouldNotBeNull();
        dcResult.Map.Count.ShouldBe(3);
        High2DcRecordNode dcShared = dcResult.Map.Keys.Where(k => string.Equals(k.Name, "shared", StringComparison.Ordinal)).ShouldHaveSingleItem();
        High2DcRecordNode dcA = dcResult.Map.Keys.Where(k => string.Equals(k.Name, "childA", StringComparison.Ordinal)).ShouldHaveSingleItem();
        High2DcRecordNode dcB = dcResult.Map.Keys.Where(k => string.Equals(k.Name, "childB", StringComparison.Ordinal)).ShouldHaveSingleItem();
        dcA.Next.ShouldBeSameAs(dcShared);
        dcB.Next.ShouldBeSameAs(dcShared);
        dcResult.Map[dcShared].ShouldBe("root");
        dcResult.Map[dcA].ShouldBe("a");
        dcResult.Map[dcB].ShouldBe("b");
        dcResult.Set.ShouldNotBeNull();
        dcResult.Set.Count.ShouldBe(2);
        dcResult.Set.ShouldContain(dcShared);
        dcResult.Set.ShouldContain(dcA);
    }
    [TestCase(false)]
    [TestCase(true)]
    public void Issue1297_StandardReferenceEqualityCyclicClass_InHashSet_ContinuesToSucceed(bool useContext)
    {
        XmlSerializerOptions opts = CreateStandardRefOptions(useContext);
        string xml =
            $"<High2PlainSetHost xmlns:z=\"{RefNs}\">" +
            "<Items><Item z:id=\"1\"><Name>plain</Name><Next z:ref=\"1\" /></Item></Items>" +
            "</High2PlainSetHost>";

        High2PlainSetHost? host = XmlSerializer.Deserialize<High2PlainSetHost>(xml, opts);
        (host?.Items).ShouldNotBeNull();
        High2PlainClassNode node = host.Items.ShouldHaveSingleItem();
        node.Name.ShouldBe("plain");
        node.Next.ShouldBeSameAs(node);
    }
    [TestCase(false)]
    [TestCase(true)]
    public void Issue1297_RecordWithDefaultImmutableArray_AcyclicSucceedsAndCyclicFailsClosed(bool useContext)
    {
        XmlSerializerOptions opts = CreateStandardRefOptions(useContext);

        // Omitted ImmutableArray<High2CyclicRecordNode> stays default(ImmutableArray<T>); must not crash graph validator.
        string validDefaultImmXml =
            $"<High2DefaultImmutableArrayHost xmlns:z=\"{RefNs}\">" +
            "<Items><Item z:id=\"1\"><Name>ok</Name></Item></Items>" +
            "</High2DefaultImmutableArrayHost>";
        High2DefaultImmutableArrayHost? host = XmlSerializer.Deserialize<High2DefaultImmutableArrayHost>(validDefaultImmXml, opts);
        (host?.Items).ShouldNotBeNull();
        High2RecordWithImmutableArray rec = host.Items.ShouldHaveSingleItem();
        rec.Name.ShouldBe("ok");
        rec.Nodes.IsDefault.ShouldBeTrue();

        // Populated ImmutableArray containing a cyclic record must still fail closed.
        string cyclicImmXml =
            $"<High2DefaultImmutableArrayHost xmlns:z=\"{RefNs}\">" +
            "<Items><Item z:id=\"1\"><Name>bad</Name>" +
            "<Nodes><Item z:id=\"2\"><Name>loop</Name><Next z:ref=\"2\" /></Item></Nodes>" +
            "</Item></Items>" +
            "</High2DefaultImmutableArrayHost>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<High2DefaultImmutableArrayHost>(cyclicImmXml, opts));
    }
    [TestCase(false)]
    [TestCase(true)]
    public void Issue1297_RecordStructWrapperWithCyclicRecord_InHashSetAndDataContractDictionary_FailsClosed(bool useSourceGen)
    {
        XmlSerializerOptions dcOpts = useSourceGen
            ? High2DcRefContext.Default.Options
            : DataContractXmlTypeInfoResolver.CreateOptions(new XmlDataContractOptions { PreserveObjectReferences = true });

        // Cyclic record inside record struct element in HashSet<High2DcCyclicStructKey>
        string cyclicDcStructSetXml =
            $"<High2DcStructDictHost xmlns=\"urn:high2:dc\" xmlns:z=\"{DcRefNs}\">" +
            "<Keys><High2DcCyclicStructKey><Label>k</Label><Node z:Id=\"i1\"><Name>loop</Name><Next z:Ref=\"i1\" /></Node></High2DcCyclicStructKey></Keys>" +
            "</High2DcStructDictHost>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<High2DcStructDictHost>(cyclicDcStructSetXml, dcOpts));

        // Cyclic record inside DataContract record struct key in Dictionary<High2DcCyclicStructKey, string>
        string cyclicDcStructDictXml =
            $"<High2DcStructDictHost xmlns=\"urn:high2:dc\" xmlns:z=\"{DcRefNs}\" xmlns:a=\"{DcArraysNs}\">" +
            "<Map>" +
            "<a:KeyValueOfHigh2DcCyclicStructKeystring>" +
            "<a:Key><Label>k</Label><Node z:Id=\"i1\"><Name>loop</Name><Next z:Ref=\"i1\" /></Node></a:Key>" +
            "<a:Value>v</a:Value>" +
            "</a:KeyValueOfHigh2DcCyclicStructKeystring>" +
            "</Map>" +
            "</High2DcStructDictHost>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<High2DcStructDictHost>(cyclicDcStructDictXml, dcOpts));

        // Valid acyclic DataContract record struct in both Dictionary and HashSet
        string validDcStructXml =
            $"<High2DcStructDictHost xmlns=\"urn:high2:dc\" xmlns:z=\"{DcRefNs}\" xmlns:a=\"{DcArraysNs}\">" +
            "<Map>" +
            "<a:KeyValueOfHigh2DcCyclicStructKeystring>" +
            "<a:Key><Label>k1</Label><Node z:Id=\"i1\"><Name>shared</Name></Node></a:Key>" +
            "<a:Value>v1</a:Value>" +
            "</a:KeyValueOfHigh2DcCyclicStructKeystring>" +
            "<a:KeyValueOfHigh2DcCyclicStructKeystring>" +
            "<a:Key><Label>k2</Label><Node z:Ref=\"i1\" /></a:Key>" +
            "<a:Value>v2</a:Value>" +
            "</a:KeyValueOfHigh2DcCyclicStructKeystring>" +
            "</Map>" +
            "<Keys>" +
            "<High2DcCyclicStructKey><Label>s1</Label><Node z:Ref=\"i1\" /></High2DcCyclicStructKey>" +
            "<High2DcCyclicStructKey><Label>s2</Label><Node z:Ref=\"i1\" /></High2DcCyclicStructKey>" +
            "</Keys>" +
            "</High2DcStructDictHost>";
        High2DcStructDictHost? validDc = XmlSerializer.Deserialize<High2DcStructDictHost>(validDcStructXml, dcOpts);
        (validDc?.Map).ShouldNotBeNull();
        validDc.Map.Count.ShouldBe(2);
        validDc.Keys.ShouldNotBeNull();
        validDc.Keys.Count.ShouldBe(2);
    }
    [TestCase(false)]
    [TestCase(true)]
    public void Issue1297_CustomXmlReferenceHandler_EnforcesCycleAndMidConstructionChecks(bool useContext)
    {
        var customOpts = new XmlSerializerOptions
        {
            ReferenceHandler = new XmlReferenceHandler<High2CustomRefResolver>(),
            TypeInfoResolver = useContext ? High2StandardRefContext.Default : null,
        };

        string cyclicHashSetXml =
            $"<High2SetHost xmlns:z=\"{RefNs}\">" +
            "<HashItems><Item z:id=\"c1\"><Name>loop</Name><Next z:ref=\"c1\" /></Item></HashItems>" +
            "</High2SetHost>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<High2SetHost>(cyclicHashSetXml, customOpts));

        string midConstructXml =
            $"<High2CyclicRecordNode xmlns:z=\"{RefNs}\" z:id=\"c1\">" +
            "<Friends><Item z:ref=\"c1\" /></Friends><Name>alice</Name>" +
            "</High2CyclicRecordNode>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<High2CyclicRecordNode>(midConstructXml, customOpts));

        string validDagXml =
            $"<High2SetHost xmlns:z=\"{RefNs}\">" +
            "<HashItems>" +
            "<Item z:id=\"c1\"><Name>leaf</Name></Item>" +
            "<Item z:id=\"c2\"><Name>parent</Name><Next z:ref=\"c1\" /></Item>" +
            "</HashItems>" +
            "</High2SetHost>";
        High2SetHost? validDag = XmlSerializer.Deserialize<High2SetHost>(validDagXml, customOpts);
        (validDag?.HashItems).ShouldNotBeNull();
        validDag.HashItems.Count.ShouldBe(2);
    }

    [Test]
    public void Issue1297_CustomIListAndISetCollection_RejectsCyclicRecord()
    {
        var opts = new XmlSerializerOptions { ReferenceHandler = XmlReferenceHandler.Preserve };
        string cyclicCustomSetXml =
            $"<High2CustomListSetHost xmlns:z=\"{RefNs}\">" +
            "<Items><Item z:id=\"1\"><Name>loop</Name><Next z:ref=\"1\" /></Item></Items>" +
            "</High2CustomListSetHost>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<High2CustomListSetHost>(cyclicCustomSetXml, opts));
    }

    // ---- Issue #1303: SkipBounded + compiled nil nullable struct attribute enforcement ----

    [Test]
    public void Issue1303_SourceGenCoreReader_CustomReader_EnforcesMaxDepthOnSkippedSubtrees()
    {
        string deepSubtree = BuildNestedElement("junk", 70);

        // 1. Unmapped element inside object
        using (UnboundedCustomCoreXmlReader r = CreateCustomReader($"<High2CoreReaderModel><Value>7</Value>{deepSubtree}</High2CoreReaderModel>"))
        {
            XmlProcessingException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
                XmlSerializer.Deserialize<High2CoreReaderModel>(r, High2CoreReaderContext.Default));
            ex.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxDepthExceeded);
        }

        // 2. Unmapped element inside wrapped collection
        using (UnboundedCustomCoreXmlReader r = CreateCustomReader($"<High2CoreReaderModel><Items><Item>1</Item>{deepSubtree}</Items></High2CoreReaderModel>"))
        {
            XmlProcessingException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
                XmlSerializer.Deserialize<High2CoreReaderModel>(r, High2CoreReaderContext.Default));
            ex.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxDepthExceeded);
        }

        // 3. Unmapped element inside [XmlText] string model
        using (UnboundedCustomCoreXmlReader r = CreateCustomReader($"<High2CoreReaderTextModel>hi{deepSubtree}</High2CoreReaderTextModel>"))
        {
            XmlProcessingException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
                XmlSerializer.Deserialize<High2CoreReaderTextModel>(r, High2CoreReaderContext.Default));
            ex.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxDepthExceeded);
        }

        // 4. Unmapped element inside [XmlText] byte[] model (both CanReadBinaryContent true and false)
        foreach (bool allowBinary in new[] { true, false })
        {
            using UnboundedCustomCoreXmlReader r = CreateCustomReader($"<High2CoreReaderBase64TextModel>AQID{deepSubtree}</High2CoreReaderBase64TextModel>", allowBinaryContent: allowBinary);
            XmlProcessingException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
                XmlSerializer.Deserialize<High2CoreReaderBase64TextModel>(r, High2CoreReaderContext.Default));
            ex.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxDepthExceeded);
        }
    }

    [Test]
    public void Issue1303_ReflectionCoreReaderAndCoreXmlFastHelper_EnforceCustomMaxDepthOnXmlText()
    {
        string deep8 = BuildNestedElement("x", 8);
        var shallowOpts = new XmlSerializerOptions { MaxDepth = 5 };

        using (UnboundedCustomCoreXmlReader r = CreateCustomReader($"<High2CoreReaderTextModel>abc{deep8}</High2CoreReaderTextModel>"))
        {
            XmlProcessingException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
                XmlSerializer.Deserialize<High2CoreReaderTextModel>(r, shallowOpts));
            ex.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxDepthExceeded);
        }

        foreach (bool allowBinary in new[] { true, false })
        {
            using UnboundedCustomCoreXmlReader r = CreateCustomReader($"<High2CoreReaderBase64TextModel>AQID{deep8}</High2CoreReaderBase64TextModel>", allowBinaryContent: allowBinary);
            XmlProcessingException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
                XmlSerializer.Deserialize<High2CoreReaderBase64TextModel>(r, shallowOpts));
            ex.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxDepthExceeded);
        }

        // Direct CoreXmlFastHelper bounded calls
        using (UnboundedCustomCoreXmlReader r = CreateCustomReader($"<Text>abc{deep8}</Text>"))
        {
            r.MoveToContent().ShouldBe(CoreXmlNodeType.Element);
            XmlProcessingException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
                CoreXmlFastHelper.ReadTextElementString(r, elementDepth: 0, maxDepth: 5));
            ex.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxDepthExceeded);
        }

        using (UnboundedCustomCoreXmlReader r = CreateCustomReader($"<Bin>AQID{deep8}</Bin>"))
        {
            r.MoveToContent().ShouldBe(CoreXmlNodeType.Element);
            XmlProcessingException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
                CoreXmlFastHelper.ReadTextElementBase64(r, elementDepth: 0, maxDepth: 5));
            ex.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxDepthExceeded);
        }
    }

    [Test]
    public void Issue1303_DataContractConverters_CustomReader_EnforceMaxDepthOnSkippedSubtrees()
    {
        string deep8 = BuildNestedElement("skip", 8);
        XmlSerializerOptions dcOpts = DataContractXmlTypeInfoResolver.CreateOptions();
        dcOpts.MaxDepth = 5;

        // 1. DataContractDateTimeOffsetConverter unmapped element skip
        string dtoXml =
            $"<High2DcTimestampHost xmlns=\"urn:high2:dc\">" +
            $"<Timestamp xmlns:s=\"{DcSystemNs}\">" +
            $"<s:DateTime>2025-01-02T03:04:05Z</s:DateTime>" +
            $"<s:OffsetMinutes>0</s:OffsetMinutes>" +
            $"{deep8}" +
            "</Timestamp></High2DcTimestampHost>";
        using (UnboundedCustomCoreXmlReader r = CreateCustomReader(dtoXml))
        {
            XmlProcessingException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
                XmlSerializer.Deserialize<High2DcTimestampHost>(r, dcOpts));
            ex.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxDepthExceeded);
        }

        // 2. DataContractDictionaryConverter unmapped child inside entry
        string dictInnerSkipXml =
            $"<High2DcStringDictHost xmlns=\"urn:high2:dc\" xmlns:a=\"{DcArraysNs}\">" +
            "<Entries>" +
            "<a:KeyValueOfstringstring>" +
            "<a:Key>k</a:Key><a:Value>v</a:Value>" +
            $"{deep8}" +
            "</a:KeyValueOfstringstring>" +
            "</Entries></High2DcStringDictHost>";
        using (UnboundedCustomCoreXmlReader r = CreateCustomReader(dictInnerSkipXml))
        {
            XmlProcessingException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
                XmlSerializer.Deserialize<High2DcStringDictHost>(r, dcOpts));
            ex.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxDepthExceeded);
        }

        // 3. DataContractDictionaryConverter unmapped sibling inside dictionary
        string dictOuterSkipXml =
            $"<High2DcStringDictHost xmlns=\"urn:high2:dc\" xmlns:a=\"{DcArraysNs}\">" +
            $"<Entries>{deep8}</Entries></High2DcStringDictHost>";
        using (UnboundedCustomCoreXmlReader r = CreateCustomReader(dictOuterSkipXml))
        {
            XmlProcessingException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
                XmlSerializer.Deserialize<High2DcStringDictHost>(r, dcOpts));
            ex.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxDepthExceeded);
        }
    }

    [Test]
    public void Issue1303_CompiledNullableStructCollections_NilWithExtraAttribute_ConsistentlyThrowsAcrossAllCalls()
    {
        var disallowOpts = new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };

        // 1. Fresh model: Call #1 (interpreted), Call #2 (compiles), Call #3..#5 (compiled) all throw on bogus attribute on nil item.
        string badArrayPropXml =
            $"<High2NullableCollectionsModelA xmlns:xsi=\"{XsiNs}\">" +
            "<IntArray><Item>1</Item><Item xsi:nil=\"true\" bogus=\"1\" /></IntArray>" +
            "</High2NullableCollectionsModelA>";
        string badListPropXml =
            $"<High2NullableCollectionsModelA xmlns:xsi=\"{XsiNs}\">" +
            "<IntList><Item>1</Item><Item xsi:nil=\"true\" bogus=\"1\" /></IntList>" +
            "</High2NullableCollectionsModelA>";
        byte[] badArrayPropUtf8 = Encoding.UTF8.GetBytes(badArrayPropXml);
        byte[] badListPropUtf8 = Encoding.UTF8.GetBytes(badListPropXml);

        for (int call = 1; call <= 5; call++)
        {
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<High2NullableCollectionsModelA>(badArrayPropUtf8, disallowOpts));
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<High2NullableCollectionsModelA>(badArrayPropXml, disallowOpts));
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<High2NullableCollectionsModelA>(badListPropUtf8, disallowOpts));
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<High2NullableCollectionsModelA>(badListPropXml, disallowOpts));
        }

        // 2. Warmed-up compiled model (explicitly trigger JIT compilation via valid calls first, then assert compiled fast path rejects bogus attribute).
        string validPropXml =
            $"<High2NullableCollectionsModelB xmlns:xsi=\"{XsiNs}\">" +
            "<IntArray><Item>10</Item><Item xsi:nil=\"true\" /></IntArray>" +
            "<IntList><Item>20</Item><Item xsi:nil=\"true\" /></IntList>" +
            "</High2NullableCollectionsModelB>";
        byte[] validPropUtf8 = Encoding.UTF8.GetBytes(validPropXml);
        for (int warm = 1; warm <= 4; warm++)
        {
            High2NullableCollectionsModelB? ok = XmlSerializer.Deserialize<High2NullableCollectionsModelB>(validPropUtf8, disallowOpts);
            ok.ShouldNotBeNull();
            ok.IntArray.ShouldBe([10, null]);
            ok.IntList.ShouldBe([20, null]);
        }

        string badWarmedArrayXml =
            $"<High2NullableCollectionsModelB xmlns:xsi=\"{XsiNs}\">" +
            "<IntArray><Item xsi:nil=\"true\" bogus=\"1\" /></IntArray>" +
            "</High2NullableCollectionsModelB>";
        string badWarmedListXml =
            $"<High2NullableCollectionsModelB xmlns:xsi=\"{XsiNs}\">" +
            "<IntList><Item xsi:nil=\"true\" bogus=\"1\" /></IntList>" +
            "</High2NullableCollectionsModelB>";
        byte[] badWarmedArrayUtf8 = Encoding.UTF8.GetBytes(badWarmedArrayXml);
        byte[] badWarmedListUtf8 = Encoding.UTF8.GetBytes(badWarmedListXml);

        for (int call = 1; call <= 4; call++)
        {
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<High2NullableCollectionsModelB>(badWarmedArrayUtf8, disallowOpts));
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<High2NullableCollectionsModelB>(badWarmedArrayXml, disallowOpts));
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<High2NullableCollectionsModelB>(badWarmedListUtf8, disallowOpts));
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<High2NullableCollectionsModelB>(badWarmedListXml, disallowOpts));
        }

        // 3. Root int?[] and List<int?> across Call #1..#5 (both valid nil and bogus-attributed nil)
        string validRootArrayXml = $"<Array xmlns:xsi=\"{XsiNs}\"><Item>5</Item><Item xsi:nil=\"true\" /></Array>";
        string badRootArrayXml = $"<Array xmlns:xsi=\"{XsiNs}\"><Item>5</Item><Item xsi:nil=\"true\" bogus=\"1\" /></Array>";
        string validRootListXml = $"<List xmlns:xsi=\"{XsiNs}\"><Item>6</Item><Item xsi:nil=\"true\" /></List>";
        string badRootListXml = $"<List xmlns:xsi=\"{XsiNs}\"><Item>6</Item><Item xsi:nil=\"true\" bogus=\"1\" /></List>";

        byte[] validRootArrayUtf8 = Encoding.UTF8.GetBytes(validRootArrayXml);
        byte[] badRootArrayUtf8 = Encoding.UTF8.GetBytes(badRootArrayXml);
        byte[] validRootListUtf8 = Encoding.UTF8.GetBytes(validRootListXml);
        byte[] badRootListUtf8 = Encoding.UTF8.GetBytes(badRootListXml);

        for (int call = 1; call <= 5; call++)
        {
            XmlSerializer.Deserialize<int?[]>(validRootArrayUtf8, disallowOpts).ShouldBe([5, null]);
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<int?[]>(badRootArrayUtf8, disallowOpts));
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<int?[]>(badRootArrayXml, disallowOpts));

            XmlSerializer.Deserialize<List<int?>>(validRootListUtf8, disallowOpts).ShouldBe([6, null]);
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<List<int?>>(badRootListUtf8, disallowOpts));
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<List<int?>>(badRootListXml, disallowOpts));
        }
    }
}
