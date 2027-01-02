using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using CoreXml.Cryptography;
using CoreXml.Cryptography.XAdES;
using CoreXml.Dom;
using CoreXml.Packaging.Asic;
using CoreXml.Schematron;
using System.Text;

namespace CoreXml.EInvoicing;

/// <summary>Core EN 16931 invoice validator supporting UBL 2.1 Invoice/CreditNote, CII D22B, and optional XAdES/ASiC envelopes.</summary>
public static class En16931Validator
{
    /// <summary>Validates UTF-8 XML against the EN 16931 semantic model.</summary>
    public static EInvoicingValidationResult Validate(ReadOnlySpan<byte> utf8Xml, EInvoicingValidationOptions? options = null) =>
        ValidateCore(utf8Xml, EInvoicingProfile.En16931, requireXRechnung302: false, options, cancellationToken: options?.CancellationToken ?? default);

    /// <summary>Validates an XML string against the EN 16931 semantic model.</summary>
    public static EInvoicingValidationResult Validate(string xml, EInvoicingValidationOptions? options = null) =>
        ValidateStringCore(xml, EInvoicingProfile.En16931, requireXRechnung302: false, options);

    /// <summary>Validates a parsed <see cref="XmlDocument"/> against the EN 16931 semantic model.</summary>
    public static EInvoicingValidationResult Validate(XmlDocument document, EInvoicingValidationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        EInvoicingValidationOptions effective = options ?? new EInvoicingValidationOptions();
        effective.Validate();
        return ValidateDocument(document, EInvoicingProfile.En16931, requireXRechnung302: false, effective, xadesResult: null, asicResult: null, effective.CancellationToken);
    }

    /// <summary>Verifies an enveloped XAdES signature and validates the verified canonical EN 16931 XML invoice payload.</summary>
    public static EInvoicingValidationResult ValidateSignedXml(
        ReadOnlySpan<byte> signedUtf8Xml,
        IXmlSignerTrustPolicy trustPolicy,
        EInvoicingValidationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(trustPolicy);
        EInvoicingValidationOptions effective = options ?? new EInvoicingValidationOptions();
        effective.Validate();
        cancellationToken.ThrowIfCancellationRequested();
        effective.CancellationToken.ThrowIfCancellationRequested();

        var findings = new FindingCollector(effective.MaxFindings);
        if (signedUtf8Xml.Length > effective.MaxInputBytes)
        {
            findings.Add("XML-LIMIT", EInvoicingSeverity.Error, "/", string.Create(CultureInfo.InvariantCulture, $"Input size exceeds MaxInputBytes ({effective.MaxInputBytes})."));
            return new EInvoicingValidationResult(EInvoicingProfile.En16931, findings.Findings, truncated: findings.Truncated);
        }

        if (effective.XadesOptions?.ExpectedPackaging is { } requestedPackaging &&
            requestedPackaging != XadesPackaging.Enveloped)
        {
            findings.Add("SIG-VERIFY", EInvoicingSeverity.Error, "/", "XAdES signature verification failed.");
            return new EInvoicingValidationResult(EInvoicingProfile.En16931, findings.Findings, truncated: findings.Truncated);
        }

        XadesVerificationOptions xadesOptions = CloneXadesOptionsForEnveloped(effective.XadesOptions);

        using CancellationTokenSource? linkedCts = LinkCancellationTokens(effective.CancellationToken, cancellationToken, out CancellationToken combinedToken);

        XadesVerificationResult xadesResult;
        try
        {
            xadesResult = XadesVerifier.Verify(signedUtf8Xml, trustPolicy, xadesOptions, combinedToken);
        }
        catch (XmlSecurityException)
        {
            findings.Add("SIG-VERIFY", EInvoicingSeverity.Error, "/", "XAdES signature verification failed.");
            return new EInvoicingValidationResult(EInvoicingProfile.En16931, findings.Findings, truncated: findings.Truncated);
        }
        catch (Exception ex) when (ex is XmlProcessingException or FormatException)
        {
            findings.Add(ClassifyXmlError(ex));
            return new EInvoicingValidationResult(EInvoicingProfile.En16931, findings.Findings, truncated: findings.Truncated);
        }

        if (xadesResult.VerifiedTargetXmlUtf8.IsEmpty)
        {
            findings.Add("SIG-VERIFY", EInvoicingSeverity.Error, "/", "XAdES signature verification failed.");
            return new EInvoicingValidationResult(EInvoicingProfile.En16931, findings.Findings, truncated: findings.Truncated);
        }

        if (xadesResult.VerifiedTargetXmlUtf8.Length > effective.MaxInputBytes)
        {
            findings.Add("XML-LIMIT", EInvoicingSeverity.Error, "/", string.Create(CultureInfo.InvariantCulture, $"Input size exceeds MaxInputBytes ({effective.MaxInputBytes})."));
            return new EInvoicingValidationResult(EInvoicingProfile.En16931, findings.Findings, xadesResult: xadesResult, truncated: findings.Truncated);
        }

        // Validate strictly the verified canonical slice (NEVER raw signedUtf8Xml with unsigned sibling/Signature/Object nodes).
        return ValidateCore(
            xadesResult.VerifiedTargetXmlUtf8.Span,
            EInvoicingProfile.En16931,
            requireXRechnung302: false,
            effective,
            xadesResult,
            asicResult: null,
            combinedToken);
    }

    private static XadesVerificationOptions CloneXadesOptionsForEnveloped(XadesVerificationOptions? source)
    {
        if (source is null)
            return new XadesVerificationOptions { ExpectedPackaging = XadesPackaging.Enveloped };

        return new XadesVerificationOptions
        {
            AllowedSignatureAlgorithmUris = source.AllowedSignatureAlgorithmUris,
            CryptoProviders = source.CryptoProviders,
            AllowedEcCurves = source.AllowedEcCurves,
            MinimumLevel = source.MinimumLevel,
            ExpectedPackaging = XadesPackaging.Enveloped,
            AllowedSignatureAlgorithms = source.AllowedSignatureAlgorithms,
            AllowedDigestAlgorithms = source.AllowedDigestAlgorithms,
            AllowedCanonicalizationAlgorithms = source.AllowedCanonicalizationAlgorithms,
            MinimumRsaKeySizeBits = source.MinimumRsaKeySizeBits,
            TimestampTrustPolicy = source.TimestampTrustPolicy,
            TimestampTrustValidator = source.TimestampTrustValidator,
            RevocationTrustPolicy = source.RevocationTrustPolicy,
            RequireRevocationSignatures = source.RequireRevocationSignatures,
            EvaluationTimeUtc = source.EvaluationTimeUtc,
            Limits = source.Limits,
            AuditCallback = source.AuditCallback,
        };
    }

    private static CancellationTokenSource? LinkCancellationTokens(
        CancellationToken first,
        CancellationToken second,
        out CancellationToken combined)
    {
        if (!first.CanBeCanceled)
        {
            combined = second;
            return null;
        }

        if (!second.CanBeCanceled)
        {
            combined = first;
            return null;
        }

        var linked = CancellationTokenSource.CreateLinkedTokenSource(first, second);
        combined = linked.Token;
        return linked;
    }

