using System.Text.Xml.Cryptography;
using System.Text.Xml.Cryptography.XAdES;
using System.Text.Xml.Packaging.Asic;
using System.Text.Xml.XPath2;

namespace System.Text.Xml.EInvoicing;

/// <summary>Supported European e-invoicing profiles.</summary>
public enum EInvoicingProfile
{
    /// <summary>EN 16931 core semantic model over UBL 2.1 Invoice/CreditNote or CII D22B.</summary>
    En16931 = 0,

    /// <summary>Peppol BIS Billing 3.0 UBL profile.</summary>
    PeppolBis3 = 1,

    /// <summary>XRechnung 3.0 UBL profile.</summary>
    XRechnung30 = 2,

    /// <summary>XRechnung 3.0.2 UBL profile.</summary>
    XRechnung302 = 3,

    /// <summary>Factur-X / ZUGFeRD CII D22B XML payload layer (PDF/A-3 stays external).</summary>
    FacturXCiiD22B = 4,

    /// <summary>Italian FatturaPA v1.2.2 XML payload layer (CAdES .p7m stays external).</summary>
    FatturaPa122 = 5,
}

/// <summary>Severity level for an e-invoicing validation finding.</summary>
public enum EInvoicingSeverity
{
    /// <summary>Blocking validation failure.</summary>
    Error = 0,

    /// <summary>Non-blocking warning.</summary>
    Warning = 1,

    /// <summary>Informational finding.</summary>
    Information = 2,
}

/// <summary>Well-known XML namespaces and customization identifiers for EN 16931 e-invoicing profiles.</summary>
public static class EInvoicingConstants
{
    /// <summary>UBL 2.1 Invoice namespace URI.</summary>
    public const string UblInvoiceNamespace = "urn:oasis:names:specification:ubl:schema:xsd:Invoice-2";

    /// <summary>UBL 2.1 CreditNote namespace URI.</summary>
    public const string UblCreditNoteNamespace = "urn:oasis:names:specification:ubl:schema:xsd:CreditNote-2";

    /// <summary>UBL 2.1 CommonAggregateComponents namespace URI.</summary>
    public const string UblCacNamespace = "urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2";

    /// <summary>UBL 2.1 CommonBasicComponents namespace URI.</summary>
    public const string UblCbcNamespace = "urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2";

    /// <summary>UN/CEFACT Cross Industry Invoice D22B root namespace URI.</summary>
    public const string CiiRsmNamespace = "urn:un:unece:uncefact:data:standard:CrossIndustryInvoice:100";

    /// <summary>UN/CEFACT CII ReusableAggregateBusinessInformationEntity namespace URI.</summary>
    public const string CiiRamNamespace = "urn:un:unece:uncefact:data:standard:ReusableAggregateBusinessInformationEntity:100";

    /// <summary>UN/CEFACT CII UnqualifiedDataType namespace URI.</summary>
    public const string CiiUdtNamespace = "urn:un:unece:uncefact:data:standard:UnqualifiedDataType:100";

    /// <summary>UN/CEFACT CII QualifiedDataType namespace URI.</summary>
    public const string CiiQdtNamespace = "urn:un:unece:uncefact:data:standard:QualifiedDataType:100";

    /// <summary>FatturaPA v1.2.2 namespace URI.</summary>
    public const string FatturaPa12Namespace = "http://ivaservizi.agenziaentrate.gov.it/docs/xsd/fatture/v1.2";

    /// <summary>EN 16931 core CustomizationID URI.</summary>
    public const string En16931CustomizationId = "urn:cen.eu:en16931:2017";

    /// <summary>Peppol BIS Billing 3.0 CustomizationID URI.</summary>
    public const string PeppolBis3CustomizationId = "urn:cen.eu:en16931:2017#compliant#urn:fdc:peppol.eu:2017:poacc:billing:3.0";

    /// <summary>Peppol BIS Billing 3.0 ProfileID URI.</summary>
    public const string PeppolBis3ProfileId = "urn:fdc:peppol.eu:2017:poacc:billing:01:1.0";

    /// <summary>XRechnung 3.0 CustomizationID URI.</summary>
    public const string XRechnung30CustomizationId = "urn:cen.eu:en16931:2017#compliant#urn:xeinkauf.de:kosit:xrechnung_3.0";

    /// <summary>XRechnung 3.0.2 CustomizationID URI.</summary>
    public const string XRechnung302CustomizationId = "urn:cen.eu:en16931:2017#compliant#urn:xeinkauf.de:kosit:xrechnung_3.0.2";

    /// <summary>Factur-X / ZUGFeRD EN 16931 guideline URI.</summary>
    public const string FacturXEn16931GuidelineId = "urn:cen.eu:en16931:2017";
}

/// <summary>A single structured validation finding from an e-invoicing profile validator.</summary>
/// <param name="RuleId">Rule identifier (for example <c>BR-CO-10</c>, <c>BR-DE-15</c>, or <c>FPA-VAT-01</c>).</param>
/// <param name="Severity">Finding severity.</param>
/// <param name="Location">Logical element path or XPath-like location.</param>
/// <param name="Message">Diagnostic message.</param>
public sealed record EInvoicingFinding(
    string RuleId,
    EInvoicingSeverity Severity,
    string Location,
    string Message);

/// <summary>Configuration quotas and optional signature verification settings for e-invoicing validation.</summary>
public sealed class EInvoicingValidationOptions
{
    /// <summary>Gets or sets the maximum accepted UTF-8 input size in bytes.</summary>
    public int MaxInputBytes { get; set; } = 16 * 1024 * 1024;

    /// <summary>Gets or sets the maximum XML element nesting depth.</summary>
    public int MaxDepth { get; set; } = 64;

