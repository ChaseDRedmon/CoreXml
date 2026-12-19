using System.Buffers.Text;
using System.Globalization;
using System.IO.Compression;
using System.IO.Packaging;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Packaging.Zip;
using BclXml = System.Xml;
using ClosedXML.Excel;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using MiniExcelLibs;
using Sylvan.Data.Excel;
#if INCLUDE_EPPLUS
using OfficeOpenXml;
#endif

namespace SystemTextXml.Packaging.Zip.Benchmarks;

internal static class OfficeBenchAdapters
{
    private static readonly OpcPackageOptions s_largeReadOptions = new()
    {
        Limits = new XmlZipPackageLimits
        {
            MaxEntryBytes = 512L * 1024 * 1024,
            MaxTotalBytes = 1024L * 1024 * 1024,
        },
    };

    private static readonly BclXml.XmlReaderSettings s_bclXmlReaderSettings = new()
    {
        DtdProcessing = BclXml.DtdProcessing.Prohibit,
        IgnoreWhitespace = true,
    };

    private static readonly BclXml.XmlWriterSettings s_bclXmlWriterSettings = new()
    {
        Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
        CloseOutput = false,
        CheckCharacters = false,
    };

    // =========================================================================
    // READ ADAPTERS
    // =========================================================================

    public static ExpectedDigest ReadStxStreaming(byte[] xlsx)
    {
        using var ms = new MemoryStream(xlsx, writable: false);
        using OpcPackageReader opc = OpcPackageReader.Open(ms, s_largeReadOptions);
        string[] sharedStrings = ReadSharedStringsStx(opc);

        long rows = 0;
        double sum = 0.0;
        long strLenSum = 0;
        ulong fnv = 14695981039346656037UL;

        using XmlZipXmlPartReader partReader = opc.OpenPartXmlReader("xl/worksheets/sheet1.xml");
        bool inCell = false;
        bool isSharedString = false;
        bool inValue = false;

        while (true)
        {
            ReadOnlySpan<byte> chunk = partReader.GetBufferedChunk(out bool isFinal, out Utf8XmlReaderState state);
            if (chunk.IsEmpty && isFinal)
                break;

            var reader = new Utf8XmlReader(chunk, isFinal, state);
            while (reader.Read())
            {
                switch (reader.TokenType)
                {
                    case XmlTokenType.StartElement:
                        ReadOnlySpan<byte> local = reader.LocalNameSpan;
                        if (local.Length == 1)
                        {
                            if (local[0] == (byte)'c')
                            {
                                inCell = true;
                                isSharedString = false;
                            }
                            else if (local[0] == (byte)'v' && inCell)
                            {
                                inValue = true;
                            }
                        }
                        else if (local.SequenceEqual("row"u8))
                        {
                            rows++;
                        }
                        break;

                    case XmlTokenType.Attribute:
                        if (inCell && !inValue && reader.LocalNameSpan.Length == 1 && reader.LocalNameSpan[0] == (byte)'t')
                        {
                            isSharedString = reader.ValueSpan.SequenceEqual("s"u8);
                        }
                        break;

                    case XmlTokenType.Text:
                        if (inValue)
                        {
                            if (isSharedString)
                            {
                                if (Utf8Parser.TryParse(reader.ValueSpan, out int idx, out _))
                                {
                                    string s = sharedStrings[idx];
                                    strLenSum += s.Length;
                                    fnv = SyntheticOfficeGenerator.FnvAdd(fnv, s);
                                }
                            }
                            else if (Utf8Parser.TryParse(reader.ValueSpan, out double num, out _))
                            {
                                sum += num;
                            }
                        }
                        break;

                    case XmlTokenType.EndElement:
                        ReadOnlySpan<byte> endLocal = reader.LocalNameSpan;
                        if (endLocal.Length == 1)
                        {
                            if (endLocal[0] == (byte)'v') inValue = false;
                            else if (endLocal[0] == (byte)'c') inCell = false;
                        }
                        break;
                }
            }

            if (!partReader.AdvanceAndRefill(reader.BytesConsumed, reader.CurrentState))
                break;
        }

        return new ExpectedDigest(rows, sum, strLenSum, fnv);
    }