    /// <summary>Verifies an ASiC-E or ASiC-S container and validates the contained XML invoice entry.</summary>
    public static EInvoicingValidationResult ValidateAsicContainer(
        Stream asicStream,
        IXmlSignerTrustPolicy trustPolicy,
        EInvoicingValidationOptions? options = null,
        bool leaveOpen = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(asicStream);
        ArgumentNullException.ThrowIfNull(trustPolicy);
        EInvoicingValidationOptions effective = options ?? new EInvoicingValidationOptions();
        effective.Validate();

        using CancellationTokenSource? linkedCts = LinkCancellationTokens(effective.CancellationToken, cancellationToken, out CancellationToken combinedToken);

        var findings = new FindingCollector(effective.MaxFindings);
        AsicContainerReader? reader = null;
        byte[]? entryBytes = null;
        try
        {
            combinedToken.ThrowIfCancellationRequested();
            reader = AsicContainerReader.Open(asicStream, effective.AsicOptions, leaveOpen);
            AsicVerificationResult asicResult = reader.Verify(trustPolicy, combinedToken);

            AsicVerifiedEntry? invoiceEntry = null;
            for (int i = 0; i < asicResult.Entries.Count; i++)
            {
                combinedToken.ThrowIfCancellationRequested();
                AsicVerifiedEntry candidate = asicResult.Entries[i];
                if (candidate.Path.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
                {
                    invoiceEntry = candidate;
                    break;
                }
            }

            if (invoiceEntry is null)
            {
                findings.Add("ASIC-NO-XML", EInvoicingSeverity.Error, "/", "Verified ASiC container does not contain an XML invoice entry.");
                return new EInvoicingValidationResult(EInvoicingProfile.En16931, findings.Findings, asicResult: asicResult, truncated: findings.Truncated);
            }

            entryBytes = reader.ReadVerifiedEntryBytes(invoiceEntry.Path);
            if (entryBytes.Length > effective.MaxInputBytes)
            {
                findings.Add("XML-LIMIT", EInvoicingSeverity.Error, "/", string.Create(CultureInfo.InvariantCulture, $"Verified XML entry exceeds MaxInputBytes ({effective.MaxInputBytes})."));
                return new EInvoicingValidationResult(EInvoicingProfile.En16931, findings.Findings, asicResult: asicResult, truncated: findings.Truncated);
            }

            XadesVerificationResult? firstXades = asicResult.SignatureResults.Count > 0 ? asicResult.SignatureResults[0] : null;
            return ValidateCore(entryBytes, EInvoicingProfile.En16931, requireXRechnung302: false, effective, firstXades, asicResult, combinedToken);
        }
        catch (AsicException)
        {
            findings.Add("ASIC-VERIFY", EInvoicingSeverity.Error, "/", "ASiC container verification failed.");
            return new EInvoicingValidationResult(EInvoicingProfile.En16931, findings.Findings, truncated: findings.Truncated);
        }
        finally
        {
            if (entryBytes is not null)
                CryptographicOperations.ZeroMemory(entryBytes);
            if (reader is not null)
                reader.Dispose();
            else if (!leaveOpen)
                asicStream.Dispose();
        }
    }

    internal static EInvoicingValidationResult ValidateStringCore(
        string xml,
        EInvoicingProfile profile,
        bool requireXRechnung302,
        EInvoicingValidationOptions? options)
    {
        ArgumentNullException.ThrowIfNull(xml);
        EInvoicingValidationOptions effective = options ?? new EInvoicingValidationOptions();
        effective.Validate();
        effective.CancellationToken.ThrowIfCancellationRequested();

        if (xml.Length > effective.MaxInputBytes)
        {
            var findings = new FindingCollector(effective.MaxFindings);
            findings.Add("XML-LIMIT", EInvoicingSeverity.Error, "/", string.Create(CultureInfo.InvariantCulture, $"Input size exceeds MaxInputBytes ({effective.MaxInputBytes})."));
            return new EInvoicingValidationResult(profile, findings.Findings, truncated: findings.Truncated);
        }

        byte[] utf8;
        try
        {
            utf8 = XmlEncoding.GetStrictEncoding(XmlDetectedEncoding.Utf8).GetBytes(xml);
        }
        catch (EncoderFallbackException ex)
        {
            var findings = new FindingCollector(effective.MaxFindings);
            findings.Add(ClassifyXmlError(new FormatException("Invalid UTF-16 surrogate in XML input.", ex)));
            return new EInvoicingValidationResult(profile, findings.Findings, truncated: findings.Truncated);
        }

        return ValidateCore(utf8, profile, requireXRechnung302, effective, cancellationToken: effective.CancellationToken);
    }

    internal static EInvoicingValidationResult ValidateCore(
        ReadOnlySpan<byte> utf8Xml,
        EInvoicingProfile profile,
        bool requireXRechnung302,
        EInvoicingValidationOptions? options,
        XadesVerificationResult? xadesResult = null,
        AsicVerificationResult? asicResult = null,
        CancellationToken cancellationToken = default)
    {
        EInvoicingValidationOptions effective = options ?? new EInvoicingValidationOptions();
        effective.Validate();
        using CancellationTokenSource? linkedCts = LinkCancellationTokens(effective.CancellationToken, cancellationToken, out CancellationToken combinedToken);
        combinedToken.ThrowIfCancellationRequested();

        var findings = new FindingCollector(effective.MaxFindings);
        if (utf8Xml.Length > effective.MaxInputBytes)
        {
            findings.Add("XML-LIMIT", EInvoicingSeverity.Error, "/", string.Create(CultureInfo.InvariantCulture, $"Input size exceeds MaxInputBytes ({effective.MaxInputBytes})."));
            return new EInvoicingValidationResult(profile, findings.Findings, xadesResult: xadesResult, asicResult: asicResult, truncated: findings.Truncated);
        }

        XmlDocument document;
        try
        {
            document = XmlDocument.Parse(utf8Xml, new Utf8XmlReaderOptions
            {
                MaxDepth = effective.MaxDepth,
                SkipComments = true,
                SkipProcessingInstructions = true,
            });
        }
        catch (Exception ex) when (ex is XmlProcessingException or FormatException)
        {
            findings.Add(ClassifyXmlError(ex));
            return new EInvoicingValidationResult(profile, findings.Findings, xadesResult: xadesResult, asicResult: asicResult, truncated: findings.Truncated);
        }

        using (document)
        {
            return ValidateDocument(document, profile, requireXRechnung302, effective, xadesResult, asicResult, combinedToken);
        }
    }

    internal static EInvoicingValidationResult ValidateDocument(
        XmlDocument document,
        EInvoicingProfile profile,
        bool requireXRechnung302,
        EInvoicingValidationOptions options,
        XadesVerificationResult? xadesResult,
        AsicVerificationResult? asicResult,
        CancellationToken cancellationToken = default)
    {
        using CancellationTokenSource? linkedCts = LinkCancellationTokens(options.CancellationToken, cancellationToken, out CancellationToken combinedToken);
        combinedToken.ThrowIfCancellationRequested();
        var findings = new FindingCollector(options.MaxFindings);
        XmlElementView root = document.RootElement;
        string ns = root.NamespaceUri;
        string local = root.LocalName;

        if (profile == EInvoicingProfile.FatturaPa122)
        {
            return ValidateFatturaPaDocument(root, options, findings, xadesResult, asicResult, combinedToken);
        }

        if (profile == EInvoicingProfile.FacturXCiiD22B ||
            (profile == EInvoicingProfile.En16931 && string.Equals(ns, EInvoicingConstants.CiiRsmNamespace, StringComparison.Ordinal)))
        {
            return ValidateCiiDocument(document, root, profile, options, findings, xadesResult, asicResult, combinedToken);
        }

        bool isInvoice = string.Equals(ns, EInvoicingConstants.UblInvoiceNamespace, StringComparison.Ordinal) &&
                         string.Equals(local, "Invoice", StringComparison.Ordinal);
        bool isCreditNote = string.Equals(ns, EInvoicingConstants.UblCreditNoteNamespace, StringComparison.Ordinal) &&
                            string.Equals(local, "CreditNote", StringComparison.Ordinal);

        if (!isInvoice && !isCreditNote)
        {
            findings.Add("EN16931-ROOT", EInvoicingSeverity.Error, "/", "Unsupported root element for the selected e-invoicing profile.");
            return new EInvoicingValidationResult(profile, findings.Findings, xadesResult: xadesResult, asicResult: asicResult, truncated: findings.Truncated);
        }

        return ValidateUblDocument(document, root, isCreditNote, profile, requireXRechnung302, options, findings, xadesResult, asicResult, combinedToken);
    }

    private static EInvoicingValidationResult ValidateUblDocument(
        XmlDocument document,
        XmlElementView root,
        bool isCreditNote,
        EInvoicingProfile profile,
        bool requireXRechnung302,
        EInvoicingValidationOptions options,
        FindingCollector findings,
        XadesVerificationResult? xadesResult,
        AsicVerificationResult? asicResult,
        CancellationToken cancellationToken)
    {
        string rootPath = isCreditNote ? "/CreditNote" : "/Invoice";
        const string cbc = EInvoicingConstants.UblCbcNamespace;
        const string cac = EInvoicingConstants.UblCacNamespace;

        // Duplicate-header rejection on single-cardinality semantic fields.
        string? customizationId = EInvoicingDecimalEngine.GetSingleChildText(root, "CustomizationID", cbc, rootPath, "UBL-DUP-HEADER", findings, out _);
        _ = EInvoicingDecimalEngine.GetSingleChildText(root, "ProfileID", cbc, rootPath, "UBL-DUP-HEADER", findings, out _);
        string? invoiceId = EInvoicingDecimalEngine.GetSingleChildText(root, "ID", cbc, rootPath, "UBL-DUP-HEADER", findings, out _);
        string? issueDate = EInvoicingDecimalEngine.GetSingleChildText(root, "IssueDate", cbc, rootPath, "UBL-DUP-HEADER", findings, out _);
        string? typeCode = EInvoicingDecimalEngine.GetSingleChildText(root, isCreditNote ? "CreditNoteTypeCode" : "InvoiceTypeCode", cbc, rootPath, "UBL-DUP-HEADER", findings, out _);
        string? currencyCode = EInvoicingDecimalEngine.GetSingleChildText(root, "DocumentCurrencyCode", cbc, rootPath, "UBL-DUP-HEADER", findings, out _);
        _ = EInvoicingDecimalEngine.GetSingleChildText(root, "TaxCurrencyCode", cbc, rootPath, "UBL-DUP-HEADER", findings, out _);
        _ = EInvoicingDecimalEngine.GetSingleChildText(root, "BuyerReference", cbc, rootPath, "UBL-DUP-HEADER", findings, out _);

        _ = EInvoicingDecimalEngine.GetSingleChildElement(root, "AccountingSupplierParty", cac, rootPath, "UBL-DUP-HEADER", findings, out _);
        _ = EInvoicingDecimalEngine.GetSingleChildElement(root, "AccountingCustomerParty", cac, rootPath, "UBL-DUP-HEADER", findings, out _);
        XmlElementView? monetaryTotal = EInvoicingDecimalEngine.GetSingleChildElement(root, "LegalMonetaryTotal", cac, rootPath, "UBL-DUP-HEADER", findings, out _);

        if (requireXRechnung302 && !string.Equals(customizationId, EInvoicingConstants.XRechnung302CustomizationId, StringComparison.Ordinal))
        {
            findings.Add("BR-DE-21", EInvoicingSeverity.Error, $"{rootPath}/CustomizationID", "CustomizationID must match XRechnung 3.0.2.");
        }

        // Exact decimal checks across lines, allowances/charges, TaxTotal, TaxSubtotal, and LegalMonetaryTotal.
        int lineCount = 0;
        decimal lineSum = 0m;
        bool lineSumValid = true;
        var categorySums = new Dictionary<string, decimal>(StringComparer.Ordinal);
        string lineName = isCreditNote ? "CreditNoteLine" : "InvoiceLine";
        string qtyName = isCreditNote ? "CreditedQuantity" : "InvoicedQuantity";

        foreach (XmlElementView line in root.EnumerateElements(lineName, cac))
        {
            cancellationToken.ThrowIfCancellationRequested();
            lineCount++;
            if (lineCount > options.MaxLines)
            {
                findings.Add("XML-LIMIT", EInvoicingSeverity.Error, $"{rootPath}/{lineName}", string.Create(CultureInfo.InvariantCulture, $"Invoice line count exceeds MaxLines ({options.MaxLines})."));
                break;
            }

            string? linePath = null;
            string GetLinePath() => linePath ??= string.Create(CultureInfo.InvariantCulture, $"{rootPath}/{lineName}[{lineCount}]");
            string? lineAmtText = EInvoicingDecimalEngine.GetSingleChildText(line, "LineExtensionAmount", cbc, rootPath, lineName, lineCount, "UBL-DUP-LINE", findings, out _);
            string? qtyText = EInvoicingDecimalEngine.GetSingleChildText(line, qtyName, cbc, rootPath, lineName, lineCount, "UBL-DUP-LINE", findings, out _);

            if (!EInvoicingDecimalEngine.TryParseExactDecimal(qtyText, out _))
            {
                findings.Add("BR-22", EInvoicingSeverity.Error, $"{GetLinePath()}/{qtyName}", "Line quantity is not a valid decimal.");
            }

            if (!EInvoicingDecimalEngine.TryParseExactDecimal(lineAmtText, out decimal lineAmt))
            {
                findings.Add("BR-24", EInvoicingSeverity.Error, $"{GetLinePath()}/LineExtensionAmount", "Line net amount is not a valid decimal.");
                lineSumValid = false;
            }
            else if (!EInvoicingDecimalEngine.TryAdd(lineSum, lineAmt, out lineSum))
            {
                findings.Add("BR-CO-10", EInvoicingSeverity.Error, $"{GetLinePath()}/LineExtensionAmount", "Sum of line net amounts overflowed decimal range.");
                lineSumValid = false;
            }
            else
            {
                string? catKey = ExtractUblLineTaxCategoryKey(line);
                if (catKey is not null)
                {
                    ref decimal existingRef = ref CollectionsMarshal.GetValueRefOrAddDefault(categorySums, catKey, out _);
                    if (EInvoicingDecimalEngine.TryAdd(existingRef, lineAmt, out decimal updated))
                    {
                        existingRef = updated;
                    }
                    else
                    {
                        findings.Add("BR-CO-17", EInvoicingSeverity.Error, GetLinePath(), "Tax category sum overflowed decimal range.");
                    }
                }
            }
        }

        // Document-level AllowanceCharge sums.
        decimal docAllowances = 0m;
        decimal docCharges = 0m;
        bool acValid = true;
        foreach (XmlElementView ac in root.EnumerateElements("AllowanceCharge", cac))
        {
            cancellationToken.ThrowIfCancellationRequested();
            string? isChargeText = EInvoicingDecimalEngine.GetSingleChildText(ac, "ChargeIndicator", cbc, $"{rootPath}/AllowanceCharge", "UBL-DUP-AC", findings, out _);
            string? amtText = EInvoicingDecimalEngine.GetSingleChildText(ac, "Amount", cbc, $"{rootPath}/AllowanceCharge", "UBL-DUP-AC", findings, out _);
            if (!bool.TryParse(isChargeText, out bool isCharge) || !EInvoicingDecimalEngine.TryParseExactDecimal(amtText, out decimal acAmt))
            {
                findings.Add("BR-AC-01", EInvoicingSeverity.Error, $"{rootPath}/AllowanceCharge", "AllowanceCharge requires valid ChargeIndicator and decimal Amount.");
                acValid = false;
                continue;
            }

            if (isCharge)
            {
                if (!EInvoicingDecimalEngine.TryAdd(docCharges, acAmt, out docCharges))
                {
                    findings.Add("BR-CO-13", EInvoicingSeverity.Error, $"{rootPath}/AllowanceCharge", "Document charge sum overflowed decimal range.");
                    acValid = false;
                }
            }
            else
            {
                if (!EInvoicingDecimalEngine.TryAdd(docAllowances, acAmt, out docAllowances))
                {
                    findings.Add("BR-CO-13", EInvoicingSeverity.Error, $"{rootPath}/AllowanceCharge", "Document allowance sum overflowed decimal range.");
                    acValid = false;
                }
            }
        }

        // TaxTotal and TaxSubtotal exact VAT checks.
        int taxTotalCount = 0;
        int subtotalCount = 0;
        decimal? taxAmountTotal = null;
        var seenTaxCurrencies = new HashSet<string>(StringComparer.Ordinal);
        foreach (XmlElementView taxTotal in root.EnumerateElements("TaxTotal", cac))
        {
            cancellationToken.ThrowIfCancellationRequested();
            taxTotalCount++;
            if (taxTotalCount > 2)
            {
                findings.Add("UBL-DUP-HEADER", EInvoicingSeverity.Error, $"{rootPath}/TaxTotal", "At most two TaxTotal elements are permitted (document currency and tax accounting currency).");
                break;
            }

            string? ttAmtText = EInvoicingDecimalEngine.GetSingleChildText(taxTotal, "TaxAmount", cbc, $"{rootPath}/TaxTotal", "UBL-DUP-HEADER", findings, out _);
            string ttCurrency = string.Empty;
            if (taxTotal.TryGetElement("TaxAmount", out XmlElementView ttAmtEl, cbc))
            {
                ttCurrency = ttAmtEl.GetAttribute("currencyID") ?? string.Empty;
            }

            if (!seenTaxCurrencies.Add(ttCurrency))
            {
                findings.Add("UBL-DUP-HEADER", EInvoicingSeverity.Error, $"{rootPath}/TaxTotal",
                    ttCurrency.Length > 0 ? "Duplicate TaxTotal for the same currency." : "Duplicate TaxTotal without currencyID.");
            }

            if (!EInvoicingDecimalEngine.TryParseExactDecimal(ttAmtText, out decimal ttAmt))
            {
                findings.Add("BR-CO-14", EInvoicingSeverity.Error, $"{rootPath}/TaxTotal/TaxAmount", "TaxAmount is not a valid decimal.");
                continue;
            }

            if (taxTotalCount == 1)
            {
                taxAmountTotal = ttAmt;
            }

            {
                decimal subtotalTaxSum = 0m;
                bool subtotalsValid = true;
                int localSubtotals = 0;

                foreach (XmlElementView sub in taxTotal.EnumerateElements("TaxSubtotal", cac))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (taxTotalCount == 1) subtotalCount++;
                    localSubtotals++;
                    if (taxTotalCount == 1 && subtotalCount > options.MaxTaxSubtotals)
                    {
                        findings.Add("XML-LIMIT", EInvoicingSeverity.Error, $"{rootPath}/TaxTotal/TaxSubtotal", string.Create(CultureInfo.InvariantCulture, $"TaxSubtotal count exceeds MaxTaxSubtotals ({options.MaxTaxSubtotals})."));
                        subtotalsValid = false;
                        break;
                    }

                    string subPath = $"{rootPath}/TaxTotal/TaxSubtotal[{localSubtotals.ToString(CultureInfo.InvariantCulture)}]";
                    string? taxableText = EInvoicingDecimalEngine.GetSingleChildText(sub, "TaxableAmount", cbc, subPath, "UBL-DUP-TAX", findings, out _);
                    string? subTaxText = EInvoicingDecimalEngine.GetSingleChildText(sub, "TaxAmount", cbc, subPath, "UBL-DUP-TAX", findings, out _);

                    if (!EInvoicingDecimalEngine.TryParseExactDecimal(taxableText, out decimal taxable) ||
                        !EInvoicingDecimalEngine.TryParseExactDecimal(subTaxText, out decimal subTax))
                    {
                        findings.Add("BR-CO-17", EInvoicingSeverity.Error, subPath, "TaxSubtotal TaxableAmount and TaxAmount must be valid decimals.");
                        subtotalsValid = false;
                        continue;
                    }

                    if (!EInvoicingDecimalEngine.TryAdd(subtotalTaxSum, subTax, out subtotalTaxSum))
                    {
                        findings.Add("BR-CO-14", EInvoicingSeverity.Error, subPath, "TaxSubtotal TaxAmount sum overflowed decimal range.");
                        subtotalsValid = false;
                    }

                    if (sub.TryGetElement("TaxCategory", out XmlElementView cat, cac))
                    {
                        string? catId = EInvoicingDecimalEngine.GetSingleChildText(cat, "ID", cbc, $"{subPath}/TaxCategory", "UBL-DUP-TAX", findings, out _);
                        string? pctText = EInvoicingDecimalEngine.GetSingleChildText(cat, "Percent", cbc, $"{subPath}/TaxCategory", "UBL-DUP-TAX", findings, out int pctCount);
                        decimal pct = 0m;
                        bool hasValidPct = pctCount == 0 || EInvoicingDecimalEngine.TryParseExactDecimal(pctText, out pct);
                        if (!hasValidPct)
                        {
                            findings.Add("BR-CO-17", EInvoicingSeverity.Error, $"{subPath}/TaxCategory/Percent", "VAT rate is not a valid decimal.");
                            continue;
                        }

                        if (!EInvoicingDecimalEngine.TryComputeVat(taxable, pct, out decimal expectedVat))
                        {
                            findings.Add("BR-CO-17", EInvoicingSeverity.Error, subPath, "VAT computation overflowed decimal range.");
                        }
                        else if (Math.Abs(subTax - expectedVat) > options.DecimalTolerance)
                        {
                            findings.Add("BR-CO-17", EInvoicingSeverity.Error, subPath,
                                "TaxSubtotal TaxAmount does not match exact half-to-even VAT.");
                        }

                        if (string.Equals(catId, "S", StringComparison.Ordinal) && pct <= 0m)
                        {
                            findings.Add("BR-S-05", EInvoicingSeverity.Error, $"{subPath}/TaxCategory", "Standard-rated VAT category 'S' requires a positive rate.");
                        }
                        else if (catId is "Z" or "E" && (pct != 0m || subTax != 0m))
                        {
                            findings.Add(string.Equals(catId, "Z", StringComparison.Ordinal) ? "BR-Z-09" : "BR-E-09", EInvoicingSeverity.Error, subPath, "Zero-rated or exempt VAT category requires 0% rate and zero tax amount.");
                        }

                        if (!string.IsNullOrEmpty(catId) &&
                            categorySums.TryGetValue(FormatTaxCategoryKey(catId, pct), out decimal catLineSum) &&
                            Math.Abs(taxable - EInvoicingDecimalEngine.RoundHalfToEven2(catLineSum)) > options.DecimalTolerance &&
                            docAllowances == 0m && docCharges == 0m)
                        {
                            string ruleId = catId switch
                            {
                                "S" => "BR-S-08",
                                "Z" => "BR-Z-08",
                                "E" => "BR-E-08",
                                _ => "BR-CO-17",
                            };
                            findings.Add(ruleId, EInvoicingSeverity.Error, $"{subPath}/TaxableAmount",
                                "TaxSubtotal TaxableAmount does not equal sum of line net amounts for the tax category.");
                        }
                    }
                }

                if (localSubtotals > 0 && subtotalsValid && Math.Abs(ttAmt - subtotalTaxSum) > options.DecimalTolerance)
                {
                    findings.Add("BR-CO-14", EInvoicingSeverity.Error, $"{rootPath}/TaxTotal/TaxAmount",
                        "Total TaxAmount does not equal sum of TaxSubtotals.");
                }
            }
        }

        // LegalMonetaryTotal reconciliation.
        decimal? taxExcl = null;
        decimal? taxIncl = null;
        decimal? payable = null;
        if (monetaryTotal is { } lmt)
        {
            string lmtPath = $"{rootPath}/LegalMonetaryTotal";
            string? lmtLineExtText = EInvoicingDecimalEngine.GetSingleChildText(lmt, "LineExtensionAmount", cbc, lmtPath, "UBL-DUP-LMT", findings, out _);
            string? lmtTaxExclText = EInvoicingDecimalEngine.GetSingleChildText(lmt, "TaxExclusiveAmount", cbc, lmtPath, "UBL-DUP-LMT", findings, out _);
            string? lmtTaxInclText = EInvoicingDecimalEngine.GetSingleChildText(lmt, "TaxInclusiveAmount", cbc, lmtPath, "UBL-DUP-LMT", findings, out _);
            string? lmtPayableText = EInvoicingDecimalEngine.GetSingleChildText(lmt, "PayableAmount", cbc, lmtPath, "UBL-DUP-LMT", findings, out _);
            string? lmtAllowanceText = EInvoicingDecimalEngine.GetSingleChildText(lmt, "AllowanceTotalAmount", cbc, lmtPath, "UBL-DUP-LMT", findings, out int lmtAllowCount);
            string? lmtChargeText = EInvoicingDecimalEngine.GetSingleChildText(lmt, "ChargeTotalAmount", cbc, lmtPath, "UBL-DUP-LMT", findings, out int lmtChargeCount);
            string? lmtPrepaidText = EInvoicingDecimalEngine.GetSingleChildText(lmt, "PrepaidAmount", cbc, lmtPath, "UBL-DUP-LMT", findings, out int lmtPrepaidCount);
            string? lmtRoundingText = EInvoicingDecimalEngine.GetSingleChildText(lmt, "PayableRoundingAmount", cbc, lmtPath, "UBL-DUP-LMT", findings, out int lmtRoundCount);

            bool hasLineExt = EInvoicingDecimalEngine.TryParseExactDecimal(lmtLineExtText, out decimal lmtLineExt);
            bool hasTaxExcl = EInvoicingDecimalEngine.TryParseExactDecimal(lmtTaxExclText, out decimal parsedTaxExcl);
            bool hasTaxIncl = EInvoicingDecimalEngine.TryParseExactDecimal(lmtTaxInclText, out decimal parsedTaxIncl);
            bool hasPayable = EInvoicingDecimalEngine.TryParseExactDecimal(lmtPayableText, out decimal parsedPayable);

            decimal allowTot = docAllowances;
            if (lmtAllowCount > 0)
            {
                if (!EInvoicingDecimalEngine.TryParseExactDecimal(lmtAllowanceText, out allowTot))
                {
                    findings.Add("BR-CO-11", EInvoicingSeverity.Error, $"{lmtPath}/AllowanceTotalAmount", "AllowanceTotalAmount must be a valid decimal.");
                    acValid = false;
                }
                else if (acValid && Math.Abs(allowTot - EInvoicingDecimalEngine.RoundHalfToEven2(docAllowances)) > options.DecimalTolerance)
                {
                    findings.Add("BR-CO-11", EInvoicingSeverity.Error, $"{lmtPath}/AllowanceTotalAmount",
                        "AllowanceTotalAmount does not equal sum of document allowances.");
                }
            }

            decimal chargeTot = docCharges;
            if (lmtChargeCount > 0)
            {
                if (!EInvoicingDecimalEngine.TryParseExactDecimal(lmtChargeText, out chargeTot))
                {
                    findings.Add("BR-CO-12", EInvoicingSeverity.Error, $"{lmtPath}/ChargeTotalAmount", "ChargeTotalAmount must be a valid decimal.");
                    acValid = false;
                }
                else if (acValid && Math.Abs(chargeTot - EInvoicingDecimalEngine.RoundHalfToEven2(docCharges)) > options.DecimalTolerance)
                {
                    findings.Add("BR-CO-12", EInvoicingSeverity.Error, $"{lmtPath}/ChargeTotalAmount",
                        "ChargeTotalAmount does not equal sum of document charges.");
                }
            }

            decimal prepaid = 0m;
            if (lmtPrepaidCount > 0 && !EInvoicingDecimalEngine.TryParseExactDecimal(lmtPrepaidText, out prepaid))
            {
                findings.Add("BR-CO-16", EInvoicingSeverity.Error, $"{lmtPath}/PrepaidAmount", "PrepaidAmount must be a valid decimal.");
            }

            decimal rounding = 0m;
            if (lmtRoundCount > 0 && !EInvoicingDecimalEngine.TryParseExactDecimal(lmtRoundingText, out rounding))
            {
                findings.Add("BR-CO-16", EInvoicingSeverity.Error, $"{lmtPath}/PayableRoundingAmount", "PayableRoundingAmount must be a valid decimal.");
            }

            if (hasTaxExcl) taxExcl = parsedTaxExcl;
            if (hasTaxIncl) taxIncl = parsedTaxIncl;
            if (hasPayable) payable = parsedPayable;

            if (hasLineExt && lineSumValid && Math.Abs(lmtLineExt - EInvoicingDecimalEngine.RoundHalfToEven2(lineSum)) > options.DecimalTolerance)
            {
                findings.Add("BR-CO-10", EInvoicingSeverity.Error, $"{lmtPath}/LineExtensionAmount",
                    "LineExtensionAmount does not equal sum of line net amounts.");
            }

            if (hasLineExt && hasTaxExcl && acValid &&
                EInvoicingDecimalEngine.TrySubtract(lmtLineExt, allowTot, out decimal netMinusAllow) &&
                EInvoicingDecimalEngine.TryAdd(netMinusAllow, chargeTot, out decimal expectedTaxExcl) &&
                Math.Abs(parsedTaxExcl - EInvoicingDecimalEngine.RoundHalfToEven2(expectedTaxExcl)) > options.DecimalTolerance)
            {
                findings.Add("BR-CO-13", EInvoicingSeverity.Error, $"{lmtPath}/TaxExclusiveAmount",
                    "TaxExclusiveAmount does not equal reconciled line net amount minus allowances plus charges.");
            }

            if (hasTaxExcl && hasTaxIncl && taxAmountTotal is decimal tt &&
                EInvoicingDecimalEngine.TryAdd(parsedTaxExcl, tt, out decimal expectedTaxIncl) &&
                Math.Abs(parsedTaxIncl - EInvoicingDecimalEngine.RoundHalfToEven2(expectedTaxIncl)) > options.DecimalTolerance)
            {
                findings.Add("BR-CO-15", EInvoicingSeverity.Error, $"{lmtPath}/TaxInclusiveAmount",
                    "TaxInclusiveAmount does not equal TaxExclusiveAmount plus TaxAmount.");
            }

            if (hasTaxIncl && hasPayable &&
                EInvoicingDecimalEngine.TrySubtract(parsedTaxIncl, prepaid, out decimal afterPrepaid) &&
                EInvoicingDecimalEngine.TryAdd(afterPrepaid, rounding, out decimal expectedPayable) &&
                Math.Abs(parsedPayable - EInvoicingDecimalEngine.RoundHalfToEven2(expectedPayable)) > options.DecimalTolerance)
            {
                findings.Add("BR-CO-16", EInvoicingSeverity.Error, $"{lmtPath}/PayableAmount",
                    "PayableAmount does not equal reconciled TaxInclusiveAmount minus prepaid plus rounding.");
            }
        }
        else
        {
            findings.Add("BR-12", EInvoicingSeverity.Error, $"{rootPath}/LegalMonetaryTotal", "LegalMonetaryTotal (BG-22) is required.");
        }

        // Reuse the already-parsed XmlDocument for in-process ISO Schematron xpath2 rules (CXML7015).
        if (options.ValidateSchematron)
        {
            var schOptions = new SchematronValidationOptions
            {
                MaxXPathSteps = options.MaxXPathSteps,
                MaxFindings = options.MaxFindings,
                CancellationToken = cancellationToken,
            };

            SchematronSchema coreSch = EInvoicingSchematronRules.GetUblCore(options.XPath2Options);
            RunSchematron(coreSch, document, schOptions, findings);
            if (profile == EInvoicingProfile.PeppolBis3)
            {
                RunSchematron(EInvoicingSchematronRules.GetPeppolBis3(options.XPath2Options), document, schOptions, findings);
            }
            else if (profile is EInvoicingProfile.XRechnung30 or EInvoicingProfile.XRechnung302)
            {
                RunSchematron(EInvoicingSchematronRules.GetXRechnung(options.XPath2Options), document, schOptions, findings);
            }
        }

        // Sanity checks on fields already extracted (ensures findings even if ValidateSchematron=false).
        if (!options.ValidateSchematron)
        {
            if (string.IsNullOrWhiteSpace(customizationId))
                findings.Add("BR-01", EInvoicingSeverity.Error, $"{rootPath}/CustomizationID", "CustomizationID is required.");
            if (string.IsNullOrWhiteSpace(invoiceId))
                findings.Add("BR-02", EInvoicingSeverity.Error, $"{rootPath}/ID", "Invoice ID is required.");
            if (!EInvoicingDecimalEngine.IsValidIsoDate(issueDate))
                findings.Add("BR-03", EInvoicingSeverity.Error, $"{rootPath}/IssueDate", "IssueDate must be YYYY-MM-DD.");
            if (string.IsNullOrWhiteSpace(typeCode))
                findings.Add("BR-04", EInvoicingSeverity.Error, $"{rootPath}/TypeCode", "Document type code is required.");
            if (!EInvoicingDecimalEngine.IsValidCurrencyCode(currencyCode))
                findings.Add("BR-05", EInvoicingSeverity.Error, $"{rootPath}/DocumentCurrencyCode", "Currency code must be 3 uppercase ISO 4217 letters.");
            if (lineCount == 0)
                findings.Add("BR-16", EInvoicingSeverity.Error, rootPath, "At least one line item is required.");
        }

        return new EInvoicingValidationResult(
            profile,
            findings.Findings,
            lineCount,
            subtotalCount,
            currencyCode,
            taxExcl,
            taxAmountTotal,
            taxIncl,
            payable,
            xadesResult,
            asicResult,
            findings.Truncated);
    }

