using System.IO.Pipelines;
using System.Runtime.CompilerServices;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace System.Text.Xml.Tests.UnionModelsNet11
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

namespace System.Text.Xml.Tests
{
    using System.Text.Xml.Tests.UnionModelsNet11;

    public sealed class CSharp15UnionContractsTests
    {
        [Fact]
        public void Reflection_CSharp15Union_Tagged_Scalar_Object_Record_And_Default_RoundTrip()
        {
            CSharpPet cat = new CSharpCat { Name = "Misty", Lives = 9 };
            string catXml = XmlSerializer.Serialize(cat);
            Assert.Equal("<CSharpPet><CSharpCat><Name>Misty</Name><Lives>9</Lives></CSharpCat></CSharpPet>", catXml);
            CSharpPet catBack = XmlSerializer.Deserialize<CSharpPet>(catXml);
            Assert.IsType<CSharpCat>(catBack.Value);
            Assert.Equal("Misty", ((CSharpCat)catBack.Value!).Name);

            // Positional record case
            CSharpPet bird = new CSharpBird("Falcon");
            string birdXml = XmlSerializer.Serialize(bird);
            Assert.Equal("<CSharpPet><CSharpBird><Species>Falcon</Species></CSharpBird></CSharpPet>", birdXml);
            CSharpPet birdBack = XmlSerializer.Deserialize<CSharpPet>(birdXml);
            Assert.Equal("Falcon", Assert.IsType<CSharpBird>(birdBack.Value).Species);

            // Scalar + object union
            CSharpScalarOrObject num = 42;
            string numXml = XmlSerializer.Serialize(num);
            Assert.Equal("<CSharpScalarOrObject><Int32>42</Int32></CSharpScalarOrObject>", numXml);
            CSharpScalarOrObject numBack = XmlSerializer.Deserialize<CSharpScalarOrObject>(numXml);
            Assert.Equal(42, Assert.IsType<int>(numBack.Value));

            // default(CSharpPet) -> xsi:nil="true" -> default(CSharpPet)
            string defXml = XmlSerializer.Serialize(default(CSharpPet));
            Assert.Contains("nil=\"true\"", defXml, StringComparison.Ordinal);
            CSharpPet defBack = XmlSerializer.Deserialize<CSharpPet>(defXml);
            Assert.Null(defBack.Value);

            // Nullable reference case (string?)
            CSharpNullablePayload nullStr = (string?)null;
            string nullXml = XmlSerializer.Serialize(nullStr);
            Assert.Contains("nil=\"true\"", nullXml, StringComparison.Ordinal);
            CSharpNullablePayload nullBack = XmlSerializer.Deserialize<CSharpNullablePayload>(nullXml);
            Assert.Null(nullBack.Value);
        }

        [Fact]
        public void Reflection_CSharp15Union_Generic_Nested_Recursive_Discriminator_Structural_And_BoxingFree()
        {
            // Closed generic union
            CSharpGenericResult<CSharpCat, CSharpError> ok = new CSharpCat { Name = "OkCat", Lives = 5 };
            string okXml = XmlSerializer.Serialize(ok);
            var okBack = XmlSerializer.Deserialize<CSharpGenericResult<CSharpCat, CSharpError>>(okXml);
            Assert.Equal("OkCat", Assert.IsType<CSharpCat>(okBack.Value).Name);

            CSharpGenericResult<CSharpCat, CSharpError> err = new CSharpError { Code = "E1", Message = "Boom" };
            string errXml = XmlSerializer.Serialize(err);
            var errBack = XmlSerializer.Deserialize<CSharpGenericResult<CSharpCat, CSharpError>>(errXml);
            Assert.Equal("E1", Assert.IsType<CSharpError>(errBack.Value).Code);

            // DiscriminatorAttribute
            CSharpDiscUnion disc = new CSharpDog { Breed = "Collie", GoodBoy = true };
            string discXml = XmlSerializer.Serialize(disc);
            Assert.Contains("case=\"CSharpDog\"", discXml, StringComparison.Ordinal);
            var discBack = XmlSerializer.Deserialize<CSharpDiscUnion>(discXml);
            Assert.Equal("Collie", Assert.IsType<CSharpDog>(discBack.Value).Breed);

            // Structural unwrapped classifier
            CSharpStructuralUnion alpha = new CSharpAlpha { AlphaId = "A1", AlphaText = "hello" };
            string alphaXml = XmlSerializer.Serialize(alpha);
            Assert.Equal("<CSharpStructuralUnion alphaId=\"A1\"><AlphaText>hello</AlphaText></CSharpStructuralUnion>", alphaXml);
            var alphaBack = XmlSerializer.Deserialize<CSharpStructuralUnion>(alphaXml);
            Assert.Equal("A1", Assert.IsType<CSharpAlpha>(alphaBack.Value).AlphaId);

            CSharpStructuralUnion intCase = 123;
            string intXml = XmlSerializer.Serialize(intCase);
            Assert.Equal("<CSharpStructuralUnion>123</CSharpStructuralUnion>", intXml);
            var intBack = XmlSerializer.Deserialize<CSharpStructuralUnion>(intXml);
            Assert.Equal(123, Assert.IsType<int>(intBack.Value));

            // Nested union
            CSharpOuterUnion outer = (CSharpPet)new CSharpDog { Breed = "Poodle", GoodBoy = true };
            string outerXml = XmlSerializer.Serialize(outer);
            var outerBack = XmlSerializer.Deserialize<CSharpOuterUnion>(outerXml);
            var innerPet = Assert.IsType<CSharpPet>(outerBack.Value);
            Assert.Equal("Poodle", Assert.IsType<CSharpDog>(innerPet.Value).Breed);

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
            var rootBin = Assert.IsType<CSharpBinary>(exprBack.Value);
            Assert.Equal("+", rootBin.Op);
            Assert.Equal(3, Assert.IsType<CSharpLiteral>(rootBin.Left.Value).Value);
            var rightBin = Assert.IsType<CSharpBinary>(rootBin.Right.Value);
            Assert.Equal(5, Assert.IsType<CSharpLiteral>(rightBin.Right.Value).Value);

            // Boxing-free custom [Union] struct without IUnion
            var bfInt = new BoxingFreeValue(77);
            string bfIntXml = XmlSerializer.Serialize(bfInt);
            var bfIntBack = XmlSerializer.Deserialize<BoxingFreeValue>(bfIntXml);
            Assert.True(bfIntBack.HasValue);
            Assert.True(bfIntBack.TryGetValue(out int iv));
            Assert.Equal(77, iv);

            var bfStr = new BoxingFreeValue("zero-box");
            string bfStrXml = XmlSerializer.Serialize(bfStr);
            var bfStrBack = XmlSerializer.Deserialize<BoxingFreeValue>(bfStrXml);
            Assert.True(bfStrBack.TryGetValue(out string sv));
            Assert.Equal("zero-box", sv);

            string bfDefXml = XmlSerializer.Serialize(default(BoxingFreeValue));
            var bfDefBack = XmlSerializer.Deserialize<BoxingFreeValue>(bfDefXml);
            Assert.False(bfDefBack.HasValue);
        }

