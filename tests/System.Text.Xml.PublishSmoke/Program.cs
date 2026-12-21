using System.ComponentModel;
using System.IO.Pipelines;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Dom;
using System.Text.Xml.Mtom;
using System.Text.Xml.Nodes;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using System.Xml;
using System.Xml.Schema;
using Serializer = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.PublishSmoke;

internal static class Program
{
    private static int Main(string[] args)
    {
        try
        {
            Require(args.Length == 2 && args[0] is "jit" or "aot", "Expected: jit|aot CASE");
            Require(string.Equals(Environment.Version.ToString(), "10.0.16", StringComparison.Ordinal), "Expected runtime 10.0.16");
            Require(RuntimeFeature.IsDynamicCodeSupported == string.Equals(args[0], "jit", StringComparison.Ordinal), "Unexpected dynamic-code runtime mode");
            Console.WriteLine($"RUNTIME {Environment.Version} {args[0]}");
            switch (args[1])
            {
                case "generated":
                    RoundTrip(new SmokeContext(), null, null);
                    break;
                case "manual":
                    RoundTrip(new ManualContext(), ManualRoot(), null);
                    break;
                case "converter":
                    RoundTrip(new SmokeContext(), null, new OffsetIntConverter());
                    break;
                case "generated-interfaces":
                    InterfaceCollections();
                    break;
                case "generated-namespaces":
                    GeneratedNamespacesAndQName();
                    break;
                case "generated-p18-2":
                    GeneratedEnumDefaultArray();
                    break;
                case "generated-p18-3":
                    GeneratedChoice();
                    break;
                case "generated-p18-4":
                    GeneratedReferencePreserve();
                    break;
                case "generated-p18-5":
                    GeneratedAsyncSequenceRead().GetAwaiter().GetResult();
                    break;
                case "generated-p18-6":
                    GeneratedMixedAndXmlSerializable();
                    break;
                case "generated-p19-5":
                    GeneratedXmlLinqErgonomics();
                    break;
                case "generated-p20-1":
                    GeneratedDataContract();
                    break;
                case "generated-p20-2":
                    GeneratedMtomXop().GetAwaiter().GetResult();
                    break;
                case "missing-contract":
                    MissingContract();
                    break;
                case "reflection-new":
                case "reflection-instance":
                case "reflection-interface-new":
                case "reflection-interface-instance":
                case "reflection-composed-new":
                case "reflection-composed-instance":
                    Reflection(args[1]);
                    break;
                default:
                    throw new ArgumentException("Unknown smoke case.", nameof(args));
            }
            Console.WriteLine($"PASS {args[1]}");
            return 0;
        }
        catch (Exception error)
        {
            // A failure stays nonzero, including unsupported trimmed/AOT behavior.
            Console.Error.WriteLine(error);
            return 1;
        }
    }

    private static void Reflection(string mode)
    {
        var resolver = mode.EndsWith("-new", StringComparison.Ordinal)
            ? new ReflectionXmlTypeInfoResolver() : ReflectionXmlTypeInfoResolver.Instance;
        IXmlTypeInfoResolver dispatch = resolver;
        if (mode.Contains("-composed-", StringComparison.Ordinal))
            dispatch = XmlTypeInfoResolver.Combine(resolver).WithAddedModifier(static info => info);
        var info = mode is "reflection-new" or "reflection-instance"
            ? resolver.GetTypeInfo(typeof(SmokeEnvelope)) // Direct concrete dispatch.
            : dispatch.GetTypeInfo(typeof(SmokeEnvelope));
        Require(info is not null && info.Type == typeof(SmokeEnvelope) && string.Equals(info.RootName.Name, "wire", StringComparison.Ordinal), "Reflection root metadata mismatch");
        var actual = info!.Properties.Select(p => p.Name).ToArray();
        Require(actual.SequenceEqual(new[] { "Items", "Map", "Array", "Value" }, StringComparer.Ordinal),
            "Reflection property metadata mismatch; expected [Items, Map, Array, Value]; actual [" + string.Join(", ", actual) + "]");
        RoundTrip(dispatch, null, null);
    }

