using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using System.Xml;
using System.Xml.Linq;
using S = System.Text.Xml.XmlSerializer;

internal static class Program
{
    static int markers;
    static void Check(bool value) { if (!value) throw new Exception("Oracle failed before marker " + markers); }
    static void Mark(string name) { markers++; Console.WriteLine("PASS " + name); }
    static void Reject<T>(Action action) where T : Exception
    { try { action(); } catch (T e) when (typeof(T) != typeof(XmlProcessingException) || e.GetType() == typeof(XmlProcessingException)) { return; } throw new Exception("Expected " + typeof(T).Name); }
    public static int Main(string[] args)
    {
        if (Environment.Version.ToString() != "10.0.8") throw new Exception("Runtime must be 10.0.8");
        if (args.Length != 1 || args[0] is not ("jit" or "disabled" or "trim" or "aot" or "reflection"))
            throw new ArgumentException("Exactly one profile: jit|disabled|trim|aot|reflection");
#if WITNESS_REFLECTION
        if (args[0] != "reflection") throw new ArgumentException("Reflection build requires reflection profile");
        ReflectionChecks();
        Check(markers == 5);
#else
        if (args[0] == "reflection") throw new ArgumentException("Use separate WitnessReflection=true JIT build");
        if (args[0] == "aot" && System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported)
            throw new Exception("aot profile requires native execution");
        foreach (XmlSerializerContext context in new XmlSerializerContext[] { new DefaultContext(), new MetadataContext() })
        {
            // A boxed setter must mutate the very same box, not a copy or a fresh activation.
            var info = context.GetTypeInfo(typeof(Point))!;
            Check(info.Type == typeof(Point) && info.Properties.Count == 2);
            object box = info.CreateObject!();
            info.Properties.Single(p => p.Name == "X").Set!(box, 7);
            info.Properties.Single(p => p.Name == "Y").Set!(box, 9);
            Check(box is Point { X: 7, Y: 9 });
            Check(S.Deserialize<Point>("<Point><Y>9</Y><X>7</X></Point>", context) is { X: 7, Y: 9 });
            Check(S.Serialize(new Point { X = 7, Y = 9 }, context) == "<Point><X>7</X><Y>9</Y></Point>");
            Mark("struct-retained-box");

            var fields = S.Deserialize<Fields>("<Fields><n>12</n></Fields>", context)!;
            Check(fields.Number == 12 && fields.Unmapped == 55);
            Check(S.Serialize(fields, context) == "<Fields><n>12</n></Fields>");
            Mark("annotated-field");

            int created = Required.Created;
            Reject<XmlProcessingException>(() => S.Deserialize<Required>("<Required><Revision>9</Revision></Required>", context));
            Check(Required.Created == created); // Missing keyword-required SET fails before activation.
            var required = S.Deserialize<Required>("<Required><Name>A&amp;B</Name></Required>", context)!;
            Check(Required.Created == created + 1 && required.Name == "A&B" && required.Revision == 0);
            Check(required.Sets == 1 && required.Inits == 1 && required.ReadyBeforeCallback);
            Check(S.Serialize(required, context) == "<Required><Revision>0</Revision><Name>A&amp;B</Name></Required>");
            var revised = S.Deserialize<Required>("<Required><Name>x</Name><Revision>9</Revision></Required>", context)!;
            Check(Required.Created == created + 2 && revised.Name == "x" && revised.Revision == 9);
            Check(revised.Sets == 1 && revised.Inits == 1 && revised.ReadyBeforeCallback);
            Mark("required-zero-init-set");

            var populated = S.Deserialize<Populated>("<Populated><Values><Item>2</Item><Item>3</Item></Values></Populated>", context)!;
            Check(ReferenceEquals(populated.Initial, populated.Values) && populated.Values.SequenceEqual(new[] { 1, 2, 3 }));
            Check(S.Serialize(populated, context) == "<Populated><Values><Item>1</Item><Item>2</Item><Item>3</Item></Values></Populated>");
            Mark("populate-identity");

            var root = (XmlTypeInfo<Animal>)context.GetTypeInfo(typeof(Animal))!;
            var registered = root.WithDerivedTypes(new[] { new KeyValuePair<string, XmlTypeInfo>("dog", context.GetTypeInfo(typeof(Dog))!) });
            const string derivedWire = "<Animal xmlns:p='urn:system-text-xml:polymorphism:v1' p:type='dog'><Age>4</Age><Bark>8</Bark></Animal>";
            var animal = S.Deserialize(derivedWire, context.Options, registered);
            Check(animal is Dog { Age: 4, Bark: 8 });
            var output = XElement.Parse(S.Serialize<Animal>(new Dog { Age = 4, Bark = 8 }, context.Options, registered));
            Check(output.Name == "Animal" && (string?)output.Attribute(XName.Get("type", "urn:system-text-xml:polymorphism:v1")) == "dog");
            Check(output.Elements().Select(e => e.Name.LocalName).ToHashSet().SetEquals(new[] { "Age", "Bark" }) && output.Element("Age")!.Value == "4" && output.Element("Bark")!.Value == "8");
            Reject<XmlProcessingException>(() => S.Deserialize(derivedWire.Replace("dog", "cat", StringComparison.Ordinal), context.Options, registered));
            Mark("derived-registration");

            var factory = new IntegerFactory();
            var options = new XmlSerializerOptions { TypeInfoResolver = context, IgnoreReferenceCycles = true };
            options.Converters.Add(factory);
            var node = new Node { Number = 3 }; node.Next = node;
            var wire = XElement.Parse(S.Serialize(node, options));
            Check(wire.Element("Number")!.Value == "103" && (string?)wire.Element("Next")!.Attribute(XName.Get("nil", "http://www.w3.org/2001/XMLSchema-instance")) == "true");
            var read = S.Deserialize<Node>("<Node><Number>105</Number></Node>", options)!;
            Check(read.Number == 5 && read.Next is null && options.IsReadOnly && factory.Calls == 1);
            Reject<InvalidOperationException>(() => options.IgnoreReferenceCycles = false);
            Mark("cycle-factory-frozen");
            Check(context.GetTypeInfo(typeof(Unregistered)) is null);
            Reject<NotSupportedException>(() => S.Deserialize<Unregistered>("<Unregistered/>", context));
            Mark("no-fallback");
        }
        Check(markers == 14);
#endif
        Console.WriteLine("EVERYDAY PASS profile=" + args[0] + " markers=" + markers);
        return 0;
    }
#if WITNESS_REFLECTION
    [RequiresUnreferencedCode("Separate JIT-only reflection witness")]
    [RequiresDynamicCode("Separate JIT-only reflection witness")]
    static void ReflectionChecks()
    {
        var options = new XmlSerializerOptions { TypeInfoResolver = ReflectionXmlTypeInfoResolver.Instance };
        Check(S.Deserialize<Fields>("<Fields><n>12</n></Fields>", options)!.Number == 12);
        Check(S.Serialize(new Fields { Number = 12 }, options) == "<Fields><n>12</n></Fields>"); Mark("reflection-fields");
        var p = S.Deserialize<Populated>("<Populated><Values><Item>2</Item></Values></Populated>", options)!;
        Check(ReferenceEquals(p.Initial, p.Values) && p.Values.SequenceEqual(new[] { 1, 2 }));
        Check(S.Serialize(p, options) == "<Populated><Values><Item>1</Item><Item>2</Item></Values></Populated>"); Mark("reflection-populate");
        int created = Required.Created;
        Reject<NotSupportedException>(() => S.Deserialize<Required>("<Required><Name>x</Name></Required>", options));
        Check(Required.Created == created); Mark("reflection-required-zero-rejected");
        var root = ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(Animal))!;
        var registered = root.WithDerivedTypes(new[] { new KeyValuePair<string, XmlTypeInfo>("dog", ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(Dog))!) });
        Check(S.Deserialize("<Animal xmlns:p='urn:system-text-xml:polymorphism:v1' p:type='dog'><Age>4</Age><Bark>8</Bark></Animal>", options, registered) is Dog { Age: 4, Bark: 8 });
        var derived = XElement.Parse(S.Serialize(new Dog { Age = 4, Bark = 8 }, options, registered));
        Check((string?)derived.Attribute(XName.Get("type", "urn:system-text-xml:polymorphism:v1")) == "dog" && derived.Element("Bark")!.Value == "8"); Mark("reflection-derived");
        var factory = new IntegerFactory();
        var cycles = new XmlSerializerOptions { TypeInfoResolver = ReflectionXmlTypeInfoResolver.Instance, IgnoreReferenceCycles = true };
        cycles.Converters.Add(factory);
        var node = new Node { Number = 3 }; node.Next = node;
        var wire = XElement.Parse(S.Serialize(node, cycles));
        Check(wire.Element("Number")!.Value == "103" && (string?)wire.Element("Next")!.Attribute(XName.Get("nil", "http://www.w3.org/2001/XMLSchema-instance")) == "true");
        Check(S.Deserialize<Node>("<Node><Number>105</Number></Node>", cycles)!.Number == 5 && factory.Calls == 1); Mark("reflection-cycle-factory");
    }
