using System.IO.Pipelines;
using System.Runtime.CompilerServices;
using System.Text;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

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

    [Test]
    public void Schema_projection_rejects_class_unions_even_with_an_empty_member_snapshot()
    {
        var union = new ManualPetResolver().GetTypeInfo(typeof(ManualClassUnion))!;
        union.IsUnion.ShouldBeTrue();
        union.Properties.ShouldBeEmpty();
        var options = new XmlSerializerOptions();
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => Schema.XmlSchemaProjection.Export(union, options));
        options.IsReadOnly.ShouldBeTrue();
    }

    [Test]
    public void ManualUnion_Tagged_RoundTrips_Object_Scalar_Default_And_Null_WithReflectionDisabled()
    {
        var options = new XmlSerializerOptions
        {
            TypeInfoResolver = new ManualPetResolver(),
        };

        var catXml = XmlSerializer.Serialize(new ManualPetUnion(new ManualCat { Name = "Milo", Lives = 9 }), options);
        catXml.ShouldBe("<Pet><ManualCat><Name>Milo</Name><Lives>9</Lives></ManualCat></Pet>");
        var catBack = XmlSerializer.Deserialize<ManualPetUnion>(catXml, options);
        catBack.CaseType.ShouldBe(typeof(ManualCat));
        var catVal = catBack.Value.ShouldBeOfType<ManualCat>();
        catVal.Name.ShouldBe("Milo");
        catVal.Lives.ShouldBe(9);

        var noteXml = XmlSerializer.Serialize(new ManualPetUnion("hello"), options);
        noteXml.ShouldBe("<Pet><Note>hello</Note></Pet>");
        var noteBack = XmlSerializer.Deserialize<ManualPetUnion>(noteXml, options);
        noteBack.CaseType.ShouldBe(typeof(string));
        noteBack.Value.ShouldBe("hello");

        // default(ManualPetUnion) -> xsi:nil="true", reads back via first nullable case (string?)
        var defaultXml = XmlSerializer.Serialize(default(ManualPetUnion), options);
        defaultXml.ShouldContain("nil=\"true\"",Shouldly.Case.Sensitive);
        var defaultBack = XmlSerializer.Deserialize<ManualPetUnion>(defaultXml, options);
        defaultBack.CaseType.ShouldBe(typeof(string));
        defaultBack.Value.ShouldBeNull();

        // Container with both non-nullable and Nullable<ManualPetUnion>
        var container = new ManualPetContainer
        {
            Pet = new ManualPetUnion(new ManualDog { Breed = "Corgi", GoodBoy = true }),
            OptionalPet = null,
        };
        var containerXml = XmlSerializer.Serialize(container, options);
        var containerBack = XmlSerializer.Deserialize<ManualPetContainer>(containerXml, options);
        containerBack.ShouldNotBeNull();
        containerBack!.Pet.CaseType.ShouldBe(typeof(ManualDog));
        containerBack.Pet.Value.ShouldBeOfType<ManualDog>().Breed.ShouldBe("Corgi");
        containerBack.OptionalPet.ShouldBeNull();
    }

    [Test]
    public void SharedUnionMetadata_AllowsTransientOptionsToBeCollected()
    {
        var info = (XmlTypeInfo<ManualPetUnion>)new ManualPetResolver().GetTypeInfo(typeof(ManualPetUnion))!;
        WeakReference reference = SerializeWithTransientOptions(info);

        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true);
        reference.IsAlive.ShouldBeFalse();
        GC.KeepAlive(info);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference SerializeWithTransientOptions(XmlTypeInfo<ManualPetUnion> info)
    {
        var options = new XmlSerializerOptions();
        XmlSerializer.Serialize(new ManualPetUnion("hello"), options, info).ShouldBe("<Pet><Note>hello</Note></Pet>");
        return new WeakReference(options);
    }

    [Test]
    public void ManualUnion_Tagged_RejectsUnknownMissingAndExtraCaseElements()
    {
        var options = new XmlSerializerOptions
        {
            TypeInfoResolver = new ManualPetResolver(),
        };

        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<ManualPetUnion>("<Pet><Unknown /></Pet>", options));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<ManualPetUnion>("<Pet />", options));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<ManualPetUnion>("<Pet><ManualCat><Name>A</Name><Lives>1</Lives></ManualCat><ManualDog><Breed>B</Breed><GoodBoy>true</GoodBoy></ManualDog></Pet>", options));
    }

    [Test]
    public void ManualUnion_DiscriminatorAttribute_SupportsDefault_XsiType_AndCustomNames()
    {
        // 1. Default custom discriminator namespace
        var defaultDiscOptions = new XmlSerializerOptions
        {
            TypeInfoResolver = new ManualPetResolver(XmlUnionRepresentation.DiscriminatorAttribute),
        };
        string xml1 = XmlSerializer.Serialize(new ManualPetUnion(new ManualCat { Name = "Luna", Lives = 7 }), defaultDiscOptions);
        xml1.ShouldContain("ManualCat",Shouldly.Case.Sensitive);
        var back1 = XmlSerializer.Deserialize<ManualPetUnion>(xml1, defaultDiscOptions);
        back1.Value.ShouldBeOfType<ManualCat>().Name.ShouldBe("Luna");

        // Scalar case under DiscriminatorAttribute
        string scalarXml = XmlSerializer.Serialize(new ManualPetUnion("direct text"), defaultDiscOptions);
        var scalarBack = XmlSerializer.Deserialize<ManualPetUnion>(scalarXml, defaultDiscOptions);
        scalarBack.Value.ShouldBeOfType<string>().ShouldBe("direct text");

        // 2. UseXsiTypeDiscriminator = true
        var xsiOptions = new XmlSerializerOptions
        {
            TypeInfoResolver = new ManualPetResolver(XmlUnionRepresentation.DiscriminatorAttribute),
            UseXsiTypeDiscriminator = true,
        };
        string xml2 = XmlSerializer.Serialize(new ManualPetUnion(new ManualDog { Breed = "Husky", GoodBoy = true }), xsiOptions);
        xml2.ShouldContain("xsi:type=\"ManualDog\"",Shouldly.Case.Sensitive);
        var back2 = XmlSerializer.Deserialize<ManualPetUnion>(xml2, xsiOptions);
        back2.Value.ShouldBeOfType<ManualDog>().Breed.ShouldBe("Husky");

        // 3. Custom discriminator attribute name (unqualified)
        var customDiscOptions = new XmlSerializerOptions
        {
            TypeInfoResolver = new ManualPetResolver(XmlUnionRepresentation.DiscriminatorAttribute, discName: "kind", discNs: ""),
        };
        string xml3 = XmlSerializer.Serialize(new ManualPetUnion(new ManualCat { Name = "Cleo", Lives = 9 }), customDiscOptions);
        xml3.ShouldContain("kind=\"ManualCat\"",Shouldly.Case.Sensitive);
        var back3 = XmlSerializer.Deserialize<ManualPetUnion>(xml3, customDiscOptions);
        back3.Value.ShouldBeOfType<ManualCat>().Name.ShouldBe("Cleo");

        // Missing or unknown discriminator throws
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<ManualPetUnion>("<Pet><Name>Cleo</Name></Pet>", customDiscOptions));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<ManualPetUnion>("<Pet kind=\"Bird\"><Name>Tweety</Name></Pet>", customDiscOptions));
    }

    [Test]
    public void ManualUnion_Unwrapped_StructuralClassifier_DisambiguatesObjectAndScalar_AndRejectsAmbiguous()
    {
        var options = new XmlSerializerOptions
        {
            TypeInfoResolver = new ManualPetResolver(
                XmlUnionRepresentation.Unwrapped,
                factory: new XmlUnionStructuralClassifier()),
        };

        string catXml = XmlSerializer.Serialize(new ManualPetUnion(new ManualCat { Name = "Mochi", Lives = 9 }), options);
        catXml.ShouldBe("<Pet><Name>Mochi</Name><Lives>9</Lives></Pet>");
        var catBack = XmlSerializer.Deserialize<ManualPetUnion>(catXml, options);
        catBack.Value.ShouldBeOfType<ManualCat>().Name.ShouldBe("Mochi");

        string dogXml = XmlSerializer.Serialize(new ManualPetUnion(new ManualDog { Breed = "Beagle", GoodBoy = true }), options);
        dogXml.ShouldBe("<Pet><Breed>Beagle</Breed><GoodBoy>true</GoodBoy></Pet>");
        var dogBack = XmlSerializer.Deserialize<ManualPetUnion>(dogXml, options);
        dogBack.Value.ShouldBeOfType<ManualDog>().Breed.ShouldBe("Beagle");

        string textXml = XmlSerializer.Serialize(new ManualPetUnion("scalar note"), options);
        textXml.ShouldBe("<Pet>scalar note</Pet>");
        var textBack = XmlSerializer.Deserialize<ManualPetUnion>(textXml, options);
        textBack.Value.ShouldBeOfType<string>().ShouldBe("scalar note");

        // Ambiguous empty element matches ManualCat, ManualDog, and string -> throws
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<ManualPetUnion>("<Pet />", options));
        // Unknown child element matches nothing -> throws
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<ManualPetUnion>("<Pet><UnknownField>1</UnknownField></Pet>", options));
    }
    [TestCase(1)]
    [TestCase(10)]
    [TestCase(100)]
    [TestCase(1000)]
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
            candidate.HasNonWhitespaceText.ShouldBeTrue();
            candidate.TextValue.ShouldBe(text);
            return typeof(string);
        });
        var options = new XmlSerializerOptions { TypeInfoResolver = resolver };
        var pet = XmlSerializer.Deserialize<ManualPetUnion>(xml, options);
        pet.Value.ShouldBeOfType<string>().ShouldBe(text);
        calls.ShouldBe(1);

        var limited = new XmlSerializerOptions { TypeInfoResolver = resolver, MaxCharactersInDocument = xml.Length - 1 };
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<ManualPetUnion>(xml, limited));
        calls.ShouldBe(1);
    }

    [Test]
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
        snapshot!.TextValue.ShouldBe("ab");
        pet.Value.ShouldBeOfType<string>().ShouldBe("a  b");

        snapshot = null;
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<ManualPetUnion>(
            "<Pet>left<child>nested</child><![CDATA[ right]]></Pet>", options));
        snapshot.ShouldNotBeNull();
        snapshot.TextValue.ShouldBe("left right");
        snapshot.ChildElements.ShouldHaveSingleItem().LocalName.ShouldBe("child");
    }

    [Test]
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
        tier1Calls.ShouldBe(1);
        tier2Factory.Invocations.ShouldBe(0);
        tier3Factory.Invocations.ShouldBe(0);
        r1.Value.ShouldBeOfType<string>().ShouldBe("override");

        // Tier 2 beats Tier 3
        var tier2Options = new XmlSerializerOptions
        {
            TypeInfoResolver = new ManualPetResolver(
                XmlUnionRepresentation.Unwrapped,
                factory: tier2Factory),
        };
        tier2Options.UnionClassifiers.Add(tier3Factory);
        var r2 = XmlSerializer.Deserialize<ManualPetUnion>("<Pet><Breed>Pug</Breed><GoodBoy>true</GoodBoy></Pet>", tier2Options);
        tier2Factory.Invocations.ShouldBe(1);
        tier3Factory.Invocations.ShouldBe(0);
        r2.Value.ShouldBeOfType<ManualDog>().Breed.ShouldBe("Pug");

        // Tier 3 wins when no Tier 1/2
        var tier3Options = new XmlSerializerOptions
        {
            TypeInfoResolver = new ManualPetResolver(XmlUnionRepresentation.Unwrapped),
        };
        tier3Options.UnionClassifiers.Add(tier3Factory);
        var r3 = XmlSerializer.Deserialize<ManualPetUnion>("<Pet><Name>Nala</Name><Lives>9</Lives></Pet>", tier3Options);
        tier3Factory.Invocations.ShouldBe(1);
        r3.Value.ShouldBeOfType<ManualCat>().Name.ShouldBe("Nala");

        // Undeclared case type returned by classifier is rejected
        var badClassifierOptions = new XmlSerializerOptions
        {
            TypeInfoResolver = new ManualPetResolver(
                XmlUnionRepresentation.Unwrapped,
                classifier: (_, _) => typeof(Guid)),
        };
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<ManualPetUnion>("<Pet>x</Pet>", badClassifierOptions));
    }

    [Test]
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
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() =>
            XmlSerializer.Serialize(new ManualPetUnion(new ManualCat { Name = "A" }), options, dupUnion));
    }
    [TestCase(true)]
    [TestCase(false)]
    public async Task AsyncGraphCacheIsScopedToResolvedRoots(bool flatFirst)
    {
        var resolver = new ManualPetResolver();
        var options = new XmlSerializerOptions { TypeInfoResolver = resolver };
        var flat = new XmlTypeInfo<ManualPetContainer>("Empty", static () => new ManualPetContainer(), []);
        var nested = resolver.GetTypeInfo(typeof(ManualPetContainer)).ShouldBeOfType<XmlTypeInfo<ManualPetContainer>>();
        byte[] wire = XmlSerializer.SerializeToUtf8Bytes(new ManualPetContainer { Pet = new ManualPetUnion("Hello") }, options);
        foreach (bool empty in new[] { flatFirst, !flatFirst, flatFirst })
        {
            using var stream = new MemoryStream(empty ? "<Empty />"u8.ToArray() : wire);
            var value = await XmlSerializer.DeserializeAsync(stream, options, empty ? flat : nested);
            value.ShouldNotBeNull();
            value.Pet.Value.ShouldBe(empty ? null : "Hello");
            options.GraphContainsUnionCache.ContainsKey(typeof(ManualPetContainer)).ShouldBeFalse();
        }

        using var input = new MemoryStream(wire);
        var result = await XmlSerializer.DeserializeAsync<ManualPetContainer>(input, options);
        result!.Pet.Value.ShouldBe("Hello");
        options.GraphContainsUnionCache[typeof(ManualPetContainer)].ShouldBeTrue();
        var reader = PipeReader.Create(new System.Buffers.ReadOnlySequence<byte>("<Empty />"u8.ToArray()));
        try
        {
            var value = await XmlSerializer.DeserializeAsync(reader, options, flat);
            value!.Pet.Value.ShouldBeNull();
            options.GraphContainsUnionCache[typeof(ManualPetContainer)].ShouldBeTrue();
        }
        finally
        {
            await reader.CompleteAsync();
        }
        input.Position = 0;
        await Should.ThrowAsync<OperationCanceledException>(async () =>
            await XmlSerializer.DeserializeAsync<ManualPetContainer>(input, options, new CancellationToken(true)));
        input.Position.ShouldBe(0);
    }

    [Test]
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
        fromStream.ShouldNotBeNull();
        fromStream!.Pet.Value.ShouldBeOfType<ManualCat>().Name.ShouldBe("AsyncCat");
        fromStream.OptionalPet!.Value.Value.ShouldBeOfType<ManualDog>().Breed.ShouldBe("Shiba");

        // PipeWriter / PipeReader round-trip
        var pipe = new Pipe();
        await XmlSerializer.SerializeAsync(pipe.Writer, original, options);
        await pipe.Writer.CompleteAsync();
        var fromPipe = await XmlSerializer.DeserializeAsync<ManualPetContainer>(pipe.Reader, options);
        await pipe.Reader.CompleteAsync();
        fromPipe.ShouldNotBeNull();
        fromPipe!.Pet.Value.ShouldBeOfType<ManualCat>().Name.ShouldBe("AsyncCat");
        fromPipe.OptionalPet!.Value.Value.ShouldBeOfType<ManualDog>().Breed.ShouldBe("Shiba");
    }

    [Test]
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
        nilUnion.CaseType.ShouldBeNull();
        nilUnion.Value.ShouldBeNull();

        // xsi:nil on a non-nullable case child element throws
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            XmlSerializer.Deserialize("<StrictPet><ManualCat xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xsi:nil=\"true\" /></StrictPet>", options, strictPet));
    }

    [Test]
    public void ManualUnion_CustomDiscriminator_WorksUnderUnmappedMemberHandlingDisallow()
    {
        var options = new XmlSerializerOptions
        {
            TypeInfoResolver = new ManualPetResolver(XmlUnionRepresentation.DiscriminatorAttribute, discName: "kind", discNs: ""),
            UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow,
        };

        string xml = XmlSerializer.Serialize(new ManualPetUnion(new ManualCat { Name = "Strict", Lives = 9 }), options);
        var back = XmlSerializer.Deserialize<ManualPetUnion>(xml, options);
        back.Value.ShouldBeOfType<ManualCat>().Name.ShouldBe("Strict");

        // Actual unknown attribute still throws under Disallow
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            XmlSerializer.Deserialize<ManualPetUnion>("<Pet kind=\"ManualCat\" bogus=\"1\"><Name>Strict</Name><Lives>9</Lives></Pet>", options));
    }

    [Test]
    public void ManualUnion_TaggedWithCustomClassifier_RejectsExtraSiblingElements()
    {
        var options = new XmlSerializerOptions
        {
            TypeInfoResolver = new ManualPetResolver(
                XmlUnionRepresentation.Tagged,
                classifier: (_, _) => typeof(ManualCat)),
        };

        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            XmlSerializer.Deserialize<ManualPetUnion>(
                "<Pet><ManualCat><Name>A</Name><Lives>1</Lives></ManualCat><ManualDog><Breed>B</Breed><GoodBoy>true</GoodBoy></ManualDog></Pet>",
                options));
    }

    [Test]
    public void CreateUnion_RejectsNullCaseEntry()
    {
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() =>
            XmlTypeInfo.CreateUnion<ManualPetUnion>(
                "Pet",
                [new XmlUnionCaseInfo(typeof(ManualCat), "ManualCat"), null!],
                static (_, _) => default,
                static u => (u.CaseType, u.Value)));
    }

    [Test]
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
            fromStream!.Inner.Pet.Value.ShouldBeOfType<ManualCat>().Name.ShouldBe("Deep");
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
        listBack.ShouldNotBeNull();
        listBack![0].Pet.Value.ShouldBeOfType<ManualCat>().Name.ShouldBe("Deep");

        // Resolver-registered class union on cold cache
        var holder = new ClassUnionHolder { Union = new ManualClassUnion(new ManualDog { Breed = "Boxer", GoodBoy = true }) };
        string holderXml = XmlSerializer.Serialize(holder, new XmlSerializerOptions { TypeInfoResolver = new ManualPetResolver() });
        using var holderStream = new MemoryStream(Encoding.UTF8.GetBytes(holderXml));
        var holderBack = await XmlSerializer.DeserializeAsync<ClassUnionHolder>(
            holderStream,
            new XmlSerializerOptions { TypeInfoResolver = new ManualPetResolver() });
        holderBack!.Union!.Value.ShouldBeOfType<ManualDog>().Breed.ShouldBe("Boxer");
    }
}