    private static void RoundTrip(IXmlTypeInfoResolver resolver, XmlTypeInfo<SmokeEnvelope>? root, OffsetIntConverter? converter)
    {
        var options = new XmlSerializerOptions { TypeInfoResolver = resolver };
        if (converter is not null) options.Converters.Add(converter);
        var value = new SmokeEnvelope
        {
            Items = [new() { Value = 11 }, new() { Value = 12 }],
            Map = new Dictionary<string, SmokeLeaf>(StringComparer.Ordinal) { ["key"] = new() { Value = 13 } },
            Array = [new() { Value = 14 }],
            Value = 15
        };
        string Write(SmokeEnvelope model) => root is null
            ? Serializer.Serialize(model, options)
            : Serializer.Serialize(model, options, root);
        int offset = converter is null ? 0 : 100;
        string name = root is null ? "wire" : "manual";
        string expected = $"<{name}><Items><Item><Value>{11 + offset}</Value></Item><Item><Value>{12 + offset}</Value></Item></Items>" +
            $"<Map><Entry key=\"key\"><Value><Value>{13 + offset}</Value></Value></Entry></Map>" +
            $"<Array><Item><Value>{14 + offset}</Value></Item></Array><Value>{15 + offset}</Value></{name}>";
        string wire = Write(value);
        Require(string.Equals(wire, expected, StringComparison.Ordinal), "Serialized wire mismatch: " + wire);
        var copy = root is null ? Serializer.Deserialize<SmokeEnvelope>(wire, options) : Serializer.Deserialize(wire, options, root);
        Require(copy is not null, "Null deserialized root");
        Require(copy!.Items.Count == 2 && copy.Items[0].Value == 11 && copy.Items[1].Value == 12, "List mismatch");
        Require(copy.Map.Count == 1 && copy.Map["key"].Value == 13, "Dictionary mismatch");
        Require(copy.Array.Length == 1 && copy.Array[0].Value == 14 && copy.Value == 15, "Array/scalar mismatch");
        Require(string.Equals(Write(copy), expected, StringComparison.Ordinal), "Rewritten wire mismatch");
        if (converter is not null) Require(converter.Reads == 5 && converter.Writes == 10, "Converter dispatch count mismatch");
    }

    private static void InterfaceCollections()
    {
        var options = new XmlSerializerOptions { TypeInfoResolver = new InterfaceContext() };
        const string wire = "<interfaces><Groups><Item><Item><Value>16</Value></Item></Item></Groups>" +
            "<Map><Entry key=\"key\"><Value><Item><Value>17</Value></Item></Value></Entry></Map></interfaces>";
        // Read first: the fixture never calls these concrete parameterless constructors.
        var copy = Serializer.Deserialize<InterfaceEnvelope>(wire, options);
        Require(copy is not null && copy.Groups.Count == 1 && copy.Groups[0].Count == 1 &&
            copy.Groups[0][0].Value == 16 && copy.Map.Count == 1 && copy.Map["key"].Single().Value == 17, "Interface collection values mismatch");
        Require(copy!.Groups.GetType() == typeof(List<IList<SmokeLeaf>>) && copy.Groups[0].GetType() == typeof(List<SmokeLeaf>) &&
            copy.Map.GetType() == typeof(Dictionary<string, IReadOnlyCollection<SmokeLeaf>>) &&
            copy.Map["key"].GetType() == typeof(List<SmokeLeaf>), "Interface collection fallback mismatch");
        Require(string.Equals(Serializer.Serialize(copy, options), wire, StringComparison.Ordinal), "Interface collection rewrite mismatch");
    }

    private static void GeneratedNamespacesAndQName()
    {
        const string hl7 = "urn:hl7-org:v3";
        const string rim = "urn:oasis:names:tc:ebxml-regrep:xsd:rim:3.0";
        var ctx = new NamespaceSmokeContext();
        var doc = new NamespaceSmokeDocument
        {
            Namespaces = new XmlSerializerNamespaces { { "hl7", hl7 }, { "rim", rim } },
            TypeCode = new XmlQualifiedName("CD", hl7),
            Code = new XmlQualifiedName("RimCode", rim)
        };
        string xml = Serializer.Serialize(doc, ctx);
        Require(xml.StartsWith("<hl7:Doc ", StringComparison.Ordinal), "Expected hoisted hl7 root prefix: " + xml);
        Require(xml.Contains("typeCode=\"hl7:CD\"", StringComparison.Ordinal), "Expected hoisted QName attribute: " + xml);
        Require(xml.Contains("<rim:Code>rim:RimCode</rim:Code>", StringComparison.Ordinal), "Expected hoisted QName element: " + xml);
        var back = Serializer.Deserialize<NamespaceSmokeDocument>(xml, ctx);
        Require(back is not null && back.TypeCode == doc.TypeCode && back.Code == doc.Code, "QName round-trip mismatch");
        Require(back!.Namespaces is not null && back.Namespaces.TryGetNamespace("hl7", out string? u) && string.Equals(u, hl7, StringComparison.Ordinal), "NamespaceDeclarations round-trip mismatch");
    }

    private static void GeneratedEnumDefaultArray()
    {
        var ctx = new P18Part2SmokeContext();
        var model = new P18Part2SmokeDoc
        {
            Status = P18SmokeStatus.InProgress,
            Priority = 5, // matches [DefaultValue(5)] -> omitted
            Matrix = [[1, 2], [3]],
            Items = [new P18SmokeDerivedA { Label = "A" }]
        };
        string xml = Serializer.Serialize(model, ctx);
        Require(xml.Contains("<Status>in-progress</Status>", StringComparison.Ordinal), "XmlEnum wire mismatch: " + xml);
        Require(!xml.Contains("<Priority>", StringComparison.Ordinal), "DefaultValue omission mismatch: " + xml);
        Require(xml.Contains("<Row><Cell>1</Cell><Cell>2</Cell></Row>", StringComparison.Ordinal), "Jagged array mismatch: " + xml);
        Require(xml.Contains("<ItemA><Label>A</Label></ItemA>", StringComparison.Ordinal), "Typed array item mismatch: " + xml);
        var back = Serializer.Deserialize<P18Part2SmokeDoc>(xml, ctx);
        Require(back is not null && back.Status == P18SmokeStatus.InProgress && back.Priority == 5, "DefaultValue read hydration mismatch");
        Require(back!.Matrix is { Length: 2 } && back.Matrix[0][1] == 2 && back.Items is [P18SmokeDerivedA { Label: "A" }], "Array round-trip mismatch");
    }

