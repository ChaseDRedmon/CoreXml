using System.Text;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

[NonParallelizable]
public sealed class ReflectionFastPathTests
{
    public sealed class FastScalarDto
    {
        public int Id { get; set; }
        public long Big { get; set; }
        public bool Active { get; set; }
        public double Ratio { get; set; }
        public float Weight { get; set; }
        public decimal Price { get; set; }
        public DateTime Created { get; set; }
        public DateTimeOffset Updated { get; set; }
        public TimeSpan Duration { get; set; }
        public Guid Token { get; set; }
        public byte B { get; set; }
        public sbyte Sb { get; set; }
        public short S16 { get; set; }
        public ushort U16 { get; set; }
        public uint U32 { get; set; }
        public ulong U64 { get; set; }
        public string? Name { get; set; }
        public string?[]? Tags { get; set; }
    }

    public sealed class FastChild
    {
        public int Code { get; set; }
        public string? Label { get; set; }
    }

    public sealed class FastOrder
    {
        public int OrderId { get; set; }
        public string? Customer { get; set; }
        public FastChild? Primary { get; set; }
        public List<FastChild?>? Items { get; set; }
        public FastChild?[]? Extras { get; set; }
    }

    public sealed class FastAttributedDto
    {
        [XmlAttribute("id")]
        public int Id { get; set; }

        [XmlAttribute("tag")]
        public string? Tag { get; set; }

        public string? Title { get; set; }
        public int Count { get; set; }
    }

    [XmlRoot("record", Namespace = "urn:root")]
    public sealed class FastDefaultNsDto
    {
        [XmlElement("Id", Namespace = "urn:root")]
        public int Id { get; set; }

        [XmlElement("Name", Namespace = "urn:root")]
        public string Name { get; set; } = "";

        [XmlElement("Active", Namespace = "urn:root")]
        public bool Active { get; set; }
    }

    [XmlRoot("envelope", Namespace = "urn:outer")]
    public sealed class FastMixedNsOuterDto
    {
        [XmlElement("Same", Namespace = "urn:outer")]
        public int Same { get; set; }

        [XmlElement("Other", Namespace = "urn:other")]
        public string? Other { get; set; }

        [XmlElement("Plain", Namespace = "")]
        public bool Plain { get; set; }

        [XmlElement("Child", Namespace = "urn:outer")]
        public FastChild? Child { get; set; }
    }

    public class PolyBase
    {
        public int Id { get; set; }
    }

    public sealed class PolyDerived : PolyBase
    {
        public string Extra { get; set; } = "x";
    }

    public sealed class PolyContainer
    {
        public PolyBase? Item { get; set; }
        public List<PolyBase>? Items { get; set; }
    }

    public sealed class SideEffectCtorDto
    {
        public static int CtorCount;
        public int A { get; set; }
        public int B { get; set; }

        public SideEffectCtorDto()
        {
            CtorCount++;
        }
    }

    public sealed class SideEffectSetterDto
    {
        public static int SetterCount;
        private int _a;

        public int A
        {
            get => _a;
            set { SetterCount++; _a = value; }
        }

        public int B { get; set; }
    }

    public sealed class RequiredDto
    {
        [XmlRequired]
        public int Id { get; set; }
        public string? Name { get; set; }
    }

