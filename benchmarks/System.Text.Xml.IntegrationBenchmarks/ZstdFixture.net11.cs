using System.Globalization;
using System.Security.Cryptography;
using System.Text.Xml.Compression;
using System.Text.Xml.Healthcare.Contracts.Fhir;
using System.Xml;

namespace System.Text.Xml.IntegrationBenchmarks;

// Build the oracle outside the isolated measurements. Store modes subsequently
// read one fragment at a time, without constructing the original graph.
internal sealed record ZstdFixture(int Count, string Path, long XmlBytes, string XmlSha256)
{
    private const int MaxFragment = 64 * 1024;

    internal static (ZstdFixture Fixture, byte[] Expected) Prepare(int count, string directory)
    {
        FhirBundle bundle = FhirDirectoryFixtures.CreateDirectoryBundle(count);
        byte[] xml = XmlSerializer.SerializeToUtf8Bytes(bundle, FhirDirectoryXmlContext.Default);
        ValidateXml(xml, count);
        var reader = new Utf8XmlReader(xml);
        var offsets = new List<int>(count + 1);
        int end = -1;
        while (reader.Read())
        {
            if (!reader.LocalNameEquals("entry"u8)) continue;
            if (reader.TokenType == XmlTokenType.StartElement && reader.CurrentDepth == 2)
            {
                int start = xml.AsSpan(0, checked((int)reader.BytesConsumed)).LastIndexOf((byte)'<');
                if (offsets.Count != 0 && start != end) throw new InvalidDataException("Non-contiguous entry.");
                offsets.Add(start);
            }
            if (reader.TokenType == XmlTokenType.EndElement) end = checked((int)reader.BytesConsumed);
        }
        if (offsets.Count != count || end <= offsets[^1]) throw new InvalidDataException("Unexpected entry boundaries.");
        offsets.Add(end);

        string path = System.IO.Path.Combine(directory, $"bundle-{count}.bin");
        using var output = new BinaryWriter(new FileStream(path, FileMode.CreateNew, FileAccess.Write));
        static void Write(BinaryWriter writer, ReadOnlySpan<byte> bytes)
        {
            if (bytes.IsEmpty || bytes.Length > MaxFragment) throw new InvalidDataException("Unexpected fragment size.");
            writer.Write(bytes.Length);
            writer.Write(bytes);
        }
        Write(output, xml.AsSpan(0, offsets[0]));
        Write(output, xml.AsSpan(end));
        for (int i = 0; i < count; i++)
            Write(output, xml.AsSpan(offsets[i], offsets[i + 1] - offsets[i]));
        return (new ZstdFixture(count, path, xml.Length, Convert.ToHexString(SHA256.HashData(xml))), xml);
    }

    private static void ValidateXml(byte[] xml, int count)
    {
        using var stream = new MemoryStream(xml);
        using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        reader.MoveToContent();
        if (!reader.IsStartElement("Bundle", FhirNamespaces.Fhir)) throw new InvalidDataException("Unexpected FHIR root.");
        int entries = 0, organizations = 0, endpoints = 0, total = -1;
        while (reader.Read())
        {
            if (reader.NodeType != XmlNodeType.Element) continue;
            if (reader.NamespaceURI != FhirNamespaces.Fhir) throw new InvalidDataException("Unexpected namespace.");
            if (reader.Depth == 1 && reader.LocalName == "total")
                total = int.Parse(reader.GetAttribute("value")!, CultureInfo.InvariantCulture);
            if (reader.Depth == 1 && reader.LocalName == "entry") entries++;
            if (reader.Depth == 3 && reader.LocalName == "Organization") organizations++;
            if (reader.Depth == 3 && reader.LocalName == "Endpoint") endpoints++;
        }
        if (total != count || entries != count || organizations != count / 2 || endpoints != count / 2)
            throw new InvalidDataException("Incorrect searchset contents.");
    }

    internal ZstdXmlDirectoryStore<int> Load(ZstdXmlDictionary? dictionary)
    {
        using var input = new BinaryReader(File.OpenRead(Path));
        byte[] scratch = new byte[MaxFragment];
        int Read(byte[] buffer)
        {
            int length = input.ReadInt32();
            if (length is < 1 or > MaxFragment) throw new InvalidDataException("Invalid fragment.");
            input.BaseStream.ReadExactly(buffer.AsSpan(0, length));
            return length;
        }

        byte[] header = scratch.AsSpan(0, Read(scratch)).ToArray();
        using var builder = new ZstdXmlDirectoryBuilder<int>(header, scratch.AsSpan(0, Read(scratch)), dictionary);
        for (int i = 0; i < Count; i++) builder.Add(i, scratch.AsSpan(0, Read(scratch)));
        if (input.BaseStream.Position != input.BaseStream.Length) throw new InvalidDataException("Trailing fixture bytes.");
        var snapshot = builder.Build(1);
        if (snapshot.XmlBytes != XmlBytes)
        {
            snapshot.Dispose();
            throw new InvalidDataException("Incorrect logical byte count.");
        }
        return snapshot;
    }

    internal static ZstdXmlDictionary? DictionaryFor(string mode)
    {
        if (mode is not ("dcz" or "trained")) return null;
        // Disjoint synthetic identifiers. No measured entries or responses are
        // used for training. Dictionary generation is included in process HWM.
        using var samples = new MemoryStream();
        int[] sizes = new int[512];
        for (int i = 0; i < sizes.Length; i++)
        {
            int index = 75_000 + i / 2;
            var resource = new FhirBundleResource();
            string id;
            if (i % 2 == 0)
            {
                resource.Organization = FhirDirectoryFixtures.CreateOrganization(index);
                id = "Organization/" + resource.Organization.Id!.Value;
            }
            else
            {
                resource.Endpoint = FhirDirectoryFixtures.CreateEndpoint(index);
                id = "Endpoint/" + resource.Endpoint.Id!.Value;
            }
            var entry = new FhirBundleEntry
            {
                FullUrl = new FhirUri { Value = "https://example.invalid/fhir/" + id },
                Resource = resource,
            };
            long before = samples.Length;
            XmlSerializer.Serialize(samples, entry, FhirDirectoryXmlContext.Default);
            sizes[i] = checked((int)(samples.Length - before));
            if (mode == "dcz" && samples.Length >= 32768)
                return ZstdXmlDictionary.ForHttp(samples.GetBuffer().AsSpan(0, 32768));
        }
        return ZstdXmlDictionary.Train("synthetic-dir-1", samples.GetBuffer().AsSpan(0, checked((int)samples.Length)), sizes);
    }
}