    private static void GeneratedChoice()
    {
        var ctx = new P18Part3SmokeContext();
        var model = new P18Part3SmokeDoc
        {
            ScalarValue = new P18SmokeChoiceLeaf { Code = "Q1" },
            Heterogeneous = ["note", 42, new P18SmokeChoiceLeaf { Code = "Q2" }],
            Endpoint = "user@example.com",
            EndpointKind = P18SmokeEndpointKind.Email,
            Tags = ["first", "second"],
            TagKinds = [P18SmokeTagKind.Primary, P18SmokeTagKind.Secondary]
        };
        string xml = Serializer.Serialize(model, ctx);
        Require(xml.Contains("<valLeaf><Code>Q1</Code></valLeaf>", StringComparison.Ordinal), "Scalar choice mismatch: " + xml);
        Require(xml.Contains("<text>note</text><num>42</num><leaf><Code>Q2</Code></leaf>", StringComparison.Ordinal), "Heterogeneous choice mismatch: " + xml);
        Require(xml.Contains("<Email>user@example.com</Email>", StringComparison.Ordinal), "ChoiceIdentifier scalar mismatch: " + xml);
        Require(xml.Contains("<Primary>first</Primary><Secondary>second</Secondary>", StringComparison.Ordinal), "ChoiceIdentifier array mismatch: " + xml);
        var back = Serializer.Deserialize<P18Part3SmokeDoc>(xml, ctx);
        Require(back is not null && back.ScalarValue is P18SmokeChoiceLeaf { Code: "Q1" }, "Scalar choice round-trip mismatch");
        Require(back!.Heterogeneous is ["note", 42, P18SmokeChoiceLeaf { Code: "Q2" }], "Heterogeneous choice round-trip mismatch");
        Require(string.Equals(back.Endpoint, "user@example.com", StringComparison.Ordinal) && back.EndpointKind == P18SmokeEndpointKind.Email, "ChoiceIdentifier scalar round-trip mismatch");
        Require(back.Tags is ["first", "second"] && back.TagKinds is [P18SmokeTagKind.Primary, P18SmokeTagKind.Secondary], "ChoiceIdentifier array round-trip mismatch");
    }

    private static void GeneratedReferencePreserve()
    {
        var opts = new XmlSerializerOptions
        {
            ReferenceHandler = XmlReferenceHandler.Preserve,
            UseXsiTypeDiscriminator = true
        };
        var ctx = new P18Part4SmokeContext(opts);
        var shared = new P18SmokeRefCircle { Label = "C", Radius = 9 };
        var nodeA = new P18SmokeRefNode { Name = "A", Shape = shared };
        var nodeB = new P18SmokeRefNode { Name = "B", Shape = shared, Next = nodeA };
        nodeA.Next = nodeB;

        string xml = Serializer.Serialize(nodeA, ctx);
        Require(xml.Contains("z:id=\"1\"", StringComparison.Ordinal) && xml.Contains("z:ref=\"1\"", StringComparison.Ordinal), "Reference cycle wire mismatch: " + xml);
        var back = Serializer.Deserialize<P18SmokeRefNode>(xml, ctx);
        Require(back is not null && back.Next is not null && ReferenceEquals(back, back.Next.Next), "Cycle identity round-trip mismatch");
        Require(back!.Shape is P18SmokeRefCircle { Radius: 9 } && ReferenceEquals(back.Shape, back.Next!.Shape), "Polymorphic DAG identity mismatch");
    }

    private static void MissingContract()
    {
        var options = new XmlSerializerOptions { TypeInfoResolver = new SmokeContext() };
        Require(!options.TryGetTypeInfo(typeof(Unregistered), out var info) && info is null, "Unexpected implicit reflection fallback");
        try { _ = options.GetTypeInfo(typeof(Unregistered)); }
        catch (NotSupportedException error) when (string.Equals(error.Message, $"No XML contract was supplied for '{typeof(Unregistered)}'.", StringComparison.Ordinal)) { return; }
        throw new InvalidOperationException("Expected missing-contract rejection.");
    }

