using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.SourceGeneration;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;
using Xunit;

namespace SystemTextXml.Tests;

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
        global using System.Text.Xml;
        global using System.Text.Xml.Serialization;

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

    private static readonly string Core = typeof(XmlSerializerOptions).Assembly.Location;

    [Fact]
    public void CollidingNamespaceBoundaryModels_CompileAndBindInBothDirections()
    {
        MetadataReference[] references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator).Distinct(StringComparer.Ordinal)
            .Where(p => !string.Equals(p, Core, StringComparison.Ordinal)).Select(p => MetadataReference.CreateFromFile(p)).Append(MetadataReference.CreateFromFile(Core)).ToArray();
        var compilation = CSharpCompilation.Create("IdentCollision" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(Sources, path: "input.cs", encoding: Encoding.UTF8)], references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

        GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var generatorDiagnostics);
        Assert.Empty(generatorDiagnostics.Where(d => d.Severity >= DiagnosticSeverity.Warning));
        Assert.Null(Assert.Single(driver.GetRunResult().Results).Exception);
        Assert.DoesNotContain(output.GetDiagnostics(), d => d.Severity >= DiagnosticSeverity.Warning);

        string dir = Path.Combine(Environment.GetEnvironmentVariable("STX_XML_TEST_IMAGE_ROOT")
            ?? throw new InvalidOperationException("Set STX_XML_TEST_IMAGE_ROOT to a fresh exclusive artifact root."),
            "ident-collision-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var pe = Path.Combine(dir, compilation.AssemblyName + ".dll");
        var pdb = Path.ChangeExtension(pe, ".pdb");
        using (var peStream = new FileStream(pe, FileMode.CreateNew))
        using (var pdbStream = new FileStream(pdb, FileMode.CreateNew))
            Assert.True(output.Emit(peStream, pdbStream, options: new EmitOptions(debugInformationFormat: DebugInformationFormat.PortablePdb)).Success);

        var load = new AssemblyLoadContext("ident-collision", true);
        try
        {
            using var peRead = File.OpenRead(pe);
            using var pdbRead = File.OpenRead(pdb);
            var assembly = load.LoadFromStream(peRead, pdbRead);
            var contextType = assembly.GetType("CollideContext", true)!;
            var typeC = assembly.GetType("A_B.C", true)!;
            var typeBC = assembly.GetType("A.B_C", true)!;

            foreach (object?[] args in new object?[][] { [], [null] })
            {
                var context = (XmlSerializerContext)Activator.CreateInstance(contextType, args)!;

                // Distinct values prove each document binds to its own type's members, not the twin's.
                Assert.True(context.TryDeserialize(typeC, Encoding.UTF8.GetBytes("<C><V>5</V></C>"), out var v1));
                Assert.Equal(typeC, v1!.GetType());
                Assert.Equal(5, v1.GetType().GetProperty("V")!.GetValue(v1));

                Assert.True(context.TryDeserialize(typeBC, Encoding.UTF8.GetBytes("<B_C><V>7</V></B_C>"), out var v2));
                Assert.Equal(typeBC, v2!.GetType());
                Assert.Equal(7, v2.GetType().GetProperty("V")!.GetValue(v2));

                // Case-distinct twin and escape-looking underscore namespace bind to their own types.
                var typeBc = assembly.GetType("A.B_c", true)!;
                Assert.True(context.TryDeserialize(typeBc, Encoding.UTF8.GetBytes("<B_c><V>9</V></B_c>"), out var v3));
                Assert.Equal(typeBc, v3!.GetType());
                Assert.Equal(9, v3.GetType().GetProperty("V")!.GetValue(v3));

                var typeQR = assembly.GetType("A_005F.Q_R", true)!;
                Assert.True(context.TryDeserialize(typeQR, Encoding.UTF8.GetBytes("<Q_R><V>11</V></Q_R>"), out var v4));
                Assert.Equal(typeQR, v4!.GetType());
                Assert.Equal(11, v4.GetType().GetProperty("V")!.GetValue(v4));

                byte[]? w1 = null;
                Assert.True(context.TrySerialize(typeC, v1, out w1));
                Assert.Contains("<V>5</V>", Encoding.UTF8.GetString(w1!));
                byte[]? w2 = null;
                Assert.True(context.TrySerialize(typeBC, v2, out w2));
                Assert.Contains("<V>7</V>", Encoding.UTF8.GetString(w2!));
            }
        }
        finally { load.Unload(); }
    }

    [Fact]
    public void PunctuationMemberNames_RoundTripOnFastPath()
    {
        // Member XML names are runtime literals, never identifier fragments — dotted, underscored and dashed
        // names in one model keep working unchanged.
        MetadataReference[] references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator).Distinct(StringComparer.Ordinal)
            .Where(p => !string.Equals(p, Core, StringComparison.Ordinal)).Select(p => MetadataReference.CreateFromFile(p)).Append(MetadataReference.CreateFromFile(Core)).ToArray();
        var compilation = CSharpCompilation.Create("IdentMembers" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(Sources, path: "input.cs", encoding: Encoding.UTF8)], references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

        GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out _);
        Assert.DoesNotContain(output.GetDiagnostics(), d => d.Severity >= DiagnosticSeverity.Warning);

        string dir = Path.Combine(Environment.GetEnvironmentVariable("STX_XML_TEST_IMAGE_ROOT")
            ?? throw new InvalidOperationException("Set STX_XML_TEST_IMAGE_ROOT to a fresh exclusive artifact root."),
            "ident-members-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var pe = Path.Combine(dir, compilation.AssemblyName + ".dll");
        var pdb = Path.ChangeExtension(pe, ".pdb");
        using (var peStream = new FileStream(pe, FileMode.CreateNew))
        using (var pdbStream = new FileStream(pdb, FileMode.CreateNew))
            Assert.True(output.Emit(peStream, pdbStream, options: new EmitOptions(debugInformationFormat: DebugInformationFormat.PortablePdb)).Success);

        var load = new AssemblyLoadContext("ident-members", true);
        try
        {
            using var peRead = File.OpenRead(pe);
            using var pdbRead = File.OpenRead(pdb);
            var assembly = load.LoadFromStream(peRead, pdbRead);
            var context = (XmlSerializerContext)Activator.CreateInstance(assembly.GetType("CollideContext", true)!, [])!;
            var members = assembly.GetType("MemberNames", true)!;
            const string doc = "<MemberNames><A-B>1</A-B><A_B>2</A_B><A.B>3</A.B></MemberNames>";
            Assert.True(context.TryDeserialize(members, Encoding.UTF8.GetBytes(doc), out var v));
            Assert.Equal(1, v!.GetType().GetProperty("Dash")!.GetValue(v));
            Assert.Equal(2, v.GetType().GetProperty("Underscore")!.GetValue(v));
            Assert.Equal(3, v.GetType().GetProperty("Dot")!.GetValue(v));

            // Review P3: the write direction must reproduce the same punctuation names.
            Assert.True(context.TrySerialize(members, v, out var bytes));
            Assert.Equal(doc, Encoding.UTF8.GetString(bytes!));
        }
        finally { load.Unload(); }
    }

    [Fact]
    public void CollidingTypesReachedThroughParentNestedMemberAndCollection()
    {
        // Review P3: the nested-member and collection-item identifier references (distinct derivation sites)
        // must also resolve the colliding types correctly, not just the top-level dispatch.
        MetadataReference[] references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator).Distinct(StringComparer.Ordinal)
            .Where(p => !string.Equals(p, Core, StringComparison.Ordinal)).Select(p => MetadataReference.CreateFromFile(p)).Append(MetadataReference.CreateFromFile(Core)).ToArray();
        var compilation = CSharpCompilation.Create("IdentBag" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(Sources, path: "input.cs", encoding: Encoding.UTF8)], references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

        GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()]);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out _);
        Assert.DoesNotContain(output.GetDiagnostics(), d => d.Severity >= DiagnosticSeverity.Warning);

        string dir = Path.Combine(Environment.GetEnvironmentVariable("STX_XML_TEST_IMAGE_ROOT")
            ?? throw new InvalidOperationException("Set STX_XML_TEST_IMAGE_ROOT to a fresh exclusive artifact root."),
            "ident-bag-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var pe = Path.Combine(dir, compilation.AssemblyName + ".dll");
        var pdb = Path.ChangeExtension(pe, ".pdb");
        using (var peStream = new FileStream(pe, FileMode.CreateNew))
        using (var pdbStream = new FileStream(pdb, FileMode.CreateNew))
            Assert.True(output.Emit(peStream, pdbStream, options: new EmitOptions(debugInformationFormat: DebugInformationFormat.PortablePdb)).Success);

        var load = new AssemblyLoadContext("ident-bag", true);
        try
        {
            using var peRead = File.OpenRead(pe);
            using var pdbRead = File.OpenRead(pdb);
            var assembly = load.LoadFromStream(peRead, pdbRead);
            var context = (XmlSerializerContext)Activator.CreateInstance(assembly.GetType("CollideContext", true)!, [])!;
            var bagType = assembly.GetType("Bag", true)!;
            const string doc = "<Bag><Child><V>5</V></Child><Items><Item><V>7</V></Item></Items></Bag>";

            Assert.True(context.TryDeserialize(bagType, Encoding.UTF8.GetBytes(doc), out var v));
            var child = v!.GetType().GetProperty("Child")!.GetValue(v)!;
            Assert.Equal(5, child.GetType().GetProperty("V")!.GetValue(child));
            var items = (System.Collections.IEnumerable)v!.GetType().GetProperty("Items")!.GetValue(v)!;
            var only = Assert.Single(items)!;
            Assert.Equal(7, only!.GetType().GetProperty("V")!.GetValue(only));

            Assert.True(context.TrySerialize(bagType, v, out var bytes));
            var written = Encoding.UTF8.GetString(bytes!);
            Assert.Contains("<V>5</V>", written);
            Assert.Contains("<V>7</V>", written);
        }
        finally { load.Unload(); }
    }
}