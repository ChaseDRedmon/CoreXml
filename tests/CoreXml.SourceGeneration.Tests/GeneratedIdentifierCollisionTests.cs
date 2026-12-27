using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using CoreXml;
using CoreXml.Serialization;
using CoreXml.SourceGeneration;
using CoreXml.TestSupport;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

// Issue #361: generated fast-path identifiers are derived from each model's fully qualified name, and the
// old "every non-alphanumeric character becomes _" mapping collided distinct names — class C in namespace
// A_B and class B_C in namespace A both became global__A_B_C, so one context registering both emitted a
// duplicate pending class and duplicate Read/Materialize members (CS0102/CS0111/CS0121 on c966692). The
// fixed-width hex escape makes the mapping injective; these tests pin the reported collision compiling and
// binding correctly in both directions, and that XML member names with punctuation never enter identifiers.
public sealed class GeneratedIdentifierCollisionTests
{
    private const string Sources = """
        global using System;
        global using CoreXml;
        global using CoreXml.Serialization;

        namespace A_B { public class C { [XmlElement("V")] public int V { get; set; } } }
        namespace A { public class B_C { [XmlElement("V")] public int V { get; set; } } }

        // Review P3 pins: a case-distinct twin and an underscore-in-namespace model whose literal text looks
        // like the hex escapes, decoded without confusion.
        namespace A { public class B_c { [XmlElement("V")] public int V { get; set; } } }
        namespace A_005F { public class Q_R { [XmlElement("V")] public int V { get; set; } } }

        // Review P3 coverage: the colliding types reached through a parent's nested member and collection,
        // exercising the nested/item identifier references, plus a getter-only member for write eligibility.
        public class Bag
        {
            [XmlElement("Child")] public A_B.C? Child { get; set; }
            [XmlElement("Items")] public System.Collections.Generic.List<A.B_C>? Items { get; set; }
        }

        public class MemberNames
        {
            [XmlElement("A-B")] public int Dash { get; set; }
            [XmlElement("A_B")] public int Underscore { get; set; }
            [XmlElement("A.B")] public int Dot { get; set; }
        }

        [XmlSerializable(typeof(A_B.C))]
        [XmlSerializable(typeof(A.B_C))]
        [XmlSerializable(typeof(A.B_c))]
        [XmlSerializable(typeof(A_005F.Q_R))]
        [XmlSerializable(typeof(MemberNames))]
        [XmlSerializable(typeof(Bag))]
        public partial class CollideContext : XmlSerializerContext { }
        """;

    private static readonly System.Collections.Immutable.ImmutableArray<MetadataReference> References = RoslynTestReferences.Full;

    private static Assembly EmitAndLoad(AssemblyLoadContext load, Compilation output, string prefix)
    {
        if (!RoslynTestHarness.ArchiveImagesEnabled)
        {
            using var peStream = new MemoryStream();
            output.Emit(peStream).Success.ShouldBeTrue();
            peStream.Position = 0;
            return load.LoadFromStream(peStream);
        }

        string dir = Path.Combine(Environment.GetEnvironmentVariable("STX_XML_TEST_IMAGE_ROOT")
            ?? throw new InvalidOperationException("Set STX_XML_TEST_IMAGE_ROOT to a fresh exclusive artifact root."),
            prefix + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var pe = Path.Combine(dir, output.AssemblyName + ".dll");
        var pdb = Path.ChangeExtension(pe, ".pdb");
        using (var peStream = new FileStream(pe, FileMode.CreateNew))
        using (var pdbStream = new FileStream(pdb, FileMode.CreateNew))
            output.Emit(peStream, pdbStream, options: new EmitOptions(debugInformationFormat: DebugInformationFormat.PortablePdb)).Success.ShouldBeTrue();

        using var peRead = File.OpenRead(pe);
        using var pdbRead = File.OpenRead(pdb);
        return load.LoadFromStream(peRead, pdbRead);
    }

    [Test]
    public void CollidingNamespaceBoundaryModels_CompileAndBindInBothDirections()
    {
        var compilation = CSharpCompilation.Create("IdentCollision" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(Sources, path: "input.cs", encoding: Encoding.UTF8)], References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

        GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var generatorDiagnostics);
        generatorDiagnostics.Where(d => d.Severity >= DiagnosticSeverity.Warning).ShouldBeEmpty();
        driver.GetRunResult().Results.ShouldHaveSingleItem().Exception.ShouldBeNull();
        output.GetDiagnostics().Any(d => d.Severity >= DiagnosticSeverity.Warning).ShouldBeFalse();

        var load = new AssemblyLoadContext("ident-collision", true);
        try
        {
            var assembly = EmitAndLoad(load, output, "ident-collision");
            var contextType = assembly.GetType("CollideContext", true)!;
            var typeC = assembly.GetType("A_B.C", true)!;
            var typeBC = assembly.GetType("A.B_C", true)!;

            foreach (object?[] args in new object?[][] { [], [null] })
            {
                var context = (XmlSerializerContext)Activator.CreateInstance(contextType, args)!;

                // Distinct values prove each document binds to its own type's members, not the twin's.
                context.TryDeserialize(typeC, Encoding.UTF8.GetBytes("<C><V>5</V></C>"), out var v1).ShouldBeTrue();
                v1!.GetType().ShouldBe(typeC);
                v1.GetType().GetProperty("V")!.GetValue(v1).ShouldBe(5);

                context.TryDeserialize(typeBC, Encoding.UTF8.GetBytes("<B_C><V>7</V></B_C>"), out var v2).ShouldBeTrue();
                v2!.GetType().ShouldBe(typeBC);
                v2.GetType().GetProperty("V")!.GetValue(v2).ShouldBe(7);

                // Case-distinct twin and escape-looking underscore namespace bind to their own types.
                var typeBc = assembly.GetType("A.B_c", true)!;
                context.TryDeserialize(typeBc, Encoding.UTF8.GetBytes("<B_c><V>9</V></B_c>"), out var v3).ShouldBeTrue();
                v3!.GetType().ShouldBe(typeBc);
                v3.GetType().GetProperty("V")!.GetValue(v3).ShouldBe(9);

                var typeQR = assembly.GetType("A_005F.Q_R", true)!;
                context.TryDeserialize(typeQR, Encoding.UTF8.GetBytes("<Q_R><V>11</V></Q_R>"), out var v4).ShouldBeTrue();
                v4!.GetType().ShouldBe(typeQR);
                v4.GetType().GetProperty("V")!.GetValue(v4).ShouldBe(11);

                byte[]? w1 = null;
                context.TrySerialize(typeC, v1, out w1).ShouldBeTrue();
                Encoding.UTF8.GetString(w1!).ShouldContain("<V>5</V>",Shouldly.Case.Sensitive);
                byte[]? w2 = null;
                context.TrySerialize(typeBC, v2, out w2).ShouldBeTrue();
                Encoding.UTF8.GetString(w2!).ShouldContain("<V>7</V>",Shouldly.Case.Sensitive);
            }
        }
        finally { load.Unload(); }
    }