    private static XmlTypeInfo<SmokeEnvelope> ManualRoot() => new("manual", static () => new SmokeEnvelope(),
        [
            new("Items", typeof(List<SmokeLeaf>), static o => ((SmokeEnvelope)o).Items, static (o, v) => ((SmokeEnvelope)o).Items = (List<SmokeLeaf>)v!),
            new("Map", typeof(Dictionary<string, SmokeLeaf>), static o => ((SmokeEnvelope)o).Map, static (o, v) => ((SmokeEnvelope)o).Map = (Dictionary<string, SmokeLeaf>)v!),
            new("Array", typeof(SmokeLeaf[]), static o => ((SmokeEnvelope)o).Array, static (o, v) => ((SmokeEnvelope)o).Array = (SmokeLeaf[])v!),
            new("Value", typeof(int), static o => ((SmokeEnvelope)o).Value, static (o, v) => ((SmokeEnvelope)o).Value = (int)v!)
        ]);

    private static async Task GeneratedAsyncSequenceRead()
    {
        var context = P18Part5SmokeContext.Default;
        var items = new[]
        {
            new P18SmokeSeqRecord { Id = 1, Code = "alpha" },
            new P18SmokeSeqRecord { Id = 2, Code = "beta" }
        };

        // 1. WrappedDocument over Stream
        using (var ms = new MemoryStream())
        {
            await Serializer.SerializeAsyncEnumerable(ms, ToAsync(items), context, XmlAsyncSequenceMode.WrappedDocument);
            ms.Position = 0;
            var read = new List<P18SmokeSeqRecord>();
            await foreach (P18SmokeSeqRecord? rec in Serializer.DeserializeAsyncEnumerable<P18SmokeSeqRecord>(ms, context, XmlAsyncSequenceMode.WrappedDocument))
            {
                Require(rec is not null, "P18.5 AOT wrapped item null");
                read.Add(rec!);
            }
            Require(read.Count == 2 && read[0].Id == 1 && string.Equals(read[1].Code, "beta", StringComparison.Ordinal), "P18.5 AOT wrapped Stream mismatch");
        }

        // 2. FramedDocuments over PipeReader
        var pipe = new Pipe();
        await Serializer.SerializeAsyncEnumerable(pipe.Writer, ToAsync(items), context, XmlAsyncSequenceMode.FramedDocuments);
        await pipe.Writer.CompleteAsync();
        var framed = new List<P18SmokeSeqRecord>();
        await foreach (P18SmokeSeqRecord? rec in Serializer.DeserializeAsyncEnumerable<P18SmokeSeqRecord>(pipe.Reader, context, XmlAsyncSequenceMode.FramedDocuments))
        {
            Require(rec is not null, "P18.5 AOT framed item null");
            framed.Add(rec!);
        }
        await pipe.Reader.CompleteAsync();
        Require(framed.Count == 2 && string.Equals(framed[0].Code, "alpha", StringComparison.Ordinal) && framed[1].Id == 2, "P18.5 AOT framed PipeReader mismatch");

        // 3. Nested IAsyncEnumerable<T> pull read (reference + value-type items)
        const string nestedXml = "<P18SmokeSeqBatch><Title>batch-1</Title><Records><Rec id=\"10\"><Code>x</Code></Rec><Rec id=\"20\"><Code>y</Code></Rec></Records><Tag>a</Tag><Tag>b</Tag><Numbers><Item>7</Item><Item>9</Item></Numbers></P18SmokeSeqBatch>";
        using var nestedStream = new MemoryStream(Encoding.UTF8.GetBytes(nestedXml));
        P18SmokeSeqBatch? batch = await Serializer.DeserializeAsync<P18SmokeSeqBatch>(nestedStream, context);
        Require(batch is not null && string.Equals(batch.Title, "batch-1", StringComparison.Ordinal), "P18.5 AOT nested batch mismatch");
        var batchRecords = new List<P18SmokeSeqRecord>();
        await foreach (P18SmokeSeqRecord rec in batch!.Records!) batchRecords.Add(rec);
        var batchTags = new List<string>();
        await foreach (string tag in batch.Tags!) batchTags.Add(tag);
        var batchNums = new List<int>();
        await foreach (int n in batch.Numbers!) batchNums.Add(n);
        Require(batchRecords.Count == 2 && batchRecords[1].Id == 20 && batchTags.SequenceEqual(["a", "b"], StringComparer.Ordinal) && batchNums.SequenceEqual([7, 9]), "P18.5 AOT nested async properties mismatch");

        static async IAsyncEnumerable<T> ToAsync<T>(IEnumerable<T> source)
        {
            foreach (T item in source)
            {
                await Task.Yield();
                yield return item;
            }
        }
    }

