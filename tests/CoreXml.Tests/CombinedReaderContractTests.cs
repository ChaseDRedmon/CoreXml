using System.Buffers;
using System.IO.Pipelines;
using System.Text;
using CoreXml;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using System.Xml;
using System.Xml.Linq;
using Serializer = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed partial class MemoryBackedStreamsTests
{
    [TestCase(false,false)]
    [TestCase(false,true)]
    [TestCase(true,false)]
    [TestCase(true,true)]
    public async Task Split_utf16_captures_retain_namespace_scope_and_share_a_document_quota(bool bigEndian, bool generated)
    {
        string uri = "urn:" + new string('x', 80) + "😀";
        string input = $"""<rows xmlns:p="{uri}"><n/><n/><n/></rows>""";
        var encoding = new UnicodeEncoding(bigEndian, byteOrderMark: true, throwOnInvalidBytes: true);
        int exact = 3 * (2 + uri.Length);
        foreach (int limit in new[] { exact, exact - 1, exact })
        {
            byte[] bytes = [.. encoding.GetPreamble(), .. encoding.GetBytes(input)];
            var first = new ChunkSegment(bytes.AsMemory(0, 1));
            var last = first;
            for (int i = 1; i < bytes.Length; i++)
                last = last.Append(ReadOnlyMemory<byte>.Empty).Append(bytes.AsMemory(i, 1));
            var pipe = PipeReader.Create(new ReadOnlySequence<byte>(first, 0, last, 1));
            var options = new XmlSerializerOptions { MaxCharactersInDocument = limit };
            var context = generated ? new OrderedContext(options) : null;
            OrderedRows rows;
            try
            {
                var read = context is null
                    ? Serializer.DeserializeAsync<OrderedRows>(pipe, options)
                    : Serializer.DeserializeAsync<OrderedRows>(pipe, context);
                if (limit < exact)
                {
                    await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => read.AsTask());
                    continue;
                }

                rows = (await read)!;
            }
            finally { await pipe.CompleteAsync(); }

            rows.Nodes!.Count.ShouldBe(3);
            Array.Fill(bytes, (byte)'!');
            string copy = context is null ? Serializer.Serialize(rows, options) : Serializer.Serialize(rows, context);
            var nodes = XElement.Parse(copy).Elements("n").ToList();
            nodes.Count.ShouldBe(3);
            nodes.ShouldAllMatch(n => n.GetNamespaceOfPrefix("p")!.NamespaceName.ShouldBe(uri));
        }
    }
}

[XmlRoot("payload")]
public sealed class RequiredBinaryRecord
{
    [XmlRequired] public byte[]? Data { get; set; }
    [XmlRequired] public int Tail { get; set; }
}

[XmlSerializable(typeof(RequiredBinaryRecord))]
public sealed partial class RequiredBinaryContext : XmlSerializerContext;

public sealed partial class WcfBclInteropContractsTests
{
    [TestCase(false)]
    [TestCase(true)]
    public void Required_member_tracking_survives_fragmented_binary_reads(bool generated)
    {
        byte[] expected = Payload(65537);
        string field = $"<Data>{Convert.ToBase64String(expected)}</Data>";
        const string tail = "<Tail>0</Tail>";

        RequiredBinaryRecord ReadPayload(string content)
        {
            using var raw = XmlDictionaryReader.CreateTextReader(
                Encoding.UTF8.GetBytes($"<payload>{content}</payload>"), XmlDictionaryReaderQuotas.Max);
            using var reader = new SegmentedReader(raw, 13);
            var result = generated
                ? Serializer.Deserialize<RequiredBinaryRecord>(reader, RequiredBinaryContext.Default)!
                : Serializer.Deserialize(reader, new XmlSerializerOptions(),
                    ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(RequiredBinaryRecord))!).ShouldBeOfType<RequiredBinaryRecord>();
            reader.ReadElementBase64Calls.ShouldBe(1);
            return result;
        }

        var first = ReadPayload(field + tail);
        first.Tail.ShouldBe(0);
        first.Data.ShouldBe(expected);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => ReadPayload(field + field + tail));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => ReadPayload(field + tail + tail));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => ReadPayload(tail));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => ReadPayload(field));
        var last = ReadPayload(tail + field);
        last.Data.ShouldNotBeSameAs(first.Data);
        last.Data.ShouldBe(expected);
        first.Data.ShouldBe(expected);
    }
}
