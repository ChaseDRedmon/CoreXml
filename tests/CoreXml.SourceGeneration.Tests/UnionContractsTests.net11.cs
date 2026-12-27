using System.IO.Pipelines;
using System.Runtime.CompilerServices;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests.UnionModelsNet11
{
    public sealed class CSharpCat
    {
        public string Name { get; set; } = string.Empty;
        public int Lives { get; set; }
    }

    public sealed class CSharpDog
    {
        public string Breed { get; set; } = string.Empty;
        public bool GoodBoy { get; set; }
    }

    public sealed record CSharpBird(string Species);

    public sealed class CSharpError
    {
        public string Code { get; set; } = string.Empty;
        public string Message { get; set; } = string.Empty;
    }

    public sealed class CSharpAlpha
    {
        [XmlAttribute("alphaId")]
        public string AlphaId { get; set; } = string.Empty;
        public string AlphaText { get; set; } = string.Empty;
    }

    public sealed class CSharpBeta
    {
        public int BetaScore { get; set; }
        public bool BetaFlag { get; set; }
    }

    public sealed class CSharpLiteral
    {
        public int Value { get; set; }
    }

    public sealed class CSharpBinary
    {
        public string Op { get; set; } = "+";
        public CSharpExpr Left { get; set; }
        public CSharpExpr Right { get; set; }
    }

    // Standard C# 15 unions
    public union CSharpPet(CSharpCat, CSharpDog, CSharpBird);

    public union CSharpScalarOrObject(int, string, CSharpCat);

    public union CSharpNullablePayload(int, string?);

    public union CSharpGenericResult<T, E>(T, E);

    [XmlUnion(Representation = XmlUnionRepresentation.DiscriminatorAttribute, DiscriminatorAttributeName = "case", DiscriminatorNamespace = "")]
    public union CSharpDiscUnion(CSharpCat, CSharpDog);

    [XmlUnion(TypeClassifier = typeof(XmlUnionStructuralClassifier))]
    public union CSharpStructuralUnion(CSharpAlpha, CSharpBeta, int);

    public union CSharpOuterUnion(CSharpPet, int);

    public union CSharpExpr(CSharpLiteral, CSharpBinary);

    // Custom boxing-free [Union] struct WITHOUT IUnion (HasValue + TryGetValue pattern)
    [Union]
    public readonly struct BoxingFreeValue
    {
        private readonly byte _tag;
        private readonly int _intVal;
        private readonly string? _strVal;

        public BoxingFreeValue(int value)
        {
            _tag = 1;
            _intVal = value;
            _strVal = null;
        }

        public BoxingFreeValue(string value)
        {
            _tag = 2;
            _intVal = 0;
            _strVal = value;
        }

        public bool HasValue => _tag != 0;

        public object? Value => _tag switch { 1 => _intVal, 2 => _strVal, _ => null };

        public bool TryGetValue(out int value)
        {
            if (_tag == 1) { value = _intVal; return true; }
            value = default;
            return false;
        }

        public bool TryGetValue(out string value)
        {
            if (_tag == 2) { value = _strVal!; return true; }
            value = default!;
            return false;
        }
    }

    // Custom boxing-free [Union] struct WITHOUT IUnion and WITHOUT HasValue, with nullable reference case
    [Union]
    public readonly struct BoxingFreeNullableNoHasValue
    {
        private readonly byte _tag;
        private readonly int _intVal;
        private readonly string? _strVal;

        public BoxingFreeNullableNoHasValue(int value) { _tag = 1; _intVal = value; _strVal = null; }
        public BoxingFreeNullableNoHasValue(string? value) { _tag = 2; _intVal = 0; _strVal = value; }

        public object? Value => _tag switch { 1 => _intVal, 2 => _strVal, _ => null };

        public bool TryGetValue(out int value)
        {
            if (_tag == 1) { value = _intVal; return true; }
            value = default;
            return false;
        }

        public bool TryGetValue(out string? value)
        {
            if (_tag == 2) { value = _strVal; return true; }
            value = null;
            return false;
        }
    }

    public sealed class CSharpUnionEnvelope
    {
        public string Owner { get; set; } = string.Empty;
        public CSharpPet Primary { get; set; }
        public CSharpPet? Backup { get; set; }
        public List<CSharpPet> Roster { get; set; } = [];
    }

    [XmlSerializable(typeof(CSharpPet))]
    [XmlSerializable(typeof(CSharpScalarOrObject))]
    [XmlSerializable(typeof(CSharpNullablePayload))]
    [XmlSerializable(typeof(CSharpGenericResult<CSharpCat, CSharpError>), TypeInfoPropertyName = "CatOrErrorResult")]
    [XmlSerializable(typeof(CSharpDiscUnion))]
    [XmlSerializable(typeof(CSharpStructuralUnion))]
    [XmlSerializable(typeof(CSharpOuterUnion))]
    [XmlSerializable(typeof(CSharpExpr))]
    [XmlSerializable(typeof(BoxingFreeValue))]
    [XmlSerializable(typeof(BoxingFreeNullableNoHasValue))]
    [XmlSerializable(typeof(CSharpUnionEnvelope))]
    public partial class CSharpUnionGenContext : XmlSerializerContext;
}