    [Test]
    public void ReflectionFastWriteAndRead_AllScalarsAndNested_MatchCoreWriterAcrossColdAndCompiledCalls()
    {
        var dto = new FastScalarDto
        {
            Id = 42,
            Big = -9_000_000_000_000L,
            Active = true,
            Ratio = 3.141592653589793,
            Weight = -12.5f,
            Price = 199.95m,
            Created = new DateTime(2026, 12, 9, 14, 30, 0, DateTimeKind.Utc),
            Updated = new DateTimeOffset(2026, 12, 9, 14, 30, 0, TimeSpan.FromHours(-5)),
            Duration = new TimeSpan(1, 2, 3, 4, 500),
            Token = Guid.Parse("12345678-9abc-def0-1234-56789abcdef0"),
            B = 250,
            Sb = -100,
            S16 = -30000,
            U16 = 60000,
            U32 = 4_000_000_000U,
            U64 = 18_000_000_000_000_000_000UL,
            Name = "Alpha & <Beta> \"Gamma\"",
            Tags = ["one", "", null, "two & three"]
        };

        // Reference output via CoreXmlWriter (bypasses ReflectionFastWrite).
        byte[] expectedBytes;
        using (var ms = new MemoryStream())
        {
            using (var w = XmlSerializerOptions.Default.CreateCandidateWriter(ms))
            {
                XmlSerializer.Serialize(w, dto);
            }
            expectedBytes = ms.ToArray();
        }
        string expectedStr = Encoding.UTF8.GetString(expectedBytes);

        // Call #1 (interpreted) through #5 (compiled DynamicMethod).
        for (int iter = 0; iter < 5; iter++)
        {
            byte[] utf8 = XmlSerializer.SerializeToUtf8Bytes(dto);
            utf8.ShouldBe(expectedBytes);

            string str = XmlSerializer.Serialize(dto);
            str.ShouldBe(expectedStr);

            using var stream = new MemoryStream();
            XmlSerializer.Serialize(stream, dto);
            stream.ToArray().ShouldBe(expectedBytes);

            FastScalarDto roundSpan = XmlSerializer.Deserialize<FastScalarDto>(utf8.AsSpan())!;
            FastScalarDto roundStr = XmlSerializer.Deserialize<FastScalarDto>(str)!;
            FastScalarDto roundChars = XmlSerializer.Deserialize<FastScalarDto>(str.AsSpan())!;
            stream.Position = 0;
            FastScalarDto roundStream = XmlSerializer.Deserialize<FastScalarDto>(stream)!;

            foreach (var r in new[] { roundSpan, roundStr, roundChars, roundStream })
            {
                r.Id.ShouldBe(dto.Id);
                r.Big.ShouldBe(dto.Big);
                r.Active.ShouldBe(dto.Active);
                r.Ratio.ShouldBe(dto.Ratio);
                r.Weight.ShouldBe(dto.Weight);
                r.Price.ShouldBe(dto.Price);
                r.Created.ShouldBe(dto.Created);
                r.Updated.ShouldBe(dto.Updated);
                r.Duration.ShouldBe(dto.Duration);
                r.Token.ShouldBe(dto.Token);
                r.B.ShouldBe(dto.B);
                r.Sb.ShouldBe(dto.Sb);
                r.S16.ShouldBe(dto.S16);
                r.U16.ShouldBe(dto.U16);
                r.U32.ShouldBe(dto.U32);
                r.U64.ShouldBe(dto.U64);
                r.Name.ShouldBe(dto.Name);
                r.Tags.ShouldBe(dto.Tags);
            }
        }
    }

    [Test]
    public void ReflectionFastWriteAndRead_NestedObjectsListsAndArrays_RoundTripAcrossWarmup()
    {
        var order = new FastOrder
        {
            OrderId = 7,
            Customer = "Ada",
            Primary = new FastChild { Code = 1, Label = "Main" },
            Items = [new FastChild { Code = 10, Label = "A" }, null, new FastChild { Code = 20, Label = "" }],
            Extras = [new FastChild { Code = 99, Label = "Z" }, null]
        };

        byte[] expectedBytes;
        using (var ms = new MemoryStream())
        {
            using (var w = XmlSerializerOptions.Default.CreateCandidateWriter(ms))
                XmlSerializer.Serialize(w, order);
            expectedBytes = ms.ToArray();
        }

        for (int iter = 0; iter < 5; iter++)
        {
            byte[] utf8 = XmlSerializer.SerializeToUtf8Bytes(order);
            utf8.ShouldBe(expectedBytes);

            FastOrder back = XmlSerializer.Deserialize<FastOrder>(utf8.AsSpan())!;
            back.OrderId.ShouldBe(7);
            back.Customer.ShouldBe("Ada");
            back.Primary.ShouldNotBeNull();
            back.Primary!.Code.ShouldBe(1);
            back.Primary.Label.ShouldBe("Main");
            back.Items.ShouldNotBeNull();
            back.Items!.Count.ShouldBe(3);
            back.Items[0]!.Code.ShouldBe(10);
            back.Items[1].ShouldBeNull();
            back.Items[2]!.Label.ShouldBe("");
            back.Extras.ShouldNotBeNull();
            back.Extras!.Length.ShouldBe(2);
            back.Extras[0]!.Code.ShouldBe(99);
            back.Extras[1].ShouldBeNull();
        }
    }