    private static string[] ReadSharedStringsStx(OpcPackageReader opc)
    {
        var list = new List<string>(256);
        using XmlZipXmlPartReader partReader = opc.OpenPartXmlReader("xl/sharedStrings.xml");
        bool inT = false;
        while (partReader.Read())
        {
            if (partReader.TokenType == XmlTokenType.StartElement && partReader.LocalNameEquals("t"u8))
                inT = true;
            else if (partReader.TokenType == XmlTokenType.Text && inT)
                list.Add(partReader.GetString());
            else if (partReader.TokenType == XmlTokenType.EndElement && partReader.LocalNameEquals("t"u8))
                inT = false;
        }
        return [.. list];
    }

    public static ExpectedDigest ReadBclPackage(byte[] xlsx)
    {
        using var ms = new MemoryStream(xlsx, writable: false);
        using Package pkg = Package.Open(ms, FileMode.Open, FileAccess.Read);
        PackagePart sstPart = pkg.GetPart(new Uri("/xl/sharedStrings.xml", UriKind.Relative));
        string[] sharedStrings = ReadSharedStringsBcl(sstPart.GetStream(FileMode.Open, FileAccess.Read));
        PackagePart wsPart = pkg.GetPart(new Uri("/xl/worksheets/sheet1.xml", UriKind.Relative));
        return ReadWorksheetBclXmlReader(wsPart.GetStream(FileMode.Open, FileAccess.Read), sharedStrings);
    }

    public static ExpectedDigest ReadBclZipArchive(byte[] xlsx)
    {
        using var ms = new MemoryStream(xlsx, writable: false);
        using var archive = new ZipArchive(ms, ZipArchiveMode.Read, leaveOpen: false);
        string[] sharedStrings = ReadSharedStringsBcl(archive.GetEntry("xl/sharedStrings.xml")!.Open());
        return ReadWorksheetBclXmlReader(archive.GetEntry("xl/worksheets/sheet1.xml")!.Open(), sharedStrings);
    }

    private static string[] ReadSharedStringsBcl(Stream stream)
    {
        using (stream)
        using (var xr = BclXml.XmlReader.Create(stream, s_bclXmlReaderSettings))
        {
            var list = new List<string>(256);
            while (xr.Read())
            {
                if (xr.NodeType == BclXml.XmlNodeType.Element && string.Equals(xr.LocalName, "t", StringComparison.Ordinal))
                    list.Add(xr.ReadElementContentAsString());
            }
            return [.. list];
        }
    }

    private static ExpectedDigest ReadWorksheetBclXmlReader(Stream stream, string[] sharedStrings)
    {
        using (stream)
        using (var xr = BclXml.XmlReader.Create(stream, s_bclXmlReaderSettings))
        {
            long rows = 0;
            double sum = 0.0;
            long strLenSum = 0;
            ulong fnv = 14695981039346656037UL;

            bool isShared = false;
            while (xr.Read())
            {
                if (xr.NodeType == BclXml.XmlNodeType.Element)
                {
                    string name = xr.LocalName;
                    if (string.Equals(name, "row", StringComparison.Ordinal))
                    {
                        rows++;
                    }
                    else if (string.Equals(name, "c", StringComparison.Ordinal))
                    {
                        isShared = string.Equals(xr.GetAttribute("t"), "s", StringComparison.Ordinal);
                    }
                    else if (string.Equals(name, "v", StringComparison.Ordinal))
                    {
                        string text = xr.ReadElementContentAsString();
                        if (isShared)
                        {
                            string s = sharedStrings[int.Parse(text, CultureInfo.InvariantCulture)];
                            strLenSum += s.Length;
                            fnv = SyntheticOfficeGenerator.FnvAdd(fnv, s);
                        }
                        else
                        {
                            sum += double.Parse(text, CultureInfo.InvariantCulture);
                        }
                    }
                }
            }

            return new ExpectedDigest(rows, sum, strLenSum, fnv);
        }
    }