#endif
}
public struct Point { [XmlPropertyOrder(0)] public int X { get; set; } [XmlPropertyOrder(1)] public int Y { get; set; } }
public sealed class Fields { [XmlElement("n")] public int Number; public int Unmapped = 55; }
public sealed class Required : IXmlOnDeserializing
{
    string name = "seed";
    int revision = 17;
    public static int Created;
    public Required() { Created++; } // Actual unmarked public zero, deliberately NoSets.
    [XmlIgnore] public int Sets { get; private set; }
    [XmlIgnore] public int Inits { get; private set; }
    [XmlIgnore] public bool ReadyBeforeCallback { get; private set; }
    [XmlPropertyOrder(0)] public int Revision { get => revision; init { Inits++; revision = value; } }
    [XmlPropertyOrder(1)] public required string Name { get => name; set { Sets++; name = value; } }
    public void OnDeserializing() { ReadyBeforeCallback = Sets == 1 && Inits == 1 && name != "seed"; }
}
public sealed class Populated
{
    [XmlIgnore] public List<int> Initial { get; }
    public Populated() { Values = [1]; Initial = Values; }
    [XmlObjectCreationHandling(XmlObjectCreationHandling.Populate)] public List<int> Values { get; }
}
public class Animal { public int Age { get; set; } }
public sealed class Dog : Animal { public int Bark { get; set; } }
public sealed class Node { public int Number { get; set; } public Node? Next { get; set; } }
public sealed class Unregistered;
public sealed class IntegerFactory : XmlConverterFactory
{
    public int Calls;
    public override bool CanConvert(Type typeToConvert) => typeToConvert == typeof(int);
    public override XmlConverter CreateConverter(Type typeToConvert, XmlSerializerOptions options)
    { CheckFrozen(options); Calls++; return new IntegerConverter(); }
    static void CheckFrozen(XmlSerializerOptions options) { if (!options.IsReadOnly) throw new Exception("Factory received mutable options"); }
}
public sealed class IntegerConverter : XmlConverter<int>
{
    public override int Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options) => reader.ReadElementContentAsInt() - 100;
    public override void Write(global::System.Text.Xml.CoreXmlWriter writer, int value, XmlSerializerOptions options) => writer.WriteString((value + 100).ToString(CultureInfo.InvariantCulture));
}
[XmlSerializable(typeof(Point), StructuralStruct = true)]
[XmlSerializable(typeof(Fields)), XmlSerializable(typeof(Required)), XmlSerializable(typeof(Populated))]
[XmlSerializable(typeof(Animal)), XmlSerializable(typeof(Dog)), XmlSerializable(typeof(Node))]
public partial class DefaultContext : XmlSerializerContext;
[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)]
[XmlSerializable(typeof(Point), StructuralStruct = true)]
[XmlSerializable(typeof(Fields)), XmlSerializable(typeof(Required)), XmlSerializable(typeof(Populated))]
[XmlSerializable(typeof(Animal)), XmlSerializable(typeof(Dog)), XmlSerializable(typeof(Node))]
public partial class MetadataContext : XmlSerializerContext;
