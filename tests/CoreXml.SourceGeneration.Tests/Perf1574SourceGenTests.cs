using System.Globalization;
using System.Runtime.Serialization;
using System.Text;
using CoreXml;
using CoreXml.Internal;
using CoreXml.Serialization;
using CoreXml.SourceGeneration;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

[XmlInclude(typeof(Perf1574Dog))]
[XmlRoot("Pet", Namespace = "urn:pet1574")]
public abstract class Perf1574Pet
{
    [XmlElement("Name", Namespace = "urn:pet1574")]
    public string? Name { get; set; }
}

[XmlRoot("Dog", Namespace = "urn:pet1574")]
public sealed class Perf1574Dog : Perf1574Pet
{
    [XmlElement("Age", Namespace = "urn:pet1574")]
    public int Age { get; set; }
}

[XmlSerializable(typeof(Perf1574Pet))]
public sealed partial class Perf1574PolyContext : XmlSerializerContext;

[DataContract(Namespace = "urn:dc1574")]
public sealed class Perf1574DcSimple
{
    [DataMember]
    public string? Name { get; set; }

    [DataMember]
    public int Count { get; set; }
}

[XmlSourceGenerationOptions(UseDataContractAttributes = true)]
[XmlSerializable(typeof(Perf1574DcSimple))]
public sealed partial class Perf1574DcSimpleContext : XmlSerializerContext;

[DataContract(Namespace = "urn:dc1574")]
public enum Perf1574DcColor
{
    [EnumMember]
    Red = 0,

    [EnumMember]
    Blue = 1,
}

[DataContract(Namespace = "urn:dc1574")]
public sealed class Perf1574DcWithEnum
{
    [DataMember]
    public Perf1574DcColor Color { get; set; }
}

[XmlSourceGenerationOptions(UseDataContractAttributes = true)]
[XmlSerializable(typeof(Perf1574DcWithEnum))]
public sealed partial class Perf1574DcEnumContext : XmlSerializerContext;

[XmlRoot("Wide8")]
public sealed class Perf1574Wide8
{
    public string? K { get; set; }
    [XmlElement("\u2c62")]
    public string? Folded { get; set; }
    public string? Cat { get; set; }
    public string? Car { get; set; }
    public string? Dog { get; set; }
    public string? City { get; set; }
    public string? Name { get; set; }
    public int Count { get; set; }
    public string? Description { get; set; }
}

[XmlSerializable(typeof(Perf1574Wide8))]
public sealed partial class Perf1574Wide8Context : XmlSerializerContext;

[XmlRoot("Wide20")]
public sealed class Perf1574Wide20
{
    public int A { get; set; }
    public int B { get; set; }
    public int Id { get; set; }
    public int No { get; set; }
    public string? Cat { get; set; }
    public string? Car { get; set; }
    public string? Bar { get; set; }
    public string? City { get; set; }
    public string? Name { get; set; }
    public string? Code { get; set; }
    public string? Alpha { get; set; }
    public string? Bravo { get; set; }
    public string? Delta { get; set; }
    public string? Status { get; set; }
    public string? Region { get; set; }
    public long Amount { get; set; }
    public bool Active { get; set; }
    public string? Country { get; set; }
    public string? Address { get; set; }
    public string? Description { get; set; }
}

[XmlSerializable(typeof(Perf1574Wide20))]
public sealed partial class Perf1574Wide20Context : XmlSerializerContext;

[TestFixture]
public sealed class Perf1574SourceGenTests
{
    private sealed class CountingDcSimpleConverter : XmlConverter<Perf1574DcSimple>
    {
        public int ReadCalls { get; private set; }
        public int WriteCalls { get; private set; }

        public override Perf1574DcSimple? Read(CoreXmlReader reader, XmlSerializerOptions options)
        {
            ReadCalls++;
            reader.ReadStartElement();
            reader.ReadEndElement();
            return new Perf1574DcSimple { Name = "custom", Count = 42 };
        }

        public override void Write(CoreXmlWriter writer, Perf1574DcSimple value, XmlSerializerOptions options)
        {
            WriteCalls++;
            writer.WriteStartElement("Perf1574DcSimple", "urn:dc1574");
            writer.WriteEndElement();
        }
    }

