using System.IO.Pipelines;
using CoreXml.Serialization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests.ClosedHierarchyNet11
{
    // 1. Per-type opt-in closed hierarchy with nested closed branch AND open concrete descendant
    [XmlPolymorphic(InferClosedTypePolymorphism = true)]
    public closed class ClosedShape
    {
        public string Color { get; set; } = string.Empty;
    }

    public sealed class ClosedCircle : ClosedShape
    {
        public double Radius { get; set; }
    }

    public closed class ClosedPolygon : ClosedShape
    {
        public int Sides { get; set; }
    }

    public sealed class ClosedTriangle : ClosedPolygon
    {
        public double BaseLength { get; set; }
    }

    public sealed class ClosedPentagon : ClosedPolygon
    {
        public double EdgeLength { get; set; }
    }

    // Open concrete descendant of a closed hierarchy: registered as exact type, while further subtypes are rejected
    public class OpenCustomShape : ClosedShape
    {
        public string Description { get; set; } = string.Empty;
    }

    public sealed class UnregisteredCustomSub : OpenCustomShape
    {
        public int Extra { get; set; }
    }

    // 2. Global opt-in closed hierarchy (no [XmlPolymorphic] on type)
    public closed class GlobalClosedEvent
    {
        public string Source { get; set; } = string.Empty;
    }

    public sealed class CreatedEvent : GlobalClosedEvent
    {
        public int Id { get; set; }
    }

    public sealed class DeletedEvent : GlobalClosedEvent
    {
        public string Reason { get; set; } = string.Empty;
    }

    // 3. Per-type explicit opt-out from global InferClosedTypePolymorphism = true
    [XmlPolymorphic(InferClosedTypePolymorphism = false)]
    public closed class OptedOutClosedBase
    {
        public string Label { get; set; } = string.Empty;
    }

    public sealed class OptedOutChild : OptedOutClosedBase
    {
        public int Value { get; set; }
    }

    // 4. Explicit [XmlDerivedType] replaces inference (does NOT extend it)
    [XmlDerivedType(typeof(ExplicitOnlyA), "onlyA")]
    public closed class ExplicitOverrideClosedBase
    {
        public string Name { get; set; } = string.Empty;
    }

    public sealed class ExplicitOnlyA : ExplicitOverrideClosedBase
    {
        public int A { get; set; }
    }

    public sealed class InferredExcludedB : ExplicitOverrideClosedBase
    {
        public int B { get; set; }
    }

    // 5. Generic closed hierarchy with open generic derived types + closed specialization
    [XmlPolymorphic(InferClosedTypePolymorphism = true)]
    public closed class ClosedResult<T>
    {
        public string TraceId { get; set; } = string.Empty;
    }

    public sealed class ClosedOk<T> : ClosedResult<T>
    {
        public T? Value { get; set; }
    }

    public sealed class ClosedErr<T> : ClosedResult<T>
    {
        public string Message { get; set; } = string.Empty;
    }

    public sealed class ClosedIntSpecial : ClosedResult<int>
    {
        public int Code { get; set; }
    }

    // 5b. Closed hierarchy with explicit [XmlRoot] on base (must NOT collide across derived classes)
    [XmlRoot("NamedClosedRoot")]
    [XmlPolymorphic(InferClosedTypePolymorphism = true)]
    public closed class NamedRootClosedBase
    {
        public string Id { get; set; } = string.Empty;
    }

    public sealed class NamedRootAlpha : NamedRootClosedBase
    {
        public int A { get; set; }
    }

    public sealed class NamedRootBeta : NamedRootClosedBase
    {
        public string B { get; set; } = string.Empty;
    }

    // 6. Negative closed hierarchies for reflection error checks
    [XmlPolymorphic(InferClosedTypePolymorphism = true)]
    public closed class CollidingClosedBase;

    [XmlRoot("SameToken")]
    public sealed class CollidingA : CollidingClosedBase;

    [XmlRoot("SameToken")]
    public sealed class CollidingB : CollidingClosedBase;

    [XmlPolymorphic(InferClosedTypePolymorphism = true)]
    public closed class OpenAbstractClosedBase;

    public abstract class OpenAbstractBranch : OpenAbstractClosedBase;

    [XmlPolymorphic(InferClosedTypePolymorphism = true)]
    public closed class NonPublicClosedBase;

    internal sealed class InternalClosedChild : NonPublicClosedBase;

    // Context WITH InferClosedTypePolymorphism = true
    [XmlSourceGenerationOptions(InferClosedTypePolymorphism = true)]
    [XmlSerializable(typeof(ClosedShape))]
    [XmlSerializable(typeof(GlobalClosedEvent))]
    [XmlSerializable(typeof(ExplicitOverrideClosedBase))]
    [XmlSerializable(typeof(ClosedResult<int>), TypeInfoPropertyName = "ClosedResultInt")]
    [XmlSerializable(typeof(ClosedResult<string>), TypeInfoPropertyName = "ClosedResultString")]
    [XmlSerializable(typeof(NamedRootClosedBase))]
    public partial class ClosedHierarchyGenContext : XmlSerializerContext;

    // Context WITHOUT InferClosedTypePolymorphism for GlobalClosedEvent (explicit non-inferred registry control)
    [XmlSerializable(typeof(ExplicitOverrideClosedBase))]
    public partial class NonInferringGenContext : XmlSerializerContext;
}

