using System.IO.Pipelines;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using Xunit;

namespace System.Text.Xml.Tests;

public sealed class UnionContractsTests
{
    public sealed class ManualCat
    {
        public string Name { get; set; } = string.Empty;
        public int Lives { get; set; }
    }

    public sealed class ManualDog
    {
        public string Breed { get; set; } = string.Empty;
        public bool GoodBoy { get; set; }
    }

    [XmlRoot("Record", Namespace = "urn:stx:union:ns")]
    public sealed class NamespacedPayload
    {
        [XmlAttribute("id")]
        public string Id { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
    }

    public readonly struct ManualPetUnion
    {
        private readonly object? _value;
        private readonly Type? _caseType;

        public ManualPetUnion(ManualCat cat) { _value = cat; _caseType = typeof(ManualCat); }
        public ManualPetUnion(ManualDog dog) { _value = dog; _caseType = typeof(ManualDog); }
        public ManualPetUnion(string? note) { _value = note; _caseType = typeof(string); }

        public Type? CaseType => _caseType;
        public object? Value => _value;
    }

    public sealed class ManualPetContainer
    {
        public ManualPetUnion Pet { get; set; }
        public ManualPetUnion? OptionalPet { get; set; }
    }

    public sealed class OuterWrapper
    {
        public ManualPetContainer Inner { get; set; } = new();
    }

    public sealed class ManualClassUnion
    {
        public ManualClassUnion(ManualCat cat) { CaseType = typeof(ManualCat); Value = cat; }
        public ManualClassUnion(ManualDog dog) { CaseType = typeof(ManualDog); Value = dog; }
        public Type? CaseType { get; }
        public object? Value { get; }
    }

    public sealed class ClassUnionHolder
    {
        public ManualClassUnion? Union { get; set; }
    }

    private sealed class ManualPetResolver : IXmlTypeInfoResolver
    {
        private readonly XmlTypeInfo<ManualCat> _cat = new(
            "ManualCat",
            static () => new ManualCat(),
            [
                new XmlPropertyInfo("Name", typeof(string), static o => ((ManualCat)o).Name, static (o, v) => ((ManualCat)o).Name = (string)v!),
                new XmlPropertyInfo("Lives", typeof(int), static o => ((ManualCat)o).Lives, static (o, v) => ((ManualCat)o).Lives = (int)v!),
            ]);

        private readonly XmlTypeInfo<ManualDog> _dog = new(
            "ManualDog",
            static () => new ManualDog(),
            [
                new XmlPropertyInfo("Breed", typeof(string), static o => ((ManualDog)o).Breed, static (o, v) => ((ManualDog)o).Breed = (string)v!),
                new XmlPropertyInfo("GoodBoy", typeof(bool), static o => ((ManualDog)o).GoodBoy, static (o, v) => ((ManualDog)o).GoodBoy = (bool)v!),
            ]);

        private readonly XmlTypeInfo<ManualPetUnion> _pet;
        private readonly XmlTypeInfo<ManualPetContainer> _container;
        private readonly XmlTypeInfo<OuterWrapper> _outer;
        private readonly XmlTypeInfo<ManualClassUnion> _classUnion;
        private readonly XmlTypeInfo<ClassUnionHolder> _classHolder;