    [Test]
    public void PunctuationMemberNames_RoundTripOnFastPath()
    {
        // Member XML names are runtime literals, never identifier fragments — dotted, underscored and dashed
        // names in one model keep working unchanged.
        var compilation = CSharpCompilation.Create("IdentMembers" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(Sources, path: "input.cs", encoding: Encoding.UTF8)], References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

        GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out _);
        output.GetDiagnostics().Any(d => d.Severity >= DiagnosticSeverity.Warning).ShouldBeFalse();

        var load = new AssemblyLoadContext("ident-members", true);
        try
        {
            var assembly = EmitAndLoad(load, output, "ident-members");
            var context = (XmlSerializerContext)Activator.CreateInstance(assembly.GetType("CollideContext", true)!, [])!;
            var members = assembly.GetType("MemberNames", true)!;
            const string doc = "<MemberNames><A-B>1</A-B><A_B>2</A_B><A.B>3</A.B></MemberNames>";
            context.TryDeserialize(members, Encoding.UTF8.GetBytes(doc), out var v).ShouldBeTrue();
            v!.GetType().GetProperty("Dash")!.GetValue(v).ShouldBe(1);
            v.GetType().GetProperty("Underscore")!.GetValue(v).ShouldBe(2);
            v.GetType().GetProperty("Dot")!.GetValue(v).ShouldBe(3);

            // Review P3: the write direction must reproduce the same punctuation names.
            context.TrySerialize(members, v, out var bytes).ShouldBeTrue();
            Encoding.UTF8.GetString(bytes!).ShouldBe(doc);
        }
        finally { load.Unload(); }
    }

    [Test]
    public void CollidingTypesReachedThroughParentNestedMemberAndCollection()
    {
        // Review P3: the nested-member and collection-item identifier references (distinct derivation sites)
        // must also resolve the colliding types correctly, not just the top-level dispatch.
        var compilation = CSharpCompilation.Create("IdentBag" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(Sources, path: "input.cs", encoding: Encoding.UTF8)], References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

        GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out _);
        output.GetDiagnostics().Any(d => d.Severity >= DiagnosticSeverity.Warning).ShouldBeFalse();

        var load = new AssemblyLoadContext("ident-bag", true);
        try
        {
            var assembly = EmitAndLoad(load, output, "ident-bag");
            var context = (XmlSerializerContext)Activator.CreateInstance(assembly.GetType("CollideContext", true)!, [])!;
            var bagType = assembly.GetType("Bag", true)!;
            const string doc = "<Bag><Child><V>5</V></Child><Items><Item><V>7</V></Item></Items></Bag>";

            context.TryDeserialize(bagType, Encoding.UTF8.GetBytes(doc), out var v).ShouldBeTrue();
            var child = v!.GetType().GetProperty("Child")!.GetValue(v)!;
            child.GetType().GetProperty("V")!.GetValue(child).ShouldBe(5);
            var items = (System.Collections.IEnumerable)v!.GetType().GetProperty("Items")!.GetValue(v)!;
            var only = (items).Cast<object?>().ShouldHaveSingleItem()!;
            only!.GetType().GetProperty("V")!.GetValue(only).ShouldBe(7);

            context.TrySerialize(bagType, v, out var bytes).ShouldBeTrue();
            var written = Encoding.UTF8.GetString(bytes!);
            written.ShouldContain("<V>5</V>",Shouldly.Case.Sensitive);
            written.ShouldContain("<V>7</V>",Shouldly.Case.Sensitive);
        }
        finally { load.Unload(); }
    }
}