    private static void GeneratedMixedAndXmlSerializable()
    {
        // 1. Ordered mixed-content TypedChoice + NodeList
        const string mixedXml = "<P18SmokeMixed xml:space=\"preserve\">  Hi <bold>AOT</bold>  </P18SmokeMixed>";
        P18SmokeMixedDoc? mixed = Serializer.Deserialize<P18SmokeMixedDoc>(mixedXml, P18Part6SmokeContext.Default);
        Require(mixed is not null && string.Equals(mixed.XmlSpace, "preserve", StringComparison.Ordinal) && mixed.Parts is { Count: 3 } &&
                Equals(mixed.Parts[0], "  Hi ") && mixed.Parts[1] is P18SmokeBold { Text: "AOT" } && Equals(mixed.Parts[2], "  "),
            "P18.6 AOT TypedChoice mixed content mismatch");
        string mixedOut = Serializer.Serialize(mixed!, P18Part6SmokeContext.Default);
        Require(string.Equals(mixedOut, mixedXml, StringComparison.Ordinal), "P18.6 AOT TypedChoice round-trip XML mismatch: " + mixedOut);

        const string nodeXml = "<P18SmokeNodes>a<!--c--><b>x</b></P18SmokeNodes>";
        P18SmokeNodeDoc? nodes = Serializer.Deserialize<P18SmokeNodeDoc>(nodeXml, P18Part6SmokeContext.Default);
        Require(nodes is not null && nodes.Nodes is { Count: 3 } && nodes.Nodes[1] is XmlCommentNode { Value: "c" },
            "P18.6 AOT NodeList mixed content mismatch");
        Require(string.Equals(Serializer.Serialize(nodes!, P18Part6SmokeContext.Default), nodeXml, StringComparison.Ordinal), "P18.6 AOT NodeList round-trip mismatch");

        // 2. Opt-in AOT-safe IXmlSerializable converter factory
        var opts = new XmlSerializerOptions();
        opts.Converters.Add(XmlSerializableConverterFactory.CreateAotSafe().Register<P18SmokeLegacyXml>());
        var ctx = new P18Part6SmokeContext(opts);
        var host = new P18SmokeLegacyHost { Legacy = new P18SmokeLegacyXml { Value = "bridge-ok" }, Tail = "tail-ok" };
        string hostXml = Serializer.Serialize(host, ctx);
        P18SmokeLegacyHost? hostBack = Serializer.Deserialize<P18SmokeLegacyHost>(hostXml, ctx);
        Require(hostBack is not null && string.Equals(hostBack.Legacy?.Value, "bridge-ok", StringComparison.Ordinal) && string.Equals(hostBack.Tail, "tail-ok", StringComparison.Ordinal),
            "P18.6 AOT IXmlSerializable bridge mismatch");
    }

    private static void GeneratedXmlLinqErgonomics()
    {
        XmlNamespace ns = "urn:stx:p19:5";
        var doc = new XmlDocumentNode(
            new XmlDeclarationNode("1.0", "utf-8", "yes"),
            new XmlCommentNode("header"),
            new XmlElementNode(ns + "Envelope",
                new XmlNamespaceDeclaration(string.Empty, ns.NamespaceName),
                new XmlAttributeNode("id", 77),
                XmlElementNode.Create(ns + "Title", "AOT-LINQ"),
                new XmlElementNode(ns + "Count", 42),
                new XmlElementNode(ns + "Items",
                    new[] { "alpha", "beta" }.Select(x => XmlElementNode.Create(ns + "Item", x)))));

        Require(doc.Root is not null && (int)doc.Root.Attribute("id")! == 77, "P19.5 AOT attribute cast mismatch");
        Require((int?)doc.Root!.Element(ns + "Count") == 42, "P19.5 AOT element cast mismatch");
        Require(doc.Root.Descendants(ns + "Item").Select(e => (string?)e).SequenceEqual(["alpha", "beta"], StringComparer.Ordinal), "P19.5 AOT descendant query mismatch");

        string xml = doc.ToXmlString();
        using var parsed = System.Text.Xml.Dom.XmlDocument.Parse(xml);
        Require(XmlElementView.DeepEquals(parsed.RootElement, doc.Root), "P19.5 AOT DeepEquals mismatch");
        Require((int)parsed.RootElement.Element(ns + "Count")! == 42, "P19.5 AOT view cast mismatch");

        var leaf = new SmokeLeaf { Value = 99 };
        XmlElementNode leafNode = Serializer.SerializeToNode(leaf, new SmokeContext());
        SmokeLeaf? backFromNode = leafNode.Deserialize<SmokeLeaf>(new SmokeContext());
        Require(backFromNode is not null && backFromNode.Value == 99, "P19.5 AOT SerializeToNode/Deserialize mismatch");

        using var leafDom = System.Text.Xml.Dom.XmlDocument.Parse(leafNode.ToXmlString());
        SmokeLeaf? backFromView = leafDom.RootElement.Deserialize<SmokeLeaf>(new SmokeContext());
        Require(backFromView is not null && backFromView.Value == 99, "P19.5 AOT view Deserialize mismatch");
    }