        public ManualPetResolver(
            XmlUnionRepresentation representation = XmlUnionRepresentation.Tagged,
            XmlUnionTypeClassifierFactory? factory = null,
            Func<XmlUnionCandidateInfo, XmlUnionClassifierContext, Type?>? classifier = null,
            string? discName = null,
            string? discNs = null)
        {
            _pet = XmlTypeInfo.CreateUnion(
                "Pet",
                [
                    new XmlUnionCaseInfo(typeof(ManualCat), "ManualCat"),
                    new XmlUnionCaseInfo(typeof(ManualDog), "ManualDog"),
                    new XmlUnionCaseInfo(typeof(string), "Note", isNullable: true),
                ],
                static (t, v) =>
                    t == typeof(ManualCat) ? new ManualPetUnion((ManualCat)v!) :
                    t == typeof(ManualDog) ? new ManualPetUnion((ManualDog)v!) :
                    t == typeof(string) ? new ManualPetUnion((string?)v) :
                    throw new NotSupportedException($"Unexpected case {t}"),
                static u => (u.CaseType, u.Value),
                representation: representation,
                classifierFactory: factory,
                classifier: classifier,
                discriminatorAttributeName: discName,
                discriminatorNamespace: discNs);

            _container = new XmlTypeInfo<ManualPetContainer>(
                "Container",
                static () => new ManualPetContainer(),
                [
                    new XmlPropertyInfo("Pet", typeof(ManualPetUnion), static o => ((ManualPetContainer)o).Pet, static (o, v) => ((ManualPetContainer)o).Pet = (ManualPetUnion)v!),
                    new XmlPropertyInfo("OptionalPet", typeof(ManualPetUnion?), static o => ((ManualPetContainer)o).OptionalPet, static (o, v) => ((ManualPetContainer)o).OptionalPet = (ManualPetUnion?)v),
                ]);

            _outer = new XmlTypeInfo<OuterWrapper>(
                "OuterWrapper",
                static () => new OuterWrapper(),
                [
                    new XmlPropertyInfo("Inner", typeof(ManualPetContainer), static o => ((OuterWrapper)o).Inner, static (o, v) => ((OuterWrapper)o).Inner = (ManualPetContainer)v!),
                ]);

            _classUnion = XmlTypeInfo.CreateUnion(
                "ClassUnion",
                [
                    new XmlUnionCaseInfo(typeof(ManualCat), "ManualCat"),
                    new XmlUnionCaseInfo(typeof(ManualDog), "ManualDog"),
                ],
                static (t, v) => t == typeof(ManualCat) ? new ManualClassUnion((ManualCat)v!) : new ManualClassUnion((ManualDog)v!),
                static u => (u.CaseType, u.Value));

            _classHolder = new XmlTypeInfo<ClassUnionHolder>(
                "ClassUnionHolder",
                static () => new ClassUnionHolder(),
                [
                    new XmlPropertyInfo("Union", typeof(ManualClassUnion), static o => ((ClassUnionHolder)o).Union, static (o, v) => ((ClassUnionHolder)o).Union = (ManualClassUnion?)v),
                ]);
        }

        public XmlTypeInfo? GetTypeInfo(Type type)
        {
            if (type == typeof(ManualPetUnion)) return _pet;
            if (type == typeof(ManualCat)) return _cat;
            if (type == typeof(ManualDog)) return _dog;
            if (type == typeof(ManualPetContainer)) return _container;
            if (type == typeof(OuterWrapper)) return _outer;
            if (type == typeof(ManualClassUnion)) return _classUnion;
            if (type == typeof(ClassUnionHolder)) return _classHolder;
            return null;
        }
    }

    private sealed class AlwaysDogClassifierFactory : XmlUnionTypeClassifierFactory
    {
        public int Invocations { get; private set; }
        public override bool CanClassify(XmlUnionClassifierContext context) => context.UnionType == typeof(ManualPetUnion);
        public override XmlUnionTypeClassifier CreateClassifier(XmlUnionClassifierContext context) => new Impl(this);

        private sealed class Impl(AlwaysDogClassifierFactory owner) : XmlUnionTypeClassifier
        {
            public override Type? Classify(XmlUnionCandidateInfo candidate, XmlUnionClassifierContext context)
            {
                owner.Invocations++;
                return typeof(ManualDog);
            }
        }
    }

    private sealed class AlwaysCatClassifierFactory : XmlUnionTypeClassifierFactory
    {
        public int Invocations { get; private set; }
        public override bool CanClassify(XmlUnionClassifierContext context) => context.UnionType == typeof(ManualPetUnion);
        public override XmlUnionTypeClassifier CreateClassifier(XmlUnionClassifierContext context) => new Impl(this);

        private sealed class Impl(AlwaysCatClassifierFactory owner) : XmlUnionTypeClassifier
        {
            public override Type? Classify(XmlUnionCandidateInfo candidate, XmlUnionClassifierContext context)
            {
                owner.Invocations++;
                return typeof(ManualCat);
            }
        }
    }

