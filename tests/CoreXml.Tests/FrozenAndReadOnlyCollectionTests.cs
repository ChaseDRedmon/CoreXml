#pragma warning disable MA0002, MA0024 // Tests explicitly verify native BCL default comparer semantics.
using System.Collections;
using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Reflection;
using System.Runtime.Serialization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using Xunit;
using S = CoreXml.XmlSerializer;

namespace CoreXml.Tests;

public sealed class FrozenAndReadOnlyCollectionTests
{
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";
    private const string DcArraysNs = "http://schemas.microsoft.com/2003/10/Serialization/Arrays";
    private const string DcSerializationNs = "http://schemas.microsoft.com/2003/10/Serialization/";
    private const string StxRefNs = XmlReferenceHandler.ReferenceNamespace;

    #region FrozenSet<T>

    [Fact]
    public async Task FrozenSet_RoundTrips_Primitives_Strings_Nullables_Objects_Nested_Empty_Null_And_Transports()
    {
        const string rootWire = "<FrozenSet><Item>3</Item><Item>1</Item><Item>3</Item></FrozenSet>";
        FrozenSet<int> rootFromString = S.Deserialize<FrozenSet<int>>(rootWire)!;
        AssertSetMembers(rootFromString, 1, 3);
        AssertSetMembers(S.Deserialize<FrozenSet<int>>(rootWire.AsSpan())!, 1, 3);
        AssertSetMembers(S.Deserialize<FrozenSet<int>>(Encoding.UTF8.GetBytes(rootWire).AsSpan())!, 1, 3);
        AssertSetMembers(Assert.IsAssignableFrom<FrozenSet<int>>(S.Deserialize(rootWire, typeof(FrozenSet<int>))), 1, 3);

        using (var input = new MemoryStream(Encoding.UTF8.GetBytes(rootWire)))
        {
            AssertSetMembers(S.Deserialize<FrozenSet<int>>(input)!, 1, 3);
            Assert.True(input.CanRead);
        }

        using (var asyncInput = new MemoryStream(Encoding.UTF8.GetBytes(rootWire)))
        {
            FrozenSet<int>? asyncRoot = await S.DeserializeAsync<FrozenSet<int>>(asyncInput);
            AssertSetMembers(asyncRoot!, 1, 3);
        }

        using (var asyncOut = new MemoryStream())
        {
            await S.SerializeAsync(asyncOut, rootFromString);
            AssertSetMembers(S.Deserialize<FrozenSet<int>>(asyncOut.ToArray().AsSpan())!, 1, 3);
        }

        // Immutability contract
        Assert.True(((ICollection<int>)rootFromString).IsReadOnly);
        Assert.Throws<NotSupportedException>(() => ((ICollection<int>)rootFromString).Add(9));
        Assert.Throws<NotSupportedException>(() => ((ICollection<int>)rootFromString).Clear());

        // Root empty and nil
        foreach (string empty in new[] { "<FrozenSet/>", "<FrozenSet></FrozenSet>" })
        {
            FrozenSet<int> emptySet = S.Deserialize<FrozenSet<int>>(empty)!;
            Assert.Same(FrozenSet<int>.Empty, emptySet);
        }
        Assert.Null(S.Deserialize<FrozenSet<int>>($"<FrozenSet xmlns:i='{Xsi}' i:nil='true'/>"));
        Assert.Throws<XmlProcessingException>(() =>
            S.Deserialize<FrozenSet<int>>($"<FrozenSet xmlns:i='{Xsi}'><Item i:nil='true'/></FrozenSet>"));

        // Rich envelope across UTF-16, UTF-8, and Stream
        const string envelopeWire =
            "<FrozenSetEnvelope>" +
            "<Numbers><Item>3</Item><Item>1</Item><Item>3</Item></Numbers>" +
            "<Text><Item>a</Item><Item>A</Item><Item>a&lt;&amp;é</Item><Item/><Item>a</Item><Item xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></Text>" +
            "<Nullable><Item xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/><Item>4</Item><Item>4</Item></Nullable>" +
            "<Leaves><Item><N>7</N><Label>leaf</Label></Item></Leaves>" +
            "<Nested><Item><Item>8</Item><Item>8</Item></Item><Item/></Nested>" +
            "<Tag>alpha</Tag><Tag>beta</Tag><Tag>alpha</Tag>" +
            "<CustomTags><Tag>x</Tag><Tag>y</Tag></CustomTags>" +
            "</FrozenSetEnvelope>";

        FrozenSetEnvelope first = S.Deserialize<FrozenSetEnvelope>(envelopeWire)!;
        VerifyEnvelope(first);
        FrozenSetEnvelope fromBytes = S.Deserialize<FrozenSetEnvelope>(Encoding.UTF8.GetBytes(envelopeWire).AsSpan())!;
        VerifyEnvelope(fromBytes);
        Assert.NotSame(first.Numbers, fromBytes.Numbers);

        byte[] serializedBytes = S.SerializeToUtf8Bytes(first);
        FrozenSetEnvelope roundTripped = S.Deserialize<FrozenSetEnvelope>(serializedBytes.AsSpan())!;
        VerifyEnvelope(roundTripped);

        string serializedString = S.Serialize(first);
        XElement parsed = XElement.Parse(serializedString);
        Assert.Equal(2, parsed.Elements("Tag").Count());
        Assert.Equal(2, parsed.Element("CustomTags")!.Elements("Tag").Count());
        VerifyEnvelope(S.Deserialize<FrozenSetEnvelope>(serializedString)!);

        // Missing element preserves property initializer; empty returns FrozenSet<T>.Empty; nil returns null
        FrozenSetEnvelope missing = S.Deserialize<FrozenSetEnvelope>("<FrozenSetEnvelope/>")!;
        AssertSetMembers(missing.Numbers!, 42);
        foreach (string empty in new[] { "<Numbers/>", "<Numbers></Numbers>" })
            Assert.Same(FrozenSet<int>.Empty, S.Deserialize<FrozenSetEnvelope>($"<FrozenSetEnvelope>{empty}</FrozenSetEnvelope>")!.Numbers);
        Assert.Null(S.Deserialize<FrozenSetEnvelope>($"<FrozenSetEnvelope><Numbers xmlns:i='{Xsi}' i:nil='true'/></FrozenSetEnvelope>")!.Numbers);

        // Source comparers are not wire metadata; default equality is ordinal
        FrozenSet<string> insensitive = new[] { "A" }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);
        FrozenSet<string> copied = S.Deserialize<FrozenSet<string>>(S.Serialize(insensitive))!;
        Assert.Same(EqualityComparer<string>.Default, copied.Comparer);
        Assert.Contains("A", (IReadOnlySet<string>)copied);
        Assert.DoesNotContain("a", (IReadOnlySet<string>)copied);