    private static void GeneratedDataContract()
    {
        P20SmokeDataContractContext ctx = P20SmokeDataContractContext.Default;
        var order = new P20SmokeOrder
        {
            Id = "AOT-DC-1",
            Level = P20SmokeLevel.High,
            CreatedAt = new DateTimeOffset(2026, 9, 1, 10, 0, 0, TimeSpan.FromHours(-5)),
            Counts = new Dictionary<string, int>(StringComparer.Ordinal) { ["x"] = 7 },
            Secret = "priv-ok"
        };
        order.Parent = order;

        string xml = Serializer.Serialize(order, ctx);
        Require(xml.Contains("high", StringComparison.Ordinal) && xml.Contains("Id=\"i1\"", StringComparison.Ordinal) && xml.Contains("Ref=\"i1\"", StringComparison.Ordinal),
            "P20.1 AOT DataContract XML mismatch: " + xml);

        P20SmokeOrder? roundTrip = Serializer.Deserialize<P20SmokeOrder>(xml, ctx);
        Require(roundTrip is not null &&
                string.Equals(roundTrip.Id, "AOT-DC-1", StringComparison.Ordinal) &&
                roundTrip.Level == P20SmokeLevel.High &&
                roundTrip.CreatedAt == order.CreatedAt &&
                roundTrip.Counts is { Count: 1 } && roundTrip.Counts["x"] == 7 &&
                string.Equals(roundTrip.Secret, "priv-ok", StringComparison.Ordinal) &&
                ReferenceEquals(roundTrip, roundTrip.Parent),
            "P20.1 AOT DataContract round-trip mismatch");

        // L-11 (#939): deserialize DataContract HashSet/Queue/Stack without ever calling Add/Enqueue/Push in app code.
        const string colXml =
            "<P20SmokeTrimmedCollections xmlns=\"urn:p20:smoke\" xmlns:a=\"http://schemas.microsoft.com/2003/10/Serialization/Arrays\">" +
            "<Tags><a:string>alpha</a:string><a:string>beta</a:string></Tags>" +
            "<Jobs><a:int>11</a:int><a:int>22</a:int></Jobs>" +
            "<Trail><a:string>first</a:string><a:string>second</a:string></Trail>" +
            "</P20SmokeTrimmedCollections>";
        P20SmokeTrimmedCollections? cols = Serializer.Deserialize<P20SmokeTrimmedCollections>(colXml, ctx);
        Require(cols is not null &&
                cols.Tags is { Count: 2 } && cols.Tags.Contains("alpha") && cols.Tags.Contains("beta") &&
                cols.Jobs is { Count: 2 } && cols.Jobs.Peek() == 11 &&
                cols.Trail is { Count: 2 } && string.Equals(cols.Trail.Peek(), "second", StringComparison.Ordinal),
            "L-11 AOT DataContract HashSet/Queue/Stack deserialization mismatch");
    }

    private static async Task GeneratedMtomXop()
    {
        byte[] bin = new byte[2048];
        for (int i = 0; i < bin.Length; i++) bin[i] = unchecked((byte)(i * 13 + 7));
        var payload = new P20SmokeMtomEnvelope
        {
            Title = "AOT-MTOM",
            Blob = bin,
            StreamDoc = new P20SmokeMtomDoc { Id = "aot-1", Content = new MemoryStream(bin, writable: false) }
        };
        using var wire = new MemoryStream();
        string ct = await XmlMtomSerializer.SerializeAsync(wire, payload, P20SmokeMtomContext.Default);
        Require(XmlMtomPackageReader.IsMtomContentType(ct), "P20.2 AOT Content-Type mismatch");
        wire.Position = 0;
        await using XmlMtomDeserializationResult<P20SmokeMtomEnvelope> back =
            await XmlMtomSerializer.DeserializeAsync<P20SmokeMtomEnvelope>(wire, ct, P20SmokeMtomContext.Default);
        Require(back.Value is not null && string.Equals(back.Value.Title, "AOT-MTOM", StringComparison.Ordinal) &&
                back.Value.Blob is not null && back.Value.Blob.SequenceEqual(bin) &&
                string.Equals(back.Value.StreamDoc?.Id, "aot-1", StringComparison.Ordinal) &&
                back.Package.AttachmentContentIds.Count == 2,
            "P20.2 AOT MTOM envelope mismatch");
        using var ms = new MemoryStream();
        await back.Value!.StreamDoc!.Content!.CopyToAsync(ms);
        Require(ms.ToArray().SequenceEqual(bin), "P20.2 AOT MTOM stream content mismatch");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class ManualContext : XmlSerializerContext
    {
        public override XmlTypeInfo? GetTypeInfo(Type type) => type == typeof(SmokeLeaf)
            ? new XmlTypeInfo<SmokeLeaf>("leaf", static () => new SmokeLeaf(),
                [new("Value", typeof(int), static o => ((SmokeLeaf)o).Value, static (o, v) => ((SmokeLeaf)o).Value = (int)v!)])
            : null;
    }

    private sealed class OffsetIntConverter : XmlConverter<int>
    {
        public int Reads, Writes;
        public override int Read(global::System.Text.Xml.CoreXmlReader reader, XmlSerializerOptions options)
        {
            Reads++;
            return reader.ReadElementContentAsInt() - 100;
        }
        public override void Write(global::System.Text.Xml.CoreXmlWriter writer, int value, XmlSerializerOptions options)
        {
            Writes++;
            writer.WriteValue(value + 100);
        }
    }
}

[XmlRoot("wire")]
public sealed class SmokeEnvelope
{
    public List<SmokeLeaf> Items { get; set; } = [];
    public Dictionary<string, SmokeLeaf> Map { get; set; } = new(StringComparer.Ordinal);
    public SmokeLeaf[] Array { get; set; } = [];
    public int Value { get; set; }
}

public sealed class SmokeLeaf { public int Value { get; set; } }
public sealed class Unregistered;

[XmlSerializable(typeof(SmokeEnvelope))]
public partial class SmokeContext : XmlSerializerContext;

[XmlRoot("interfaces")]
public sealed class InterfaceEnvelope
{
    public IReadOnlyList<IList<SmokeLeaf>> Groups { get; set; } = null!;
    public IDictionary<string, IReadOnlyCollection<SmokeLeaf>> Map { get; set; } = null!;
}

[XmlSerializable(typeof(InterfaceEnvelope))]
public partial class InterfaceContext : XmlSerializerContext;

[XmlRoot("Doc", Namespace = "urn:hl7-org:v3")]
public sealed class NamespaceSmokeDocument
{
    [XmlNamespaceDeclarations]
    public XmlSerializerNamespaces? Namespaces { get; set; }