    [Test]
    public void ReflectionFastWriteAndRead_DefaultAndMixedNamespaces_PreserveChildEmptyNamespace()
    {
        var def = new FastDefaultNsDto { Id = 42, Name = "Ω & Co", Active = true };
        var mixed = new FastMixedNsOuterDto
        {
            Same = 7,
            Other = "W & D",
            Plain = false,
            Child = new FastChild { Code = 5, Label = "inner" }
        };

        byte[] expectedDef, expectedMixed;
        using (var ms = new MemoryStream())
        {
            using (var w = XmlSerializerOptions.Default.CreateCandidateWriter(ms))
                XmlSerializer.Serialize(w, def);
            expectedDef = ms.ToArray();
        }
        using (var ms = new MemoryStream())
        {
            using (var w = XmlSerializerOptions.Default.CreateCandidateWriter(ms))
                XmlSerializer.Serialize(w, mixed);
            expectedMixed = ms.ToArray();
        }

        for (int iter = 0; iter < 5; iter++)
        {
            byte[] defBytes = XmlSerializer.SerializeToUtf8Bytes(def);
            defBytes.ShouldBe(expectedDef);
            var defBack = XmlSerializer.Deserialize<FastDefaultNsDto>(defBytes.AsSpan())!;
            defBack.Id.ShouldBe(42);
            defBack.Name.ShouldBe("Ω & Co");
            defBack.Active.ShouldBeTrue();

            byte[] mixedBytes = XmlSerializer.SerializeToUtf8Bytes(mixed);
            mixedBytes.ShouldBe(expectedMixed);
            var mixedBack = XmlSerializer.Deserialize<FastMixedNsOuterDto>(mixedBytes.AsSpan())!;
            mixedBack.Same.ShouldBe(7);
            mixedBack.Other.ShouldBe("W & D");
            mixedBack.Plain.ShouldBeFalse();
            mixedBack.Child.ShouldNotBeNull();
            mixedBack.Child!.Code.ShouldBe(5);
            mixedBack.Child.Label.ShouldBe("inner");
        }
    }

    [Test]
    public void DenseEscapedText_WithSurrogatesStraddlingChunkBoundary_MatchesCoreWriterAndRoundTrips()
    {
        // Build a string where surrogate pairs sit right across index 511/512 in the dense escape chunker.
        var sb = new StringBuilder();
        sb.Append("a&b<c>d\re");
        while (sb.Length < 511) sb.Append("&<>");
        if (sb.Length > 511) sb.Length = 511;
        sb.Append("😀"); // Surrogate pair at 511-512!
        for (int i = 0; i < 400; i++) sb.Append("x&<>\rΩ😀");

        var dto = new FastScalarDto { Id = 1, Name = sb.ToString() };
        byte[] expectedBytes;
        using (var ms = new MemoryStream())
        {
            using (var w = XmlSerializerOptions.Default.CreateCandidateWriter(ms))
                XmlSerializer.Serialize(w, dto);
            expectedBytes = ms.ToArray();
        }

        byte[] actual = XmlSerializer.SerializeToUtf8Bytes(dto);
        actual.ShouldBe(expectedBytes);

        FastScalarDto back = XmlSerializer.Deserialize<FastScalarDto>(actual.AsSpan())!;
        back.Name.ShouldBe(dto.Name);
    }

    [Test]
    public void ReflectionFastWrite_IndentedAndIgnoreOptions_MatchCoreWriter()
    {
        var opts = new XmlSerializerOptions
        {
            WriteIndented = true,
            IndentCharacter = '\t',
            IndentSize = 1,
            NewLine = "\n",
            DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault
        };
        var dto = new FastAttributedDto { Id = 0, Tag = "k", Title = null, Count = 5 };

        byte[] expectedBytes;
        using (var ms = new MemoryStream())
        {
            using (var w = opts.CreateCandidateWriter(ms))
                XmlSerializer.Serialize(w, dto, opts);
            expectedBytes = ms.ToArray();
        }

        XmlSerializer.SerializeToUtf8Bytes(dto, opts).ShouldBe(expectedBytes);
        XmlSerializer.Serialize(dto, opts).ShouldBe(Encoding.UTF8.GetString(expectedBytes));
    }