    [Test]
    public void CoreXmlFastHelper_LookupNamespace_resolves_declared_and_missing_prefixes()
    {
        byte[] xml = Encoding.UTF8.GetBytes("<p:Root xmlns:p=\"urn:test:ns\"/>");
        using CoreXmlReader reader = new XmlSerializerOptions().CreateReader(xml);
        reader.Read().ShouldBeTrue();
        reader.NodeType.ShouldBe(CoreXmlNodeType.Element);

        CoreXmlFastHelper.LookupNamespace(reader, "p".AsSpan()).ShouldBe("urn:test:ns");
        CoreXmlFastHelper.LookupNamespace(reader, "missing".AsSpan()).ShouldBeNull();
    }

    [Test]
    public void Polymorphic_prefixed_xsi_type_deserializes_via_CoreXmlReader_and_rejects_undeclared_prefix()
    {
        var options = new XmlSerializerOptions { UseXsiTypeDiscriminator = true };
        var ctx = new Perf1574PolyContext(options);

        byte[] validXml = Encoding.UTF8.GetBytes(
            "<Pet xmlns=\"urn:pet1574\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xmlns:p=\"urn:pet1574\" xsi:type=\"p:Dog\"><Name>Rex</Name><Age>5</Age></Pet>");
        using (CoreXmlReader reader = options.CreateReader(validXml))
        {
            reader.Read().ShouldBeTrue();
            ctx.TryDeserialize(typeof(Perf1574Pet), reader, out object? obj).ShouldBeTrue();
            var dog = obj.ShouldBeOfType<Perf1574Dog>();
            dog.Name.ShouldBe("Rex");
            dog.Age.ShouldBe(5);
        }

        byte[] badPrefixXml = Encoding.UTF8.GetBytes(
            "<Pet xmlns=\"urn:pet1574\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xsi:type=\"nope:Dog\"><Name>Rex</Name><Age>5</Age></Pet>");
        using (CoreXmlReader reader = options.CreateReader(badPrefixXml))
        {
            reader.Read().ShouldBeTrue();
            Should.Throw<XmlProcessingException>(() => ctx.TryDeserialize(typeof(Perf1574Pet), reader, out _));
        }
    }

    [Test]
    public void DataContract_converter_cache_handles_default_empty_and_custom_converters()
    {
        var sample = new Perf1574DcSimple { Name = "Widget", Count = 7 };

        // Default frozen context options: repeated calls succeed via cached state.
        Perf1574DcSimpleContext defaultCtx = Perf1574DcSimpleContext.Default;
        defaultCtx.TrySerialize(typeof(Perf1574DcSimple), sample, out byte[]? bytes1).ShouldBeTrue();
        defaultCtx.TrySerialize(typeof(Perf1574DcSimple), sample, out byte[]? bytes2).ShouldBeTrue();
        bytes1.ShouldNotBeNull();
        bytes2.ShouldBe(bytes1);
        defaultCtx.TryDeserialize(typeof(Perf1574DcSimple), bytes1, out object? obj1).ShouldBeTrue();
        defaultCtx.TryDeserialize(typeof(Perf1574DcSimple), bytes1, out object? obj2).ShouldBeTrue();
        obj1.ShouldBeOfType<Perf1574DcSimple>().Count.ShouldBe(7);
        obj2.ShouldBeOfType<Perf1574DcSimple>().Name.ShouldBe("Widget");

        // Empty Converters collection: model without enums/dicts remains fast-path eligible.
        var emptyOpts = new XmlSerializerOptions { UseXsiTypeDiscriminator = true };
        var emptySimpleCtx = new Perf1574DcSimpleContext(emptyOpts);
        emptyOpts.IsReadOnly.ShouldBeTrue();
        emptySimpleCtx.TrySerialize(typeof(Perf1574DcSimple), sample, out byte[]? emptyBytes).ShouldBeTrue();
        emptyBytes.ShouldNotBeNull();
        emptySimpleCtx.TryDeserialize(typeof(Perf1574DcSimple), emptyBytes, out object? emptyObj).ShouldBeTrue();
        emptyObj.ShouldBeOfType<Perf1574DcSimple>().Name.ShouldBe("Widget");

        // Empty Converters collection: model requiring enum converter declines fast path cleanly.
        var emptyEnumOpts = new XmlSerializerOptions { UseXsiTypeDiscriminator = true };
        var emptyEnumCtx = new Perf1574DcEnumContext(emptyEnumOpts);
        emptyEnumCtx.TrySerialize(typeof(Perf1574DcWithEnum), new Perf1574DcWithEnum { Color = Perf1574DcColor.Blue }, out _).ShouldBeFalse();

        // Custom incompatible converter: fast path declines cleanly.
        var customConv = new CountingDcSimpleConverter();
        var customOpts = new XmlSerializerOptions { UseXsiTypeDiscriminator = true };
        customOpts.Converters.Add(customConv);
        var customCtx = new Perf1574DcSimpleContext(customOpts);
        customCtx.TrySerialize(typeof(Perf1574DcSimple), sample, out _).ShouldBeFalse();
        customCtx.TryDeserialize(typeof(Perf1574DcSimple), bytes1, out _).ShouldBeFalse();
        XmlSerializer.Serialize(sample, customOpts, customCtx.Perf1574DcSimple);
        customConv.WriteCalls.ShouldBe(1);
    }

