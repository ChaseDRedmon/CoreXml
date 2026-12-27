#pragma warning disable MA0002, MA0024 // Tests explicitly verify native BCL default comparer semantics.
using System.Collections.Immutable;
using System.Reflection;
using System.Text;
using CoreXml;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using System.Xml;
using System.Xml.Linq;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class ImmutableHashSetCollectionTests
{
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";
    private const string Wire = "<Envelope><Values><Item>3</Item><Item>1</Item><Item>3</Item></Values></Envelope>";
    private const string RootWire = "<ImmutableHashSet><Item>3</Item><Item>1</Item><Item>3</Item></ImmutableHashSet>";

    [Test]
    public void Exact_sets_use_default_membership_across_metadata_and_transports_without_order_promises()
    {
        var reflection = new ReflectionXmlTypeInfoResolver().GetTypeInfo(typeof(ImmutableHashSetEnvelope))!;
        var manual = new XmlTypeInfo<ImmutableHashSetEnvelope>("Envelope", static () => new(), reflection.Properties);
        foreach (var info in new XmlTypeInfo[] { reflection, manual, ImmutableHashSetDefaultContext.Default.ImmutableHashSetEnvelope, ImmutableHashSetMetadataContext.Default.ImmutableHashSetEnvelope })
        {
            var options = new XmlSerializerOptions();
            var first = S.Deserialize(Wire, options, info).ShouldBeOfType<ImmutableHashSetEnvelope>();
            Members(first.Values!, 1, 3);
            var second = S.Deserialize(Wire.AsSpan(), options, info).ShouldBeOfType<ImmutableHashSetEnvelope>();
            Members(second.Values!, 1, 3); second.Values.ShouldNotBeSameAs(first.Values);
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(Wire));
            Members(S.Deserialize(input, options, info).ShouldBeOfType<ImmutableHashSetEnvelope>().Values!, 1, 3); input.CanRead.ShouldBeTrue();
            Members(S.Deserialize(Encoding.UTF8.GetBytes(Wire).AsSpan(), options, info).ShouldBeOfType<ImmutableHashSetEnvelope>().Values!, 1, 3);
            XDocument.Parse(S.Serialize(first, options, info)).Root!.Element("Values")!.Elements("Item").Select(e => (int)e).Order().ShouldBe(new[] { 1, 3 });
            using var output = new MemoryStream(); S.Serialize(output, first, options, info); output.CanWrite.ShouldBeTrue();
            XDocument.Parse(Encoding.UTF8.GetString(output.ToArray())).Root!.Element("Values")!.Elements("Item").Count().ShouldBe(2);
        }
        Members(S.Deserialize<ImmutableHashSet<int>>(RootWire)!, 1, 3);
        Members(S.Deserialize(RootWire, typeof(ImmutableHashSet<int>)).ShouldBeOfType<ImmutableHashSet<int>>(), 1, 3);
        foreach (XmlSerializerContext context in new XmlSerializerContext[] { ImmutableHashSetDefaultContext.Default, ImmutableHashSetMetadataContext.Default })
        {
            Members(S.Deserialize<ImmutableHashSetEnvelope>(Wire, context)!.Values!, 1, 3);
            Members(S.Deserialize<ImmutableHashSetEnvelope>(Wire.AsSpan(), context)!.Values!, 1, 3);
            const string fixture = "<Envelope><Text><Item>a</Item><Item>A</Item><Item xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/><Item/><Item>a</Item></Text><Nullable><Item xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/><Item>4</Item><Item>4</Item></Nullable><Leaves><Item><N>7</N></Item></Leaves><Nested><Item><Item>8</Item><Item>8</Item></Item></Nested><ListPeer><Item>2</Item><Item>2</Item><Item>1</Item></ListPeer></Envelope>";
            var value = S.Deserialize<ImmutableHashSetEnvelope>(fixture, context)!;
            Members(value.Text!, "a", "A", null, ""); Members(value.Nullable!, null, 4);
            (value.Leaves!).ShouldHaveSingleItem().N.ShouldBe(7); Members((value.Nested!).ShouldHaveSingleItem(), 8);
            value.ListPeer!.ToArray().ShouldBe(new[] { 2, 2, 1 });
            context.GetTypeInfo(typeof(ImmutableHashSetLeaf)).ShouldNotBeNull();
            var bytes = S.SerializeToUtf8Bytes(value, context);
            var copy = S.Deserialize<ImmutableHashSetEnvelope>(bytes.AsSpan(), context)!;
            Members(copy.Text!, "a", "A", null, ""); copy.ListPeer!.ToArray().ShouldBe(new[] { 2, 2, 1 });
        }
        Members(S.Deserialize<ImmutableHashSetEnvelope>("<Envelope/>")!.Values!, 42);
        foreach (string empty in new[] { "<Values/>", "<Values></Values>" })
            (S.Deserialize<ImmutableHashSetEnvelope>("<Envelope>" + empty + "</Envelope>")!.Values!).ShouldBeEmpty();
        S.Deserialize<ImmutableHashSetEnvelope>($"<Envelope><Values xmlns:i='{Xsi}' i:nil='true'/></Envelope>")!.Values.ShouldBeNull();
        foreach (string empty in new[] { "<ImmutableHashSet/>", "<ImmutableHashSet></ImmutableHashSet>" }) (S.Deserialize<ImmutableHashSet<int>>(empty)!).ShouldBeEmpty();
        S.Deserialize<ImmutableHashSet<int>>($"<ImmutableHashSet xmlns:i='{Xsi}' i:nil='true'/>").ShouldBeNull();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<ImmutableHashSet<int>>($"<ImmutableHashSet xmlns:i='{Xsi}'><Item i:nil='true'/></ImmutableHashSet>"));
        var source = ImmutableHashSet.Create(1, 3); var changed = source.Add(9); Members(source, 1, 3); Members(changed, 1, 3, 9);
        ((ICollection<int>)source).IsReadOnly.ShouldBeTrue(); ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => ((ICollection<int>)source).Add(9));
        var insensitive = ImmutableHashSet.Create(StringComparer.OrdinalIgnoreCase, "A");
        var defaultCopy = S.Deserialize<ImmutableHashSet<string>>(S.Serialize(insensitive))!;
        defaultCopy.KeyComparer.ShouldBeSameAs(EqualityComparer<string>.Default);
        var inspect = typeof(S).Assembly.GetType("CoreXml.CollectionShape", true)!.GetMethod("Inspect", BindingFlags.NonPublic | BindingFlags.Static)!;
        foreach (Type item in new[] { typeof(int), typeof(string), typeof(int?), typeof(ImmutableHashSetLeaf), typeof(ImmutableHashSet<int>) })
        {
            var shape = inspect.Invoke(null, [typeof(ImmutableHashSet<>).MakeGenericType(item)])!;
            var create = (Func<object>)shape.GetType().GetProperty("Create", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(shape)!;
            var complete = (Func<object, object>)shape.GetType().GetProperty("Complete", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(shape)!;
            var a = create(); a.ShouldBeOfType(typeof(List<>).MakeGenericType(item)); create().ShouldNotBeSameAs(a);
            complete(a).ShouldBeOfType(typeof(ImmutableHashSet<>).MakeGenericType(item));
        }
        var shared = new XmlSerializerOptions(); shared.MakeReadOnly(); var sets = new ImmutableHashSet<int>[12];
        Parallel.For(0, sets.Length, i => sets[i] = S.Deserialize<ImmutableHashSet<int>>($"<ImmutableHashSet><Item>{i}</Item><Item>{i}</Item></ImmutableHashSet>", shared)!);
        for (int i = 0; i < sets.Length; i++) Members(sets[i], i);
        sets.Distinct(ReferenceEqualityComparer.Instance).Count().ShouldBe(sets.Length);
    }

    [Test]
    public void Factory_defers_hashing_until_all_children_complete_and_preserves_failures_and_ownership()
    {
        foreach (string failure in new[] { "none", "hash", "equality" })
        {
            var converter = new TokenConverter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter);
            var primary = new InvalidOperationException(failure); int hashes = 0, equals = 0;
            converter.Hash = () => { converter.Reads.ShouldBe(3); hashes++; if (string.Equals(failure, "hash", StringComparison.Ordinal)) throw primary; };
            converter.Equal = () => { converter.Reads.ShouldBe(3); equals++; if (string.Equals(failure, "equality", StringComparison.Ordinal)) throw primary; };
            int assignments = 0;
            var info = new XmlTypeInfo<TokenEnvelope>("Tokens", static () => new(), [new XmlPropertyInfo("Values", typeof(ImmutableHashSet<Token>), o => ((TokenEnvelope)o).Values, (o, v) => { assignments++; ((TokenEnvelope)o).Values = (ImmutableHashSet<Token>)v!; })]);
            const string xml = "<Tokens><Values><Item>1:first</Item><Item>1:duplicate</Item><Item>2:second</Item></Values></Tokens>";
            if (string.Equals(failure, "none", StringComparison.Ordinal))
            {
                var value = S.Deserialize(xml, options, info)!;
                assignments.ShouldBe(1); value.Values!.Count.ShouldBe(2); (hashes > 0).ShouldBeTrue(); (equals > 0).ShouldBeTrue();
                value.Values.TryGetValue(new Token(1, "probe"), out var retained).ShouldBeTrue(); retained.ShouldBeSameAs(converter.Tokens[0]);
                retained!.Text = "mutated"; S.Serialize(value.Values, options).ShouldContain("mutated",Shouldly.Case.Sensitive);
                converter.Reads = 0; assignments = 0;
                ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(xml + "<extra/>", options, info));
                converter.Reads.ShouldBe(3); assignments.ShouldBe(1); // Completed child is not rolled back.
            }
            else
            {
                TestRecord.Exception(() => S.Deserialize(xml, options, info)).ShouldBeSameAs(primary);
                converter.Reads.ShouldBe(3); assignments.ShouldBe(0);
            }
        }
        var partial = new TokenConverter(); int hashesBefore = 0;
        partial.Hash = () => hashesBefore++;
        var partialOptions = new XmlSerializerOptions(); partialOptions.Converters.Add(partial);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<ImmutableHashSet<Token>>("<ImmutableHashSet><Item>1:a</Item><Item>2:b</Item>", partialOptions));
        partial.Reads.ShouldBe(2); hashesBefore.ShouldBe(0);
        var opaque = new WholeConverter(); var opaqueOptions = new XmlSerializerOptions(); opaqueOptions.Converters.Add(opaque);
        Members(S.Deserialize<ImmutableHashSet<int>>("<ImmutableHashSet>opaque</ImmutableHashSet>", opaqueOptions)!, 99);
        S.Serialize(ImmutableHashSet.Create(1), opaqueOptions).ShouldBe("<ImmutableHashSet>opaque</ImmutableHashSet>");
        S.Deserialize<ImmutableHashSet<int>>($"<ImmutableHashSet xmlns:i='{Xsi}' i:nil='true'/>", opaqueOptions).ShouldBeNull();
        opaque.Reads.ShouldBe(1); opaque.Writes.ShouldBe(1);
        var getter = new GetterOnly();
        var getterInfo = new XmlTypeInfo<GetterOnly>("GetterOnly", () => getter, [new XmlPropertyInfo("Values", typeof(ImmutableHashSet<int>), o => ((GetterOnly)o).Values, null)]);
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => S.Deserialize("<GetterOnly><Values><Item>1</Item></Values></GetterOnly>", new XmlSerializerOptions(), getterInfo));
        Members(getter.Values, 42);
        Members(S.Deserialize<ImmutableHashSet<int>>(RootWire, new XmlSerializerOptions { MaxCharactersInDocument = RootWire.Length })!, 1, 3);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<ImmutableHashSet<int>>(RootWire, new XmlSerializerOptions { MaxCharactersInDocument = RootWire.Length - 1 }));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<ImmutableHashSet<ImmutableHashSet<int>>>("<ImmutableHashSet><Item><Item>1</Item></Item></ImmutableHashSet>", new XmlSerializerOptions { MaxDepth = 2 }));
        foreach (string bad in new[] { "<ImmutableHashSet xmlns='urn:wrong'/>", "<ImmutableHashSet bad='1'/>", "<ImmutableHashSet><x:Item xmlns:x='urn:wrong'>1</x:Item></ImmutableHashSet>", "<ImmutableHashSet><Item>&#0;</Item></ImmutableHashSet>", RootWire + "<extra/>" })
        {
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(bad));
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<ImmutableHashSet<int>>(input, new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow })); input.CanRead.ShouldBeTrue();
        }
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => S.Deserialize<ImmutableHashSet<int>>("<ImmutableHashSet><Item>bad</Item></ImmutableHashSet>"));
        const string dtd = "<!DOCTYPE ImmutableHashSet [<!ENTITY e '3'>]><ImmutableHashSet><Item>&e;</Item></ImmutableHashSet>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<ImmutableHashSet<int>>(dtd));
        Members(S.Deserialize<ImmutableHashSet<int>>(dtd, new XmlSerializerOptions { AllowDtd = true })!, 3);
        foreach (string external in new[] { "<!DOCTYPE ImmutableHashSet SYSTEM 'urn:blocked'><ImmutableHashSet/>", "<!DOCTYPE ImmutableHashSet [<!ENTITY e SYSTEM 'urn:blocked'>]><ImmutableHashSet><Item>&e;</Item></ImmutableHashSet>" })
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<ImmutableHashSet<int>>(external, new XmlSerializerOptions { AllowDtd = true })).ToString().ShouldContain("External XML entities and DTDs are not permitted.",Shouldly.Case.Sensitive);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<ImmutableHashSet<string>>("<!DOCTYPE ImmutableHashSet [<!ENTITY e 'abc'>]><ImmutableHashSet><Item>&e;</Item></ImmutableHashSet>", new XmlSerializerOptions { AllowDtd = true, MaxCharactersFromEntities = 2 }));
    }

    private static void Members<T>(ImmutableHashSet<T> set, params T[] expected) { set.ShouldBeOfType<ImmutableHashSet<T>>(); set.Count.ShouldBe(expected.Length); set.SetEquals(expected).ShouldBeTrue(); }
    private sealed class GetterOnly { public ImmutableHashSet<int> Values { get; } = ImmutableHashSet.Create(42); }
    private sealed class TokenEnvelope { public ImmutableHashSet<Token>? Values { get; set; } }
    private sealed class Token(int id, string text) : IEquatable<Token>
    {
        internal string Text = text;
        internal Action? Hash, Equal;
        public bool Equals(Token? other) { Equal?.Invoke(); return other is not null && id == other.Id; }
        private int Id => id;
        public override bool Equals(object? other) => other is Token token && Equals(token);
        public override int GetHashCode() { Hash?.Invoke(); return 0; }
    }
    private sealed class TokenConverter : XmlConverter<Token>
    {
        internal int Reads; internal Action? Hash, Equal; internal readonly List<Token> Tokens = [];
        public override Token Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options)
        {
            Reads++; var parts = reader.ReadElementContentAsString().Split(':');
            var token = new Token(int.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture), parts[1]) { Hash = Hash, Equal = Equal }; Tokens.Add(token); return token;
        }
        public override void Write(global::CoreXml.CoreXmlWriter writer, Token value, XmlSerializerOptions options) => writer.WriteString(value.Text);
    }
    private sealed class WholeConverter : XmlConverter<ImmutableHashSet<int>>
    {
        internal int Reads, Writes;
        public override ImmutableHashSet<int> Read(global::CoreXml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; reader.ReadElementContentAsString().ShouldBe("opaque"); return ImmutableHashSet.Create(99); }
        public override void Write(global::CoreXml.CoreXmlWriter writer, ImmutableHashSet<int> value, XmlSerializerOptions options) { Writes++; writer.WriteString("opaque"); }
    }
}

[XmlRoot("Envelope")]
public sealed class ImmutableHashSetEnvelope
{
    public ImmutableHashSet<int>? Values { get; set; } = ImmutableHashSet.Create(42);
    public ImmutableHashSet<string?>? Text { get; set; }
    public ImmutableHashSet<int?>? Nullable { get; set; }
    public ImmutableHashSet<ImmutableHashSetLeaf>? Leaves { get; set; }
    public ImmutableHashSet<ImmutableHashSet<int>>? Nested { get; set; }
    public ImmutableList<int>? ListPeer { get; set; }
}
public sealed class ImmutableHashSetLeaf { public int N { get; set; } }
[XmlSerializable(typeof(ImmutableHashSetEnvelope))]
public partial class ImmutableHashSetDefaultContext : XmlSerializerContext;
[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)]
[XmlSerializable(typeof(ImmutableHashSetEnvelope))]
public partial class ImmutableHashSetMetadataContext : XmlSerializerContext;