        [Fact]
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
            Assert.NotNull(back);
            Assert.Equal("Chase", back!.Owner);
            Assert.Equal("Socks", Assert.IsType<CSharpCat>(back.Primary.Value).Name);
            Assert.Equal("Owl", Assert.IsType<CSharpBird>(back.Backup!.Value.Value).Species);
            Assert.Equal(2, back.Roster.Count);
            Assert.Equal("Lab", Assert.IsType<CSharpDog>(back.Roster[0].Value).Breed);

            // Generic union via source-gen
            CSharpGenericResult<CSharpCat, CSharpError> res = new CSharpError { Code = "404", Message = "Missing" };
            string resXml = XmlSerializer.Serialize(res, context);
            var resBack = XmlSerializer.Deserialize<CSharpGenericResult<CSharpCat, CSharpError>>(resXml, context);
            Assert.Equal("404", Assert.IsType<CSharpError>(resBack.Value).Code);

            // Discriminator + Structural + Recursive + BoxingFree via source-gen
            string discXml = XmlSerializer.Serialize<CSharpDiscUnion>(new CSharpCat { Name = "Disc", Lives = 3 }, context);
            var discBack = XmlSerializer.Deserialize<CSharpDiscUnion>(discXml, context);
            Assert.Equal("Disc", Assert.IsType<CSharpCat>(discBack.Value).Name);

            string structXml = XmlSerializer.Serialize<CSharpStructuralUnion>(new CSharpBeta { BetaScore = 99, BetaFlag = true }, context);
            var structBack = XmlSerializer.Deserialize<CSharpStructuralUnion>(structXml, context);
            Assert.Equal(99, Assert.IsType<CSharpBeta>(structBack.Value).BetaScore);

            string bfXml = XmlSerializer.Serialize(new BoxingFreeValue("aot-safe"), context);
            var bfBack = XmlSerializer.Deserialize<BoxingFreeValue>(bfXml, context);
            Assert.True(bfBack.TryGetValue(out string bfv));
            Assert.Equal("aot-safe", bfv);

            string bfnXml = XmlSerializer.Serialize(new BoxingFreeNullableNoHasValue("nullable-ok"), context);
            var bfnBack = XmlSerializer.Deserialize<BoxingFreeNullableNoHasValue>(bfnXml, context);
            Assert.True(bfnBack.TryGetValue(out string? bfnVal));
            Assert.Equal("nullable-ok", bfnVal);

            // Async PipeWriter / PipeReader with reflection disabled
            var pipe = new Pipe();
            await XmlSerializer.SerializeAsync(pipe.Writer, env, context);
            await pipe.Writer.CompleteAsync();
            var pipeBack = await XmlSerializer.DeserializeAsync<CSharpUnionEnvelope>(pipe.Reader, context);
            await pipe.Reader.CompleteAsync();
            Assert.NotNull(pipeBack);
            Assert.Equal("Socks", Assert.IsType<CSharpCat>(pipeBack!.Primary.Value).Name);
        }

        [Fact]
        public void SourceGenerator_ReportsSTXG006_ForAmbiguousUnionWithoutClassifier_AndSucceedsWithClassifier()
        {
            const string ambiguousSource = """
                using System.Text.Xml.Serialization;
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
            Assert.Contains(diagnostics, d => string.Equals(d.Id, "STXG006", StringComparison.Ordinal));

            const string resolvedSource = """
                using System.Text.Xml.Serialization;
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
            Assert.DoesNotContain(resolvedDiagnostics, d => d.Severity == DiagnosticSeverity.Error);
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

            var generator = new System.Text.Xml.SourceGeneration.XmlSerializerGenerator();
            GeneratorDriver driver = CSharpGeneratorDriver.Create(
                generators: [generator.AsSourceGenerator()],
                parseOptions: parseOptions);
            driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out _, out var genDiagnostics);
            return genDiagnostics;
        }
    }
}
