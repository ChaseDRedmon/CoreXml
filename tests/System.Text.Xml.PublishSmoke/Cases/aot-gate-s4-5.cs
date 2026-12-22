using System.Text;
using System.Text.Xml.Manufacturing;
using System.Text.Xml.Packaging.Zip;
using System.Text.Xml.S1000D;

namespace SystemTextXml.PublishSmoke;

internal static partial class AotGateProgram
{
    private static void VerifyS4_5AerospaceAndManufacturing()
    {
        // 1. System.Text.Xml.S1000D: 5-digit Issue 5.0/6.0 identifiers, layered BREX, applicability, air-gapped CSDB, SVG sanitize
        DmcCode dmc = DmcParser.Parse("DMC-AEROX-A-29-10-00-00A-040A-A_00001-00_EN-US.XML");
        Require(dmc.HasExtendedIssueNumber, "S1000D AOT 5-digit DMC failed");
        PmcCode pmc = PmcParser.Parse("PMC-AEROX-U8025-PM001-01_00001-00_EN-US.XML");
        Require(pmc.HasExtendedIssueNumber, "S1000D AOT 5-digit PMC failed");
        IcnCode icn = IcnParser.Parse("ICN-AEROX-A-291000-0-U8025-00001-A-00001-01.SVG");
        Require(icn.HasExtendedIssueNumber, "S1000D AOT 5-digit ICN failed");

        using (var csdbStream = new MemoryStream())
        {
            using (XmlZipPackageWriter w = XmlZipPackageWriter.Create(csdbStream, leaveOpen: true))
            {
                w.AddEntry("DMC-AEROX-A-00-00-00-00A-022A-D_00001-00_EN-US.XML", Encoding.UTF8.GetBytes("""
                    <dmodule><identAndStatusSection><dmStatus/></identAndStatusSection><content>
                      <brex><contextRules><structureObjectRuleGroup>
                        <structureObjectRule><objectPath allowedObjectFlag="2">//description</objectPath></structureObjectRule>
                      </structureObjectRuleGroup></contextRules></brex>
                    </content></dmodule>
                    """));
                w.AddEntry("DMC-AEROX-A-29-10-00-00A-040A-A_00001-00_EN-US.XML", Encoding.UTF8.GetBytes("""
                    <dmodule><identAndStatusSection><dmStatus>
                      <brexDmRef><dmRef><dmRefIdent>
                        <dmCode modelIdentCode="AEROX" systemDiffCode="A" systemCode="00" subSystemCode="0" subSubSystemCode="0"
                                assyCode="00" disassyCode="00" disassyCodeVariant="A" infoCode="022" infoCodeVariant="A" itemLocationCode="D"/>
                      </dmRefIdent></dmRef></brexDmRef>
                    </dmStatus></identAndStatusSection><content><description/></content></dmodule>
                    """));
                w.AddEntry("ICN-AEROX-A-291000-0-U8025-00001-A-00001-01.SVG", Encoding.UTF8.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\"><script>x()</script></svg>"));
                w.Finish();
            }

            csdbStream.Position = 0;
            using CsdbPackageReader csdb = CsdbPackageReader.OpenZip(csdbStream);
            Require(csdb.ValidateBrex(dmc).IsValid, "S1000D AOT BREX failed");
            SanitizedIcnResult svg = csdb.ReadAndSanitizeSvgIcn("ICN-AEROX-A-291000-0-U8025-00001-A-00001-01.SVG");
            Require(svg.Report.StrippedElementCount == 1, "S1000D AOT SVG sanitize failed");
        }

        // 2. System.Text.Xml.Manufacturing: STEP-XML .stpxz, IPC-2581 Rev C, QIF 3.0
        using (var stpxz = new MemoryStream())
        {
            using (XmlZipPackageWriter w = XmlZipPackageWriter.Create(stpxz, leaveOpen: true))
            {
                w.AddEntry("model.stpx", Encoding.UTF8.GetBytes("<uos><product id=\"p1\"><parent ref=\"p2\"/></product><product id=\"p2\"/></uos>"));
                w.Finish();
            }
            stpxz.Position = 0;
            using StepXmlIndex idx = StepXmlReader.ReadStpxz(stpxz);
            Require(idx.EntityCount == 2 && idx.TraverseReferences("p1").NodesVisited == 2, "Manufacturing AOT STEP-XML failed");
        }

        using (var ipc = new MemoryStream(Encoding.UTF8.GetBytes("<IPC-2581 revision=\"C\"><Content><Bom><BomItem quantity=\"2\"><RefDes name=\"R1\"/></BomItem></Bom></Content><Ecad><CadData><Step><LogicalNet name=\"VCC\"><PinRef pin=\"1\"/></LogicalNet></Step></CadData></Ecad></IPC-2581>")))
        {
            Ipc2581Summary sum = Ipc2581Reader.Read(ipc);
            Require(sum.Revision == Ipc2581Revision.RevC && sum.BomItemCount == 1 && sum.LogicalNetCount == 1, "Manufacturing AOT IPC-2581 failed");
        }

        using (var qif = new MemoryStream(Encoding.UTF8.GetBytes("<QIFDocument versionQIF=\"3.0.0\"><QPId>550e8400-e29b-41d4-a716-446655440000</QPId><Characteristics><CharacteristicNominal id=\"c1\"><TargetValue>1.25</TargetValue></CharacteristicNominal></Characteristics></QIFDocument>")))
        {
            QifDocumentSummary sum = QifDocumentReader.Read(qif);
            Require(sum.CharacteristicCount == 1, "Manufacturing AOT QIF 3.0 failed");
        }

        Console.WriteLine("  OK System.Text.Xml.S1000D + System.Text.Xml.Manufacturing");
    }
}
