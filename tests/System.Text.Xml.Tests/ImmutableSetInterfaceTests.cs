#pragma warning disable MA0002, MA0024 // Tests explicitly verify native BCL default comparer semantics.
using System.Collections;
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

public sealed class ImmutableSetInterfaceTests
{
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";
    private const string Wire = "<Envelope><Values><Item>3</Item><Item>1</Item><Item>3</Item></Values></Envelope>";
    private const string RootWire = "<IImmutableSet><Item>3</Item><Item>1</Item><Item>3</Item></IImmutableSet>";

    [Fact]
    public void Exact_sets_use_default_membership_across_metadata_and_transports_without_order_promises()
    {
        var builtin = new XmlSerializerOptions { TypeInfoResolver = new RejectResolver() };
        Members(S.Deserialize<IImmutableSet<int>>(RootWire, builtin)!, 1, 3);
        var rootInfo = new XmlTypeInfo<IImmutableSet<int>>("IImmutableSet", () => throw new InvalidOperationException("collection object factory must not run"), []);
        Members(S.Deserialize(RootWire, builtin, rootInfo)!, 1, 3);
        Assert.Equal("IImmutableSet", XElement.Parse(S.Serialize<IImmutableSet<int>>(ImmutableHashSet.Create(1), builtin)).Name.LocalName);
        Assert.False(typeof(IImmutableSet<object>).IsAssignableFrom(typeof(IImmutableSet<string>)));
        Assert.Throws<NotSupportedException>(() => new XmlTypeInfo(typeof(IImmutableSet<int>), "IImmutableSet", null, [], "", null, null, _ => { }, null));
        var reflection = new ReflectionXmlTypeInfoResolver().GetTypeInfo(typeof(ImmutableSetInterfaceEnvelope))!;
        var manual = new XmlTypeInfo<ImmutableSetInterfaceEnvelope>("Envelope", static () => new(), reflection.Properties);
        foreach (var info in new XmlTypeInfo[] { reflection, manual, ImmutableSetInterfaceDefaultContext.Default.ImmutableSetInterfaceEnvelope, ImmutableSetInterfaceMetadataContext.Default.ImmutableSetInterfaceEnvelope })
        {
            var options = new XmlSerializerOptions();
            var first = Assert.IsType<ImmutableSetInterfaceEnvelope>(S.Deserialize(Wire, options, info));
            Members(first.Values!, 1, 3);
            var second = Assert.IsType<ImmutableSetInterfaceEnvelope>(S.Deserialize(Wire.AsSpan(), options, info));
            Members(second.Values!, 1, 3); Assert.NotSame(first.Values, second.Values);
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(Wire));
            Members(Assert.IsType<ImmutableSetInterfaceEnvelope>(S.Deserialize(input, options, info)).Values!, 1, 3); Assert.True(input.CanRead);
            Members(Assert.IsType<ImmutableSetInterfaceEnvelope>(S.Deserialize(Encoding.UTF8.GetBytes(Wire).AsSpan(), options, info)).Values!, 1, 3);
            Assert.Equal(new[] { 1, 3 }, XDocument.Parse(S.Serialize(first, options, info)).Root!.Element("Values")!.Elements("Item").Select(e => (int)e).Order());
            using var output = new MemoryStream(); S.Serialize(output, first, options, info); Assert.True(output.CanWrite);
            Assert.Equal(2, XDocument.Parse(Encoding.UTF8.GetString(output.ToArray())).Root!.Element("Values")!.Elements("Item").Count());
        }
        Members(S.Deserialize<IImmutableSet<int>>(RootWire)!, 1, 3);
        Members(Assert.IsType<ImmutableHashSet<int>>(S.Deserialize(RootWire, typeof(IImmutableSet<int>))), 1, 3);
        foreach (XmlSerializerContext context in new XmlSerializerContext[] { ImmutableSetInterfaceDefaultContext.Default, ImmutableSetInterfaceMetadataContext.Default })
        {
            Members(S.Deserialize<ImmutableSetInterfaceEnvelope>(Wire, context)!.Values!, 1, 3);
            Members(S.Deserialize<ImmutableSetInterfaceEnvelope>(Wire.AsSpan(), context)!.Values!, 1, 3);
            const string fixture = "<Envelope><Text><Item>a</Item><Item>A</Item><Item xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/><Item/><Item>a</Item></Text><Nullable><Item xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/><Item>4</Item><Item>4</Item></Nullable><Leaves><Item><N>7</N></Item></Leaves><Nested><Item><Item>8</Item><Item>8</Item></Item><Item><Item>8</Item></Item></Nested><ListPeer><Item>2</Item><Item>2</Item><Item>1</Item></ListPeer></Envelope>";
            var value = S.Deserialize<ImmutableSetInterfaceEnvelope>(fixture, context)!;
            Members(value.Text!, "a", "A", null, ""); Members(value.Nullable!, null, 4);
            Assert.Equal(7, Assert.Single(value.Leaves!).N); Assert.Single(value.Leaves!).N = 11; Assert.Equal(11, Assert.Single(value.Leaves!).N); Assert.Equal(2, value.Nested!.Count); Assert.All(value.Nested!, inner => Members(inner, 8));
            Assert.Equal(new[] { 2, 2, 1 }, value.ListPeer!.ToArray());
            Assert.NotNull(context.GetTypeInfo(typeof(ImmutableSetInterfaceLeaf)));
            var bytes = S.SerializeToUtf8Bytes(value, context);
            var copy = S.Deserialize<ImmutableSetInterfaceEnvelope>(bytes.AsSpan(), context)!;
            Members(copy.Text!, "a", "A", null, ""); Assert.Equal(new[] { 2, 2, 1 }, copy.ListPeer!.ToArray());
        }
        Members(S.Deserialize<ImmutableSetInterfaceEnvelope>("<Envelope/>")!.Values!, 42);
        foreach (string empty in new[] { "<Values/>", "<Values></Values>" })
            Assert.Empty(S.Deserialize<ImmutableSetInterfaceEnvelope>("<Envelope>" + empty + "</Envelope>")!.Values!);
        Assert.Null(S.Deserialize<ImmutableSetInterfaceEnvelope>($"<Envelope><Values xmlns:i='{Xsi}' i:nil='true'/></Envelope>")!.Values);
        foreach (string empty in new[] { "<IImmutableSet/>", "<IImmutableSet></IImmutableSet>" }) Assert.Same(ImmutableHashSet<int>.Empty, S.Deserialize<IImmutableSet<int>>(empty)!);
        Assert.Null(S.Deserialize<IImmutableSet<int>>($"<IImmutableSet xmlns:i='{Xsi}' i:nil='true'/>"));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<IImmutableSet<int>>($"<IImmutableSet xmlns:i='{Xsi}'><Item i:nil='true'/></IImmutableSet>"));
        var source = ImmutableHashSet.Create(1, 3); var changed = source.Add(9); Members(source, 1, 3); Members(changed, 1, 3, 9);
        Assert.True(((ICollection<int>)source).IsReadOnly); Assert.Throws<NotSupportedException>(() => ((ICollection<int>)source).Add(9));
        var insensitive = ImmutableHashSet.Create(StringComparer.OrdinalIgnoreCase, "A");
        var defaultCopy = S.Deserialize<IImmutableSet<string>>(S.Serialize<IImmutableSet<string>>(insensitive))!;
        Assert.Same(EqualityComparer<string>.Default, Assert.IsType<ImmutableHashSet<string>>(defaultCopy).KeyComparer);
        var inspect = typeof(S).Assembly.GetType("System.Text.Xml.CollectionShape", true)!.GetMethod("Inspect", BindingFlags.NonPublic | BindingFlags.Static)!;
        foreach (Type item in new[] { typeof(int), typeof(string), typeof(int?), typeof(ImmutableSetInterfaceLeaf), typeof(IImmutableSet<int>) })
        {
            var shape = inspect.Invoke(null, [typeof(IImmutableSet<>).MakeGenericType(item)])!;
            var create = (Func<object>)shape.GetType().GetProperty("Create", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(shape)!;
            var complete = (Func<object, object>)shape.GetType().GetProperty("Complete", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(shape)!;
            var a = create(); Assert.IsType(typeof(List<>).MakeGenericType(item), a); Assert.NotSame(a, create());
            Assert.IsType(typeof(ImmutableHashSet<>).MakeGenericType(item), complete(a));
        }
        var shared = new XmlSerializerOptions(); shared.MakeReadOnly(); var sets = new IImmutableSet<int>[12];
        Parallel.For(0, sets.Length, i => sets[i] = S.Deserialize<IImmutableSet<int>>($"<IImmutableSet><Item>{i}</Item><Item>{i}</Item></IImmutableSet>", shared)!);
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
            var info = new XmlTypeInfo<TokenEnvelope>("Tokens", static () => new(), [new XmlPropertyInfo("Values", typeof(IImmutableSet<Token>), o => ((TokenEnvelope)o).Values, (o, v) => { assignments++; ((TokenEnvelope)o).Values = (IImmutableSet<Token>)v!; })]);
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
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<IImmutableSet<Token>>("<IImmutableSet><Item>1:a</Item><Item>2:b</Item>", partialOptions));
        Assert.Equal(2, partial.Reads); Assert.Equal(0, hashesBefore);
        var malformed = new TokenConverter(); int malformedHashes = 0; malformed.Hash = () => malformedHashes++;
        var malformedOptions = new XmlSerializerOptions(); malformedOptions.Converters.Add(malformed);
        Assert.Same(malformed.Failure, Assert.Throws<InvalidOperationException>(() => S.Deserialize<IImmutableSet<Token>>("<IImmutableSet><Item>1:first</Item><Item>1:bad</Item></IImmutableSet>", malformedOptions)));
        Assert.Equal(2, malformed.Reads); Assert.Equal(0, malformedHashes);
        var opaque = new WholeConverter(); var opaqueOptions = new XmlSerializerOptions(); opaqueOptions.Converters.Add(opaque);
        Members(S.Deserialize<IImmutableSet<int>>("<IImmutableSet>opaque</IImmutableSet>", opaqueOptions)!, 99);
        Assert.Equal("<IImmutableSet>opaque</IImmutableSet>", S.Serialize<IImmutableSet<int>>(ImmutableHashSet.Create(1), opaqueOptions));
        Assert.Null(S.Deserialize<IImmutableSet<int>>($"<IImmutableSet xmlns:i='{Xsi}' i:nil='true'/>", opaqueOptions));
        Assert.Equal(1, opaque.Reads); Assert.Equal(1, opaque.Writes);
        var getter = new GetterOnly();
        var getterInfo = new XmlTypeInfo<GetterOnly>("GetterOnly", () => getter, [new XmlPropertyInfo("Values", typeof(IImmutableSet<int>), o => ((GetterOnly)o).Values, null)]);
        Assert.Throws<NotSupportedException>(() => S.Deserialize("<GetterOnly><Values><Item>1</Item></Values></GetterOnly>", new XmlSerializerOptions(), getterInfo));
        Members(getter.Values, 42);
        Members(S.Deserialize<IImmutableSet<int>>(RootWire, new XmlSerializerOptions { MaxCharactersInDocument = RootWire.Length })!, 1, 3);
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<IImmutableSet<int>>(RootWire, new XmlSerializerOptions { MaxCharactersInDocument = RootWire.Length - 1 }));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<IImmutableSet<IImmutableSet<int>>>("<IImmutableSet><Item><Item>1</Item></Item></IImmutableSet>", new XmlSerializerOptions { MaxDepth = 2 }));
        foreach (string bad in new[] { "<IImmutableSet xmlns='urn:wrong'/>", "<IImmutableSet bad='1'/>", "<IImmutableSet><x:Item xmlns:x='urn:wrong'>1</x:Item></IImmutableSet>", "<IImmutableSet><Item>&#0;</Item></IImmutableSet>", RootWire + "<extra/>" })
        {
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(bad));
            Assert.Throws<XmlProcessingException>(() => S.Deserialize<IImmutableSet<int>>(input, new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow })); Assert.True(input.CanRead);
        }
        Assert.Throws<FormatException>(() => S.Deserialize<IImmutableSet<int>>("<IImmutableSet><Item>bad</Item></IImmutableSet>"));
        const string dtd = "<!DOCTYPE IImmutableSet [<!ENTITY e '3'>]><IImmutableSet><Item>&e;</Item></IImmutableSet>";
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<IImmutableSet<int>>(dtd));
        Members(S.Deserialize<IImmutableSet<int>>(dtd, new XmlSerializerOptions { AllowDtd = true })!, 3);
        foreach (string external in new[] { "<!DOCTYPE IImmutableSet SYSTEM 'urn:blocked'><IImmutableSet/>", "<!DOCTYPE IImmutableSet [<!ENTITY e SYSTEM 'urn:blocked'>]><IImmutableSet><Item>&e;</Item></IImmutableSet>" })
            Assert.Contains("External XML entities and DTDs are not permitted.", Assert.Throws<XmlProcessingException>(() => S.Deserialize<IImmutableSet<int>>(external, new XmlSerializerOptions { AllowDtd = true })).ToString());
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<IImmutableSet<string>>("<!DOCTYPE IImmutableSet [<!ENTITY e 'abc'>]><IImmutableSet><Item>&e;</Item></IImmutableSet>", new XmlSerializerOptions { AllowDtd = true, MaxCharactersFromEntities = 2 }));
    }


    [Fact]
    public void Supplied_implementations_use_enumeration_without_set_probes_or_comparer_transport()
    {
        var supplied = new ProbeSet(); using var output = new MemoryStream(); var options = new XmlSerializerOptions();
        S.Serialize<IImmutableSet<int>>(output, supplied, options); Assert.True(output.CanWrite); Assert.True(options.IsReadOnly);
        Assert.Equal(new[] { 3, 1, 3 }, XElement.Parse(Encoding.UTF8.GetString(output.ToArray())).Elements("Item").Select(e => (int)e));
        Assert.Equal((1, 4, 3, 1), (supplied.Acquires, supplied.Moves, supplied.Currents, supplied.Disposes));
        var acquisition = new ProbeSet { FailAcquire = true };
        Assert.Same(acquisition.Primary, Assert.Throws<InvalidOperationException>(() => S.Serialize<IImmutableSet<int>>(acquisition))); Assert.Equal(1, acquisition.Acquires); Assert.Equal(0, acquisition.Disposes);
        foreach (bool current in new[] { false, true })
        {
            var failed = new ProbeSet { FailCurrent = current, FailMove = !current }; using var sink = new MemoryStream(); var opts = new XmlSerializerOptions();
            Assert.Same(failed.Primary, Assert.Throws<InvalidOperationException>(() => S.Serialize<IImmutableSet<int>>(sink, failed, opts)));
            Assert.True(sink.CanWrite); Assert.True(opts.IsReadOnly); Assert.Equal(1, failed.Acquires); Assert.Equal(1, failed.Disposes);
        }
        foreach (bool primary in new[] { false, true })
        {
            var failed = new ProbeSet { FailCurrent = primary, FailDispose = true };
            // Existing foreach finally can mask the Current failure; this admission does not change cleanup policy.
            Assert.Same(failed.Cleanup, Assert.Throws<IOException>(() => S.Serialize<IImmutableSet<int>>(failed))); Assert.Equal(1, failed.Disposes);
        }
        var child = new WriteIntConverter { Fail = true }; var childOptions = new XmlSerializerOptions(); childOptions.Converters.Add(child); var failedChild = new ProbeSet();
        Assert.Same(child.Failure, Assert.Throws<InvalidOperationException>(() => S.Serialize<IImmutableSet<int>>(failedChild, childOptions))); Assert.Equal(1, failedChild.Disposes);
        Assert.Throws<NotSupportedException>(() => S.Serialize(new ProbeSet()));
        foreach (string other in new[] { "<IImmutableDictionary/>", $"<IImmutableDictionary xmlns:i='{Xsi}' i:nil='true'/>" }) Assert.Throws<NotSupportedException>(() => S.Deserialize<IImmutableDictionary<int, int>>(other));
        IImmutableSet<int> sorted = ImmutableSortedSet<int>.Empty.WithComparer(Comparer<int>.Create((a, b) => b.CompareTo(a))).Union([1, 2, 3]);
        var wire = S.Serialize<IImmutableSet<int>>(sorted);
        Assert.Equal(new[] { 3, 2, 1 }, XElement.Parse(wire).Elements("Item").Select(e => (int)e));
        Members(S.Deserialize<IImmutableSet<int>>(wire)!, 1, 2, 3);
        IImmutableSet<string> insensitive = ImmutableHashSet.Create(StringComparer.OrdinalIgnoreCase, "A");
        var copy = Assert.IsType<ImmutableHashSet<string>>(S.Deserialize<IImmutableSet<string>>(S.Serialize<IImmutableSet<string>>(insensitive)));
        Assert.Same(EqualityComparer<string>.Default, copy.KeyComparer); Assert.Equal(2, copy.Add("a").Count); Assert.Single(insensitive.Add("a"));
        var concrete = new ConcreteConverter(); var concreteOptions = new XmlSerializerOptions(); concreteOptions.Converters.Add(concrete);
        Members(S.Deserialize<IImmutableSet<int>>(RootWire, concreteOptions)!, 1, 3); Assert.Equal(0, concrete.Reads);
        concreteOptions = new XmlSerializerOptions(); concreteOptions.Converters.Add(concrete); var whole = new WholeConverter(); concreteOptions.Converters.Add(whole);
        Members(S.Deserialize<IImmutableSet<int>>("<IImmutableSet>opaque</IImmutableSet>", concreteOptions)!, 99); Assert.Equal(0, concrete.Reads);
        IImmutableSet<int> source = ImmutableHashSet.Create(1, 3); var original = source; var replacing = new XmlSerializerOptions(); replacing.Converters.Add(new WriteIntConverter { OnWrite = () => source = ImmutableHashSet.Create(99) });
        Assert.Equal(new[] { 1, 3 }, XElement.Parse(S.Serialize<IImmutableSet<int>>(source, replacing)).Elements("Item").Select(e => (int)e).Order()); Members(original, 1, 3); Members(source, 99);
    }

    private sealed class ProbeSet : IImmutableSet<int>
    {
        internal int Acquires, Moves, Currents, Disposes; internal bool FailMove, FailCurrent, FailDispose, FailAcquire;
        internal readonly InvalidOperationException Primary = new("enumeration fault"); internal readonly IOException Cleanup = new("enumerator disposal");
        public int Count => throw new InvalidOperationException("Count probe");
        public IEnumerator<int> GetEnumerator() { Acquires++; if (FailAcquire) throw Primary; return new Cursor(this); }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        private sealed class Cursor(ProbeSet owner) : IEnumerator<int>
        {
            private int index = -1;
            public bool MoveNext() { owner.Moves++; if (owner.FailMove && index == 0) throw owner.Primary; return ++index < 3; }
            public int Current { get { owner.Currents++; if (owner.FailCurrent && index == 1) throw owner.Primary; return new[] { 3, 1, 3 }[index]; } }
            object IEnumerator.Current => Current;
            public void Reset() => throw new InvalidOperationException("Reset probe");
            public void Dispose() { owner.Disposes++; if (owner.FailDispose) throw owner.Cleanup; }
        }
        public IImmutableSet<int> Clear() => throw new NotSupportedException();
        public bool Contains(int value) => throw new NotSupportedException();
        public IImmutableSet<int> Add(int value) => throw new NotSupportedException();
        public IImmutableSet<int> Remove(int value) => throw new NotSupportedException();
        public bool TryGetValue(int equalValue, out int actualValue) => throw new NotSupportedException();
        public IImmutableSet<int> Intersect(IEnumerable<int> other) => throw new NotSupportedException();
        public IImmutableSet<int> Except(IEnumerable<int> other) => throw new NotSupportedException();
        public IImmutableSet<int> SymmetricExcept(IEnumerable<int> other) => throw new NotSupportedException();
        public IImmutableSet<int> Union(IEnumerable<int> other) => throw new NotSupportedException();
        public bool SetEquals(IEnumerable<int> other) => throw new NotSupportedException();
        public bool IsProperSubsetOf(IEnumerable<int> other) => throw new NotSupportedException();
        public bool IsProperSupersetOf(IEnumerable<int> other) => throw new NotSupportedException();
        public bool IsSubsetOf(IEnumerable<int> other) => throw new NotSupportedException();
        public bool IsSupersetOf(IEnumerable<int> other) => throw new NotSupportedException();
        public bool Overlaps(IEnumerable<int> other) => throw new NotSupportedException();
    }
    private sealed class RejectResolver : IXmlTypeInfoResolver { public XmlTypeInfo? GetTypeInfo(Type type) => throw new InvalidOperationException("builtin must not discover object metadata"); }
    private sealed class ConcreteConverter : XmlConverter<ImmutableHashSet<int>>
    {
        internal int Reads;
        public override ImmutableHashSet<int> Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; throw new InvalidOperationException("wrong declared converter"); }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, ImmutableHashSet<int> value, XmlSerializerOptions options) => throw new InvalidOperationException("wrong declared converter");
    }
    private sealed class WriteIntConverter : XmlConverter<int>
    {
        internal bool Fail; internal Action? OnWrite; internal readonly InvalidOperationException Failure = new("child conversion");
        public override int Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) => reader.ReadElementContentAsInt();
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, int value, XmlSerializerOptions options) { if (Fail) throw Failure; OnWrite?.Invoke(); writer.WriteValue(value); }
    }

    private static void Members<T>(IImmutableSet<T> set, params T[] expected) { Assert.IsType<ImmutableHashSet<T>>(set); Assert.Equal(expected.Length, set.Count); Assert.True(set.SetEquals(expected)); }
    private sealed class GetterOnly { public IImmutableSet<int> Values { get; } = ImmutableHashSet.Create(42); }
    private sealed class TokenEnvelope { public IImmutableSet<Token>? Values { get; set; } }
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
        internal int Reads; internal Action? Hash, Equal; internal readonly List<Token> Tokens = []; internal readonly InvalidOperationException Failure = new("bad duplicate payload");
        public override Token Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options)
        {
            Reads++; var parts = reader.ReadElementContentAsString().Split(':'); if (string.Equals(parts[1], "bad", StringComparison.Ordinal)) throw Failure;
            var token = new Token(int.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture), parts[1]) { Hash = Hash, Equal = Equal }; Tokens.Add(token); return token;
        }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, Token value, XmlSerializerOptions options) => writer.WriteString(value.Text);
    }
    private sealed class WholeConverter : XmlConverter<IImmutableSet<int>>
    {
        internal int Reads, Writes;
        public override IImmutableSet<int> Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) { Reads++; Assert.Equal("opaque", reader.ReadElementContentAsString()); return ImmutableHashSet.Create(99); }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, IImmutableSet<int> value, XmlSerializerOptions options) { Writes++; writer.WriteString("opaque"); }
    }
}

[XmlRoot("Envelope")]
public sealed class ImmutableSetInterfaceEnvelope
{
    public IImmutableSet<int>? Values { get; set; } = ImmutableHashSet.Create(42);
    public IImmutableSet<string?>? Text { get; set; }
    public IImmutableSet<int?>? Nullable { get; set; }
    public IImmutableSet<ImmutableSetInterfaceLeaf>? Leaves { get; set; }
    public IImmutableSet<IImmutableSet<int>>? Nested { get; set; }
    public ImmutableList<int>? ListPeer { get; set; }
}
public sealed class ImmutableSetInterfaceLeaf { public int N { get; set; } }
[XmlSerializable(typeof(ImmutableSetInterfaceEnvelope))]
public partial class ImmutableSetInterfaceDefaultContext : XmlSerializerContext;
[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)]
[XmlSerializable(typeof(ImmutableSetInterfaceEnvelope))]
public partial class ImmutableSetInterfaceMetadataContext : XmlSerializerContext;