namespace CoreXml.Tests
{
    using CoreXml.Tests.UnionModelsNet11;

    public sealed class CSharp15UnionContractsTests
    {
        [Test]
        public void Reflection_CSharp15Union_Tagged_Scalar_Object_Record_And_Default_RoundTrip()
        {
            CSharpPet cat = new CSharpCat { Name = "Misty", Lives = 9 };
            string catXml = XmlSerializer.Serialize(cat);
            catXml.ShouldBe("<CSharpPet><CSharpCat><Name>Misty</Name><Lives>9</Lives></CSharpCat></CSharpPet>");
            CSharpPet catBack = XmlSerializer.Deserialize<CSharpPet>(catXml);
            catBack.Value.ShouldBeOfType<CSharpCat>();
            ((CSharpCat)catBack.Value!).Name.ShouldBe("Misty");

            // Positional record case
            CSharpPet bird = new CSharpBird("Falcon");
            string birdXml = XmlSerializer.Serialize(bird);
            birdXml.ShouldBe("<CSharpPet><CSharpBird><Species>Falcon</Species></CSharpBird></CSharpPet>");
            CSharpPet birdBack = XmlSerializer.Deserialize<CSharpPet>(birdXml);
            birdBack.Value.ShouldBeOfType<CSharpBird>().Species.ShouldBe("Falcon");

            // Scalar + object union
            CSharpScalarOrObject num = 42;
            string numXml = XmlSerializer.Serialize(num);
            numXml.ShouldBe("<CSharpScalarOrObject><Int32>42</Int32></CSharpScalarOrObject>");
            CSharpScalarOrObject numBack = XmlSerializer.Deserialize<CSharpScalarOrObject>(numXml);
            numBack.Value.ShouldBeOfType<int>().ShouldBe(42);

            // default(CSharpPet) -> xsi:nil="true" -> default(CSharpPet)
            string defXml = XmlSerializer.Serialize(default(CSharpPet));
            defXml.ShouldContain("nil=\"true\"",Shouldly.Case.Sensitive);
            CSharpPet defBack = XmlSerializer.Deserialize<CSharpPet>(defXml);
            defBack.Value.ShouldBeNull();

            // Nullable reference case (string?)
            CSharpNullablePayload nullStr = (string?)null;
            string nullXml = XmlSerializer.Serialize(nullStr);
            nullXml.ShouldContain("nil=\"true\"",Shouldly.Case.Sensitive);
            CSharpNullablePayload nullBack = XmlSerializer.Deserialize<CSharpNullablePayload>(nullXml);
            nullBack.Value.ShouldBeNull();
        }