    public static ExpectedDigest ReadOpenXmlSax(byte[] xlsx)
    {
        using var ms = new MemoryStream(xlsx, writable: false);
        using SpreadsheetDocument doc = SpreadsheetDocument.Open(ms, isEditable: false);
        WorkbookPart wb = doc.WorkbookPart!;
        string[] sharedStrings = ReadSharedStringsOpenXmlSax(wb.SharedStringTablePart!);
        WorksheetPart ws = wb.WorksheetParts.First();

        long rows = 0;
        double sum = 0.0;
        long strLenSum = 0;
        ulong fnv = 14695981039346656037UL;

        using OpenXmlReader reader = OpenXmlReader.Create(ws);
        bool isShared = false;
        while (reader.Read())
        {
            if (reader.ElementType == typeof(Row) && reader.IsStartElement)
            {
                rows++;
            }
            else if (reader.ElementType == typeof(Cell) && reader.IsStartElement)
            {
                isShared = false;
                foreach (OpenXmlAttribute attr in reader.Attributes)
                {
                    if (string.Equals(attr.LocalName, "t", StringComparison.Ordinal) && string.Equals(attr.Value, "s", StringComparison.Ordinal))
                    {
                        isShared = true;
                        break;
                    }
                }
            }
            else if (reader.ElementType == typeof(CellValue) && reader.IsStartElement)
            {
                string text = reader.GetText();
                if (isShared)
                {
                    string s = sharedStrings[int.Parse(text, CultureInfo.InvariantCulture)];
                    strLenSum += s.Length;
                    fnv = SyntheticOfficeGenerator.FnvAdd(fnv, s);
                }
                else
                {
                    sum += double.Parse(text, CultureInfo.InvariantCulture);
                }
            }
        }

        return new ExpectedDigest(rows, sum, strLenSum, fnv);
    }

    private static string[] ReadSharedStringsOpenXmlSax(SharedStringTablePart part)
    {
        var list = new List<string>(256);
        using OpenXmlReader reader = OpenXmlReader.Create(part);
        while (reader.Read())
        {
            if (reader.ElementType == typeof(Text) && reader.IsStartElement)
                list.Add(reader.GetText());
        }
        return [.. list];
    }

    public static ExpectedDigest ReadOpenXmlDom(byte[] xlsx)
    {
        using var ms = new MemoryStream(xlsx, writable: false);
        using SpreadsheetDocument doc = SpreadsheetDocument.Open(ms, isEditable: false);
        WorkbookPart wb = doc.WorkbookPart!;
        string[] sharedStrings = wb.SharedStringTablePart!.SharedStringTable!.Elements<SharedStringItem>()
            .Select(static si => si.InnerText).ToArray();
        SheetData sheetData = wb.WorksheetParts.First().Worksheet!.GetFirstChild<SheetData>()!;

        long rows = 0;
        double sum = 0.0;
        long strLenSum = 0;
        ulong fnv = 14695981039346656037UL;

        foreach (Row row in sheetData.Elements<Row>())
        {
            rows++;
            foreach (Cell cell in row.Elements<Cell>())
            {
                string text = cell.CellValue!.Text;
                if (cell.DataType?.Value == CellValues.SharedString)
                {
                    string s = sharedStrings[int.Parse(text, CultureInfo.InvariantCulture)];
                    strLenSum += s.Length;
                    fnv = SyntheticOfficeGenerator.FnvAdd(fnv, s);
                }
                else
                {
                    sum += double.Parse(text, CultureInfo.InvariantCulture);
                }
            }
        }

        return new ExpectedDigest(rows, sum, strLenSum, fnv);
    }

    public static ExpectedDigest ReadClosedXml(byte[] xlsx, int cols)
    {
        using var ms = new MemoryStream(xlsx, writable: false);
        using var wb = new XLWorkbook(ms);
        IXLWorksheet ws = wb.Worksheet(1);

        long rows = 0;
        double sum = 0.0;
        long strLenSum = 0;
        ulong fnv = 14695981039346656037UL;

        foreach (IXLRangeRow row in ws.RangeUsed()!.Rows())
        {
            rows++;
            for (int c = 1; c <= cols; c++)
            {
                IXLCell cell = row.Cell(c);
                if ((c & 1) == 1)
                {
                    sum += cell.GetDouble();
                }
                else
                {
                    string s = cell.GetString();
                    strLenSum += s.Length;
                    fnv = SyntheticOfficeGenerator.FnvAdd(fnv, s);
                }
            }
        }

        return new ExpectedDigest(rows, sum, strLenSum, fnv);
    }