    private static EInvoicingValidationResult ValidateCiiDocument(
        XmlDocument document,
        XmlElementView root,
        EInvoicingProfile profile,
        EInvoicingValidationOptions options,
        FindingCollector findings,
        XadesVerificationResult? xadesResult,
        AsicVerificationResult? asicResult,
        CancellationToken cancellationToken)
    {
        const string rsm = EInvoicingConstants.CiiRsmNamespace;
        const string ram = EInvoicingConstants.CiiRamNamespace;

        if (!string.Equals(root.NamespaceUri, rsm, StringComparison.Ordinal) ||
            !string.Equals(root.LocalName, "CrossIndustryInvoice", StringComparison.Ordinal))
        {
            findings.Add("CII-ROOT", EInvoicingSeverity.Error, "/", "Expected CrossIndustryInvoice root element in UN/CEFACT CII namespace.");
            return new EInvoicingValidationResult(profile, findings.Findings, xadesResult: xadesResult, asicResult: asicResult, truncated: findings.Truncated);
        }

        XmlElementView? tx = EInvoicingDecimalEngine.GetSingleChildElement(root, "SupplyChainTradeTransaction", rsm, "/CrossIndustryInvoice", "CII-DUP-HEADER", findings, out _);
        int lineCount = 0;
        int taxCount = 0;
        decimal lineSum = 0m;
        bool lineSumValid = true;
        string? currencyCode = null;
        decimal? taxExcl = null;
        decimal? taxAmt = null;
        decimal? taxIncl = null;
        decimal? payable = null;

        if (tx is { } txEl)
        {
            foreach (XmlElementView line in txEl.EnumerateElements("IncludedSupplyChainTradeLineItem", ram))
            {
                cancellationToken.ThrowIfCancellationRequested();
                lineCount++;
                if (lineCount > options.MaxLines)
                {
                    findings.Add("XML-LIMIT", EInvoicingSeverity.Error, "/CrossIndustryInvoice/SupplyChainTradeTransaction/IncludedSupplyChainTradeLineItem", string.Create(CultureInfo.InvariantCulture, $"Line count exceeds MaxLines ({options.MaxLines})."));
                    break;
                }

                if (line.TryGetElement("SpecifiedLineTradeSettlement", out XmlElementView lineSettle, ram) &&
                    lineSettle.TryGetElement("SpecifiedTradeSettlementLineMonetarySummation", out XmlElementView lineMon, ram))
                {
                    string? amtText = EInvoicingDecimalEngine.GetSingleChildText(lineMon, "LineTotalAmount", ram, "/Line", "CII-DUP-LINE", findings, out _);
                    if (!EInvoicingDecimalEngine.TryParseExactDecimal(amtText, out decimal amt))
                    {
                        findings.Add("BR-24", EInvoicingSeverity.Error, "/Line/LineTotalAmount", "LineTotalAmount is not a valid decimal.");
                        lineSumValid = false;
                    }
                    else if (!EInvoicingDecimalEngine.TryAdd(lineSum, amt, out lineSum))
                    {
                        findings.Add("BR-CO-10", EInvoicingSeverity.Error, "/Line/LineTotalAmount", "Sum of CII line totals overflowed decimal range.");
                        lineSumValid = false;
                    }
                }
            }

            XmlElementView? settle = EInvoicingDecimalEngine.GetSingleChildElement(txEl, "ApplicableHeaderTradeSettlement", ram, "/SupplyChainTradeTransaction", "CII-DUP-HEADER", findings, out _);
            if (settle is { } settleEl)
            {
                currencyCode = EInvoicingDecimalEngine.GetSingleChildText(settleEl, "InvoiceCurrencyCode", ram, "/ApplicableHeaderTradeSettlement", "CII-DUP-HEADER", findings, out _);
                decimal taxSum = 0m;
                bool taxSumValid = true;
                foreach (XmlElementView tradeTax in settleEl.EnumerateElements("ApplicableTradeTax", ram))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    taxCount++;
                    if (taxCount > options.MaxTaxSubtotals)
                    {
                        findings.Add("XML-LIMIT", EInvoicingSeverity.Error, "/ApplicableTradeTax", string.Create(CultureInfo.InvariantCulture, $"Tax entry count exceeds MaxTaxSubtotals ({options.MaxTaxSubtotals})."));
                        taxSumValid = false;
                        break;
                    }

                    string? calcText = EInvoicingDecimalEngine.GetSingleChildText(tradeTax, "CalculatedAmount", ram, "/ApplicableTradeTax", "CII-DUP-TAX", findings, out _);
                    string? basisText = EInvoicingDecimalEngine.GetSingleChildText(tradeTax, "BasisAmount", ram, "/ApplicableTradeTax", "CII-DUP-TAX", findings, out _);
                    string? rateText = EInvoicingDecimalEngine.GetSingleChildText(tradeTax, "RateApplicablePercent", ram, "/ApplicableTradeTax", "CII-DUP-TAX", findings, out _);
                    if (EInvoicingDecimalEngine.TryParseExactDecimal(calcText, out decimal calc) &&
                        EInvoicingDecimalEngine.TryParseExactDecimal(basisText, out decimal basis) &&
                        EInvoicingDecimalEngine.TryParseExactDecimal(rateText, out decimal rate))
                    {
                        if (!EInvoicingDecimalEngine.TryComputeVat(basis, rate, out decimal expectedVat))
                        {
                            findings.Add("BR-CO-17", EInvoicingSeverity.Error, "/ApplicableTradeTax", "VAT calculation overflowed decimal range.");
                            taxSumValid = false;
                        }
                        else if (Math.Abs(calc - expectedVat) > options.DecimalTolerance)
                        {
                            findings.Add("BR-CO-17", EInvoicingSeverity.Error, "/ApplicableTradeTax",
                                "CalculatedAmount does not match expected VAT.");
                        }

                        if (!EInvoicingDecimalEngine.TryAdd(taxSum, calc, out taxSum))
                        {
                            findings.Add("BR-CO-14", EInvoicingSeverity.Error, "/ApplicableTradeTax", "Tax sum overflowed decimal range.");
                            taxSumValid = false;
                        }
                    }
                    else
                    {
                        findings.Add("BR-CO-17", EInvoicingSeverity.Error, "/ApplicableTradeTax", "CalculatedAmount, BasisAmount, and RateApplicablePercent must be valid decimals.");
                        taxSumValid = false;
                    }
                }

                XmlElementView? mon = EInvoicingDecimalEngine.GetSingleChildElement(settleEl, "SpecifiedTradeSettlementHeaderMonetarySummation", ram, "/ApplicableHeaderTradeSettlement", "CII-DUP-HEADER", findings, out _);
                if (mon is { } monEl)
                {
                    string? ltaText = EInvoicingDecimalEngine.GetSingleChildText(monEl, "LineTotalAmount", ram, "/MonetarySummation", "CII-DUP-HEADER", findings, out _);
                    string? tbtaText = EInvoicingDecimalEngine.GetSingleChildText(monEl, "TaxBasisTotalAmount", ram, "/MonetarySummation", "CII-DUP-HEADER", findings, out _);
                    string? ttaText = EInvoicingDecimalEngine.GetSingleChildText(monEl, "TaxTotalAmount", ram, "/MonetarySummation", "CII-DUP-HEADER", findings, out _);
                    string? gtaText = EInvoicingDecimalEngine.GetSingleChildText(monEl, "GrandTotalAmount", ram, "/MonetarySummation", "CII-DUP-HEADER", findings, out _);
                    string? dpaText = EInvoicingDecimalEngine.GetSingleChildText(monEl, "DuePayableAmount", ram, "/MonetarySummation", "CII-DUP-HEADER", findings, out _);

                    if (!EInvoicingDecimalEngine.TryParseExactDecimal(ltaText, out decimal lta))
                    {
                        findings.Add("BR-12", EInvoicingSeverity.Error, "/MonetarySummation/LineTotalAmount", "LineTotalAmount is missing or not an exact decimal.");
                    }
                    else if (lineSumValid && Math.Abs(lta - EInvoicingDecimalEngine.RoundHalfToEven2(lineSum)) > options.DecimalTolerance)
                    {
                        findings.Add("BR-CO-10", EInvoicingSeverity.Error, "/MonetarySummation/LineTotalAmount",
                            "LineTotalAmount does not equal sum of line totals.");
                    }

                    if (!EInvoicingDecimalEngine.TryParseExactDecimal(tbtaText, out decimal tbta))
                    {
                        findings.Add("BR-13", EInvoicingSeverity.Error, "/MonetarySummation/TaxBasisTotalAmount", "TaxBasisTotalAmount is missing or not an exact decimal.");
                    }
                    else
                    {
                        taxExcl = tbta;
                    }

                    if (!EInvoicingDecimalEngine.TryParseExactDecimal(ttaText, out decimal tta))
                    {
                        findings.Add("BR-CO-14", EInvoicingSeverity.Error, "/MonetarySummation/TaxTotalAmount", "TaxTotalAmount is missing or not an exact decimal.");
                    }
                    else
                    {
                        taxAmt = tta;
                        if (taxCount > 0 && taxSumValid && Math.Abs(tta - taxSum) > options.DecimalTolerance)
                        {
                            findings.Add("BR-CO-14", EInvoicingSeverity.Error, "/MonetarySummation/TaxTotalAmount",
                                "TaxTotalAmount does not equal sum of trade taxes.");
                        }
                    }

                    if (!EInvoicingDecimalEngine.TryParseExactDecimal(gtaText, out decimal gta))
                    {
                        findings.Add("BR-14", EInvoicingSeverity.Error, "/MonetarySummation/GrandTotalAmount", "GrandTotalAmount is missing or not an exact decimal.");
                    }
                    else
                    {
                        taxIncl = gta;
                        if (taxExcl is decimal ex && taxAmt is decimal txAmt &&
                            EInvoicingDecimalEngine.TryAdd(ex, txAmt, out decimal expectedGrand) &&
                            Math.Abs(gta - EInvoicingDecimalEngine.RoundHalfToEven2(expectedGrand)) > options.DecimalTolerance)
                        {
                            findings.Add("BR-CO-15", EInvoicingSeverity.Error, "/MonetarySummation/GrandTotalAmount",
                                "GrandTotalAmount does not equal TaxBasisTotalAmount plus TaxTotalAmount.");
                        }
                    }

                    if (!EInvoicingDecimalEngine.TryParseExactDecimal(dpaText, out decimal dpa))
                    {
                        findings.Add("BR-15", EInvoicingSeverity.Error, "/MonetarySummation/DuePayableAmount", "DuePayableAmount is missing or not an exact decimal.");
                    }
                    else
                    {
                        payable = dpa;
                    }
                }
                else
                {
                    findings.Add("BR-12", EInvoicingSeverity.Error, "/ApplicableHeaderTradeSettlement/SpecifiedTradeSettlementHeaderMonetarySummation", "Header monetary summation is required.");
                }
            }
        }