namespace CoreXml.Tests
{
    using CoreXml.Tests.ClosedHierarchyNet11;

    public sealed class CSharp15ClosedHierarchyTests
    {
        [Test]
        public async Task PerTypeClosedHierarchy_NestedClosedBranches_AndOpenDescendant_AgreeBetweenReflectionAndGenerator()
        {
            var context = ClosedHierarchyGenContext.Default;

            ClosedShape[] samples =
            [
                new ClosedCircle { Color = "red", Radius = 2.5 },
                new ClosedTriangle { Color = "blue", Sides = 3, BaseLength = 6.0 },
                new ClosedPentagon { Color = "green", Sides = 5, EdgeLength = 4.0 },
                new OpenCustomShape { Color = "gold", Description = "star" },
            ];

            foreach (ClosedShape sample in samples)
            {
                string reflXml = XmlSerializer.Serialize(sample);
                string genXml = XmlSerializer.Serialize(sample, context);
                genXml.ShouldBe(reflXml);

                ClosedShape? reflBack = XmlSerializer.Deserialize<ClosedShape>(reflXml);
                ClosedShape? genBack = XmlSerializer.Deserialize<ClosedShape>(genXml, context);
                reflBack!.GetType().ShouldBe(sample.GetType());
                genBack!.GetType().ShouldBe(sample.GetType());
                genBack.Color.ShouldBe(sample.Color);
            }

            // Unregistered subtype of open descendant MUST be rejected by both reflection and generator
            ClosedShape unregistered = new UnregisteredCustomSub { Color = "black", Description = "sneaky", Extra = 9 };
            ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => XmlSerializer.Serialize(unregistered));
            ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => XmlSerializer.Serialize(unregistered, context));

