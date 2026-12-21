using System.Text;
using System.Text.Xml.CodeLists;
using Xunit;

namespace SystemTextXml.CodeLists.Tests;

public sealed class CodeListsTests
{
    private const string CurrencyGenericode = """
        <?xml version="1.0" encoding="UTF-8"?>
        <gc:CodeList xmlns:gc="http://docs.oasis-open.org/codelist/ns/genericode/1.0/"
                     xmlns:ext="urn:test:ext">
          <Annotation>
            <Description>Synthetic ISO-like currency table for testing.</Description>
          </Annotation>
          <ext:CustomHeader><CodeList>ignore me</CodeList></ext:CustomHeader>
          <Identification>
            <ShortName>CurrencyCode</ShortName>
            <LongName>Synthetic Currency Code List</LongName>
            <Version>2026-1</Version>
            <CanonicalUri>urn:synthetic:codelist:currency</CanonicalUri>
            <CanonicalVersionUri>urn:synthetic:codelist:currency:2026-1</CanonicalVersionUri>
            <LocationUri>virtual://currency.gc</LocationUri>
          </Identification>
          <ColumnSet>
            <ext:ExtensionColumn><Column Id="fake"/></ext:ExtensionColumn>
            <Column Id="code" Use="required">
              <ShortName>Code</ShortName>
              <Data Type="normalizedString"/>
            </Column>
            <Column Id="name" Use="optional">
              <ShortName>Name</ShortName>
              <Data Type="string"/>
            </Column>
            <Column Id="numeric" Use="optional">
              <ShortName>Numeric</ShortName>
              <Data Type="string"/>
            </Column>
            <Key Id="codeKey">
              <ShortName>CodeKey</ShortName>
              <ColumnRef Ref="code"/>
            </Key>
            <Key Id="numericKey">
              <ColumnRef Ref="numeric"/>
            </Key>
          </ColumnSet>
          <SimpleCodeList>
            <ext:Metadata><Row><Value ColumnRef="code"><SimpleValue>BAD</SimpleValue></Value></Row></ext:Metadata>
            <Row>
              <Value ColumnRef="code"><SimpleValue>USD</SimpleValue></Value>
              <Value ColumnRef="name"><SimpleValue>US Dollar</SimpleValue></Value>
              <Value ColumnRef="numeric"><SimpleValue>840</SimpleValue></Value>
              <ext:RowNote><SimpleValue>ignored</SimpleValue></ext:RowNote>
            </Row>
            <Row>
              <Value ColumnRef="code"><SimpleValue>EUR</SimpleValue></Value>
              <Value ColumnRef="name"><SimpleValue>Euro €</SimpleValue></Value>
              <Value ColumnRef="numeric"><SimpleValue>978</SimpleValue></Value>
            </Row>
            <Row>
              <Value ColumnRef="code"><SimpleValue>€UR</SimpleValue></Value>
              <Value ColumnRef="name"><SimpleValue>Unicode Euro Key</SimpleValue></Value>
              <Value ColumnRef="numeric"><SimpleValue>999</SimpleValue></Value>
            </Row>
          </SimpleCodeList>
        </gc:CodeList>
        """;

    private const string PaymentMeansGenericode = """
        <gc:CodeList xmlns:gc="http://docs.oasis-open.org/codelist/ns/genericode/1.0/">
          <Identification>
            <ShortName>PaymentMeans</ShortName>
          </Identification>
          <ColumnSet>
            <Column Id="code" Use="required"><ShortName>Code</ShortName><Data Type="token"/></Column>
            <Column Id="label" Use="optional"><ShortName>Label</ShortName><Data Type="string"/></Column>
            <Key Id="pk"><ColumnRef Ref="code"/></Key>
          </ColumnSet>
          <SimpleCodeList>
            <Row><Value ColumnRef="code"><SimpleValue>30</SimpleValue></Value><Value ColumnRef="label"><SimpleValue>Credit transfer</SimpleValue></Value></Row>
            <Row><Value ColumnRef="code"><SimpleValue>42</SimpleValue></Value><Value ColumnRef="label"><SimpleValue>Payment to bank account</SimpleValue></Value></Row>
            <Row><Value ColumnRef="code"><SimpleValue>58</SimpleValue></Value><Value ColumnRef="label"><SimpleValue>SEPA credit transfer</SimpleValue></Value></Row>
          </SimpleCodeList>
        </gc:CodeList>
        """;