        if (options.ValidateSchematron)
        {
            var schOptions = new SchematronValidationOptions
            {
                MaxXPathSteps = options.MaxXPathSteps,
                MaxFindings = options.MaxFindings,
                CancellationToken = cancellationToken,
            };
            RunSchematron(EInvoicingSchematronRules.GetFacturX(options.XPath2Options), document, schOptions, findings);
        }

        return new EInvoicingValidationResult(
            profile,
            findings.Findings,
            lineCount,
            taxCount,
            currencyCode,
            taxExcl,
            taxAmt,
            taxIncl,
            payable,
            xadesResult,
            asicResult,
            findings.Truncated);
    }

    private static EInvoicingValidationResult ValidateFatturaPaDocument(
        XmlElementView root,
        EInvoicingValidationOptions options,
        FindingCollector findings,
        XadesVerificationResult? xadesResult,
        AsicVerificationResult? asicResult,
        CancellationToken cancellationToken)
    {
        if (!string.Equals(root.LocalName, "FatturaElettronica", StringComparison.Ordinal) ||
            !string.Equals(root.NamespaceUri, EInvoicingConstants.FatturaPa12Namespace, StringComparison.Ordinal))
        {
            findings.Add("FPA-ROOT", EInvoicingSeverity.Error, "/", "Expected FatturaElettronica root element in FatturaPA v1.2 namespace.");
            return new EInvoicingValidationResult(EInvoicingProfile.FatturaPa122, findings.Findings, xadesResult: xadesResult, asicResult: asicResult, truncated: findings.Truncated);
        }

        string? version = root.GetAttribute("versione");
        if (version is not ("FPR12" or "FPA12"))
        {
            findings.Add("FPA-VER", EInvoicingSeverity.Error, "/FatturaElettronica/@versione", "Expected 'FPR12' or 'FPA12' version attribute.");
        }

        XmlElementView? header = EInvoicingDecimalEngine.GetSingleChildElement(root, "FatturaElettronicaHeader", string.Empty, "/FatturaElettronica", "FPA-DUP-HEADER", findings, out int headerCount);
        if (headerCount == 0 || header is null)
        {
            findings.Add("FPA-HDR", EInvoicingSeverity.Error, "/FatturaElettronica/FatturaElettronicaHeader", "FatturaElettronicaHeader is required.");
        }

        int lineCount = 0;
        int summaryCount = 0;
        string? currencyCode = null;
        decimal? taxExclTotal = null;
        decimal? taxTotal = null;
        decimal? docTotalAccum = null;

        foreach (XmlElementView body in root.EnumerateElements("FatturaElettronicaBody", string.Empty))
        {
            cancellationToken.ThrowIfCancellationRequested();
            decimal? bodyDocTotal = null;
            if (body.TryGetElement("DatiGenerali", out XmlElementView dg, string.Empty) &&
                dg.TryGetElement("DatiGeneraliDocumento", out XmlElementView dgd, string.Empty))
            {
                currencyCode ??= EInvoicingDecimalEngine.GetSingleChildText(dgd, "Divisa", string.Empty, "/DatiGeneraliDocumento", "FPA-DUP-FIELD", findings, out _);
                string? data = EInvoicingDecimalEngine.GetSingleChildText(dgd, "Data", string.Empty, "/DatiGeneraliDocumento", "FPA-DUP-FIELD", findings, out _);
                if (!EInvoicingDecimalEngine.IsValidIsoDate(data))
                    findings.Add("FPA-DATE", EInvoicingSeverity.Error, "/DatiGeneraliDocumento/Data", "Document date must be YYYY-MM-DD.");
                if (!EInvoicingDecimalEngine.IsValidCurrencyCode(currencyCode))
                    findings.Add("FPA-CCY", EInvoicingSeverity.Error, "/DatiGeneraliDocumento/Divisa", "Currency code must be 3 uppercase ISO 4217 letters.");
                string? totalText = EInvoicingDecimalEngine.GetSingleChildText(dgd, "ImportoTotaleDocumento", string.Empty, "/DatiGeneraliDocumento", "FPA-DUP-FIELD", findings, out int totalCount);
                if (totalCount > 0)
                {
                    if (!EInvoicingDecimalEngine.TryParseExactDecimal(totalText, out decimal parsedDocTot))
                    {
                        findings.Add("FPA-DOC-TOTAL", EInvoicingSeverity.Error, "/DatiGeneraliDocumento/ImportoTotaleDocumento", "ImportoTotaleDocumento is not a valid exact decimal.");
                    }
                    else
                    {
                        bodyDocTotal = parsedDocTot;
                        if (EInvoicingDecimalEngine.TryAdd(docTotalAccum ?? 0m, parsedDocTot, out decimal nextDocAccum))
                            docTotalAccum = nextDocAccum;
                        else
                            findings.Add("FPA-OVERFLOW", EInvoicingSeverity.Error, "/DatiGeneraliDocumento/ImportoTotaleDocumento", "Accumulated ImportoTotaleDocumento overflowed decimal range.");
                    }
                }
            }

            if (!body.TryGetElement("DatiBeniServizi", out XmlElementView dbs, string.Empty))
            {
                findings.Add("FPA-DBS", EInvoicingSeverity.Error, "/FatturaElettronicaBody/DatiBeniServizi", "DatiBeniServizi is required.");
                continue;
            }

            decimal lineSum = 0m;
            foreach (XmlElementView line in dbs.EnumerateElements("DettaglioLinee", string.Empty))
            {
                cancellationToken.ThrowIfCancellationRequested();
                lineCount++;
                if (lineCount > options.MaxLines)
                {
                    findings.Add("XML-LIMIT", EInvoicingSeverity.Error, "/DettaglioLinee", string.Create(CultureInfo.InvariantCulture, $"DettaglioLinee count exceeds MaxLines ({options.MaxLines})."));
                    break;
                }

                string? unitText = EInvoicingDecimalEngine.GetSingleChildText(line, "PrezzoUnitario", string.Empty, "/DettaglioLinee", "FPA-DUP-LINE", findings, out _);
                string? totalText = EInvoicingDecimalEngine.GetSingleChildText(line, "PrezzoTotale", string.Empty, "/DettaglioLinee", "FPA-DUP-LINE", findings, out _);
                string? qtyText = EInvoicingDecimalEngine.GetSingleChildText(line, "Quantita", string.Empty, "/DettaglioLinee", "FPA-DUP-LINE", findings, out int qtyCount);

                if (!EInvoicingDecimalEngine.TryParseExactDecimal(unitText, out decimal unitPrice) ||
                    !EInvoicingDecimalEngine.TryParseExactDecimal(totalText, out decimal lineTotal))
                {
                    findings.Add("FPA-LINE-DEC", EInvoicingSeverity.Error, "/DettaglioLinee", "PrezzoUnitario and PrezzoTotale must be valid decimals.");
                    continue;
                }

                decimal qty = 1m;
                if (qtyCount > 0 && !EInvoicingDecimalEngine.TryParseExactDecimal(qtyText, out qty))
                {
                    findings.Add("FPA-LINE-QTY", EInvoicingSeverity.Error, "/DettaglioLinee/Quantita", "Quantita is not a valid decimal.");
                    continue;
                }

                if (EInvoicingDecimalEngine.TryMultiplyAndRound(unitPrice, qty, out decimal expectedLine) &&
                    Math.Abs(lineTotal - expectedLine) > options.DecimalTolerance)
                {
                    findings.Add("FPA-LINE-TOTAL", EInvoicingSeverity.Error, "/DettaglioLinee/PrezzoTotale",
                        "PrezzoTotale does not match PrezzoUnitario multiplied by Quantita.");
                }

                if (EInvoicingDecimalEngine.TryAdd(lineSum, lineTotal, out decimal nextSum))
                    lineSum = nextSum;
                else
                    findings.Add("FPA-OVERFLOW", EInvoicingSeverity.Error, "/DettaglioLinee/PrezzoTotale", "Sum of DettaglioLinee PrezzoTotale overflowed decimal range.");
            }

            decimal imponibileSum = 0m;
            decimal impostaSum = 0m;
            foreach (XmlElementView sum in dbs.EnumerateElements("DatiRiepilogo", string.Empty))
            {
                cancellationToken.ThrowIfCancellationRequested();
                summaryCount++;
                if (summaryCount > options.MaxTaxSubtotals)
                {
                    findings.Add("XML-LIMIT", EInvoicingSeverity.Error, "/DatiRiepilogo", string.Create(CultureInfo.InvariantCulture, $"DatiRiepilogo count exceeds MaxTaxSubtotals ({options.MaxTaxSubtotals})."));
                    break;
                }

                string? rateText = EInvoicingDecimalEngine.GetSingleChildText(sum, "AliquotaIVA", string.Empty, "/DatiRiepilogo", "FPA-DUP-VAT", findings, out _);
                string? impText = EInvoicingDecimalEngine.GetSingleChildText(sum, "ImponibileImporto", string.Empty, "/DatiRiepilogo", "FPA-DUP-VAT", findings, out _);
                string? taxText = EInvoicingDecimalEngine.GetSingleChildText(sum, "Imposta", string.Empty, "/DatiRiepilogo", "FPA-DUP-VAT", findings, out _);

                if (!EInvoicingDecimalEngine.TryParseExactDecimal(rateText, out decimal rate) ||
                    !EInvoicingDecimalEngine.TryParseExactDecimal(impText, out decimal imponibile) ||
                    !EInvoicingDecimalEngine.TryParseExactDecimal(taxText, out decimal imposta))
                {
                    findings.Add("FPA-VAT-DEC", EInvoicingSeverity.Error, "/DatiRiepilogo", "AliquotaIVA, ImponibileImporto, and Imposta must be valid decimals.");
                    continue;
                }

                if (!EInvoicingDecimalEngine.TryComputeVat(imponibile, rate, out decimal expectedVat))
                {
                    findings.Add("FPA-VAT-01", EInvoicingSeverity.Error, "/DatiRiepilogo/Imposta", "VAT computation overflowed decimal range.");
                }
                else if (Math.Abs(imposta - expectedVat) > options.DecimalTolerance)
                {
                    findings.Add("FPA-VAT-01", EInvoicingSeverity.Error, "/DatiRiepilogo/Imposta",
                        "Imposta does not equal half-to-even VAT.");
                }

                if (EInvoicingDecimalEngine.TryAdd(imponibileSum, imponibile, out decimal nextImp))
                    imponibileSum = nextImp;
                else
                    findings.Add("FPA-OVERFLOW", EInvoicingSeverity.Error, "/DatiRiepilogo/ImponibileImporto", "Sum of DatiRiepilogo ImponibileImporto overflowed decimal range.");

                if (EInvoicingDecimalEngine.TryAdd(impostaSum, imposta, out decimal nextTax))
                    impostaSum = nextTax;
                else
                    findings.Add("FPA-OVERFLOW", EInvoicingSeverity.Error, "/DatiRiepilogo/Imposta", "Sum of DatiRiepilogo Imposta overflowed decimal range.");
            }

            if (lineCount > 0 && summaryCount > 0 && Math.Abs(lineSum - imponibileSum) > options.DecimalTolerance)
            {
                findings.Add("FPA-TAXABLE-SUM", EInvoicingSeverity.Error, "/DatiRiepilogo/ImponibileImporto",
                    "Sum of ImponibileImporto does not equal sum of DettaglioLinee.");
            }

            if (EInvoicingDecimalEngine.TryAdd(taxExclTotal ?? 0m, imponibileSum, out decimal accExcl))
                taxExclTotal = accExcl;
            else
                findings.Add("FPA-OVERFLOW", EInvoicingSeverity.Error, "/DatiRiepilogo/ImponibileImporto", "Accumulated tax-exclusive total overflowed decimal range.");

            if (EInvoicingDecimalEngine.TryAdd(taxTotal ?? 0m, impostaSum, out decimal accTax))
                taxTotal = accTax;
            else
                findings.Add("FPA-OVERFLOW", EInvoicingSeverity.Error, "/DatiRiepilogo/Imposta", "Accumulated VAT total overflowed decimal range.");

            if (bodyDocTotal is decimal dt &&
                EInvoicingDecimalEngine.TryAdd(imponibileSum, impostaSum, out decimal expectedDocTotal) &&
                Math.Abs(dt - expectedDocTotal) > options.DecimalTolerance)
            {
                findings.Add("FPA-DOC-TOTAL", EInvoicingSeverity.Error, "/DatiGeneraliDocumento/ImportoTotaleDocumento",
                    "ImportoTotaleDocumento does not equal reconciled ImponibileImporto plus Imposta.");
            }
        }

        return new EInvoicingValidationResult(
            EInvoicingProfile.FatturaPa122,
            findings.Findings,
            lineCount,
            summaryCount,
            currencyCode,
            taxExclTotal,
            taxTotal,
            taxExclTotal is decimal ex && taxTotal is decimal tx && EInvoicingDecimalEngine.TryAdd(ex, tx, out decimal incl) ? incl : null,
            docTotalAccum,
            xadesResult,
            asicResult,
            findings.Truncated);
    }

    private static string? ExtractUblLineTaxCategoryKey(XmlElementView line)
    {
        if (!line.TryGetElement("Item", out XmlElementView item, EInvoicingConstants.UblCacNamespace))
            return null;
        if (!item.TryGetElement("ClassifiedTaxCategory", out XmlElementView cat, EInvoicingConstants.UblCacNamespace))
            return null;
        string id = cat.GetAttribute("id") ?? string.Empty;
        if (cat.TryGetElement("ID", out XmlElementView idEl, EInvoicingConstants.UblCbcNamespace))
            id = idEl.GetInnerText().Trim();
        string pct = "0";
        if (cat.TryGetElement("Percent", out XmlElementView pctEl, EInvoicingConstants.UblCbcNamespace))
            pct = pctEl.GetInnerText().Trim();
        return EInvoicingDecimalEngine.TryParseExactDecimal(pct, out decimal parsedPct)
            ? FormatTaxCategoryKey(id, parsedPct)
            : string.Concat(id, ":", pct);
    }

    private static string FormatTaxCategoryKey(string id, decimal percent) =>
        string.Concat(id, ":", percent.ToString("0.######", CultureInfo.InvariantCulture));

    private static void RunSchematron(
        SchematronSchema schema,
        XmlDocument document,
        SchematronValidationOptions options,
        FindingCollector findings)
    {
        try
        {
            SchematronReport report = schema.Validate(document, options);
            if (report.Truncated)
                findings.MarkTruncated();
            for (int i = 0; i < report.Findings.Count; i++)
            {
                SchematronFinding sf = report.Findings[i];
                EInvoicingSeverity sev = sf.Severity switch
                {
                    SchematronSeverity.Warning => EInvoicingSeverity.Warning,
                    SchematronSeverity.Information => EInvoicingSeverity.Information,
                    _ => EInvoicingSeverity.Error,
                };
                findings.Add(sf.AssertionId ?? "SCH-RULE", sev, sf.Location, sf.Message);
            }
        }
        catch (Exception ex) when (ex is FormatException or OverflowException or InvalidOperationException or SchematronException or CoreXml.XPath.XmlXPathException)
        {
            findings.Add("SCH-EVAL", EInvoicingSeverity.Error, "/", "Schematron evaluation failed.");
        }
    }

    private static EInvoicingFinding ClassifyXmlError(Exception ex)
    {
        bool isDtd = ex is XmlProcessingException { FailureKind: XmlProcessingFailureKind.DtdProhibited };
        return new EInvoicingFinding(
            isDtd ? "XML-DTD-PROHIBITED" : "XML-SYNTAX",
            EInvoicingSeverity.Error,
            "/",
            isDtd
                ? "XML DTD declarations are prohibited."
                : "XML input is malformed or exceeds configured parsing limits.");
    }
}

