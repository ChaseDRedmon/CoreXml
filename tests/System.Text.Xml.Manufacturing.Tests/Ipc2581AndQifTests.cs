using System.Text;
using System.Text.Xml.Manufacturing;
using Xunit;

namespace SystemTextXml.Manufacturing.Tests;

public sealed class Ipc2581AndQifTests
{
    private sealed class TrickleStream(byte[] data, int maxChunkSize) : Stream
    {
        private int _pos;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_pos >= data.Length)
                return 0;
            int take = Math.Min(Math.Min(count, maxChunkSize), data.Length - _pos);
            Buffer.BlockCopy(data, _pos, buffer, offset, take);
            _pos += take;
            return take;
        }
    }

    [Fact]
    public void Ipc2581Reader_parses_rev_b_and_rev_c_with_extension_skip_and_tiny_trickle_reads()
    {
        const string revCXml = """
            <IPC-2581 revision="C">
              <Content><Bom>
                <BomItem OEMDesignNumberRef="PN-1" description="Resistor" quantity="10" category="PASSIVE">
                  <VendorExtension><Nested>ignored</Nested></VendorExtension>
                  <RefDes name="R1"/><RefDes name="R2"/>
                </BomItem>
                <BomItem OEMDesignNumberRef="PN-2" quantity="2.5" category="IC"><RefDes name="U1"/></BomItem>
              </Bom></Content>
              <Ecad>
                <CadHeader/>
                <CadData>
                  <Layer name="NON_STACKUP_LAYER" layerFunction="OTHER"/>
                  <Step name="PCB">
                    <Stackup>
                      <Layer name="TOP" layerFunction="CONDUCTOR" side="TOP" polarity="POSITIVE">
                        <Spec thickness="0.035"/>
                      </Layer>
                      <Layer name="CORE" layerFunction="DIELCORE" side="INTERNAL" polarity="POSITIVE">
                        <Spec thickness="1.20"/>
                      </Layer>
                    </Stackup>
                    <LogicalNet name="GND">
                      <UnknownNetChild/>
                      <PinRef componentRef="R1" pin="1"/><PinRef componentRef="U1" pin="4"/>
                    </LogicalNet>
                    <DfxMeasurementList>
                      <DfxMeasurement id="DFX-1" severity="ERROR" category="SPACING" measurementMode="EXACT">
                        <DfxQuery name="minTrace"/>
                      </DfxMeasurement>
                      <DfxMeasurement id="DFX-2" severity="WARNING" category="DRILL"/>
                    </DfxMeasurementList>
                  </Step>
                </CadData>
              </Ecad>
            </IPC-2581>
            """;

        byte[] bytes = Encoding.UTF8.GetBytes(revCXml);
        var layers = new List<Ipc2581StackupLayer>();
        var bomItems = new List<Ipc2581BomItem>();
        var nets = new List<Ipc2581Net>();
        var dfx = new List<Ipc2581DfxMeasurement>();

        // Trickle 3 bytes per Read() to verify split-token sliding-buffer handling!
        using var trickle = new TrickleStream(bytes, maxChunkSize: 3);
        Ipc2581Summary summary = Ipc2581Reader.Read(trickle, new Ipc2581ReaderOptions
        {
            OnBomItem = bomItems.Add,
            OnStackupLayer = layers.Add,
            OnNet = nets.Add,
            OnDfxMeasurement = dfx.Add,
        });

        Assert.Equal(Ipc2581Revision.RevC, summary.Revision);
        Assert.Equal(bytes.Length, summary.TotalBytesRead);
        Assert.Equal(2, summary.BomItemCount);
        Assert.Equal(12.5m, summary.TotalBomQuantity);
        Assert.Equal(3, summary.RefDesCount);
        Assert.Equal(2, summary.StackupLayerCount);
        Assert.Equal(0.035m, layers[0].Thickness);
        Assert.Equal(1.20m, layers[1].Thickness);
        Assert.Equal(1, summary.LogicalNetCount);
        Assert.Equal(2, summary.PinRefCount);
        Assert.Equal(2, summary.DfxMeasurementCount);
        Assert.Equal(1, summary.DfxSeverityCounts["ERROR"]);
        Assert.Equal(1, summary.DfxSeverityCounts["WARNING"]);
        Assert.True(dfx[0].IsRevCEnhanced);
        Assert.False(dfx[1].IsRevCEnhanced);
        Assert.Equal(1, summary.RevCDfxEnhancedCount);
    }

    [Fact]
    public void Ipc2581Reader_caps_severity_buckets_catches_bom_overflow_and_rejects_nesting()
    {
        // Aggregate decimal overflow reports NumericPrecisionExceeded (not InvalidXml)
        const string maxDec = "79228162514264337593543950335";
        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes($"<IPC-2581 revision=\"B\"><Content><Bom><BomItem quantity=\"{maxDec}\"/><BomItem quantity=\"1\"/></Bom></Content></IPC-2581>")))
        {
            ManufacturingException ex = Assert.Throws<ManufacturingException>(() => Ipc2581Reader.Read(ms));
            Assert.Equal(ManufacturingFailureKind.NumericPrecisionExceeded, ex.FailureKind);
            Assert.Null(ex.InnerException);
        }

        // Nested <BomItem> rejected
        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes("<IPC-2581 revision=\"B\"><Content><Bom><BomItem quantity=\"1\"><BomItem quantity=\"2\"/></BomItem></Bom></Content></IPC-2581>")))
        {
            ManufacturingException ex = Assert.Throws<ManufacturingException>(() => Ipc2581Reader.Read(ms));
            Assert.Equal(ManufacturingFailureKind.InvalidXml, ex.FailureKind);
        }

        // >64 distinct severities capped with OTHER bucket (bounded heap)
        var sb = new StringBuilder("<IPC-2581 revision=\"C\"><Ecad><CadData><Step><DfxMeasurementList>");
        for (int i = 0; i < 80; i++)
            sb.Append(System.Globalization.CultureInfo.InvariantCulture, $"<DfxMeasurement id=\"d{i}\" severity=\"SEV_{i}\"/>");
        sb.Append("</DfxMeasurementList></Step></CadData></Ecad></IPC-2581>");
        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(sb.ToString())))
        {
            Ipc2581Summary sum = Ipc2581Reader.Read(ms);
            Assert.Equal(80, sum.DfxMeasurementCount);
            Assert.Equal(65, sum.DfxSeverityCounts.Count);
            Assert.Equal(16, sum.DfxSeverityCounts["OTHER"]);
        }
    }

    [Fact]
    public void Ipc2581Reader_rejects_duplicate_sections_missing_required_attrs_dtd_and_leaks_no_xml()
    {
        const string secret = "ITAR_SECRET_BOARD_SPEC_771";
        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes($"<IPC-2581 revision=\"B\"><Content><Bom/><Bom>{secret}</Bom></Content></IPC-2581>")))
        {
            ManufacturingException ex = Assert.Throws<ManufacturingException>(() => Ipc2581Reader.Read(ms));
            Assert.Equal(ManufacturingFailureKind.DuplicateElement, ex.FailureKind);
            Assert.DoesNotContain(secret, ex.Message, StringComparison.Ordinal);
            Assert.Null(ex.InnerException);
        }

        // Self-closing BomItem missing required quantity
        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes("<IPC-2581 revision=\"B\"><Content><Bom><BomItem OEMDesignNumberRef=\"X\"/></Bom></Content></IPC-2581>")))
        {
            ManufacturingException ex = Assert.Throws<ManufacturingException>(() => Ipc2581Reader.Read(ms));
            Assert.Equal(ManufacturingFailureKind.MissingRequiredContent, ex.FailureKind);
        }

        // DTD/XXE refused
        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes("<!DOCTYPE IPC-2581 [<!ENTITY x SYSTEM \"file:///etc/passwd\">]><IPC-2581 revision=\"C\"/>")))
        {
            ManufacturingException ex = Assert.Throws<ManufacturingException>(() => Ipc2581Reader.Read(ms));
            Assert.Equal(ManufacturingFailureKind.DtdProhibited, ex.FailureKind);
            Assert.DoesNotContain("/etc/passwd", ex.Message, StringComparison.Ordinal);
            Assert.Null(ex.InnerException);
        }
    }

    [Fact]
    public void QifDocumentReader_parses_qif_3_0_and_enforces_exact_decimals_and_privacy_safe_errors()
    {
        const string qifXml = """
            <QIFDocument xmlns="http://qifstandards.org/xsd/qif3" versionQIF="3.0.0">
              <QPId>550e8400-e29b-41d4-a716-446655440000</QPId>
              <Header>
                <Application>SyntheticCMM</Application>
                <UnknownHeaderExt><Data>skip</Data></UnknownHeaderExt>
                <Date>2025-07-01T12:30:00Z</Date>
              </Header>
              <FileUnits>
                <PrimaryUnits>
                  <UnitName>mm</UnitName>
                  <Factor>1.000000</Factor>
                </PrimaryUnits>
              </FileUnits>
              <Characteristics>
                <CharacteristicNominals>
                  <CharacteristicNominal id="c1">
                    <Name>HoleDiameter</Name>
                    <TargetValue>10.123456789012345678</TargetValue>
                    <PlusTolerance>0.005</PlusTolerance>
                    <MinusTolerance>0.005</MinusTolerance>
                  </CharacteristicNominal>
                </CharacteristicNominals>
              </Characteristics>
              <MeasurementsResults>
                <MeasurementResults>
                  <CharacteristicMeasurements>
                    <CharacteristicMeasurement id="m1">
                      <Name>HoleDiameter</Name>
                      <Value>10.123456789012345679</Value>
                      <Status>PASS</Status>
                    </CharacteristicMeasurement>
                    <CharacteristicMeasurement id="m2">
                      <Name>Flatness</Name>
                      <Value>0.091</Value>
                      <Status>FAIL</Status>
                    </CharacteristicMeasurement>
                  </CharacteristicMeasurements>
                </MeasurementResults>
              </MeasurementsResults>
            </QIFDocument>
            """;

        var seen = new List<QifCharacteristic>();
        using var trickle = new TrickleStream(Encoding.UTF8.GetBytes(qifXml), maxChunkSize: 5);
        QifDocumentSummary summary = QifDocumentReader.Read(trickle, new QifDocumentOptions { OnCharacteristic = seen.Add });

        Assert.Equal("3.0.0", summary.Version);
        Assert.Equal("550e8400-e29b-41d4-a716-446655440000", summary.QpId);
        Assert.Equal("SyntheticCMM", summary.Header!.Application);
        Assert.Single(summary.Units);
        Assert.Equal("mm", summary.Units[0].UnitName);
        Assert.Equal(3, summary.CharacteristicCount);
        Assert.Equal(1, summary.PassCount);
        Assert.Equal(1, summary.FailCount);
        Assert.Equal(10.123456789012345678m, seen[0].NominalValue);
        Assert.Equal(10.123456789012345679m, seen[1].MeasuredValue);

        // >28-digit decimal refused instead of silent rounding!
        const string overPrecision = "1.12345678901234567890123456789";
        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes($"<QIFDocument versionQIF=\"3.0.0\"><Characteristics><CharacteristicNominal id=\"c1\"><TargetValue>{overPrecision}</TargetValue></CharacteristicNominal></Characteristics></QIFDocument>")))
        {
            ManufacturingException ex = Assert.Throws<ManufacturingException>(() => QifDocumentReader.Read(ms));
            Assert.Equal(ManufacturingFailureKind.NumericPrecisionExceeded, ex.FailureKind);
            Assert.DoesNotContain(overPrecision, ex.Message, StringComparison.Ordinal);
            Assert.Null(ex.InnerException);
        }

        // Empty self-closing <TargetValue/>, <Factor/>, and <QPId/> rejected on EndElement!
        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes("<QIFDocument versionQIF=\"3.0.0\"><QPId/></QIFDocument>")))
        {
            ManufacturingException ex = Assert.Throws<ManufacturingException>(() => QifDocumentReader.Read(ms));
            Assert.Equal(ManufacturingFailureKind.InvalidValue, ex.FailureKind);
        }

        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes("<QIFDocument versionQIF=\"3.0.0\"><FileUnits><PrimaryUnits><UnitName>mm</UnitName><Factor/></PrimaryUnits></FileUnits></QIFDocument>")))
        {
            ManufacturingException ex = Assert.Throws<ManufacturingException>(() => QifDocumentReader.Read(ms));
            Assert.Equal(ManufacturingFailureKind.NumericPrecisionExceeded, ex.FailureKind);
        }

        // Nested characteristic rejected & nested <Value> inside <TargetValue> cannot bypass TargetValue validation
        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes("<QIFDocument versionQIF=\"3.0.0\"><Characteristics><CharacteristicNominals><CharacteristicNominal id=\"c1\"><CharacteristicNominal id=\"c2\"/></CharacteristicNominal></CharacteristicNominals></Characteristics></QIFDocument>")))
        {
            ManufacturingException ex = Assert.Throws<ManufacturingException>(() => QifDocumentReader.Read(ms));
            Assert.Equal(ManufacturingFailureKind.InvalidXml, ex.FailureKind);
        }

        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes("<QIFDocument versionQIF=\"3.0.0\"><Characteristics><CharacteristicNominals><CharacteristicNominal id=\"c1\"><TargetValue><Value>2</Value></TargetValue></CharacteristicNominal></CharacteristicNominals></Characteristics></QIFDocument>")))
        {
            ManufacturingException ex = Assert.Throws<ManufacturingException>(() => QifDocumentReader.Read(ms));
            Assert.Equal(ManufacturingFailureKind.NumericPrecisionExceeded, ex.FailureKind);
        }

        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes("<QIFDocument versionQIF=\"3.0.0\"><Characteristics><CharacteristicNominal id=\"c1\"><TargetValue/></CharacteristicNominal></Characteristics></QIFDocument>")))
        {
            ManufacturingException ex = Assert.Throws<ManufacturingException>(() => QifDocumentReader.Read(ms));
            Assert.Equal(ManufacturingFailureKind.NumericPrecisionExceeded, ex.FailureKind);
        }

        // DTD/XXE refused
        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes("<!DOCTYPE QIFDocument SYSTEM \"https://evil.example.invalid/qif.dtd\"><QIFDocument versionQIF=\"3.0.0\"/>")))
        {
            ManufacturingException ex = Assert.Throws<ManufacturingException>(() => QifDocumentReader.Read(ms));
            Assert.Equal(ManufacturingFailureKind.DtdProhibited, ex.FailureKind);
            Assert.DoesNotContain("evil.example", ex.Message, StringComparison.Ordinal);
            Assert.Null(ex.InnerException);
        }
    }

    [Fact]
    public void QifDocumentReader_header_date_uses_strict_xsd_parsing_and_preserves_offset()
    {
        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes("<QIFDocument versionQIF=\"3.0.0\"><Header><Date>2025-07-01T14:30:00.1234567+02:00</Date></Header></QIFDocument>")))
        {
            QifDocumentSummary sum = QifDocumentReader.Read(ms);
            Assert.Equal(new DateTimeOffset(2025, 7, 1, 14, 30, 0, TimeSpan.FromHours(2)).AddTicks(1234567), sum.Header!.CreationDate);
        }

        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes("<QIFDocument versionQIF=\"3.0.0\"><Header><Date> \t2025-07-01T12:30:00Z\r\n </Date></Header></QIFDocument>")))
        {
            QifDocumentSummary sum = QifDocumentReader.Read(ms);
            Assert.Equal(new DateTimeOffset(2025, 7, 1, 12, 30, 0, TimeSpan.Zero), sum.Header!.CreationDate);
        }

        foreach (string bad in new[]
        {
            "2024/01/02 12:00:00",
            "Jan 2, 2024",
            "2024-01-02 12:00:00",
            "2024-01-02 12:00:00Z",
            "02/01/2024",
            "Mon, 02 Jan 2024 12:00:00 GMT",
            "\u00A02025-07-01T12:30:00Z",
            "2025-07-01T12:30:00Z\u00A0",
            "2025-07-01T12:30:00+00:60",
            "2025-07-01T12:30:00+12:99",
            "2025-07-01T12:30:00+14:01",
        })
        {
            using var ms = new MemoryStream(Encoding.UTF8.GetBytes($"<QIFDocument versionQIF=\"3.0.0\"><Header><Date>{bad}</Date></Header></QIFDocument>"));
            ManufacturingException ex = Assert.Throws<ManufacturingException>(() => QifDocumentReader.Read(ms));
            Assert.Equal(ManufacturingFailureKind.InvalidValue, ex.FailureKind);
            Assert.Equal("MFG_QIF_INVALID_DATE", ex.FailureCode);
        }
    }
}