    [XmlAttribute("typeCode")]
    public XmlQualifiedName? TypeCode { get; set; }

    [XmlElement("Code", Namespace = "urn:oasis:names:tc:ebxml-regrep:xsd:rim:3.0")]
    public XmlQualifiedName? Code { get; set; }
}

[XmlSerializable(typeof(NamespaceSmokeDocument))]
public partial class NamespaceSmokeContext : XmlSerializerContext;

public enum P18SmokeStatus
{
    Unknown = 0,
    [XmlEnum("in-progress")]
    InProgress = 1,
    [XmlEnum("done")]
    Done = 2
}

public abstract class P18SmokeBase { public string? Label { get; set; } }
public sealed class P18SmokeDerivedA : P18SmokeBase;

[XmlRoot("P18Smoke")]
public sealed class P18Part2SmokeDoc
{
    public P18SmokeStatus Status { get; set; }

    [DefaultValue(5)]
    public int Priority { get; set; }

    [XmlArray("Matrix")]
    [XmlArrayItem("Row", NestingLevel = 0)]
    [XmlArrayItem("Cell", NestingLevel = 1)]
    public int[][]? Matrix { get; set; }

    [XmlArray("Items")]
    [XmlArrayItem("ItemA", typeof(P18SmokeDerivedA))]
    public P18SmokeBase[]? Items { get; set; }
}

[XmlSourceGenerationOptions(DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault, ApplyDefaultValuesOnRead = true)]
[XmlSerializable(typeof(P18Part2SmokeDoc))]
public partial class P18Part2SmokeContext : XmlSerializerContext;

public enum P18SmokeEndpointKind { Phone, Email }
public enum P18SmokeTagKind { Primary, Secondary }
public sealed class P18SmokeChoiceLeaf { public string? Code { get; set; } }

[XmlRoot("P18ChoiceSmoke")]
public sealed class P18Part3SmokeDoc
{
    [XmlElement("valStr", typeof(string))]
    [XmlElement("valLeaf", typeof(P18SmokeChoiceLeaf))]
    public object? ScalarValue { get; set; }

    [XmlElement("text", typeof(string))]
    [XmlElement("num", typeof(int))]
    [XmlElement("leaf", typeof(P18SmokeChoiceLeaf))]
    public object[]? Heterogeneous { get; set; }

    [XmlElement("Phone", typeof(string))]
    [XmlElement("Email", typeof(string))]
    [XmlChoiceIdentifier(nameof(EndpointKind))]
    public string? Endpoint { get; set; }
    public P18SmokeEndpointKind EndpointKind { get; set; }

    [XmlElement("Primary", typeof(string))]
    [XmlElement("Secondary", typeof(string))]
    [XmlChoiceIdentifier(nameof(TagKinds))]
    public string[]? Tags { get; set; }
    public P18SmokeTagKind[]? TagKinds { get; set; }
}

[XmlSerializable(typeof(P18Part3SmokeDoc))]
public partial class P18Part3SmokeContext : XmlSerializerContext;

[XmlPolymorphic]
[XmlDerivedType(typeof(P18SmokeRefCircle), "Circle")]
public abstract class P18SmokeRefShape { public string? Label { get; set; } }
public sealed class P18SmokeRefCircle : P18SmokeRefShape { public int Radius { get; set; } }

[XmlRoot("RefNode")]
public sealed class P18SmokeRefNode
{
    public string? Name { get; set; }
    public P18SmokeRefShape? Shape { get; set; }
    public P18SmokeRefNode? Next { get; set; }
}

[XmlSerializable(typeof(P18SmokeRefNode))]
public partial class P18Part4SmokeContext : XmlSerializerContext;

[XmlRoot("SeqRec")]
public sealed class P18SmokeSeqRecord
{
    [XmlAttribute("id")]
    public int Id { get; set; }
    public string? Code { get; set; }
}

[XmlRoot("P18SmokeSeqBatch")]
public sealed class P18SmokeSeqBatch
{
    public string? Title { get; set; }