/// <summary>Peppol BIS Billing 3.0 UBL profile validator.</summary>
public static class PeppolBis3Profile
{
    /// <summary>Gets the compiled in-process Schematron <c>xpath2</c> rules for Peppol BIS Billing 3.0.</summary>
    public static SchematronSchema GetSchematron() => EInvoicingSchematronRules.PeppolBis3;

    /// <summary>Validates UTF-8 XML against Peppol BIS Billing 3.0 and EN 16931 rules.</summary>
    public static EInvoicingValidationResult Validate(ReadOnlySpan<byte> utf8Xml, EInvoicingValidationOptions? options = null) =>
        En16931Validator.ValidateCore(utf8Xml, EInvoicingProfile.PeppolBis3, requireXRechnung302: false, options, cancellationToken: options?.CancellationToken ?? default);

    /// <summary>Validates an XML string against Peppol BIS Billing 3.0 and EN 16931 rules.</summary>
    public static EInvoicingValidationResult Validate(string xml, EInvoicingValidationOptions? options = null) =>
        En16931Validator.ValidateStringCore(xml, EInvoicingProfile.PeppolBis3, requireXRechnung302: false, options);

    /// <summary>Validates a parsed <see cref="XmlDocument"/> against Peppol BIS Billing 3.0 and EN 16931 rules.</summary>
    public static EInvoicingValidationResult Validate(XmlDocument document, EInvoicingValidationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        EInvoicingValidationOptions effective = options ?? new EInvoicingValidationOptions();
        effective.Validate();
        return En16931Validator.ValidateDocument(document, EInvoicingProfile.PeppolBis3, requireXRechnung302: false, effective, xadesResult: null, asicResult: null, effective.CancellationToken);
    }
}

