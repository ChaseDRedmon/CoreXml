using System.Reflection;
using CoreXml;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using CoreXml.SourceGeneration;
using System.Xml;
using Serializer = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

public sealed class IndependentNameGrammarTests
{
    // Bind the shipping Core implementation, not the separately compiled experimental copy.
    private static readonly Type Names = typeof(Serializer).Assembly.GetType("CoreXml.Internal.XmlNameCharacters", throwOnError: true)!;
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
    [TestCase(0x0041,true,true,true,true)]
    [TestCase(0x005F,true,true,true,true)]
    [TestCase(0x003A,true,true,true,true)]
    [TestCase(0x0030,false,true,false,true)]
    [TestCase(0x002D,false,true,false,true)]
    [TestCase(0x002E,false,true,false,true)]
    [TestCase(0x00B7,false,true,false,true)]
    [TestCase(0x0300,false,true,false,true)]
    [TestCase(0x0131,true,true,true,true)]
    [TestCase(0x0132,false,false,true,true)]
    [TestCase(0x0134,true,true,true,true)]
    [TestCase(0x0387,false,true,true,true)]
    [TestCase(0x10000,false,false,true,true)]
    public void Normative_start_and_continuation_examples(int scalar, bool fourthStart, bool fourthCharacter,
        bool fifthStart, bool fifthCharacter)
    {
        FourthStart(scalar).ShouldBe(fourthStart);
        FourthCharacter(scalar).ShouldBe(fourthCharacter);
        FifthStart(scalar).ShouldBe(fifthStart);
        FifthCharacter(scalar).ShouldBe(fifthCharacter);
    }
    [TestCase("A_0.-",true,true)]
    [TestCase("\u0131",true,true)]
    [TestCase("\u0132",false,true)]
    [TestCase("A\u0132",false,true)]
    [TestCase("\u0387",false,true)]
    [TestCase("A\u0387",true,true)]
    [TestCase("\U00010000",false,true)]
    [TestCase("A\U00010000",false,true)]
    [TestCase("A\u0300",true,true)]
    [TestCase("0A",false,false)]
    [TestCase(":",false,false)]
    [TestCase("A:B",false,false)]
    [TestCase("",false,false)]
    public void Normative_NCNames_exclude_colon_in_both_editions(string name, bool fourth, bool fifth)
    {
        FourthNCName(name).ShouldBe(fourth);
        FifthNCName(name).ShouldBe(fifth);
    }

    [Test]
    public void Actual_Fourth_BMP_predicates_have_normative_counts_and_are_a_Fifth_subset()
    {
        int starts = 0, characters = 0, ncStarts = 0, ncCharacters = 0;
        for (int scalar = 0; scalar <= 0xFFFF; scalar++)
        {
            bool start = FourthStart(scalar), character = FourthCharacter(scalar);
            if (start) { starts++; character.ShouldBeTrue(); FifthStart(scalar).ShouldBeTrue(); }
            if (character) { characters++; FifthCharacter(scalar).ShouldBeTrue(); }
            string single = ((char)scalar).ToString();
            bool ncStart = start && scalar != ':';
            bool ncCharacter = character && scalar != ':';
            FourthNCName(single).ShouldBe(ncStart);
            FourthNCName("A" + single).ShouldBe(ncCharacter);
            if (ncStart) ncStarts++;
            if (ncCharacter) ncCharacters++;
        }
        starts.ShouldBe(34516);
        characters.ShouldBe(35122);
        ncStarts.ShouldBe(34515);
        ncCharacters.ShouldBe(35121);
    }
    [TestCase("Customer","Customer")]
    [TestCase("Order_2","Order_2")]
    [TestCase("\u00C9l\u00E8ve","\u00C9l\u00E8ve")]
    [TestCase("1Order","_x0031_Order")]
    [TestCase("Order:Line","Order_x003A_Line")]
    [TestCase("List`1","List_x0060_1")]
    [TestCase("_x0041_","_x005F_x0041_")]
    [TestCase("_X00010000_","_x005F_X00010000_")]
    [TestCase("_x0041__x0042_","_x005F_x0041__x005F_x0042_")]
    [TestCase("_x0041_x0042_","_x005F_x0041_x005F_x0042_")]
    [TestCase("\u0132Order","_x0132_Order")]
    [TestCase("\u0387Order","_x0387_Order")]
    [TestCase("A\u0387","A\u0387")]
    [TestCase("\U00010000Order","_x00010000_Order")]
    public void Default_local_name_encoding_matches_literal_forms(string name, string expected)
    {
        Encode(name).ShouldBe(expected);
        XmlConvert.EncodeLocalName(name).ShouldBe(expected);
    }