    [XmlArray("Records")]
    [XmlArrayItem("Rec")]
    public IAsyncEnumerable<P18SmokeSeqRecord>? Records { get; set; }

    [XmlElement("Tag", IsUnwrapped = true)]
    public IAsyncEnumerable<string>? Tags { get; set; }

    public IAsyncEnumerable<int>? Numbers { get; set; }
}

[XmlSerializable(typeof(P18SmokeSeqRecord))]
[XmlSerializable(typeof(P18SmokeSeqBatch))]
public partial class P18Part5SmokeContext : XmlSerializerContext;

public sealed class P18SmokeBold
{
    [XmlText]
    public string? Text { get; set; }
}

[XmlRoot("P18SmokeMixed")]
public sealed class P18SmokeMixedDoc
{
    [XmlAttribute("space", Namespace = "http://www.w3.org/XML/1998/namespace")]
    public string? XmlSpace { get; set; }

    [XmlText]
    [XmlElement("bold", typeof(P18SmokeBold))]
    public List<object>? Parts { get; set; }
}

[XmlRoot("P18SmokeNodes")]
public sealed class P18SmokeNodeDoc
{
    [XmlText]
    public List<System.Text.Xml.Nodes.XmlNode>? Nodes { get; set; }
}

public sealed class P18SmokeLegacyXml : global::System.Xml.Serialization.IXmlSerializable
{
    public string? Value { get; set; }
    public XmlSchema? GetSchema() => null;
    public void ReadXml(XmlReader reader) => Value = reader.ReadElementContentAsString();
    public void WriteXml(XmlWriter writer)
    {
        if (Value is not null) writer.WriteString(Value);
    }
}

[XmlRoot("P18SmokeLegacyHost")]
public sealed class P18SmokeLegacyHost
{
    public P18SmokeLegacyXml? Legacy { get; set; }
    public string? Tail { get; set; }
}

[XmlSerializable(typeof(P18SmokeMixedDoc))]
[XmlSerializable(typeof(P18SmokeNodeDoc))]
[XmlSerializable(typeof(P18SmokeLegacyHost))]
public partial class P18Part6SmokeContext : XmlSerializerContext;

[DataContract(Namespace = "urn:p20:smoke")]
public enum P20SmokeLevel
{
    [EnumMember(Value = "low")] Low = 0,
    [EnumMember(Value = "high")] High = 1
}

[DataContract(Namespace = "urn:p20:smoke", IsReference = true)]
public sealed class P20SmokeOrder
{
    [DataMember(Order = 0, IsRequired = true)]
    public string? Id { get; set; }

    [DataMember(Order = 1)]
    public P20SmokeLevel Level { get; set; }

    [DataMember(Order = 2)]
    public DateTimeOffset CreatedAt { get; set; }

    [DataMember(Order = 3)]
    public Dictionary<string, int>? Counts { get; set; }

    [DataMember(Order = 4)]
    public P20SmokeOrder? Parent { get; set; }

    [DataMember(Name = "Secret", Order = 5)]
    private string? _secret;

    public string? Secret
    {
        get => _secret;
        set => _secret = value;
    }
}

[DataContract(Namespace = "urn:p20:smoke")]
public sealed class P20SmokeTrimmedCollections
{
    [DataMember(Order = 0)]
    public HashSet<string>? Tags { get; set; }

    [DataMember(Order = 1)]
    public Queue<int>? Jobs { get; set; }

    [DataMember(Order = 2)]
    public Stack<string>? Trail { get; set; }
}

[XmlSourceGenerationOptions(UseDataContractAttributes = true)]
[XmlSerializable(typeof(P20SmokeOrder))]
[XmlSerializable(typeof(P20SmokeTrimmedCollections))]
public partial class P20SmokeDataContractContext : XmlSerializerContext;

[XmlRoot("P20SmokeMtomDoc", Namespace = "urn:p20:mtom")]
public sealed class P20SmokeMtomDoc
{
    [XmlAttribute("id")]
    public string? Id { get; set; }

    [XmlText]
    public Stream? Content { get; set; }
}

[XmlRoot("P20SmokeMtomEnvelope", Namespace = "urn:p20:mtom")]
public sealed class P20SmokeMtomEnvelope
{
    public string? Title { get; set; }
    public byte[]? Blob { get; set; }
    public P20SmokeMtomDoc? StreamDoc { get; set; }
}

[XmlSerializable(typeof(P20SmokeMtomEnvelope))]
[XmlSerializable(typeof(P20SmokeMtomDoc))]
public partial class P20SmokeMtomContext : XmlSerializerContext;