/// <summary>XRechnung 3.0 / 3.0.2 UBL profile validator enforcing <c>BR-DE-*</c> rules.</summary>
public static class XRechnungProfile
{
    /// <summary>Gets the compiled in-process Schematron <c>xpath2</c> rules for XRechnung 3.0/3.0.2.</summary>
    public static SchematronSchema GetSchematron() => EInvoicingSchematronRules.XRechnung;

    /// <summary>Validates UTF-8 XML against XRechnung 3.0 (or strictly 3.0.2) and EN 16931 rules.</summary>
    public static EInvoicingValidationResult Validate(ReadOnlySpan<byte> utf8Xml, bool require302 = false, EInvoicingValidationOptions? options = null) =>
        En16931Validator.ValidateCore(
            utf8Xml,
            require302 ? EInvoicingProfile.XRechnung302 : EInvoicingProfile.XRechnung30,
            require302,
            options,
            cancellationToken: options?.CancellationToken ?? default);

    /// <summary>Validates an XML string against XRechnung 3.0 (or strictly 3.0.2) and EN 16931 rules.</summary>
    public static EInvoicingValidationResult Validate(string xml, bool require302 = false, EInvoicingValidationOptions? options = null) =>
        En16931Validator.ValidateStringCore(
            xml,
            require302 ? EInvoicingProfile.XRechnung302 : EInvoicingProfile.XRechnung30,
            require302,
            options);

