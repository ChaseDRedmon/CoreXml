using System.Runtime.CompilerServices;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using Serializer = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.PublishSmoke;

internal static class GetterOnly
{
    private static int Main(string[] args)
    {
        try
        {
            if (args.Length != 2 || args[0] is not ("jit" or "aot") || !string.Equals(args[1], "typed-getter", StringComparison.Ordinal))
                throw new ArgumentException("Expected: jit|aot typed-getter", nameof(args));
            if (!string.Equals(Environment.Version.ToString(), "10.0.16", StringComparison.Ordinal) ||
                RuntimeFeature.IsDynamicCodeSupported != string.Equals(args[0], "jit", StringComparison.Ordinal))
                throw new InvalidOperationException("Unexpected runtime/version mode");
            Console.WriteLine($"RUNTIME {Environment.Version} {args[0]}");
            var context = new NoLookup();
            var info = context.GetterEnvelope;
            var options = new XmlSerializerOptions { TypeInfoResolver = context };
            const string wire = "<getter><Numbers><Item>Seven</Item><Item>Eight</Item></Numbers><Map><Entry key=\"key\"><Value>Nine</Value></Entry></Map></getter>";
            // No fixture calls either concrete parameterless constructor; deserialize before writing.
            var copy = Serializer.Deserialize(wire, options, info);
            if (copy is null || !copy.Numbers.SequenceEqual(new[] { GetterNumber.Seven, GetterNumber.Eight }) || copy.Map.Count != 1 || copy.Map["key"] != GetterNumber.Nine ||
                copy.Numbers.GetType() != typeof(List<GetterNumber>) || copy.Map.GetType() != typeof(Dictionary<string, GetterNumber>) ||
                !string.Equals(Serializer.Serialize(copy, options, info), wire, StringComparison.Ordinal))
                throw new InvalidOperationException("Typed-getter collection roundtrip mismatch");
            Console.WriteLine("PASS typed-getter");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }

    private sealed class NoLookup : GetterContext
    {
        public override XmlTypeInfo? GetTypeInfo(Type type) => throw new InvalidOperationException("Unexpected generated resolver dispatch: " + type);
    }
}

[XmlRoot("getter")]
public sealed class GetterEnvelope
{
    public IList<GetterNumber> Numbers { get; set; } = null!;
    public IDictionary<string, GetterNumber> Map { get; set; } = null!;
}

// Consumer-owned scalar avoids accidentally reusing a framework-rooted List<int> constructor.
public enum GetterNumber { Seven = 7, Eight = 8, Nine = 9 }

[XmlSerializable(typeof(GetterEnvelope))]
public partial class GetterContext : XmlSerializerContext;