            // Async PipeWriter / PipeReader round-trip for nested closed branch
            var pipe = new Pipe();
            ClosedShape tri = new ClosedTriangle { Color = "cyan", Sides = 3, BaseLength = 9.5 };
            await XmlSerializer.SerializeAsync(pipe.Writer, tri, context);
            await pipe.Writer.CompleteAsync();
            var pipeBack = (await XmlSerializer.DeserializeAsync<ClosedShape>(pipe.Reader, context)).ShouldBeOfType<ClosedTriangle>();
            await pipe.Reader.CompleteAsync();
            pipeBack.BaseLength.ShouldBe(9.5);
        }

        [Test]
        public void GlobalOptIn_PerTypeOptOut_AndExplicitOverrideReplacement_PreserveRegistryAuthority()
        {
            // Default options (InferClosedTypePolymorphism = false): GlobalClosedEvent is abstract with no explicit regs -> throws
            ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => XmlSerializer.Serialize<GlobalClosedEvent>(new CreatedEvent { Source = "s", Id = 1 }));

            // Global opt-in options: GlobalClosedEvent infers CreatedEvent & DeletedEvent
            var globalOptions = new XmlSerializerOptions { InferClosedTypePolymorphism = true };
            var genContext = ClosedHierarchyGenContext.Default;

            GlobalClosedEvent ev = new DeletedEvent { Source = "audit", Reason = "expired" };
            string reflXml = XmlSerializer.Serialize(ev, globalOptions);
            string genXml = XmlSerializer.Serialize(ev, genContext);
            genXml.ShouldBe(reflXml);
            var evBack = XmlSerializer.Deserialize<GlobalClosedEvent>(genXml, genContext).ShouldBeOfType<DeletedEvent>();
            evBack.Reason.ShouldBe("expired");

            // Per-type [XmlPolymorphic(InferClosedTypePolymorphism = false)] opts out of global option
            ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() =>
                XmlSerializer.Serialize<OptedOutClosedBase>(new OptedOutChild { Label = "no", Value = 1 }, globalOptions));

            // Explicit [XmlDerivedType] REPLACES inference (ExplicitOnlyA works, InferredExcludedB is rejected!)
            ExplicitOverrideClosedBase a = new ExplicitOnlyA { Name = "a", A = 7 };
            string aXml = XmlSerializer.Serialize(a, globalOptions);
            aXml.ShouldContain("onlyA",Shouldly.Case.Sensitive);
            XmlSerializer.Serialize(a, genContext).ShouldBe(aXml);
            var aBack = XmlSerializer.Deserialize<ExplicitOverrideClosedBase>(aXml, genContext).ShouldBeOfType<ExplicitOnlyA>();
            aBack.A.ShouldBe(7);

            ExplicitOverrideClosedBase b = new InferredExcludedB { Name = "b", B = 8 };
            ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => XmlSerializer.Serialize(b, globalOptions));
            ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => XmlSerializer.Serialize(b, genContext));

            // Enabling ONLY runtime InferClosedTypePolymorphism = true on a generated context never adds ungenerated types
            var runtimeOnlyCtx = new NonInferringGenContext(new XmlSerializerOptions { InferClosedTypePolymorphism = true });
            ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => XmlSerializer.Serialize(b, runtimeOnlyCtx));
        }

        [Test]
        public void GenericClosedHierarchy_BindsOpenGenericDerivedAndFiltersSpecializedSiblings()
        {
            var context = ClosedHierarchyGenContext.Default;

            // ClosedResult<int>: ClosedOk<int>, ClosedErr<int>, AND ClosedIntSpecial all work!
            ClosedResult<int> okInt = new ClosedOk<int> { TraceId = "t1", Value = 42 };
            XmlSerializer.Serialize(okInt, context).ShouldBe(XmlSerializer.Serialize(okInt));
            XmlSerializer.Deserialize<ClosedResult<int>>(XmlSerializer.Serialize(okInt, context), context).ShouldBeOfType<ClosedOk<int>>().Value.ShouldBe(42);

            ClosedResult<int> special = new ClosedIntSpecial { TraceId = "t2", Code = 200 };
            XmlSerializer.Serialize(special, context).ShouldBe(XmlSerializer.Serialize(special));
            XmlSerializer.Deserialize<ClosedResult<int>>(XmlSerializer.Serialize(special, context), context).ShouldBeOfType<ClosedIntSpecial>().Code.ShouldBe(200);

            // ClosedResult<string>: ClosedOk<string> & ClosedErr<string> work; ClosedIntSpecial is skipped cleanly
            ClosedResult<string> errStr = new ClosedErr<string> { TraceId = "t3", Message = "oops" };
            XmlSerializer.Serialize(errStr, context).ShouldBe(XmlSerializer.Serialize(errStr));
            XmlSerializer.Deserialize<ClosedResult<string>>(XmlSerializer.Serialize(errStr, context), context).ShouldBeOfType<ClosedErr<string>>().Message.ShouldBe("oops");

            // Closed base with [XmlRoot("NamedClosedRoot")] uses distinct derived names (never inherits base XmlRoot as token)
            NamedRootClosedBase alpha = new NamedRootAlpha { Id = "a1", A = 5 };
            NamedRootClosedBase beta = new NamedRootBeta { Id = "b1", B = "two" };
            string reflAlpha = XmlSerializer.Serialize(alpha);
            string genAlpha = XmlSerializer.Serialize(alpha, context);
            genAlpha.ShouldBe(reflAlpha);
            genAlpha.ShouldContain("NamedClosedRoot",Shouldly.Case.Sensitive);
            genAlpha.ShouldContain("NamedRootAlpha",Shouldly.Case.Sensitive);
            XmlSerializer.Deserialize<NamedRootClosedBase>(genAlpha, context).ShouldBeOfType<NamedRootAlpha>().A.ShouldBe(5);

            string reflBeta = XmlSerializer.Serialize(beta);
            string genBeta = XmlSerializer.Serialize(beta, context);
            genBeta.ShouldBe(reflBeta);
            genBeta.ShouldContain("NamedRootBeta",Shouldly.Case.Sensitive);
            XmlSerializer.Deserialize<NamedRootClosedBase>(genBeta, context).ShouldBeOfType<NamedRootBeta>().B.ShouldBe("two");
        }

        [Test]
        public void ClosedHierarchy_Collisions_OpenAbstract_AndInaccessibleDescendants_FailInReflectionAndGenerator()
        {
            // Reflection rejects all three
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => XmlSerializer.Serialize<CollidingClosedBase>(new CollidingA()));
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => XmlSerializer.Serialize<OpenAbstractClosedBase>(null!));
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => XmlSerializer.Serialize<NonPublicClosedBase>(null!));

            // Generator reports CXMLG007 for duplicate inferred token
            const string collidingSource = """
                using CoreXml.Serialization;
                namespace GenClosedTest;

                [XmlPolymorphic(InferClosedTypePolymorphism = true)]
                public closed class CBase;
                [XmlRoot("Dup")] public sealed class CA : CBase;
                [XmlRoot("Dup")] public sealed class CB : CBase;

                [XmlSerializable(typeof(CBase))]
                public partial class CBaseCtx : XmlSerializerContext;
                """;
            RunGenerator(collidingSource).Any(d => string.Equals(d.Id, "CXMLG007", StringComparison.Ordinal)).ShouldBeTrue();

            // Generator reports CXMLG007 for abstract non-closed descendant
            const string openAbstractSource = """
                using CoreXml.Serialization;
                namespace GenClosedTest;

                [XmlPolymorphic(InferClosedTypePolymorphism = true)]
                public closed class ABase;
                public abstract class OpenMid : ABase;

                [XmlSerializable(typeof(ABase))]
                public partial class ABaseCtx : XmlSerializerContext;
                """;
            RunGenerator(openAbstractSource).Any(d => string.Equals(d.Id, "CXMLG007", StringComparison.Ordinal)).ShouldBeTrue();

            // Generator reports CXMLG008 warning when InferClosedTypePolymorphism = true is combined with explicit [XmlDerivedType]
            const string redundantSource = """
                using CoreXml.Serialization;
                namespace GenClosedTest;

                [XmlPolymorphic(InferClosedTypePolymorphism = true)]
                [XmlDerivedType(typeof(Child1), "c1")]
                public closed class RedundantBase;
                public sealed class Child1 : RedundantBase;

                [XmlSerializable(typeof(RedundantBase))]
                public partial class RedundantCtx : XmlSerializerContext;
                """;
            var redundantDiags = RunGenerator(redundantSource);
            redundantDiags.Any(d => string.Equals(d.Id, "CXMLG008", StringComparison.Ordinal) && d.Severity == DiagnosticSeverity.Warning).ShouldBeTrue();
            redundantDiags.Any(d => d.Severity == DiagnosticSeverity.Error).ShouldBeFalse();
        }
        [TestCase(false)]
        [TestCase(true)]
        public void ContextsSharingAnExplicitBase_AnalyzeNestedClosedBranchesWithTheirOwnPolicy(bool inferredFirst)
        {
            const string models = """
                using CoreXml.Serialization;
                [XmlDerivedType(typeof(Branch))]
                public abstract class Root;
                public abstract closed class Branch : Root;
                public sealed class Leaf : Branch;
                """;
            const string inferred = """
                [XmlSourceGenerationOptions(InferClosedTypePolymorphism = true)]
                [XmlSerializable(typeof(Root))]
                public partial class InferredContext : XmlSerializerContext;
                """;
            const string plain = """
                [XmlSerializable(typeof(Root))]
                public partial class PlainContext : XmlSerializerContext;
                """;
            string contexts = inferredFirst ? inferred + Environment.NewLine + plain : plain + Environment.NewLine + inferred;
            var diagnostics = RunGenerator(models + Environment.NewLine + contexts);
            var diagnostic = diagnostics.ShouldHaveSingleItem();
            diagnostic.Id.ShouldBe("CXMLG002");
            diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture).ShouldContain("has no concrete polymorphic derived types",Shouldly.Case.Sensitive);
        }

        private static IReadOnlyList<Diagnostic> RunGenerator(string source)
        {
            var parseOptions = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Latest);
            var tree = CSharpSyntaxTree.ParseText(source, parseOptions);
            var references = AppDomain.CurrentDomain.GetAssemblies()
                .Where(a => !a.IsDynamic && !string.IsNullOrEmpty(a.Location))
                .Select(a => MetadataReference.CreateFromFile(a.Location))
                .Cast<MetadataReference>()
                .ToList();
            var compilation = CSharpCompilation.Create(
                "ClosedHierarchyGeneratorTest",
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