    public static ExpectedDigest ReadMiniExcel(byte[] xlsx, int cols)
    {
        using var ms = new MemoryStream(xlsx, writable: false);
        long rows = 0;
        double sum = 0.0;
        long strLenSum = 0;
        ulong fnv = 14695981039346656037UL;

        foreach (IDictionary<string, object> row in ms.Query(useHeaderRow: false).Cast<IDictionary<string, object>>())
        {
            rows++;
            int c = 0;
            foreach (object val in row.Values)
            {
                if (c >= cols) break;
                if ((c & 1) == 0)
                {
                    sum += Convert.ToDouble(val, CultureInfo.InvariantCulture);
                }
                else
                {
                    string s = Convert.ToString(val, CultureInfo.InvariantCulture) ?? string.Empty;
                    strLenSum += s.Length;
                    fnv = SyntheticOfficeGenerator.FnvAdd(fnv, s);
                }
                c++;
            }
        }

        return new ExpectedDigest(rows, sum, strLenSum, fnv);
    }

    public static ExpectedDigest ReadSylvan(byte[] xlsx, int cols)
    {
        using var ms = new MemoryStream(xlsx, writable: false);
        using ExcelDataReader reader = ExcelDataReader.Create(ms, ExcelWorkbookType.ExcelXml, new ExcelDataReaderOptions { Schema = ExcelSchema.NoHeaders });

        long rows = 0;
        double sum = 0.0;
        long strLenSum = 0;
        ulong fnv = 14695981039346656037UL;

        while (reader.Read())
        {
            rows++;
            for (int c = 0; c < cols; c++)
            {
                if ((c & 1) == 0)
                {
                    sum += reader.GetDouble(c);
                }
                else
                {
                    string s = reader.GetString(c);
                    strLenSum += s.Length;
                    fnv = SyntheticOfficeGenerator.FnvAdd(fnv, s);
                }
            }
        }

        return new ExpectedDigest(rows, sum, strLenSum, fnv);
    }

#if INCLUDE_EPPLUS
    public static ExpectedDigest ReadEpplus(byte[] xlsx, int cols)
    {
        ExcelPackage.License.SetNonCommercialPersonal("System.Text.Xml Benchmark");
        using var ms = new MemoryStream(xlsx, writable: false);
        using var pkg = new ExcelPackage(ms);
        ExcelWorksheet ws = pkg.Workbook.Worksheets[0];
        int totalRows = ws.Dimension.End.Row;

        long rows = 0;
        double sum = 0.0;
        long strLenSum = 0;
        ulong fnv = 14695981039346656037UL;

        for (int r = 1; r <= totalRows; r++)
        {
            rows++;
            for (int c = 1; c <= cols; c++)
            {
                object? val = ws.Cells[r, c].Value;
                if ((c & 1) == 1)
                {
                    sum += Convert.ToDouble(val, CultureInfo.InvariantCulture);
                }
                else
                {
                    string s = Convert.ToString(val, CultureInfo.InvariantCulture) ?? string.Empty;
                    strLenSum += s.Length;
                    fnv = SyntheticOfficeGenerator.FnvAdd(fnv, s);
                }
            }
        }

        return new ExpectedDigest(rows, sum, strLenSum, fnv);
    }
#endif

    // =========================================================================
    // WRITE ADAPTERS
    // =========================================================================

    public static long WriteStxStreaming(XlsxSpec spec, CompressionLevel level)
    {
        using var ms = new MemoryStream();
        SyntheticOfficeGenerator.WriteXlsxToStream(ms, spec, level, out _);
        return ms.Length;
    }

