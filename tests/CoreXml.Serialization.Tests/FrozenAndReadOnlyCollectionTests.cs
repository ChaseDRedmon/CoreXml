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
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class FrozenAndReadOnlyCollectionTests
{
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";
    private const string DcArraysNs = "http://schemas.microsoft.com/2003/10/Serialization/Arrays";
    private const string DcSerializationNs = "http://schemas.microsoft.com/2003/10/Serialization/";
    private const string StxRefNs = XmlReferenceHandler.ReferenceNamespace;

    #region FrozenSet<T>

    [Test]
    public async Task FrozenSet_RoundTrips_Primitives_Strings_Nullables_Objects_Nested_Empty_Null_And_Transports()
    {
        const string rootWire = "<FrozenSet><Item>3</Item><Item>1</Item><Item>3</Item></FrozenSet>";
        FrozenSet<int> rootFromString = S.Deserialize<FrozenSet<int>>(rootWire)!;
        AssertSetMembers(rootFromString, 1, 3);
        AssertSetMembers(S.Deserialize<FrozenSet<int>>(rootWire.AsSpan())!, 1, 3);
        AssertSetMembers(S.Deserialize<FrozenSet<int>>(Encoding.UTF8.GetBytes(rootWire).AsSpan())!, 1, 3);
        AssertSetMembers(S.Deserialize(rootWire, typeof(FrozenSet<int>)).ShouldBeAssignableTo<FrozenSet<int>>()!, 1, 3);

        using (var input = new MemoryStream(Encoding.UTF8.GetBytes(rootWire)))
        {
            AssertSetMembers(S.Deserialize<FrozenSet<int>>(input)!, 1, 3);
            input.CanRead.ShouldBeTrue();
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
        ((ICollection<int>)rootFromString).IsReadOnly.ShouldBeTrue();
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => ((ICollection<int>)rootFromString).Add(9));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => ((ICollection<int>)rootFromString).Clear());

        // Root empty and nil
        foreach (string empty in new[] { "<FrozenSet/>", "<FrozenSet></FrozenSet>" })
        {
            FrozenSet<int> emptySet = S.Deserialize<FrozenSet<int>>(empty)!;
            emptySet.ShouldBeSameAs(FrozenSet<int>.Empty);
        }
        S.Deserialize<FrozenSet<int>>($"<FrozenSet xmlns:i='{Xsi}' i:nil='true'/>").ShouldBeNull();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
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
        fromBytes.Numbers.ShouldNotBeSameAs(first.Numbers);

        byte[] serializedBytes = S.SerializeToUtf8Bytes(first);
        FrozenSetEnvelope roundTripped = S.Deserialize<FrozenSetEnvelope>(serializedBytes.AsSpan())!;
        VerifyEnvelope(roundTripped);

        string serializedString = S.Serialize(first);
        XElement parsed = XElement.Parse(serializedString);
        parsed.Elements("Tag").Count().ShouldBe(2);
        parsed.Element("CustomTags")!.Elements("Tag").Count().ShouldBe(2);
        VerifyEnvelope(S.Deserialize<FrozenSetEnvelope>(serializedString)!);

        // Missing element preserves property initializer; empty returns FrozenSet<T>.Empty; nil returns null
        FrozenSetEnvelope missing = S.Deserialize<FrozenSetEnvelope>("<FrozenSetEnvelope/>")!;
        AssertSetMembers(missing.Numbers!, 42);
        foreach (string empty in new[] { "<Numbers/>", "<Numbers></Numbers>" })
            S.Deserialize<FrozenSetEnvelope>($"<FrozenSetEnvelope>{empty}</FrozenSetEnvelope>")!.Numbers.ShouldBeSameAs(FrozenSet<int>.Empty);
        S.Deserialize<FrozenSetEnvelope>($"<FrozenSetEnvelope><Numbers xmlns:i='{Xsi}' i:nil='true'/></FrozenSetEnvelope>")!.Numbers.ShouldBeNull();

        // Source comparers are not wire metadata; default equality is ordinal
        FrozenSet<string> insensitive = new[] { "A" }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);
        FrozenSet<string> copied = S.Deserialize<FrozenSet<string>>(S.Serialize(insensitive))!;
        copied.Comparer.ShouldBeSameAs(EqualityComparer<string>.Default);
        ((IReadOnlySet<string>)copied).ShouldContain("A");
        ((IReadOnlySet<string>)copied).ShouldNotContain("a");

        static void VerifyEnvelope(FrozenSetEnvelope env)
        {
            AssertSetMembers(env.Numbers!, 1, 3);
            AssertSetMembers(env.Text!, "a", "A", "a<&é", "", null);
            AssertSetMembers(env.Nullable!, null, 4);
            CollectionLeafItem leaf = (env.Leaves!).ShouldHaveSingleItem();
            leaf.N.ShouldBe(7);
            leaf.Label.ShouldBe("leaf");
            env.Nested!.Count.ShouldBe(2);
            env.Nested.Any(s => s.Count == 1 && s.Contains(8)).ShouldBeTrue();
            env.Nested.Any(s => ReferenceEquals(s, FrozenSet<int>.Empty)).ShouldBeTrue();
            AssertSetMembers(env.UnwrappedTags!, "alpha", "beta");
            AssertSetMembers(env.CustomTags!, "x", "y");
        }
    }

    [Test]
    public void FrozenSet_Defers_Hashing_And_Enforces_Security_Bounds_And_Parallel_Reuse()
    {
        var converter = new DeferredHashTokenConverter();
        var options = new XmlSerializerOptions();
        options.Converters.Add(converter);
        int hashes = 0;
        converter.Hash = () =>
        {
            converter.Reads.ShouldBe(3);
            hashes++;
        };
        const string xml = "<FrozenSet><Item>1:first</Item><Item>1:dup</Item><Item>2:second</Item></FrozenSet>";
        FrozenSet<DeferredHashToken> set = S.Deserialize<FrozenSet<DeferredHashToken>>(xml, options)!;
        set.Count.ShouldBe(2);
        (hashes > 0).ShouldBeTrue();

        // Malformed trailing input fails before Complete hashes anything
        var partial = new DeferredHashTokenConverter();
        int partialHashes = 0;
        partial.Hash = () => partialHashes++;
        var partialOptions = new XmlSerializerOptions();
        partialOptions.Converters.Add(partial);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            S.Deserialize<FrozenSet<DeferredHashToken>>("<FrozenSet><Item>1:a</Item><Item>2:b</Item>", partialOptions));
        partial.Reads.ShouldBe(2);
        partialHashes.ShouldBe(0);

        // Security quotas: MaxCharactersInDocument, MaxDepth, Disallow unmapped, DTD blocked by default
        const string rootWire = "<FrozenSet><Item>3</Item><Item>1</Item></FrozenSet>";
        AssertSetMembers(S.Deserialize<FrozenSet<int>>(rootWire, new XmlSerializerOptions { MaxCharactersInDocument = rootWire.Length })!, 1, 3);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            S.Deserialize<FrozenSet<int>>(rootWire, new XmlSerializerOptions { MaxCharactersInDocument = rootWire.Length - 1 }));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            S.Deserialize<FrozenSet<FrozenSet<int>>>("<FrozenSet><Item><Item>1</Item></Item></FrozenSet>", new XmlSerializerOptions { MaxDepth = 2 }));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            S.Deserialize<FrozenSet<int>>("<FrozenSet><x:Item xmlns:x='urn:wrong'>1</x:Item></FrozenSet>", new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            S.Deserialize<FrozenSet<int>>("<!DOCTYPE FrozenSet [<!ENTITY e '3'>]><FrozenSet><Item>&e;</Item></FrozenSet>"));

        // CollectionShape.Inspect contract & parallel deserialization with shared frozen options
        MethodInfo inspect = typeof(S).Assembly.GetType("CoreXml.CollectionShape", throwOnError: true)!
            .GetMethod("Inspect", BindingFlags.NonPublic | BindingFlags.Static)!;
        object shape = inspect.Invoke(null, [typeof(FrozenSet<int>)])!;
        var create = (Func<object>)shape.GetType().GetProperty("Create", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(shape)!;
        var complete = (Func<object, object>)shape.GetType().GetProperty("Complete", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(shape)!;
        object builder = create();
        builder.ShouldBeOfType<List<int>>();
        complete(builder).ShouldBeSameAs(FrozenSet<int>.Empty);

        var shared = new XmlSerializerOptions();
        shared.MakeReadOnly();
        var results = new FrozenSet<int>[12];
        Parallel.For(0, results.Length, i =>
            results[i] = S.Deserialize<FrozenSet<int>>($"<FrozenSet><Item>{i}</Item><Item>{i}</Item></FrozenSet>", shared)!);
        for (int i = 0; i < results.Length; i++)
            AssertSetMembers(results[i], i);
        results.Distinct(ReferenceEqualityComparer.Instance).Count().ShouldBe(results.Length);
    }

    #endregion

    #region FrozenDictionary<TKey, TValue>

    [Test]
    public async Task FrozenDictionary_StringKeys_RoundTrips_All_Fast_And_Fallback_Value_Paths()
    {
        const string rootXml = "<FrozenDictionary><Entry key='b'><Value>2</Value></Entry><Entry key='a'><Value>1</Value></Entry></FrozenDictionary>";
        FrozenDictionary<string, int> fromString = S.Deserialize<FrozenDictionary<string, int>>(rootXml)!;
        AssertIntMap(fromString);
        AssertIntMap(S.Deserialize<FrozenDictionary<string, int>>(rootXml.AsSpan())!);
        AssertIntMap(S.Deserialize<FrozenDictionary<string, int>>(Encoding.UTF8.GetBytes(rootXml).AsSpan())!);
        AssertIntMap(S.Deserialize(rootXml, typeof(FrozenDictionary<string, int>)).ShouldBeAssignableTo<FrozenDictionary<string, int>>()!);

        using (var input = new MemoryStream(Encoding.UTF8.GetBytes(rootXml)))
        {
            AssertIntMap(S.Deserialize<FrozenDictionary<string, int>>(input)!);
            input.CanRead.ShouldBeTrue();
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
        nonGeneric.IsReadOnly.ShouldBeTrue();
        nonGeneric.IsFixedSize.ShouldBeTrue();
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => nonGeneric.Add("c", 3));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => nonGeneric["a"] = 9);
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => nonGeneric.Clear());

        // Empty and nil
        foreach (string empty in new[] { "<FrozenDictionary/>", "<FrozenDictionary></FrozenDictionary>" })
            (S.Deserialize<FrozenDictionary<string, int>>(empty)!).ShouldBeSameAs(FrozenDictionary<string, int>.Empty);
        S.Deserialize<FrozenDictionary<string, int>>($"<FrozenDictionary xmlns:i='{Xsi}' i:nil='true'/>").ShouldBeNull();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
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
        (bigUtf8.Length > 16384).ShouldBeTrue();
        FrozenDictionary<string, string> bigCopy = S.Deserialize<FrozenDictionary<string, string>>(bigUtf8.AsSpan())!;
        bigCopy.Count.ShouldBe(600);
        bigCopy["key_0599"].ShouldBe("value_0599_payload_padding_text");

        // Empty serialized output is self-closing
        string emptyOut = S.Serialize(FrozenDictionary<string, int>.Empty);
        emptyOut.ShouldBe("<FrozenDictionary />");
        S.Deserialize<FrozenDictionary<string, int>>(emptyOut).ShouldBeSameAs(FrozenDictionary<string, int>.Empty);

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
            copied.Comparer.ShouldBeSameAs(EqualityComparer<string>.Default);
            copied.ContainsKey("a").ShouldBeFalse();
            FrozenDictionary<string, int> distinct = S.Deserialize<FrozenDictionary<string, int>>(
                "<FrozenDictionary><Entry key='A'><Value>1</Value></Entry><Entry key='a'><Value>2</Value></Entry><Entry key='é'><Value>3</Value></Entry><Entry key='e\u0301'><Value>4</Value></Entry></FrozenDictionary>")!;
            distinct.Count.ShouldBe(4);
            distinct["A"].ShouldBe(1);
            distinct["a"].ShouldBe(2);
            distinct["é"].ShouldBe(3);
            distinct["e\u0301"].ShouldBe(4);
        }
        finally
        {
            CultureInfo.CurrentCulture = prevCulture;
            CultureInfo.CurrentUICulture = prevUi;
        }

        static void VerifyEnvelope(FrozenDictionaryEnvelope env)
        {
            AssertIntMap(env.Numbers!);
            env.Text!.Count.ShouldBe(3);
            env.Text["special<&é"].ShouldBe("val<&é");
            env.Text["empty"].ShouldBe("");
            env.Text["nil"].ShouldBeNull();

            env.Nullable!.Count.ShouldBe(3);
            env.Nullable["before"].ShouldBeNull();
            env.Nullable["mid"].ShouldBe(42);
            env.Nullable["after"].ShouldBeNull();

            env.Binary!.Count.ShouldBe(3);
            env.Binary["data"].ShouldBe(new byte[] { 1, 2, 3, 4 });
            (env.Binary["empty"]!).ShouldBeEmpty();
            env.Binary["nil"].ShouldBeNull();

            env.Leaves.ShouldNotBeNull();
            env.Leaves.ShouldHaveSingleItem();
            env.Leaves["leaf"].N.ShouldBe(7);
            env.Leaves["leaf"].Label.ShouldBe("ok");

            env.Nested!.Count.ShouldBe(2);
            env.Nested["full"]["inner"].ShouldBe(8);
            env.Nested["empty"].ShouldBeSameAs(FrozenDictionary<string, int>.Empty);

            env.InterfaceBacked!["iface"].ShouldBe(99);
        }
    }

    [Test]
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
        qnameXml.ShouldContain("key=\"hl7:CodeA\"",Shouldly.Case.Sensitive);
        FrozenDictionary<XmlQualifiedName, string> qnameCopy =
            S.Deserialize<FrozenDictionary<XmlQualifiedName, string>>(qnameXml, hoistedOpts)!;
        qnameCopy[new XmlQualifiedName("CodeA", hl7Ns)].ShouldBe("Alpha");
        qnameCopy[new XmlQualifiedName("Bare", "")].ShouldBe("Beta");

        // Duplicate QName key must be rejected
        const string dupQName =
            "<FrozenDictionary xmlns:a='urn:hl7-org:v3' xmlns:b='urn:hl7-org:v3'>" +
            "<Entry key='a:CodeA'><Value>1</Value></Entry>" +
            "<Entry key='b:CodeA'><Value>2</Value></Entry>" +
            "</FrozenDictionary>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<FrozenDictionary<XmlQualifiedName, string>>(dupQName)).Message.ShouldContain("Duplicate dictionary key",Shouldly.Case.Sensitive);

        // XmlExpandedName key
        var expandedMap = new Dictionary<XmlExpandedName, string>
        {
            [new XmlExpandedName("CodeX", hl7Ns)] = "Gamma",
            [new XmlExpandedName("LocalOnly", "")] = "Delta"
        }.ToFrozenDictionary();
        string expandedXml = S.Serialize(expandedMap, hoistedOpts);
        FrozenDictionary<XmlExpandedName, string> expandedCopy =
            S.Deserialize<FrozenDictionary<XmlExpandedName, string>>(expandedXml, hoistedOpts)!;
        expandedCopy[new XmlExpandedName("CodeX", hl7Ns)].ShouldBe("Gamma");
        expandedCopy[new XmlExpandedName("LocalOnly", "")].ShouldBe("Delta");

        // Regular XML mode rejects unsupported int keys (consistent with Dictionary<int, string> / ImmutableDictionary<int, int>)
        FrozenDictionary<int, string> intMap = new Dictionary<int, string> { [1] = "one" }.ToFrozenDictionary();
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Serialize(intMap)).Message.ShouldBe("XML dictionary keys must be strings.");
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Deserialize<FrozenDictionary<int, string>>("<FrozenDictionary/>")).Message.ShouldBe("XML dictionary keys must be strings.");
    }

    [Test]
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
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<FrozenDictionary<string, int>>(dup)).Message.ShouldContain("Duplicate dictionary key",Shouldly.Case.Sensitive);
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<FrozenDictionary<string, int>>(Encoding.UTF8.GetBytes(dup).AsSpan())).Message.ShouldContain("Duplicate dictionary key",Shouldly.Case.Sensitive);
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(dup));
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<FrozenDictionary<string, int>>(stream)).Message.ShouldContain("Duplicate dictionary key",Shouldly.Case.Sensitive);
            using var asyncStream = new MemoryStream(Encoding.UTF8.GetBytes(dup));
            XmlProcessingException asyncEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () =>
                await S.DeserializeAsync<FrozenDictionary<string, int>>(asyncStream));
            asyncEx.Message.ShouldContain("Duplicate dictionary key",Shouldly.Case.Sensitive);
        }

        // Duplicate key on string?, nullable int?, byte[]?, and complex object values
        const string dupStr = "<FrozenDictionary><Entry key='k'><Value>x</Value></Entry><Entry key='k'><Value xsi:nil='true' xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance'/></Entry></FrozenDictionary>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<FrozenDictionary<string, string?>>(Encoding.UTF8.GetBytes(dupStr).AsSpan())).Message.ShouldContain("Duplicate dictionary key",Shouldly.Case.Sensitive);

        const string dupNullable = "<FrozenDictionary><Entry key='k'><Value>5</Value></Entry><Entry key='k'><Value xsi:nil='true' xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance'/></Entry></FrozenDictionary>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<FrozenDictionary<string, int?>>(Encoding.UTF8.GetBytes(dupNullable).AsSpan())).Message.ShouldContain("Duplicate dictionary key",Shouldly.Case.Sensitive);

        const string dupBytes = "<FrozenDictionary><Entry key='k'><Value>AQID</Value></Entry><Entry key='k'><Value>BAUG</Value></Entry></FrozenDictionary>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<FrozenDictionary<string, byte[]?>>(Encoding.UTF8.GetBytes(dupBytes).AsSpan())).Message.ShouldContain("Duplicate dictionary key",Shouldly.Case.Sensitive);

        const string dupLeaf = "<FrozenDictionary><Entry key='k'><Value><N>1</N></Value></Entry><Entry key='k'><Value><N>2</N></Value></Entry></FrozenDictionary>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<FrozenDictionary<string, CollectionLeafItem>>(Encoding.UTF8.GetBytes(dupLeaf).AsSpan())).Message.ShouldContain("Duplicate dictionary key",Shouldly.Case.Sensitive);

        // DictionaryKeyPolicy transforms keys on write and rejects post-policy collisions
        var camelOpts = new XmlSerializerOptions { DictionaryKeyPolicy = XmlNamingPolicy.CamelCase };
        FrozenDictionary<string, int> pascal = new Dictionary<string, int> { ["FirstKey"] = 1, ["SecondKey"] = 2 }.ToFrozenDictionary();
        string camelXml = S.Serialize(pascal, camelOpts);
        camelXml.ShouldContain("key=\"firstKey\"",Shouldly.Case.Sensitive);
        camelXml.ShouldContain("key=\"secondKey\"",Shouldly.Case.Sensitive);
        FrozenDictionary<string, int> camelCopy = S.Deserialize<FrozenDictionary<string, int>>(camelXml, camelOpts)!;
        camelCopy["firstKey"].ShouldBe(1);
        camelCopy["secondKey"].ShouldBe(2);

        FrozenDictionary<string, int> colliding = new Dictionary<string, int> { ["Key"] = 1, ["key"] = 2 }.ToFrozenDictionary();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Serialize(colliding, camelOpts));

        // MaxDepth, MaxCharactersInDocument, UnmappedMemberHandling.Disallow, DTD rejection
        const string nestedXml = "<FrozenDictionary><Entry key='a'><Value><Entry key='b'><Value>1</Value></Entry></Value></Entry></FrozenDictionary>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            S.Deserialize<FrozenDictionary<string, FrozenDictionary<string, int>>>(nestedXml, new XmlSerializerOptions { MaxDepth = 3 }));
        FrozenDictionary<string, FrozenDictionary<string, int>> nestedOk =
            S.Deserialize<FrozenDictionary<string, FrozenDictionary<string, int>>>(nestedXml, new XmlSerializerOptions { MaxDepth = 5 })!;
        nestedOk["a"]["b"].ShouldBe(1);

        const string wire = "<FrozenDictionary><Entry key='a'><Value>1</Value></Entry></FrozenDictionary>";
        S.Deserialize<FrozenDictionary<string, int>>(wire, new XmlSerializerOptions { MaxCharactersInDocument = wire.Length })!["a"].ShouldBe(1);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            S.Deserialize<FrozenDictionary<string, int>>(wire, new XmlSerializerOptions { MaxCharactersInDocument = wire.Length - 1 }));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            S.Deserialize<FrozenDictionary<string, int>>("<FrozenDictionary><x:Entry xmlns:x='urn:wrong' key='a'><Value>1</Value></x:Entry></FrozenDictionary>",
                new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow }));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            S.Deserialize<FrozenDictionary<string, int>>("<!DOCTYPE FrozenDictionary [<!ENTITY e '1'>]><FrozenDictionary><Entry key='a'><Value>&e;</Value></Entry></FrozenDictionary>"));

        // Parallel deserialization with shared frozen options
        var shared = new XmlSerializerOptions();
        shared.MakeReadOnly();
        var parallelResults = new FrozenDictionary<string, int>[12];
        Parallel.For(0, parallelResults.Length, i =>
            parallelResults[i] = S.Deserialize<FrozenDictionary<string, int>>(
                $"<FrozenDictionary><Entry key='k'><Value>{i}</Value></Entry></FrozenDictionary>", shared)!);
        for (int i = 0; i < parallelResults.Length; i++)
            parallelResults[i]["k"].ShouldBe(i);
        parallelResults.Distinct(ReferenceEqualityComparer.Instance).Count().ShouldBe(parallelResults.Length);
    }

    #endregion

    #region ReadOnlyCollection<T>

    [Test]
    public async Task ReadOnlyCollection_RoundTrips_All_Shapes_Order_Duplicates_Empty_Null_And_Transports()
    {
        const string rootXml = "<ReadOnlyCollection><Item>3</Item><Item>1</Item><Item>3</Item></ReadOnlyCollection>";
        ReadOnlyCollection<int> fromString = S.Deserialize<ReadOnlyCollection<int>>(rootXml)!;
        fromString.ShouldBe([3, 1, 3]);
        (S.Deserialize<ReadOnlyCollection<int>>(rootXml.AsSpan())!).ShouldBe([3, 1, 3]);
        (S.Deserialize<ReadOnlyCollection<int>>(Encoding.UTF8.GetBytes(rootXml).AsSpan())!).ShouldBe([3, 1, 3]);
        S.Deserialize(rootXml, typeof(ReadOnlyCollection<int>)).ShouldBeOfType<ReadOnlyCollection<int>>().ShouldBe([3, 1, 3]);

        using (var input = new MemoryStream(Encoding.UTF8.GetBytes(rootXml)))
        {
            (S.Deserialize<ReadOnlyCollection<int>>(input)!).ShouldBe([3, 1, 3]);
            input.CanRead.ShouldBeTrue();
        }

        using (var asyncIn = new MemoryStream(Encoding.UTF8.GetBytes(rootXml)))
        {
            ReadOnlyCollection<int>? asyncRoc = await S.DeserializeAsync<ReadOnlyCollection<int>>(asyncIn);
            (asyncRoc!).ShouldBe([3, 1, 3]);
        }

        using (var asyncOut = new MemoryStream())
        {
            await S.SerializeAsync(asyncOut, fromString);
            (S.Deserialize<ReadOnlyCollection<int>>(asyncOut.ToArray().AsSpan())!).ShouldBe([3, 1, 3]);
        }

        // Immutability & fresh backing instance per non-empty deserialization
        ((IList<int>)fromString).IsReadOnly.ShouldBeTrue();
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => ((IList<int>)fromString).Add(9));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => ((IList)fromString).Add(9));
        ReadOnlyCollection<int> second = S.Deserialize<ReadOnlyCollection<int>>(rootXml)!;
        second.ShouldNotBeSameAs(fromString);

        // Empty returns ReadOnlyCollection<T>.Empty; nil returns null
        foreach (string empty in new[] { "<ReadOnlyCollection/>", "<ReadOnlyCollection></ReadOnlyCollection>" })
            (S.Deserialize<ReadOnlyCollection<int>>(empty)!).ShouldBeSameAs(ReadOnlyCollection<int>.Empty);
        S.Deserialize<ReadOnlyCollection<int>>($"<ReadOnlyCollection xmlns:i='{Xsi}' i:nil='true'/>").ShouldBeNull();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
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
        parsed.Elements("Entry").Count().ShouldBe(3);
        parsed.Element("CustomItems")!.Elements("CustomEntry").Count().ShouldBe(2);
        VerifyEnvelope(S.Deserialize<ReadOnlyCollectionEnvelope>(xml)!);

        // Missing element preserves initializer; empty yields ReadOnlyCollection<T>.Empty; nil yields null
        (S.Deserialize<ReadOnlyCollectionEnvelope>("<ReadOnlyCollectionEnvelope/>")!.Numbers!).ShouldBe([42]);
        foreach (string empty in new[] { "<Numbers/>", "<Numbers></Numbers>" })
            S.Deserialize<ReadOnlyCollectionEnvelope>($"<ReadOnlyCollectionEnvelope>{empty}</ReadOnlyCollectionEnvelope>")!.Numbers.ShouldBeSameAs(ReadOnlyCollection<int>.Empty);
        S.Deserialize<ReadOnlyCollectionEnvelope>($"<ReadOnlyCollectionEnvelope><Numbers xmlns:i='{Xsi}' i:nil='true'/></ReadOnlyCollectionEnvelope>")!.Numbers.ShouldBeNull();

        // Security quotas
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            S.Deserialize<ReadOnlyCollection<ReadOnlyCollection<int>>>("<ReadOnlyCollection><Item><Item>1</Item></Item></ReadOnlyCollection>",
                new XmlSerializerOptions { MaxDepth = 2 }));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            S.Deserialize<ReadOnlyCollection<int>>(rootXml, new XmlSerializerOptions { MaxCharactersInDocument = rootXml.Length - 1 }));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            S.Deserialize<ReadOnlyCollection<int>>("<!DOCTYPE ReadOnlyCollection [<!ENTITY e '1'>]><ReadOnlyCollection><Item>&e;</Item></ReadOnlyCollection>"));

        static void VerifyEnvelope(ReadOnlyCollectionEnvelope env)
        {
            (env.Numbers!).ShouldBe([10, 20, 10]);
            (env.Names!).ShouldBe([null, "", "a<&é", "dup", "dup"]);
            (env.Nullable!).ShouldBe([null, 5, null]);
            env.Leaves!.Count.ShouldBe(2);
            env.Leaves[0].N.ShouldBe(1);
            env.Leaves[1].Label.ShouldBe("two");
            env.Nested!.Count.ShouldBe(2);
            env.Nested[0].ShouldBe([1, 2]);
            env.Nested[1].ShouldBeSameAs(ReadOnlyCollection<int>.Empty);
            (env.UnwrappedEntries!).ShouldBe(["u1", "u2", "u1"]);
            (env.CustomItems!).ShouldBe(["c1", "c2"]);
        }
    }

    #endregion

    #region DataContract Wire Parity & Naming

    [Test]
    public void DataContract_FrozenDictionary_Wire_Parity_NonString_Keys_Empty_Null_Duplicates_And_References()
    {
        XmlSerializerOptions dcOptions = DataContractXmlTypeInfoResolver.CreateOptions();

        // Root FrozenDictionary<string, int> matches Dictionary<string, int> wire format
        FrozenDictionary<string, int> rootStrInt = new Dictionary<string, int> { ["cpu"] = 90, ["mem"] = 64 }.ToFrozenDictionary();
        string dcRootXml = S.Serialize(rootStrInt, dcOptions);
        XElement dcRootElem = XElement.Parse(dcRootXml);
        dcRootElem.Name.ShouldBe(XName.Get("ArrayOfKeyValueOfstringint", DcArraysNs));
        XElement[] entries = dcRootElem.Elements(XName.Get("KeyValueOfstringint", DcArraysNs)).ToArray();
        entries.Length.ShouldBe(2);
        FrozenDictionary<string, int> dcRootCopy = S.Deserialize<FrozenDictionary<string, int>>(dcRootXml, dcOptions)!;
        dcRootCopy["cpu"].ShouldBe(90);
        dcRootCopy["mem"].ShouldBe(64);

        // Non-string scalar key: FrozenDictionary<int, string> (wire format, direct root round-trip, and BCL DataContractSerializer interop)
        FrozenDictionary<int, string> rootIntStr = new Dictionary<int, string> { [1] = "one", [2] = "two" }.ToFrozenDictionary();
        string intKeyRootXml = S.Serialize(rootIntStr, dcOptions);
        XElement intKeyElem = XElement.Parse(intKeyRootXml);
        intKeyElem.Name.ShouldBe(XName.Get("ArrayOfKeyValueOfintstring", DcArraysNs));
        intKeyElem.Elements(XName.Get("KeyValueOfintstring", DcArraysNs)).Count().ShouldBe(2);

        // Direct root Deserialize<FrozenDictionary<int, string>> across string, char span, UTF-8 span, and Stream (#1356 follow-up)
        FrozenDictionary<int, string> rootIntStrCopy = S.Deserialize<FrozenDictionary<int, string>>(intKeyRootXml, dcOptions)!;
        rootIntStrCopy.Count.ShouldBe(2);
        rootIntStrCopy[1].ShouldBe("one");
        rootIntStrCopy[2].ShouldBe("two");
        FrozenDictionary<int, string> rootIntStrFromSpan = S.Deserialize<FrozenDictionary<int, string>>(intKeyRootXml.AsSpan(), dcOptions)!;
        rootIntStrFromSpan[1].ShouldBe("one");
        rootIntStrFromSpan[2].ShouldBe("two");
        byte[] intKeyRootUtf8 = Encoding.UTF8.GetBytes(intKeyRootXml);
        FrozenDictionary<int, string> rootIntStrFromBytes = S.Deserialize<FrozenDictionary<int, string>>(intKeyRootUtf8.AsSpan(), dcOptions)!;
        rootIntStrFromBytes[1].ShouldBe("one");
        rootIntStrFromBytes[2].ShouldBe("two");
        using (var intRootStream = new MemoryStream(intKeyRootUtf8))
        {
            FrozenDictionary<int, string> rootIntStrFromStream = S.Deserialize<FrozenDictionary<int, string>>(intRootStream, dcOptions)!;
            rootIntStrFromStream[1].ShouldBe("one");
            rootIntStrFromStream[2].ShouldBe("two");
        }

        // Direct root empty, nil, and duplicate-key rejection for FrozenDictionary<int, string>
        (S.Deserialize<FrozenDictionary<int, string>>($"<ArrayOfKeyValueOfintstring xmlns='{DcArraysNs}'/>", dcOptions)!).ShouldBeSameAs(FrozenDictionary<int, string>.Empty);
        S.Deserialize<FrozenDictionary<int, string>>($"<ArrayOfKeyValueOfintstring xmlns='{DcArraysNs}' xmlns:i='{Xsi}' i:nil='true'/>", dcOptions).ShouldBeNull();
        string dupRootDcInt =
            $"<ArrayOfKeyValueOfintstring xmlns='{DcArraysNs}'>" +
            "<KeyValueOfintstring><Key>5</Key><Value>a</Value></KeyValueOfintstring>" +
            "<KeyValueOfintstring><Key>5</Key><Value>b</Value></KeyValueOfintstring>" +
            "</ArrayOfKeyValueOfintstring>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<FrozenDictionary<int, string>>(dupRootDcInt, dcOptions)).Message.ShouldContain("Duplicate dictionary key",Shouldly.Case.Sensitive);

        var intMapHost = new DcIntMapHost { Entries = rootIntStr };
        string intMapHostXml = S.Serialize(intMapHost, dcOptions);
        DcIntMapHost intMapHostCopy = S.Deserialize<DcIntMapHost>(intMapHostXml, dcOptions)!;
        intMapHostCopy.Entries.ShouldNotBeNull();
        intMapHostCopy.Entries[1].ShouldBe("one");
        intMapHostCopy.Entries[2].ShouldBe("two");

        // Cross-check wire compatibility: BCL DataContractSerializer XML for Dictionary<int, string> member deserializes into FrozenDictionary<int, string>
        var bclDcs = new DataContractSerializer(typeof(DcBclIntMapHost));
        string bclXml;
        using (var ms = new MemoryStream())
        {
            bclDcs.WriteObject(ms, new DcBclIntMapHost { Entries = new Dictionary<int, string> { [7] = "seven", [8] = "eight" } });
            bclXml = Encoding.UTF8.GetString(ms.ToArray());
        }
        DcIntMapHost fromBcl = S.Deserialize<DcIntMapHost>(bclXml, dcOptions)!;
        fromBcl.Entries.ShouldNotBeNull();
        fromBcl.Entries[7].ShouldBe("seven");
        fromBcl.Entries[8].ShouldBe("eight");

        // Empty and nil in DataContract mode
        foreach (string empty in new[]
        {
            $"<ArrayOfKeyValueOfstringint xmlns='{DcArraysNs}'/>",
            $"<ArrayOfKeyValueOfstringint xmlns='{DcArraysNs}'></ArrayOfKeyValueOfstringint>"
        })
        {
            (S.Deserialize<FrozenDictionary<string, int>>(empty, dcOptions)!).ShouldBeSameAs(FrozenDictionary<string, int>.Empty);
        }
        S.Deserialize<FrozenDictionary<string, int>>($"<ArrayOfKeyValueOfstringint xmlns='{DcArraysNs}' xmlns:i='{Xsi}' i:nil='true'/>", dcOptions).ShouldBeNull();
        S.Deserialize<DcIntMapHost>($"<DcIntMapHost xmlns='urn:dc:col'><Entries xmlns:a='{DcArraysNs}'/></DcIntMapHost>", dcOptions)!.Entries.ShouldBeSameAs(FrozenDictionary<int, string>.Empty);
        S.Deserialize<DcIntMapHost>($"<DcIntMapHost xmlns='urn:dc:col'><Entries xmlns:i='{Xsi}' i:nil='true'/></DcIntMapHost>", dcOptions)!.Entries.ShouldBeNull();

        // Nullable string value with xsi:nil="true"
        FrozenDictionary<string, string?> nilValMap = new Dictionary<string, string?> { ["present"] = "ok", ["absent"] = null }.ToFrozenDictionary();
        string nilValXml = S.Serialize(nilValMap, dcOptions);
        FrozenDictionary<string, string?> nilValCopy = S.Deserialize<FrozenDictionary<string, string?>>(nilValXml, dcOptions)!;
        nilValCopy["present"].ShouldBe("ok");
        nilValCopy["absent"].ShouldBeNull();

        // Duplicate key rejection in DataContract mode (both string and int keys)
        string dupDcStr =
            $"<ArrayOfKeyValueOfstringint xmlns='{DcArraysNs}'>" +
            "<KeyValueOfstringint><Key>dup</Key><Value>1</Value></KeyValueOfstringint>" +
            "<KeyValueOfstringint><Key>dup</Key><Value>2</Value></KeyValueOfstringint>" +
            "</ArrayOfKeyValueOfstringint>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<FrozenDictionary<string, int>>(dupDcStr, dcOptions)).Message.ShouldContain("Duplicate dictionary key",Shouldly.Case.Sensitive);

        string dupDcInt =
            $"<DcIntMapHost xmlns='urn:dc:col'><Entries xmlns:a='{DcArraysNs}'>" +
            "<a:KeyValueOfintstring><a:Key>5</a:Key><a:Value>a</a:Value></a:KeyValueOfintstring>" +
            "<a:KeyValueOfintstring><a:Key>5</a:Key><a:Value>b</a:Value></a:KeyValueOfintstring>" +
            "</Entries></DcIntMapHost>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<DcIntMapHost>(dupDcInt, dcOptions)).Message.ShouldContain("Duplicate dictionary key",Shouldly.Case.Sensitive);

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
        refXml.ShouldContain(DcSerializationNs,Shouldly.Case.Sensitive);
        DcSharedFrozenDictHost refCopy = S.Deserialize<DcSharedFrozenDictHost>(refXml, preserveOpts)!;
        refCopy.First.ShouldNotBeNull();
        refCopy.Second.ShouldBeSameAs(refCopy.First);
        refCopy.First["k"].ShouldBe(7);
        refCopy.FirstInt.ShouldNotBeNull();
        refCopy.SecondInt.ShouldBeSameAs(refCopy.FirstInt);
        refCopy.FirstInt[3].ShouldBe("three");
        refCopy.FirstSet.ShouldNotBeNull();
        refCopy.SecondSet.ShouldBeSameAs(refCopy.FirstSet);
        AssertSetMembers(refCopy.FirstSet, 10, 20);
        refCopy.FirstRoc.ShouldNotBeNull();
        refCopy.SecondRoc.ShouldBeSameAs(refCopy.FirstRoc);
        refCopy.FirstRoc.ShouldBe([5, 6]);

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
        xmlRefCopy.SetB.ShouldBeSameAs(xmlRefCopy.SetA);
        xmlRefCopy.DictB.ShouldBeSameAs(xmlRefCopy.DictA);
        xmlRefCopy.RocB.ShouldBeSameAs(xmlRefCopy.RocA);
        AssertSetMembers(xmlRefCopy.SetA!, 10, 20);
        xmlRefCopy.DictA!["k"].ShouldBe(7);
        (xmlRefCopy.RocA!).ShouldBe([5, 6]);
    }

    [Test]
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
        root.Name.ShouldBe(XName.Get("DcAllCollections", "urn:dc:col"));

        // Verify exact DataContract item element names and namespaces for every property
        root.Element(XName.Get("FrozenInts", "urn:dc:col"))!.Elements().ShouldAllMatch(e => e.Name.ShouldBe(XName.Get("int", DcArraysNs)));
        root.Element(XName.Get("FrozenItems", "urn:dc:col"))!.Elements().ShouldAllMatch(e => e.Name.ShouldBe(XName.Get("DcItem", "urn:dc:col")));
        root.Element(XName.Get("FrozenStrMap", "urn:dc:col"))!.Elements().ShouldAllMatch(e => e.Name.ShouldBe(XName.Get("KeyValueOfstringint", DcArraysNs)));
        root.Element(XName.Get("FrozenIntMap", "urn:dc:col"))!.Elements().ShouldAllMatch(e => e.Name.ShouldBe(XName.Get("KeyValueOfintstring", DcArraysNs)));
        root.Element(XName.Get("ReadOnlyInts", "urn:dc:col"))!.Elements().ShouldAllMatch(e => e.Name.ShouldBe(XName.Get("int", DcArraysNs)));
        root.Element(XName.Get("ReadOnlyItems", "urn:dc:col"))!.Elements().ShouldAllMatch(e => e.Name.ShouldBe(XName.Get("DcItem", "urn:dc:col")));
        root.Element(XName.Get("MutableSet", "urn:dc:col"))!.Elements().ShouldAllMatch(e => e.Name.ShouldBe(XName.Get("string", DcArraysNs)));
        root.Element(XName.Get("ReadOnlySet", "urn:dc:col"))!.Elements().ShouldAllMatch(e => e.Name.ShouldBe(XName.Get("string", DcArraysNs)));
        root.Element(XName.Get("ObjectModelCol", "urn:dc:col"))!.Elements().ShouldAllMatch(e => e.Name.ShouldBe(XName.Get("int", DcArraysNs)));
        root.Element(XName.Get("ImmutableArr", "urn:dc:col"))!.Elements().ShouldAllMatch(e => e.Name.ShouldBe(XName.Get("int", DcArraysNs)));
        root.Element(XName.Get("NullableImmutableArr", "urn:dc:col"))!.Elements().ShouldAllMatch(e => e.Name.ShouldBe(XName.Get("int", DcArraysNs)));

        DcAllCollectionsContract copy = S.Deserialize<DcAllCollectionsContract>(xml, dcOptions)!;
        AssertSetMembers(copy.FrozenInts!, 1, 2);
        (copy.FrozenItems!).ShouldHaveSingleItem().Code.ShouldBe("F1");
        copy.FrozenStrMap!["k"].ShouldBe(5);
        copy.FrozenIntMap![9].ShouldBe("nine");
        (copy.ReadOnlyInts!).ShouldBe([3, 4, 3]);
        (copy.ReadOnlyItems!).ShouldHaveSingleItem().Code.ShouldBe("R1");
        copy.MutableSet!.SetEquals(["s1", "s2"]).ShouldBeTrue();
        copy.ReadOnlySet!.SetEquals(["rs1"]).ShouldBeTrue();
        (copy.ObjectModelCol!).ShouldBe([7, 8]);
        copy.ImmutableArr.ShouldBe<int>([11, 12]);
        copy.NullableImmutableArr!.Value.ShouldBe<int>([13]);

        // BCL DataContractSerializer interoperability for standard DataContract ArrayOfint wire format
        var bclColDcs = new DataContractSerializer(typeof(Collection<int>));
        string bclColXml;
        using (var ms = new MemoryStream())
        {
            bclColDcs.WriteObject(ms, new Collection<int>([5, 6, 5]));
            bclColXml = Encoding.UTF8.GetString(ms.ToArray());
        }
        ReadOnlyCollection<int> rocFromBcl = S.Deserialize<ReadOnlyCollection<int>>(bclColXml, dcOptions)!;
        rocFromBcl.ShouldBe([5, 6, 5]);
        FrozenSet<int> frozenFromBcl = S.Deserialize<FrozenSet<int>>(bclColXml, dcOptions)!;
        AssertSetMembers(frozenFromBcl, 5, 6);

        string coreRocXml = S.Serialize(rocFromBcl, dcOptions);
        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(coreRocXml)))
        {
            var bclBack = bclColDcs.ReadObject(ms).ShouldBeOfType<Collection<int>>();
            bclBack.ShouldBe([5, 6, 5]);
        }
    }

    #endregion

    #region Capabilities, Security, Reference Preservation, and Async Coverage

    [Test]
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
        S.CanSerialize(typeof(FrozenSet<int>)).ShouldBeTrue();
        S.CanDeserialize(typeof(FrozenSet<int>)).ShouldBeTrue();
        S.CanDeserializeAsync(typeof(FrozenSet<int>)).ShouldBeTrue();

        S.CanSerialize(typeof(FrozenDictionary<string, int>)).ShouldBeTrue();
        S.CanDeserialize(typeof(FrozenDictionary<string, int>)).ShouldBeTrue();
        S.CanDeserializeAsync(typeof(FrozenDictionary<string, int>)).ShouldBeTrue();
        S.CanSerialize(typeof(FrozenDictionary<XmlQualifiedName, string>)).ShouldBeTrue();
        S.CanSerialize(typeof(FrozenDictionary<XmlExpandedName, string>)).ShouldBeTrue();
        S.CanSerialize(typeof(FrozenDictionary<int, string>)).ShouldBeFalse();
        S.CanDeserialize(typeof(FrozenDictionary<int, string>)).ShouldBeFalse();
        S.CanDeserializeAsync(typeof(FrozenDictionary<int, string>)).ShouldBeFalse();

        S.CanSerialize(typeof(ReadOnlyCollection<int>)).ShouldBeTrue();
        S.CanDeserialize(typeof(ReadOnlyCollection<int>)).ShouldBeTrue();
        S.CanDeserializeAsync(typeof(ReadOnlyCollection<int>)).ShouldBeTrue();

        // Declared + concrete runtime .GetType() (AspNetCore OutputFormatter path)
        S.CanSerialize(typeof(FrozenSet<int>), intSet.GetType()).ShouldBeTrue();
        S.CanSerialize(typeof(FrozenSet<int>), emptySet.GetType()).ShouldBeTrue();
        S.CanSerialize(typeof(IReadOnlySet<int>), intSet.GetType()).ShouldBeTrue();
        S.CanSerialize(typeof(FrozenDictionary<string, int>), strDict.GetType()).ShouldBeTrue();
        S.CanSerialize(typeof(FrozenDictionary<string, int>), emptyDict.GetType()).ShouldBeTrue();
        S.CanSerialize(typeof(IReadOnlyDictionary<string, int>), strDict.GetType()).ShouldBeTrue();
        S.CanSerialize(typeof(ReadOnlyCollection<int>), intRoc.GetType()).ShouldBeTrue();
        S.CanSerialize(typeof(ReadOnlyCollection<int>), emptyRoc.GetType()).ShouldBeTrue();
        S.CanSerialize(typeof(IReadOnlyList<int>), intRoc.GetType()).ShouldBeTrue();
        S.CanSerialize(typeof(FrozenSet<int>), typeof(List<int>)).ShouldBeFalse();
        S.CanSerialize(typeof(FrozenDictionary<string, int>), typeof(Dictionary<string, int>)).ShouldBeFalse();

        // Internal concrete FrozenSet/FrozenDictionary runtime subclasses cannot be used as standalone regular XML types
        S.CanSerialize(intSet.GetType()).ShouldBeFalse();
        S.CanDeserialize(intSet.GetType()).ShouldBeFalse();
        S.CanDeserializeAsync(intSet.GetType()).ShouldBeFalse();
        S.CanSerialize(strDict.GetType()).ShouldBeFalse();
        S.CanDeserialize(strDict.GetType()).ShouldBeFalse();
        S.CanDeserializeAsync(strDict.GetType()).ShouldBeFalse();

        // DataContract options recognize FrozenDictionary<int, string> and concrete internal FrozenDictionary runtime subclasses
        XmlSerializerOptions dcOptions = DataContractXmlTypeInfoResolver.CreateOptions();
        S.CanSerialize(typeof(FrozenDictionary<int, string>), dcOptions).ShouldBeTrue();
        S.CanDeserialize(typeof(FrozenDictionary<int, string>), dcOptions).ShouldBeTrue();
        S.CanDeserializeAsync(typeof(FrozenDictionary<int, string>), dcOptions).ShouldBeFalse();
        S.CanSerialize(typeof(FrozenDictionary<string, int>), strDict.GetType(), dcOptions).ShouldBeTrue();
        S.CanSerialize(strDict.GetType(), dcOptions).ShouldBeTrue();
        S.CanSerialize(typeof(FrozenSet<int>), intSet.GetType(), dcOptions).ShouldBeTrue();
        S.CanSerialize(typeof(ReadOnlyCollection<int>), intRoc.GetType(), dcOptions).ShouldBeTrue();

        // HasUnconvertibleObjectMember / object-element rejection
        S.CanSerialize(typeof(FrozenSet<object>)).ShouldBeFalse();
        S.CanSerialize(typeof(FrozenSet<object>), objSet.GetType()).ShouldBeFalse();
        S.CanSerialize(typeof(FrozenDictionary<string, object>)).ShouldBeFalse();
        S.CanSerialize(typeof(FrozenDictionary<string, object>), objDict.GetType()).ShouldBeFalse();
        S.CanSerialize(typeof(ReadOnlyCollection<object>)).ShouldBeFalse();
        S.CanSerialize(typeof(ModelWithFrozenSetOfObject)).ShouldBeFalse();
        S.CanSerialize(typeof(ModelWithFrozenDictOfObject)).ShouldBeFalse();
        S.CanSerialize(typeof(ModelWithReadOnlyCollectionOfObject)).ShouldBeFalse();
    }
    [TestCase(false)]
    [TestCase(true)]
    public void Security_Cyclic_And_MidConstruction_Records_In_FrozenSet_And_DataContract_FrozenDictionary_FailClosed(bool preserveAll)
    {
        // Standard XmlReferenceHandler.Preserve: cyclic record & mid-construction self-ref in FrozenSet<T>
        var stdOpts = new XmlSerializerOptions { ReferenceHandler = XmlReferenceHandler.Preserve };
        string cyclicStdSetXml =
            $"<StdFrozenSetCycleHost xmlns:z=\"{StxRefNs}\">" +
            "<Set><Item z:id=\"1\"><Name>loop</Name><Next z:ref=\"1\" /></Item></Set>" +
            "</StdFrozenSetCycleHost>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<StdFrozenSetCycleHost>(cyclicStdSetXml, stdOpts));

        string midConstructStdSetXml =
            $"<StdMidConstructFrozenSetHost xmlns:z=\"{StxRefNs}\" z:id=\"1\">" +
            "<Set><Item z:ref=\"1\" /></Set>" +
            "<Name>alice</Name>" +
            "</StdMidConstructFrozenSetHost>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<StdMidConstructFrozenSetHost>(midConstructStdSetXml, stdOpts));

        // DataContract mode: cyclic record & mid-construction back-ref in FrozenSet & FrozenDictionary
        XmlSerializerOptions dcOpts = DataContractXmlTypeInfoResolver.CreateOptions(
            new XmlDataContractOptions { PreserveObjectReferences = preserveAll });

        string cyclicDcSetXml =
            $"<DcFrozenCycleHost xmlns=\"urn:dc:col\" xmlns:z=\"{DcSerializationNs}\">" +
            "<Set><DcCyclicRecord z:Id=\"i1\"><Name>loop</Name><Next z:Ref=\"i1\" /></DcCyclicRecord></Set>" +
            "</DcFrozenCycleHost>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<DcFrozenCycleHost>(cyclicDcSetXml, dcOpts));

        string cyclicDcDictXml =
            $"<DcFrozenCycleHost xmlns=\"urn:dc:col\" xmlns:z=\"{DcSerializationNs}\" xmlns:a=\"{DcArraysNs}\">" +
            "<Map>" +
            "<a:KeyValueOfDcCyclicRecordstring>" +
            "<a:Key z:Id=\"i1\"><Name>loop</Name><Next z:Ref=\"i1\" /></a:Key>" +
            "<a:Value>v</a:Value>" +
            "</a:KeyValueOfDcCyclicRecordstring>" +
            "</Map>" +
            "</DcFrozenCycleHost>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<DcFrozenCycleHost>(cyclicDcDictXml, dcOpts));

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
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<DcMidConstructFrozenDictHost>(midConstructDcDictXml, dcOpts));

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
        stdDag.Set.ShouldNotBeNull();
        stdDag.Set.Count.ShouldBe(3);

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
        dcDag.Map.ShouldNotBeNull();
        dcDag.Map.Count.ShouldBe(3);
        dcDag.Set.ShouldNotBeNull();
        dcDag.Set.Count.ShouldBe(2);
    }

    [Test]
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
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<TypeConfusionHost>(listToFrozenSet, stdOpts));

        // FrozenSet<int> slot <- FrozenSet<string>
        string strSetToIntSet =
            $"<TypeConfusionHost xmlns:z=\"{StxRefNs}\">" +
            "<StrFrozenSet z:id=\"1\"><Item>a</Item></StrFrozenSet>" +
            "<IntFrozenSet z:ref=\"1\" />" +
            "</TypeConfusionHost>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<TypeConfusionHost>(strSetToIntSet, stdOpts));

        // FrozenDictionary<string, int> slot <- Dictionary<string, int> (regular XML & DataContract)
        string dictToFrozenDict =
            $"<TypeConfusionHost xmlns:z=\"{StxRefNs}\">" +
            "<MutableDict z:id=\"1\"><Entry key=\"k\"><Value>1</Value></Entry></MutableDict>" +
            "<FrozenDict z:ref=\"1\" />" +
            "</TypeConfusionHost>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<TypeConfusionHost>(dictToFrozenDict, stdOpts));

        string dcDictToFrozenDict =
            $"<DcTypeConfusionHost xmlns=\"urn:dc:col\" xmlns:z=\"{DcSerializationNs}\" xmlns:a=\"{DcArraysNs}\">" +
            "<MutableDict z:Id=\"i1\"><a:KeyValueOfstringint><a:Key>k</a:Key><a:Value>1</a:Value></a:KeyValueOfstringint></MutableDict>" +
            "<FrozenDict z:Ref=\"i1\" />" +
            "</DcTypeConfusionHost>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<DcTypeConfusionHost>(dcDictToFrozenDict, dcPreserveOpts));

        // IReadOnlySet<RefBase> slot <- FrozenSet<RefDerived> (incompatible element type)
        string derivedSetToBaseIface =
            $"<TypeConfusionHost xmlns:z=\"{StxRefNs}\">" +
            "<DerivedFrozenSet z:id=\"1\"><Item><Name>d</Name></Item></DerivedFrozenSet>" +
            "<BaseReadOnlySet z:ref=\"1\" />" +
            "</TypeConfusionHost>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<TypeConfusionHost>(derivedSetToBaseIface, stdOpts));

        // ReadOnlyCollection<int> slot <- unregistered CustomReadOnlyCollection subclass
        string customRocToRoc =
            $"<TypeConfusionHost xmlns:z=\"{StxRefNs}\">" +
            "<CustomRoc z:id=\"1\" />" +
            "<StandardRoc z:ref=\"1\" />" +
            "</TypeConfusionHost>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<TypeConfusionHost>(customRocToRoc, stdOpts));

        // IReadOnlyList<int> slot <- unregistered CustomReadOnlyCollection subclass (not allowlisted)
        string customRocToIface =
            $"<TypeConfusionHost xmlns:z=\"{StxRefNs}\">" +
            "<CustomRoc z:id=\"1\" />" +
            "<IntReadOnlyList z:ref=\"1\" />" +
            "</TypeConfusionHost>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<TypeConfusionHost>(customRocToIface, stdOpts));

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
        shared.ConcreteSet.ShouldNotBeNull();
        shared.SharedSet.ShouldBeSameAs(shared.ConcreteSet);
        AssertSetMembers(shared.ConcreteSet, 10, 20);
        shared.ConcreteDict.ShouldNotBeNull();
        shared.SharedDict.ShouldBeSameAs(shared.ConcreteDict);
        shared.ConcreteDict["k"].ShouldBe(7);
        shared.ConcreteRoc.ShouldNotBeNull();
        shared.SharedList.ShouldBeSameAs(shared.ConcreteRoc);
        shared.ConcreteRoc.ShouldBe([4, 5]);
    }

    [Test]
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
            propElem.Attribute(zId).ShouldBeNull();
            propElem.Attribute(zRef).ShouldBeNull();
        }

        // [DataContract(IsReference = true)] elements INSIDE the collections/dictionaries MUST still preserve reference identity
        root.Descendants().Any(e => e.Attribute(zId) is not null).ShouldBeTrue();
        root.Descendants().Any(e => e.Attribute(zRef) is not null).ShouldBeTrue();

        DcTrackOnlyIsRefHost copy = S.Deserialize<DcTrackOnlyIsRefHost>(xml, defaultDcOpts)!;
        copy.StrMapB.ShouldNotBeSameAs(copy.StrMapA);
        copy.IntMapB.ShouldNotBeSameAs(copy.IntMapA);
        copy.SetB.ShouldNotBeSameAs(copy.SetA);
        copy.RocB.ShouldNotBeSameAs(copy.RocA);

        DcIsRefNode firstNode = copy.StrMapA!["a"];
        firstNode.Label.ShouldBe("shared");
        copy.StrMapA["b"].ShouldBeSameAs(firstNode);
        copy.StrMapB!["a"].ShouldBeSameAs(firstNode);
        copy.IntMapA![1].ShouldBeSameAs(firstNode);
        copy.IntMapA[2].ShouldBeSameAs(firstNode);
        copy.IntMapB![1].ShouldBeSameAs(firstNode);
        (copy.SetA!).ShouldHaveSingleItem().ShouldBeSameAs(firstNode);
        (copy.SetB!).ShouldHaveSingleItem().ShouldBeSameAs(firstNode);
        copy.RocA![0].ShouldBeSameAs(firstNode);
        copy.RocA[1].ShouldBeSameAs(firstNode);
        copy.RocB![0].ShouldBeSameAs(firstNode);
    }

    [Test]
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
            rootIntSync[1].ShouldBe("one");
            rootIntSync[2].ShouldBe("two");

            // Root DataContract dictionary uses a root converter, so DeserializeAsync fails closed matching CanDeserializeAsync == false.
            msRootInt.Position = 0;
            NotSupportedException asyncRootEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<NotSupportedException>(() =>
                S.DeserializeAsync<FrozenDictionary<int, string>>(msRootInt, defaultDcOpts).AsTask());
            asyncRootEx.Message.ShouldContain("converter",Shouldly.Case.Insensitive);
        }

        using (var msDefault = new MemoryStream())
        {
            await S.SerializeAsync(msDefault, host, defaultDcOpts);
            byte[] defaultBytes = msDefault.ToArray();
            string xmlDefault = Encoding.UTF8.GetString(defaultBytes);
            XElement rootDefault = XElement.Parse(xmlDefault);
            XName zId = XName.Get("Id", DcSerializationNs);
            rootDefault.Element(XName.Get("FirstInt", "urn:dc:col"))!.Attribute(zId).ShouldBeNull();
            DcSharedFrozenDictHost copyDefault = S.Deserialize<DcSharedFrozenDictHost>(xmlDefault, defaultDcOpts)!;
            copyDefault.SecondInt.ShouldNotBeSameAs(copyDefault.FirstInt);
            copyDefault.FirstInt![1].ShouldBe("one");
            copyDefault.SecondInt![2].ShouldBe("two");

            using var asyncReadDefault = new MemoryStream(defaultBytes);
            DcSharedFrozenDictHost asyncCopyDefault = (await S.DeserializeAsync<DcSharedFrozenDictHost>(asyncReadDefault, defaultDcOpts))!;
            asyncCopyDefault.SecondInt.ShouldNotBeSameAs(asyncCopyDefault.FirstInt);
            asyncCopyDefault.FirstInt![1].ShouldBe("one");
            asyncCopyDefault.SecondInt![2].ShouldBe("two");
        }

        XmlSerializerOptions preserveDcOpts = DataContractXmlTypeInfoResolver.CreateOptions(
            new XmlDataContractOptions { PreserveObjectReferences = true });
        using (var msPreserve = new MemoryStream())
        {
            await S.SerializeAsync(msPreserve, host, preserveDcOpts);
            byte[] preserveBytes = msPreserve.ToArray();
            string xmlPreserve = Encoding.UTF8.GetString(preserveBytes);
            XElement rootPreserve = XElement.Parse(xmlPreserve);
            rootPreserve.Element(XName.Get("FirstInt", "urn:dc:col"))!.Attribute(XName.Get("Id", DcSerializationNs)).ShouldNotBeNull();
            rootPreserve.Element(XName.Get("SecondInt", "urn:dc:col"))!.Attribute(XName.Get("Ref", DcSerializationNs)).ShouldNotBeNull();
            DcSharedFrozenDictHost copyPreserve = S.Deserialize<DcSharedFrozenDictHost>(xmlPreserve, preserveDcOpts)!;
            copyPreserve.SecondInt.ShouldBeSameAs(copyPreserve.FirstInt);
            copyPreserve.FirstInt![1].ShouldBe("one");
            copyPreserve.FirstInt[2].ShouldBe("two");

            using var asyncReadPreserve = new MemoryStream(preserveBytes);
            DcSharedFrozenDictHost asyncCopyPreserve = (await S.DeserializeAsync<DcSharedFrozenDictHost>(asyncReadPreserve, preserveDcOpts))!;
            asyncCopyPreserve.SecondInt.ShouldBeSameAs(asyncCopyPreserve.FirstInt);
            asyncCopyPreserve.FirstInt![1].ShouldBe("one");
            asyncCopyPreserve.FirstInt[2].ShouldBe("two");
        }

        // Serializing with concrete internal BCL FrozenDictionary runtime type (.GetType()) works cleanly
        FrozenDictionary<string, int> strMap = new Dictionary<string, int> { ["k"] = 7 }.ToFrozenDictionary();
        string concreteStrXml = S.Serialize(strMap, strMap.GetType(), defaultDcOpts);
        XElement concreteStrRoot = XElement.Parse(concreteStrXml);
        concreteStrRoot.Name.ShouldBe(XName.Get("ArrayOfKeyValueOfstringint", DcArraysNs));
        S.Deserialize<FrozenDictionary<string, int>>(concreteStrXml, defaultDcOpts)!["k"].ShouldBe(7);

        string concreteEmptyXml = S.Serialize(FrozenDictionary<string, int>.Empty, FrozenDictionary<string, int>.Empty.GetType(), defaultDcOpts);
        XElement.Parse(concreteEmptyXml).Name.ShouldBe(XName.Get("ArrayOfKeyValueOfstringint", DcArraysNs));
        S.Deserialize<FrozenDictionary<string, int>>(concreteEmptyXml, defaultDcOpts).ShouldBeSameAs(FrozenDictionary<string, int>.Empty);

        string concreteIntXml = S.Serialize(sharedIntMap, sharedIntMap.GetType(), defaultDcOpts);
        XElement.Parse(concreteIntXml).Name.ShouldBe(XName.Get("ArrayOfKeyValueOfintstring", DcArraysNs));

        // Deserializing directly into concrete internal BCL FrozenDictionary subclass fails closed with NotSupportedException
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Deserialize(concreteStrXml, strMap.GetType(), defaultDcOpts));

        // Non-new() concrete dictionary types fail cleanly with NotSupportedException (not raw ArgumentException)
        var readOnlyDict = new ReadOnlyDictionary<string, int>(new Dictionary<string, int> { ["a"] = 1 });
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Serialize(readOnlyDict, defaultDcOpts));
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
        root.Name.ShouldBe(XName.Get(expectedRootLocalName, expectedRootNs));
        root.Elements().ShouldNotBeEmpty();
        root.Elements().ShouldAllMatch(e => e.Name.ShouldBe(XName.Get(expectedItemLocalName, expectedItemNs)));
        T? copy = S.Deserialize<T>(xml, dcOptions);
        (copy is not null).ShouldBeTrue();
    }

    private static void AssertSetMembers<T>(FrozenSet<T> set, params T[] expected)
    {
        set.ShouldBeAssignableTo<FrozenSet<T>>();
        set.Count.ShouldBe(expected.Length);
        set.SetEquals(expected).ShouldBeTrue();
    }

    private static void AssertIntMap(FrozenDictionary<string, int> value)
    {
        value.ShouldBeAssignableTo<FrozenDictionary<string, int>>();
        NUnit.Framework.Assert.That(value.Keys.Order(StringComparer.Ordinal), Is.EqualTo(new[] { "a", "b" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        value["a"].ShouldBe(1);
        value["b"].ShouldBe(2);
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
