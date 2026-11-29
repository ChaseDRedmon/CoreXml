using System.Text;
using System.Text.Xml;
using System.Xml.Linq;

namespace PreviewConsumers;

public static class WireChecks
{
    public const string Literal = """
        <p:parcel xmlns:p="urn:preview" xmlns:l="urn:labels" l:code="A&amp;&lt;&quot;雪">
          <p:title>Tea &amp; &lt; "雪"</p:title><p:detail><p:value>17</p:value></p:detail>
          <p:numbers><Item>3</Item><Item>1</Item><Item>3</Item></p:numbers>
          <p:words><Item>α</Item><Item>&amp;&lt;"</Item></p:words>
          <p:map><Entry key="k&amp;&lt;&quot;雪"><Value>v&amp;&lt;"雪</Value></Entry></p:map>
        </p:parcel>
        """;

    public static void Require(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException(label);
    }

    static void Values(Parcel? p, string? optional = "seed")
    {
        Require(p is not null, "nonnull root");
        Require(p!.Code == "A&<\"雪" && p.Title == "Tea & < \"雪\"" && p.Detail.Value == 17, "object values");
        Require(p.Numbers.SequenceEqual(new[] { 3, 1, 3 }) && p.Words.SequenceEqual(new[] { "α", "&<\"" }), "sequence order");
        Require(p.Map.Count == 1 && p.Map["k&<\"雪"] == "v&<\"雪" && p.Optional == optional, "map/optional");
    }

    static void Wire(string xml)
    {
        var r = XDocument.Parse(xml).Root!;
        XNamespace n = "urn:preview";
        Require(r.Name == n + "parcel" && (string?)r.Attribute(XName.Get("code", "urn:labels")) == "A&<\"雪", "root/qualified attribute");
        Require(r.Elements().Select(e => e.Name).SequenceEqual(new[] { "title", "detail", "numbers", "words", "map", "optional" }.Select(s => n + s)), "member names/order");
        Require(r.Element(n + "title")!.Value == "Tea & < \"雪\"" && r.Element(n + "detail")!.Element(n + "value")!.Value == "17", "member text");
        Require(r.Element(n + "numbers")!.Elements().All(e => e.Name == XName.Get("Item")), "array names");
        Require(r.Element(n + "numbers")!.Elements().Select(e => e.Value).SequenceEqual(new[] { "3", "1", "3" }), "array wire order");
        Require(r.Element(n + "words")!.Elements().All(e => e.Name == XName.Get("Item")) &&
            r.Element(n + "words")!.Elements().Select(e => e.Value).SequenceEqual(new[] { "α", "&<\"" }), "list wire");
        var entry = r.Element(n + "map")!.Elements().Single();
        Require(entry.Name == XName.Get("Entry") && (string?)entry.Attribute("key") == "k&<\"雪" &&
            entry.Elements().Single().Name == XName.Get("Value") && entry.Elements().Single().Value == "v&<\"雪", "dictionary wire");
        Require(r.Element(n + "optional")!.Value == "seed", "seed output");
    }

    static void Reject(Action action)
    {
        try { action(); }
        catch (XmlProcessingException error) when (error.GetType() == typeof(XmlProcessingException)) { return; }
        throw new InvalidOperationException("expected XmlProcessingException");
    }

    public static void Run(string profile, Func<string, Parcel?> read, Func<byte[], Parcel?> readBytes,
        Func<Stream, Parcel?> readStream, Func<Parcel, string> write, Func<Parcel, byte[]> writeBytes,
        Action<Stream, Parcel> writeStream, Func<string, Parcel?> readDepth)
    {
        void Case(string name, Action check)
        {
            check();
            Console.WriteLine($"PREVIEW113:{profile}:{name}:PASS");
        }
        var value = new Parcel {
            Code = "A&<\"雪", Title = "Tea & < \"雪\"", Detail = new() { Value = 17 },
            Numbers = [3, 1, 3], Words = ["α", "&<\""], Map = new() { ["k&<\"雪"] = "v&<\"雪" }
        };
        Case("string", () => { Values(read(Literal)); Wire(write(value)); });
        Case("utf8", () => {
            Values(readBytes(Encoding.UTF8.GetBytes(Literal)));
            var bytes = writeBytes(value);
            Require(!bytes.AsSpan().StartsWith(new byte[] { 239, 187, 191 }), "no BOM");
            Wire(Encoding.UTF8.GetString(bytes));
        });
        Case("borrowed-success", () => {
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(Literal));
            Values(readStream(input)); Require(input.CanRead, "input open");
            using var output = new MemoryStream();
            writeStream(output, value); Require(output.CanWrite, "output open");
            Wire(Encoding.UTF8.GetString(output.ToArray()));
        });
        Case("optional-empty", () => Values(read(Literal.Replace("</p:parcel>", "<p:optional /></p:parcel>")), ""));
        Case("optional-nil", () => Values(read(Literal.Replace("</p:parcel>", "<p:optional xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xsi:nil=\"true\" /></p:parcel>")), null));
        Case("borrowed-read-failure", () => {
            using var input = new MemoryStream(Encoding.UTF8.GetBytes("<p:parcel xmlns:p=\"urn:preview\"><"));
            Reject(() => readStream(input)); Require(input.CanRead, "failed input open");
        });
        Case("borrowed-write-failure", () => {
            using var output = new FaultStream();
            try { writeStream(output, value); throw new InvalidOperationException("expected IOException"); }
            catch (IOException) { }
            Require(output.CanWrite, "failed output open");
        });
        Case("dtd-default", () => Reject(() => read("<!DOCTYPE parcel [<!ENTITY x 'blocked'>]>" + Literal)));
        Case("depth", () => Reject(() => readDepth(Literal)));
    }

    sealed class FaultStream : MemoryStream
    {
        public override void Write(byte[] buffer, int offset, int count) => throw new IOException("authored write fault");
        public override void Write(ReadOnlySpan<byte> buffer) => throw new IOException("authored write fault");
        public override void Flush() => throw new IOException("authored flush fault");
    }
}
