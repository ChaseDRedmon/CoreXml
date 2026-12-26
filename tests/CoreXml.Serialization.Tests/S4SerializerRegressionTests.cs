using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Reflection;
using System.Text;
using CoreXml;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using Xunit;
using S = CoreXml.XmlSerializer;

namespace CoreXml.Tests;

[Collection(SequentialAllocationCollection.Name)]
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
    [Fact]
    public void Dictionary_self_closing_entry_throws_XmlProcessingException_and_does_not_steal_sibling_value()
    {
        const string xml = "<DictOuter><A><Dict><Entry key=\"k\" /><Value>123</Value></Dict></A><B>stolen</B></DictOuter>";
        var ex = Assert.Throws<XmlProcessingException>(() => S.Deserialize<DictOuter>(xml));
        Assert.Contains("Value", ex.Message, StringComparison.Ordinal);
        Assert.True(ex.LineNumber > 0);
        Assert.True(ex.LinePosition > 0);

        const string emptyEntry = "<Dictionary><Entry key=\"k\" /></Dictionary>";
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<Dictionary<string, int>>(emptyEntry));

        const string valid = "<DictOuter><A><Dict><Entry key=\"k\"><Value>123</Value></Entry></Dict></A><B>ok</B></DictOuter>";
        var outer = S.Deserialize<DictOuter>(valid)!;
        Assert.Equal(123, outer.A.Dict["k"]);
        Assert.Equal("ok", outer.B);
    }

    // #431: DeserializeAsyncEnumerable<T> must respect UnmappedMemberHandling.Skip and Disallow
    [Fact]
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
        Assert.Equal(new[] { 42, 7 }, sync);

        var bytes = Encoding.UTF8.GetBytes(xml);
        var asyncItems = new List<int>();
        await using (var ms = new MemoryStream(bytes))
        {
            await foreach (var item in S.DeserializeAsyncEnumerable<int>(ms))
                asyncItems.Add(item);
        }
        Assert.Equal(sync, asyncItems);

        var disallow = new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
        await using (var ms = new MemoryStream(bytes))
        {
            await Assert.ThrowsAsync<XmlProcessingException>(async () =>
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
        Assert.Equal(new[] { 1 }, emptyExtraItems);

        await using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(selfClosingExtra)))
        {
            await Assert.ThrowsAsync<XmlProcessingException>(async () =>
            {
                await foreach (var _ in S.DeserializeAsyncEnumerable<int>(ms, disallow)) { }
            });
        }
    }

    public abstract class PolyAnimal { public int Age { get; set; } }
    public sealed class PolyDog : PolyAnimal { public string? Name { get; set; } }

    // #432: Empty polymorphic discriminator type="" throws XmlProcessingException with line/pos, not ArgumentException
    [Fact]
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
        var ex = Assert.Throws<XmlProcessingException>(() => S.Deserialize(xml, options, polyInfo));
        Assert.Contains("Unknown root discriminator", ex.Message, StringComparison.Ordinal);
        Assert.True(ex.LineNumber > 0);
        Assert.True(ex.LinePosition > 0);

        Assert.Throws<XmlProcessingException>(() => S.Deserialize(Encoding.UTF8.GetBytes(xml).AsSpan(), options, polyInfo));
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
    [Fact]
    public void FindConverter_frozen_cache_and_concurrent_factory_resolution_work()
    {
        var emptyOptions = new XmlSerializerOptions();
        emptyOptions.MakeReadOnly();
        Assert.Null(emptyOptions.FindConverter(typeof(int)));
        Assert.Null(emptyOptions.FindConverter(typeof(string)));

        var factory = new CountingConverterFactory();
        var options = new XmlSerializerOptions();
        options.Converters.Add(factory);
        options.MakeReadOnly();

        var resolved = new ConcurrentBag<XmlConverter>();
        Parallel.For(0, 64, _ =>
        {
            resolved.Add(options.FindConverter(typeof(int))!);
            Assert.Null(options.FindConverter(typeof(string)));
        });
        Assert.Single(resolved.Distinct(ReferenceEqualityComparer.Instance));
        int callsAfterWarm = factory.CreateCalls;
        Assert.True(callsAfterWarm >= 1);
        Assert.Same(resolved.First(), options.FindConverter(typeof(int)));
        Assert.Equal(callsAfterWarm, factory.CreateCalls);

        var recOptions = new XmlSerializerOptions();
        recOptions.Converters.Add(new RecursiveConverterFactory());
        recOptions.MakeReadOnly();
        Assert.Throws<InvalidOperationException>(() => recOptions.FindConverter(typeof(int)));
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
    [Fact]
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
            Assert.Equal(expected, ms.ToArray());
        }

        var textModel = new AsyncTextModel { Text = new string('a', 12_000) };
        byte[] expectedText = S.SerializeToUtf8Bytes(textModel);
        await using (var ms = new MemoryStream())
        {
            await S.SerializeAsync(ms, textModel);
            Assert.Equal(expectedText, ms.ToArray());
        }

        using var stage = new Utf8XmlStreamWriter.Stage(100);
        Assert.Equal(100, stage.Capacity);
        var span = stage.GetSpan(50);
        Assert.True(span.Length <= 100);
        stage.Advance(50);
        Assert.Equal(50, stage.Count);
        Assert.Throws<InvalidOperationException>(() => stage.GetSpan(51));
        Assert.Throws<InvalidOperationException>(() => stage.Advance(51));
        stage.Reset();
        Assert.Equal(0, stage.Count);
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
    [Fact]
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
            Assert.Equal(7, m.Alpha);
            Assert.Equal("hi", m.Beta);
        });

        var ambigWire = "<AmbiguousCaseModel><item>1</item><ITEM>2</ITEM></AmbiguousCaseModel>";
        var csRes = S.Deserialize<AmbiguousCaseModel>(ambigWire, cs)!;
        Assert.Equal(1, csRes.Lower);
        Assert.Equal(2, csRes.Upper);

        Assert.Throws<InvalidOperationException>(() => S.Deserialize<AmbiguousCaseModel>(ambigWire, ci));
        Assert.Throws<InvalidOperationException>(() => S.Deserialize<AmbiguousCaseModel>(ambigWire, ci));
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
    [Fact]
    public void Array_deserialization_and_lazy_cycle_tracking_preserve_contracts()
    {
        var ints = S.Deserialize<int[]>("<Array><Item>1</Item><Item>2</Item><Item>3</Item></Array>")!;
        Assert.Equal(new[] { 1, 2, 3 }, ints);
        Assert.Empty(S.Deserialize<int[]>("<Array />")!);

        var guids = new[] { Guid.NewGuid(), Guid.NewGuid() };
        var guidXml = S.Serialize(guids);
        Assert.Equal(guids, S.Deserialize<Guid[]>(guidXml)!);

        var imm = S.Deserialize<ImmutableArray<int>>("<ImmutableArray><Item>5</Item><Item>6</Item></ImmutableArray>");
        Assert.Equal(new[] { 5, 6 }, imm.ToArray());

        // DAG (shared flat leaf object) succeeds and allocates no spurious cycle error
        var shared = new CaseModel { Alpha = 9, Beta = "x" };
        var dag = new DagHolder { First = shared, Second = shared };
        var dagRoundTrip = S.Deserialize<DagHolder>(S.Serialize(dag))!;
        Assert.Equal(9, dagRoundTrip.First!.Alpha);
        Assert.Equal(9, dagRoundTrip.Second!.Alpha);

        // Actual cycle throws when IgnoreReferenceCycles=false, writes xsi:nil when true
        var node = new CycleNode { Value = 1 };
        node.Next = node;
        Assert.Throws<XmlProcessingException>(() => S.Serialize(node));
        string nilCycle = S.Serialize(node, new XmlSerializerOptions { IgnoreReferenceCycles = true });
        var rt = S.Deserialize<CycleNode>(nilCycle)!;
        Assert.Equal(1, rt.Value);
        Assert.Null(rt.Next);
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
    [Fact]
    public void Reflection_fields_getter_exceptions_and_cached_dictionary_entries_work()
    {
        var f = new S4FieldModel { Count = 11, Label = "hello" };
        string xml = S.Serialize(f);
        var f2 = S.Deserialize<S4FieldModel>(xml)!;
        Assert.Equal(11, f2.Count);
        Assert.Equal("hello", f2.Label);

        var getterEx = Assert.Throws<TargetInvocationException>(() => S.Serialize(new GetterThrows()));
        Assert.Same(GetterThrows.Boom, getterEx.InnerException);

        IReadOnlyDictionary<string, int> ro = new CustomReadOnlyDict<int>(new("a", 1), new("b", 2));
        var opts = new XmlSerializerOptions { DictionaryKeyPolicy = new UpperPolicy() };
        string d1 = S.Serialize(ro, opts);
        string d2 = S.Serialize(ro, opts);
        Assert.Equal(d1, d2);
        Assert.Contains("key=\"A\"", d1);
        Assert.Contains("key=\"B\"", d1);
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
    [Fact]
    public void Scalar_IsDefault_handles_all_supported_value_types_with_zero_allocations()
    {
        var allDefault = new AllScalarsDefaultModel();
        var omit = new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault };
        Assert.Equal("<AllScalarsDefaultModel />", S.Serialize(allDefault, omit));

        // -0.0f / -0.0d equal 0 in ValueType.Equals; NaN does not; Memory(Array.Empty) != default(Memory)
        Assert.True(Scalar.IsDefault(-0.0f, typeof(float)));
        Assert.True(Scalar.IsDefault(-0.0d, typeof(double)));
        Assert.False(Scalar.IsDefault(float.NaN, typeof(float)));
        Assert.False(Scalar.IsDefault(double.NaN, typeof(double)));
        Assert.True(Scalar.IsDefault(default(Memory<byte>), typeof(Memory<byte>)));
        Assert.False(Scalar.IsDefault(new Memory<byte>(Array.Empty<byte>()), typeof(Memory<byte>)));
        Assert.True(Scalar.IsDefault(default(ReadOnlyMemory<byte>), typeof(ReadOnlyMemory<byte>)));
        Assert.False(Scalar.IsDefault(new ReadOnlyMemory<byte>(Array.Empty<byte>()), typeof(ReadOnlyMemory<byte>)));
        Assert.True(Scalar.IsDefault(SmallByteEnum.Zero, typeof(SmallByteEnum)));
        Assert.False(Scalar.IsDefault(SmallByteEnum.One, typeof(SmallByteEnum)));
        Assert.True(Scalar.IsDefault(HugeUlongEnum.Zero, typeof(HugeUlongEnum)));
        Assert.False(Scalar.IsDefault(HugeUlongEnum.Max, typeof(HugeUlongEnum)));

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
        Assert.True(r1 && r2 && !r3 && r4 && r5);
        Assert.Equal(0, after - before);
    }

    // --- Adversarial Gate 2 regression tests for #430-#434 ---

    [Fact]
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
        var ex = Assert.Throws<XmlProcessingException>(() => S.Deserialize<DictOuter>(multiline));
        Assert.Equal(4, ex.LineNumber);
        Assert.True(ex.LinePosition > 1);

        Assert.Throws<XmlProcessingException>(() =>
            S.Deserialize<SortedDictionary<string, int>>("<SortedDictionary><Entry key=\"k\" /></SortedDictionary>"));
        Assert.Throws<XmlProcessingException>(() =>
            S.Deserialize<ImmutableDictionary<string, int>>("<ImmutableDictionary><Entry key=\"k\" /></ImmutableDictionary>"));
        Assert.Throws<XmlProcessingException>(() =>
            S.Deserialize<Dictionary<string, int>>("<Dictionary><Entry key=\"k\"></Entry><Value>123</Value></Dictionary>"));
        Assert.Throws<XmlProcessingException>(() =>
            S.Deserialize<Dictionary<string, int>>("<Dictionary><Entry key=\"k\"><Value>1</Value><Value>2</Value></Entry></Dictionary>"));

        const string validDict = "<Dictionary><Entry key=\"k\"><Value>123</Value></Entry></Dictionary>";
        var roundTrip = S.Deserialize<Dictionary<string, int>>(validDict)!;
        Assert.Equal(123, roundTrip["k"]);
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

    [Fact]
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
        Assert.Equal(new[] { 10, 20 }, expected);

        byte[] utf8 = Encoding.UTF8.GetBytes(complexXml);
        foreach (int chunkSize in new[] { utf8.Length, 3 })
        {
            var pub = new List<int>();
            await using (var s1 = new ChunkedReadStream(utf8, chunkSize))
            {
                await foreach (var x in S.DeserializeAsyncEnumerable<int>(s1))
                    pub.Add(x);
            }
            Assert.Equal(expected, pub);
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
                await Assert.ThrowsAsync<XmlProcessingException>(async () =>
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
            await Assert.ThrowsAsync<XmlProcessingException>(async () =>
            {
                await foreach (var _ in S.DeserializeAsyncEnumerable<int>(ms, disallow)) { }
            });
        }
    }

    [Fact]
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
        var emptyEx = Assert.Throws<XmlProcessingException>(() => S.Deserialize(emptyXml, options, polyInfo));
        Assert.Equal(2, emptyEx.LineNumber);
        Assert.True(emptyEx.LinePosition > 1);

        const string whitespaceXml = "<Animal xmlns:p='urn:system-text-xml:polymorphism:v1' p:type='  ' />";
        var wsEx = Assert.Throws<XmlProcessingException>(() => S.Deserialize(whitespaceXml, options, polyInfo));
        Assert.Equal(0, wsEx.LineNumber);
        Assert.Equal(1, wsEx.LinePosition);

        const string missingXml = "\n\n    <Animal xmlns:p='urn:system-text-xml:polymorphism:v1' p:type='Missing' />";
        var missingEx = Assert.Throws<XmlProcessingException>(() => S.Deserialize(missingXml, options, polyInfo));
        Assert.Equal(3, missingEx.LineNumber);
        Assert.True(missingEx.LinePosition > 1);
        Assert.Contains("Unknown root discriminator", missingEx.Message, StringComparison.Ordinal);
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

    [Fact]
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
                Assert.Fail("Unexpected converter.");
        }
        long a0 = GC.GetAllocatedBytesForCurrentThread();
        Assert.Equal(0, a0 - b0);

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
                Assert.Null(options.FindConverter(typeof(double)));
                Assert.Null(options.FindConverter(typeof(Guid)));
            }
            catch (Exception ex)
            {
                exceptions.Enqueue(ex);
            }
        })).ToArray();
        foreach (var t in threads) t.Start();
        foreach (var t in threads) t.Join();

        Assert.Empty(exceptions);
        Assert.Single(intConverters.Distinct(ReferenceEqualityComparer.Instance));
        Assert.Single(longConverters.Distinct(ReferenceEqualityComparer.Instance));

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
        Assert.Equal(0, a1 - b1);

        // Mutual recursion detected cleanly
        var mutual = new XmlSerializerOptions();
        mutual.Converters.Add(new MutualRecursiveFactory());
        mutual.MakeReadOnly();
        Assert.Throws<InvalidOperationException>(() => mutual.FindConverter(typeof(int)));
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

    [Fact]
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
        Assert.True(after - before < 128 * 1024, $"Expected no 1 MiB LOH allocation, actual bytes: {after - before}");

        // Fault and cancellation during async write must not corrupt pool or leave Stage broken
        await using (var faultStream = new FaultingAsyncStream(1))
        {
            await Assert.ThrowsAsync<IOException>(() => S.SerializeAsync(faultStream, small));
        }
        await using (var cancelStream = new FaultingAsyncStream(1, cancelInstead: true))
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => S.SerializeAsync(cancelStream, small));
        }

        // Large payload (> 4 KiB and > 100 KiB) matches sync exactly after faulted runs
        var large = new AsyncStageModel { Label = "big", Body = new string('x', 200_000), Count = 99 };
        byte[] expected = S.SerializeToUtf8Bytes(large);
        await using (var largeMs = new MemoryStream())
        {
            await S.SerializeAsync(largeMs, large);
            Assert.Equal(expected, largeMs.ToArray());
        }

        // Stage boundary checks and idempotent Dispose
        var stage = new Utf8XmlStreamWriter.Stage(5000);
        var sp0 = stage.GetSpan(0);
        Assert.True(sp0.Length >= 1);
        stage.Advance(3000);
        var sp1 = stage.GetSpan(2000);
        Assert.Equal(2000, sp1.Length);
        stage.Advance(2000);
        Assert.Equal(5000, stage.Count);
        Assert.Throws<ArgumentOutOfRangeException>(() => stage.GetSpan(-1));
        Assert.Throws<InvalidOperationException>(() => stage.GetSpan(1));
        Assert.Throws<InvalidOperationException>(() => stage.Advance(-1));
        Assert.Throws<InvalidOperationException>(() => stage.Advance(1));
        stage.Dispose();
        stage.Dispose();
        Assert.Equal(0, stage.Count);
    }

    [Fact]
    public void ValueType_arrays_and_nested_collection_cycles_work_and_flat_roots_avoid_HashSet()
    {
        var doubles = new[] { -0.0, 1.5, double.PositiveInfinity, double.NaN };
        var dtArray = new[] { new DateTime(2025, 1, 2, 3, 4, 5, DateTimeKind.Utc), new DateTime(2026, 6, 7, 8, 9, 10, DateTimeKind.Utc) };
        var largeInts = Enumerable.Range(0, 5000).ToArray();

        var rtDoubles = S.Deserialize<double[]>(S.Serialize(doubles))!;
        Assert.Equal(4, rtDoubles.Length);
        Assert.True(double.IsNegative(rtDoubles[0]));
        Assert.Equal(1.5, rtDoubles[1]);
        Assert.True(double.IsPositiveInfinity(rtDoubles[2]));
        Assert.True(double.IsNaN(rtDoubles[3]));
        Assert.Equal(dtArray, S.Deserialize<DateTime[]>(S.Serialize(dtArray))!);
        Assert.Equal(largeInts, S.Deserialize<int[]>(S.Serialize(largeInts))!);

        // Cycle through List<CycleNode> and Dictionary<string, CycleDictHolder?>
        var rootList = new List<CycleNode>();
        var listHolder = new CycleListHolder { Items = rootList };
        var child = new CycleNode { Value = 42 };
        rootList.Add(child);
        child.Next = child;
        Assert.Throws<XmlProcessingException>(() => S.Serialize(listHolder));
        string listCycleXml = S.Serialize(listHolder, new XmlSerializerOptions { IgnoreReferenceCycles = true });
        var rtListHolder = S.Deserialize<CycleListHolder>(listCycleXml)!;
        Assert.Single(rtListHolder.Items!);
        Assert.Equal(42, rtListHolder.Items![0].Value);
        Assert.Null(rtListHolder.Items[0].Next);

        var dictHolder = new CycleDictHolder();
        dictHolder.Map["self"] = dictHolder;
        Assert.Throws<XmlProcessingException>(() => S.Serialize(dictHolder));
        string dictCycleXml = S.Serialize(dictHolder, new XmlSerializerOptions { IgnoreReferenceCycles = true });
        var rtDict = S.Deserialize<CycleDictHolder>(dictCycleXml)!;
        Assert.Null(rtDict.Map["self"]);

        var flat = new FlatEmptyRoot();
        var nonFlat = new NonFlatRoot();
        var defaults = new XmlSerializerOptions();
        Assert.Equal("<FlatEmptyRoot><X>0</X></FlatEmptyRoot>"u8.ToArray(), S.SerializeToUtf8Bytes(flat, defaults));
        Assert.Equal("""<NonFlatRoot><X>0</X><Child xsi:nil="true" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" /></NonFlatRoot>"""u8.ToArray(),
            S.SerializeToUtf8Bytes(nonFlat, defaults));

        // The default reflection fast plans bypass WriteElementCore entirely.
        // Exercise the actual cycle-tracking branch. Omit the null child so
        // the nil element and namespace do not account for the difference.
        var opts = new XmlSerializerOptions { IgnoreReferenceCycles = true, IgnoreNullValues = true };
        var flatInfo = opts.GetTypeInfo(typeof(FlatEmptyRoot));
        var nestedInfo = opts.GetTypeInfo(typeof(NonFlatRoot));
        Assert.False(flatInfo.HasNonScalarElement);
        Assert.True(nestedInfo.HasNonScalarElement);
        Assert.Equal("<NonFlatRoot><X>0</X></NonFlatRoot>"u8.ToArray(), S.SerializeToUtf8Bytes(nonFlat, opts));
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
        Assert.Null(flatInfo.FastWritePlan);
        Assert.Null(nestedInfo.FastWritePlan);
        Assert.True(nestedBytes - flatBytes >= 100L * iterations,
            $"Expected flat root to skip HashSet<object> allocation (flat={flatBytes / iterations}, nonFlat={nestedBytes / iterations}).");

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



    [Fact]
    public void Reflection_ctor_setter_init_exceptions_and_nullable_fields_preserve_contracts()
    {
        var ctorEx = Assert.Throws<TargetInvocationException>(() => S.Deserialize<CtorThrows>("<CtorThrows />"));
        Assert.Same(CtorThrows.CtorBoom, ctorEx.InnerException);

        var setEx = Assert.Throws<TargetInvocationException>(() => S.Deserialize<SetterThrows>("<SetterThrows><Value>5</Value></SetterThrows>"));
        Assert.Same(SetterThrows.SetBoom, setEx.InnerException);

        var initEx = Assert.Throws<TargetInvocationException>(() => S.Deserialize<S4InitThrows>("<S4InitThrows><Value>5</Value></S4InitThrows>"));
        Assert.Same(S4InitThrows.InitBoom, initEx.InnerException);

        // Nullable value-type field via Expression.Field compiled delegate
        var m = S.Deserialize<S4NullableFieldModel>(
            "<S4NullableFieldModel><num xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"/><when>2025-05-06T07:08:09Z</when></S4NullableFieldModel>")!;
        Assert.Null(m.Num);
        Assert.Equal(new DateTime(2025, 5, 6, 7, 8, 9, DateTimeKind.Utc), m.When);
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<S4FieldModel>(
            "<S4FieldModel><count xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"/></S4FieldModel>"));

        // Non-IDictionary IReadOnlyDictionary with null value and null key check
        IReadOnlyDictionary<string, string?> roStr = new CustomReadOnlyDict<string?>(new("k1", "v1"), new("k2", null));
        string roXml = S.Serialize(roStr);
        Assert.Contains("key=\"k1\"", roXml);
        Assert.Contains("xsi:nil=\"true\"", roXml);

        IReadOnlyDictionary<string, int> badKey = new CustomReadOnlyDict<int>(new KeyValuePair<string, int>(null!, 1));
        Assert.Throws<ArgumentNullException>(() => S.Serialize(badKey));
    }

    [Fact]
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
                Assert.Equal(12, m.Alpha);
                Assert.Equal("ok", m.Beta);
            }
            catch (Exception ex) { errors.Enqueue(ex); }
        })).ToArray();
        foreach (var t in runners) t.Start();
        foreach (var t in runners) t.Join();
        Assert.Empty(errors);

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
        Assert.Equal(4, dog.Age);
        Assert.Equal("rex", dog.Name);

        // Concurrent ambiguous case-insensitive lookup consistently throws InvalidOperationException
        var ambigThreads = Enumerable.Range(0, threads).Select(_ => new Thread(() =>
        {
            try
            {
                barrier.SignalAndWait();
                Assert.Throws<InvalidOperationException>(() =>
                    S.Deserialize<AmbiguousCaseModel>("<AmbiguousCaseModel><item>1</item></AmbiguousCaseModel>", ci));
            }
            catch (Exception ex) { errors.Enqueue(ex); }
        })).ToArray();
        foreach (var t in ambigThreads) t.Start();
        foreach (var t in ambigThreads) t.Join();
        Assert.Empty(errors);
    }

    [Fact]
    public void Scalar_IsDefault_handles_negative_zero_decimal_scale_and_all_primitives_without_allocation()
    {
        Assert.True(Scalar.IsDefault(0.0m, typeof(decimal)));
        Assert.True(Scalar.IsDefault(0.00m, typeof(decimal)));
        Assert.False(Scalar.IsDefault(0.01m, typeof(decimal)));
        Assert.True(Scalar.IsDefault(default(Half), typeof(Half)));
        Assert.True(Scalar.IsDefault(-Half.Zero, typeof(Half)));
        Assert.False(Scalar.IsDefault(Half.NaN, typeof(Half)));
        Assert.True(Scalar.IsDefault(Int128.Zero, typeof(Int128)));
        Assert.True(Scalar.IsDefault(UInt128.Zero, typeof(UInt128)));
        Assert.True(Scalar.IsDefault(default(DateOnly), typeof(DateOnly)));
        Assert.True(Scalar.IsDefault(default(TimeOnly), typeof(TimeOnly)));
        Assert.True(Scalar.IsDefault(default(DateTime), typeof(DateTime)));
        Assert.True(Scalar.IsDefault(default(DateTimeOffset), typeof(DateTimeOffset)));
        Assert.True(Scalar.IsDefault(default(TimeSpan), typeof(TimeSpan)));
        Assert.True(Scalar.IsDefault('\0', typeof(char)));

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
            Assert.True(Scalar.IsDefault(zeroBoxes[i], types[i]));
        long after = GC.GetAllocatedBytesForCurrentThread();
        Assert.Equal(0, after - before);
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
