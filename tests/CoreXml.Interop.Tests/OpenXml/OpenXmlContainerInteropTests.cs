using System.Text;
using CoreXml.Nodes;
using CoreXml.Packaging.Zip;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using NUnit.Framework;
using Shouldly;
using S = DocumentFormat.OpenXml.Spreadsheet;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace CoreXml.Interop.Tests.OpenXml;

public sealed class OpenXmlContainerInteropTests
{
    private const string WordMainCt = "application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml";
    private const string WordMainRel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument";
    private const string WordStylesCt = "application/vnd.openxmlformats-officedocument.wordprocessingml.styles+xml";
    private const string WordStylesRel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles";
    private const string XlMainCt = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml";
    private const string XlSheetCt = "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml";
    private const string XlSheetRel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet";

    [Test]
    public void Docx_CreatedByOpenXmlSdk_InspectedByCoreXmlOpc_AndRewrittenDocxValidatesZeroErrors()
    {
        // 1. Create a real .docx with paragraphs, runs, table, header, and styles via DocumentFormat.OpenXml.
        using var sdkStream = new MemoryStream();
        using (WordprocessingDocument docx = WordprocessingDocument.Create(sdkStream, WordprocessingDocumentType.Document, autoSave: true))
        {
            MainDocumentPart main = docx.AddMainDocumentPart();
            main.Document = new W.Document(new W.Body(
                new W.Paragraph(new W.Run(new W.Text("Synthetic OpenXML Report"))),
                new W.Table(new W.TableRow(
                    new W.TableCell(new W.Paragraph(new W.Run(new W.Text("Metric")))),
                    new W.TableCell(new W.Paragraph(new W.Run(new W.Text("120.50"))))))));

            StyleDefinitionsPart styles = main.AddNewPart<StyleDefinitionsPart>();
            styles.Styles = new W.Styles(new W.Style { Type = W.StyleValues.Paragraph, StyleId = "Normal", Default = true });

            HeaderPart hdr = main.AddNewPart<HeaderPart>();
            hdr.Header = new W.Header(new W.Paragraph(new W.Run(new W.Text("Synthetic Header"))));
            docx.Save();
        }

        sdkStream.Position = 0;
        using (OpcPackageReader opc = OpcPackageReader.Open(sdkStream, leaveOpen: true))
        {
            opc.Parts.Contains("word/document.xml", StringComparer.Ordinal).ShouldBeTrue();
            opc.Parts.Contains("word/styles.xml", StringComparer.Ordinal).ShouldBeTrue();

            byte[] docXml = opc.ReadPartBytes("word/document.xml");
            XmlElementNode root = XmlElementNode.Parse(docXml);
            string allText = Encoding.UTF8.GetString(docXml);
            root.LocalName.ShouldBe("document");
            allText.ShouldContain("Synthetic OpenXML Report", Case.Sensitive);
            allText.ShouldContain("120.50", Case.Sensitive);
        }

        // 2. Write a .docx via CoreXml.Packaging.Zip.OpcPackageWriter + Utf8XmlWriter and validate with OpenXmlValidator.
        using var stxStream = new MemoryStream();
        using (OpcPackageWriter writer = OpcPackageWriter.Create(stxStream, leaveOpen: true))
        {
            writer.AddPackageRelationship("rId1", WordMainRel, "/word/document.xml");
            writer.AddPartRelationship("word/document.xml", "rId1", WordStylesRel, "styles.xml");

            using (XmlZipXmlPartWriter w = writer.OpenPartXmlWriter("word/document.xml", WordMainCt, new XmlWriterOptions { NamespaceMode = true, LexicalMode = true }))
            {
                w.XmlDeclaration(includeEncoding: true, standalone: true);
                w.StartElement("w:document");
                w.Attribute("xmlns:w", "http://schemas.openxmlformats.org/wordprocessingml/2006/main");
                w.StartElement("w:body");
                w.StartElement("w:p");
                w.StartElement("w:r");
                w.StartElement("w:t");
                w.Text("CoreXml Produced DOCX");
                w.EndElement();
                w.EndElement();
                w.EndElement();
                w.EndElement();
                w.EndElement();
                w.Complete();
            }

            using (XmlZipXmlPartWriter sw = writer.OpenPartXmlWriter("word/styles.xml", WordStylesCt, new XmlWriterOptions { NamespaceMode = true, LexicalMode = true }))
            {
                sw.XmlDeclaration(includeEncoding: true, standalone: true);
                sw.StartElement("w:styles");
                sw.Attribute("xmlns:w", "http://schemas.openxmlformats.org/wordprocessingml/2006/main");
                sw.EndElement();
                sw.Complete();
            }

            writer.Finish();
        }

        stxStream.Position = 0;
        using (WordprocessingDocument check = WordprocessingDocument.Open(stxStream, isEditable: false))
        {
            var validator = new OpenXmlValidator(FileFormatVersions.Office2019);
            var errors = validator.Validate(check).ToList();
            errors.ShouldBeEmpty(string.Join("; ", errors.Select(static e => $"{e.Path?.XPath}: {e.Description}")));
            check.MainDocumentPart!.Document!.Body!.InnerText.ShouldBe("CoreXml Produced DOCX");
        }
    }

