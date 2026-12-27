using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Reflection;
using System.Text;
using CoreXml;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

[NonParallelizable]
public sealed class S4SerializerRegressionTests
{
    public sealed class DictInner
    {
        public Dictionary<string, int> Dict { get; set; } = new(StringComparer.Ordinal);
        public string? B { get; set; }
    }

    public sealed class DictOuter
    {
        public DictInner A { get; set; } = new();
        public string? B { get; set; }
    }

    // #430: Self-closing <Entry key="..." /> must fail instead of stealing sibling <Value>
    [Test]
    public void Dictionary_self_closing_entry_throws_XmlProcessingException_and_does_not_steal_sibling_value()
    {
        const string xml = "<DictOuter><A><Dict><Entry key=\"k\" /><Value>123</Value></Dict></A><B>stolen</B></DictOuter>";
        var ex = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<DictOuter>(xml));
        ex.Message.ShouldContain("Value",Shouldly.Case.Sensitive);
        (ex.LineNumber > 0).ShouldBeTrue();
        (ex.LinePosition > 0).ShouldBeTrue();

        const string emptyEntry = "<Dictionary><Entry key=\"k\" /></Dictionary>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<Dictionary<string, int>>(emptyEntry));

        const string valid = "<DictOuter><A><Dict><Entry key=\"k\"><Value>123</Value></Entry></Dict></A><B>ok</B></DictOuter>";
        var outer = S.Deserialize<DictOuter>(valid)!;
        outer.A.Dict["k"].ShouldBe(123);
        outer.B.ShouldBe("ok");
    }

    // #431: DeserializeAsyncEnumerable<T> must respect UnmappedMemberHandling.Skip and Disallow
    [Test]
    public async Task DeserializeAsyncEnumerable_respects_UnmappedMemberHandling()
    {
        const string xml =
            "<List>" +
            "<Extra>ignored</Extra>" +
            "<EmptyExtra />" +
            "<NestedExtra><Item>999</Item><Deep><Sub/></Deep></NestedExtra>" +
            "<ns:Extra xmlns:ns=\"urn:other\">888</ns:Extra>" +
            "<Item>42</Item>" +
            "<TailExtra><Sub/></TailExtra>" +
            "<Item>7</Item>" +
            "<AfterLast />" +
            "</List>";

        var sync = S.Deserialize<List<int>>(xml)!;
        sync.ShouldBe(new[] { 42, 7 });

        var bytes = Encoding.UTF8.GetBytes(xml);
        var asyncItems = new List<int>();
        await using (var ms = new MemoryStream(bytes))
        {
            await foreach (var item in S.DeserializeAsyncEnumerable<int>(ms))
                asyncItems.Add(item);
        }
        asyncItems.ShouldBe(sync);

        var disallow = new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
        await using (var ms = new MemoryStream(bytes))
        {
            await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () =>
            {
                await foreach (var _ in S.DeserializeAsyncEnumerable<int>(ms, disallow)) { }
            });
        }

        const string selfClosingExtra = "<List><Extra /><Item>1</Item></List>";
        var emptyExtraItems = new List<int>();
        await using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(selfClosingExtra)))
        {
            await foreach (var item in S.DeserializeAsyncEnumerable<int>(ms))
                emptyExtraItems.Add(item);
        }
        emptyExtraItems.ShouldBe(new[] { 1 });

        await using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(selfClosingExtra)))
        {
            await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () =>
            {
                await foreach (var _ in S.DeserializeAsyncEnumerable<int>(ms, disallow)) { }
            });
        }
    }

    public abstract class PolyAnimal { public int Age { get; set; } }
    public sealed class PolyDog : PolyAnimal { public string? Name { get; set; } }

    // #432: Empty polymorphic discriminator type="" throws XmlProcessingException with line/pos, not ArgumentException
    [Test]
    public void ReadRoot_empty_polymorphic_discriminator_throws_XmlProcessingException()
    {
        var baseInfo = new XmlTypeInfo<PolyAnimal>("Animal", null, []);
        var dogInfo = new XmlTypeInfo<PolyDog>("Dog", () => new PolyDog(), [
            new XmlPropertyInfo("Age", typeof(int), o => ((PolyDog)o).Age, (o, v) => ((PolyDog)o).Age = (int)v!),
            new XmlPropertyInfo("Name", typeof(string), o => ((PolyDog)o).Name, (o, v) => ((PolyDog)o).Name = (string?)v)
        ]);
        var polyInfo = baseInfo.WithDerivedTypes([new("dog", dogInfo)]);
        var options = new XmlSerializerOptions();

        const string xml = "<Animal xmlns:p='urn:system-text-xml:polymorphism:v1' p:type='' />";
        var ex = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(xml, options, polyInfo));
        ex.Message.ShouldContain("Unknown root discriminator",Shouldly.Case.Sensitive);
        (ex.LineNumber > 0).ShouldBeTrue();
        (ex.LinePosition > 0).ShouldBeTrue();

        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(Encoding.UTF8.GetBytes(xml).AsSpan(), options, polyInfo));
    }

    private sealed class CountingConverterFactory : XmlConverterFactory
    {
        public int CanConvertCalls;
        public int CreateCalls;
        public override bool CanConvert(Type typeToConvert)
        {
            Interlocked.Increment(ref CanConvertCalls);
            return typeToConvert == typeof(int);
        }
        public override XmlConverter CreateConverter(Type typeToConvert, XmlSerializerOptions options)
        {
            Interlocked.Increment(ref CreateCalls);
            return new CustomIntConverter();
        }
    }

    private sealed class CustomIntConverter : XmlConverter<int>
    {
        public override int Read(CoreXmlReader reader, XmlSerializerOptions options)
        {
            string s = reader.ReadElementContentAsString();
            return int.Parse(s, System.Globalization.CultureInfo.InvariantCulture) + 1000;
        }
        public override void Write(CoreXmlWriter writer, int value, XmlSerializerOptions options)
            => writer.WriteString((value + 1).ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    private sealed class RecursiveConverterFactory : XmlConverterFactory
    {
        public override bool CanConvert(Type typeToConvert) => typeToConvert == typeof(int);
        public override XmlConverter CreateConverter(Type typeToConvert, XmlSerializerOptions options)
        {
            _ = options.FindConverter(typeof(int));
            return new CustomIntConverter();
        }
    }

    // #433: FindConverter frozen array & ConcurrentDictionary cache under concurrency
    [Test]
    public void FindConverter_frozen_cache_and_concurrent_factory_resolution_work()
    {
        var emptyOptions = new XmlSerializerOptions();
        emptyOptions.MakeReadOnly();
        emptyOptions.FindConverter(typeof(int)).ShouldBeNull();
        emptyOptions.FindConverter(typeof(string)).ShouldBeNull();

        var factory = new CountingConverterFactory();
        var options = new XmlSerializerOptions();
        options.Converters.Add(factory);
        options.MakeReadOnly();

        var resolved = new ConcurrentBag<XmlConverter>();
        Parallel.For(0, 64, _ =>
        {
            resolved.Add(options.FindConverter(typeof(int))!);
            options.FindConverter(typeof(string)).ShouldBeNull();
        });
        resolved.Distinct(ReferenceEqualityComparer.Instance).ShouldHaveSingleItem();
        int callsAfterWarm = factory.CreateCalls;
        (callsAfterWarm >= 1).ShouldBeTrue();
        options.FindConverter(typeof(int)).ShouldBeSameAs(resolved.First());
        factory.CreateCalls.ShouldBe(callsAfterWarm);

        var recOptions = new XmlSerializerOptions();
        recOptions.Converters.Add(new RecursiveConverterFactory());
        recOptions.MakeReadOnly();
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => recOptions.FindConverter(typeof(int)));
    }

    [XmlRoot("nsroot", Namespace = "urn:s4")]
    public sealed class AsyncStageModel
    {
        [XmlAttribute("label")]
        public string? Label { get; set; }
        public string? Body { get; set; }
        public int Count { get; set; }
    }

    public sealed class AsyncTextModel
    {
        [XmlText]
        public string? Text { get; set; }
    }

    // #434.1: Pooled growable Stage in WriteFlatRootAsync and Utf8XmlStreamWriter.Stage budget enforcement
    [Test]
    public async Task AsyncWrite_pooled_stage_matches_sync_for_small_and_large_payloads_and_enforces_budget()
    {
        var model = new AsyncStageModel
        {
            Label = "hello & world",
            Body = new string('Ω', 20_000) + "<&>",
            Count = 42
        };
        byte[] expected = S.SerializeToUtf8Bytes(model);
        await using (var ms = new MemoryStream())
        {
            await S.SerializeAsync(ms, model);
            ms.ToArray().ShouldBe(expected);
        }

        var textModel = new AsyncTextModel { Text = new string('a', 12_000) };
        byte[] expectedText = S.SerializeToUtf8Bytes(textModel);
        await using (var ms = new MemoryStream())
        {
            await S.SerializeAsync(ms, textModel);
            ms.ToArray().ShouldBe(expectedText);
        }

        using var stage = new Utf8XmlStreamWriter.Stage(100);
        stage.Capacity.ShouldBe(100);
        var span = stage.GetSpan(50);
        (span.Length <= 100).ShouldBeTrue();
        stage.Advance(50);
        stage.Count.ShouldBe(50);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => stage.GetSpan(51));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => stage.Advance(51));
        stage.Reset();
        stage.Count.ShouldBe(0);
    }

    public sealed class CaseModel
    {
        public int Alpha { get; set; }
        public string? Beta { get; set; }
    }

    public sealed class AmbiguousCaseModel
    {
        [XmlElement("item")]
        public int Lower { get; set; }
        [XmlElement("ITEM")]
        public int Upper { get; set; }
    }

    // #434.2: Cached case-insensitive lookup on XmlTypeInfo
    [Test]
    public void CaseInsensitive_lookup_caches_success_and_ambiguity_per_XmlTypeInfo()
    {
        var ci = new XmlSerializerOptions { PropertyNameCaseInsensitive = true };
        var cs = new XmlSerializerOptions { PropertyNameCaseInsensitive = false };
        ci.MakeReadOnly();
        cs.MakeReadOnly();

        const string wire = "<CaseModel><aLpHa>7</aLpHa><BETA>hi</BETA></CaseModel>";
        Parallel.For(0, 32, _ =>
        {
            var m = S.Deserialize<CaseModel>(wire, ci)!;
            m.Alpha.ShouldBe(7);
            m.Beta.ShouldBe("hi");
        });

        var ambigWire = "<AmbiguousCaseModel><item>1</item><ITEM>2</ITEM></AmbiguousCaseModel>";
        var csRes = S.Deserialize<AmbiguousCaseModel>(ambigWire, cs)!;
        csRes.Lower.ShouldBe(1);
        csRes.Upper.ShouldBe(2);

        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => S.Deserialize<AmbiguousCaseModel>(ambigWire, ci));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => S.Deserialize<AmbiguousCaseModel>(ambigWire, ci));
    }

    public sealed class CycleNode
    {
        public int Value { get; set; }
        public CycleNode? Next { get; set; }
    }

    public sealed class DagHolder
    {
        public CaseModel? First { get; set; }
        public CaseModel? Second { get; set; }
    }

    // #434.3: Value-type array deserialization without ArrayList + lazy HashSet cycle tracking
    [Test]
    public void Array_deserialization_and_lazy_cycle_tracking_preserve_contracts()
    {
        var ints = S.Deserialize<int[]>("<Array><Item>1</Item><Item>2</Item><Item>3</Item></Array>")!;
        ints.ShouldBe(new[] { 1, 2, 3 });
        (S.Deserialize<int[]>("<Array />")!).ShouldBeEmpty();

        var guids = new[] { Guid.NewGuid(), Guid.NewGuid() };
        var guidXml = S.Serialize(guids);
        (S.Deserialize<Guid[]>(guidXml)!).ShouldBe(guids);

        var imm = S.Deserialize<ImmutableArray<int>>("<ImmutableArray><Item>5</Item><Item>6</Item></ImmutableArray>");
        imm.ToArray().ShouldBe(new[] { 5, 6 });

        // DAG (shared flat leaf object) succeeds and allocates no spurious cycle error
        var shared = new CaseModel { Alpha = 9, Beta = "x" };
        var dag = new DagHolder { First = shared, Second = shared };
        var dagRoundTrip = S.Deserialize<DagHolder>(S.Serialize(dag))!;
        dagRoundTrip.First!.Alpha.ShouldBe(9);
        dagRoundTrip.Second!.Alpha.ShouldBe(9);

        // Actual cycle throws when IgnoreReferenceCycles=false, writes xsi:nil when true
        var node = new CycleNode { Value = 1 };
        node.Next = node;
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Serialize(node));
        string nilCycle = S.Serialize(node, new XmlSerializerOptions { IgnoreReferenceCycles = true });
        var rt = S.Deserialize<CycleNode>(nilCycle)!;
        rt.Value.ShouldBe(1);
        rt.Next.ShouldBeNull();
    }



    private sealed class CustomReadOnlyDict<T>(params KeyValuePair<string, T>[] pairs) : IReadOnlyDictionary<string, T>
    {
        public T this[string key] => throw new NotSupportedException();
        public IEnumerable<string> Keys => pairs.Select(p => p.Key);
        public IEnumerable<T> Values => pairs.Select(p => p.Value);
        public int Count => pairs.Length;
        public bool ContainsKey(string key) => throw new NotSupportedException();
        public IEnumerator<KeyValuePair<string, T>> GetEnumerator() => ((IEnumerable<KeyValuePair<string, T>>)pairs).GetEnumerator();
        public bool TryGetValue(string key, out T value) => throw new NotSupportedException();
        IEnumerator IEnumerable.GetEnumerator() => throw new InvalidOperationException("Non-generic GetEnumerator should not be called.");
    }

    public sealed class GetterThrows
    {
        public static readonly ApplicationException Boom = new("getter-boom");
        public int Value => throw Boom;
    }

    // #434.4: Reflection field delegates, getter/setter TargetInvocationException, cached DictionaryEntries
    [Test]
    public void Reflection_fields_getter_exceptions_and_cached_dictionary_entries_work()
    {
        var f = new S4FieldModel { Count = 11, Label = "hello" };
        string xml = S.Serialize(f);
        var f2 = S.Deserialize<S4FieldModel>(xml)!;
        f2.Count.ShouldBe(11);
        f2.Label.ShouldBe("hello");

        var getterEx = ShouldlyTestExtensions.ShouldThrowExact<TargetInvocationException>(() => S.Serialize(new GetterThrows()));
        getterEx.InnerException.ShouldBeSameAs(GetterThrows.Boom);

        IReadOnlyDictionary<string, int> ro = new CustomReadOnlyDict<int>(new("a", 1), new("b", 2));
        var opts = new XmlSerializerOptions { DictionaryKeyPolicy = new UpperPolicy() };
        string d1 = S.Serialize(ro, opts);
        string d2 = S.Serialize(ro, opts);
        d2.ShouldBe(d1);
        d1.ShouldContain("key=\"A\"",Shouldly.Case.Sensitive);
        d1.ShouldContain("key=\"B\"",Shouldly.Case.Sensitive);
    }

    private sealed class UpperPolicy : XmlNamingPolicy
    {
        public override string ConvertName(string name) => name.ToUpperInvariant();
    }

    public enum SmallByteEnum : byte { Zero = 0, One = 1 }
    public enum HugeUlongEnum : ulong { Zero = 0, Max = ulong.MaxValue }
    [Flags]
    public enum FlagSample { None = 0, A = 1, B = 2 }

    public sealed class AllScalarsDefaultModel
    {
        public bool B { get; set; }
        public char C { get; set; }
        public byte U8 { get; set; }
        public sbyte I8 { get; set; }
        public short I16 { get; set; }
        public ushort U16 { get; set; }
        public int I32 { get; set; }
        public uint U32 { get; set; }
        public long I64 { get; set; }
        public ulong U64 { get; set; }
        public Int128 I128 { get; set; }
        public UInt128 U128 { get; set; }
        public float F32 { get; set; }
        public double F64 { get; set; }
        public decimal Dec { get; set; }
        public Half H16 { get; set; }
        public DateTime Dt { get; set; }
        public DateTimeOffset Dto { get; set; }
        public TimeSpan Ts { get; set; }
        public Guid Id { get; set; }
        public DateOnly DOnly { get; set; }
        public TimeOnly TOnly { get; set; }
        public Memory<byte> Mem { get; set; }
        public ReadOnlyMemory<byte> RMem { get; set; }
        public SmallByteEnum E8 { get; set; }
        public HugeUlongEnum E64 { get; set; }
        public FlagSample Flags { get; set; }
    }

    // #434.5: Zero-allocation Scalar.IsDefault across all scalar value types and enums
    [Test]
    public void Scalar_IsDefault_handles_all_supported_value_types_with_zero_allocations()
    {
        var allDefault = new AllScalarsDefaultModel();
        var omit = new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault };
        S.Serialize(allDefault, omit).ShouldBe("<AllScalarsDefaultModel />");

        // -0.0f / -0.0d equal 0 in ValueType.Equals; NaN does not; Memory(Array.Empty) != default(Memory)
        Scalar.IsDefault(-0.0f, typeof(float)).ShouldBeTrue();
        Scalar.IsDefault(-0.0d, typeof(double)).ShouldBeTrue();
        Scalar.IsDefault(float.NaN, typeof(float)).ShouldBeFalse();
        Scalar.IsDefault(double.NaN, typeof(double)).ShouldBeFalse();
        Scalar.IsDefault(default(Memory<byte>), typeof(Memory<byte>)).ShouldBeTrue();
        Scalar.IsDefault(new Memory<byte>(Array.Empty<byte>()), typeof(Memory<byte>)).ShouldBeFalse();
        Scalar.IsDefault(default(ReadOnlyMemory<byte>), typeof(ReadOnlyMemory<byte>)).ShouldBeTrue();
        Scalar.IsDefault(new ReadOnlyMemory<byte>(Array.Empty<byte>()), typeof(ReadOnlyMemory<byte>)).ShouldBeFalse();
        Scalar.IsDefault(SmallByteEnum.Zero, typeof(SmallByteEnum)).ShouldBeTrue();
        Scalar.IsDefault(SmallByteEnum.One, typeof(SmallByteEnum)).ShouldBeFalse();
        Scalar.IsDefault(HugeUlongEnum.Zero, typeof(HugeUlongEnum)).ShouldBeTrue();
        Scalar.IsDefault(HugeUlongEnum.Max, typeof(HugeUlongEnum)).ShouldBeFalse();

        // Verify zero heap allocations inside Scalar.IsDefault
        object boxedInt = 0;
        object boxedZeroEnum = SmallByteEnum.Zero;
        object boxedOneEnum = SmallByteEnum.One;
        object boxedGuid = Guid.Empty;
        object boxedMem = default(Memory<byte>);
        // Warm up JIT past Tier-1 threshold
        for (int i = 0; i < 40; i++)
        {
            _ = Scalar.IsDefault(boxedInt, typeof(int));
            _ = Scalar.IsDefault(boxedZeroEnum, typeof(SmallByteEnum));
            _ = Scalar.IsDefault(boxedGuid, typeof(Guid));
            _ = Scalar.IsDefault(boxedMem, typeof(Memory<byte>));
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        bool r1 = Scalar.IsDefault(boxedInt, typeof(int));
        bool r2 = Scalar.IsDefault(boxedZeroEnum, typeof(SmallByteEnum));
        bool r3 = Scalar.IsDefault(boxedOneEnum, typeof(SmallByteEnum));
        bool r4 = Scalar.IsDefault(boxedGuid, typeof(Guid));
        bool r5 = Scalar.IsDefault(boxedMem, typeof(Memory<byte>));
        long after = GC.GetAllocatedBytesForCurrentThread();
        (r1 && r2 && !r3 && r4 && r5).ShouldBeTrue();
        (after - before).ShouldBe(0);
    }

    // --- Adversarial Gate 2 regression tests for #430-#434 ---

    [Test]
    public void Dictionary_self_closing_and_malformed_entries_fail_with_line_info()
    {
        const string multiline =
            "<DictOuter>\n" +
            "  <A>\n" +
            "    <Dict>\n" +
            "      <Entry key=\"k\" />\n" +
            "      <Value>123</Value>\n" +
            "    </Dict>\n" +
            "  </A>\n" +
            "  <B>stolen</B>\n" +
            "</DictOuter>";
        var ex = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<DictOuter>(multiline));
        ex.LineNumber.ShouldBe(4);
        (ex.LinePosition > 1).ShouldBeTrue();

        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            S.Deserialize<SortedDictionary<string, int>>("<SortedDictionary><Entry key=\"k\" /></SortedDictionary>"));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            S.Deserialize<ImmutableDictionary<string, int>>("<ImmutableDictionary><Entry key=\"k\" /></ImmutableDictionary>"));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            S.Deserialize<Dictionary<string, int>>("<Dictionary><Entry key=\"k\"></Entry><Value>123</Value></Dictionary>"));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            S.Deserialize<Dictionary<string, int>>("<Dictionary><Entry key=\"k\"><Value>1</Value><Value>2</Value></Entry></Dictionary>"));

        const string validDict = "<Dictionary><Entry key=\"k\"><Value>123</Value></Entry></Dictionary>";
        var roundTrip = S.Deserialize<Dictionary<string, int>>(validDict)!;
        roundTrip["k"].ShouldBe(123);
    }

    private sealed class ChunkedReadStream(byte[] data, int maxChunkSize) : Stream
    {
        private int _pos;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count)
        {
            int n = Math.Min(Math.Min(count, maxChunkSize), data.Length - _pos);
            if (n <= 0) return 0;
            Array.Copy(data, _pos, buffer, offset, n);
            _pos += n;
            return n;
        }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            int n = Math.Min(Math.Min(buffer.Length, maxChunkSize), data.Length - _pos);
            if (n <= 0) return 0;
            data.AsSpan(_pos, n).CopyTo(buffer.Span);
            _pos += n;
            return n;
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Test]
    public async Task DeserializeAsyncEnumerable_skips_complex_unknowns_and_rejects_wrong_item_namespace_and_disallow()
    {
        const string complexXml =
            "<List>" +
            "<!-- leading comment -->" +
            "<Unknown a=\"1\">" +
            "  <Deep><Item>999</Item><Empty /><![CDATA[<Item>888</Item>]]><!-- inner --><?pi data?></Deep>" +
            "</Unknown>" +
            "<EmptyUnknown attr=\"v\" />" +
            "<Item>10</Item>" +
            "<Between1><Sub><Item>777</Item></Sub></Between1>" +
            "<Between2 />" +
            "<Item>20</Item>" +
            "<After1><Sub /></After1>" +
            "<After2></After2>" +
            "</List>";

        var expected = S.Deserialize<List<int>>(complexXml)!;
        expected.ShouldBe(new[] { 10, 20 });

        byte[] utf8 = Encoding.UTF8.GetBytes(complexXml);
        foreach (int chunkSize in new[] { utf8.Length, 3 })
        {
            var pub = new List<int>();
            await using (var s1 = new ChunkedReadStream(utf8, chunkSize))
            {
                await foreach (var x in S.DeserializeAsyncEnumerable<int>(s1))
                    pub.Add(x);
            }
            pub.ShouldBe(expected);
        }

        // Wrong namespace on <Item> must still throw XmlProcessingException even under UnmappedMemberHandling.Skip
        var skip = new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Skip };
        foreach (string badItemXml in new[]
        {
            "<List><Item xmlns=\"urn:wrong\">1</Item></List>",
            "<List><Extra /><Item>1</Item><Item xmlns=\"urn:wrong\">2</Item></List>"
        })
        {
            byte[] badBytes = Encoding.UTF8.GetBytes(badItemXml);
            await using (var s1 = new MemoryStream(badBytes))
            {
                await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () =>
                {
                    await foreach (var _ in S.DeserializeAsyncEnumerable<int>(s1, skip)) { }
                });
            }
        }

        // Disallow must reject unknown siblings before, between, and after <Item>
        var disallow = new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
        foreach (string disallowXml in new[]
        {
            "<List><Extra>1</Extra><Item>1</Item></List>",
            "<List><Item>1</Item><Extra /><Item>2</Item></List>",
            "<List><Item>1</Item><Extra>tail</Extra></List>"
        })
        {
            await using var ms = new MemoryStream(Encoding.UTF8.GetBytes(disallowXml));
            await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () =>
            {
                await foreach (var _ in S.DeserializeAsyncEnumerable<int>(ms, disallow)) { }
            });
        }
    }

    [Test]
    public void ReadRoot_polymorphic_discriminator_boundaries_throw_XmlProcessingException_never_ArgumentException()
    {
        var baseInfo = new XmlTypeInfo<PolyAnimal>("Animal", null, []);
        var dogInfo = new XmlTypeInfo<PolyDog>("Dog", () => new PolyDog(), [
            new XmlPropertyInfo("Age", typeof(int), o => ((PolyDog)o).Age, (o, v) => ((PolyDog)o).Age = (int)v!),
            new XmlPropertyInfo("Name", typeof(string), o => ((PolyDog)o).Name, (o, v) => ((PolyDog)o).Name = (string?)v)
        ]);
        var polyInfo = baseInfo.WithDerivedTypes([new("dog", dogInfo)]);
        var options = new XmlSerializerOptions();

        const string emptyXml = "\n  <Animal xmlns:p='urn:system-text-xml:polymorphism:v1' p:type='' />";
        var emptyEx = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(emptyXml, options, polyInfo));
        emptyEx.LineNumber.ShouldBe(2);
        (emptyEx.LinePosition > 1).ShouldBeTrue();

        const string whitespaceXml = "<Animal xmlns:p='urn:system-text-xml:polymorphism:v1' p:type='  ' />";
        var wsEx = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(whitespaceXml, options, polyInfo));
        wsEx.LineNumber.ShouldBe(0);
        wsEx.LinePosition.ShouldBe(1);

        const string missingXml = "\n\n    <Animal xmlns:p='urn:system-text-xml:polymorphism:v1' p:type='Missing' />";
        var missingEx = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize(missingXml, options, polyInfo));
        missingEx.LineNumber.ShouldBe(3);
        (missingEx.LinePosition > 1).ShouldBeTrue();
        missingEx.Message.ShouldContain("Unknown root discriminator",Shouldly.Case.Sensitive);
    }

    private sealed class MultiTypeConverterFactory : XmlConverterFactory
    {
        public int CreateCalls;
        public override bool CanConvert(Type typeToConvert) => typeToConvert == typeof(int) || typeToConvert == typeof(long);
        public override XmlConverter CreateConverter(Type typeToConvert, XmlSerializerOptions options)
        {
            Interlocked.Increment(ref CreateCalls);
            if (typeToConvert == typeof(int)) return new CustomIntConverter();
            return new CustomLongConverter();
        }
    }

    private sealed class CustomLongConverter : XmlConverter<long>
    {
        public override long Read(CoreXmlReader reader, XmlSerializerOptions options) => long.Parse(reader.ReadElementContentAsString(), System.Globalization.CultureInfo.InvariantCulture) + 10;
        public override void Write(CoreXmlWriter writer, long value, XmlSerializerOptions options) => writer.WriteString((value + 2).ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    private sealed class MutualRecursiveFactory : XmlConverterFactory
    {
        public override bool CanConvert(Type typeToConvert) => typeToConvert == typeof(int) || typeToConvert == typeof(string);
        public override XmlConverter CreateConverter(Type typeToConvert, XmlSerializerOptions options)
        {
            _ = options.FindConverter(typeToConvert == typeof(int) ? typeof(string) : typeof(int));
            return new CustomIntConverter();
        }
    }

    [Test]
    public void FindConverter_concurrency_zero_alloc_when_empty_and_mutual_recursion_detection()
    {
        // Zero allocations inside FindConverter when frozen with 0 converters
        var empty = new XmlSerializerOptions();
        empty.MakeReadOnly();
        for (int i = 0; i < 40; i++)
        {
            _ = empty.FindConverter(typeof(int));
            _ = empty.FindConverter(typeof(string));
        }
        long b0 = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
        {
            if (empty.FindConverter(typeof(int)) is not null || empty.FindConverter(typeof(string)) is not null)
                NUnit.Framework.Assert.Fail("Unexpected converter.");
        }
        long a0 = GC.GetAllocatedBytesForCurrentThread();
        (a0 - b0).ShouldBe(0);

        // Concurrent cold factory resolution across 12 threads synchronized via Barrier
        var factory = new MultiTypeConverterFactory();
        var options = new XmlSerializerOptions();
        options.Converters.Add(factory);
        options.MakeReadOnly();

        const int threadCount = 12;
        using var barrier = new Barrier(threadCount);
        var intConverters = new ConcurrentBag<XmlConverter>();
        var longConverters = new ConcurrentBag<XmlConverter>();
        var exceptions = new ConcurrentQueue<Exception>();

        var threads = Enumerable.Range(0, threadCount).Select(_ => new Thread(() =>
        {
            try
            {
                barrier.SignalAndWait();
                intConverters.Add(options.FindConverter(typeof(int))!);
                longConverters.Add(options.FindConverter(typeof(long))!);
                options.FindConverter(typeof(double)).ShouldBeNull();
                options.FindConverter(typeof(Guid)).ShouldBeNull();
            }
            catch (Exception ex)
            {
                exceptions.Enqueue(ex);
            }
        })).ToArray();
        foreach (var t in threads) t.Start();
        foreach (var t in threads) t.Join();

        exceptions.ShouldBeEmpty();
        intConverters.Distinct(ReferenceEqualityComparer.Instance).ShouldHaveSingleItem();
        longConverters.Distinct(ReferenceEqualityComparer.Instance).ShouldHaveSingleItem();

        // Cached hot path allocates 0 bytes
        for (int i = 0; i < 40; i++)
        {
            _ = options.FindConverter(typeof(int));
            _ = options.FindConverter(typeof(double));
        }
        long b1 = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 500; i++)
        {
            _ = options.FindConverter(typeof(int));
            _ = options.FindConverter(typeof(double));
        }
        long a1 = GC.GetAllocatedBytesForCurrentThread();
        (a1 - b1).ShouldBe(0);

        // Mutual recursion detected cleanly
        var mutual = new XmlSerializerOptions();
        mutual.Converters.Add(new MutualRecursiveFactory());
        mutual.MakeReadOnly();
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => mutual.FindConverter(typeof(int)));
    }

    private sealed class FaultingAsyncStream(int failAfterWrites, bool cancelInstead = false) : Stream
    {
        private int _writes;
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (Interlocked.Increment(ref _writes) > failAfterWrites)
            {
                if (cancelInstead) return ValueTask.FromCanceled(new CancellationToken(canceled: true));
                throw new IOException("simulated write failure");
            }
            return ValueTask.CompletedTask;
        }
    }

    [Test]
    public async Task AsyncWrite_small_payload_avoids_LOH_and_cleans_up_Stage_on_fault_and_cancellation()
    {
        var small = new AsyncStageModel { Label = "lbl", Body = "hello", Count = 1 };
        // Warm up JIT & reflection caches
        await using (var warm = new MemoryStream())
            await S.SerializeAsync(warm, small);

        await using var ms = new MemoryStream();
        long before = GC.GetAllocatedBytesForCurrentThread();
        await S.SerializeAsync(ms, small);
        long after = GC.GetAllocatedBytesForCurrentThread();
        (after - before < 128 * 1024).ShouldBeTrue($"Expected no 1 MiB LOH allocation, actual bytes: {after - before}");

        // Fault and cancellation during async write must not corrupt pool or leave Stage broken
        await using (var faultStream = new FaultingAsyncStream(1))
        {
            await ShouldlyTestExtensions.ShouldThrowExactAsync<IOException>(() => S.SerializeAsync(faultStream, small));
        }
        await using (var cancelStream = new FaultingAsyncStream(1, cancelInstead: true))
        {
            await Should.ThrowAsync<OperationCanceledException>(() => S.SerializeAsync(cancelStream, small));
        }

        // Large payload (> 4 KiB and > 100 KiB) matches sync exactly after faulted runs
        var large = new AsyncStageModel { Label = "big", Body = new string('x', 200_000), Count = 99 };
        byte[] expected = S.SerializeToUtf8Bytes(large);
        await using (var largeMs = new MemoryStream())
        {
            await S.SerializeAsync(largeMs, large);
            largeMs.ToArray().ShouldBe(expected);
        }

        // Stage boundary checks and idempotent Dispose
        var stage = new Utf8XmlStreamWriter.Stage(5000);
        var sp0 = stage.GetSpan(0);
        (sp0.Length >= 1).ShouldBeTrue();
        stage.Advance(3000);
        var sp1 = stage.GetSpan(2000);
        sp1.Length.ShouldBe(2000);
        stage.Advance(2000);
        stage.Count.ShouldBe(5000);
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => stage.GetSpan(-1));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => stage.GetSpan(1));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => stage.Advance(-1));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => stage.Advance(1));
        stage.Dispose();
        stage.Dispose();
        stage.Count.ShouldBe(0);
    }

    [Test]
    public void ValueType_arrays_and_nested_collection_cycles_work_and_flat_roots_avoid_HashSet()
    {
        var doubles = new[] { -0.0, 1.5, double.PositiveInfinity, double.NaN };
        var dtArray = new[] { new DateTime(2025, 1, 2, 3, 4, 5, DateTimeKind.Utc), new DateTime(2026, 6, 7, 8, 9, 10, DateTimeKind.Utc) };
        var largeInts = Enumerable.Range(0, 5000).ToArray();

        var rtDoubles = S.Deserialize<double[]>(S.Serialize(doubles))!;
        rtDoubles.Length.ShouldBe(4);
        double.IsNegative(rtDoubles[0]).ShouldBeTrue();
        rtDoubles[1].ShouldBe(1.5);
        double.IsPositiveInfinity(rtDoubles[2]).ShouldBeTrue();
        double.IsNaN(rtDoubles[3]).ShouldBeTrue();
        (S.Deserialize<DateTime[]>(S.Serialize(dtArray))!).ShouldBe(dtArray);
        (S.Deserialize<int[]>(S.Serialize(largeInts))!).ShouldBe(largeInts);

        // Cycle through List<CycleNode> and Dictionary<string, CycleDictHolder?>
        var rootList = new List<CycleNode>();
        var listHolder = new CycleListHolder { Items = rootList };
        var child = new CycleNode { Value = 42 };
        rootList.Add(child);
        child.Next = child;
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Serialize(listHolder));
        string listCycleXml = S.Serialize(listHolder, new XmlSerializerOptions { IgnoreReferenceCycles = true });
        var rtListHolder = S.Deserialize<CycleListHolder>(listCycleXml)!;
        (rtListHolder.Items!).ShouldHaveSingleItem();
        rtListHolder.Items![0].Value.ShouldBe(42);
        rtListHolder.Items[0].Next.ShouldBeNull();

        var dictHolder = new CycleDictHolder();
        dictHolder.Map["self"] = dictHolder;
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Serialize(dictHolder));
        string dictCycleXml = S.Serialize(dictHolder, new XmlSerializerOptions { IgnoreReferenceCycles = true });
        var rtDict = S.Deserialize<CycleDictHolder>(dictCycleXml)!;
        rtDict.Map["self"].ShouldBeNull();

        var flat = new FlatEmptyRoot();
        var nonFlat = new NonFlatRoot();
        var defaults = new XmlSerializerOptions();
        S.SerializeToUtf8Bytes(flat, defaults).ShouldBe("<FlatEmptyRoot><X>0</X></FlatEmptyRoot>"u8.ToArray());
        S.SerializeToUtf8Bytes(nonFlat, defaults).ShouldBe("""<NonFlatRoot><X>0</X><Child xsi:nil="true" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" /></NonFlatRoot>"""u8.ToArray());

        // The default reflection fast plans bypass WriteElementCore entirely.
        // Exercise the actual cycle-tracking branch. Omit the null child so
        // the nil element and namespace do not account for the difference.
        var opts = new XmlSerializerOptions { IgnoreReferenceCycles = true, IgnoreNullValues = true };
        var flatInfo = opts.GetTypeInfo(typeof(FlatEmptyRoot));
        var nestedInfo = opts.GetTypeInfo(typeof(NonFlatRoot));
        flatInfo.HasNonScalarElement.ShouldBeFalse();
        nestedInfo.HasNonScalarElement.ShouldBeTrue();
        S.SerializeToUtf8Bytes(nonFlat, opts).ShouldBe("<NonFlatRoot><X>0</X></NonFlatRoot>"u8.ToArray());
        const int iterations = 64;
        for (int i = 0; i < 40; i++)
        {
            _ = S.SerializeToUtf8Bytes(flat, opts);
            _ = S.SerializeToUtf8Bytes(nonFlat, opts);
        }
        _ = Measure(flat, opts);
        _ = Measure(nonFlat, opts);
        long flatBytes = Measure(flat, opts);
        long nestedBytes = Measure(nonFlat, opts);
        flatInfo.FastWritePlan.ShouldBeNull();
        nestedInfo.FastWritePlan.ShouldBeNull();
        (nestedBytes - flatBytes >= 100L * iterations).ShouldBeTrue(            $"Expected flat root to skip HashSet<object> allocation (flat={flatBytes / iterations}, nonFlat={nestedBytes / iterations}).");

        static long Measure<T>(T value, XmlSerializerOptions options)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < iterations; i++) _ = S.SerializeToUtf8Bytes(value, options);
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }
    }

    public sealed class FlatEmptyRoot { public int X { get; set; } }
    public sealed class NonFlatRoot { public int X { get; set; } public FlatEmptyRoot? Child { get; set; } }

    public sealed class CycleListHolder { public List<CycleNode>? Items { get; set; } }
    public sealed class CycleDictHolder { public Dictionary<string, CycleDictHolder?> Map { get; set; } = new(StringComparer.Ordinal); }

    public sealed class CtorThrows
    {
        public static readonly ApplicationException CtorBoom = new("ctor-boom");
        public CtorThrows() => throw CtorBoom;
        public int X { get; set; }
    }

    public sealed class SetterThrows
    {
        public static readonly ApplicationException SetBoom = new("setter-boom");
        public int Value { get => 1; set => throw SetBoom; }
    }



    [Test]
    public void Reflection_ctor_setter_init_exceptions_and_nullable_fields_preserve_contracts()
    {
        var ctorEx = ShouldlyTestExtensions.ShouldThrowExact<TargetInvocationException>(() => S.Deserialize<CtorThrows>("<CtorThrows />"));
        ctorEx.InnerException.ShouldBeSameAs(CtorThrows.CtorBoom);

        var setEx = ShouldlyTestExtensions.ShouldThrowExact<TargetInvocationException>(() => S.Deserialize<SetterThrows>("<SetterThrows><Value>5</Value></SetterThrows>"));
        setEx.InnerException.ShouldBeSameAs(SetterThrows.SetBoom);

        var initEx = ShouldlyTestExtensions.ShouldThrowExact<TargetInvocationException>(() => S.Deserialize<S4InitThrows>("<S4InitThrows><Value>5</Value></S4InitThrows>"));
        initEx.InnerException.ShouldBeSameAs(S4InitThrows.InitBoom);

        // Nullable value-type field via Expression.Field compiled delegate
        var m = S.Deserialize<S4NullableFieldModel>(
            "<S4NullableFieldModel><num xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"/><when>2025-05-06T07:08:09Z</when></S4NullableFieldModel>")!;
        m.Num.ShouldBeNull();
        m.When.ShouldBe(new DateTime(2025, 5, 6, 7, 8, 9, DateTimeKind.Utc));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<S4FieldModel>(
            "<S4FieldModel><count xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"/></S4FieldModel>"));

        // Non-IDictionary IReadOnlyDictionary with null value and null key check
        IReadOnlyDictionary<string, string?> roStr = new CustomReadOnlyDict<string?>(new("k1", "v1"), new("k2", null));
        string roXml = S.Serialize(roStr);
        roXml.ShouldContain("key=\"k1\"",Shouldly.Case.Sensitive);
        roXml.ShouldContain("xsi:nil=\"true\"",Shouldly.Case.Sensitive);

        IReadOnlyDictionary<string, int> badKey = new CustomReadOnlyDict<int>(new KeyValuePair<string, int>(null!, 1));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => S.Serialize(badKey));
    }

    [Test]
    public void CaseInsensitive_concurrent_barrier_and_derived_types_preserve_cache_and_ambiguity()
    {
        var ci = new XmlSerializerOptions { PropertyNameCaseInsensitive = true };
        ci.MakeReadOnly();

        const string wire = "<CaseModel><aLpHa>12</aLpHa><bEtA>ok</bEtA></CaseModel>";
        const int threads = 12;
        using var barrier = new Barrier(threads);
        var errors = new ConcurrentQueue<Exception>();
        var runners = Enumerable.Range(0, threads).Select(_ => new Thread(() =>
        {
            try
            {
                barrier.SignalAndWait();
                var m = S.Deserialize<CaseModel>(wire, ci)!;
                m.Alpha.ShouldBe(12);
                m.Beta.ShouldBe("ok");
            }
            catch (Exception ex) { errors.Enqueue(ex); }
        })).ToArray();
        foreach (var t in runners) t.Start();
        foreach (var t in runners) t.Join();
        errors.ShouldBeEmpty();

        // Derived type info shares base cache cleanly
        var baseInfo = new XmlTypeInfo<PolyAnimal>("Animal", null, []);
        var dogInfo = new XmlTypeInfo<PolyDog>("Dog", () => new PolyDog(), [
            new XmlPropertyInfo("Age", typeof(int), o => ((PolyDog)o).Age, (o, v) => ((PolyDog)o).Age = (int)v!),
            new XmlPropertyInfo("Name", typeof(string), o => ((PolyDog)o).Name, (o, v) => ((PolyDog)o).Name = (string?)v)
        ]);
        var poly = baseInfo.WithDerivedTypes([new("dog", dogInfo)]);
        var dog = (PolyDog)S.Deserialize(
            "<Animal xmlns:p='urn:system-text-xml:polymorphism:v1' p:type='dog'><AGE>4</AGE><name>rex</name></Animal>",
            ci, poly)!;
        dog.Age.ShouldBe(4);
        dog.Name.ShouldBe("rex");

        // Concurrent ambiguous case-insensitive lookup consistently throws InvalidOperationException
        var ambigThreads = Enumerable.Range(0, threads).Select(_ => new Thread(() =>
        {
            try
            {
                barrier.SignalAndWait();
                ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() =>
                    S.Deserialize<AmbiguousCaseModel>("<AmbiguousCaseModel><item>1</item></AmbiguousCaseModel>", ci));
            }
            catch (Exception ex) { errors.Enqueue(ex); }
        })).ToArray();
        foreach (var t in ambigThreads) t.Start();
        foreach (var t in ambigThreads) t.Join();
        errors.ShouldBeEmpty();
    }

    [Test]
    public void Scalar_IsDefault_handles_negative_zero_decimal_scale_and_all_primitives_without_allocation()
    {
        Scalar.IsDefault(0.0m, typeof(decimal)).ShouldBeTrue();
        Scalar.IsDefault(0.00m, typeof(decimal)).ShouldBeTrue();
        Scalar.IsDefault(0.01m, typeof(decimal)).ShouldBeFalse();
        Scalar.IsDefault(default(Half), typeof(Half)).ShouldBeTrue();
        Scalar.IsDefault(-Half.Zero, typeof(Half)).ShouldBeTrue();
        Scalar.IsDefault(Half.NaN, typeof(Half)).ShouldBeFalse();
        Scalar.IsDefault(Int128.Zero, typeof(Int128)).ShouldBeTrue();
        Scalar.IsDefault(UInt128.Zero, typeof(UInt128)).ShouldBeTrue();
        Scalar.IsDefault(default(DateOnly), typeof(DateOnly)).ShouldBeTrue();
        Scalar.IsDefault(default(TimeOnly), typeof(TimeOnly)).ShouldBeTrue();
        Scalar.IsDefault(default(DateTime), typeof(DateTime)).ShouldBeTrue();
        Scalar.IsDefault(default(DateTimeOffset), typeof(DateTimeOffset)).ShouldBeTrue();
        Scalar.IsDefault(default(TimeSpan), typeof(TimeSpan)).ShouldBeTrue();
        Scalar.IsDefault('\0', typeof(char)).ShouldBeTrue();

        object[] zeroBoxes =
        [
            false, '\0', (byte)0, (sbyte)0, (short)0, (ushort)0, 0, 0U, 0L, 0UL,
            Int128.Zero, UInt128.Zero, -0.0f, -0.0d, 0.00m, -Half.Zero,
            default(DateTime), default(DateTimeOffset), default(TimeSpan), Guid.Empty,
            default(DateOnly), default(TimeOnly), default(Memory<byte>), default(ReadOnlyMemory<byte>),
            SmallByteEnum.Zero, HugeUlongEnum.Zero, FlagSample.None
        ];
        Type[] types =
        [
            typeof(bool), typeof(char), typeof(byte), typeof(sbyte), typeof(short), typeof(ushort), typeof(int), typeof(uint), typeof(long), typeof(ulong),
            typeof(Int128), typeof(UInt128), typeof(float), typeof(double), typeof(decimal), typeof(Half),
            typeof(DateTime), typeof(DateTimeOffset), typeof(TimeSpan), typeof(Guid),
            typeof(DateOnly), typeof(TimeOnly), typeof(Memory<byte>), typeof(ReadOnlyMemory<byte>),
            typeof(SmallByteEnum), typeof(HugeUlongEnum), typeof(FlagSample)
        ];
        for (int w = 0; w < 40; w++)
            for (int i = 0; i < types.Length; i++) _ = Scalar.IsDefault(zeroBoxes[i], types[i]);

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < types.Length; i++)
            Scalar.IsDefault(zeroBoxes[i], types[i]).ShouldBeTrue();
        long after = GC.GetAllocatedBytesForCurrentThread();
        (after - before).ShouldBe(0);
    }
}

public sealed class S4FieldModel
{
    [XmlElement("count")]
    public int Count;
    [XmlElement("label", Namespace = "urn:f")]
    public string? Label;
}

public sealed class S4NullableFieldModel
{
    [XmlElement("num")]
    public int? Num;
    [XmlElement("when")]
    public DateTime When;
}

public sealed class S4InitThrows
{
    public static readonly ApplicationException InitBoom = new("init-boom");
    public int Value { get => 1; init => throw InitBoom; }
}
