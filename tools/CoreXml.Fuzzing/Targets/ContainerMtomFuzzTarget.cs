using System.Text;
using CoreXml.Mtom;
using CoreXml.Packaging.Zip;

namespace CoreXml.Fuzzing.Targets;

internal static class ContainerMtomFuzzTarget
{
    private const string DefaultBoundary = "fuzz-boundary-020";

    private static readonly XmlZipPackageLimits s_zipLimits = new()
    {
        MaxEntries = 32,
        MaxEntryBytes = 65_536,
        MaxTotalBytes = 131_072,
        MaxCompressionRatio = 20.0,
        MaxPathLength = 256,
    };

    private static readonly OpcPackageOptions s_opcOptions = new()
    {
        Limits = s_zipLimits,
    };

    private static readonly XmlMultipartReaderOptions s_multipartOptions = new()
    {
        MaxParts = 16,
        MaxHeaderBytes = 4_096,
        MaxHeadersPerPart = 16,
        MaxPartBodyBytes = 32_768,
        MaxPreambleBytes = 4_096,
    };

    private static readonly XmlXopLimits s_xopLimits = new()
    {
        MaxParts = 16,
        MaxHeaderBytes = 4_096,
        MaxPartBytes = 32_768,
        MaxTotalAttachmentBytes = 65_536,
        MaxTotalResolvedBytes = 65_536,
        MaxInMemoryPartBytes = 32_768,
        MaxRootXmlBytes = 32_768,
    };

    public static void Run(FuzzInput input)
    {
        byte[] payload = input.Payload.ToArray();
        byte mode = (byte)(input.MutationSelector & 0x03);

        switch (mode)
        {
            case 0:
                ExerciseMultipart(payload);
                break;
            case 1:
                ExerciseMtom(payload);
                break;
            case 2:
                ExerciseZipAndOpc(payload);
                break;
            default:
                ExerciseMultipart(payload);
                ExerciseMtom(payload);
                ExerciseZipAndOpc(payload);
                break;
        }
    }

    private static void ExerciseMultipart(byte[] payload)
    {
        byte[] scratch = new byte[1024];
        try
        {
            using var ms = new MemoryStream(payload, writable: false);
            using var mp = new XmlMultipartReader(ms, DefaultBoundary, s_multipartOptions, leaveOpen: true);
            int parts = 0;
            while (mp.ReadNextSection() is { } section)
            {
                if (++parts > 32)
                    throw new FuzzOracleViolationException("XmlMultipartReader exceeded bounded part count.");

                using Stream body = section.Body;
                int total = 0;
                int n;
                while ((n = body.Read(scratch, 0, scratch.Length)) > 0)
                {
                    total += n;
                    if (total > 65_536)
                        throw new FuzzOracleViolationException("XmlMultipartReader body exceeded bounded byte read.");
                }
            }
        }
        catch (Exception ex) when (IsExpectedContainerException(ex))
        {
        }
    }

    private static void ExerciseMtom(byte[] payload)
    {
        const string contentType =
            "multipart/related; type=\"application/xop+xml\"; start=\"<root@corexml.invalid>\"; start-info=\"application/soap+xml\"; boundary=\"" +
            DefaultBoundary + "\"";

        PipeFuzzTarget.RunAsyncBounded(async () =>
        {
            try
            {
                using var ms = new MemoryStream(payload, writable: false);
                using XmlMtomPackageReader pkg = await XmlMtomPackageReader.ReadAsync(ms, contentType, s_xopLimits).ConfigureAwait(false);
                _ = pkg.RootXmlBytes.Length;
            }
            catch (Exception ex) when (IsExpectedContainerException(ex))
            {
            }
        });
    }

    private static void ExerciseZipAndOpc(byte[] payload)
    {
        byte[] scratch = new byte[1024];
        try
        {
            using var msZip = new MemoryStream(payload, writable: false);
            using XmlZipPackageReader zip = XmlZipPackageReader.Open(msZip, s_zipLimits, leaveOpen: true);
            int entries = 0;
            foreach (XmlZipEntryInfo entry in zip.Entries)
            {
                if (++entries > 64)
                    throw new FuzzOracleViolationException("XmlZipPackageReader exceeded bounded entry count.");
                using Stream es = zip.OpenEntryStream(entry.NormalizedPath);
                int readTotal = 0;
                int n;
                while ((n = es.Read(scratch, 0, scratch.Length)) > 0)
                {
                    readTotal += n;
                    if (readTotal > 131_072)
                        throw new FuzzOracleViolationException("XmlZipPackageReader entry read exceeded quota.");
                }
            }
        }
        catch (Exception ex) when (IsExpectedContainerException(ex))
        {
        }

        try
        {
            using var msOpc = new MemoryStream(payload, writable: false);
            using OpcPackageReader opc = OpcPackageReader.Open(msOpc, s_opcOptions, leaveOpen: true);
            _ = opc.PackageRelationships.Count;
            foreach (string part in opc.Parts)
            {
                _ = opc.GetPartRelationships(part).Count;
            }
        }
        catch (Exception ex) when (IsExpectedContainerException(ex))
        {
        }
    }

    internal static byte[] BuildMinimalOpcPackage()
    {
        using var ms = new MemoryStream();
        using (OpcPackageWriter writer = OpcPackageWriter.Create(ms, s_opcOptions, leaveOpen: true))
        {
            writer.AddPart(
                "/word/document.xml",
                "application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml",
                Encoding.UTF8.GetBytes("<doc><p>hello</p></doc>"));
            writer.AddPackageRelationship(
                "rId1",
                "http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument",
                "/word/document.xml");
        }
        return ms.ToArray();
    }

    internal static byte[] BuildMinimalMtomPackage()
    {
        const string body =
            "--" + DefaultBoundary + "\r\n" +
            "Content-Type: application/xop+xml; charset=UTF-8; type=\"application/soap+xml\"\r\n" +
            "Content-ID: <root@corexml.invalid>\r\n" +
            "Content-Transfer-Encoding: binary\r\n" +
            "\r\n" +
            "<root><data><xop:Include xmlns:xop=\"http://www.w3.org/2004/08/xop/include\" href=\"cid:att1@corexml.invalid\"/></data></root>\r\n" +
            "--" + DefaultBoundary + "\r\n" +
            "Content-Type: application/octet-stream\r\n" +
            "Content-ID: <att1@corexml.invalid>\r\n" +
            "Content-Transfer-Encoding: binary\r\n" +
            "\r\n" +
            "ABCD\r\n" +
            "--" + DefaultBoundary + "--\r\n";
        return Encoding.UTF8.GetBytes(body);
    }

    private static bool IsExpectedContainerException(Exception ex) =>
        ex is XmlZipPackageException || ReaderFuzzTarget.IsExpectedXmlException(ex);
}