    [Test]
    public void Wide8_and_Wide20_dispatch_round_trip_in_both_orders_and_across_case_insensitivity()
    {
        byte[] wide8Xml = Encoding.UTF8.GetBytes(
            "<Wide8><Description>d</Description><Count>12</Count><Name>n</Name><City>c</City><Dog>g</Dog><Car>r</Car><Cat>t</Cat><K>k</K></Wide8>");

        Perf1574Wide8Context.Default.TryDeserialize(typeof(Perf1574Wide8), wide8Xml, out object? w8Fast).ShouldBeTrue();
        var r8 = w8Fast.ShouldBeOfType<Perf1574Wide8>();
        r8.K.ShouldBe("k");
        r8.Cat.ShouldBe("t");
        r8.Car.ShouldBe("r");
        r8.Dog.ShouldBe("g");
        r8.City.ShouldBe("c");
        r8.Name.ShouldBe("n");
        r8.Count.ShouldBe(12);
        r8.Description.ShouldBe("d");

        using (CoreXmlReader reader = new XmlSerializerOptions().CreateReader(wide8Xml))
        {
            reader.Read().ShouldBeTrue();
            Perf1574Wide8Context.Default.TryDeserialize(typeof(Perf1574Wide8), reader, out object? w8Core).ShouldBeTrue();
            w8Core.ShouldBeOfType<Perf1574Wide8>().Description.ShouldBe("d");
        }

        // Cross-UTF-8-length Unicode pair U+026B (2 bytes) matches U+2C62 (3 bytes) under OrdinalIgnoreCase.
        var ciOpts = new XmlSerializerOptions { PropertyNameCaseInsensitive = true };
        var ciCtx = new Perf1574Wide8Context(ciOpts);
        byte[] foldedXml = Encoding.UTF8.GetBytes("<Wide8><\u026b>folded</\u026b><k>lower</k><car>sedan</car></Wide8>");
        ciCtx.TryDeserialize(typeof(Perf1574Wide8), foldedXml, out object? ciObj).ShouldBeTrue();
        var ciModel = ciObj.ShouldBeOfType<Perf1574Wide8>();
        ciModel.Folded.ShouldBe("folded");
        ciModel.K.ShouldBe("lower");
        ciModel.Car.ShouldBe("sedan");

        // Unmapped element handling: Skip vs Disallow.
        byte[] extraXml = Encoding.UTF8.GetBytes("<Wide8><Unknown>x</Unknown><Count>3</Count></Wide8>");
        Perf1574Wide8Context.Default.TryDeserialize(typeof(Perf1574Wide8), extraXml, out object? skipped).ShouldBeTrue();
        skipped.ShouldBeOfType<Perf1574Wide8>().Count.ShouldBe(3);

        var disallowCtx = new Perf1574Wide8Context(new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow });
        disallowCtx.TryDeserialize(typeof(Perf1574Wide8), extraXml, out _).ShouldBeFalse();

        // Wide 20-property DTO round-trip.
        byte[] wide20Xml = Encoding.UTF8.GetBytes(
            "<Wide20><Description>desc</Description><Address>addr</Address><Country>US</Country><Active>true</Active>" +
            "<Amount>9876543210</Amount><Region>east</Region><Status>ok</Status><Delta>d</Delta><Bravo>b</Bravo><Alpha>a</Alpha>" +
            "<Code>cd</Code><Name>nm</Name><City>ct</City><Bar>br</Bar><Car>cr</Car><Cat>ca</Cat>" +
            "<No>4</No><Id>3</Id><B>2</B><A>1</A></Wide20>");