    [Test]
    public void Unchanged_encoding_retains_the_input_reference()
    {
        string ordinary = new string("Order_2".ToCharArray());
        Encode(ordinary).ShouldBeSameAs(ordinary);
        Encode(string.Empty).ShouldBeSameAs(string.Empty);
        Encode(null!).ShouldBeNull();
    }
    [TestCase(typeof(ĲIndependentRoot),"_x0132_IndependentRoot")]
    [TestCase(typeof(IndependentNameBox<int>),"IndependentNameBox_x0060_1")]
    [TestCase(typeof(_x0041_),"_x005F_x0041_")]
    public void Reflection_automatic_roots_use_encoded_CLR_names(Type type, string expected)
    {
        var resolver = ReflectionXmlTypeInfoResolver.Instance;
        resolver.GetTypeInfo(type)!.RootName.Name.ShouldBe(expected);
        var options = new XmlSerializerOptions { TypeInfoResolver = resolver };
        AssertRoot(Serializer.Serialize(Activator.CreateInstance(type), type, options), expected);
    }

    [Test]
    public void Default_converter_and_collection_roots_use_literal_local_names()
    {
        var options = new XmlSerializerOptions();
        options.Converters.Add(new IndependentNameConverter());
        string converted = Serializer.Serialize(new ĲIndependentValue(), options);
        using (var reader = XmlReader.Create(new StringReader(converted)))
        {
            reader.MoveToContent();
            reader.LocalName.ShouldBe("_x0132_IndependentValue");
            reader.NamespaceURI.ShouldBe("");
            reader.ReadElementContentAsString().ShouldBe("value");
        }
        AssertRoot(Serializer.Serialize(new List<int> { 1 }), "List");
        AssertRoot(Serializer.Serialize(new[] { 1 }), "Array");
    }

    [Test]
    public void Actual_loaded_generator_assembly_has_no_System_Xml_assembly_references()
    {
        var assembly = typeof(XmlSerializerGenerator).Assembly;
        assembly.GetName().Name.ShouldBe("CoreXml.SourceGeneration");
        assembly.GetReferencedAssemblies().Any(reference => string.Equals(reference.Name, "System.Xml", StringComparison.Ordinal) || reference.Name!.StartsWith("System.Xml.", StringComparison.Ordinal)).ShouldBeFalse();
    }

    private static void AssertRoot(string xml, string expected)
    {
        using var reader = XmlReader.Create(new StringReader(xml));
        reader.MoveToContent().ShouldBe(XmlNodeType.Element);
        reader.LocalName.ShouldBe(expected);
        reader.NamespaceURI.ShouldBe("");
    }

    private sealed class IndependentNameConverter : XmlConverter<ĲIndependentValue>
    {
        public override ĲIndependentValue Read(CoreXmlReader reader, XmlSerializerOptions options)
        {
            reader.ReadElementContentAsString().ShouldBe("value");
            return new();
        }
        public override void Write(global::CoreXml.CoreXmlWriter writer, ĲIndependentValue value, XmlSerializerOptions options) => writer.WriteString("value");
    }
}

public sealed class ĲIndependentRoot { }
public sealed class IndependentNameBox<T> { }
public sealed class _x0041_ { }
public sealed class ĲIndependentValue { }