    [Test]
    public void ReflectionFastWrite_Polymorphism_ThrowsNotSupportedOnColdAndCompiledCalls()
    {
        // Warm up PolyContainer and PolyBase to activate DynamicMethod.
        for (int i = 0; i < 4; i++)
        {
            _ = XmlSerializer.SerializeToUtf8Bytes(new PolyContainer
            {
                Item = new PolyBase { Id = i },
                Items = [new PolyBase { Id = i }]
            });
        }

        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => XmlSerializer.SerializeToUtf8Bytes<PolyBase>(new PolyDerived { Id = 1 }));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => XmlSerializer.SerializeToUtf8Bytes(new PolyContainer { Item = new PolyDerived { Id = 1 } }));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => XmlSerializer.SerializeToUtf8Bytes(new PolyContainer { Items = [new PolyDerived { Id = 1 }] }));
    }

    [Test]
    public void ReflectionFastRead_ImpureCtorAndSetter_PreserveSingleExecutionInvariantOnMalformedXml()
    {
        SideEffectCtorDto.CtorCount = 0;
        byte[] badCtorXml = Encoding.UTF8.GetBytes("<SideEffectCtorDto><A>1</A><B>not-an-int</B></SideEffectCtorDto>");
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => XmlSerializer.Deserialize<SideEffectCtorDto>(badCtorXml.AsSpan()));
        SideEffectCtorDto.CtorCount.ShouldBe(1);

        SideEffectCtorDto.CtorCount = 0;
        byte[] truncatedCtorXml = Encoding.UTF8.GetBytes("<SideEffectCtorDto><A>1</A><B>2</B>");
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<SideEffectCtorDto>(truncatedCtorXml.AsSpan()));
        SideEffectCtorDto.CtorCount.ShouldBe(1);

        SideEffectSetterDto.SetterCount = 0;
        byte[] badSetterXml = Encoding.UTF8.GetBytes("<SideEffectSetterDto><A>1</A><B>not-an-int</B></SideEffectSetterDto>");
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => XmlSerializer.Deserialize<SideEffectSetterDto>(badSetterXml.AsSpan()));
        SideEffectSetterDto.SetterCount.ShouldBe(1);
    }

    [Test]
    public void ReflectionFastPaths_ManualXmlTypeInfoLambdas_AreNeverBypassed()
    {
        int getCalls = 0;
        int setCalls = 0;
        var info = new XmlTypeInfo<FastChild>(
            "FastChild",
            () => new FastChild(),
            [
                new XmlPropertyInfo(
                    "Code",
                    typeof(int),
                    o => { getCalls++; return ((FastChild)o).Code + 100; },
                    (o, v) => { setCalls++; ((FastChild)o).Code = (int)v! + 1; },
                    XmlMemberKind.Element)
            ]);
        var opts = new XmlSerializerOptions();

        for (int i = 0; i < 4; i++)
        {
            string xml = XmlSerializer.Serialize(new FastChild { Code = 5 }, opts, info);
            xml.ShouldBe("<FastChild><Code>105</Code></FastChild>");
            FastChild read = XmlSerializer.Deserialize(xml, opts, info)!;
            read.Code.ShouldBe(106);
        }

        getCalls.ShouldBe(4);
        setCalls.ShouldBe(4);

        // Wrong-type manual getter still throws ArgumentException, not InvalidCastException.
        var badInfo = new XmlTypeInfo<FastChild>(
            "FastChild",
            () => new FastChild(),
            [
                new XmlPropertyInfo("Code", typeof(int), _ => "wrong-type", (_, _) => { }, XmlMemberKind.Element)
            ]);
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => XmlSerializer.Serialize(new FastChild(), opts, badInfo));
    }

    [Test]
    public void ReflectionFastRead_InvalidDocumentsAndSeekableStreamFallback_ThrowExactErrors()
    {
        // Warm up compiled reader.
        for (int i = 0; i < 4; i++)
            _ = XmlSerializer.Deserialize<FastChild>("<FastChild><Code>1</Code><Label>a</Label></FastChild>"u8);

        // Duplicate element
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            XmlSerializer.Deserialize<FastChild>("<FastChild><Code>1</Code><Code>2</Code></FastChild>"u8));

        // xsi:nil on non-nullable int
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            XmlSerializer.Deserialize<FastChild>("<FastChild><Code xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" /></FastChild>"u8));

        // Missing required member
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            XmlSerializer.Deserialize<RequiredDto>("<RequiredDto><Name>x</Name></RequiredDto>"u8));

        // Seekable stream with XML declaration (declines fast path, restores Position, succeeds via fallback)
        byte[] withDecl = Encoding.UTF8.GetBytes("<?xml version=\"1.0\" encoding=\"utf-8\"?><FastChild><Code>9</Code><Label>ok</Label></FastChild>");
        using var seekable = new NonPublicBufferStream(withDecl);
        FastChild parsed = XmlSerializer.Deserialize<FastChild>(seekable)!;
        parsed.Code.ShouldBe(9);
        parsed.Label.ShouldBe("ok");
    }

    public sealed class RecursiveCtorA
    {
        public int Value { get; set; }
        public RecursiveCtorA()
        {
            if (Value == -1) _ = new RecursiveCtorB();
        }
    }

    public sealed class RecursiveCtorB
    {
        public int Value { get; set; }
        public RecursiveCtorB()
        {
            if (Value == -1) _ = new RecursiveCtorA();
        }
    }

    private sealed class HandWrittenContext : XmlSerializerContext
    {
        public int CtorCalls;
        public int GetCalls;
        public int SetCalls;
        private readonly XmlTypeInfo<FastChild> _info;

        public HandWrittenContext()
        {
            _info = new XmlTypeInfo<FastChild>(
                "FastChild",
                () => { CtorCalls++; return new FastChild(); },
                [
                    new XmlPropertyInfo(
                        "Code",
                        typeof(int),
                        o => { GetCalls++; return ((FastChild)o).Code + 10; },
                        (o, v) => { SetCalls++; ((FastChild)o).Code = (int)v! + 2; },
                        XmlMemberKind.Element)
                ]);
        }

        public override XmlTypeInfo? GetTypeInfo(Type type) => type == typeof(FastChild) ? _info : null;
    }

    [Test]
    public void ReviewRegressions_HandWrittenContext_RecursiveCtor_GuidControlChars_And_GeneratedRootNs()
    {
        // 1. Hand-written XmlSerializerContext custom lambdas are never bypassed or double-executed across warmup.
        var customCtx = new HandWrittenContext();
        for (int i = 0; i < 4; i++)
        {
            string xml = XmlSerializer.Serialize(new FastChild { Code = 5 }, customCtx);
            xml.ShouldBe("<FastChild><Code>15</Code></FastChild>");
            FastChild read = XmlSerializer.Deserialize<FastChild>(Encoding.UTF8.GetBytes("<FastChild><Code>5</Code></FastChild>").AsSpan(), customCtx)!;
            read.Code.ShouldBe(7);
        }
        customCtx.CtorCalls.ShouldBe(4);
        customCtx.GetCalls.ShouldBe(4);
        customCtx.SetCalls.ShouldBe(4);

        // Malformed XML must still execute custom factory at most once (single-execution invariant).
        int beforeCtor = customCtx.CtorCalls;
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() =>
            XmlSerializer.Deserialize<FastChild>("<FastChild><Code>bad</Code></FastChild>"u8, customCtx));
        customCtx.CtorCalls.ShouldBe(beforeCtor + 1);

        // 2. Mutually recursive constructor IL does not stack-overflow IsPureConstructor.
        RecursiveCtorA rec = XmlSerializer.Deserialize<RecursiveCtorA>("<RecursiveCtorA><Value>3</Value></RecursiveCtorA>"u8)!;
        rec.Value.ShouldBe(3);

        // 3. FastXmlReader.TryReadGuid rejects illegal XML 1.0 control bytes 0x0B (VT) and 0x0C (FF).
        string guid = "12345678-9abc-def0-1234-56789abcdef0";
        foreach (byte badCtrl in new byte[] { 0x0B, 0x0C })
        {
            byte[] badGuidXml = Encoding.UTF8.GetBytes($"<FastScalarDto><Token>{(char)badCtrl}{guid}</Token></FastScalarDto>");
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<FastScalarDto>(badGuidXml.AsSpan()));
        }

        // 4. Generated root-namespaced context rejects missing/wrong root namespace and emits xmlns="" on nil empty-ns child.
        var rootNsItem = new ReviewRootNsItem { Id = 7, UnqualifiedNull = null };
        string reflXml = XmlSerializer.Serialize(rootNsItem);
        string genXml = XmlSerializer.Serialize(rootNsItem, ReviewRootNsContext.Default);
        genXml.ShouldBe(reflXml);
        genXml.ShouldContain("xmlns=\"\"",Shouldly.Case.Sensitive);

        (ReviewRootNsContext.Default.TryDeserialize(typeof(ReviewRootNsItem), Encoding.UTF8.GetBytes(genXml), out object? okObj)).ShouldBeTrue();
        var okItem = okObj.ShouldBeOfType<ReviewRootNsItem>();
        okItem.Id.ShouldBe(7);
        okItem.UnqualifiedNull.ShouldBeNull();

        // Missing root namespace MUST NOT pass generated TryDeserialize and MUST throw XmlProcessingException!
        byte[] missingNsXml = Encoding.UTF8.GetBytes("<rev><Id>7</Id></rev>");
        (ReviewRootNsContext.Default.TryDeserialize(typeof(ReviewRootNsItem), missingNsXml, out _)).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<ReviewRootNsItem>(missingNsXml.AsSpan(), ReviewRootNsContext.Default));

        // 5. Illegal U+FFFE/U+FFFF namespace URI throws instead of emitting ill-formed UTF-8.
        var badNsInfo = new XmlTypeInfo<FastChild>("FastChild", () => new FastChild(), [], "\uFFFE");
        Should.Throw<Exception>(() => XmlSerializer.SerializeToUtf8Bytes(new FastChild(), new XmlSerializerOptions(), badNsInfo));
    }

    [Test]
    public async Task Review460_LegacyIgnoreNullValues_vs_WhenWritingNull_And_BoundedPipeWriterNestedBudget()
    {
        // 1. Legacy IgnoreNullValues omits null value-type getter, while DefaultIgnoreCondition.WhenWritingNull throws.
        var typeInfo = new XmlTypeInfo<FastChild>(
            "FastChild",
            static () => new FastChild(),
            [
                new XmlPropertyInfo("Code", typeof(int), static _ => null, static (o, v) => ((FastChild)o).Code = (int)v!),
                new XmlPropertyInfo("Label", typeof(string), static o => ((FastChild)o).Label, static (o, v) => ((FastChild)o).Label = (string)v!)
            ]);
        var resolver = new SingleTypeResolver(typeInfo);

        var legacyOpts = new XmlSerializerOptions { TypeInfoResolver = resolver, IgnoreNullValues = true };
        string legacyXml = XmlSerializer.Serialize(new FastChild { Label = "ok" }, legacyOpts);
        legacyXml.ShouldBe("<FastChild><Label>ok</Label></FastChild>");

        var whenNullOpts = new XmlSerializerOptions { TypeInfoResolver = resolver, DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull };
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => XmlSerializer.Serialize(new FastChild { Label = "ok" }, whenNullOpts));

        // 2. Nested collection whose aggregate size exceeds DefaultBufferSize MUST flush incrementally on PipeWriter
        // (regression for shared ref-budget tracking in EstimateWithinBudget).
        var bigNested = new FastOrder
        {
            OrderId = 1,
            Customer = "big",
            Items = Enumerable.Range(0, 120)
                .Select(i => (FastChild?)new FastChild { Code = i, Label = new string('x', 500) })
                .ToList()
        };
        var pipe = new System.IO.Pipelines.Pipe(new System.IO.Pipelines.PipeOptions(pauseWriterThreshold: 16 * 1024, resumeWriterThreshold: 8 * 1024));
        int readChunks = 0;
        long totalBytes = 0;
        Task drain = Task.Run(async () =>
        {
            while (true)
            {
                var r = await pipe.Reader.ReadAsync();
                totalBytes += r.Buffer.Length;
                readChunks++;
                pipe.Reader.AdvanceTo(r.Buffer.End);
                if (r.IsCompleted) break;
            }
            await pipe.Reader.CompleteAsync();
        });
        await XmlSerializer.SerializeAsync(pipe.Writer, bigNested, new XmlSerializerOptions { DefaultBufferSize = 4096 });
        await pipe.Writer.CompleteAsync();
        await drain;
        (totalBytes > 60_000).ShouldBeTrue();
        (readChunks >= 3).ShouldBeTrue($"Expected incremental flushes on PipeWriter, got {readChunks} read(s).");
    }

    [Test]
    public void CompiledReader_handles_unwrapped_collections_and_XmlText_byte_array_including_self_closing()
    {
        byte[] payload = [0xDE, 0xAD, 0xBE, 0xEF, 0x42];
        var model = new CompiledUnwrappedAndTextRoot
        {
            Tags = ["alpha", "beta"],
            TagArray = ["x", "y"],
            Docs =
            [
                new CompiledBinaryTextDoc { Id = "d1", Content = payload },
                new CompiledBinaryTextDoc { Id = "d2", Content = [] },
            ],
            DocArray =
            [
                new CompiledBinaryTextDoc { Id = "a1", Content = [1, 2, 3] },
            ],
        };

        byte[] wire = XmlSerializer.SerializeToUtf8Bytes(model);
        var options = new XmlSerializerOptions();

        // Execute 5 times so HitCount >= 2 triggers DynamicMethod JIT compilation on both root and child plans.
        for (int iter = 0; iter < 5; iter++)
        {
            CoreXml.Internal.ReflectionFastRead.TryDeserializeSpan(
                wire, typeof(CompiledUnwrappedAndTextRoot), options, null, out object? obj).ShouldBeTrue();
            var parsed = obj.ShouldBeOfType<CompiledUnwrappedAndTextRoot>();
            parsed.Tags.ShouldBe(["alpha", "beta"]);
            parsed.TagArray.ShouldBe(["x", "y"]);
            parsed.Docs.Count.ShouldBe(2);
            parsed.Docs[0].Id.ShouldBe("d1");
            parsed.Docs[0].Content.ShouldBe(payload);
            parsed.Docs[1].Id.ShouldBe("d2");
            parsed.Docs[1].Content.ShouldBeEmpty();
            parsed.DocArray.ShouldHaveSingleItem();
            parsed.DocArray[0].Id.ShouldBe("a1");
            parsed.DocArray[0].Content.ShouldBe([1, 2, 3]);
        }

        // Self-closing [XmlText] byte[] element must decode to empty byte[].
        byte[] selfClosingWire = "<CompiledUnwrappedAndTextRoot><Doc id=\"empty\" /></CompiledUnwrappedAndTextRoot>"u8.ToArray();
        CoreXml.Internal.ReflectionFastRead.TryDeserializeSpan(
            selfClosingWire, typeof(CompiledUnwrappedAndTextRoot), options, null, out object? emptyObj).ShouldBeTrue();
        var emptyParsed = emptyObj.ShouldBeOfType<CompiledUnwrappedAndTextRoot>();
        var single = emptyParsed.Docs.ShouldHaveSingleItem();
        single.Id.ShouldBe("empty");
        single.Content.ShouldBeEmpty();
    }

    private sealed class SingleTypeResolver(XmlTypeInfo info) : IXmlTypeInfoResolver
    {
        public XmlTypeInfo? GetTypeInfo(Type type) => type == info.Type ? info : null;
    }

    private sealed class NonPublicBufferStream(byte[] data) : Stream
    {
        private int _pos;
        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => data.Length;
        public override long Position
        {
            get => _pos;
            set => _pos = (int)value;
        }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count)
        {
            int n = Math.Min(count, data.Length - _pos);
            Array.Copy(data, _pos, buffer, offset, n);
            _pos += n;
            return n;
        }
        public override long Seek(long offset, SeekOrigin origin)
        {
            _pos = origin switch
            {
                SeekOrigin.Begin => (int)offset,
                SeekOrigin.Current => _pos + (int)offset,
                SeekOrigin.End => data.Length + (int)offset,
                _ => throw new ArgumentOutOfRangeException(nameof(origin))
            };
            return _pos;
        }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

[XmlRoot("rev", Namespace = "urn:review-ns")]
public sealed class ReviewRootNsItem
{
    [XmlElement("Id", Namespace = "urn:review-ns")]
    public int Id { get; set; }

    [XmlElement("UnqualifiedNull", Namespace = "")]
    public string? UnqualifiedNull { get; set; }
}

[XmlSerializable(typeof(ReviewRootNsItem))]
public partial class ReviewRootNsContext : XmlSerializerContext
{
}

public sealed class CompiledBinaryTextDoc
{
    [XmlAttribute("id")]
    public string Id { get; set; } = "";

    [XmlText]
    public byte[] Content { get; set; } = [];
}

public sealed class CompiledUnwrappedAndTextRoot
{
    [XmlElement("Tag", IsUnwrapped = true)]
    public List<string> Tags { get; set; } = [];

    [XmlElement("ArrTag", IsUnwrapped = true)]
    public string[] TagArray { get; set; } = [];

    [XmlElement("Doc", IsUnwrapped = true)]
    public List<CompiledBinaryTextDoc> Docs { get; set; } = [];

    [XmlElement("ArrDoc", IsUnwrapped = true)]
    public CompiledBinaryTextDoc[] DocArray { get; set; } = [];
}