    private const string CountryGenericode = """
        <gc:CodeList xmlns:gc="http://docs.oasis-open.org/codelist/ns/genericode/1.0/">
          <Identification><ShortName>CountryCode</ShortName></Identification>
          <ColumnSet>
            <Column Id="code" Use="required"><ShortName>Code</ShortName></Column>
            <Key Id="pk"><ColumnRef Ref="code"/></Key>
          </ColumnSet>
          <SimpleCodeList>
            <Row><Value ColumnRef="code"><SimpleValue>US</SimpleValue></Value></Row>
            <Row><Value ColumnRef="code"><SimpleValue>DE</SimpleValue></Value></Row>
          </SimpleCodeList>
        </gc:CodeList>
        """;

    [Fact]
    public void GenericodeReader_parses_stream_and_skips_extensions_without_truncating()
    {
        byte[] bytes = Encoding.UTF8.GetBytes(CurrencyGenericode);
        using var stream = new MemoryStream(bytes, writable: false);

        CodeListTable table = GenericodeReader.Read(stream);

        Assert.Equal("CurrencyCode", table.Identification.ShortName);
        Assert.Equal("2026-1", table.Identification.Version);
        Assert.Equal(3, table.Columns.Count);
        Assert.Equal(3, table.RowCount);
        Assert.Equal("code", table.PrimaryKeyColumnId);
        Assert.False(table.ContainsCode("BAD"));
        Assert.True(table.ContainsCode("USD"));
        Assert.True(table.ContainsCode("EUR"));
        Assert.True(table.ContainsCode("€UR"));
        Assert.True(table.ContainsCodeInColumn("numeric", "978"));
        Assert.True(table.TryGetRow("EUR", out CodeListRow? row));
        Assert.NotNull(row);
        Assert.True(row.TryGetValue("name", out string? name));
        Assert.Equal("Euro €", name);
        Assert.True(row.TryGetValue("name"u8, out string? nameUtf8));
        Assert.Equal("Euro €", nameUtf8);
    }

    [Fact]
    public void CodeListTable_warm_span_and_utf8_lookups_allocate_zero_bytes()
    {
        CodeListTable table = GenericodeReader.Read(Encoding.UTF8.GetBytes(CurrencyGenericode));
        ReadOnlySpan<char> charHit = "EUR".AsSpan();
        ReadOnlySpan<char> charMiss = "ZZZ".AsSpan();
        ReadOnlySpan<char> unicodeCharHit = "€UR".AsSpan();
        ReadOnlySpan<byte> utf8Hit = "EUR"u8;
        ReadOnlySpan<byte> utf8Miss = "ZZZ"u8;
        ReadOnlySpan<byte> unicodeUtf8Hit = "€UR"u8;
        ReadOnlySpan<byte> invalidUtf8 = [0xFF, 0xFE, 0x80];
        ReadOnlySpan<byte> colUtf8 = "numeric"u8;
        ReadOnlySpan<byte> valUtf8 = "840"u8;

        // Warm up JIT paths
        for (int i = 0; i < 64; i++)
        {
            _ = table.ContainsCode(charHit);
            _ = table.ContainsCode(utf8Hit);
            _ = table.ContainsCode(unicodeCharHit);
            _ = table.ContainsCode(unicodeUtf8Hit);
            _ = table.TryGetRow(utf8Hit, out _);
            _ = table.TryGetRow(charHit, out _);
            _ = table.ContainsCodeInColumn(colUtf8, valUtf8);
            _ = table.ContainsCode(invalidUtf8);
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 500; i++)
        {
            Assert.True(table.ContainsCode(charHit));
            Assert.False(table.ContainsCode(charMiss));
            Assert.True(table.ContainsCode(unicodeCharHit));
            Assert.True(table.ContainsCode(utf8Hit));
            Assert.False(table.ContainsCode(utf8Miss));
            Assert.True(table.ContainsCode(unicodeUtf8Hit));
            Assert.False(table.ContainsCode(invalidUtf8));
            Assert.True(table.TryGetRow(utf8Hit, out CodeListRow? row));
            Assert.NotNull(row);
            Assert.True(table.TryGetRow(charHit, out _));
            Assert.True(table.ContainsCodeInColumn(colUtf8, valUtf8));
        }
        long after = GC.GetAllocatedBytesForCurrentThread();

        Assert.Equal(0, after - before);
    }