        [Test]
        public void Reflection_CSharp15Union_Generic_Nested_Recursive_Discriminator_Structural_And_BoxingFree()
        {
            // Closed generic union
            CSharpGenericResult<CSharpCat, CSharpError> ok = new CSharpCat { Name = "OkCat", Lives = 5 };
            string okXml = XmlSerializer.Serialize(ok);
            var okBack = XmlSerializer.Deserialize<CSharpGenericResult<CSharpCat, CSharpError>>(okXml);
            okBack.Value.ShouldBeOfType<CSharpCat>().Name.ShouldBe("OkCat");

            CSharpGenericResult<CSharpCat, CSharpError> err = new CSharpError { Code = "E1", Message = "Boom" };
            string errXml = XmlSerializer.Serialize(err);
            var errBack = XmlSerializer.Deserialize<CSharpGenericResult<CSharpCat, CSharpError>>(errXml);
            errBack.Value.ShouldBeOfType<CSharpError>().Code.ShouldBe("E1");

            // DiscriminatorAttribute
            CSharpDiscUnion disc = new CSharpDog { Breed = "Collie", GoodBoy = true };
            string discXml = XmlSerializer.Serialize(disc);
            discXml.ShouldContain("case=\"CSharpDog\"",Shouldly.Case.Sensitive);
            var discBack = XmlSerializer.Deserialize<CSharpDiscUnion>(discXml);
            discBack.Value.ShouldBeOfType<CSharpDog>().Breed.ShouldBe("Collie");

            // Structural unwrapped classifier
            CSharpStructuralUnion alpha = new CSharpAlpha { AlphaId = "A1", AlphaText = "hello" };
            string alphaXml = XmlSerializer.Serialize(alpha);
            alphaXml.ShouldBe("<CSharpStructuralUnion alphaId=\"A1\"><AlphaText>hello</AlphaText></CSharpStructuralUnion>");
            var alphaBack = XmlSerializer.Deserialize<CSharpStructuralUnion>(alphaXml);
            alphaBack.Value.ShouldBeOfType<CSharpAlpha>().AlphaId.ShouldBe("A1");

            CSharpStructuralUnion intCase = 123;
            string intXml = XmlSerializer.Serialize(intCase);
            intXml.ShouldBe("<CSharpStructuralUnion>123</CSharpStructuralUnion>");
            var intBack = XmlSerializer.Deserialize<CSharpStructuralUnion>(intXml);
            intBack.Value.ShouldBeOfType<int>().ShouldBe(123);

            // Nested union
            CSharpOuterUnion outer = (CSharpPet)new CSharpDog { Breed = "Poodle", GoodBoy = true };
            string outerXml = XmlSerializer.Serialize(outer);
            var outerBack = XmlSerializer.Deserialize<CSharpOuterUnion>(outerXml);
            var innerPet = outerBack.Value.ShouldBeOfType<CSharpPet>();
            innerPet.Value.ShouldBeOfType<CSharpDog>().Breed.ShouldBe("Poodle");

            // Recursive union
            CSharpExpr expr = new CSharpBinary
            {
                Op = "+",
                Left = new CSharpLiteral { Value = 3 },
                Right = new CSharpBinary
                {
                    Op = "*",
                    Left = new CSharpLiteral { Value = 4 },
                    Right = new CSharpLiteral { Value = 5 },
                },
            };
            string exprXml = XmlSerializer.Serialize(expr);
            var exprBack = XmlSerializer.Deserialize<CSharpExpr>(exprXml);
            var rootBin = exprBack.Value.ShouldBeOfType<CSharpBinary>();
            rootBin.Op.ShouldBe("+");
            rootBin.Left.Value.ShouldBeOfType<CSharpLiteral>().Value.ShouldBe(3);
            var rightBin = rootBin.Right.Value.ShouldBeOfType<CSharpBinary>();
            rightBin.Right.Value.ShouldBeOfType<CSharpLiteral>().Value.ShouldBe(5);

            // Boxing-free custom [Union] struct without IUnion
            var bfInt = new BoxingFreeValue(77);
            string bfIntXml = XmlSerializer.Serialize(bfInt);
            var bfIntBack = XmlSerializer.Deserialize<BoxingFreeValue>(bfIntXml);
            bfIntBack.HasValue.ShouldBeTrue();
            bfIntBack.TryGetValue(out int iv).ShouldBeTrue();
            iv.ShouldBe(77);

            var bfStr = new BoxingFreeValue("zero-box");
            string bfStrXml = XmlSerializer.Serialize(bfStr);
            var bfStrBack = XmlSerializer.Deserialize<BoxingFreeValue>(bfStrXml);
            bfStrBack.TryGetValue(out string sv).ShouldBeTrue();
            sv.ShouldBe("zero-box");

            string bfDefXml = XmlSerializer.Serialize(default(BoxingFreeValue));
            var bfDefBack = XmlSerializer.Deserialize<BoxingFreeValue>(bfDefXml);
            bfDefBack.HasValue.ShouldBeFalse();
        }

