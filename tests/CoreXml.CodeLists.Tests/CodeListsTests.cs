using System.Text;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.CodeLists.Tests;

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

    [Test]
    public void GenericodeReader_parses_stream_and_skips_extensions_without_truncating()
    {
        byte[] bytes = Encoding.UTF8.GetBytes(CurrencyGenericode);
        using var stream = new MemoryStream(bytes, writable: false);

        CodeListTable table = GenericodeReader.Read(stream);

        table.Identification.ShortName.ShouldBe("CurrencyCode");
        table.Identification.Version.ShouldBe("2026-1");
        table.Columns.Count.ShouldBe(3);
        table.RowCount.ShouldBe(3);
        table.PrimaryKeyColumnId.ShouldBe("code");
        table.ContainsCode("BAD").ShouldBeFalse();
        table.ContainsCode("USD").ShouldBeTrue();
        table.ContainsCode("EUR").ShouldBeTrue();
        table.ContainsCode("€UR").ShouldBeTrue();
        table.ContainsCodeInColumn("numeric", "978").ShouldBeTrue();
        table.TryGetRow("EUR", out CodeListRow? row).ShouldBeTrue();
        row.ShouldNotBeNull();
        row.TryGetValue("name", out string? name).ShouldBeTrue();
        name.ShouldBe("Euro €");
        row.TryGetValue("name"u8, out string? nameUtf8).ShouldBeTrue();
        nameUtf8.ShouldBe("Euro €");
    }

    [Test]
    [NonParallelizable]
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

        long minAllocated = long.MaxValue;
        for (int attempt = 0; attempt < 3; attempt++)
        {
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
                table.ContainsCode(charHit).ShouldBeTrue();
                table.ContainsCode(charMiss).ShouldBeFalse();
                table.ContainsCode(unicodeCharHit).ShouldBeTrue();
                table.ContainsCode(utf8Hit).ShouldBeTrue();
                table.ContainsCode(utf8Miss).ShouldBeFalse();
                table.ContainsCode(unicodeUtf8Hit).ShouldBeTrue();
                table.ContainsCode(invalidUtf8).ShouldBeFalse();
                table.TryGetRow(utf8Hit, out CodeListRow? row).ShouldBeTrue();
                row.ShouldNotBeNull();
                table.TryGetRow(charHit, out _).ShouldBeTrue();
                table.ContainsCodeInColumn(colUtf8, valUtf8).ShouldBeTrue();
            }
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            if (allocated < minAllocated)
                minAllocated = allocated;
            if (minAllocated == 0)
                break;
        }

        minAllocated.ShouldBe(0);
    }

    [Test]
    public void GenericodeReader_rejects_dtd_and_enforces_limits()
    {
        const string withDtd = "<!DOCTYPE gc [<!ENTITY x 'boom'>]><gc:CodeList xmlns:gc=\"http://docs.oasis-open.org/codelist/ns/genericode/1.0/\"/>";
        CodeListsException dtdEx = ShouldlyTestExtensions.ShouldThrowExact<CodeListsException>(() => GenericodeReader.Read(withDtd));
        dtdEx.FailureKind.ShouldBe(CodeListsFailureKind.DtdProhibited);

        CodeListsException rowEx = ShouldlyTestExtensions.ShouldThrowExact<CodeListsException>(            () => GenericodeReader.Read(CurrencyGenericode, new CodeListOptions { MaxRows = 2 }));
        rowEx.FailureKind.ShouldBe(CodeListsFailureKind.LimitExceeded);

        CodeListsException colEx = ShouldlyTestExtensions.ShouldThrowExact<CodeListsException>(            () => GenericodeReader.Read(CurrencyGenericode, new CodeListOptions { MaxColumns = 2 }));
        colEx.FailureKind.ShouldBe(CodeListsFailureKind.LimitExceeded);
    }

    [Test]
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
        compiled.XPathVersion.ShouldBe(CvaXPathVersion.XPath10);
        compiled.Contexts.Count.ShouldBe(4);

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
        ok.IsValid.ShouldBeTrue();
        ok.NodesChecked.ShouldBe(4);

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
        bad.IsValid.ShouldBeFalse();
        bad.Violations.Count.ShouldBe(2);
        bad.Violations[0].CodeValue.ShouldBe("XYZ");
        bad.Violations[0].Message.ShouldBe("Invalid document currency.");
        bad.Violations[0].Mark.ShouldBe("error");
        bad.Violations[1].CodeValue.ShouldBe("99");
    }

    [Test]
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
        compiled.XPathVersion.ShouldBe(CvaXPathVersion.XPath20);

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
        result.IsValid.ShouldBeFalse();
        result.Violations.ShouldHaveSingleItem();
        result.Violations[0].CodeValue.ShouldBe("ZZZ");

        // Fail-closed XSLT binding rejection
        const string xsltCva = """
            <cva:ContextValueAssociation xmlns:cva="http://docs.oasis-open.org/codelist/ns/ContextValueAssociation/1.0/" queryBinding="xslt2">
              <ValueLists/><Contexts/>
            </cva:ContextValueAssociation>
            """;
        CodeListsException xsltEx = ShouldlyTestExtensions.ShouldThrowExact<CodeListsException>(() => CvaCompiler.Compile(xsltCva, tables));
        xsltEx.FailureKind.ShouldBe(CodeListsFailureKind.UnsupportedFeature);

        // DTD refusal in CVA
        const string dtdCva = "<!DOCTYPE cva [<!ENTITY e 'x'>]><cva:ContextValueAssociation xmlns:cva=\"http://docs.oasis-open.org/codelist/ns/ContextValueAssociation/1.0/\"/>";
        CodeListsException dtdEx = ShouldlyTestExtensions.ShouldThrowExact<CodeListsException>(() => CvaCompiler.Compile(dtdCva, tables));
        dtdEx.FailureKind.ShouldBe(CodeListsFailureKind.DtdProhibited);

        // DTD refusal in validated XML instance
        CodeListsException instDtdEx = ShouldlyTestExtensions.ShouldThrowExact<CodeListsException>(            () => validator.Validate("<!DOCTYPE inv [<!ENTITY e 'x'>]><inv/>"));
        instDtdEx.FailureKind.ShouldBe(CodeListsFailureKind.DtdProhibited);

        // Cyclic Include rejection
        const string includeCva = """
            <cva:ContextValueAssociation xmlns:cva="http://docs.oasis-open.org/codelist/ns/ContextValueAssociation/1.0/">
              <Include uri="self.cva"/>
              <ValueLists/><Contexts/>
            </cva:ContextValueAssociation>
            """;
        byte[] selfBytes = Encoding.UTF8.GetBytes(includeCva);
        CodeListsException cycleEx = ShouldlyTestExtensions.ShouldThrowExact<CodeListsException>(            () => CvaCompiler.Compile(selfBytes, tables, new CvaOptions { IncludeResolver = u => string.Equals(u, "self.cva", StringComparison.Ordinal) ? (ReadOnlyMemory<byte>?)selfBytes : null }));
        cycleEx.FailureKind.ShouldBe(CodeListsFailureKind.CompilationError);
    }

    [Test]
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
        ShouldlyTestExtensions.ShouldThrowExact<CodeListsException>(() => CvaCompiler.Compile(badKeyCva, tables)).FailureKind.ShouldBe(CodeListsFailureKind.CompilationError);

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
        ShouldlyTestExtensions.ShouldThrowExact<CodeListsException>(() => CvaCompiler.Compile(dupListCva, tables)).FailureKind.ShouldBe(CodeListsFailureKind.CompilationError);

        // Union item expression normalization across both branches.
        const string unionCva = """
            <cva:ContextValueAssociation xmlns:cva="http://docs.oasis-open.org/codelist/ns/ContextValueAssociation/1.0/" xmlns:cbc="urn:ubl:cbc">
              <ValueLists><ValueList xml:id="cur" uri="cur.gc"/></ValueLists>
              <Contexts><Context item="cbc:PrimaryCurrency | cbc:SecondaryCurrency" values="cur"/></Contexts>
            </cva:ContextValueAssociation>
            """;
        var unionValidator = new CvaValidator(CvaCompiler.Compile(unionCva, tables));
        CvaValidationResult unionRes = unionValidator.Validate("<r xmlns:cbc=\"urn:ubl:cbc\"><cbc:PrimaryCurrency>EUR</cbc:PrimaryCurrency><cbc:SecondaryCurrency>BAD</cbc:SecondaryCurrency></r>");
        unionRes.IsValid.ShouldBeFalse();
        unionRes.NodesChecked.ShouldBe(2);
        unionRes.Violations.ShouldHaveSingleItem();
        unionRes.Violations[0].CodeValue.ShouldBe("BAD");

        // Out-of-order SimpleCodeList before ColumnSet rejected.
        const string outOfOrderGc = """
            <gc:CodeList xmlns:gc="http://docs.oasis-open.org/codelist/ns/genericode/1.0/">
              <SimpleCodeList><Row><Value ColumnRef="code"><SimpleValue>USD</SimpleValue></Value></Row></SimpleCodeList>
              <ColumnSet><Column Id="code" Use="required"><ShortName>Code</ShortName></Column></ColumnSet>
            </gc:CodeList>
            """;
        ShouldlyTestExtensions.ShouldThrowExact<CodeListsException>(() => GenericodeReader.Read(outOfOrderGc)).FailureKind.ShouldBe(CodeListsFailureKind.InvalidDocument);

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
        ShouldlyTestExtensions.ShouldThrowExact<CodeListsException>(() => GenericodeReader.Read(dupValGc)).FailureKind.ShouldBe(CodeListsFailureKind.InvalidDocument);

        // MaxBytes == long.MaxValue does not overflow in Stream overload.
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(CurrencyGenericode));
        GenericodeReader.Read(stream, new CodeListOptions { MaxBytes = long.MaxValue }).RowCount.ShouldBe(3);
    }

    [Test]
    public void GenericodeReader_ReadStream_EnforcesExactMaxBytesBoundary()
    {
        byte[] payload = Encoding.UTF8.GetBytes(CurrencyGenericode);

        using (var exactSeekable = new MemoryStream(payload))
            GenericodeReader.Read(exactSeekable, new CodeListOptions { MaxBytes = payload.Length }).RowCount.ShouldBe(3);

        using (var overSeekable = new MemoryStream(payload))
            ShouldlyTestExtensions.ShouldThrowExact<CodeListsException>(() => GenericodeReader.Read(overSeekable, new CodeListOptions { MaxBytes = payload.Length - 1 })).FailureKind.ShouldBe(CodeListsFailureKind.LimitExceeded);

        using (var exactNonSeekable = new NonSeekableReadStream(payload))
            GenericodeReader.Read(exactNonSeekable, new CodeListOptions { MaxBytes = payload.Length }).RowCount.ShouldBe(3);

        using (var overNonSeekable = new NonSeekableReadStream(payload))
            ShouldlyTestExtensions.ShouldThrowExact<CodeListsException>(() => GenericodeReader.Read(overNonSeekable, new CodeListOptions { MaxBytes = payload.Length - 1 })).FailureKind.ShouldBe(CodeListsFailureKind.LimitExceeded);
    }

    [TestCase(0)]
    [TestCase(-1)]
    [TestCase(int.MinValue)]
    public void CvaOptions_RejectsNonPositiveMaxIncludedDocuments(int invalidLimit)
    {
        var tables = new Dictionary<string, CodeListTable>(StringComparer.Ordinal);
        const string emptyCva = """
            <cva:ContextValueAssociation xmlns:cva="http://docs.oasis-open.org/codelist/ns/ContextValueAssociation/1.0/">
              <ValueLists/><Contexts/>
            </cva:ContextValueAssociation>
            """;

        CodeListsException ex = ShouldlyTestExtensions.ShouldThrowExact<CodeListsException>(
            () => CvaCompiler.Compile(emptyCva, tables, new CvaOptions { MaxIncludedDocuments = invalidLimit }));
        ex.FailureKind.ShouldBe(CodeListsFailureKind.InvalidDocument);
    }

    [Test]
    public void CvaCompiler_MaxIncludedDocuments_BlocksDiamondDagAndWideSiblings_PreservesCyclePrecedence()
    {
        var tables = new Dictionary<string, CodeListTable>(StringComparer.Ordinal);
        static byte[] MakeIncludeDoc(params string[] childUris)
        {
            var sb = new StringBuilder();
            sb.Append("<cva:ContextValueAssociation xmlns:cva=\"http://docs.oasis-open.org/codelist/ns/ContextValueAssociation/1.0/\">");
            for (int i = 0; i < childUris.Length; i++)
                sb.Append("<Include uri=\"").Append(childUris[i]).Append("\"/>");
            sb.Append("<ValueLists/><Contexts/></cva:ContextValueAssociation>");
            return Encoding.UTF8.GetBytes(sb.ToString());
        }

        // 1. Diamond DAG bomb: depth 4, fan-out 4 per level (4 + 16 + 64 + 256 = 340 includes if unbounded).
        var dagDocs = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["lvl1.cva"] = MakeIncludeDoc("lvl2.cva", "lvl2.cva", "lvl2.cva", "lvl2.cva"),
            ["lvl2.cva"] = MakeIncludeDoc("lvl3.cva", "lvl3.cva", "lvl3.cva", "lvl3.cva"),
            ["lvl3.cva"] = MakeIncludeDoc("leaf.cva", "leaf.cva", "leaf.cva", "leaf.cva"),
            ["leaf.cva"] = MakeIncludeDoc(),
        };
        byte[] dagRoot = MakeIncludeDoc("lvl1.cva", "lvl1.cva", "lvl1.cva", "lvl1.cva");

        int dagCalls = 0;
        CodeListsException dagEx = ShouldlyTestExtensions.ShouldThrowExact<CodeListsException>(
            () => CvaCompiler.Compile(dagRoot, tables, new CvaOptions
            {
                MaxIncludeDepth = 8,
                MaxIncludedDocuments = 10,
                IncludeResolver = u =>
                {
                    dagCalls++;
                    return dagDocs.TryGetValue(u, out byte[]? bytes) ? (ReadOnlyMemory<byte>?)bytes : null;
                },
            }));
        dagEx.FailureKind.ShouldBe(CodeListsFailureKind.LimitExceeded);
        dagCalls.ShouldBe(10);

        // 2. Wide repeated sibling includes: exact boundary check (10 includes).
        byte[] wideRoot = MakeIncludeDoc(
            "leaf.cva", "leaf.cva", "leaf.cva", "leaf.cva", "leaf.cva",
            "leaf.cva", "leaf.cva", "leaf.cva", "leaf.cva", "leaf.cva");

        int wideOkCalls = 0;
        CvaCompiledDocument wideOk = CvaCompiler.Compile(wideRoot, tables, new CvaOptions
        {
            MaxIncludedDocuments = 10,
            IncludeResolver = u =>
            {
                wideOkCalls++;
                return dagDocs.TryGetValue(u, out byte[]? bytes) ? (ReadOnlyMemory<byte>?)bytes : null;
            },
        });
        wideOk.ShouldNotBeNull();
        wideOkCalls.ShouldBe(10);

        int wideFailCalls = 0;
        CodeListsException wideFailEx = ShouldlyTestExtensions.ShouldThrowExact<CodeListsException>(
            () => CvaCompiler.Compile(wideRoot, tables, new CvaOptions
            {
                MaxIncludedDocuments = 9,
                IncludeResolver = u =>
                {
                    wideFailCalls++;
                    return dagDocs.TryGetValue(u, out byte[]? bytes) ? (ReadOnlyMemory<byte>?)bytes : null;
                },
            }));
        wideFailEx.FailureKind.ShouldBe(CodeListsFailureKind.LimitExceeded);
        wideFailCalls.ShouldBe(9);

        // 3. Cyclic self-include MUST still report CompilationError even when MaxIncludedDocuments == 1.
        byte[] cyclicDoc = MakeIncludeDoc("self.cva");
        CodeListsException cycleEx = ShouldlyTestExtensions.ShouldThrowExact<CodeListsException>(
            () => CvaCompiler.Compile(cyclicDoc, tables, new CvaOptions
            {
                MaxIncludedDocuments = 1,
                IncludeResolver = u => string.Equals(u, "self.cva", StringComparison.Ordinal) ? (ReadOnlyMemory<byte>?)cyclicDoc : null,
            }));
        cycleEx.FailureKind.ShouldBe(CodeListsFailureKind.CompilationError);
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