    [Fact]
    public void GenericodeReader_rejects_dtd_and_enforces_limits()
    {
        const string withDtd = "<!DOCTYPE gc [<!ENTITY x 'boom'>]><gc:CodeList xmlns:gc=\"http://docs.oasis-open.org/codelist/ns/genericode/1.0/\"/>";
        CodeListsException dtdEx = Assert.Throws<CodeListsException>(() => GenericodeReader.Read(withDtd));
        Assert.Equal(CodeListsFailureKind.DtdProhibited, dtdEx.FailureKind);

        CodeListsException rowEx = Assert.Throws<CodeListsException>(
            () => GenericodeReader.Read(CurrencyGenericode, new CodeListOptions { MaxRows = 2 }));
        Assert.Equal(CodeListsFailureKind.LimitExceeded, rowEx.FailureKind);

        CodeListsException colEx = Assert.Throws<CodeListsException>(
            () => GenericodeReader.Read(CurrencyGenericode, new CodeListOptions { MaxColumns = 2 }));
        Assert.Equal(CodeListsFailureKind.LimitExceeded, colEx.FailureKind);
    }

    [Fact]
    public void CvaValidator_validates_ubl24_invoice_with_xpath10_and_skips_extensions()
    {
        var tables = new Dictionary<string, CodeListTable>(StringComparer.Ordinal)
        {
            ["CurrencyCode.gc"] = GenericodeReader.Read(CurrencyGenericode),
            ["PaymentMeans.gc"] = GenericodeReader.Read(PaymentMeansGenericode),
            ["CountryCode.gc"] = GenericodeReader.Read(CountryGenericode),
        };

        const string cvaXml = """
            <cva:ContextValueAssociation
                xmlns:cva="http://docs.oasis-open.org/codelist/ns/ContextValueAssociation/1.0/"
                xmlns:inv="urn:oasis:names:specification:ubl:schema:xsd:Invoice-2"
                xmlns:cac="urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2"
                xmlns:cbc="urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2"
                xmlns:ext="urn:test:cva:ext">
              <Title>UBL 2.4 Synthetic CVA</Title>
              <ext:VendorNote><Context item="ignored" values="none"/></ext:VendorNote>
              <ValueLists>
                <ValueList xml:id="currency" uri="CurrencyCode.gc"/>
                <ValueList xml:id="paymeans" uri="PaymentMeans.gc"/>
                <ValueList xml:id="country" uri="CountryCode.gc"/>
                <ext:ExtraList/>
              </ValueLists>
              <Contexts>
                <ext:ExtraContext/>
                <Context item="cbc:DocumentCurrencyCode" values="currency" mark="error">
                  <Message>Invalid document currency.</Message>
                </Context>
                <Context scope="cac:InvoiceLine" item="cbc:LineExtensionAmount/@currencyID" values="currency"/>
                <Context item="cac:PaymentMeans/cbc:PaymentMeansCode" values="paymeans"/>
                <Context item="cac:AccountingSupplierParty/cac:Party/cac:PostalAddress/cac:Country/cbc:IdentificationCode" values="country"/>
              </Contexts>
            </cva:ContextValueAssociation>
            """;

        CvaCompiledDocument compiled = CvaCompiler.Compile(cvaXml, tables);
        Assert.Equal(CvaXPathVersion.XPath10, compiled.XPathVersion);
        Assert.Equal(4, compiled.Contexts.Count);

        var validator = new CvaValidator(compiled);

        const string validUbl = """
            <inv:Invoice xmlns:inv="urn:oasis:names:specification:ubl:schema:xsd:Invoice-2"
                         xmlns:cac="urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2"
                         xmlns:cbc="urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2">
              <cbc:DocumentCurrencyCode>EUR</cbc:DocumentCurrencyCode>
              <cac:AccountingSupplierParty>
                <cac:Party><cac:PostalAddress><cac:Country><cbc:IdentificationCode>DE</cbc:IdentificationCode></cac:Country></cac:PostalAddress></cac:Party>
              </cac:AccountingSupplierParty>
              <cac:PaymentMeans><cbc:PaymentMeansCode>58</cbc:PaymentMeansCode></cac:PaymentMeans>
              <cac:InvoiceLine><cbc:LineExtensionAmount currencyID="EUR">100.00</cbc:LineExtensionAmount></cac:InvoiceLine>
            </inv:Invoice>
            """;

        CvaValidationResult ok = validator.Validate(validUbl);
        Assert.True(ok.IsValid);
        Assert.Equal(4, ok.NodesChecked);

        const string badUbl = """
            <inv:Invoice xmlns:inv="urn:oasis:names:specification:ubl:schema:xsd:Invoice-2"
                         xmlns:cac="urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2"
                         xmlns:cbc="urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2">
              <cbc:DocumentCurrencyCode>XYZ</cbc:DocumentCurrencyCode>
              <cac:AccountingSupplierParty>
                <cac:Party><cac:PostalAddress><cac:Country><cbc:IdentificationCode>US</cbc:IdentificationCode></cac:Country></cac:PostalAddress></cac:Party>
              </cac:AccountingSupplierParty>
              <cac:PaymentMeans><cbc:PaymentMeansCode>99</cbc:PaymentMeansCode></cac:PaymentMeans>
              <cac:InvoiceLine><cbc:LineExtensionAmount currencyID="USD">50.00</cbc:LineExtensionAmount></cac:InvoiceLine>
            </inv:Invoice>
            """;

        CvaValidationResult bad = validator.Validate(badUbl);
        Assert.False(bad.IsValid);
        Assert.Equal(2, bad.Violations.Count);
        Assert.Equal("XYZ", bad.Violations[0].CodeValue);
        Assert.Equal("Invalid document currency.", bad.Violations[0].Message);
        Assert.Equal("error", bad.Violations[0].Mark);
        Assert.Equal("99", bad.Violations[1].CodeValue);
    }