    /// <summary>Validates a parsed <see cref="XmlDocument"/> against XRechnung 3.0 (or strictly 3.0.2) and EN 16931 rules.</summary>
    public static EInvoicingValidationResult Validate(XmlDocument document, bool require302 = false, EInvoicingValidationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        EInvoicingValidationOptions effective = options ?? new EInvoicingValidationOptions();
        effective.Validate();
        return En16931Validator.ValidateDocument(
            document,
            require302 ? EInvoicingProfile.XRechnung302 : EInvoicingProfile.XRechnung30,
            require302,
            effective,
            xadesResult: null,
            asicResult: null,
            effective.CancellationToken);
    }
}

/// <summary>Factur-X / ZUGFeRD CII D22B XML payload validator (PDF/A-3 container handling stays external).</summary>
public static class FacturXXmlProfile
{
    /// <summary>Gets the compiled in-process Schematron <c>xpath2</c> rules for Factur-X CII D22B.</summary>
    public static SchematronSchema GetSchematron() => EInvoicingSchematronRules.FacturX;

    /// <summary>Validates UTF-8 CII D22B XML against Factur-X EN 16931 rules.</summary>
    public static EInvoicingValidationResult Validate(ReadOnlySpan<byte> utf8Xml, EInvoicingValidationOptions? options = null) =>
        En16931Validator.ValidateCore(utf8Xml, EInvoicingProfile.FacturXCiiD22B, requireXRechnung302: false, options, cancellationToken: options?.CancellationToken ?? default);