        static void VerifyEnvelope(FrozenSetEnvelope env)
        {
            AssertSetMembers(env.Numbers!, 1, 3);
            AssertSetMembers(env.Text!, "a", "A", "a<&é", "", null);
            AssertSetMembers(env.Nullable!, null, 4);
            CollectionLeafItem leaf = Assert.Single(env.Leaves!);
            Assert.Equal(7, leaf.N);
            Assert.Equal("leaf", leaf.Label);
            Assert.Equal(2, env.Nested!.Count);
            Assert.Contains(env.Nested, s => s.Count == 1 && s.Contains(8));
            Assert.Contains(env.Nested, s => ReferenceEquals(s, FrozenSet<int>.Empty));
            AssertSetMembers(env.UnwrappedTags!, "alpha", "beta");
            AssertSetMembers(env.CustomTags!, "x", "y");
        }
    }

    [Fact]
    public void FrozenSet_Defers_Hashing_And_Enforces_Security_Bounds_And_Parallel_Reuse()
    {
        var converter = new DeferredHashTokenConverter();
        var options = new XmlSerializerOptions();
        options.Converters.Add(converter);
        int hashes = 0;
        converter.Hash = () =>
        {
            Assert.Equal(3, converter.Reads);
            hashes++;
        };
        const string xml = "<FrozenSet><Item>1:first</Item><Item>1:dup</Item><Item>2:second</Item></FrozenSet>";
        FrozenSet<DeferredHashToken> set = S.Deserialize<FrozenSet<DeferredHashToken>>(xml, options)!;
        Assert.Equal(2, set.Count);
        Assert.True(hashes > 0);

        // Malformed trailing input fails before Complete hashes anything
        var partial = new DeferredHashTokenConverter();
        int partialHashes = 0;
        partial.Hash = () => partialHashes++;
        var partialOptions = new XmlSerializerOptions();
        partialOptions.Converters.Add(partial);
        Assert.Throws<XmlProcessingException>(() =>
            S.Deserialize<FrozenSet<DeferredHashToken>>("<FrozenSet><Item>1:a</Item><Item>2:b</Item>", partialOptions));
        Assert.Equal(2, partial.Reads);
        Assert.Equal(0, partialHashes);

        // Security quotas: MaxCharactersInDocument, MaxDepth, Disallow unmapped, DTD blocked by default
        const string rootWire = "<FrozenSet><Item>3</Item><Item>1</Item></FrozenSet>";
        AssertSetMembers(S.Deserialize<FrozenSet<int>>(rootWire, new XmlSerializerOptions { MaxCharactersInDocument = rootWire.Length })!, 1, 3);
        Assert.Throws<XmlProcessingException>(() =>
            S.Deserialize<FrozenSet<int>>(rootWire, new XmlSerializerOptions { MaxCharactersInDocument = rootWire.Length - 1 }));
        Assert.Throws<XmlProcessingException>(() =>
            S.Deserialize<FrozenSet<FrozenSet<int>>>("<FrozenSet><Item><Item>1</Item></Item></FrozenSet>", new XmlSerializerOptions { MaxDepth = 2 }));
        Assert.Throws<XmlProcessingException>(() =>
            S.Deserialize<FrozenSet<int>>("<FrozenSet><x:Item xmlns:x='urn:wrong'>1</x:Item></FrozenSet>", new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }));
        Assert.Throws<XmlProcessingException>(() =>
            S.Deserialize<FrozenSet<int>>("<!DOCTYPE FrozenSet [<!ENTITY e '3'>]><FrozenSet><Item>&e;</Item></FrozenSet>"));

        // CollectionShape.Inspect contract & parallel deserialization with shared frozen options
        MethodInfo inspect = typeof(S).Assembly.GetType("CoreXml.CollectionShape", throwOnError: true)!
            .GetMethod("Inspect", BindingFlags.NonPublic | BindingFlags.Static)!;
        object shape = inspect.Invoke(null, [typeof(FrozenSet<int>)])!;
        var create = (Func<object>)shape.GetType().GetProperty("Create", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(shape)!;
        var complete = (Func<object, object>)shape.GetType().GetProperty("Complete", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(shape)!;
        object builder = create();
        Assert.IsType<List<int>>(builder);
        Assert.Same(FrozenSet<int>.Empty, complete(builder));

        var shared = new XmlSerializerOptions();
        shared.MakeReadOnly();
        var results = new FrozenSet<int>[12];
        Parallel.For(0, results.Length, i =>
            results[i] = S.Deserialize<FrozenSet<int>>($"<FrozenSet><Item>{i}</Item><Item>{i}</Item></FrozenSet>", shared)!);
        for (int i = 0; i < results.Length; i++)
            AssertSetMembers(results[i], i);
        Assert.Equal(results.Length, results.Distinct(ReferenceEqualityComparer.Instance).Count());
    }

    #endregion

    #region FrozenDictionary<TKey, TValue>

    [Fact]
    public async Task FrozenDictionary_StringKeys_RoundTrips_All_Fast_And_Fallback_Value_Paths()
    {
        const string rootXml = "<FrozenDictionary><Entry key='b'><Value>2</Value></Entry><Entry key='a'><Value>1</Value></Entry></FrozenDictionary>";
        FrozenDictionary<string, int> fromString = S.Deserialize<FrozenDictionary<string, int>>(rootXml)!;
        AssertIntMap(fromString);
        AssertIntMap(S.Deserialize<FrozenDictionary<string, int>>(rootXml.AsSpan())!);
        AssertIntMap(S.Deserialize<FrozenDictionary<string, int>>(Encoding.UTF8.GetBytes(rootXml).AsSpan())!);
        AssertIntMap(Assert.IsAssignableFrom<FrozenDictionary<string, int>>(S.Deserialize(rootXml, typeof(FrozenDictionary<string, int>))));

        using (var input = new MemoryStream(Encoding.UTF8.GetBytes(rootXml)))
        {
            AssertIntMap(S.Deserialize<FrozenDictionary<string, int>>(input)!);
            Assert.True(input.CanRead);
        }

        using (var asyncIn = new MemoryStream(Encoding.UTF8.GetBytes(rootXml)))
        {
            FrozenDictionary<string, int>? asyncMap = await S.DeserializeAsync<FrozenDictionary<string, int>>(asyncIn);
            AssertIntMap(asyncMap!);
        }

        using (var asyncOut = new MemoryStream())
        {
            await S.SerializeAsync(asyncOut, fromString);
            AssertIntMap(S.Deserialize<FrozenDictionary<string, int>>(asyncOut.ToArray().AsSpan())!);
        }

        // Immutability checks
        var nonGeneric = (IDictionary)fromString;
        Assert.True(nonGeneric.IsReadOnly);
        Assert.True(nonGeneric.IsFixedSize);
        Assert.Throws<NotSupportedException>(() => nonGeneric.Add("c", 3));
        Assert.Throws<NotSupportedException>(() => nonGeneric["a"] = 9);
        Assert.Throws<NotSupportedException>(() => nonGeneric.Clear());

        // Empty and nil
        foreach (string empty in new[] { "<FrozenDictionary/>", "<FrozenDictionary></FrozenDictionary>" })
            Assert.Same(FrozenDictionary<string, int>.Empty, S.Deserialize<FrozenDictionary<string, int>>(empty)!);
        Assert.Null(S.Deserialize<FrozenDictionary<string, int>>($"<FrozenDictionary xmlns:i='{Xsi}' i:nil='true'/>"));
        Assert.Throws<XmlProcessingException>(() =>
            S.Deserialize<FrozenDictionary<string, int>>($"<FrozenDictionary xmlns:i='{Xsi}'><Entry key='a'><Value i:nil='true'/></Entry></FrozenDictionary>"));

        // Rich envelope exercising raw string-string, raw string-byte[], raw string-struct, raw string-nullable-struct, objects, and nested dicts
        var source = new FrozenDictionaryEnvelope
        {
            Numbers = new Dictionary<string, int> { ["a"] = 1, ["b"] = 2 }.ToFrozenDictionary(),
            Text = new Dictionary<string, string?>
            {
                ["special<&é"] = "val<&é",
                ["empty"] = "",
                ["nil"] = null
            }.ToFrozenDictionary(),
            Nullable = new Dictionary<string, int?>
            {
                ["before"] = null,
                ["mid"] = 42,
                ["after"] = null
            }.ToFrozenDictionary(),
            Binary = new Dictionary<string, byte[]?>
            {
                ["data"] = [1, 2, 3, 4],
                ["empty"] = [],
                ["nil"] = null
            }.ToFrozenDictionary(),
            Leaves = new Dictionary<string, CollectionLeafItem>
            {
                ["leaf"] = new CollectionLeafItem { N = 7, Label = "ok" }
            }.ToFrozenDictionary(),
            Nested = new Dictionary<string, FrozenDictionary<string, int>>
            {
                ["full"] = new Dictionary<string, int> { ["inner"] = 8 }.ToFrozenDictionary(),
                ["empty"] = FrozenDictionary<string, int>.Empty
            }.ToFrozenDictionary(),
            InterfaceBacked = new Dictionary<string, int> { ["iface"] = 99 }.ToFrozenDictionary()
        };

        // Compact UTF-8 path (exercises TryWriteRawStringKeyedDictionary & ReadRawStringKeyedDictionaryEntries)
        byte[] utf8 = S.SerializeToUtf8Bytes(source);
        FrozenDictionaryEnvelope fromUtf8 = S.Deserialize<FrozenDictionaryEnvelope>(utf8.AsSpan())!;
        VerifyEnvelope(fromUtf8);

        // Indented UTF-16 path (exercises fallback IDictionary writer & typed entry reader)
        var indentedOpts = new XmlSerializerOptions { WriteIndented = true };
        string indentedXml = S.Serialize(source, indentedOpts);
        FrozenDictionaryEnvelope fromIndented = S.Deserialize<FrozenDictionaryEnvelope>(indentedXml, indentedOpts)!;
        VerifyEnvelope(fromIndented);

        // Large dictionary (>16KB raw buffer flush boundary in WriteRawString*Dictionary)
        var bigSource = Enumerable.Range(0, 600).ToDictionary(
            i => $"key_{i:D4}",
            i => $"value_{i:D4}_payload_padding_text").ToFrozenDictionary();
        byte[] bigUtf8 = S.SerializeToUtf8Bytes(bigSource);
        Assert.True(bigUtf8.Length > 16384);
        FrozenDictionary<string, string> bigCopy = S.Deserialize<FrozenDictionary<string, string>>(bigUtf8.AsSpan())!;
        Assert.Equal(600, bigCopy.Count);
        Assert.Equal("value_0599_payload_padding_text", bigCopy["key_0599"]);

        // Empty serialized output is self-closing
        string emptyOut = S.Serialize(FrozenDictionary<string, int>.Empty);
        Assert.Equal("<FrozenDictionary />", emptyOut);
        Assert.Same(FrozenDictionary<string, int>.Empty, S.Deserialize<FrozenDictionary<string, int>>(emptyOut));

        // Ordinal key semantics regardless of current culture
        CultureInfo prevCulture = CultureInfo.CurrentCulture;
        CultureInfo prevUi = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
            FrozenDictionary<string, int> insensitive =
                new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { ["A"] = 1 }
                    .ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
            FrozenDictionary<string, int> copied = S.Deserialize<FrozenDictionary<string, int>>(S.Serialize(insensitive))!;
            Assert.Same(EqualityComparer<string>.Default, copied.Comparer);
            Assert.False(copied.ContainsKey("a"));
            FrozenDictionary<string, int> distinct = S.Deserialize<FrozenDictionary<string, int>>(
                "<FrozenDictionary><Entry key='A'><Value>1</Value></Entry><Entry key='a'><Value>2</Value></Entry><Entry key='é'><Value>3</Value></Entry><Entry key='e\u0301'><Value>4</Value></Entry></FrozenDictionary>")!;
            Assert.Equal(4, distinct.Count);
            Assert.Equal(1, distinct["A"]);
            Assert.Equal(2, distinct["a"]);
            Assert.Equal(3, distinct["é"]);
            Assert.Equal(4, distinct["e\u0301"]);
        }
        finally
        {
            CultureInfo.CurrentCulture = prevCulture;
            CultureInfo.CurrentUICulture = prevUi;
        }

        static void VerifyEnvelope(FrozenDictionaryEnvelope env)
        {
            AssertIntMap(env.Numbers!);
            Assert.Equal(3, env.Text!.Count);
            Assert.Equal("val<&é", env.Text["special<&é"]);
            Assert.Equal("", env.Text["empty"]);
            Assert.Null(env.Text["nil"]);

            Assert.Equal(3, env.Nullable!.Count);
            Assert.Null(env.Nullable["before"]);
            Assert.Equal(42, env.Nullable["mid"]);
            Assert.Null(env.Nullable["after"]);

            Assert.Equal(3, env.Binary!.Count);
            Assert.Equal(new byte[] { 1, 2, 3, 4 }, env.Binary["data"]);
            Assert.Empty(env.Binary["empty"]!);
            Assert.Null(env.Binary["nil"]);

            Assert.NotNull(env.Leaves);
            Assert.Single(env.Leaves);
            Assert.Equal(7, env.Leaves["leaf"].N);
            Assert.Equal("ok", env.Leaves["leaf"].Label);

            Assert.Equal(2, env.Nested!.Count);
            Assert.Equal(8, env.Nested["full"]["inner"]);
            Assert.Same(FrozenDictionary<string, int>.Empty, env.Nested["empty"]);

            Assert.Equal(99, env.InterfaceBacked!["iface"]);
        }
    }

    [Fact]
    public void FrozenDictionary_Supported_NonString_Keys_And_Unsupported_Int_Key_In_Regular_Xml()
    {
        const string hl7Ns = "urn:hl7-org:v3";
        var qnameMap = new Dictionary<XmlQualifiedName, string>
        {
            [new XmlQualifiedName("CodeA", hl7Ns)] = "Alpha",
            [new XmlQualifiedName("Bare", "")] = "Beta"
        }.ToFrozenDictionary();

        var hoistedOpts = new XmlSerializerOptions
        {
            Namespaces = new XmlSerializerNamespaces { { "hl7", hl7Ns } }
        };
        string qnameXml = S.Serialize(qnameMap, hoistedOpts);
        Assert.Contains("key=\"hl7:CodeA\"", qnameXml, StringComparison.Ordinal);
        FrozenDictionary<XmlQualifiedName, string> qnameCopy =
            S.Deserialize<FrozenDictionary<XmlQualifiedName, string>>(qnameXml, hoistedOpts)!;
        Assert.Equal("Alpha", qnameCopy[new XmlQualifiedName("CodeA", hl7Ns)]);
        Assert.Equal("Beta", qnameCopy[new XmlQualifiedName("Bare", "")]);

        // Duplicate QName key must be rejected
        const string dupQName =
            "<FrozenDictionary xmlns:a='urn:hl7-org:v3' xmlns:b='urn:hl7-org:v3'>" +
            "<Entry key='a:CodeA'><Value>1</Value></Entry>" +
            "<Entry key='b:CodeA'><Value>2</Value></Entry>" +
            "</FrozenDictionary>";
        Assert.Contains("Duplicate dictionary key",
            Assert.Throws<XmlProcessingException>(() => S.Deserialize<FrozenDictionary<XmlQualifiedName, string>>(dupQName)).Message);

        // XmlExpandedName key
        var expandedMap = new Dictionary<XmlExpandedName, string>
        {
            [new XmlExpandedName("CodeX", hl7Ns)] = "Gamma",
            [new XmlExpandedName("LocalOnly", "")] = "Delta"
        }.ToFrozenDictionary();
        string expandedXml = S.Serialize(expandedMap, hoistedOpts);
        FrozenDictionary<XmlExpandedName, string> expandedCopy =
            S.Deserialize<FrozenDictionary<XmlExpandedName, string>>(expandedXml, hoistedOpts)!;
        Assert.Equal("Gamma", expandedCopy[new XmlExpandedName("CodeX", hl7Ns)]);
        Assert.Equal("Delta", expandedCopy[new XmlExpandedName("LocalOnly", "")]);

        // Regular XML mode rejects unsupported int keys (consistent with Dictionary<int, string> / ImmutableDictionary<int, int>)
        FrozenDictionary<int, string> intMap = new Dictionary<int, string> { [1] = "one" }.ToFrozenDictionary();
        Assert.Equal("XML dictionary keys must be strings.",
            Assert.Throws<NotSupportedException>(() => S.Serialize(intMap)).Message);
        Assert.Equal("XML dictionary keys must be strings.",
            Assert.Throws<NotSupportedException>(() => S.Deserialize<FrozenDictionary<int, string>>("<FrozenDictionary/>")).Message);
    }

    [Fact]
    public async Task FrozenDictionary_Enforces_DuplicateKey_Rejection_DictionaryKeyPolicy_And_Security_Bounds()
    {
        // Duplicate key rejection across UTF-8 raw fast path, UTF-16 typed path, Stream, AsyncStream, and complex values
        string[] dupPayloads =
        [
            "<FrozenDictionary><Entry key='a'><Value>1</Value></Entry><Entry key='a'><Value>1</Value></Entry></FrozenDictionary>",
            "<FrozenDictionary><Entry key='a'><Value>1</Value></Entry><Entry key='a'><Value>2</Value></Entry></FrozenDictionary>",
            "<FrozenDictionary><Entry key='a'><Value>1</Value></Entry><Entry key='b'><Value>2</Value></Entry><Entry key='a'><Value>3</Value></Entry></FrozenDictionary>"
        ];

        foreach (string dup in dupPayloads)
        {
            Assert.Contains("Duplicate dictionary key",
                Assert.Throws<XmlProcessingException>(() => S.Deserialize<FrozenDictionary<string, int>>(dup)).Message);
            Assert.Contains("Duplicate dictionary key",
                Assert.Throws<XmlProcessingException>(() => S.Deserialize<FrozenDictionary<string, int>>(Encoding.UTF8.GetBytes(dup).AsSpan())).Message);
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(dup));
            Assert.Contains("Duplicate dictionary key",
                Assert.Throws<XmlProcessingException>(() => S.Deserialize<FrozenDictionary<string, int>>(stream)).Message);
            using var asyncStream = new MemoryStream(Encoding.UTF8.GetBytes(dup));
            XmlProcessingException asyncEx = await Assert.ThrowsAsync<XmlProcessingException>(async () =>
                await S.DeserializeAsync<FrozenDictionary<string, int>>(asyncStream));
            Assert.Contains("Duplicate dictionary key", asyncEx.Message);
        }

        // Duplicate key on string?, nullable int?, byte[]?, and complex object values
        const string dupStr = "<FrozenDictionary><Entry key='k'><Value>x</Value></Entry><Entry key='k'><Value xsi:nil='true' xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance'/></Entry></FrozenDictionary>";
        Assert.Contains("Duplicate dictionary key",
            Assert.Throws<XmlProcessingException>(() => S.Deserialize<FrozenDictionary<string, string?>>(Encoding.UTF8.GetBytes(dupStr).AsSpan())).Message);

        const string dupNullable = "<FrozenDictionary><Entry key='k'><Value>5</Value></Entry><Entry key='k'><Value xsi:nil='true' xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance'/></Entry></FrozenDictionary>";
        Assert.Contains("Duplicate dictionary key",
            Assert.Throws<XmlProcessingException>(() => S.Deserialize<FrozenDictionary<string, int?>>(Encoding.UTF8.GetBytes(dupNullable).AsSpan())).Message);

        const string dupBytes = "<FrozenDictionary><Entry key='k'><Value>AQID</Value></Entry><Entry key='k'><Value>BAUG</Value></Entry></FrozenDictionary>";
        Assert.Contains("Duplicate dictionary key",
            Assert.Throws<XmlProcessingException>(() => S.Deserialize<FrozenDictionary<string, byte[]?>>(Encoding.UTF8.GetBytes(dupBytes).AsSpan())).Message);

        const string dupLeaf = "<FrozenDictionary><Entry key='k'><Value><N>1</N></Value></Entry><Entry key='k'><Value><N>2</N></Value></Entry></FrozenDictionary>";
        Assert.Contains("Duplicate dictionary key",
            Assert.Throws<XmlProcessingException>(() => S.Deserialize<FrozenDictionary<string, CollectionLeafItem>>(Encoding.UTF8.GetBytes(dupLeaf).AsSpan())).Message);

        // DictionaryKeyPolicy transforms keys on write and rejects post-policy collisions
        var camelOpts = new XmlSerializerOptions { DictionaryKeyPolicy = XmlNamingPolicy.CamelCase };
        FrozenDictionary<string, int> pascal = new Dictionary<string, int> { ["FirstKey"] = 1, ["SecondKey"] = 2 }.ToFrozenDictionary();
        string camelXml = S.Serialize(pascal, camelOpts);
        Assert.Contains("key=\"firstKey\"", camelXml, StringComparison.Ordinal);
        Assert.Contains("key=\"secondKey\"", camelXml, StringComparison.Ordinal);
        FrozenDictionary<string, int> camelCopy = S.Deserialize<FrozenDictionary<string, int>>(camelXml, camelOpts)!;
        Assert.Equal(1, camelCopy["firstKey"]);
        Assert.Equal(2, camelCopy["secondKey"]);

        FrozenDictionary<string, int> colliding = new Dictionary<string, int> { ["Key"] = 1, ["key"] = 2 }.ToFrozenDictionary();
        Assert.Throws<XmlProcessingException>(() => S.Serialize(colliding, camelOpts));

        // MaxDepth, MaxCharactersInDocument, UnmappedMemberHandling.Disallow, DTD rejection
        const string nestedXml = "<FrozenDictionary><Entry key='a'><Value><Entry key='b'><Value>1</Value></Entry></Value></Entry></FrozenDictionary>";
        Assert.Throws<XmlProcessingException>(() =>
            S.Deserialize<FrozenDictionary<string, FrozenDictionary<string, int>>>(nestedXml, new XmlSerializerOptions { MaxDepth = 3 }));
        FrozenDictionary<string, FrozenDictionary<string, int>> nestedOk =
            S.Deserialize<FrozenDictionary<string, FrozenDictionary<string, int>>>(nestedXml, new XmlSerializerOptions { MaxDepth = 5 })!;
        Assert.Equal(1, nestedOk["a"]["b"]);

        const string wire = "<FrozenDictionary><Entry key='a'><Value>1</Value></Entry></FrozenDictionary>";
        Assert.Equal(1, S.Deserialize<FrozenDictionary<string, int>>(wire, new XmlSerializerOptions { MaxCharactersInDocument = wire.Length })!["a"]);
        Assert.Throws<XmlProcessingException>(() =>
            S.Deserialize<FrozenDictionary<string, int>>(wire, new XmlSerializerOptions { MaxCharactersInDocument = wire.Length - 1 }));
        Assert.Throws<XmlProcessingException>(() =>
            S.Deserialize<FrozenDictionary<string, int>>("<FrozenDictionary><x:Entry xmlns:x='urn:wrong' key='a'><Value>1</Value></x:Entry></FrozenDictionary>",
                new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }));
        Assert.Throws<XmlProcessingException>(() =>
            S.Deserialize<FrozenDictionary<string, int>>("<!DOCTYPE FrozenDictionary [<!ENTITY e '1'>]><FrozenDictionary><Entry key='a'><Value>&e;</Value></Entry></FrozenDictionary>"));

        // Parallel deserialization with shared frozen options
        var shared = new XmlSerializerOptions();
        shared.MakeReadOnly();
        var parallelResults = new FrozenDictionary<string, int>[12];
        Parallel.For(0, parallelResults.Length, i =>
            parallelResults[i] = S.Deserialize<FrozenDictionary<string, int>>(
                $"<FrozenDictionary><Entry key='k'><Value>{i}</Value></Entry></FrozenDictionary>", shared)!);
        for (int i = 0; i < parallelResults.Length; i++)
            Assert.Equal(i, parallelResults[i]["k"]);
        Assert.Equal(parallelResults.Length, parallelResults.Distinct(ReferenceEqualityComparer.Instance).Count());
    }

    #endregion

    #region ReadOnlyCollection<T>

    [Fact]
    public async Task ReadOnlyCollection_RoundTrips_All_Shapes_Order_Duplicates_Empty_Null_And_Transports()
    {
        const string rootXml = "<ReadOnlyCollection><Item>3</Item><Item>1</Item><Item>3</Item></ReadOnlyCollection>";
        ReadOnlyCollection<int> fromString = S.Deserialize<ReadOnlyCollection<int>>(rootXml)!;
        Assert.Equal([3, 1, 3], fromString);
        Assert.Equal([3, 1, 3], S.Deserialize<ReadOnlyCollection<int>>(rootXml.AsSpan())!);
        Assert.Equal([3, 1, 3], S.Deserialize<ReadOnlyCollection<int>>(Encoding.UTF8.GetBytes(rootXml).AsSpan())!);
        Assert.Equal([3, 1, 3], Assert.IsType<ReadOnlyCollection<int>>(S.Deserialize(rootXml, typeof(ReadOnlyCollection<int>))));

        using (var input = new MemoryStream(Encoding.UTF8.GetBytes(rootXml)))
        {
            Assert.Equal([3, 1, 3], S.Deserialize<ReadOnlyCollection<int>>(input)!);
            Assert.True(input.CanRead);
        }

        using (var asyncIn = new MemoryStream(Encoding.UTF8.GetBytes(rootXml)))
        {
            ReadOnlyCollection<int>? asyncRoc = await S.DeserializeAsync<ReadOnlyCollection<int>>(asyncIn);
            Assert.Equal([3, 1, 3], asyncRoc!);
        }

        using (var asyncOut = new MemoryStream())
        {
            await S.SerializeAsync(asyncOut, fromString);
            Assert.Equal([3, 1, 3], S.Deserialize<ReadOnlyCollection<int>>(asyncOut.ToArray().AsSpan())!);
        }

        // Immutability & fresh backing instance per non-empty deserialization
        Assert.True(((IList<int>)fromString).IsReadOnly);
        Assert.Throws<NotSupportedException>(() => ((IList<int>)fromString).Add(9));
        Assert.Throws<NotSupportedException>(() => ((IList)fromString).Add(9));
        ReadOnlyCollection<int> second = S.Deserialize<ReadOnlyCollection<int>>(rootXml)!;
        Assert.NotSame(fromString, second);

        // Empty returns ReadOnlyCollection<T>.Empty; nil returns null
        foreach (string empty in new[] { "<ReadOnlyCollection/>", "<ReadOnlyCollection></ReadOnlyCollection>" })
            Assert.Same(ReadOnlyCollection<int>.Empty, S.Deserialize<ReadOnlyCollection<int>>(empty)!);
        Assert.Null(S.Deserialize<ReadOnlyCollection<int>>($"<ReadOnlyCollection xmlns:i='{Xsi}' i:nil='true'/>"));
        Assert.Throws<XmlProcessingException>(() =>
            S.Deserialize<ReadOnlyCollection<int>>($"<ReadOnlyCollection xmlns:i='{Xsi}'><Item i:nil='true'/></ReadOnlyCollection>"));

        // Rich envelope: primitives, strings (null, empty, special), nullables, nested objects, nested ROC, unwrapped, custom array
        var source = new ReadOnlyCollectionEnvelope
        {
            Numbers = new ReadOnlyCollection<int>([10, 20, 10]),
            Names = new ReadOnlyCollection<string?>([null, "", "a<&é", "dup", "dup"]),
            Nullable = new ReadOnlyCollection<int?>([null, 5, null]),
            Leaves = new ReadOnlyCollection<CollectionLeafItem>([new() { N = 1, Label = "one" }, new() { N = 2, Label = "two" }]),
            Nested = new ReadOnlyCollection<ReadOnlyCollection<int>>([new([1, 2]), ReadOnlyCollection<int>.Empty]),
            UnwrappedEntries = new ReadOnlyCollection<string>(["u1", "u2", "u1"]),
            CustomItems = new ReadOnlyCollection<string>(["c1", "c2"])
        };

        byte[] utf8 = S.SerializeToUtf8Bytes(source);
        ReadOnlyCollectionEnvelope fromUtf8 = S.Deserialize<ReadOnlyCollectionEnvelope>(utf8.AsSpan())!;
        VerifyEnvelope(fromUtf8);

        string xml = S.Serialize(source);
        XElement parsed = XElement.Parse(xml);
        Assert.Equal(3, parsed.Elements("Entry").Count());
        Assert.Equal(2, parsed.Element("CustomItems")!.Elements("CustomEntry").Count());
        VerifyEnvelope(S.Deserialize<ReadOnlyCollectionEnvelope>(xml)!);

        // Missing element preserves initializer; empty yields ReadOnlyCollection<T>.Empty; nil yields null
        Assert.Equal([42], S.Deserialize<ReadOnlyCollectionEnvelope>("<ReadOnlyCollectionEnvelope/>")!.Numbers!);
        foreach (string empty in new[] { "<Numbers/>", "<Numbers></Numbers>" })
            Assert.Same(ReadOnlyCollection<int>.Empty, S.Deserialize<ReadOnlyCollectionEnvelope>($"<ReadOnlyCollectionEnvelope>{empty}</ReadOnlyCollectionEnvelope>")!.Numbers);
        Assert.Null(S.Deserialize<ReadOnlyCollectionEnvelope>($"<ReadOnlyCollectionEnvelope><Numbers xmlns:i='{Xsi}' i:nil='true'/></ReadOnlyCollectionEnvelope>")!.Numbers);

        // Security quotas
        Assert.Throws<XmlProcessingException>(() =>
            S.Deserialize<ReadOnlyCollection<ReadOnlyCollection<int>>>("<ReadOnlyCollection><Item><Item>1</Item></Item></ReadOnlyCollection>",
                new XmlSerializerOptions { MaxDepth = 2 }));
        Assert.Throws<XmlProcessingException>(() =>
            S.Deserialize<ReadOnlyCollection<int>>(rootXml, new XmlSerializerOptions { MaxCharactersInDocument = rootXml.Length - 1 }));
        Assert.Throws<XmlProcessingException>(() =>
            S.Deserialize<ReadOnlyCollection<int>>("<!DOCTYPE ReadOnlyCollection [<!ENTITY e '1'>]><ReadOnlyCollection><Item>&e;</Item></ReadOnlyCollection>"));

        static void VerifyEnvelope(ReadOnlyCollectionEnvelope env)
        {
            Assert.Equal([10, 20, 10], env.Numbers!);
            Assert.Equal([null, "", "a<&é", "dup", "dup"], env.Names!);
            Assert.Equal([null, 5, null], env.Nullable!);
            Assert.Equal(2, env.Leaves!.Count);
            Assert.Equal(1, env.Leaves[0].N);
            Assert.Equal("two", env.Leaves[1].Label);
            Assert.Equal(2, env.Nested!.Count);
            Assert.Equal([1, 2], env.Nested[0]);
            Assert.Same(ReadOnlyCollection<int>.Empty, env.Nested[1]);
            Assert.Equal(["u1", "u2", "u1"], env.UnwrappedEntries!);
            Assert.Equal(["c1", "c2"], env.CustomItems!);
        }
    }

    #endregion

    #region DataContract Wire Parity & Naming

    [Fact]
    public void DataContract_FrozenDictionary_Wire_Parity_NonString_Keys_Empty_Null_Duplicates_And_References()
    {
        XmlSerializerOptions dcOptions = DataContractXmlTypeInfoResolver.CreateOptions();

        // Root FrozenDictionary<string, int> matches Dictionary<string, int> wire format
        FrozenDictionary<string, int> rootStrInt = new Dictionary<string, int> { ["cpu"] = 90, ["mem"] = 64 }.ToFrozenDictionary();
        string dcRootXml = S.Serialize(rootStrInt, dcOptions);
        XElement dcRootElem = XElement.Parse(dcRootXml);
        Assert.Equal(XName.Get("ArrayOfKeyValueOfstringint", DcArraysNs), dcRootElem.Name);
        XElement[] entries = dcRootElem.Elements(XName.Get("KeyValueOfstringint", DcArraysNs)).ToArray();
        Assert.Equal(2, entries.Length);
        FrozenDictionary<string, int> dcRootCopy = S.Deserialize<FrozenDictionary<string, int>>(dcRootXml, dcOptions)!;
        Assert.Equal(90, dcRootCopy["cpu"]);
        Assert.Equal(64, dcRootCopy["mem"]);

        // Non-string scalar key: FrozenDictionary<int, string> (wire format, direct root round-trip, and BCL DataContractSerializer interop)
        FrozenDictionary<int, string> rootIntStr = new Dictionary<int, string> { [1] = "one", [2] = "two" }.ToFrozenDictionary();
        string intKeyRootXml = S.Serialize(rootIntStr, dcOptions);
        XElement intKeyElem = XElement.Parse(intKeyRootXml);
        Assert.Equal(XName.Get("ArrayOfKeyValueOfintstring", DcArraysNs), intKeyElem.Name);
        Assert.Equal(2, intKeyElem.Elements(XName.Get("KeyValueOfintstring", DcArraysNs)).Count());

        // Direct root Deserialize<FrozenDictionary<int, string>> across string, char span, UTF-8 span, and Stream (#1356 follow-up)
        FrozenDictionary<int, string> rootIntStrCopy = S.Deserialize<FrozenDictionary<int, string>>(intKeyRootXml, dcOptions)!;
        Assert.Equal(2, rootIntStrCopy.Count);
        Assert.Equal("one", rootIntStrCopy[1]);
        Assert.Equal("two", rootIntStrCopy[2]);
        FrozenDictionary<int, string> rootIntStrFromSpan = S.Deserialize<FrozenDictionary<int, string>>(intKeyRootXml.AsSpan(), dcOptions)!;
        Assert.Equal("one", rootIntStrFromSpan[1]);
        Assert.Equal("two", rootIntStrFromSpan[2]);
        byte[] intKeyRootUtf8 = Encoding.UTF8.GetBytes(intKeyRootXml);
        FrozenDictionary<int, string> rootIntStrFromBytes = S.Deserialize<FrozenDictionary<int, string>>(intKeyRootUtf8.AsSpan(), dcOptions)!;
        Assert.Equal("one", rootIntStrFromBytes[1]);
        Assert.Equal("two", rootIntStrFromBytes[2]);
        using (var intRootStream = new MemoryStream(intKeyRootUtf8))
        {
            FrozenDictionary<int, string> rootIntStrFromStream = S.Deserialize<FrozenDictionary<int, string>>(intRootStream, dcOptions)!;
            Assert.Equal("one", rootIntStrFromStream[1]);
            Assert.Equal("two", rootIntStrFromStream[2]);
        }

        // Direct root empty, nil, and duplicate-key rejection for FrozenDictionary<int, string>
        Assert.Same(FrozenDictionary<int, string>.Empty,
            S.Deserialize<FrozenDictionary<int, string>>($"<ArrayOfKeyValueOfintstring xmlns='{DcArraysNs}'/>", dcOptions)!);
        Assert.Null(
            S.Deserialize<FrozenDictionary<int, string>>($"<ArrayOfKeyValueOfintstring xmlns='{DcArraysNs}' xmlns:i='{Xsi}' i:nil='true'/>", dcOptions));
        string dupRootDcInt =
            $"<ArrayOfKeyValueOfintstring xmlns='{DcArraysNs}'>" +
            "<KeyValueOfintstring><Key>5</Key><Value>a</Value></KeyValueOfintstring>" +
            "<KeyValueOfintstring><Key>5</Key><Value>b</Value></KeyValueOfintstring>" +
            "</ArrayOfKeyValueOfintstring>";
        Assert.Contains("Duplicate dictionary key",
            Assert.Throws<XmlProcessingException>(() => S.Deserialize<FrozenDictionary<int, string>>(dupRootDcInt, dcOptions)).Message);

        var intMapHost = new DcIntMapHost { Entries = rootIntStr };
        string intMapHostXml = S.Serialize(intMapHost, dcOptions);
        DcIntMapHost intMapHostCopy = S.Deserialize<DcIntMapHost>(intMapHostXml, dcOptions)!;
        Assert.NotNull(intMapHostCopy.Entries);
        Assert.Equal("one", intMapHostCopy.Entries[1]);
        Assert.Equal("two", intMapHostCopy.Entries[2]);

        // Cross-check wire compatibility: BCL DataContractSerializer XML for Dictionary<int, string> member deserializes into FrozenDictionary<int, string>
        var bclDcs = new DataContractSerializer(typeof(DcBclIntMapHost));
        string bclXml;
        using (var ms = new MemoryStream())
        {
            bclDcs.WriteObject(ms, new DcBclIntMapHost { Entries = new Dictionary<int, string> { [7] = "seven", [8] = "eight" } });
            bclXml = Encoding.UTF8.GetString(ms.ToArray());
        }
        DcIntMapHost fromBcl = S.Deserialize<DcIntMapHost>(bclXml, dcOptions)!;
        Assert.NotNull(fromBcl.Entries);
        Assert.Equal("seven", fromBcl.Entries[7]);
        Assert.Equal("eight", fromBcl.Entries[8]);

        // Empty and nil in DataContract mode
        foreach (string empty in new[]
        {
            $"<ArrayOfKeyValueOfstringint xmlns='{DcArraysNs}'/>",
            $"<ArrayOfKeyValueOfstringint xmlns='{DcArraysNs}'></ArrayOfKeyValueOfstringint>"
        })
        {
            Assert.Same(FrozenDictionary<string, int>.Empty, S.Deserialize<FrozenDictionary<string, int>>(empty, dcOptions)!);
        }
        Assert.Null(S.Deserialize<FrozenDictionary<string, int>>($"<ArrayOfKeyValueOfstringint xmlns='{DcArraysNs}' xmlns:i='{Xsi}' i:nil='true'/>", dcOptions));
        Assert.Same(FrozenDictionary<int, string>.Empty,
            S.Deserialize<DcIntMapHost>($"<DcIntMapHost xmlns='urn:dc:col'><Entries xmlns:a='{DcArraysNs}'/></DcIntMapHost>", dcOptions)!.Entries);
        Assert.Null(
            S.Deserialize<DcIntMapHost>($"<DcIntMapHost xmlns='urn:dc:col'><Entries xmlns:i='{Xsi}' i:nil='true'/></DcIntMapHost>", dcOptions)!.Entries);

        // Nullable string value with xsi:nil="true"
        FrozenDictionary<string, string?> nilValMap = new Dictionary<string, string?> { ["present"] = "ok", ["absent"] = null }.ToFrozenDictionary();
        string nilValXml = S.Serialize(nilValMap, dcOptions);
        FrozenDictionary<string, string?> nilValCopy = S.Deserialize<FrozenDictionary<string, string?>>(nilValXml, dcOptions)!;
        Assert.Equal("ok", nilValCopy["present"]);
        Assert.Null(nilValCopy["absent"]);

        // Duplicate key rejection in DataContract mode (both string and int keys)
        string dupDcStr =
            $"<ArrayOfKeyValueOfstringint xmlns='{DcArraysNs}'>" +
            "<KeyValueOfstringint><Key>dup</Key><Value>1</Value></KeyValueOfstringint>" +
            "<KeyValueOfstringint><Key>dup</Key><Value>2</Value></KeyValueOfstringint>" +
            "</ArrayOfKeyValueOfstringint>";
        Assert.Contains("Duplicate dictionary key",
            Assert.Throws<XmlProcessingException>(() => S.Deserialize<FrozenDictionary<string, int>>(dupDcStr, dcOptions)).Message);

        string dupDcInt =
            $"<DcIntMapHost xmlns='urn:dc:col'><Entries xmlns:a='{DcArraysNs}'>" +
            "<a:KeyValueOfintstring><a:Key>5</a:Key><a:Value>a</a:Value></a:KeyValueOfintstring>" +
            "<a:KeyValueOfintstring><a:Key>5</a:Key><a:Value>b</a:Value></a:KeyValueOfintstring>" +
            "</Entries></DcIntMapHost>";
        Assert.Contains("Duplicate dictionary key",
            Assert.Throws<XmlProcessingException>(() => S.Deserialize<DcIntMapHost>(dupDcInt, dcOptions)).Message);

        // Reference preservation for shared FrozenDictionary<string, int>, FrozenDictionary<int, string>, FrozenSet<int>, and ReadOnlyCollection<int>
        XmlSerializerOptions preserveOpts = DataContractXmlTypeInfoResolver.CreateOptions(
            new XmlDataContractOptions { PreserveObjectReferences = true });
        FrozenDictionary<string, int> sharedMap = new Dictionary<string, int> { ["k"] = 7 }.ToFrozenDictionary();
        FrozenDictionary<int, string> sharedIntMap = new Dictionary<int, string> { [3] = "three" }.ToFrozenDictionary();
        FrozenSet<int> sharedSet = new[] { 10, 20 }.ToFrozenSet();
        ReadOnlyCollection<int> sharedRoc = new([5, 6]);
        var refHost = new DcSharedFrozenDictHost
        {
            First = sharedMap,
            Second = sharedMap,
            FirstInt = sharedIntMap,
            SecondInt = sharedIntMap,
            FirstSet = sharedSet,
            SecondSet = sharedSet,
            FirstRoc = sharedRoc,
            SecondRoc = sharedRoc
        };
        string refXml = S.Serialize(refHost, preserveOpts);
        Assert.Contains(DcSerializationNs, refXml, StringComparison.Ordinal);
        DcSharedFrozenDictHost refCopy = S.Deserialize<DcSharedFrozenDictHost>(refXml, preserveOpts)!;
        Assert.NotNull(refCopy.First);
        Assert.Same(refCopy.First, refCopy.Second);
        Assert.Equal(7, refCopy.First["k"]);
        Assert.NotNull(refCopy.FirstInt);
        Assert.Same(refCopy.FirstInt, refCopy.SecondInt);
        Assert.Equal("three", refCopy.FirstInt[3]);
        Assert.NotNull(refCopy.FirstSet);
        Assert.Same(refCopy.FirstSet, refCopy.SecondSet);
        AssertSetMembers(refCopy.FirstSet, 10, 20);
        Assert.NotNull(refCopy.FirstRoc);
        Assert.Same(refCopy.FirstRoc, refCopy.SecondRoc);
        Assert.Equal([5, 6], refCopy.FirstRoc);

        // Regular XML mode XmlReferenceHandler.Preserve for FrozenSet<int>, FrozenDictionary<string, int>, ReadOnlyCollection<int>
        var xmlPreserveOpts = new XmlSerializerOptions { ReferenceHandler = XmlReferenceHandler.Preserve };
        var xmlRefHost = new XmlSharedFrozenHost
        {
            SetA = sharedSet,
            SetB = sharedSet,
            DictA = sharedMap,
            DictB = sharedMap,
            RocA = sharedRoc,
            RocB = sharedRoc
        };
        string xmlRefWire = S.Serialize(xmlRefHost, xmlPreserveOpts);
        XmlSharedFrozenHost xmlRefCopy = S.Deserialize<XmlSharedFrozenHost>(xmlRefWire, xmlPreserveOpts)!;
        Assert.Same(xmlRefCopy.SetA, xmlRefCopy.SetB);
        Assert.Same(xmlRefCopy.DictA, xmlRefCopy.DictB);
        Assert.Same(xmlRefCopy.RocA, xmlRefCopy.RocB);
        AssertSetMembers(xmlRefCopy.SetA!, 10, 20);
        Assert.Equal(7, xmlRefCopy.DictA!["k"]);
        Assert.Equal([5, 6], xmlRefCopy.RocA!);
    }

    [Fact]
    public void DataContract_Naming_And_RoundTrip_Cover_Frozen_ReadOnly_Set_ObjectModel_And_ImmutableArray()
    {
        XmlSerializerOptions dcOptions = DataContractXmlTypeInfoResolver.CreateOptions();

        // Root wire naming parity with DataContractSerializer
        AssertRootCollectionWireName<FrozenSet<int>>(new[] { 1, 2 }.ToFrozenSet(), "ArrayOfint", DcArraysNs, "int", DcArraysNs, dcOptions);
        AssertRootCollectionWireName<ReadOnlyCollection<int>>(new ReadOnlyCollection<int>([1, 2]), "ArrayOfint", DcArraysNs, "int", DcArraysNs, dcOptions);
        AssertRootCollectionWireName<ISet<int>>(new HashSet<int> { 1, 2 }, "ArrayOfint", DcArraysNs, "int", DcArraysNs, dcOptions);
        AssertRootCollectionWireName<IReadOnlySet<int>>(new HashSet<int> { 1, 2 }, "ArrayOfint", DcArraysNs, "int", DcArraysNs, dcOptions);
        AssertRootCollectionWireName<Collection<int>>([1, 2], "ArrayOfint", DcArraysNs, "int", DcArraysNs, dcOptions);
        AssertRootCollectionWireName<ImmutableArray<int>>([1, 2], "ArrayOfint", DcArraysNs, "int", DcArraysNs, dcOptions);

        // Complex [DataContract] element type naming
        var item = new DcCollectionItem { Code = "A1" };
        AssertRootCollectionWireName<FrozenSet<DcCollectionItem>>(new[] { item }.ToFrozenSet(), "ArrayOfDcItem", "urn:dc:col", "DcItem", "urn:dc:col", dcOptions);
        AssertRootCollectionWireName<ReadOnlyCollection<DcCollectionItem>>(new ReadOnlyCollection<DcCollectionItem>([item]), "ArrayOfDcItem", "urn:dc:col", "DcItem", "urn:dc:col", dcOptions);

        // Full [DataContract] container with all 7 collection/dictionary types
        var container = new DcAllCollectionsContract
        {
            FrozenInts = new[] { 1, 2 }.ToFrozenSet(),
            FrozenItems = new[] { new DcCollectionItem { Code = "F1" } }.ToFrozenSet(),
            FrozenStrMap = new Dictionary<string, int> { ["k"] = 5 }.ToFrozenDictionary(),
            FrozenIntMap = new Dictionary<int, string> { [9] = "nine" }.ToFrozenDictionary(),
            ReadOnlyInts = new ReadOnlyCollection<int>([3, 4, 3]),
            ReadOnlyItems = new ReadOnlyCollection<DcCollectionItem>([new DcCollectionItem { Code = "R1" }]),
            MutableSet = new HashSet<string> { "s1", "s2" },
            ReadOnlySet = new HashSet<string> { "rs1" },
            ObjectModelCol = [7, 8],
            ImmutableArr = [11, 12],
            NullableImmutableArr = [13]
        };

        string xml = S.Serialize(container, dcOptions);
        XElement root = XElement.Parse(xml);
        Assert.Equal(XName.Get("DcAllCollections", "urn:dc:col"), root.Name);

        // Verify exact DataContract item element names and namespaces for every property
        Assert.All(root.Element(XName.Get("FrozenInts", "urn:dc:col"))!.Elements(), e => Assert.Equal(XName.Get("int", DcArraysNs), e.Name));
        Assert.All(root.Element(XName.Get("FrozenItems", "urn:dc:col"))!.Elements(), e => Assert.Equal(XName.Get("DcItem", "urn:dc:col"), e.Name));
        Assert.All(root.Element(XName.Get("FrozenStrMap", "urn:dc:col"))!.Elements(), e => Assert.Equal(XName.Get("KeyValueOfstringint", DcArraysNs), e.Name));
        Assert.All(root.Element(XName.Get("FrozenIntMap", "urn:dc:col"))!.Elements(), e => Assert.Equal(XName.Get("KeyValueOfintstring", DcArraysNs), e.Name));
        Assert.All(root.Element(XName.Get("ReadOnlyInts", "urn:dc:col"))!.Elements(), e => Assert.Equal(XName.Get("int", DcArraysNs), e.Name));
        Assert.All(root.Element(XName.Get("ReadOnlyItems", "urn:dc:col"))!.Elements(), e => Assert.Equal(XName.Get("DcItem", "urn:dc:col"), e.Name));
        Assert.All(root.Element(XName.Get("MutableSet", "urn:dc:col"))!.Elements(), e => Assert.Equal(XName.Get("string", DcArraysNs), e.Name));
        Assert.All(root.Element(XName.Get("ReadOnlySet", "urn:dc:col"))!.Elements(), e => Assert.Equal(XName.Get("string", DcArraysNs), e.Name));
        Assert.All(root.Element(XName.Get("ObjectModelCol", "urn:dc:col"))!.Elements(), e => Assert.Equal(XName.Get("int", DcArraysNs), e.Name));
        Assert.All(root.Element(XName.Get("ImmutableArr", "urn:dc:col"))!.Elements(), e => Assert.Equal(XName.Get("int", DcArraysNs), e.Name));
        Assert.All(root.Element(XName.Get("NullableImmutableArr", "urn:dc:col"))!.Elements(), e => Assert.Equal(XName.Get("int", DcArraysNs), e.Name));

        DcAllCollectionsContract copy = S.Deserialize<DcAllCollectionsContract>(xml, dcOptions)!;
        AssertSetMembers(copy.FrozenInts!, 1, 2);
        Assert.Equal("F1", Assert.Single(copy.FrozenItems!).Code);
        Assert.Equal(5, copy.FrozenStrMap!["k"]);
        Assert.Equal("nine", copy.FrozenIntMap![9]);
        Assert.Equal([3, 4, 3], copy.ReadOnlyInts!);
        Assert.Equal("R1", Assert.Single(copy.ReadOnlyItems!).Code);
        Assert.True(copy.MutableSet!.SetEquals(["s1", "s2"]));
        Assert.True(copy.ReadOnlySet!.SetEquals(["rs1"]));
        Assert.Equal([7, 8], copy.ObjectModelCol!);
        Assert.Equal<int>([11, 12], copy.ImmutableArr);
        Assert.Equal<int>([13], copy.NullableImmutableArr!.Value);

        // BCL DataContractSerializer interoperability for standard DataContract ArrayOfint wire format
        var bclColDcs = new DataContractSerializer(typeof(Collection<int>));
        string bclColXml;
        using (var ms = new MemoryStream())
        {
            bclColDcs.WriteObject(ms, new Collection<int>([5, 6, 5]));
            bclColXml = Encoding.UTF8.GetString(ms.ToArray());
        }
        ReadOnlyCollection<int> rocFromBcl = S.Deserialize<ReadOnlyCollection<int>>(bclColXml, dcOptions)!;
        Assert.Equal([5, 6, 5], rocFromBcl);
        FrozenSet<int> frozenFromBcl = S.Deserialize<FrozenSet<int>>(bclColXml, dcOptions)!;
        AssertSetMembers(frozenFromBcl, 5, 6);

        string coreRocXml = S.Serialize(rocFromBcl, dcOptions);
        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(coreRocXml)))
        {
            var bclBack = Assert.IsType<Collection<int>>(bclColDcs.ReadObject(ms));
            Assert.Equal([5, 6, 5], bclBack);
        }
    }

    #endregion

    #region Capabilities, Security, Reference Preservation, and Async Coverage

    [Fact]
    public void Capabilities_CanSerialize_CanDeserialize_CanDeserializeAsync_And_HasUnconvertibleObjectMember()
    {
        FrozenSet<int> intSet = new[] { 1, 2 }.ToFrozenSet();
        FrozenSet<int> emptySet = FrozenSet<int>.Empty;
        FrozenDictionary<string, int> strDict = new Dictionary<string, int> { ["a"] = 1 }.ToFrozenDictionary();
        FrozenDictionary<string, int> emptyDict = FrozenDictionary<string, int>.Empty;
        ReadOnlyCollection<int> intRoc = new([1, 2]);
        ReadOnlyCollection<int> emptyRoc = ReadOnlyCollection<int>.Empty;
        FrozenSet<object> objSet = new object[] { "x" }.ToFrozenSet();
        FrozenDictionary<string, object> objDict = new Dictionary<string, object> { ["a"] = "x" }.ToFrozenDictionary();

        // Static declared types (regular XML mode)
        Assert.True(S.CanSerialize(typeof(FrozenSet<int>)));
        Assert.True(S.CanDeserialize(typeof(FrozenSet<int>)));
        Assert.True(S.CanDeserializeAsync(typeof(FrozenSet<int>)));

        Assert.True(S.CanSerialize(typeof(FrozenDictionary<string, int>)));
        Assert.True(S.CanDeserialize(typeof(FrozenDictionary<string, int>)));
        Assert.True(S.CanDeserializeAsync(typeof(FrozenDictionary<string, int>)));
        Assert.True(S.CanSerialize(typeof(FrozenDictionary<XmlQualifiedName, string>)));
        Assert.True(S.CanSerialize(typeof(FrozenDictionary<XmlExpandedName, string>)));
        Assert.False(S.CanSerialize(typeof(FrozenDictionary<int, string>)));
        Assert.False(S.CanDeserialize(typeof(FrozenDictionary<int, string>)));
        Assert.False(S.CanDeserializeAsync(typeof(FrozenDictionary<int, string>)));

        Assert.True(S.CanSerialize(typeof(ReadOnlyCollection<int>)));
        Assert.True(S.CanDeserialize(typeof(ReadOnlyCollection<int>)));
        Assert.True(S.CanDeserializeAsync(typeof(ReadOnlyCollection<int>)));

        // Declared + concrete runtime .GetType() (AspNetCore OutputFormatter path)
        Assert.True(S.CanSerialize(typeof(FrozenSet<int>), intSet.GetType()));
        Assert.True(S.CanSerialize(typeof(FrozenSet<int>), emptySet.GetType()));
        Assert.True(S.CanSerialize(typeof(IReadOnlySet<int>), intSet.GetType()));
        Assert.True(S.CanSerialize(typeof(FrozenDictionary<string, int>), strDict.GetType()));
        Assert.True(S.CanSerialize(typeof(FrozenDictionary<string, int>), emptyDict.GetType()));
        Assert.True(S.CanSerialize(typeof(IReadOnlyDictionary<string, int>), strDict.GetType()));
        Assert.True(S.CanSerialize(typeof(ReadOnlyCollection<int>), intRoc.GetType()));
        Assert.True(S.CanSerialize(typeof(ReadOnlyCollection<int>), emptyRoc.GetType()));
        Assert.True(S.CanSerialize(typeof(IReadOnlyList<int>), intRoc.GetType()));
        Assert.False(S.CanSerialize(typeof(FrozenSet<int>), typeof(List<int>)));
        Assert.False(S.CanSerialize(typeof(FrozenDictionary<string, int>), typeof(Dictionary<string, int>)));

        // Internal concrete FrozenSet/FrozenDictionary runtime subclasses cannot be used as standalone regular XML types
        Assert.False(S.CanSerialize(intSet.GetType()));
        Assert.False(S.CanDeserialize(intSet.GetType()));
        Assert.False(S.CanDeserializeAsync(intSet.GetType()));
        Assert.False(S.CanSerialize(strDict.GetType()));
        Assert.False(S.CanDeserialize(strDict.GetType()));
        Assert.False(S.CanDeserializeAsync(strDict.GetType()));

        // DataContract options recognize FrozenDictionary<int, string> and concrete internal FrozenDictionary runtime subclasses
        XmlSerializerOptions dcOptions = DataContractXmlTypeInfoResolver.CreateOptions();
        Assert.True(S.CanSerialize(typeof(FrozenDictionary<int, string>), dcOptions));
        Assert.True(S.CanDeserialize(typeof(FrozenDictionary<int, string>), dcOptions));
        Assert.False(S.CanDeserializeAsync(typeof(FrozenDictionary<int, string>), dcOptions));
        Assert.True(S.CanSerialize(typeof(FrozenDictionary<string, int>), strDict.GetType(), dcOptions));
        Assert.True(S.CanSerialize(strDict.GetType(), dcOptions));
        Assert.True(S.CanSerialize(typeof(FrozenSet<int>), intSet.GetType(), dcOptions));
        Assert.True(S.CanSerialize(typeof(ReadOnlyCollection<int>), intRoc.GetType(), dcOptions));

        // HasUnconvertibleObjectMember / object-element rejection
        Assert.False(S.CanSerialize(typeof(FrozenSet<object>)));
        Assert.False(S.CanSerialize(typeof(FrozenSet<object>), objSet.GetType()));
        Assert.False(S.CanSerialize(typeof(FrozenDictionary<string, object>)));
        Assert.False(S.CanSerialize(typeof(FrozenDictionary<string, object>), objDict.GetType()));
        Assert.False(S.CanSerialize(typeof(ReadOnlyCollection<object>)));
        Assert.False(S.CanSerialize(typeof(ModelWithFrozenSetOfObject)));
        Assert.False(S.CanSerialize(typeof(ModelWithFrozenDictOfObject)));
        Assert.False(S.CanSerialize(typeof(ModelWithReadOnlyCollectionOfObject)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Security_Cyclic_And_MidConstruction_Records_In_FrozenSet_And_DataContract_FrozenDictionary_FailClosed(bool preserveAll)
    {
        // Standard XmlReferenceHandler.Preserve: cyclic record & mid-construction self-ref in FrozenSet<T>
        var stdOpts = new XmlSerializerOptions { ReferenceHandler = XmlReferenceHandler.Preserve };
        string cyclicStdSetXml =
            $"<StdFrozenSetCycleHost xmlns:z=\"{StxRefNs}\">" +
            "<Set><Item z:id=\"1\"><Name>loop</Name><Next z:ref=\"1\" /></Item></Set>" +
            "</StdFrozenSetCycleHost>";
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<StdFrozenSetCycleHost>(cyclicStdSetXml, stdOpts));

        string midConstructStdSetXml =
            $"<StdMidConstructFrozenSetHost xmlns:z=\"{StxRefNs}\" z:id=\"1\">" +
            "<Set><Item z:ref=\"1\" /></Set>" +
            "<Name>alice</Name>" +
            "</StdMidConstructFrozenSetHost>";
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<StdMidConstructFrozenSetHost>(midConstructStdSetXml, stdOpts));

        // DataContract mode: cyclic record & mid-construction back-ref in FrozenSet & FrozenDictionary
        XmlSerializerOptions dcOpts = DataContractXmlTypeInfoResolver.CreateOptions(
            new XmlDataContractOptions { PreserveObjectReferences = preserveAll });

        string cyclicDcSetXml =
            $"<DcFrozenCycleHost xmlns=\"urn:dc:col\" xmlns:z=\"{DcSerializationNs}\">" +
            "<Set><DcCyclicRecord z:Id=\"i1\"><Name>loop</Name><Next z:Ref=\"i1\" /></DcCyclicRecord></Set>" +
            "</DcFrozenCycleHost>";
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<DcFrozenCycleHost>(cyclicDcSetXml, dcOpts));

        string cyclicDcDictXml =
            $"<DcFrozenCycleHost xmlns=\"urn:dc:col\" xmlns:z=\"{DcSerializationNs}\" xmlns:a=\"{DcArraysNs}\">" +
            "<Map>" +
            "<a:KeyValueOfDcCyclicRecordstring>" +
            "<a:Key z:Id=\"i1\"><Name>loop</Name><Next z:Ref=\"i1\" /></a:Key>" +
            "<a:Value>v</a:Value>" +
            "</a:KeyValueOfDcCyclicRecordstring>" +
            "</Map>" +
            "</DcFrozenCycleHost>";
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<DcFrozenCycleHost>(cyclicDcDictXml, dcOpts));

        string midConstructDcDictXml =
            $"<DcMidConstructFrozenDictHost xmlns=\"urn:dc:col\" xmlns:z=\"{DcSerializationNs}\" xmlns:a=\"{DcArraysNs}\" z:Id=\"i1\">" +
            "<Map>" +
            "<a:KeyValueOfDcMidConstructFrozenDictHoststring>" +
            "<a:Key z:Ref=\"i1\" />" +
            "<a:Value>self</a:Value>" +
            "</a:KeyValueOfDcMidConstructFrozenDictHoststring>" +
            "</Map>" +
            "<Name>alice</Name>" +
            "</DcMidConstructFrozenDictHost>";
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<DcMidConstructFrozenDictHost>(midConstructDcDictXml, dcOpts));

        // Positive control: valid acyclic diamond DAG succeeds in both FrozenSet and DataContract FrozenDictionary
        string dagStdSetXml =
            $"<StdFrozenSetCycleHost xmlns:z=\"{StxRefNs}\">" +
            "<Set>" +
            "<Item z:id=\"1\"><Name>leaf</Name></Item>" +
            "<Item z:id=\"2\"><Name>left</Name><Next z:ref=\"1\" /></Item>" +
            "<Item z:id=\"3\"><Name>right</Name><Next z:ref=\"1\" /></Item>" +
            "</Set>" +
            "</StdFrozenSetCycleHost>";
        StdFrozenSetCycleHost stdDag = S.Deserialize<StdFrozenSetCycleHost>(dagStdSetXml, stdOpts)!;
        Assert.NotNull(stdDag.Set);
        Assert.Equal(3, stdDag.Set.Count);

        string dagDcXml =
            $"<DcFrozenCycleHost xmlns=\"urn:dc:col\" xmlns:z=\"{DcSerializationNs}\" xmlns:a=\"{DcArraysNs}\">" +
            "<Map>" +
            "<a:KeyValueOfDcCyclicRecordstring><a:Key z:Id=\"i1\"><Name>shared</Name></a:Key><a:Value>r</a:Value></a:KeyValueOfDcCyclicRecordstring>" +
            "<a:KeyValueOfDcCyclicRecordstring><a:Key z:Id=\"i2\"><Name>a</Name><Next z:Ref=\"i1\" /></a:Key><a:Value>1</a:Value></a:KeyValueOfDcCyclicRecordstring>" +
            "<a:KeyValueOfDcCyclicRecordstring><a:Key z:Id=\"i3\"><Name>b</Name><Next z:Ref=\"i1\" /></a:Key><a:Value>2</a:Value></a:KeyValueOfDcCyclicRecordstring>" +
            "</Map>" +
            "<Set><DcCyclicRecord z:Ref=\"i1\" /><DcCyclicRecord z:Ref=\"i2\" /></Set>" +
            "</DcFrozenCycleHost>";
        DcFrozenCycleHost dcDag = S.Deserialize<DcFrozenCycleHost>(dagDcXml, dcOpts)!;
        Assert.NotNull(dcDag.Map);
        Assert.Equal(3, dcDag.Map.Count);
        Assert.NotNull(dcDag.Set);
        Assert.Equal(2, dcDag.Set.Count);
    }

    [Fact]
    public void Security_Reference_TypeConfusion_Rejected_And_InterfaceSlot_Sharing_Succeeds()
    {
        var stdOpts = new XmlSerializerOptions { ReferenceHandler = XmlReferenceHandler.Preserve };
        XmlSerializerOptions dcPreserveOpts = DataContractXmlTypeInfoResolver.CreateOptions(
            new XmlDataContractOptions { PreserveObjectReferences = true });

        // FrozenSet<int> slot <- List<int>
        string listToFrozenSet =
            $"<TypeConfusionHost xmlns:z=\"{StxRefNs}\">" +
            "<IntList z:id=\"1\"><Item>1</Item></IntList>" +
            "<IntFrozenSet z:ref=\"1\" />" +
            "</TypeConfusionHost>";
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<TypeConfusionHost>(listToFrozenSet, stdOpts));

        // FrozenSet<int> slot <- FrozenSet<string>
        string strSetToIntSet =
            $"<TypeConfusionHost xmlns:z=\"{StxRefNs}\">" +
            "<StrFrozenSet z:id=\"1\"><Item>a</Item></StrFrozenSet>" +
            "<IntFrozenSet z:ref=\"1\" />" +
            "</TypeConfusionHost>";
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<TypeConfusionHost>(strSetToIntSet, stdOpts));

        // FrozenDictionary<string, int> slot <- Dictionary<string, int> (regular XML & DataContract)
        string dictToFrozenDict =
            $"<TypeConfusionHost xmlns:z=\"{StxRefNs}\">" +
            "<MutableDict z:id=\"1\"><Entry key=\"k\"><Value>1</Value></Entry></MutableDict>" +
            "<FrozenDict z:ref=\"1\" />" +
            "</TypeConfusionHost>";
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<TypeConfusionHost>(dictToFrozenDict, stdOpts));

        string dcDictToFrozenDict =
            $"<DcTypeConfusionHost xmlns=\"urn:dc:col\" xmlns:z=\"{DcSerializationNs}\" xmlns:a=\"{DcArraysNs}\">" +
            "<MutableDict z:Id=\"i1\"><a:KeyValueOfstringint><a:Key>k</a:Key><a:Value>1</a:Value></a:KeyValueOfstringint></MutableDict>" +
            "<FrozenDict z:Ref=\"i1\" />" +
            "</DcTypeConfusionHost>";
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<DcTypeConfusionHost>(dcDictToFrozenDict, dcPreserveOpts));

        // IReadOnlySet<RefBase> slot <- FrozenSet<RefDerived> (incompatible element type)
        string derivedSetToBaseIface =
            $"<TypeConfusionHost xmlns:z=\"{StxRefNs}\">" +
            "<DerivedFrozenSet z:id=\"1\"><Item><Name>d</Name></Item></DerivedFrozenSet>" +
            "<BaseReadOnlySet z:ref=\"1\" />" +
            "</TypeConfusionHost>";
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<TypeConfusionHost>(derivedSetToBaseIface, stdOpts));

        // ReadOnlyCollection<int> slot <- unregistered CustomReadOnlyCollection subclass
        string customRocToRoc =
            $"<TypeConfusionHost xmlns:z=\"{StxRefNs}\">" +
            "<CustomRoc z:id=\"1\" />" +
            "<StandardRoc z:ref=\"1\" />" +
            "</TypeConfusionHost>";
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<TypeConfusionHost>(customRocToRoc, stdOpts));

        // IReadOnlyList<int> slot <- unregistered CustomReadOnlyCollection subclass (not allowlisted)
        string customRocToIface =
            $"<TypeConfusionHost xmlns:z=\"{StxRefNs}\">" +
            "<CustomRoc z:id=\"1\" />" +
            "<IntReadOnlyList z:ref=\"1\" />" +
            "</TypeConfusionHost>";
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<TypeConfusionHost>(customRocToIface, stdOpts));

        // Positive interface-slot sharing: IReadOnlySet<int> <- FrozenSet<int>, IReadOnlyDictionary<string, int> <- FrozenDictionary<string, int>, IReadOnlyList<int> <- ReadOnlyCollection<int>
        string positiveIfaceSharing =
            $"<PositiveInterfaceSharingHost xmlns:z=\"{StxRefNs}\">" +
            "<ConcreteSet z:id=\"1\"><Item>10</Item><Item>20</Item></ConcreteSet>" +
            "<SharedSet z:ref=\"1\" />" +
            "<ConcreteDict z:id=\"2\"><Entry key=\"k\"><Value>7</Value></Entry></ConcreteDict>" +
            "<SharedDict z:ref=\"2\" />" +
            "<ConcreteRoc z:id=\"3\"><Item>4</Item><Item>5</Item></ConcreteRoc>" +
            "<SharedList z:ref=\"3\" />" +
            "</PositiveInterfaceSharingHost>";
        PositiveInterfaceSharingHost shared = S.Deserialize<PositiveInterfaceSharingHost>(positiveIfaceSharing, stdOpts)!;
        Assert.NotNull(shared.ConcreteSet);
        Assert.Same(shared.ConcreteSet, shared.SharedSet);
        AssertSetMembers(shared.ConcreteSet, 10, 20);
        Assert.NotNull(shared.ConcreteDict);
        Assert.Same(shared.ConcreteDict, shared.SharedDict);
        Assert.Equal(7, shared.ConcreteDict["k"]);
        Assert.NotNull(shared.ConcreteRoc);
        Assert.Same(shared.ConcreteRoc, shared.SharedList);
        Assert.Equal([4, 5], shared.ConcreteRoc);
    }

    [Fact]
    public void DataContract_TrackOnlyIsReferenceTypes_DoesNotEmitIdOnCollections_WhilePreservingIsReferenceElements()
    {
        XmlSerializerOptions defaultDcOpts = DataContractXmlTypeInfoResolver.CreateOptions();
        var sharedNode = new DcIsRefNode { Label = "shared" };
        FrozenDictionary<string, DcIsRefNode> sharedStrDict =
            new Dictionary<string, DcIsRefNode> { ["a"] = sharedNode, ["b"] = sharedNode }.ToFrozenDictionary();
        FrozenDictionary<int, DcIsRefNode> sharedIntDict =
            new Dictionary<int, DcIsRefNode> { [1] = sharedNode, [2] = sharedNode }.ToFrozenDictionary();
        FrozenSet<DcIsRefNode> set = new[] { sharedNode }.ToFrozenSet();
        ReadOnlyCollection<DcIsRefNode> roc = new([sharedNode, sharedNode]);

        var host = new DcTrackOnlyIsRefHost
        {
            StrMapA = sharedStrDict,
            StrMapB = sharedStrDict,
            IntMapA = sharedIntDict,
            IntMapB = sharedIntDict,
            SetA = set,
            SetB = set,
            RocA = roc,
            RocB = roc
        };

        string xml = S.Serialize(host, defaultDcOpts);
        XElement root = XElement.Parse(xml);
        XName zId = XName.Get("Id", DcSerializationNs);
        XName zRef = XName.Get("Ref", DcSerializationNs);

        // Under PreserveObjectReferences = false (TrackOnlyIsReferenceTypes = true), collection/dictionary elements MUST NOT carry z:Id or z:Ref
        foreach (string propName in new[] { "StrMapA", "StrMapB", "IntMapA", "IntMapB", "SetA", "SetB", "RocA", "RocB" })
        {
            XElement propElem = root.Element(XName.Get(propName, "urn:dc:col"))!;
            Assert.Null(propElem.Attribute(zId));
            Assert.Null(propElem.Attribute(zRef));
        }

        // [DataContract(IsReference = true)] elements INSIDE the collections/dictionaries MUST still preserve reference identity
        Assert.Contains(root.Descendants(), e => e.Attribute(zId) is not null);
        Assert.Contains(root.Descendants(), e => e.Attribute(zRef) is not null);

        DcTrackOnlyIsRefHost copy = S.Deserialize<DcTrackOnlyIsRefHost>(xml, defaultDcOpts)!;
        Assert.NotSame(copy.StrMapA, copy.StrMapB);
        Assert.NotSame(copy.IntMapA, copy.IntMapB);
        Assert.NotSame(copy.SetA, copy.SetB);
        Assert.NotSame(copy.RocA, copy.RocB);

        DcIsRefNode firstNode = copy.StrMapA!["a"];
        Assert.Equal("shared", firstNode.Label);
        Assert.Same(firstNode, copy.StrMapA["b"]);
        Assert.Same(firstNode, copy.StrMapB!["a"]);
        Assert.Same(firstNode, copy.IntMapA![1]);
        Assert.Same(firstNode, copy.IntMapA[2]);
        Assert.Same(firstNode, copy.IntMapB![1]);
        Assert.Same(firstNode, Assert.Single(copy.SetA!));
        Assert.Same(firstNode, Assert.Single(copy.SetB!));
        Assert.Same(firstNode, copy.RocA![0]);
        Assert.Same(firstNode, copy.RocA[1]);
        Assert.Same(firstNode, copy.RocB![0]);
    }

    [Fact]
    public async Task DataContract_SerializeAsync_And_ConcreteRuntimeFrozenDictionaryType_WorkCleanly()
    {
        // SerializeAsync with PreserveObjectReferences = false AND true for FrozenDictionary<int, string>
        FrozenDictionary<int, string> sharedIntMap = new Dictionary<int, string> { [1] = "one", [2] = "two" }.ToFrozenDictionary();
        var host = new DcSharedFrozenDictHost { FirstInt = sharedIntMap, SecondInt = sharedIntMap };

        XmlSerializerOptions defaultDcOpts = DataContractXmlTypeInfoResolver.CreateOptions();
        using (var msRootInt = new MemoryStream())
        {
            await S.SerializeAsync(msRootInt, sharedIntMap, defaultDcOpts);
            FrozenDictionary<int, string> rootIntSync = S.Deserialize<FrozenDictionary<int, string>>(msRootInt.ToArray().AsSpan(), defaultDcOpts)!;
            Assert.Equal("one", rootIntSync[1]);
            Assert.Equal("two", rootIntSync[2]);

            // Root DataContract dictionary uses a root converter, so DeserializeAsync fails closed matching CanDeserializeAsync == false.
            msRootInt.Position = 0;
            NotSupportedException asyncRootEx = await Assert.ThrowsAsync<NotSupportedException>(() =>
                S.DeserializeAsync<FrozenDictionary<int, string>>(msRootInt, defaultDcOpts).AsTask());
            Assert.Contains("converter", asyncRootEx.Message, StringComparison.OrdinalIgnoreCase);
        }

        using (var msDefault = new MemoryStream())
        {
            await S.SerializeAsync(msDefault, host, defaultDcOpts);
            byte[] defaultBytes = msDefault.ToArray();
            string xmlDefault = Encoding.UTF8.GetString(defaultBytes);
            XElement rootDefault = XElement.Parse(xmlDefault);
            XName zId = XName.Get("Id", DcSerializationNs);
            Assert.Null(rootDefault.Element(XName.Get("FirstInt", "urn:dc:col"))!.Attribute(zId));
            DcSharedFrozenDictHost copyDefault = S.Deserialize<DcSharedFrozenDictHost>(xmlDefault, defaultDcOpts)!;
            Assert.NotSame(copyDefault.FirstInt, copyDefault.SecondInt);
            Assert.Equal("one", copyDefault.FirstInt![1]);
            Assert.Equal("two", copyDefault.SecondInt![2]);

            using var asyncReadDefault = new MemoryStream(defaultBytes);
            DcSharedFrozenDictHost asyncCopyDefault = (await S.DeserializeAsync<DcSharedFrozenDictHost>(asyncReadDefault, defaultDcOpts))!;
            Assert.NotSame(asyncCopyDefault.FirstInt, asyncCopyDefault.SecondInt);
            Assert.Equal("one", asyncCopyDefault.FirstInt![1]);
            Assert.Equal("two", asyncCopyDefault.SecondInt![2]);
        }

        XmlSerializerOptions preserveDcOpts = DataContractXmlTypeInfoResolver.CreateOptions(
            new XmlDataContractOptions { PreserveObjectReferences = true });
        using (var msPreserve = new MemoryStream())
        {
            await S.SerializeAsync(msPreserve, host, preserveDcOpts);
            byte[] preserveBytes = msPreserve.ToArray();
            string xmlPreserve = Encoding.UTF8.GetString(preserveBytes);
            XElement rootPreserve = XElement.Parse(xmlPreserve);
            Assert.NotNull(rootPreserve.Element(XName.Get("FirstInt", "urn:dc:col"))!.Attribute(XName.Get("Id", DcSerializationNs)));
            Assert.NotNull(rootPreserve.Element(XName.Get("SecondInt", "urn:dc:col"))!.Attribute(XName.Get("Ref", DcSerializationNs)));
            DcSharedFrozenDictHost copyPreserve = S.Deserialize<DcSharedFrozenDictHost>(xmlPreserve, preserveDcOpts)!;
            Assert.Same(copyPreserve.FirstInt, copyPreserve.SecondInt);
            Assert.Equal("one", copyPreserve.FirstInt![1]);
            Assert.Equal("two", copyPreserve.FirstInt[2]);

            using var asyncReadPreserve = new MemoryStream(preserveBytes);
            DcSharedFrozenDictHost asyncCopyPreserve = (await S.DeserializeAsync<DcSharedFrozenDictHost>(asyncReadPreserve, preserveDcOpts))!;
            Assert.Same(asyncCopyPreserve.FirstInt, asyncCopyPreserve.SecondInt);
            Assert.Equal("one", asyncCopyPreserve.FirstInt![1]);
            Assert.Equal("two", asyncCopyPreserve.FirstInt[2]);
        }

        // Serializing with concrete internal BCL FrozenDictionary runtime type (.GetType()) works cleanly
        FrozenDictionary<string, int> strMap = new Dictionary<string, int> { ["k"] = 7 }.ToFrozenDictionary();
        string concreteStrXml = S.Serialize(strMap, strMap.GetType(), defaultDcOpts);
        XElement concreteStrRoot = XElement.Parse(concreteStrXml);
        Assert.Equal(XName.Get("ArrayOfKeyValueOfstringint", DcArraysNs), concreteStrRoot.Name);
        Assert.Equal(7, S.Deserialize<FrozenDictionary<string, int>>(concreteStrXml, defaultDcOpts)!["k"]);

        string concreteEmptyXml = S.Serialize(FrozenDictionary<string, int>.Empty, FrozenDictionary<string, int>.Empty.GetType(), defaultDcOpts);
        Assert.Equal(XName.Get("ArrayOfKeyValueOfstringint", DcArraysNs), XElement.Parse(concreteEmptyXml).Name);
        Assert.Same(FrozenDictionary<string, int>.Empty, S.Deserialize<FrozenDictionary<string, int>>(concreteEmptyXml, defaultDcOpts));

        string concreteIntXml = S.Serialize(sharedIntMap, sharedIntMap.GetType(), defaultDcOpts);
        Assert.Equal(XName.Get("ArrayOfKeyValueOfintstring", DcArraysNs), XElement.Parse(concreteIntXml).Name);

        // Deserializing directly into concrete internal BCL FrozenDictionary subclass fails closed with NotSupportedException
        Assert.Throws<NotSupportedException>(() => S.Deserialize(concreteStrXml, strMap.GetType(), defaultDcOpts));

        // Non-new() concrete dictionary types fail cleanly with NotSupportedException (not raw ArgumentException)
        var readOnlyDict = new ReadOnlyDictionary<string, int>(new Dictionary<string, int> { ["a"] = 1 });
        Assert.Throws<NotSupportedException>(() => S.Serialize(readOnlyDict, defaultDcOpts));
    }

    #endregion

    #region Helpers & Fixtures

    private static void AssertRootCollectionWireName<T>(
        T value,
        string expectedRootLocalName,
        string expectedRootNs,
        string expectedItemLocalName,
        string expectedItemNs,
        XmlSerializerOptions dcOptions)
    {
        string xml = S.Serialize(value, dcOptions);
        XElement root = XElement.Parse(xml);
        Assert.Equal(XName.Get(expectedRootLocalName, expectedRootNs), root.Name);
        Assert.NotEmpty(root.Elements());
        Assert.All(root.Elements(), e => Assert.Equal(XName.Get(expectedItemLocalName, expectedItemNs), e.Name));
        T? copy = S.Deserialize<T>(xml, dcOptions);
        Assert.NotNull(copy);
    }

    private static void AssertSetMembers<T>(FrozenSet<T> set, params T[] expected)
    {
        Assert.IsAssignableFrom<FrozenSet<T>>(set);
        Assert.Equal(expected.Length, set.Count);
        Assert.True(set.SetEquals(expected));
    }

    private static void AssertIntMap(FrozenDictionary<string, int> value)
    {
        Assert.IsAssignableFrom<FrozenDictionary<string, int>>(value);
        Assert.Equal(new[] { "a", "b" }, value.Keys.Order(StringComparer.Ordinal), StringComparer.Ordinal);
        Assert.Equal(1, value["a"]);
        Assert.Equal(2, value["b"]);
    }

    public sealed class CollectionLeafItem
    {
        public int N { get; set; }
        public string? Label { get; set; }
    }

    public sealed class FrozenSetEnvelope
    {
        public FrozenSet<int>? Numbers { get; set; } = new[] { 42 }.ToFrozenSet();
        public FrozenSet<string?>? Text { get; set; }
        public FrozenSet<int?>? Nullable { get; set; }
        public FrozenSet<CollectionLeafItem>? Leaves { get; set; }
        public FrozenSet<FrozenSet<int>>? Nested { get; set; }

        [XmlElement("Tag", IsUnwrapped = true)]
        public FrozenSet<string>? UnwrappedTags { get; set; }

        [XmlArray("CustomTags")]
        [XmlArrayItem("Tag")]
        public FrozenSet<string>? CustomTags { get; set; }
    }

    public sealed class FrozenDictionaryEnvelope
    {
        public FrozenDictionary<string, int>? Numbers { get; set; }
        public FrozenDictionary<string, string?>? Text { get; set; }
        public FrozenDictionary<string, int?>? Nullable { get; set; }
        public FrozenDictionary<string, byte[]?>? Binary { get; set; }
        public FrozenDictionary<string, CollectionLeafItem>? Leaves { get; set; }
        public FrozenDictionary<string, FrozenDictionary<string, int>>? Nested { get; set; }
        public IReadOnlyDictionary<string, int>? InterfaceBacked { get; set; }
    }

    public sealed class ReadOnlyCollectionEnvelope
    {
        public ReadOnlyCollection<int>? Numbers { get; set; } = new ReadOnlyCollection<int>([42]);
        public ReadOnlyCollection<string?>? Names { get; set; }
        public ReadOnlyCollection<int?>? Nullable { get; set; }
        public ReadOnlyCollection<CollectionLeafItem>? Leaves { get; set; }
        public ReadOnlyCollection<ReadOnlyCollection<int>>? Nested { get; set; }

        [XmlElement("Entry", IsUnwrapped = true)]
        public ReadOnlyCollection<string>? UnwrappedEntries { get; set; }

        [XmlArray("CustomItems")]
        [XmlArrayItem("CustomEntry")]
        public ReadOnlyCollection<string>? CustomItems { get; set; }
    }

    private sealed class DeferredHashToken(int id, string text) : IEquatable<DeferredHashToken>
    {
        internal string Text = text;
        internal Action? Hash;
        private int Id => id;
        public bool Equals(DeferredHashToken? other) => other is not null && id == other.Id;
        public override bool Equals(object? obj) => obj is DeferredHashToken other && Equals(other);
        public override int GetHashCode()
        {
            Hash?.Invoke();
            return id;
        }
    }

    private sealed class DeferredHashTokenConverter : XmlConverter<DeferredHashToken>
    {
        internal int Reads;
        internal Action? Hash;
        public override DeferredHashToken Read(CoreXmlReader reader, XmlSerializerOptions options)
        {
            Reads++;
            string[] parts = reader.ReadElementContentAsString().Split(':');
            return new DeferredHashToken(int.Parse(parts[0], CultureInfo.InvariantCulture), parts[1]) { Hash = Hash };
        }
        public override void Write(CoreXmlWriter writer, DeferredHashToken value, XmlSerializerOptions options) =>
            writer.WriteString(value.Text);
    }

    [DataContract(Name = "DcItem", Namespace = "urn:dc:col")]
    public sealed class DcCollectionItem
    {
        [DataMember(Order = 0)]
        public string? Code { get; set; }
    }

    [DataContract(Name = "DcAllCollections", Namespace = "urn:dc:col")]
    public sealed class DcAllCollectionsContract
    {
        [DataMember(Order = 0)] public FrozenSet<int>? FrozenInts { get; set; }
        [DataMember(Order = 1)] public FrozenSet<DcCollectionItem>? FrozenItems { get; set; }
        [DataMember(Order = 2)] public FrozenDictionary<string, int>? FrozenStrMap { get; set; }
        [DataMember(Order = 3)] public FrozenDictionary<int, string>? FrozenIntMap { get; set; }
        [DataMember(Order = 4)] public ReadOnlyCollection<int>? ReadOnlyInts { get; set; }
        [DataMember(Order = 5)] public ReadOnlyCollection<DcCollectionItem>? ReadOnlyItems { get; set; }
        [DataMember(Order = 6)] public ISet<string>? MutableSet { get; set; }
        [DataMember(Order = 7)] public IReadOnlySet<string>? ReadOnlySet { get; set; }
        [DataMember(Order = 8)] public Collection<int>? ObjectModelCol { get; set; }
        [DataMember(Order = 9)] public ImmutableArray<int> ImmutableArr { get; set; }
        [DataMember(Order = 10)] public ImmutableArray<int>? NullableImmutableArr { get; set; }
    }

    [DataContract(Name = "DcIntMapHost", Namespace = "urn:dc:col")]
    public sealed class DcIntMapHost
    {
        [DataMember(Order = 0)] public FrozenDictionary<int, string>? Entries { get; set; }
    }

    [DataContract(Name = "DcIntMapHost", Namespace = "urn:dc:col")]
    public sealed class DcBclIntMapHost
    {
        [DataMember(Order = 0)] public Dictionary<int, string>? Entries { get; set; }
    }

    [DataContract(Name = "DcSharedHost", Namespace = "urn:dc:col")]
    public sealed class DcSharedFrozenDictHost
    {
        [DataMember(Order = 0)] public FrozenDictionary<string, int>? First { get; set; }
        [DataMember(Order = 1)] public FrozenDictionary<string, int>? Second { get; set; }
        [DataMember(Order = 2)] public FrozenDictionary<int, string>? FirstInt { get; set; }
        [DataMember(Order = 3)] public FrozenDictionary<int, string>? SecondInt { get; set; }
        [DataMember(Order = 4)] public FrozenSet<int>? FirstSet { get; set; }
        [DataMember(Order = 5)] public FrozenSet<int>? SecondSet { get; set; }
        [DataMember(Order = 6)] public ReadOnlyCollection<int>? FirstRoc { get; set; }
        [DataMember(Order = 7)] public ReadOnlyCollection<int>? SecondRoc { get; set; }
    }

    public sealed class XmlSharedFrozenHost
    {
        public FrozenSet<int>? SetA { get; set; }
        public FrozenSet<int>? SetB { get; set; }
        public FrozenDictionary<string, int>? DictA { get; set; }
        public FrozenDictionary<string, int>? DictB { get; set; }
        public ReadOnlyCollection<int>? RocA { get; set; }
        public ReadOnlyCollection<int>? RocB { get; set; }
    }

    public sealed class ModelWithFrozenSetOfObject { public FrozenSet<object>? Items { get; set; } }
    public sealed class ModelWithFrozenDictOfObject { public FrozenDictionary<string, object>? Map { get; set; } }
    public sealed class ModelWithReadOnlyCollectionOfObject { public ReadOnlyCollection<object>? Items { get; set; } }

    public sealed record StdCyclicRecord
    {
        public string? Name { get; set; }
        public StdCyclicRecord? Next { get; set; }
    }

    public sealed class StdFrozenSetCycleHost
    {
        public FrozenSet<StdCyclicRecord>? Set { get; set; }
    }

    public sealed record StdMidConstructFrozenSetHost
    {
        public FrozenSet<StdMidConstructFrozenSetHost>? Set { get; set; }
        public string? Name { get; set; }
    }

    [DataContract(Name = "DcCyclicRecord", Namespace = "urn:dc:col", IsReference = true)]
    public sealed record DcCyclicRecord
    {
        [DataMember(Order = 0)] public string? Name { get; set; }
        [DataMember(Order = 1)] public DcCyclicRecord? Next { get; set; }
    }

    [DataContract(Name = "DcFrozenCycleHost", Namespace = "urn:dc:col")]
    public sealed class DcFrozenCycleHost
    {
        [DataMember(Order = 0)] public FrozenDictionary<DcCyclicRecord, string>? Map { get; set; }
        [DataMember(Order = 1)] public FrozenSet<DcCyclicRecord>? Set { get; set; }
    }

    [DataContract(Name = "DcMidConstructFrozenDictHost", Namespace = "urn:dc:col", IsReference = true)]
    public sealed record DcMidConstructFrozenDictHost
    {
        [DataMember(Order = 0)] public FrozenDictionary<DcMidConstructFrozenDictHost, string>? Map { get; set; }
        [DataMember(Order = 1)] public string? Name { get; set; }
    }

    public class RefBaseItem { public string? Name { get; set; } }
    public sealed class RefDerivedItem : RefBaseItem { }

    public sealed class CustomReadOnlyCollection : ReadOnlyCollection<int>
    {
        public CustomReadOnlyCollection() : base([]) { }
    }

    public sealed class TypeConfusionHost
    {
        public List<int>? IntList { get; set; }
        public FrozenSet<string>? StrFrozenSet { get; set; }
        public FrozenSet<int>? IntFrozenSet { get; set; }
        public Dictionary<string, int>? MutableDict { get; set; }
        public FrozenDictionary<string, int>? FrozenDict { get; set; }
        public FrozenSet<RefDerivedItem>? DerivedFrozenSet { get; set; }
        public IReadOnlySet<RefBaseItem>? BaseReadOnlySet { get; set; }
        public CustomReadOnlyCollection? CustomRoc { get; set; }
        public ReadOnlyCollection<int>? StandardRoc { get; set; }
        public IReadOnlyList<int>? IntReadOnlyList { get; set; }
    }

    [DataContract(Name = "DcTypeConfusionHost", Namespace = "urn:dc:col")]
    public sealed class DcTypeConfusionHost
    {
        [DataMember(Order = 0)] public Dictionary<string, int>? MutableDict { get; set; }
        [DataMember(Order = 1)] public FrozenDictionary<string, int>? FrozenDict { get; set; }
    }

    public sealed class PositiveInterfaceSharingHost
    {
        public FrozenSet<int>? ConcreteSet { get; set; }
        public IReadOnlySet<int>? SharedSet { get; set; }
        public FrozenDictionary<string, int>? ConcreteDict { get; set; }
        public IReadOnlyDictionary<string, int>? SharedDict { get; set; }
        public ReadOnlyCollection<int>? ConcreteRoc { get; set; }
        public IReadOnlyList<int>? SharedList { get; set; }
    }

    [DataContract(Name = "DcIsRefNode", Namespace = "urn:dc:col", IsReference = true)]
    public sealed class DcIsRefNode
    {
        [DataMember(Order = 0)] public string? Label { get; set; }
    }

    [DataContract(Name = "DcTrackOnlyIsRefHost", Namespace = "urn:dc:col")]
    public sealed class DcTrackOnlyIsRefHost
    {
        [DataMember(Order = 0)] public FrozenDictionary<string, DcIsRefNode>? StrMapA { get; set; }
        [DataMember(Order = 1)] public FrozenDictionary<string, DcIsRefNode>? StrMapB { get; set; }
        [DataMember(Order = 2)] public FrozenDictionary<int, DcIsRefNode>? IntMapA { get; set; }
        [DataMember(Order = 3)] public FrozenDictionary<int, DcIsRefNode>? IntMapB { get; set; }
        [DataMember(Order = 4)] public FrozenSet<DcIsRefNode>? SetA { get; set; }
        [DataMember(Order = 5)] public FrozenSet<DcIsRefNode>? SetB { get; set; }
        [DataMember(Order = 6)] public ReadOnlyCollection<DcIsRefNode>? RocA { get; set; }
        [DataMember(Order = 7)] public ReadOnlyCollection<DcIsRefNode>? RocB { get; set; }
    }

    #endregion
}