    [Fact]
    public void CvaValidator_validates_cii_and_niem_with_xpath20_and_refuses_xslt_and_dtd()
    {
        var tables = new Dictionary<string, CodeListTable>(StringComparer.Ordinal)
        {
            ["CurrencyCode.gc"] = GenericodeReader.Read(CurrencyGenericode),
            ["CountryCode.gc"] = GenericodeReader.Read(CountryGenericode),
        };

        const string cvaXPath2 = """
            <cva:ContextValueAssociation
                xmlns:cva="http://docs.oasis-open.org/codelist/ns/ContextValueAssociation/1.0/"
                xmlns:rsm="urn:un:unece:uncefact:data:standard:CrossIndustryInvoice:100"
                xmlns:ram="urn:un:unece:uncefact:data:standard:ReusableAggregateBusinessInformationEntity:100"
                queryBinding="xpath2">
              <ValueLists>
                <ValueList xml:id="currency" uri="CurrencyCode.gc"/>
                <ValueList xml:id="country" uri="CountryCode.gc"/>
              </ValueLists>
              <Contexts>
                <Context item="ram:InvoiceCurrencyCode[matches(., '^[A-Z]{3}$')]" values="currency"/>
                <Context item="ram:CountryID" values="country"/>
              </Contexts>
            </cva:ContextValueAssociation>
            """;

        CvaCompiledDocument compiled = CvaCompiler.Compile(cvaXPath2, tables);
        Assert.Equal(CvaXPathVersion.XPath20, compiled.XPathVersion);

        var validator = new CvaValidator(compiled);
        const string ciiDoc = """
            <rsm:CrossIndustryInvoice
                xmlns:rsm="urn:un:unece:uncefact:data:standard:CrossIndustryInvoice:100"
                xmlns:ram="urn:un:unece:uncefact:data:standard:ReusableAggregateBusinessInformationEntity:100">
              <rsm:SupplyChainTradeTransaction>
                <ram:ApplicableHeaderTradeSettlement>
                  <ram:InvoiceCurrencyCode>ZZZ</ram:InvoiceCurrencyCode>
                </ram:ApplicableHeaderTradeSettlement>
                <ram:ApplicableHeaderTradeAgreement>
                  <ram:SellerTradeParty><ram:PostalTradeAddress><ram:CountryID>DE</ram:CountryID></ram:PostalTradeAddress></ram:SellerTradeParty>
                </ram:ApplicableHeaderTradeAgreement>
              </rsm:SupplyChainTradeTransaction>
            </rsm:CrossIndustryInvoice>
            """;

        CvaValidationResult result = validator.Validate(ciiDoc);
        Assert.False(result.IsValid);
        Assert.Single(result.Violations);
        Assert.Equal("ZZZ", result.Violations[0].CodeValue);

        // Fail-closed XSLT binding rejection
        const string xsltCva = """
            <cva:ContextValueAssociation xmlns:cva="http://docs.oasis-open.org/codelist/ns/ContextValueAssociation/1.0/" queryBinding="xslt2">
              <ValueLists/><Contexts/>
            </cva:ContextValueAssociation>
            """;
        CodeListsException xsltEx = Assert.Throws<CodeListsException>(() => CvaCompiler.Compile(xsltCva, tables));
        Assert.Equal(CodeListsFailureKind.UnsupportedFeature, xsltEx.FailureKind);

        // DTD refusal in CVA
        const string dtdCva = "<!DOCTYPE cva [<!ENTITY e 'x'>]><cva:ContextValueAssociation xmlns:cva=\"http://docs.oasis-open.org/codelist/ns/ContextValueAssociation/1.0/\"/>";
        CodeListsException dtdEx = Assert.Throws<CodeListsException>(() => CvaCompiler.Compile(dtdCva, tables));
        Assert.Equal(CodeListsFailureKind.DtdProhibited, dtdEx.FailureKind);

        // DTD refusal in validated XML instance
        CodeListsException instDtdEx = Assert.Throws<CodeListsException>(
            () => validator.Validate("<!DOCTYPE inv [<!ENTITY e 'x'>]><inv/>"));
        Assert.Equal(CodeListsFailureKind.DtdProhibited, instDtdEx.FailureKind);

        // Cyclic Include rejection
        const string includeCva = """
            <cva:ContextValueAssociation xmlns:cva="http://docs.oasis-open.org/codelist/ns/ContextValueAssociation/1.0/">
              <Include uri="self.cva"/>
              <ValueLists/><Contexts/>
            </cva:ContextValueAssociation>
            """;
        byte[] selfBytes = Encoding.UTF8.GetBytes(includeCva);
        CodeListsException cycleEx = Assert.Throws<CodeListsException>(
            () => CvaCompiler.Compile(selfBytes, tables, new CvaOptions { IncludeResolver = u => string.Equals(u, "self.cva", StringComparison.Ordinal) ? (ReadOnlyMemory<byte>?)selfBytes : null }));
        Assert.Equal(CodeListsFailureKind.CompilationError, cycleEx.FailureKind);
    }