        Perf1574Wide20Context.Default.TryDeserialize(typeof(Perf1574Wide20), wide20Xml, out object? w20Fast).ShouldBeTrue();
        var r20 = w20Fast.ShouldBeOfType<Perf1574Wide20>();
        r20.A.ShouldBe(1);
        r20.B.ShouldBe(2);
        r20.Id.ShouldBe(3);
        r20.No.ShouldBe(4);
        r20.Amount.ShouldBe(9876543210L);
        r20.Active.ShouldBeTrue();
        r20.Country.ShouldBe("US");
        r20.Description.ShouldBe("desc");

        using (CoreXmlReader reader = new XmlSerializerOptions().CreateReader(wide20Xml))
        {
            reader.Read().ShouldBeTrue();
            Perf1574Wide20Context.Default.TryDeserialize(typeof(Perf1574Wide20), reader, out object? w20Core).ShouldBeTrue();
            w20Core.ShouldBeOfType<Perf1574Wide20>().Amount.ShouldBe(9876543210L);
        }
    }

    [Test]
    public void Reserved_DataContract_converter_cache_member_names_report_CXMLG003()
    {
        foreach (string reservedName in new[] { "__xmlDcConvCache", "__xmlDcResolveConvCache" })
        {
            string source = $$"""
                using System.Runtime.Serialization;
                using CoreXml.Serialization;

                [DataContract]
                public sealed class SampleModel
                {
                    [DataMember] public int Value { get; set; }
                }

                [XmlSourceGenerationOptions(UseDataContractAttributes = true)]
                [XmlSerializable(typeof(SampleModel))]
                public sealed partial class CollidingContext : XmlSerializerContext
                {
                    private int {{reservedName}};
                }
                """;

            SyntaxTree tree = CSharpSyntaxTree.ParseText(source);
            var compilation = CSharpCompilation.Create(
                "ReservedCollisionTest",
                [tree],
                CoreXml.TestSupport.RoslynTestReferences.Full,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

            GeneratorDriver driver = CSharpGeneratorDriver.Create(new XmlSerializerGenerator());
            driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out _, out var diagnostics);
            diagnostics.ShouldContain(d => string.Equals(d.Id, "CXMLG003", StringComparison.Ordinal) &&
                d.GetMessage(CultureInfo.InvariantCulture).Contains(reservedName, StringComparison.Ordinal));
        }
    }

    [Test]
    public void Generated_code_compiles_cleanly_under_CSharp10()
    {
        const string source = """
            using System.Runtime.Serialization;
            using CoreXml.Serialization;

            [XmlInclude(typeof(Dog))]
            [XmlRoot("Pet", Namespace = "urn:p")]
            public abstract class Pet { public string? Name { get; set; } }

            [XmlRoot("Dog", Namespace = "urn:p")]
            public sealed class Dog : Pet { public int Age { get; set; } }

            [XmlSerializable(typeof(Pet))]
            public sealed partial class PolyCtx : XmlSerializerContext { }

            [DataContract]
            public sealed class DcModel { [DataMember] public string? A { get; set; } [DataMember] public int B { get; set; } }

            [XmlSourceGenerationOptions(UseDataContractAttributes = true)]
            [XmlSerializable(typeof(DcModel))]
            public sealed partial class DcCtx : XmlSerializerContext { }

            public sealed class WideModel
            {
                public int A { get; set; }
                public int Id { get; set; }
                public string? Cat { get; set; }
                public string? Car { get; set; }
                public string? Name { get; set; }
                public string? City { get; set; }
                public string? Alpha { get; set; }
                public string? Description { get; set; }
            }

            [XmlSerializable(typeof(WideModel))]
            public sealed partial class WideCtx : XmlSerializerContext { }
            """;

        var parseOptions = new CSharpParseOptions(LanguageVersion.CSharp10);
        SyntaxTree tree = CSharpSyntaxTree.ParseText(source, parseOptions);
        var compilation = CSharpCompilation.Create(
            "Perf1574CSharp10Test",
            [tree],
            CoreXml.TestSupport.RoslynTestReferences.Full,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            generators: [new XmlSerializerGenerator().AsSourceGenerator()],
            parseOptions: parseOptions);
        driver.RunGeneratorsAndUpdateCompilation(compilation, out Compilation outputCompilation, out var genDiagnostics);

        genDiagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ShouldBeEmpty();
        outputCompilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ShouldBeEmpty();
    }
}