        [Test]
        public async Task SourceGenerated_CSharp15Unions_WorkWithReflectionDisabled_SyncAndAsync()
        {
            var context = CSharpUnionGenContext.Default;

            // Envelope containing union, nullable union, and List<union>
            var env = new CSharpUnionEnvelope
            {
                Owner = "Chase",
                Primary = new CSharpCat { Name = "Socks", Lives = 9 },
                Backup = new CSharpBird("Owl"),
                Roster = [new CSharpDog { Breed = "Lab", GoodBoy = true }, new CSharpCat { Name = "Pip", Lives = 8 }],
            };

            string xml = XmlSerializer.Serialize(env, context);
            var back = XmlSerializer.Deserialize<CSharpUnionEnvelope>(xml, context);
            back.ShouldNotBeNull();
            back!.Owner.ShouldBe("Chase");
            back.Primary.Value.ShouldBeOfType<CSharpCat>().Name.ShouldBe("Socks");
            (back.Backup!.Value.Value).ShouldBeOfType<CSharpBird>().Species.ShouldBe("Owl");
            back.Roster.Count.ShouldBe(2);
            back.Roster[0].Value.ShouldBeOfType<CSharpDog>().Breed.ShouldBe("Lab");

            // Generic union via source-gen
            CSharpGenericResult<CSharpCat, CSharpError> res = new CSharpError { Code = "404", Message = "Missing" };
            string resXml = XmlSerializer.Serialize(res, context);
            var resBack = XmlSerializer.Deserialize<CSharpGenericResult<CSharpCat, CSharpError>>(resXml, context);
            resBack.Value.ShouldBeOfType<CSharpError>().Code.ShouldBe("404");

            // Discriminator + Structural + Recursive + BoxingFree via source-gen
            string discXml = XmlSerializer.Serialize<CSharpDiscUnion>(new CSharpCat { Name = "Disc", Lives = 3 }, context);
            var discBack = XmlSerializer.Deserialize<CSharpDiscUnion>(discXml, context);
            discBack.Value.ShouldBeOfType<CSharpCat>().Name.ShouldBe("Disc");

            string structXml = XmlSerializer.Serialize<CSharpStructuralUnion>(new CSharpBeta { BetaScore = 99, BetaFlag = true }, context);
            var structBack = XmlSerializer.Deserialize<CSharpStructuralUnion>(structXml, context);
            structBack.Value.ShouldBeOfType<CSharpBeta>().BetaScore.ShouldBe(99);

            string bfXml = XmlSerializer.Serialize(new BoxingFreeValue("aot-safe"), context);
            var bfBack = XmlSerializer.Deserialize<BoxingFreeValue>(bfXml, context);
            bfBack.TryGetValue(out string bfv).ShouldBeTrue();
            bfv.ShouldBe("aot-safe");

            string bfnXml = XmlSerializer.Serialize(new BoxingFreeNullableNoHasValue("nullable-ok"), context);
            var bfnBack = XmlSerializer.Deserialize<BoxingFreeNullableNoHasValue>(bfnXml, context);
            bfnBack.TryGetValue(out string? bfnVal).ShouldBeTrue();
            bfnVal.ShouldBe("nullable-ok");

            // Async PipeWriter / PipeReader with reflection disabled
            var pipe = new Pipe();
            await XmlSerializer.SerializeAsync(pipe.Writer, env, context);
            await pipe.Writer.CompleteAsync();
            var pipeBack = await XmlSerializer.DeserializeAsync<CSharpUnionEnvelope>(pipe.Reader, context);
            await pipe.Reader.CompleteAsync();
            pipeBack.ShouldNotBeNull();
            (pipeBack!.Primary.Value).ShouldBeOfType<CSharpCat>().Name.ShouldBe("Socks");
        }

        [Test]
        public void SourceGenerator_ReportsSTXG006_ForAmbiguousUnionWithoutClassifier_AndSucceedsWithClassifier()
        {
            const string ambiguousSource = """
                using CoreXml.Serialization;
                namespace TestGen;

                [XmlRoot("Shared")]
                public sealed class CaseA { public string A { get; set; } = ""; }

                [XmlRoot("Shared")]
                public sealed class CaseB { public int B { get; set; } }

                public union AmbiguousUnion(CaseA, CaseB);

                [XmlSerializable(typeof(AmbiguousUnion))]
                public partial class AmbiguousContext : XmlSerializerContext;
                """;

            var diagnostics = RunGenerator(ambiguousSource);
            diagnostics.Any(d => string.Equals(d.Id, "CXMLG006", StringComparison.Ordinal)).ShouldBeTrue();

            const string resolvedSource = """
                using CoreXml.Serialization;
                namespace TestGen;

                [XmlRoot("Shared")]
                public sealed class CaseA { public string A { get; set; } = ""; }

                [XmlRoot("Shared")]
                public sealed class CaseB { public int B { get; set; } }

                [XmlUnion(TypeClassifier = typeof(XmlUnionStructuralClassifier))]
                public union ResolvedUnion(CaseA, CaseB);

                [XmlSerializable(typeof(ResolvedUnion))]
                public partial class ResolvedContext : XmlSerializerContext;
                """;

            var resolvedDiagnostics = RunGenerator(resolvedSource);
            resolvedDiagnostics.Any(d => d.Severity == DiagnosticSeverity.Error).ShouldBeFalse();
        }

        private static IReadOnlyList<Diagnostic> RunGenerator(string source)
        {
            var parseOptions = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview);
            var tree = CSharpSyntaxTree.ParseText(source, parseOptions);
            var references = AppDomain.CurrentDomain.GetAssemblies()
                .Where(a => !a.IsDynamic && !string.IsNullOrEmpty(a.Location))
                .Select(a => MetadataReference.CreateFromFile(a.Location))
                .Cast<MetadataReference>()
                .ToList();
            var compilation = CSharpCompilation.Create(
                "UnionGeneratorTest",
                [tree],
                references,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

            var generator = new CoreXml.SourceGeneration.XmlSerializerGenerator();
            GeneratorDriver driver = CSharpGeneratorDriver.Create(
                generators: [generator.AsSourceGenerator()],
                parseOptions: parseOptions);
            driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out _, out var genDiagnostics);
            return genDiagnostics;
        }
    }
}
