#pragma warning disable MA0002, MA0024 // Tests explicitly verify native BCL default comparer semantics.
using System.Collections.Immutable;
using System.Reflection;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using System.Xml;
using System.Xml.Linq;
using Xunit;
using S = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class ImmutableHashSetCollectionTests
{
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";
    private const string Wire = "<Envelope><Values><Item>3</Item><Item>1</Item><Item>3</Item></Values></Envelope>";
    private const string RootWire = "<ImmutableHashSet><Item>3</Item><Item>1</Item><Item>3</Item></ImmutableHashSet>";

    [Fact]
    public void Exact_sets_use_default_membership_across_metadata_and_transports_without_order_promises()
    {
        var reflection = new ReflectionXmlTypeInfoResolver().GetTypeInfo(typeof(ImmutableHashSetEnvelope))!;
        var manual = new XmlTypeInfo<ImmutableHashSetEnvelope>("Envelope", static () => new(), reflection.Properties);
        foreach (var info in new XmlTypeInfo[] { reflection, manual, ImmutableHashSetDefaultContext.Default.ImmutableHashSetEnvelope, ImmutableHashSetMetadataContext.Default.ImmutableHashSetEnvelope })
        {
            var options = new XmlSerializerOptions();
            var first = Assert.IsType<ImmutableHashSetEnvelope>(S.Deserialize(Wire, options, info));
            Members(first.Values!, 1, 3);
            var second = Assert.IsType<ImmutableHashSetEnvelope>(S.Deserialize(Wire.AsSpan(), options, info));
            Members(second.Values!, 1, 3); Assert.NotSame(first.Values, second.Values);
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(Wire));
            Members(Assert.IsType<ImmutableHashSetEnvelope>(S.Deserialize(input, options, info)).Values!, 1, 3); Assert.True(input.CanRead);
            Members(Assert.IsType<ImmutableHashSetEnvelope>(S.Deserialize(Encoding.UTF8.GetBytes(Wire).AsSpan(), options, info)).Values!, 1, 3);
            Assert.Equal(new[] { 1, 3 }, XDocument.Parse(S.Serialize(first, options, info)).Root!.Element("Values")!.Elements("Item").Select(e => (int)e).Order());
            using var output = new MemoryStream(); S.Serialize(output, first, options, info); Assert.True(output.CanWrite);
            Assert.Equal(2, XDocument.Parse(Encoding.UTF8.GetString(output.ToArray())).Root!.Element("Values")!.Elements("Item").Count());
        }
        Members(S.Deserialize<ImmutableHashSet<int>>(RootWire)!, 1, 3);
        Members(Assert.IsType<ImmutableHashSet<int>>(S.Deserialize(RootWire, typeof(ImmutableHashSet<int>))), 1, 3);
        foreach (XmlSerializerContext context in new XmlSerializerContext[] { ImmutableHashSetDefaultContext.Default, ImmutableHashSetMetadataContext.Default })
        {
            Members(S.Deserialize<ImmutableHashSetEnvelope>(Wire, context)!.Values!, 1, 3);
            Members(S.Deserialize<ImmutableHashSetEnvelope>(Wire.AsSpan(), context)!.Values!, 1, 3);
            const string fixture = "<Envelope><Text><Item>a</Item><Item>A</Item><Item xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/><Item/><Item>a</Item></Text><Nullable><Item xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/><Item>4</Item><Item>4</Item></Nullable><Leaves><Item><N>7</N></Item></Leaves><Nested><Item><Item>8</Item><Item>8</Item></Item></Nested><ListPeer><Item>2</Item><Item>2</Item><Item>1</Item></ListPeer></Envelope>";
            var value = S.Deserialize<ImmutableHashSetEnvelope>(fixture, context)!;
            Members(value.Text!, "a", "A", null, ""); Members(value.Nullable!, null, 4);
            Assert.Equal(7, Assert.Single(value.Leaves!).N); Members(Assert.Single(value.Nested!), 8);
            Assert.Equal(new[] { 2, 2, 1 }, value.ListPeer!.ToArray());
            Assert.NotNull(context.GetTypeInfo(typeof(ImmutableHashSetLeaf)));
            var bytes = S.SerializeToUtf8Bytes(value, context);
            var copy = S.Deserialize<ImmutableHashSetEnvelope>(bytes.AsSpan(), context)!;
            Members(copy.Text!, "a", "A", null, ""); Assert.Equal(new[] { 2, 2, 1 }, copy.ListPeer!.ToArray());
        }
        Members(S.Deserialize<ImmutableHashSetEnvelope>("<Envelope/>")!.Values!, 42);
        foreach (string empty in new[] { "<Values/>", "<Values></Values>" })
            Assert.Empty(S.Deserialize<ImmutableHashSetEnvelope>("<Envelope>" + empty + "</Envelope>")!.Values!);
        Assert.Null(S.Deserialize<ImmutableHashSetEnvelope>($"<Envelope><Values xmlns:i='{Xsi}' i:nil='true'/></Envelope>")!.Values);
        foreach (string empty in new[] { "<ImmutableHashSet/>", "<ImmutableHashSet></ImmutableHashSet>" }) Assert.Empty(S.Deserialize<ImmutableHashSet<int>>(empty)!);
        Assert.Null(S.Deserialize<ImmutableHashSet<int>>($"<ImmutableHashSet xmlns:i='{Xsi}' i:nil='true'/>"));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<ImmutableHashSet<int>>($"<ImmutableHashSet xmlns:i='{Xsi}'><Item i:nil='true'/></ImmutableHashSet>"));
        var source = ImmutableHashSet.Create(1, 3); var changed = source.Add(9); Members(source, 1, 3); Members(changed, 1, 3, 9);
        Assert.True(((ICollection<int>)source).IsReadOnly); Assert.Throws<NotSupportedException>(() => ((ICollection<int>)source).Add(9));
        var insensitive = ImmutableHashSet.Create(StringComparer.OrdinalIgnoreCase, "A");
        var defaultCopy = S.Deserialize<ImmutableHashSet<string>>(S.Serialize(insensitive))!;
        Assert.Same(EqualityComparer<string>.Default, defaultCopy.KeyComparer);
        var inspect = typeof(S).Assembly.GetType("System.Text.Xml.CollectionShape", true)!.GetMethod("Inspect", BindingFlags.NonPublic | BindingFlags.Static)!;
        foreach (Type item in new[] { typeof(int), typeof(string), typeof(int?), typeof(ImmutableHashSetLeaf), typeof(ImmutableHashSet<int>) })
        {
            var shape = inspect.Invoke(null, [typeof(ImmutableHashSet<>).MakeGenericType(item)])!;
            var create = (Func<object>)shape.GetType().GetProperty("Create", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(shape)!;
            var complete = (Func<object, object>)shape.GetType().GetProperty("Complete", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(shape)!;
            var a = create(); Assert.IsType(typeof(List<>).MakeGenericType(item), a); Assert.NotSame(a, create());
            Assert.IsType(typeof(ImmutableHashSet<>).MakeGenericType(item), complete(a));
        }
        var shared = new XmlSerializerOptions(); shared.MakeReadOnly(); var sets = new ImmutableHashSet<int>[12];
        Parallel.For(0, sets.Length, i => sets[i] = S.Deserialize<ImmutableHashSet<int>>($"<ImmutableHashSet><Item>{i}</Item><Item>{i}</Item></ImmutableHashSet>", shared)!);
        for (int i = 0; i < sets.Length; i++) Members(sets[i], i);
        Assert.Equal(sets.Length, sets.Distinct(ReferenceEqualityComparer.Instance).Count());
    }

    [Fact]
    public void Factory_defers_hashing_until_all_children_complete_and_preserves_failures_and_ownership()
    {
        foreach (string failure in new[] { "none", "hash", "equality" })
        {
            var converter = new TokenConverter(); var options = new XmlSerializerOptions(); options.Converters.Add(converter);
            var primary = new InvalidOperationException(failure); int hashes = 0, equals = 0;
            converter.Hash = () => { Assert.Equal(3, converter.Reads); hashes++; if (string.Equals(failure, "hash", StringComparison.Ordinal)) throw primary; };
            converter.Equal = () => { Assert.Equal(3, converter.Reads); equals++; if (string.Equals(failure, "equality", StringComparison.Ordinal)) throw primary; };
            int assignments = 0;
            var info = new XmlTypeInfo<TokenEnvelope>("Tokens", static () => new(), [new XmlPropertyInfo("Values", typeof(ImmutableHashSet<Token>), o => ((TokenEnvelope)o).Values, (o, v) => { assignments++; ((TokenEnvelope)o).Values = (ImmutableHashSet<Token>)v!; })]);
            const string xml = "<Tokens><Values><Item>1:first</Item><Item>1:duplicate</Item><Item>2:second</Item></Values></Tokens>";
            if (string.Equals(failure, "none", StringComparison.Ordinal))
            {
                var value = S.Deserialize(xml, options, info)!;
                Assert.Equal(1, assignments); Assert.Equal(2, value.Values!.Count); Assert.True(hashes > 0); Assert.True(equals > 0);
                Assert.True(value.Values.TryGetValue(new Token(1, "probe"), out var retained)); Assert.Same(converter.Tokens[0], retained);
                retained!.Text = "mutated"; Assert.Contains("mutated", S.Serialize(value.Values, options));
                converter.Reads = 0; assignments = 0;
                Assert.Throws<XmlProcessingException>(() => S.Deserialize(xml + "<extra/>", options, info));
                Assert.Equal(3, converter.Reads); Assert.Equal(1, assignments); // Completed child is not rolled back.
            }
            else
            {
                Assert.Same(primary, Xunit.Record.Exception(() => S.Deserialize(xml, options, info)));
                Assert.Equal(3, converter.Reads); Assert.Equal(0, assignments);
            }
        }
        var partial = new TokenConverter(); int hashesBefore = 0;
        partial.Hash = () => hashesBefore++;
        var partialOptions = new XmlSerializerOptions(); partialOptions.Converters.Add(partial);
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<ImmutableHashSet<Token>>("<ImmutableHashSet><Item>1:a</Item><Item>2:b</Item>", partialOptions));
        Assert.Equal(2, partial.Reads); Assert.Equal(0, hashesBefore);
        var opaque = new WholeConverter(); var opaqueOptions = new XmlSerializerOptions(); opaqueOptions.Converters.Add(opaque);
        Members(S.Deserialize<ImmutableHashSet<int>>("<ImmutableHashSet>opaque</ImmutableHashSet>", opaqueOptions)!, 99);
        Assert.Equal("<ImmutableHashSet>opaque</ImmutableHashSet>", S.Serialize(ImmutableHashSet.Create(1), opaqueOptions));
        Assert.Null(S.Deserialize<ImmutableHashSet<int>>($"<ImmutableHashSet xmlns:i='{Xsi}' i:nil='true'/>", opaqueOptions));
        Assert.Equal(1, opaque.Reads); Assert.Equal(1, opaque.Writes);
        var getter = new GetterOnly();
        var getterInfo = new XmlTypeInfo<GetterOnly>("GetterOnly", () => getter, [new XmlPropertyInfo("Values", typeof(ImmutableHashSet<int>), o => ((GetterOnly)o).Values, null)]);
        Assert.Throws<NotSupportedException>(() => S.Deserialize("<GetterOnly><Values><Item>1</Item></Values></GetterOnly>", new XmlSerializerOptions(), getterInfo));
        Members(getter.Values, 42);
        Members(S.Deserialize<ImmutableHashSet<int>>(RootWire, new XmlSerializerOptions { MaxCharactersInDocument = RootWire.Length })!, 1, 3);
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<ImmutableHashSet<int>>(RootWire, new XmlSerializerOptions { MaxCharactersInDocument = RootWire.Length - 1 }));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<ImmutableHashSet<ImmutableHashSet<int>>>("<ImmutableHashSet><Item><Item>1</Item></Item></ImmutableHashSet>", new XmlSerializerOptions { MaxDepth = 2 }));
        foreach (string bad in new[] { "<ImmutableHashSet xmlns='urn:wrong'/>", "<ImmutableHashSet bad='1'/>", "<ImmutableHashSet><x:Item xmlns:x='urn:wrong'>1</x:Item></ImmutableHashSet>", "<ImmutableHashSet><Item>&#0;</Item></ImmutableHashSet>", RootWire + "<extra/>" })
        {
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(bad));
            Assert.Throws<XmlProcessingException>(() => S.Deserialize<ImmutableHashSet<int>>(input, new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow })); Assert.True(input.CanRead);
        }
        Assert.Throws<FormatException>(() => S.Deserialize<ImmutableHashSet<int>>("<ImmutableHashSet><Item>bad</Item></ImmutableHashSet>"));
        const string dtd = "<!DOCTYPE ImmutableHashSet [<!ENTITY e '3'>]><ImmutableHashSet><Item>&e;</Item></ImmutableHashSet>";
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<ImmutableHashSet<int>>(dtd));
        Members(S.Deserialize<ImmutableHashSet<int>>(dtd, new XmlSerializerOptions { AllowDtd = true })!, 3);
        foreach (string external in new[] { "<!DOCTYPE ImmutableHashSet SYSTEM 'urn:blocked'><ImmutableHashSet/>", "<!DOCTYPE ImmutableHashSet [<!ENTITY e SYSTEM 'urn:blocked'>]><ImmutableHashSet><Item>&e;</Item></ImmutableHashSet>" })
            Assert.Contains("External XML entities and DTDs are not permitted.", Assert.Throws<XmlProcessingException>(() => S.Deserialize<ImmutableHashSet<int>>(external, new XmlSerializerOptions { AllowDtd = true })).ToString());
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<ImmutableHashSet<string>>("<!DOCTYPE ImmutableHashSet [<!ENTITY e 'abc'>]><ImmutableHashSet><Item>&e;</Item></ImmutableHashSet>", new XmlSerializerOptions { AllowDtd = true, MaxCharactersFromEntities = 2 }));
    }

    private static void Members<T>(ImmutableHashSet<T> set, params T[] expected) { Assert.IsType<ImmutableHashSet<T>>(set); Assert.Equal(expected.Length, set.Count); Assert.True(set.SetEquals(expected)); }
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
        public override Token Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options)
        {
            Reads++; var parts = reader.ReadElementContentAsString().Split(':');
            var token = new Token(int.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture), parts[1]) { Hash = Hash, Equal = Equal }; Tokens.Add(token); return token;
        }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, Token value, XmlSerializerOptions options) => writer.WriteString(value.Text);
    }
    private sealed class WholeConverter : XmlConverter<ImmutableHashSet<int>>
    {
        internal int Reads, Writes;
        public override ImmutableHashSet<int> Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; Assert.Equal("opaque", reader.ReadElementContentAsString()); return ImmutableHashSet.Create(99); }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, ImmutableHashSet<int> value, XmlSerializerOptions options) { Writes++; writer.WriteString("opaque"); }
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
