using System.Buffers.Text;
using System.Globalization;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;

namespace CoreXml.Packaging.Zip.Benchmarks;

[StructLayout(LayoutKind.Auto)]
internal readonly record struct XlsxSpec(string Name, int Rows, int Cols);

[StructLayout(LayoutKind.Auto)]
internal readonly record struct ExpectedDigest(long RowCount, double NumericSum, long StringLengthSum, ulong StringFnvHash);

internal static class SyntheticOfficeGenerator
{
    public const string OfficeDocRel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument";
    public const string WorksheetRel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet";
    public const string SharedStringsRel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/sharedStrings";
    public const string StylesRel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles";
    public const string MainNs = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    public const string RelAttrNs = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

    public const string WorkbookCt = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml";
    public const string WorksheetCt = "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml";
    public const string SharedStringsCt = "application/vnd.openxmlformats-officedocument.spreadsheetml.sharedStrings+xml";
    public const string StylesCt = "application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml";
    public const string WordDocCt = "application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml";

    public static readonly XlsxSpec SmallXlsx = new("Small (100x10)", 100, 10);
    public static readonly XlsxSpec MediumXlsx = new("Medium (10kx20)", 10_000, 20);
    public static readonly XlsxSpec LargeXlsx = new("Large (100kx20)", 100_000, 20);

    public static readonly string[] SharedStringPool = BuildSharedStrings(256);
    public static readonly string[] ColumnLetters = BuildColumnLetters(32);
    public static readonly byte[][] ColumnLettersUtf8 = Array.ConvertAll(ColumnLetters, Encoding.ASCII.GetBytes);
    private static readonly byte[] MainNsUtf8 = Encoding.UTF8.GetBytes(MainNs);
    private static readonly XmlEncodedText s_worksheetName = XmlEncodedText.EncodeName("worksheet");
    private static readonly XmlEncodedText s_xmlnsName = XmlEncodedText.EncodeName("xmlns");
    private static readonly XmlEncodedText s_sheetDataName = XmlEncodedText.EncodeName("sheetData");
    private static readonly XmlEncodedText s_rowName = XmlEncodedText.EncodeName("row");
    private static readonly XmlEncodedText s_cName = XmlEncodedText.EncodeName("c");
    private static readonly XmlScalarElement s_vElement = new("v");
    private static readonly XmlEncodedText s_rName = XmlEncodedText.EncodeName("r");
    private static readonly XmlEncodedText s_tName = XmlEncodedText.EncodeName("t");
    private static readonly XmlEncodedText s_sAttrValue = XmlEncodedText.EncodeAttributeValue("s");

    private static string[] BuildSharedStrings(int count)
    {
        var pool = new string[count];
        for (int i = 0; i < count; i++)
        {
            pool[i] = string.Create(CultureInfo.InvariantCulture, $"Item_{i:D3}_AlphaBeta_{i * 17 % 97}");
        }
        return pool;
    }

    private static string[] BuildColumnLetters(int count)
    {
        var cols = new string[count];
        for (int i = 0; i < count; i++)
        {
            int n = i + 1;
            var sb = new StringBuilder(3);
            while (n > 0)
            {
                n--;
                sb.Insert(0, (char)('A' + (n % 26)));
                n /= 26;
            }
            cols[i] = sb.ToString();
        }
        return cols;
    }

    public static double CellNumber(int row1Based, int col0Based) =>
        ((row1Based * 31L + col0Based * 7L) % 10000) * 0.25;

    public static int CellStringIndex(int row1Based, int col0Based) =>
        (row1Based * 13 + col0Based * 5) & 0xFF;

    public static ExpectedDigest ComputeExpectedDigest(XlsxSpec spec)
    {
        double sum = 0.0;
        long strLenSum = 0;
        ulong fnv = 14695981039346656037UL;
        for (int r = 1; r <= spec.Rows; r++)
        {
            for (int c = 0; c < spec.Cols; c++)
            {
                if ((c & 1) == 0)
                {
                    sum += CellNumber(r, c);
                }
                else
                {
                    string s = SharedStringPool[CellStringIndex(r, c)];
                    strLenSum += s.Length;
                    fnv = FnvAdd(fnv, s);
                }
            }
        }
        return new ExpectedDigest(spec.Rows, sum, strLenSum, fnv);
    }

    public static ulong FnvAdd(ulong hash, string s)
    {
        foreach (char ch in s)
        {
            hash ^= ch;
            hash *= 1099511628211UL;
        }
        hash ^= '|';
        hash *= 1099511628211UL;
        return hash;
    }

    public static byte[] BuildXlsx(XlsxSpec spec, CompressionLevel compressionLevel, out long uncompressedWorksheetBytes)
    {
        using var ms = new MemoryStream();
        WriteXlsxToStream(ms, spec, compressionLevel, out uncompressedWorksheetBytes);
        return ms.ToArray();
    }