    [Test]
    public void Xlsx_CreatedByOpenXmlSdk_InspectedByCoreXmlOpc_AndRewrittenXlsxValidatesZeroErrors()
    {
        // 1. Create a real multi-sheet .xlsx with shared strings, decimals, and formulas via DocumentFormat.OpenXml.
        using var sdkStream = new MemoryStream();
        using (SpreadsheetDocument xlsx = SpreadsheetDocument.Create(sdkStream, SpreadsheetDocumentType.Workbook, autoSave: true))
        {
            WorkbookPart wb = xlsx.AddWorkbookPart();
            wb.Workbook = new S.Workbook();

            SharedStringTablePart sst = wb.AddNewPart<SharedStringTablePart>();
            sst.SharedStringTable = new S.SharedStringTable(new S.SharedStringItem(new S.Text("Amount")));

            WorksheetPart ws1 = wb.AddNewPart<WorksheetPart>();
            ws1.Worksheet = new S.Worksheet(new S.SheetData(
                new S.Row(
                    new S.Cell { CellReference = "A1", DataType = S.CellValues.SharedString, CellValue = new S.CellValue("0") },
                    new S.Cell { CellReference = "B1", CellValue = new S.CellValue("125.50") },
                    new S.Cell { CellReference = "C1", CellFormula = new S.CellFormula("B1*2"), CellValue = new S.CellValue("251") })));

            WorksheetPart ws2 = wb.AddNewPart<WorksheetPart>();
            ws2.Worksheet = new S.Worksheet(new S.SheetData(
                new S.Row(new S.Cell { CellReference = "A1", DataType = S.CellValues.InlineString, InlineString = new S.InlineString(new S.Text("SheetTwo")) })));

            S.Sheets sheets = wb.Workbook.AppendChild(new S.Sheets());
            sheets.Append(new S.Sheet { Id = wb.GetIdOfPart(ws1), SheetId = 1, Name = "Summary" });
            sheets.Append(new S.Sheet { Id = wb.GetIdOfPart(ws2), SheetId = 2, Name = "Details" });
            wb.Workbook.Save();
        }

        sdkStream.Position = 0;
        using (OpcPackageReader opc = OpcPackageReader.Open(sdkStream, leaveOpen: true))
        {
            opc.Parts.Contains("xl/workbook.xml", StringComparer.Ordinal).ShouldBeTrue();
            opc.Parts.Contains("xl/worksheets/sheet1.xml", StringComparer.Ordinal).ShouldBeTrue();
            opc.Parts.Contains("xl/worksheets/sheet2.xml", StringComparer.Ordinal).ShouldBeTrue();

            string sheet1Xml = Encoding.UTF8.GetString(opc.ReadPartBytes("xl/worksheets/sheet1.xml"));
            sheet1Xml.ShouldContain("125.50", Case.Sensitive);
            sheet1Xml.ShouldContain("B1*2", Case.Sensitive);
        }

        // 2. Write a .xlsx via CoreXml.Packaging.Zip.OpcPackageWriter + Utf8XmlWriter and validate with OpenXmlValidator.
        using var stxStream = new MemoryStream();
        using (OpcPackageWriter writer = OpcPackageWriter.Create(stxStream, leaveOpen: true))
        {
            writer.AddPackageRelationship("rId1", WordMainRel, "/xl/workbook.xml");
            writer.AddPartRelationship("xl/workbook.xml", "rId1", XlSheetRel, "worksheets/sheet1.xml");

            using (XmlZipXmlPartWriter wb = writer.OpenPartXmlWriter("xl/workbook.xml", XlMainCt, new XmlWriterOptions { NamespaceMode = true, LexicalMode = true }))
            {
                wb.XmlDeclaration(includeEncoding: true, standalone: true);
                wb.StartElement("workbook");
                wb.Attribute("xmlns", "http://schemas.openxmlformats.org/spreadsheetml/2006/main");
                wb.Attribute("xmlns:r", "http://schemas.openxmlformats.org/officeDocument/2006/relationships");
                wb.StartElement("sheets");
                wb.StartElement("sheet");
                wb.Attribute("name", "Data");
                wb.Attribute("sheetId", "1");
                wb.Attribute("r:id", "rId1");
                wb.EndElement();
                wb.EndElement();
                wb.EndElement();
                wb.Complete();
            }

            using (XmlZipXmlPartWriter ws = writer.OpenPartXmlWriter("xl/worksheets/sheet1.xml", XlSheetCt, new XmlWriterOptions { NamespaceMode = true, LexicalMode = true }))
            {
                ws.XmlDeclaration(includeEncoding: true, standalone: true);
                ws.StartElement("worksheet");
                ws.Attribute("xmlns", "http://schemas.openxmlformats.org/spreadsheetml/2006/main");
                ws.StartElement("sheetData");
                ws.StartElement("row");
                ws.Attribute("r", "1");
                ws.StartElement("c");
                ws.Attribute("r", "A1");
                ws.StartElement("v");
                ws.Text("42.50");
                ws.EndElement();
                ws.EndElement();
                ws.EndElement();
                ws.EndElement();
                ws.EndElement();
                ws.Complete();
            }

            writer.Finish();
        }

        stxStream.Position = 0;
        using (SpreadsheetDocument check = SpreadsheetDocument.Open(stxStream, isEditable: false))
        {
            var validator = new OpenXmlValidator(FileFormatVersions.Office2019);
            var errors = validator.Validate(check).ToList();
            errors.ShouldBeEmpty(string.Join("; ", errors.Select(static e => $"{e.Path?.XPath}: {e.Description}")));
            WorksheetPart wsp = check.WorkbookPart!.WorksheetParts.Single();
            wsp.Worksheet!.Descendants<S.CellValue>().Single().Text.ShouldBe("42.50");
        }
    }
}