    [Fact]
    public void CodeLists_rejects_unindexed_key_duplicate_valuelist_out_of_order_rows_and_duplicate_values()
    {
        CodeListTable currencies = GenericodeReader.Read(CurrencyGenericode);
        var tables = new Dictionary<string, CodeListTable>(StringComparer.Ordinal) { ["cur.gc"] = currencies };

        // Non-<Key> column ('name') referenced as CVA ValueList key must fail closed at compile time.
        const string badKeyCva = """
            <cva:ContextValueAssociation xmlns:cva="http://docs.oasis-open.org/codelist/ns/ContextValueAssociation/1.0/" xmlns:cbc="urn:ubl:cbc">
              <ValueLists><ValueList xml:id="cur" uri="cur.gc" key="name"/></ValueLists>
              <Contexts><Context item="cbc:CurrencyCode" values="cur"/></Contexts>
            </cva:ContextValueAssociation>
            """;
        Assert.Equal(CodeListsFailureKind.CompilationError, Assert.Throws<CodeListsException>(() => CvaCompiler.Compile(badKeyCva, tables)).FailureKind);

        // Duplicate ValueList xml:id rejected.
        const string dupListCva = """
            <cva:ContextValueAssociation xmlns:cva="http://docs.oasis-open.org/codelist/ns/ContextValueAssociation/1.0/" xmlns:cbc="urn:ubl:cbc">
              <ValueLists>
                <ValueList xml:id="cur" uri="cur.gc"/>
                <ValueList xml:id="cur" uri="cur.gc"/>
              </ValueLists>
              <Contexts/>
            </cva:ContextValueAssociation>
            """;
        Assert.Equal(CodeListsFailureKind.CompilationError, Assert.Throws<CodeListsException>(() => CvaCompiler.Compile(dupListCva, tables)).FailureKind);

        // Union item expression normalization across both branches.
        const string unionCva = """
            <cva:ContextValueAssociation xmlns:cva="http://docs.oasis-open.org/codelist/ns/ContextValueAssociation/1.0/" xmlns:cbc="urn:ubl:cbc">
              <ValueLists><ValueList xml:id="cur" uri="cur.gc"/></ValueLists>
              <Contexts><Context item="cbc:PrimaryCurrency | cbc:SecondaryCurrency" values="cur"/></Contexts>
            </cva:ContextValueAssociation>
            """;
        var unionValidator = new CvaValidator(CvaCompiler.Compile(unionCva, tables));
        CvaValidationResult unionRes = unionValidator.Validate("<r xmlns:cbc=\"urn:ubl:cbc\"><cbc:PrimaryCurrency>EUR</cbc:PrimaryCurrency><cbc:SecondaryCurrency>BAD</cbc:SecondaryCurrency></r>");
        Assert.False(unionRes.IsValid);
        Assert.Equal(2, unionRes.NodesChecked);
        Assert.Single(unionRes.Violations);
        Assert.Equal("BAD", unionRes.Violations[0].CodeValue);

        // Out-of-order SimpleCodeList before ColumnSet rejected.
        const string outOfOrderGc = """
            <gc:CodeList xmlns:gc="http://docs.oasis-open.org/codelist/ns/genericode/1.0/">
              <SimpleCodeList><Row><Value ColumnRef="code"><SimpleValue>USD</SimpleValue></Value></Row></SimpleCodeList>
              <ColumnSet><Column Id="code" Use="required"><ShortName>Code</ShortName></Column></ColumnSet>
            </gc:CodeList>
            """;
        Assert.Equal(CodeListsFailureKind.InvalidDocument, Assert.Throws<CodeListsException>(() => GenericodeReader.Read(outOfOrderGc)).FailureKind);

        // Duplicate Value ColumnRef within one Row rejected.
        const string dupValGc = """
            <gc:CodeList xmlns:gc="http://docs.oasis-open.org/codelist/ns/genericode/1.0/">
              <ColumnSet><Column Id="code" Use="required"><ShortName>Code</ShortName></Column></ColumnSet>
              <SimpleCodeList>
                <Row>
                  <Value ColumnRef="code"><SimpleValue>USD</SimpleValue></Value>
                  <Value ColumnRef="code"><SimpleValue>EUR</SimpleValue></Value>
                </Row>
              </SimpleCodeList>
            </gc:CodeList>
            """;
        Assert.Equal(CodeListsFailureKind.InvalidDocument, Assert.Throws<CodeListsException>(() => GenericodeReader.Read(dupValGc)).FailureKind);

        // MaxBytes == long.MaxValue does not overflow in Stream overload.
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(CurrencyGenericode));
        Assert.Equal(3, GenericodeReader.Read(stream, new CodeListOptions { MaxBytes = long.MaxValue }).RowCount);
    }

    [Fact]
    public void GenericodeReader_ReadStream_EnforcesExactMaxBytesBoundary()
    {
        byte[] payload = Encoding.UTF8.GetBytes(CurrencyGenericode);

        using (var exactSeekable = new MemoryStream(payload))
            Assert.Equal(3, GenericodeReader.Read(exactSeekable, new CodeListOptions { MaxBytes = payload.Length }).RowCount);

        using (var overSeekable = new MemoryStream(payload))
            Assert.Equal(CodeListsFailureKind.LimitExceeded, Assert.Throws<CodeListsException>(() => GenericodeReader.Read(overSeekable, new CodeListOptions { MaxBytes = payload.Length - 1 })).FailureKind);

        using (var exactNonSeekable = new NonSeekableReadStream(payload))
            Assert.Equal(3, GenericodeReader.Read(exactNonSeekable, new CodeListOptions { MaxBytes = payload.Length }).RowCount);

        using (var overNonSeekable = new NonSeekableReadStream(payload))
            Assert.Equal(CodeListsFailureKind.LimitExceeded, Assert.Throws<CodeListsException>(() => GenericodeReader.Read(overNonSeekable, new CodeListOptions { MaxBytes = payload.Length - 1 })).FailureKind);
    }

    private sealed class NonSeekableReadStream(byte[] data) : Stream
    {
        private int _pos;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _pos; set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override int Read(Span<byte> buffer)
        {
            int n = Math.Min(buffer.Length, data.Length - _pos);
            data.AsSpan(_pos, n).CopyTo(buffer);
            _pos += n;
            return n;
        }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