    public static long WriteBclPackage(XlsxSpec spec, CompressionLevel level)
    {
        CompressionOption opt = level == CompressionLevel.NoCompression ? CompressionOption.NotCompressed : CompressionOption.Fast;
        using var ms = new MemoryStream();
        using (Package pkg = Package.Open(ms, FileMode.Create))
        {
            PackagePart wbPart = pkg.CreatePart(new Uri("/xl/workbook.xml", UriKind.Relative), SyntheticOfficeGenerator.WorkbookCt, opt);
            using (Stream s = wbPart.GetStream()) s.Write(SyntheticOfficeGenerator.BuildWorkbookXmlBytes());
            pkg.CreateRelationship(wbPart.Uri, TargetMode.Internal, SyntheticOfficeGenerator.OfficeDocRel, "rId1");

            PackagePart sstPart = pkg.CreatePart(new Uri("/xl/sharedStrings.xml", UriKind.Relative), SyntheticOfficeGenerator.SharedStringsCt, opt);
            using (Stream s = sstPart.GetStream()) s.Write(SyntheticOfficeGenerator.BuildSharedStringsXmlBytes());
            wbPart.CreateRelationship(sstPart.Uri, TargetMode.Internal, SyntheticOfficeGenerator.SharedStringsRel, "rId2");

            PackagePart stylesPart = pkg.CreatePart(new Uri("/xl/styles.xml", UriKind.Relative), SyntheticOfficeGenerator.StylesCt, opt);
            using (Stream s = stylesPart.GetStream()) s.Write(SyntheticOfficeGenerator.BuildStylesXmlBytes());
            wbPart.CreateRelationship(stylesPart.Uri, TargetMode.Internal, SyntheticOfficeGenerator.StylesRel, "rId3");

            PackagePart wsPart = pkg.CreatePart(new Uri("/xl/worksheets/sheet1.xml", UriKind.Relative), SyntheticOfficeGenerator.WorksheetCt, opt);
            using (Stream s = wsPart.GetStream()) WriteWorksheetBclXmlWriter(s, spec);
            wbPart.CreateRelationship(wsPart.Uri, TargetMode.Internal, SyntheticOfficeGenerator.WorksheetRel, "rId1");
        }
        return ms.Length;
    }

