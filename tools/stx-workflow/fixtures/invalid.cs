
using System.Text.Xml.Serialization;
public static class Program { public static void Main() { } }
public class Model { public int Value { get; set; } }
[XmlSourceGenerationOptions(MaxDepth = 0)]
[XmlSerializable(typeof(Model))]
public partial class BadContext : XmlSerializerContext;