    [Fact]
    public void Schema_projection_rejects_class_unions_even_with_an_empty_member_snapshot()
    {
        var union = new ManualPetResolver().GetTypeInfo(typeof(ManualClassUnion))!;
        Assert.True(union.IsUnion);
        Assert.Empty(union.Properties);
        var options = new XmlSerializerOptions();
        Assert.Throws<NotSupportedException>(() => Schema.XmlSchemaProjection.Export(union, options));
        Assert.True(options.IsReadOnly);
    }

    [Fact]
    public void ManualUnion_Tagged_RoundTrips_Object_Scalar_Default_And_Null_WithReflectionDisabled()
    {
        var options = new XmlSerializerOptions
        {
            TypeInfoResolver = new ManualPetResolver(),
        };

        var catXml = XmlSerializer.Serialize(new ManualPetUnion(new ManualCat { Name = "Milo", Lives = 9 }), options);
        Assert.Equal("<Pet><ManualCat><Name>Milo</Name><Lives>9</Lives></ManualCat></Pet>", catXml);
        var catBack = XmlSerializer.Deserialize<ManualPetUnion>(catXml, options);
        Assert.Equal(typeof(ManualCat), catBack.CaseType);
        var catVal = Assert.IsType<ManualCat>(catBack.Value);
        Assert.Equal("Milo", catVal.Name);
        Assert.Equal(9, catVal.Lives);

        var noteXml = XmlSerializer.Serialize(new ManualPetUnion("hello"), options);
        Assert.Equal("<Pet><Note>hello</Note></Pet>", noteXml);
        var noteBack = XmlSerializer.Deserialize<ManualPetUnion>(noteXml, options);
        Assert.Equal(typeof(string), noteBack.CaseType);
        Assert.Equal("hello", noteBack.Value);

        // default(ManualPetUnion) -> xsi:nil="true", reads back via first nullable case (string?)
        var defaultXml = XmlSerializer.Serialize(default(ManualPetUnion), options);
        Assert.Contains("nil=\"true\"", defaultXml, StringComparison.Ordinal);
        var defaultBack = XmlSerializer.Deserialize<ManualPetUnion>(defaultXml, options);
        Assert.Equal(typeof(string), defaultBack.CaseType);
        Assert.Null(defaultBack.Value);

        // Container with both non-nullable and Nullable<ManualPetUnion>
        var container = new ManualPetContainer
        {
            Pet = new ManualPetUnion(new ManualDog { Breed = "Corgi", GoodBoy = true }),
            OptionalPet = null,
        };
        var containerXml = XmlSerializer.Serialize(container, options);
        var containerBack = XmlSerializer.Deserialize<ManualPetContainer>(containerXml, options);
        Assert.NotNull(containerBack);
        Assert.Equal(typeof(ManualDog), containerBack!.Pet.CaseType);
        Assert.Equal("Corgi", Assert.IsType<ManualDog>(containerBack.Pet.Value).Breed);
        Assert.Null(containerBack.OptionalPet);
    }

    [Fact]
    public void SharedUnionMetadata_AllowsTransientOptionsToBeCollected()
    {
        var info = (XmlTypeInfo<ManualPetUnion>)new ManualPetResolver().GetTypeInfo(typeof(ManualPetUnion))!;
        WeakReference reference = SerializeWithTransientOptions(info);

        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true);
        Assert.False(reference.IsAlive);
        GC.KeepAlive(info);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference SerializeWithTransientOptions(XmlTypeInfo<ManualPetUnion> info)
    {
        var options = new XmlSerializerOptions();
        Assert.Equal("<Pet><Note>hello</Note></Pet>", XmlSerializer.Serialize(new ManualPetUnion("hello"), options, info));
        return new WeakReference(options);
    }