    public static long WriteBclZipArchive(XlsxSpec spec, CompressionLevel level)
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (Stream s = archive.CreateEntry("xl/workbook.xml", level).Open())
                s.Write(SyntheticOfficeGenerator.BuildWorkbookXmlBytes());
            using (Stream s = archive.CreateEntry("xl/sharedStrings.xml", level).Open())
                s.Write(SyntheticOfficeGenerator.BuildSharedStringsXmlBytes());
            using (Stream s = archive.CreateEntry("xl/styles.xml", level).Open())
                s.Write(SyntheticOfficeGenerator.BuildStylesXmlBytes());
            using (Stream s = archive.CreateEntry("xl/worksheets/sheet1.xml", level).Open())
                WriteWorksheetBclXmlWriter(s, spec);
        }
        return ms.Length;
    }

    private static void WriteWorksheetBclXmlWriter(Stream stream, XlsxSpec spec)
    {
        using var xw = BclXml.XmlWriter.Create(stream, s_bclXmlWriterSettings);
        xw.WriteStartDocument();
        xw.WriteStartElement("worksheet", SyntheticOfficeGenerator.MainNs);
        xw.WriteStartElement("sheetData");

        for (int r = 1; r <= spec.Rows; r++)
        {
            string rStr = r.ToString(CultureInfo.InvariantCulture);
            xw.WriteStartElement("row");
            xw.WriteAttributeString("r", rStr);
            for (int c = 0; c < spec.Cols; c++)
            {
                xw.WriteStartElement("c");
                xw.WriteAttributeString("r", SyntheticOfficeGenerator.ColumnLetters[c] + rStr);
                if ((c & 1) == 0)
                {
                    xw.WriteElementString("v", SyntheticOfficeGenerator.CellNumber(r, c).ToString("R", CultureInfo.InvariantCulture));
                }
                else
                {
                    xw.WriteAttributeString("t", "s");
                    xw.WriteElementString("v", SyntheticOfficeGenerator.CellStringIndex(r, c).ToString(CultureInfo.InvariantCulture));
                }
                xw.WriteEndElement();
            }
            xw.WriteEndElement();
        }

        xw.WriteEndElement();
        xw.WriteEndElement();
        xw.WriteEndDocument();
    }

    public static long WriteOpenXmlSax(XlsxSpec spec)
    {
        using var ms = new MemoryStream();
        using (SpreadsheetDocument doc = SpreadsheetDocument.Create(ms, SpreadsheetDocumentType.Workbook))
        {
            WorkbookPart wb = doc.AddWorkbookPart();
            wb.Workbook = new Workbook();
            SharedStringTablePart sst = wb.AddNewPart<SharedStringTablePart>();
            using (OpenXmlWriter sstWriter = OpenXmlWriter.Create(sst))
            {
                sstWriter.WriteStartElement(new SharedStringTable());
                foreach (string s in SyntheticOfficeGenerator.SharedStringPool)
                {
                    sstWriter.WriteStartElement(new SharedStringItem());
                    sstWriter.WriteElement(new Text(s));
                    sstWriter.WriteEndElement();
                }
                sstWriter.WriteEndElement();
            }

            WorksheetPart ws = wb.AddNewPart<WorksheetPart>();
            using (OpenXmlWriter w = OpenXmlWriter.Create(ws))
            {
                w.WriteStartElement(new Worksheet());
                w.WriteStartElement(new SheetData());
                var rowAttrs = new List<OpenXmlAttribute>(1);
                var cellAttrs = new List<OpenXmlAttribute>(2);
                for (int r = 1; r <= spec.Rows; r++)
                {
                    string rStr = r.ToString(CultureInfo.InvariantCulture);
                    rowAttrs.Clear();
                    rowAttrs.Add(new OpenXmlAttribute("r", string.Empty, rStr));
                    w.WriteStartElement(new Row(), rowAttrs);
                    for (int c = 0; c < spec.Cols; c++)
                    {
                        cellAttrs.Clear();
                        cellAttrs.Add(new OpenXmlAttribute("r", string.Empty, SyntheticOfficeGenerator.ColumnLetters[c] + rStr));
                        if ((c & 1) == 0)
                        {
                            w.WriteStartElement(new Cell(), cellAttrs);
                            w.WriteElement(new CellValue(SyntheticOfficeGenerator.CellNumber(r, c).ToString("R", CultureInfo.InvariantCulture)));
                            w.WriteEndElement();
                        }
                        else
                        {
                            cellAttrs.Add(new OpenXmlAttribute("t", string.Empty, "s"));
                            w.WriteStartElement(new Cell(), cellAttrs);
                            w.WriteElement(new CellValue(SyntheticOfficeGenerator.CellStringIndex(r, c).ToString(CultureInfo.InvariantCulture)));
                            w.WriteEndElement();
                        }
                    }
                    w.WriteEndElement();
                }
                w.WriteEndElement();
                w.WriteEndElement();
            }

            Sheets sheets = wb.Workbook.AppendChild(new Sheets());
            sheets.Append(new Sheet { Id = wb.GetIdOfPart(ws), SheetId = 1, Name = "Data" });
        }
        return ms.Length;
    }

    public static long WriteMiniExcel(XlsxSpec spec)
    {
        IEnumerable<Dictionary<string, object>> GenerateRows()
        {
            for (int r = 1; r <= spec.Rows; r++)
            {
                var d = new Dictionary<string, object>(spec.Cols, StringComparer.Ordinal);
                for (int c = 0; c < spec.Cols; c++)
                {
                    d[SyntheticOfficeGenerator.ColumnLetters[c]] = (c & 1) == 0
                        ? SyntheticOfficeGenerator.CellNumber(r, c)
                        : SyntheticOfficeGenerator.SharedStringPool[SyntheticOfficeGenerator.CellStringIndex(r, c)];
                }
                yield return d;
            }
        }

        using var ms = new MemoryStream();
        ms.SaveAs(GenerateRows(), printHeader: false);
        return ms.Length;
    }

    public static long WriteClosedXml(XlsxSpec spec)
    {
        using var ms = new MemoryStream();
        using var wb = new XLWorkbook();
        IXLWorksheet ws = wb.Worksheets.Add("Data");
        for (int r = 1; r <= spec.Rows; r++)
        {
            for (int c = 0; c < spec.Cols; c++)
            {
                if ((c & 1) == 0)
                    ws.Cell(r, c + 1).Value = SyntheticOfficeGenerator.CellNumber(r, c);
                else
                    ws.Cell(r, c + 1).Value = SyntheticOfficeGenerator.SharedStringPool[SyntheticOfficeGenerator.CellStringIndex(r, c)];
            }
        }
        wb.SaveAs(ms);
        return ms.Length;
    }
}