    public static void WriteXlsxToStream(Stream destination, XlsxSpec spec, CompressionLevel compressionLevel, out long uncompressedWorksheetBytes)
    {
        var options = new OpcPackageOptions
        {
            CompressionLevel = compressionLevel,
            Limits = new XmlZipPackageLimits
            {
                MaxEntryBytes = 512L * 1024 * 1024,
                MaxTotalBytes = 1024L * 1024 * 1024,
            },
        };

        long wsBytes;
        using (OpcPackageWriter writer = OpcPackageWriter.Create(destination, options, leaveOpen: true))
        {
            writer.AddPackageRelationship("rId1", OfficeDocRel, "xl/workbook.xml");
            writer.AddPartRelationship("xl/workbook.xml", "rId1", WorksheetRel, "worksheets/sheet1.xml");
            writer.AddPartRelationship("xl/workbook.xml", "rId2", SharedStringsRel, "sharedStrings.xml");
            writer.AddPartRelationship("xl/workbook.xml", "rId3", StylesRel, "styles.xml");

            writer.AddPart("xl/workbook.xml", WorkbookCt, BuildWorkbookXmlBytes(), compressionLevel);
            writer.AddPart("xl/styles.xml", StylesCt, BuildStylesXmlBytes(), compressionLevel);
            writer.AddPart("xl/sharedStrings.xml", SharedStringsCt, BuildSharedStringsXmlBytes(), compressionLevel);

            using (XmlZipXmlPartWriter ws = writer.OpenPartXmlWriter("xl/worksheets/sheet1.xml", WorksheetCt, compressionLevel: compressionLevel))
            {
                WriteWorksheetWithStx(ws, spec);
                ws.Complete();
                wsBytes = ws.BytesWritten;
            }
            writer.Finish();
        }

        uncompressedWorksheetBytes = wsBytes;
    }

    public static void WriteWorksheetWithStx(XmlZipXmlPartWriter ws, XlsxSpec spec)
    {
        ws.XmlDeclaration();
        ws.StartElement(s_worksheetName);
        ws.AttributeUtf8(s_xmlnsName, MainNsUtf8);
        ws.StartElement(s_sheetDataName);

        Span<byte> rowBuf = stackalloc byte[16];
        Span<byte> refBuf = stackalloc byte[16];
        Span<byte> valBuf = stackalloc byte[32];
        byte[][] colsUtf8 = ColumnLettersUtf8;
        int cols = spec.Cols;
        int rows = spec.Rows;

        for (int r = 1; r <= rows; r++)
        {
            ws.StartElement(s_rowName);
            Utf8Formatter.TryFormat(r, rowBuf, out int rLen);
            ReadOnlySpan<byte> rowBytes = rowBuf[..rLen];
            ws.FinishStartAttributeUtf8(s_rName, rowBytes);

            for (int c = 0; c < cols; c++)
            {
                byte[] col = colsUtf8[c];
                col.CopyTo(refBuf);
                rowBytes.CopyTo(refBuf[col.Length..]);

                ws.StartElement(s_cName);
                if ((c & 1) == 0)
                {
                    ws.FinishStartAttributeUtf8(s_rName, refBuf[..(col.Length + rLen)]);
                    CellNumber(r, c).TryFormat(valBuf, out int vLen, "R", NumberFormatInfo.InvariantInfo);
                    ws.WriteScalarElement(s_vElement, valBuf[..vLen]);
                }
                else
                {
                    ws.AttributeUtf8(s_rName, refBuf[..(col.Length + rLen)]);
                    ws.Attribute(s_tName, s_sAttrValue);
                    Utf8Formatter.TryFormat(CellStringIndex(r, c), valBuf, out int vLen);
                    ws.WriteScalarElement(s_vElement, valBuf[..vLen]);
                }
                ws.EndElement(); // c
            }

            ws.EndElement(); // row
        }

        ws.EndElement(); // sheetData
        ws.EndElement(); // worksheet
    }

    public static byte[] BuildWorkbookXmlBytes() =>
        Encoding.UTF8.GetBytes(
            """<?xml version="1.0" encoding="utf-8" standalone="yes"?><workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships"><sheets><sheet name="Data" sheetId="1" r:id="rId1"/></sheets></workbook>""");

    public static byte[] BuildStylesXmlBytes() =>
        Encoding.UTF8.GetBytes(
            """<?xml version="1.0" encoding="utf-8" standalone="yes"?><styleSheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><fonts count="1"><font><sz val="11"/><name val="Calibri"/></font></fonts><fills count="2"><fill><patternFill patternType="none"/></fill><fill><patternFill patternType="gray125"/></fill></fills><borders count="1"><border><left/><right/><top/><bottom/><diagonal/></border></borders><cellStyleXfs count="1"><xf numFmtId="0" fontId="0" fillId="0" borderId="0"/></cellStyleXfs><cellXfs count="1"><xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0"/></cellXfs></styleSheet>""");