    /// <summary>Gets or sets the maximum number of invoice lines inspected.</summary>
    public int MaxLines { get; set; } = 100_000;

    /// <summary>Gets or sets the maximum number of tax subtotals inspected.</summary>
    public int MaxTaxSubtotals { get; set; } = 256;

    /// <summary>Gets or sets the maximum number of findings retained before truncation.</summary>
    public int MaxFindings { get; set; } = 256;

    /// <summary>Gets or sets the maximum XPath 2.0 evaluation steps permitted for Schematron validation.</summary>
    public long MaxXPathSteps { get; set; } = 2_000_000;

    /// <summary>Gets or sets the maximum allowed rounding difference when comparing exact decimal totals.</summary>
    public decimal DecimalTolerance { get; set; }

    /// <summary>Gets or sets a value indicating whether embedded in-process ISO Schematron xpath2 rules are evaluated.</summary>
    public bool ValidateSchematron { get; set; } = true;

    /// <summary>Gets or sets optional XPath 2.0 evaluation limits.</summary>
    public XmlXPath2Options? XPath2Options { get; set; }

    /// <summary>Gets or sets optional XAdES verification settings used by <see cref="En16931Validator.ValidateSignedXml"/>.</summary>
    public XadesVerificationOptions? XadesOptions { get; set; }

    /// <summary>Gets or sets optional ASiC verification settings used by <see cref="En16931Validator.ValidateAsicContainer"/>.</summary>
    public AsicVerificationOptions? AsicOptions { get; set; }

    /// <summary>Gets or sets a cancellation token checked during validation.</summary>
    public CancellationToken CancellationToken { get; set; }

    internal void Validate()
    {
        if (MaxInputBytes <= 0) throw new InvalidOperationException("MaxInputBytes must be positive.");
        if (MaxDepth <= 0) throw new InvalidOperationException("MaxDepth must be positive.");
        if (MaxLines <= 0) throw new InvalidOperationException("MaxLines must be positive.");
        if (MaxTaxSubtotals <= 0) throw new InvalidOperationException("MaxTaxSubtotals must be positive.");
        if (MaxFindings <= 0) throw new InvalidOperationException("MaxFindings must be positive.");
        if (MaxXPathSteps <= 0) throw new InvalidOperationException("MaxXPathSteps must be positive.");
        if (DecimalTolerance < 0m) throw new InvalidOperationException("DecimalTolerance must be non-negative.");
    }
}

/// <summary>Result produced by e-invoicing profile validation.</summary>
public sealed class EInvoicingValidationResult
{
    /// <summary>Initializes a new <see cref="EInvoicingValidationResult"/>.</summary>
    public EInvoicingValidationResult(
        EInvoicingProfile profile,
        IReadOnlyList<EInvoicingFinding> findings,
        int lineCount = 0,
        int taxSubtotalCount = 0,
        string? currencyCode = null,
        decimal? taxExclusiveAmount = null,
        decimal? taxAmount = null,
        decimal? taxInclusiveAmount = null,
        decimal? payableAmount = null,
        XadesVerificationResult? xadesResult = null,
        AsicVerificationResult? asicResult = null,
        bool truncated = false)
    {
        ArgumentNullException.ThrowIfNull(findings);
        Profile = profile;
        Findings = findings;
        LineCount = lineCount;
        TaxSubtotalCount = taxSubtotalCount;
        CurrencyCode = currencyCode;
        TaxExclusiveAmount = taxExclusiveAmount;
        TaxAmount = taxAmount;
        TaxInclusiveAmount = taxInclusiveAmount;
        PayableAmount = payableAmount;
        XadesResult = xadesResult;
        AsicResult = asicResult;
        Truncated = truncated;
        bool valid = !truncated;
        if (valid)
        {
            for (int i = 0; i < findings.Count; i++)
            {
                if (findings[i].Severity == EInvoicingSeverity.Error)
                {
                    valid = false;
                    break;
                }
            }
        }

        IsValid = valid;
    }

    /// <summary>Gets the validated profile.</summary>
    public EInvoicingProfile Profile { get; }

    /// <summary>Gets a value indicating whether validation succeeded with no error findings and without truncation.</summary>
    public bool IsValid { get; }

    /// <summary>Gets the collected validation findings.</summary>
    public IReadOnlyList<EInvoicingFinding> Findings { get; }

    /// <summary>Gets the number of invoice lines observed.</summary>
    public int LineCount { get; }

    /// <summary>Gets the number of tax subtotals or VAT summary entries observed.</summary>
    public int TaxSubtotalCount { get; }

    /// <summary>Gets the invoice document currency code, if present.</summary>
    public string? CurrencyCode { get; }

    /// <summary>Gets the parsed tax-exclusive amount, if valid decimal.</summary>
    public decimal? TaxExclusiveAmount { get; }

    /// <summary>Gets the parsed total VAT/tax amount, if valid decimal.</summary>
    public decimal? TaxAmount { get; }

    /// <summary>Gets the parsed tax-inclusive amount, if valid decimal.</summary>
    public decimal? TaxInclusiveAmount { get; }

    /// <summary>Gets the parsed payable amount, if valid decimal.</summary>
    public decimal? PayableAmount { get; }

    /// <summary>Gets the verified XAdES signature result when invoked via signature-verifying entry points.</summary>
    public XadesVerificationResult? XadesResult { get; }

    /// <summary>Gets the verified ASiC container result when invoked via container-verifying entry points.</summary>
    public AsicVerificationResult? AsicResult { get; }

    /// <summary>Gets a value indicating whether findings exceeded <see cref="EInvoicingValidationOptions.MaxFindings"/>.</summary>
    public bool Truncated { get; }
}
