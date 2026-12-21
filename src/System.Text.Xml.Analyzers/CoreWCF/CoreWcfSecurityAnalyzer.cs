using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace System.Text.Xml.Analyzers.CoreWCF;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class CoreWcfSecurityAnalyzer : DiagnosticAnalyzer
{
    public const string FixKindProperty = "FixKind";
    public const string FixKindSetWsTrust14 = "SetWsTrust14";

    private static readonly ImmutableHashSet<string> s_securityMiddlewareMethods = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "UseSystemTextXmlXuaSecurity",
        "UseSystemTextXmlWsSecurity",
        "UseSystemTextXmlSoapAttachments");

    private static readonly DiagnosticDescriptor s_middlewareAfterServiceModelRule = new(
        DiagnosticIds.SecurityMiddlewareRegisteredAfterServiceModel,
        "Register System.Text.Xml.CoreWCF.Security middleware before UseServiceModel",
        "'{0}' is registered after 'UseServiceModel'; register SOAP security middleware BEFORE 'UseServiceModel' so requests cannot bypass validation",
        DiagnosticCategories.Security,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.SecurityMiddlewareRegisteredAfterServiceModel));

    private static readonly DiagnosticDescriptor s_undisposedSoapSecResourceRule = new(
        DiagnosticIds.UndisposedSoapSecurityResource,
        "Dispose ValidatedSoapEnvelope, ValidatedSoapAttachmentPackage, or VerifiedSoapAttachment",
        "Dispose '{0}' with 'using' so sensitive buffers are zeroed and spilled staging files are deleted",
        DiagnosticCategories.Security,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.UndisposedSoapSecurityResource));

    private static readonly DiagnosticDescriptor s_invalidSoapSecOptionsRule = new(
        DiagnosticIds.InvalidSoapSecurityOptions,
        "Invalid or incomplete System.Text.Xml.CoreWCF.Security configuration",
        "{0}",
        DiagnosticCategories.Usage,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.InvalidSoapSecurityOptions));

    private static readonly DiagnosticDescriptor s_missingReplayCacheRule = new(
        DiagnosticIds.MissingSharedReplayCache,
        "Configure a shared ReplayCache for SOAP security validation options",
        "Constructing '{0}' per call without an explicit shared ReplayCache creates an isolated cache per instance and disables replay protection",
        DiagnosticCategories.Security,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.MissingSharedReplayCache));

    private static readonly DiagnosticDescriptor s_weakenedTrustScopeRule = new(
        DiagnosticIds.WeakenedSoapSecurityTrustScope,
        "Review SOAP security trust policy and body-protection scope",
        "{0}",
        DiagnosticCategories.Security,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.WeakenedSoapSecurityTrustScope));

    private static readonly DiagnosticDescriptor s_reparsingWsTrustRule = new(
        DiagnosticIds.ReparsingWsTrustAssertionWithDom,
        "Use WsTrustSerializer.ExtractIssuedSaml2AssertionUtf8 instead of reparsing with DOM",
        "Use 'WsTrustSerializer.ExtractIssuedSaml2AssertionUtf8' instead of reparsing WS-Trust RSTR/RSTRC with DOM, which can mutate XMLDSig whitespace",
        DiagnosticCategories.Security,
        DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.ReparsingWsTrustAssertionWithDom));

    private static readonly DiagnosticDescriptor s_migrateStockCoreWcfSecRule = new(
        DiagnosticIds.MigrateStockCoreWcfSecurity,
        "Migrate stock CoreWCF message security or manual SAML validation to System.Text.Xml.CoreWCF.Security",
        "{0}",
        DiagnosticCategories.Migration,
        DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.MigrateStockCoreWcfSecurity));

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
    [
        s_middlewareAfterServiceModelRule,
        s_undisposedSoapSecResourceRule,
        s_invalidSoapSecOptionsRule,
        s_missingReplayCacheRule,
        s_weakenedTrustScopeRule,
        s_reparsingWsTrustRule,
        s_migrateStockCoreWcfSecRule,
    ];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterCompilationStartAction(static startContext =>
        {
            var symbols = new WellKnownSymbols(startContext.Compilation);
            INamedTypeSymbol? xuaOpts = startContext.Compilation.GetTypeByMetadataName("System.Text.Xml.CoreWCF.Security.XuaSamlValidationOptions");
            INamedTypeSymbol? wsSecOpts = startContext.Compilation.GetTypeByMetadataName("System.Text.Xml.CoreWCF.Security.WsSecuritySoapValidationOptions");
            INamedTypeSymbol? wsProtOpts = startContext.Compilation.GetTypeByMetadataName("System.Text.Xml.CoreWCF.Security.WsSecuritySoapProtectionOptions");
            INamedTypeSymbol? attachValOpts = startContext.Compilation.GetTypeByMetadataName("System.Text.Xml.CoreWCF.Security.SoapAttachmentValidationOptions");
            INamedTypeSymbol? attachInput = startContext.Compilation.GetTypeByMetadataName("System.Text.Xml.CoreWCF.Security.SoapAttachmentInput");
            INamedTypeSymbol? wsTrustRst = startContext.Compilation.GetTypeByMetadataName("System.Text.Xml.CoreWCF.Security.WsTrustRequestSecurityToken");
            INamedTypeSymbol? wsTrustSerializer = startContext.Compilation.GetTypeByMetadataName("System.Text.Xml.CoreWCF.Security.WsTrustSerializer");
            INamedTypeSymbol? validatedEnvelope = startContext.Compilation.GetTypeByMetadataName("System.Text.Xml.CoreWCF.Security.ValidatedSoapEnvelope");
            INamedTypeSymbol? validatedPackage = startContext.Compilation.GetTypeByMetadataName("System.Text.Xml.CoreWCF.Security.ValidatedSoapAttachmentPackage");
            INamedTypeSymbol? verifiedAttachment = startContext.Compilation.GetTypeByMetadataName("System.Text.Xml.CoreWCF.Security.VerifiedSoapAttachment");
            INamedTypeSymbol? saml2Handler = startContext.Compilation.GetTypeByMetadataName("Microsoft.IdentityModel.Tokens.Saml2.Saml2SecurityTokenHandler");
            INamedTypeSymbol? securityModeEnum = startContext.Compilation.GetTypeByMetadataName("CoreWCF.SecurityMode");

            bool hasStxSec = symbols.StxCoreWcfSecurityExtensions is not null
                || xuaOpts is not null
                || wsSecOpts is not null
                || wsTrustRst is not null
                || validatedEnvelope is not null;

            if (!hasStxSec && saml2Handler is null && securityModeEnum is null)
            {
                return;
            }

            startContext.RegisterOperationAction(
                ctx => AnalyzeObjectCreation(ctx, xuaOpts, wsSecOpts, wsProtOpts, attachValOpts, attachInput, wsTrustRst, saml2Handler),
                OperationKind.ObjectCreation);

            if (securityModeEnum is not null)
            {
                startContext.RegisterOperationAction(ctx =>
                {
                    var fieldRef = (IFieldReferenceOperation)ctx.Operation;
                    if (SymbolEqualityComparer.Default.Equals(fieldRef.Field.ContainingType, securityModeEnum)
                        && string.Equals(fieldRef.Field.Name, "Message", StringComparison.Ordinal))
                    {
                        ctx.ReportDiagnostic(Diagnostic.Create(
                            s_migrateStockCoreWcfSecRule,
                            fieldRef.Syntax.GetLocation(),
                            "Consider migrating stock CoreWCF 'SecurityMode.Message' to pre-dispatch 'UseSystemTextXmlWsSecurity' for streaming UTF-8 WS-Security validation"));
                    }
                }, OperationKind.FieldReference);
            }

            if (hasStxSec)
            {
                startContext.RegisterOperationBlockAction(
                    ctx => AnalyzeBlockPatterns(ctx, symbols, validatedEnvelope, validatedPackage, verifiedAttachment, wsTrustSerializer));
            }
        });
    }

    private static void AnalyzeObjectCreation(
        OperationAnalysisContext context,
        INamedTypeSymbol? xuaOpts,
        INamedTypeSymbol? wsSecOpts,
        INamedTypeSymbol? wsProtOpts,
        INamedTypeSymbol? attachValOpts,
        INamedTypeSymbol? attachInput,
        INamedTypeSymbol? wsTrustRst,
        INamedTypeSymbol? saml2Handler)
    {
        var creation = (IObjectCreationOperation)context.Operation;
        INamedTypeSymbol? createdType = creation.Type as INamedTypeSymbol;
        if (createdType is null)
        {
            return;
        }

        // STX5016: new Saml2SecurityTokenHandler()
        if (saml2Handler is not null && SymbolEqualityComparer.Default.Equals(createdType, saml2Handler))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_migrateStockCoreWcfSecRule,
                creation.Syntax.GetLocation(),
                "Consider migrating manual 'Saml2SecurityTokenHandler' SOAP validation to 'UseSystemTextXmlXuaSecurity' / 'XuaSamlAssertionValidator'"));
            return;
        }

        bool isXua = xuaOpts is not null && SymbolEqualityComparer.Default.Equals(createdType, xuaOpts);
        bool isWsSec = wsSecOpts is not null && SymbolEqualityComparer.Default.Equals(createdType, wsSecOpts);
        bool isWsProt = wsProtOpts is not null && SymbolEqualityComparer.Default.Equals(createdType, wsProtOpts);
        bool isAttachVal = attachValOpts is not null && SymbolEqualityComparer.Default.Equals(createdType, attachValOpts);
        bool isAttachInput = attachInput is not null && SymbolEqualityComparer.Default.Equals(createdType, attachInput);
        bool isWsTrustRst = wsTrustRst is not null && SymbolEqualityComparer.Default.Equals(createdType, wsTrustRst);

        if (!isXua && !isWsSec && !isWsProt && !isAttachVal && !isAttachInput && !isWsTrustRst)
        {
            return;
        }

        var assignments = new Dictionary<string, ISimpleAssignmentOperation>(StringComparer.Ordinal);
        if (creation.Initializer is not null)
        {
            foreach (IOperation init in creation.Initializer.Initializers)
            {
                if (init is ISimpleAssignmentOperation { Target: IPropertyReferenceOperation propRef } assign)
                {
                    assignments[propRef.Property.Name] = assign;
                }
            }
        }

        // STX5013: Per-request / non-cached validation options without explicit non-null ReplayCache
        if ((isXua || isWsSec || isAttachVal)
            && (!assignments.TryGetValue("ReplayCache", out ISimpleAssignmentOperation? replayAssign)
                || IsConstantNull(replayAssign.Value))
            && IsConstructedInsideMethodOrLoop(creation, context.ContainingSymbol))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_missingReplayCacheRule,
                creation.Syntax.GetLocation(),
                createdType.Name));
        }

        // STX5012: Common options checks (ProtectedPathPrefixes, ClockSkew)
        if (isXua || isWsSec || isAttachVal)
        {
            CheckProtectedPathPrefixes(context, assignments);
            CheckClockSkew(context, assignments);
        }

        // STX5012 & STX5014 for XuaSamlValidationOptions
        if (isXua)
        {
            if (assignments.TryGetValue("AllowedSubjectConfirmationMethods", out ISimpleAssignmentOperation? confAssign)
                && ContainsSenderVouches(confAssign.Value)
                && (!assignments.TryGetValue("SenderVouchesAttestingEntityTrustPolicy", out ISimpleAssignmentOperation? attestPolicyAssign)
                    || IsConstantNull(attestPolicyAssign.Value)))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_weakenedTrustScopeRule,
                    confAssign.Syntax.GetLocation(),
                    "Allowing SenderVouches without configuring 'SenderVouchesAttestingEntityTrustPolicy' weakens attesting-entity verification"));
            }

            if (assignments.TryGetValue("RequireMustUnderstand", out ISimpleAssignmentOperation? muAssign)
                && IsConstantBool(muAssign.Value, false))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_weakenedTrustScopeRule,
                    muAssign.Syntax.GetLocation(),
                    "Setting RequireMustUnderstand = false weakens SOAP security header enforcement"));
            }
        }

        // STX5012 & STX5014 for WsSecuritySoapValidationOptions
        if (isWsSec)
        {
            if (assignments.TryGetValue("RequireHttpContentTypeActionMatch", out ISimpleAssignmentOperation? actionAssign)
                && IsConstantBool(actionAssign.Value, false))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_weakenedTrustScopeRule,
                    actionAssign.Syntax.GetLocation(),
                    "Setting RequireHttpContentTypeActionMatch = false weakens SOAPAction and Content-Type binding against action-spoofing attacks"));
            }
            if (assignments.TryGetValue("Profile", out ISimpleAssignmentOperation? profAssign)
                && IsSignThenEncryptProfile(profAssign.Value)
                && !assignments.ContainsKey("DecryptionKeyResolver"))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_invalidSoapSecOptionsRule,
                    profAssign.Syntax.GetLocation(),
                    "SignThenEncrypt WS-Security profile requires 'DecryptionKeyResolver' on WsSecuritySoapValidationOptions"));
            }

            if (assignments.TryGetValue("RequireXuaAssertion", out ISimpleAssignmentOperation? reqXua)
                && reqXua.Value.ConstantValue is { HasValue: true, Value: true }
                && !assignments.ContainsKey("XuaValidator"))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_invalidSoapSecOptionsRule,
                    reqXua.Syntax.GetLocation(),
                    "Setting 'RequireXuaAssertion = true' requires configuring 'XuaValidator'"));
            }
        }

        // STX5012 for WsSecuritySoapProtectionOptions
        if (isWsProt
            && assignments.TryGetValue("Profile", out ISimpleAssignmentOperation? protProf)
            && IsSignThenEncryptProfile(protProf.Value)
            && !assignments.ContainsKey("EncryptionRecipient"))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_invalidSoapSecOptionsRule,
                protProf.Syntax.GetLocation(),
                "SignThenEncrypt WS-Security profile requires 'EncryptionRecipient' on WsSecuritySoapProtectionOptions"));
        }

        // STX5012 for SoapAttachmentInput (both or neither PayloadBytes/PayloadStream)
        if (isAttachInput)
        {
            bool hasBytes = assignments.TryGetValue("PayloadBytes", out ISimpleAssignmentOperation? pb)
                && pb.Value.ConstantValue is not { HasValue: true, Value: null };
            bool hasStream = assignments.TryGetValue("PayloadStream", out ISimpleAssignmentOperation? ps)
                && ps.Value.ConstantValue is not { HasValue: true, Value: null };
            if (hasBytes == hasStream)
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_invalidSoapSecOptionsRule,
                    creation.Syntax.GetLocation(),
                    "SoapAttachmentInput must set exactly one of 'PayloadBytes' or 'PayloadStream'"));
            }
        }

        // STX5012 for WsTrustRequestSecurityToken (ActAsRawXmlUtf8 requires WsTrustVersion.WsTrust14)
        if (isWsTrustRst && assignments.ContainsKey("ActAsRawXmlUtf8"))
        {
            bool explicitWsTrust14 = assignments.TryGetValue("Version", out ISimpleAssignmentOperation? verAssign)
                && verAssign.Value.ConstantValue is { HasValue: true, Value: int v }
                && v == 1;
            if (!explicitWsTrust14)
            {
                ImmutableDictionary<string, string?> props = ImmutableDictionary<string, string?>.Empty
                    .Add(FixKindProperty, FixKindSetWsTrust14);
                context.ReportDiagnostic(Diagnostic.Create(
                    s_invalidSoapSecOptionsRule,
                    creation.Syntax.GetLocation(),
                    props,
                    "WsTrustRequestSecurityToken.ActAsRawXmlUtf8 requires 'Version = WsTrustVersion.WsTrust14'"));
            }
        }
    }

    private static void AnalyzeBlockPatterns(
        OperationBlockAnalysisContext context,
        WellKnownSymbols symbols,
        INamedTypeSymbol? validatedEnvelope,
        INamedTypeSymbol? validatedPackage,
        INamedTypeSymbol? verifiedAttachment,
        INamedTypeSymbol? wsTrustSerializer)
    {
        foreach (IOperation block in context.OperationBlocks)
        {
            IInvocationOperation? useServiceModelCall = null;
            List<IInvocationOperation>? secMiddlewareCalls = null;
            bool hasXuaMiddleware = false;
            bool hasWsSecMiddleware = false;
            bool hasWsTrustCall = false;

            foreach (IOperation op in block.DescendantsAndSelf())
            {
                if (op is IInvocationOperation inv)
                {
                    if (string.Equals(inv.TargetMethod.Name, "UseServiceModel", StringComparison.Ordinal))
                    {
                        useServiceModelCall ??= inv;
                    }
                    else if (symbols.StxCoreWcfSecurityExtensions is not null
                        && SymbolEqualityComparer.Default.Equals(inv.TargetMethod.ContainingType, symbols.StxCoreWcfSecurityExtensions)
                        && s_securityMiddlewareMethods.Contains(inv.TargetMethod.Name))
                    {
                        (secMiddlewareCalls ??= []).Add(inv);
                        if (string.Equals(inv.TargetMethod.Name, "UseSystemTextXmlXuaSecurity", StringComparison.Ordinal))
                        {
                            hasXuaMiddleware = true;
                        }
                        else if (string.Equals(inv.TargetMethod.Name, "UseSystemTextXmlWsSecurity", StringComparison.Ordinal))
                        {
                            hasWsSecMiddleware = true;
                        }
                    }
                    else if (wsTrustSerializer is not null
                        && SymbolEqualityComparer.Default.Equals(inv.TargetMethod.ContainingType, wsTrustSerializer))
                    {
                        hasWsTrustCall = true;
                    }
                }
                else if (op is IVariableDeclarationGroupOperation varGroup
                    && varGroup.Syntax is LocalDeclarationStatementSyntax localDecl
                    && localDecl.UsingKeyword.IsKind(SyntaxKind.None)
                    && varGroup.Parent is not (IUsingDeclarationOperation or IUsingOperation))
                {
                    foreach (IVariableDeclarationOperation decl in varGroup.Declarations)
                    {
                        foreach (IVariableDeclaratorOperation declarator in decl.Declarators)
                        {
                            if (declarator.Initializer?.Value is null)
                            {
                                continue;
                            }

                            ITypeSymbol t = declarator.Symbol.Type;
                            bool isTracked = (validatedEnvelope is not null && SymbolEqualityComparer.Default.Equals(t, validatedEnvelope))
                                || (validatedPackage is not null && SymbolEqualityComparer.Default.Equals(t, validatedPackage))
                                || (verifiedAttachment is not null && SymbolEqualityComparer.Default.Equals(t, verifiedAttachment));
                            if (isTracked && !IsLocalDisposedOrEscapes(declarator.Symbol, block))
                            {
                                context.ReportDiagnostic(Diagnostic.Create(
                                    s_undisposedSoapSecResourceRule,
                                    localDecl.GetLocation(),
                                    t.Name));
                            }
                        }
                    }
                }
            }

            // STX5010: Security middleware registered AFTER UseServiceModel (both sequential statements and fluent chaining)
            if (useServiceModelCall is not null && secMiddlewareCalls is not null)
            {
                int serviceModelPos = useServiceModelCall.Syntax.SpanStart;
                foreach (IInvocationOperation secCall in secMiddlewareCalls)
                {
                    bool isAfter = secCall.Syntax.SpanStart > serviceModelPos
                        || IsChainedAfter(secCall, useServiceModelCall);
                    if (isAfter)
                    {
                        context.ReportDiagnostic(Diagnostic.Create(
                            s_middlewareAfterServiceModelRule,
                            secCall.Syntax.GetLocation(),
                            secCall.TargetMethod.Name));
                    }
                }
            }

            // STX5014: UseSystemTextXmlXuaSecurity without UseSystemTextXmlWsSecurity
            if (hasXuaMiddleware && !hasWsSecMiddleware && secMiddlewareCalls is not null)
            {
                IInvocationOperation xuaCall = secMiddlewareCalls.First(
                    static c => string.Equals(c.TargetMethod.Name, "UseSystemTextXmlXuaSecurity", StringComparison.Ordinal));
                context.ReportDiagnostic(Diagnostic.Create(
                    s_weakenedTrustScopeRule,
                    xuaCall.Syntax.GetLocation(),
                    "UseSystemTextXmlXuaSecurity alone validates the SAML assertion only (SoapBodyIsProtected == false); combine with UseSystemTextXmlWsSecurity when SOAP body integrity is required"));
            }

            // STX5015: Reparsing WS-Trust RSTR/RSTRC with XmlDocument/XDocument instead of ExtractIssuedSaml2AssertionUtf8
            if (hasWsTrustCall)
            {
                foreach (IOperation op in block.Descendants())
                {
                    if (op is IObjectCreationOperation docCtor
                        && symbols.BclXmlDocument is not null
                        && SymbolEqualityComparer.Default.Equals(docCtor.Type, symbols.BclXmlDocument))
                    {
                        context.ReportDiagnostic(Diagnostic.Create(s_reparsingWsTrustRule, docCtor.Syntax.GetLocation()));
                    }
                    else if (op is IInvocationOperation xdocParse
                        && symbols.BclXDocument is not null
                        && SymbolEqualityComparer.Default.Equals(xdocParse.TargetMethod.ContainingType, symbols.BclXDocument)
                        && string.Equals(xdocParse.TargetMethod.Name, "Parse", StringComparison.Ordinal))
                    {
                        context.ReportDiagnostic(Diagnostic.Create(s_reparsingWsTrustRule, xdocParse.Syntax.GetLocation()));
                    }
                }
            }
        }
    }

    private static void CheckProtectedPathPrefixes(
        OperationAnalysisContext context,
        Dictionary<string, ISimpleAssignmentOperation> assignments)
    {
        if (!assignments.TryGetValue("ProtectedPathPrefixes", out ISimpleAssignmentOperation? prefixAssign))
        {
            return;
        }

        foreach (IOperation child in prefixAssign.Value.DescendantsAndSelf())
        {
            if (child.ConstantValue is { HasValue: true, Value: string prefix }
                && (prefix.Length == 0 || prefix[0] != '/'))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_invalidSoapSecOptionsRule,
                    child.Syntax.GetLocation(),
                    $"ProtectedPathPrefixes entry '{prefix}' must start with '/'"));
            }
        }
    }

    private static void CheckClockSkew(
        OperationAnalysisContext context,
        Dictionary<string, ISimpleAssignmentOperation> assignments)
    {
        if (!assignments.TryGetValue("ClockSkew", out ISimpleAssignmentOperation? skewAssign))
        {
            return;
        }

        IOperation val = UnwrapConversion(skewAssign.Value);
        if (val is IFieldReferenceOperation fieldRef
            && IsSystemTimeSpan(fieldRef.Field.ContainingType)
            && fieldRef.Field.Name is "MaxValue" or "MinValue")
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_invalidSoapSecOptionsRule,
                skewAssign.Syntax.GetLocation(),
                "ClockSkew must be between 0 and 15 minutes"));
            return;
        }

        if (val is IInvocationOperation tsCall
            && IsSystemTimeSpan(tsCall.TargetMethod.ContainingType)
            && tsCall.Arguments.Length == 1
            && tsCall.Arguments[0].Value.ConstantValue is { HasValue: true } cv)
        {
            double raw = Convert.ToDouble(cv.Value, System.Globalization.CultureInfo.InvariantCulture);
            double minutes = tsCall.TargetMethod.Name switch
            {
                "FromMinutes" => raw,
                "FromSeconds" => raw / 60.0,
                "FromMilliseconds" => raw / 60_000.0,
                "FromTicks" => raw / (60.0 * TimeSpan.TicksPerSecond),
                "FromHours" => raw * 60.0,
                "FromDays" => raw * 1440.0,
                _ => 5.0,
            };

            if (minutes < 0 || minutes > 15.0)
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_invalidSoapSecOptionsRule,
                    skewAssign.Syntax.GetLocation(),
                    "ClockSkew must be between 0 and 15 minutes"));
            }
        }
    }

    private static bool IsSystemTimeSpan(INamedTypeSymbol? type) =>
        type is { Name: "TimeSpan", Arity: 0, ContainingType: null, ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true } };

    private static bool ContainsSenderVouches(IOperation op)
    {
        if (op.ConstantValue is { HasValue: true, Value: int bits })
        {
            return (bits & 4) != 0;
        }

        foreach (IOperation child in op.DescendantsAndSelf())
        {
            string? name = child switch
            {
                IFieldReferenceOperation fieldRef => fieldRef.Field.Name,
                IPropertyReferenceOperation propRef => propRef.Property.Name,
                ILocalReferenceOperation localRef => localRef.Local.Name,
                IParameterReferenceOperation paramRef => paramRef.Parameter.Name,
                IInvocationOperation inv => inv.TargetMethod.Name,
                _ => null,
            };
            if (name is not null && name.IndexOf("SenderVouches", StringComparison.Ordinal) >= 0)
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsSignThenEncryptProfile(IOperation op)
    {
        foreach (IOperation child in op.DescendantsAndSelf())
        {
            string? name = child switch
            {
                IFieldReferenceOperation fieldRef => fieldRef.Field.Name,
                IPropertyReferenceOperation propRef => propRef.Property.Name,
                ILocalReferenceOperation localRef => localRef.Local.Name,
                IParameterReferenceOperation paramRef => paramRef.Parameter.Name,
                IInvocationOperation inv => inv.TargetMethod.Name,
                _ => null,
            };
            if (name is not null
                && (name.IndexOf("SignedAndEncrypted", StringComparison.Ordinal) >= 0
                    || name.IndexOf("SignThenEncrypt", StringComparison.Ordinal) >= 0))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsChainedAfter(IInvocationOperation outer, IInvocationOperation inner)
    {
        if (outer.Arguments.Length > 0)
        {
            foreach (IOperation child in outer.Arguments[0].Value.DescendantsAndSelf())
            {
                if (ReferenceEquals(child, inner))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool IsConstructedInsideMethodOrLoop(IObjectCreationOperation creation, ISymbol containingSymbol)
    {
        // Startup middleware registration helpers (e.g., app.UseSystemTextXmlXuaSecurity(new XuaSamlValidationOptions ...)) run once at startup
        if (creation.Parent is IArgumentOperation { Parent: IInvocationOperation parentCall }
            && s_securityMiddlewareMethods.Contains(parentCall.TargetMethod.Name))
        {
            return false;
        }

        for (SyntaxNode? cur = creation.Syntax.Parent; cur is not null; cur = cur.Parent)
        {
            if (cur is FieldDeclarationSyntax)
            {
                return false;
            }

            if (cur is ForStatementSyntax or ForEachStatementSyntax or WhileStatementSyntax or DoStatementSyntax)
            {
                return true;
            }

            if (cur is MethodDeclarationSyntax m)
            {
                string name = m.Identifier.ValueText;
                if (name is "Configure" or "ConfigureServices" or "Main")
                {
                    return false;
                }

                if (containingSymbol is IMethodSymbol methodSym)
                {
                    foreach (IParameterSymbol p in methodSym.Parameters)
                    {
                        string pt = p.Type.ToDisplayString();
                        if (pt is "Microsoft.AspNetCore.Builder.IApplicationBuilder"
                            or "Microsoft.AspNetCore.Builder.WebApplication"
                            or "Microsoft.Extensions.DependencyInjection.IServiceCollection")
                        {
                            return false;
                        }
                    }
                }

                return true;
            }
        }

        return false;
    }

    private static bool IsLocalDisposedOrEscapes(ILocalSymbol local, IOperation rootBlock)
    {
        foreach (IOperation op in rootBlock.Descendants())
        {
            if (op is not ILocalReferenceOperation localRef
                || !SymbolEqualityComparer.Default.Equals(localRef.Local, local))
            {
                continue;
            }

            IOperation? parent = localRef.Parent;
            while (parent is IConversionOperation)
            {
                parent = parent.Parent;
            }

            if (parent is IReturnOperation or IArgumentOperation or IUsingOperation or IUsingDeclarationOperation)
            {
                return true;
            }

            if (parent is ISimpleAssignmentOperation assign
                && ((assign.Target is not IDiscardOperation && ReferenceEquals(UnwrapConversion(assign.Value), localRef))
                    || ReferenceEquals(UnwrapConversion(assign.Target), localRef)))
            {
                return true;
            }

            if (parent is IConditionalAccessOperation condAccess
                && condAccess.WhenNotNull is IInvocationOperation condInv
                && condInv.TargetMethod.Name is "Dispose" or "DisposeAsync")
            {
                return true;
            }

            if (parent is IInvocationOperation inv
                && inv.Instance is not null
                && ReferenceEquals(UnwrapConversion(inv.Instance), localRef)
                && inv.TargetMethod.Name is "Dispose" or "DisposeAsync")
            {
                return true;
            }
        }

        return false;
    }

    private static IOperation UnwrapConversion(IOperation op)
    {
        while (op is IConversionOperation conv)
        {
            op = conv.Operand;
        }

        return op;
    }

    private static bool IsConstantNull(IOperation op) =>
        UnwrapConversion(op).ConstantValue is { HasValue: true, Value: null };

    private static bool IsConstantBool(IOperation op, bool expected) =>
        UnwrapConversion(op).ConstantValue is { HasValue: true, Value: bool b } && b == expected;
}