    public static byte[] BuildSharedStringsXmlBytes()
    {
        var sb = new StringBuilder(SharedStringPool.Length * 48 + 128);
        sb.Append("<?xml version=\"1.0\" encoding=\"utf-8\" standalone=\"yes\"?><sst xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" count=\"");
        sb.Append(SharedStringPool.Length.ToString(CultureInfo.InvariantCulture));
        sb.Append("\" uniqueCount=\"");
        sb.Append(SharedStringPool.Length.ToString(CultureInfo.InvariantCulture));
        sb.Append("\">");
        foreach (string s in SharedStringPool)
        {
            sb.Append("<si><t>");
            sb.Append(s);
            sb.Append("</t></si>");
        }
        sb.Append("</sst>");
        return Encoding.UTF8.GetBytes(sb.ToString());
    }

    public static byte[] BuildDocx(int pages, CompressionLevel compressionLevel = CompressionLevel.Fastest)
    {
        using var ms = new MemoryStream();
        using (OpcPackageWriter writer = OpcPackageWriter.Create(ms, new OpcPackageOptions { CompressionLevel = compressionLevel }, leaveOpen: true))
        {
            writer.AddPackageRelationship("rId1", OfficeDocRel, "word/document.xml");
            using (XmlZipXmlPartWriter doc = writer.OpenPartXmlWriter("word/document.xml", WordDocCt, compressionLevel: compressionLevel))
            {
                doc.XmlDeclaration();
                doc.StartElement("w:document");
                doc.Attribute("xmlns:w", "http://schemas.openxmlformats.org/wordprocessingml/2006/main");
                doc.StartElement("w:body");
                for (int p = 1; p <= pages; p++)
                {
                    doc.StartElement("w:p");
                    doc.StartElement("w:r");
                    doc.StartElement("w:t");
                    doc.Text($"Synthetic Page {p}: The quick brown fox jumps over the lazy dog while streaming UTF-8 XML.");
                    doc.EndElement();
                    doc.EndElement();
                    doc.EndElement();
                }
                doc.EndElement();
                doc.EndElement();
                doc.Complete();
            }
            writer.Finish();
        }
        return ms.ToArray();
    }

    public static byte[] BuildOdt(int paragraphs = 100)
    {
        using var ms = new MemoryStream();
        using (XmlZipPackageWriter writer = XmlZipPackageWriter.Create(ms, leaveOpen: true))
        {
            writer.WriteStoredFirstEntry("application/vnd.oasis.opendocument.text");
            writer.AddEntry("META-INF/manifest.xml",
                """<?xml version="1.0" encoding="utf-8"?><manifest:manifest xmlns:manifest="urn:oasis:names:tc:opendocument:xmlns:manifest:1.0" manifest:version="1.2"><manifest:file-entry manifest:full-path="/" manifest:media-type="application/vnd.oasis.opendocument.text"/><manifest:file-entry manifest:full-path="content.xml" manifest:media-type="text/xml"/></manifest:manifest>"""u8);
            using (XmlZipXmlPartWriter content = writer.OpenXmlWriter("content.xml"))
            {
                content.XmlDeclaration();
                content.StartElement("office:document-content");
                content.Attribute("xmlns:office", "urn:oasis:names:tc:opendocument:xmlns:office:1.0");
                content.Attribute("xmlns:text", "urn:oasis:names:tc:opendocument:xmlns:text:1.0");
                content.StartElement("office:body");
                content.StartElement("office:text");
                for (int i = 1; i <= paragraphs; i++)
                {
                    content.StartElement("text:p");
                    content.Text($"ODF paragraph {i} stored inside a validated mimetype-first container.");
                    content.EndElement();
                }
                content.EndElement();
                content.EndElement();
                content.EndElement();
                content.Complete();
            }
            writer.Finish();
        }
        return ms.ToArray();
    }

    public static byte[] BuildEpub(int chapters = 5)
    {
        using var ms = new MemoryStream();
        using (XmlZipPackageWriter writer = XmlZipPackageWriter.Create(ms, leaveOpen: true))
        {
            writer.WriteStoredFirstEntry("application/epub+zip");
            writer.AddEntry("META-INF/container.xml",
                """<?xml version="1.0" encoding="utf-8"?><container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container"><rootfiles><rootfile full-path="OEBPS/content.opf" media-type="application/oebps-package+xml"/></rootfiles></container>"""u8);
            writer.AddEntry("OEBPS/content.opf",
                """<?xml version="1.0" encoding="utf-8"?><package xmlns="http://www.idpf.org/2007/opf" version="3.0"><metadata/><manifest/><spine/></package>"""u8);
            for (int i = 1; i <= chapters; i++)
            {
                using XmlZipXmlPartWriter ch = writer.OpenXmlWriter($"OEBPS/chapter{i}.xhtml");
                ch.XmlDeclaration();
                ch.StartElement("html");
                ch.StartElement("body");
                ch.StartElement("p");
                ch.Text($"Chapter {i} synthetic EPUB content.");
                ch.EndElement();
                ch.EndElement();
                ch.EndElement();
                ch.Complete();
            }
            writer.Finish();
        }
        return ms.ToArray();
    }
}