    /// <summary>Validates a CII D22B XML string against Factur-X EN 16931 rules.</summary>
    public static EInvoicingValidationResult Validate(string xml, EInvoicingValidationOptions? options = null) =>
        En16931Validator.ValidateStringCore(xml, EInvoicingProfile.FacturXCiiD22B, requireXRechnung302: false, options);

    /// <summary>Validates a parsed CII D22B <see cref="XmlDocument"/> against Factur-X EN 16931 rules.</summary>
    public static EInvoicingValidationResult Validate(XmlDocument document, EInvoicingValidationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        EInvoicingValidationOptions effective = options ?? new EInvoicingValidationOptions();
        effective.Validate();
        return En16931Validator.ValidateDocument(document, EInvoicingProfile.FacturXCiiD22B, requireXRechnung302: false, effective, xadesResult: null, asicResult: null, effective.CancellationToken);
    }
}

/// <summary>Italian FatturaPA v1.2.2 XML payload validator (CAdES <c>.p7m</c> wrapping stays external).</summary>
public static class FatturaPa122Validator
{
    /// <summary>Validates UTF-8 FatturaPA v1.2.2 XML.</summary>
    public static EInvoicingValidationResult Validate(ReadOnlySpan<byte> utf8Xml, EInvoicingValidationOptions? options = null) =>
        En16931Validator.ValidateCore(utf8Xml, EInvoicingProfile.FatturaPa122, requireXRechnung302: false, options, cancellationToken: options?.CancellationToken ?? default);

    /// <summary>Validates a FatturaPA v1.2.2 XML string.</summary>
    public static EInvoicingValidationResult Validate(string xml, EInvoicingValidationOptions? options = null) =>
        En16931Validator.ValidateStringCore(xml, EInvoicingProfile.FatturaPa122, requireXRechnung302: false, options);

    /// <summary>Validates a parsed FatturaPA v1.2.2 <see cref="XmlDocument"/>.</summary>
    public static EInvoicingValidationResult Validate(XmlDocument document, EInvoicingValidationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        EInvoicingValidationOptions effective = options ?? new EInvoicingValidationOptions();
        effective.Validate();
        return En16931Validator.ValidateDocument(document, EInvoicingProfile.FatturaPa122, requireXRechnung302: false, effective, xadesResult: null, asicResult: null, effective.CancellationToken);
    }
}