    [Fact]
    public void ManualUnion_Tagged_RejectsUnknownMissingAndExtraCaseElements()
    {
        var options = new XmlSerializerOptions
        {
            TypeInfoResolver = new ManualPetResolver(),
        };

        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<ManualPetUnion>("<Pet><Unknown /></Pet>", options));
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<ManualPetUnion>("<Pet />", options));
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<ManualPetUnion>("<Pet><ManualCat><Name>A</Name><Lives>1</Lives></ManualCat><ManualDog><Breed>B</Breed><GoodBoy>true</GoodBoy></ManualDog></Pet>", options));
    }

    [Fact]
    public void ManualUnion_DiscriminatorAttribute_SupportsDefault_XsiType_AndCustomNames()
    {
        // 1. Default custom discriminator namespace
        var defaultDiscOptions = new XmlSerializerOptions
        {
            TypeInfoResolver = new ManualPetResolver(XmlUnionRepresentation.DiscriminatorAttribute),
        };
        string xml1 = XmlSerializer.Serialize(new ManualPetUnion(new ManualCat { Name = "Luna", Lives = 7 }), defaultDiscOptions);
        Assert.Contains("ManualCat", xml1, StringComparison.Ordinal);
        var back1 = XmlSerializer.Deserialize<ManualPetUnion>(xml1, defaultDiscOptions);
        Assert.Equal("Luna", Assert.IsType<ManualCat>(back1.Value).Name);

        // Scalar case under DiscriminatorAttribute
        string scalarXml = XmlSerializer.Serialize(new ManualPetUnion("direct text"), defaultDiscOptions);
        var scalarBack = XmlSerializer.Deserialize<ManualPetUnion>(scalarXml, defaultDiscOptions);
        Assert.Equal("direct text", Assert.IsType<string>(scalarBack.Value));

        // 2. UseXsiTypeDiscriminator = true
        var xsiOptions = new XmlSerializerOptions
        {
            TypeInfoResolver = new ManualPetResolver(XmlUnionRepresentation.DiscriminatorAttribute),
            UseXsiTypeDiscriminator = true,
        };
        string xml2 = XmlSerializer.Serialize(new ManualPetUnion(new ManualDog { Breed = "Husky", GoodBoy = true }), xsiOptions);
        Assert.Contains("xsi:type=\"ManualDog\"", xml2, StringComparison.Ordinal);
        var back2 = XmlSerializer.Deserialize<ManualPetUnion>(xml2, xsiOptions);
        Assert.Equal("Husky", Assert.IsType<ManualDog>(back2.Value).Breed);

        // 3. Custom discriminator attribute name (unqualified)
        var customDiscOptions = new XmlSerializerOptions
        {
            TypeInfoResolver = new ManualPetResolver(XmlUnionRepresentation.DiscriminatorAttribute, discName: "kind", discNs: ""),
        };
        string xml3 = XmlSerializer.Serialize(new ManualPetUnion(new ManualCat { Name = "Cleo", Lives = 9 }), customDiscOptions);
        Assert.Contains("kind=\"ManualCat\"", xml3, StringComparison.Ordinal);
        var back3 = XmlSerializer.Deserialize<ManualPetUnion>(xml3, customDiscOptions);
        Assert.Equal("Cleo", Assert.IsType<ManualCat>(back3.Value).Name);

        // Missing or unknown discriminator throws
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<ManualPetUnion>("<Pet><Name>Cleo</Name></Pet>", customDiscOptions));
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<ManualPetUnion>("<Pet kind=\"Bird\"><Name>Tweety</Name></Pet>", customDiscOptions));
    }

    [Fact]
    public void ManualUnion_Unwrapped_StructuralClassifier_DisambiguatesObjectAndScalar_AndRejectsAmbiguous()
    {
        var options = new XmlSerializerOptions
        {
            TypeInfoResolver = new ManualPetResolver(
                XmlUnionRepresentation.Unwrapped,
                factory: new XmlUnionStructuralClassifier()),
        };

        string catXml = XmlSerializer.Serialize(new ManualPetUnion(new ManualCat { Name = "Mochi", Lives = 9 }), options);
        Assert.Equal("<Pet><Name>Mochi</Name><Lives>9</Lives></Pet>", catXml);
        var catBack = XmlSerializer.Deserialize<ManualPetUnion>(catXml, options);
        Assert.Equal("Mochi", Assert.IsType<ManualCat>(catBack.Value).Name);

        string dogXml = XmlSerializer.Serialize(new ManualPetUnion(new ManualDog { Breed = "Beagle", GoodBoy = true }), options);
        Assert.Equal("<Pet><Breed>Beagle</Breed><GoodBoy>true</GoodBoy></Pet>", dogXml);
        var dogBack = XmlSerializer.Deserialize<ManualPetUnion>(dogXml, options);
        Assert.Equal("Beagle", Assert.IsType<ManualDog>(dogBack.Value).Breed);

        string textXml = XmlSerializer.Serialize(new ManualPetUnion("scalar note"), options);
        Assert.Equal("<Pet>scalar note</Pet>", textXml);
        var textBack = XmlSerializer.Deserialize<ManualPetUnion>(textXml, options);
        Assert.Equal("scalar note", Assert.IsType<string>(textBack.Value));

        // Ambiguous empty element matches ManualCat, ManualDog, and string -> throws
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<ManualPetUnion>("<Pet />", options));
        // Unknown child element matches nothing -> throws
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<ManualPetUnion>("<Pet><UnknownField>1</UnknownField></Pet>", options));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(10)]
    [InlineData(100)]
    [InlineData(1000)]
    public void Unwrapped_union_classifies_fragmented_text_once_and_replays_it_in_order(int count)
    {
        var content = new StringBuilder();
        var expected = new StringBuilder();
        for (int i = 0; i < count; i++)
        {
            if (i % 2 == 0)
            {
                content.Append("<![CDATA[a<😀]]>");
                expected.Append("a<😀");
            }
            else
            {
                content.Append("&amp;b");
                expected.Append("&b");
            }
        }

        string xml = "<Pet>" + content + "</Pet>";
        string text = expected.ToString();
        int calls = 0;
        var resolver = new ManualPetResolver(XmlUnionRepresentation.Unwrapped, classifier: (candidate, _) =>
        {
            calls++;
            Assert.True(candidate.HasNonWhitespaceText);
            Assert.Equal(text, candidate.TextValue);
            return typeof(string);
        });
        var options = new XmlSerializerOptions { TypeInfoResolver = resolver };
        var pet = XmlSerializer.Deserialize<ManualPetUnion>(xml, options);
        Assert.Equal(text, Assert.IsType<string>(pet.Value));
        Assert.Equal(1, calls);

        var limited = new XmlSerializerOptions { TypeInfoResolver = resolver, MaxCharactersInDocument = xml.Length - 1 };
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<ManualPetUnion>(xml, limited));
        Assert.Equal(1, calls);
    }

    [Fact]
    public void Union_classifier_excludes_child_text_and_blank_nodes_but_replays_blank_cdata()
    {
        XmlUnionCandidateInfo? snapshot = null;
        var options = new XmlSerializerOptions
        {
            TypeInfoResolver = new ManualPetResolver(XmlUnionRepresentation.Unwrapped, classifier: (candidate, _) =>
            {
                snapshot = candidate;
                return typeof(string);
            }),
        };
        var pet = XmlSerializer.Deserialize<ManualPetUnion>("<Pet>a<![CDATA[  ]]>b</Pet>", options);
        Assert.Equal("ab", snapshot!.TextValue);
        Assert.Equal("a  b", Assert.IsType<string>(pet.Value));

        snapshot = null;
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<ManualPetUnion>(
            "<Pet>left<child>nested</child><![CDATA[ right]]></Pet>", options));
        Assert.NotNull(snapshot);
        Assert.Equal("left right", snapshot.TextValue);
        Assert.Equal("child", Assert.Single(snapshot.ChildElements).LocalName);
    }

    [Fact]
    public void ManualUnion_FourTierClassifierPrecedence_RespectsOrder()
    {
        // Tier 1 (contract delegate) > Tier 2 (factory on metadata/attribute) > Tier 3 (options.UnionClassifiers) > Tier 4 (built-in)
        var tier2Factory = new AlwaysDogClassifierFactory();
        var tier3Factory = new AlwaysCatClassifierFactory();
        int tier1Calls = 0;

        // Tier 1 beats Tier 2 & Tier 3
        var tier1Options = new XmlSerializerOptions
        {
            TypeInfoResolver = new ManualPetResolver(
                XmlUnionRepresentation.Unwrapped,
                factory: tier2Factory,
                classifier: (_, _) => { tier1Calls++; return typeof(string); }),
        };
        tier1Options.UnionClassifiers.Add(tier3Factory);
        var r1 = XmlSerializer.Deserialize<ManualPetUnion>("<Pet>override</Pet>", tier1Options);
        Assert.Equal(1, tier1Calls);
        Assert.Equal(0, tier2Factory.Invocations);
        Assert.Equal(0, tier3Factory.Invocations);
        Assert.Equal("override", Assert.IsType<string>(r1.Value));

        // Tier 2 beats Tier 3
        var tier2Options = new XmlSerializerOptions
        {
            TypeInfoResolver = new ManualPetResolver(
                XmlUnionRepresentation.Unwrapped,
                factory: tier2Factory),
        };
        tier2Options.UnionClassifiers.Add(tier3Factory);
        var r2 = XmlSerializer.Deserialize<ManualPetUnion>("<Pet><Breed>Pug</Breed><GoodBoy>true</GoodBoy></Pet>", tier2Options);
        Assert.Equal(1, tier2Factory.Invocations);
        Assert.Equal(0, tier3Factory.Invocations);
        Assert.Equal("Pug", Assert.IsType<ManualDog>(r2.Value).Breed);

        // Tier 3 wins when no Tier 1/2
        var tier3Options = new XmlSerializerOptions
        {
            TypeInfoResolver = new ManualPetResolver(XmlUnionRepresentation.Unwrapped),
        };
        tier3Options.UnionClassifiers.Add(tier3Factory);
        var r3 = XmlSerializer.Deserialize<ManualPetUnion>("<Pet><Name>Nala</Name><Lives>9</Lives></Pet>", tier3Options);
        Assert.Equal(1, tier3Factory.Invocations);
        Assert.Equal("Nala", Assert.IsType<ManualCat>(r3.Value).Name);

        // Undeclared case type returned by classifier is rejected
        var badClassifierOptions = new XmlSerializerOptions
        {
            TypeInfoResolver = new ManualPetResolver(
                XmlUnionRepresentation.Unwrapped,
                classifier: (_, _) => typeof(Guid)),
        };
        Assert.Throws<XmlProcessingException>(() => XmlSerializer.Deserialize<ManualPetUnion>("<Pet>x</Pet>", badClassifierOptions));
    }

    [Fact]
    public void ManualUnion_DuplicateCaseExpandedNamesWithoutClassifier_Throws()
    {
        var dupUnion = XmlTypeInfo.CreateUnion<ManualPetUnion>(
            "Pet",
            [
                new XmlUnionCaseInfo(typeof(ManualCat), "Same"),
                new XmlUnionCaseInfo(typeof(ManualDog), "Same"),
            ],
            static (_, _) => default,
            static u => (u.CaseType, u.Value));

        var options = new XmlSerializerOptions { TypeInfoResolver = new ManualPetResolver() };
        Assert.Throws<InvalidOperationException>(() =>
            XmlSerializer.Serialize(new ManualPetUnion(new ManualCat { Name = "A" }), options, dupUnion));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AsyncGraphCacheIsScopedToResolvedRoots(bool flatFirst)
    {
        var resolver = new ManualPetResolver();
        var options = new XmlSerializerOptions { TypeInfoResolver = resolver };
        var flat = new XmlTypeInfo<ManualPetContainer>("Empty", static () => new ManualPetContainer(), []);
        var nested = Assert.IsType<XmlTypeInfo<ManualPetContainer>>(resolver.GetTypeInfo(typeof(ManualPetContainer)));
        byte[] wire = XmlSerializer.SerializeToUtf8Bytes(new ManualPetContainer { Pet = new ManualPetUnion("Hello") }, options);
        foreach (bool empty in new[] { flatFirst, !flatFirst, flatFirst })
        {
            using var stream = new MemoryStream(empty ? "<Empty />"u8.ToArray() : wire);
            var value = await XmlSerializer.DeserializeAsync(stream, options, empty ? flat : nested);
            Assert.NotNull(value);
            Assert.Equal(empty ? null : "Hello", value.Pet.Value);
            Assert.False(options.GraphContainsUnionCache.ContainsKey(typeof(ManualPetContainer)));
        }

        using var input = new MemoryStream(wire);
        var result = await XmlSerializer.DeserializeAsync<ManualPetContainer>(input, options);
        Assert.Equal("Hello", result!.Pet.Value);
        Assert.True(options.GraphContainsUnionCache[typeof(ManualPetContainer)]);
        var reader = PipeReader.Create(new System.Buffers.ReadOnlySequence<byte>("<Empty />"u8.ToArray()));
        try
        {
            var value = await XmlSerializer.DeserializeAsync(reader, options, flat);
            Assert.Null(value!.Pet.Value);
            Assert.True(options.GraphContainsUnionCache[typeof(ManualPetContainer)]);
        }
        finally
        {
            await reader.CompleteAsync();
        }
        input.Position = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await XmlSerializer.DeserializeAsync<ManualPetContainer>(input, options, new CancellationToken(true)));
        Assert.Equal(0, input.Position);
    }

    [Fact]
    public async Task ManualUnion_AsyncStreamAndPipe_RoundTripsCleanly()
    {
        var options = new XmlSerializerOptions
        {
            TypeInfoResolver = new ManualPetResolver(),
            WriteIndented = true,
        };

        var original = new ManualPetContainer
        {
            Pet = new ManualPetUnion(new ManualCat { Name = "AsyncCat", Lives = 8 }),
            OptionalPet = new ManualPetUnion(new ManualDog { Breed = "Shiba", GoodBoy = true }),
        };

        // Stream round-trip
        using var ms = new MemoryStream();
        await XmlSerializer.SerializeAsync(ms, original, options);
        ms.Position = 0;
        var fromStream = await XmlSerializer.DeserializeAsync<ManualPetContainer>(ms, options);
        Assert.NotNull(fromStream);
        Assert.Equal("AsyncCat", Assert.IsType<ManualCat>(fromStream!.Pet.Value).Name);
        Assert.Equal("Shiba", Assert.IsType<ManualDog>(fromStream.OptionalPet!.Value.Value).Breed);

        // PipeWriter / PipeReader round-trip
        var pipe = new Pipe();
        await XmlSerializer.SerializeAsync(pipe.Writer, original, options);
        await pipe.Writer.CompleteAsync();
        var fromPipe = await XmlSerializer.DeserializeAsync<ManualPetContainer>(pipe.Reader, options);
        await pipe.Reader.CompleteAsync();
        Assert.NotNull(fromPipe);
        Assert.Equal("AsyncCat", Assert.IsType<ManualCat>(fromPipe!.Pet.Value).Name);
        Assert.Equal("Shiba", Assert.IsType<ManualDog>(fromPipe.OptionalPet!.Value.Value).Breed);
    }

    [Fact]
    public void ManualUnion_NonNullableCase_NilElementRejected_AndNilOnNonNullableUnionWithoutNullableCaseReturnsDefault()
    {
        var strictPet = XmlTypeInfo.CreateUnion<ManualPetUnion>(
            "StrictPet",
            [
                new XmlUnionCaseInfo(typeof(ManualCat), "ManualCat", isNullable: false),
                new XmlUnionCaseInfo(typeof(ManualDog), "ManualDog", isNullable: false),
            ],
            static (t, v) =>
                t == typeof(ManualCat) ? new ManualPetUnion((ManualCat)v!) : new ManualPetUnion((ManualDog)v!),
            static u => (u.CaseType, u.Value));

        var options = new XmlSerializerOptions { TypeInfoResolver = new ManualPetResolver() };
        // xsi:nil on the union root itself when no case is nullable returns default(ManualPetUnion) (no-case)
        var nilUnion = XmlSerializer.Deserialize("<StrictPet xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xsi:nil=\"true\" />", options, strictPet);
        Assert.Null(nilUnion.CaseType);
        Assert.Null(nilUnion.Value);

        // xsi:nil on a non-nullable case child element throws
        Assert.Throws<XmlProcessingException>(() =>
            XmlSerializer.Deserialize("<StrictPet><ManualCat xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xsi:nil=\"true\" /></StrictPet>", options, strictPet));
    }

    [Fact]
    public void ManualUnion_CustomDiscriminator_WorksUnderUnmappedMemberHandlingDisallow()
    {
        var options = new XmlSerializerOptions
        {
            TypeInfoResolver = new ManualPetResolver(XmlUnionRepresentation.DiscriminatorAttribute, discName: "kind", discNs: ""),
            UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow,
        };

        string xml = XmlSerializer.Serialize(new ManualPetUnion(new ManualCat { Name = "Strict", Lives = 9 }), options);
        var back = XmlSerializer.Deserialize<ManualPetUnion>(xml, options);
        Assert.Equal("Strict", Assert.IsType<ManualCat>(back.Value).Name);

        // Actual unknown attribute still throws under Disallow
        Assert.Throws<XmlProcessingException>(() =>
            XmlSerializer.Deserialize<ManualPetUnion>("<Pet kind=\"ManualCat\" bogus=\"1\"><Name>Strict</Name><Lives>9</Lives></Pet>", options));
    }

    [Fact]
    public void ManualUnion_TaggedWithCustomClassifier_RejectsExtraSiblingElements()
    {
        var options = new XmlSerializerOptions
        {
            TypeInfoResolver = new ManualPetResolver(
                XmlUnionRepresentation.Tagged,
                classifier: (_, _) => typeof(ManualCat)),
        };

        Assert.Throws<XmlProcessingException>(() =>
            XmlSerializer.Deserialize<ManualPetUnion>(
                "<Pet><ManualCat><Name>A</Name><Lives>1</Lives></ManualCat><ManualDog><Breed>B</Breed><GoodBoy>true</GoodBoy></ManualDog></Pet>",
                options));
    }

    [Fact]
    public void CreateUnion_RejectsNullCaseEntry()
    {
        Assert.Throws<ArgumentNullException>(() =>
            XmlTypeInfo.CreateUnion<ManualPetUnion>(
                "Pet",
                [new XmlUnionCaseInfo(typeof(ManualCat), "ManualCat"), null!],
                static (_, _) => default,
                static u => (u.CaseType, u.Value)));
    }

    [Fact]
    public async Task AsyncDeserialize_ColdCache_DeepNested_ListWrapper_ClassUnion_AndMaxCharactersLongMax()
    {
        // Fresh cold-cache options per read to verify GraphContainsUnion traverses deep graphs, collections, and class unions.
        var outer = new OuterWrapper
        {
            Inner = new ManualPetContainer { Pet = new ManualPetUnion(new ManualCat { Name = "Deep", Lives = 9 }) },
        };
        string outerXml = XmlSerializer.Serialize(outer, new XmlSerializerOptions { TypeInfoResolver = new ManualPetResolver() });

        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(outerXml)))
        {
            var coldOptions = new XmlSerializerOptions
            {
                TypeInfoResolver = new ManualPetResolver(),
                MaxCharactersInDocument = long.MaxValue,
            };
            var fromStream = await XmlSerializer.DeserializeAsync<OuterWrapper>(ms, coldOptions);
            Assert.Equal("Deep", Assert.IsType<ManualCat>(fromStream!.Inner.Pet.Value).Name);
        }

        // List<ManualPetContainer> via cold-cache PipeReader with MaxCharactersInDocument = long.MaxValue
        var list = new List<ManualPetContainer> { outer.Inner };
        string listXml = XmlSerializer.Serialize(list, new XmlSerializerOptions { TypeInfoResolver = new ManualPetResolver() });
        var pipe = new Pipe();
        await pipe.Writer.WriteAsync(Encoding.UTF8.GetBytes(listXml));
        await pipe.Writer.CompleteAsync();
        var coldListOptions = new XmlSerializerOptions
        {
            TypeInfoResolver = new ManualPetResolver(),
            MaxCharactersInDocument = long.MaxValue,
        };
        var listBack = await XmlSerializer.DeserializeAsync<List<ManualPetContainer>>(pipe.Reader, coldListOptions);
        await pipe.Reader.CompleteAsync();
        Assert.NotNull(listBack);
        Assert.Equal("Deep", Assert.IsType<ManualCat>(listBack![0].Pet.Value).Name);

        // Resolver-registered class union on cold cache
        var holder = new ClassUnionHolder { Union = new ManualClassUnion(new ManualDog { Breed = "Boxer", GoodBoy = true }) };
        string holderXml = XmlSerializer.Serialize(holder, new XmlSerializerOptions { TypeInfoResolver = new ManualPetResolver() });
        using var holderStream = new MemoryStream(Encoding.UTF8.GetBytes(holderXml));
        var holderBack = await XmlSerializer.DeserializeAsync<ClassUnionHolder>(
            holderStream,
            new XmlSerializerOptions { TypeInfoResolver = new ManualPetResolver() });
        Assert.Equal("Boxer", Assert.IsType<ManualDog>(holderBack!.Union!.Value).Breed);
    }
}
