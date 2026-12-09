using System.Reflection;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using System.Text.Xml.SourceGeneration;
using System.Xml;
using Xunit;
using Serializer = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class IndependentNameGrammarTests
{
    // Bind the shipping Core implementation, not the separately compiled experimental copy.
    private static readonly Type Names = typeof(Serializer).Assembly.GetType("System.Text.Xml.Internal.XmlNameCharacters", throwOnError: true)!;
    private static T Bind<T>(string name) where T : Delegate =>
        Names.GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic, null,
            [typeof(T).GetMethod("Invoke")!.GetParameters()[0].ParameterType], null)!.CreateDelegate<T>();

    private static readonly Func<int, bool> FourthStart = Bind<Func<int, bool>>("IsFourthEditionStart");
    private static readonly Func<int, bool> FourthCharacter = Bind<Func<int, bool>>("IsFourthEditionCharacter");
    private static readonly Func<string, bool> FourthNCName = Bind<Func<string, bool>>("IsFourthEditionNCName");
    private static readonly Func<int, bool> FifthStart = Bind<Func<int, bool>>("IsStart");
    private static readonly Func<int, bool> FifthCharacter = Bind<Func<int, bool>>("IsCharacter");
    private static readonly Func<string, bool> FifthNCName = Bind<Func<string, bool>>("IsNCName");
    private static readonly Func<string, string> Encode = Bind<Func<string, string>>("EncodeLocalName");

    // Fourth REC [4], [5], [84]-[89], pinned xml-fourth.html SHA-256
    // a520bc8c34a6ae9a6b9f80440f0edc5d017c8562f6ec259d3888f2a2a3520021.
    // Fifth REC [4]/[4a]. These literal examples are not inferred from native XML behavior.
    [Theory]
    [InlineData(0x0041, true, true, true, true)]
    [InlineData(0x005F, true, true, true, true)]
    [InlineData(0x003A, true, true, true, true)]
    [InlineData(0x0030, false, true, false, true)]
    [InlineData(0x002D, false, true, false, true)]
    [InlineData(0x002E, false, true, false, true)]
    [InlineData(0x00B7, false, true, false, true)]
    [InlineData(0x0300, false, true, false, true)]
    [InlineData(0x0131, true, true, true, true)]
    [InlineData(0x0132, false, false, true, true)]
    [InlineData(0x0134, true, true, true, true)]
    [InlineData(0x0387, false, true, true, true)]
    [InlineData(0x10000, false, false, true, true)]
    public void Normative_start_and_continuation_examples(int scalar, bool fourthStart, bool fourthCharacter,
        bool fifthStart, bool fifthCharacter)
    {
        Assert.Equal(fourthStart, FourthStart(scalar));
        Assert.Equal(fourthCharacter, FourthCharacter(scalar));
        Assert.Equal(fifthStart, FifthStart(scalar));
        Assert.Equal(fifthCharacter, FifthCharacter(scalar));
    }

    [Theory]
    [InlineData("A_0.-", true, true)]
    [InlineData("\u0131", true, true)]
    [InlineData("\u0132", false, true)]
    [InlineData("A\u0132", false, true)]
    [InlineData("\u0387", false, true)]
    [InlineData("A\u0387", true, true)]
    [InlineData("\U00010000", false, true)]
    [InlineData("A\U00010000", false, true)]
    [InlineData("A\u0300", true, true)]
    [InlineData("0A", false, false)]
    [InlineData(":", false, false)]
    [InlineData("A:B", false, false)]
    [InlineData("", false, false)]
    public void Normative_NCNames_exclude_colon_in_both_editions(string name, bool fourth, bool fifth)
    {
        Assert.Equal(fourth, FourthNCName(name));
        Assert.Equal(fifth, FifthNCName(name));
    }

    [Fact]
    public void Actual_Fourth_BMP_predicates_have_normative_counts_and_are_a_Fifth_subset()
    {
        int starts = 0, characters = 0, ncStarts = 0, ncCharacters = 0;
        for (int scalar = 0; scalar <= 0xFFFF; scalar++)
        {
            bool start = FourthStart(scalar), character = FourthCharacter(scalar);
            if (start) { starts++; Assert.True(character); Assert.True(FifthStart(scalar)); }
            if (character) { characters++; Assert.True(FifthCharacter(scalar)); }
            string single = ((char)scalar).ToString();
            bool ncStart = start && scalar != ':';
            bool ncCharacter = character && scalar != ':';
            Assert.Equal(ncStart, FourthNCName(single));
            Assert.Equal(ncCharacter, FourthNCName("A" + single));
            if (ncStart) ncStarts++;
            if (ncCharacter) ncCharacters++;
        }
        Assert.Equal(34516, starts);
        Assert.Equal(35122, characters);
        Assert.Equal(34515, ncStarts);
        Assert.Equal(35121, ncCharacters);
    }

    // Literal wire spellings are the oracle; native EncodeLocalName is only a second comparison.
    [Theory]
    [InlineData("Customer", "Customer")]
    [InlineData("Order_2", "Order_2")]
    [InlineData("\u00C9l\u00E8ve", "\u00C9l\u00E8ve")]
    [InlineData("1Order", "_x0031_Order")]
    [InlineData("Order:Line", "Order_x003A_Line")]
    [InlineData("List`1", "List_x0060_1")]
    [InlineData("_x0041_", "_x005F_x0041_")]
    [InlineData("_X00010000_", "_x005F_X00010000_")]
    [InlineData("_x0041__x0042_", "_x005F_x0041__x005F_x0042_")]
    [InlineData("_x0041_x0042_", "_x005F_x0041_x005F_x0042_")]
    [InlineData("\u0132Order", "_x0132_Order")]
    [InlineData("\u0387Order", "_x0387_Order")]
    [InlineData("A\u0387", "A\u0387")]
    [InlineData("\U00010000Order", "_x00010000_Order")]
    public void Default_local_name_encoding_matches_literal_forms(string name, string expected)
    {
        Assert.Equal(expected, Encode(name));
        Assert.Equal(expected, XmlConvert.EncodeLocalName(name));
    }

    [Fact]
    public void Unchanged_encoding_retains_the_input_reference()
    {
        string ordinary = new string("Order_2".ToCharArray());
        Assert.Same(ordinary, Encode(ordinary));
        Assert.Same(string.Empty, Encode(string.Empty));
        Assert.Null(Encode(null!));
    }

    [Theory]
    [InlineData(typeof(ĲIndependentRoot), "_x0132_IndependentRoot")]
    [InlineData(typeof(IndependentNameBox<int>), "IndependentNameBox_x0060_1")]
    [InlineData(typeof(_x0041_), "_x005F_x0041_")]
    public void Reflection_automatic_roots_use_encoded_CLR_names(Type type, string expected)
    {
        var resolver = ReflectionXmlTypeInfoResolver.Instance;
        Assert.Equal(expected, resolver.GetTypeInfo(type)!.RootName.Name);
        var options = new XmlSerializerOptions { TypeInfoResolver = resolver };
        AssertRoot(Serializer.Serialize(Activator.CreateInstance(type), type, options), expected);
    }

    [Fact]
    public void Default_converter_and_collection_roots_use_literal_local_names()
    {
        var options = new XmlSerializerOptions();
        options.Converters.Add(new IndependentNameConverter());
        string converted = Serializer.Serialize(new ĲIndependentValue(), options);
        using (var reader = XmlReader.Create(new StringReader(converted)))
        {
            reader.MoveToContent();
            Assert.Equal("_x0132_IndependentValue", reader.LocalName);
            Assert.Equal("", reader.NamespaceURI);
            Assert.Equal("value", reader.ReadElementContentAsString());
        }
        AssertRoot(Serializer.Serialize(new List<int> { 1 }), "List");
        AssertRoot(Serializer.Serialize(new[] { 1 }), "Array");
    }

    [Fact]
    public void Actual_loaded_generator_assembly_has_no_System_Xml_assembly_references()
    {
        var assembly = typeof(XmlSerializerGenerator).Assembly;
        Assert.Equal("System.Text.Xml.SourceGeneration", assembly.GetName().Name);
        Assert.DoesNotContain(assembly.GetReferencedAssemblies(), reference => string.Equals(reference.Name, "System.Xml", StringComparison.Ordinal) || reference.Name!.StartsWith("System.Xml.", StringComparison.Ordinal));
    }

    private static void AssertRoot(string xml, string expected)
    {
        using var reader = XmlReader.Create(new StringReader(xml));
        Assert.Equal(XmlNodeType.Element, reader.MoveToContent());
        Assert.Equal(expected, reader.LocalName);
        Assert.Equal("", reader.NamespaceURI);
    }

    private sealed class IndependentNameConverter : XmlConverter<ĲIndependentValue>
    {
        public override ĲIndependentValue Read(CoreXmlReader reader, XmlSerializerOptions options)
        {
            Assert.Equal("value", reader.ReadElementContentAsString());
            return new();
        }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, ĲIndependentValue value, XmlSerializerOptions options) => writer.WriteString("value");
    }
}

public sealed class ĲIndependentRoot { }
public sealed class IndependentNameBox<T> { }
public sealed class _x0041_ { }
public sealed class ĲIndependentValue { }
