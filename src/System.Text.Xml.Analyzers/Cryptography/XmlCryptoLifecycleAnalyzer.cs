using System.Collections.Immutable;
using System.Text.Xml.Analyzers.Core;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace System.Text.Xml.Analyzers.Cryptography;

/// <summary>
/// Analyzes XML cryptography lifecycle governance rules (<c>STX9001</c>–<c>STX9005</c>):
/// deprecated Stage-2 presets, classical key floors below RSA-3072 / P-384, deprecated classical algorithms,
/// legacy-compatibility dependencies, and RSASSA-PKCS1-v1_5 upgrade guidance.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class XmlCryptoLifecycleAnalyzer : DiagnosticAnalyzer
{
    public const string FixKindProperty = "FixKind";
    public const string ReplacementNameProperty = "ReplacementName";
    public const string FixKindReplaceMember = "ReplaceMember";
    public const string FixKindRaiseRsaLiteral = "RaiseRsaLiteral";

    private const string LifecycleAttributeMetadataName = "System.Text.Xml.Cryptography.XmlAlgorithmLifecycleAttribute";
    private const string LegacyNamespacePrefix = "System.Text.Xml.Cryptography.Legacy";

    private static readonly DiagnosticDescriptor s_deprecatedProfileRule = new(
        DiagnosticIds.DeprecatedXmlSecurityProfile,
        "Deprecated Stage-2 XML security profile preset; migrate to strict classical replacement",
        "Profile preset '{0}' is deprecated (Stage 2 LegacyCompat); migrate to '{1}'",
        DiagnosticCategories.Security,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.DeprecatedXmlSecurityProfile));

    private static readonly DiagnosticDescriptor s_keyBelowStrictFloorRule = new(
        DiagnosticIds.ClassicalKeyBelowStrictFloor,
        "Classical RSA or elliptic-curve key below strict classical floor (RSA-3072 / P-384)",
        "{0}",
        DiagnosticCategories.Security,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.ClassicalKeyBelowStrictFloor));

    private static readonly DiagnosticDescriptor s_deprecatedAlgorithmRule = new(
        DiagnosticIds.DeprecatedXmlCryptoAlgorithm,
        "Deprecated or weak classical XML cryptographic algorithm enum usage",
        "Algorithm '{0}' is deprecated for strict classical profiles; migrate to '{1}'",
        DiagnosticCategories.Security,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.DeprecatedXmlCryptoAlgorithm));

    private static readonly DiagnosticDescriptor s_legacyCompatDependencyRule = new(
        DiagnosticIds.LegacyCompatCryptoDependency,
        "Dependency on System.Text.Xml.Cryptography.Legacy or LegacyCompat security tier API",
        "'{0}' uses legacy-compatibility cryptography (Stage 3/LegacyCompat); ensure explicit partner-interoperability governance",
        DiagnosticCategories.Security,
        DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.LegacyCompatCryptoDependency));

    private static readonly DiagnosticDescriptor s_preferPssOverPkcs1Rule = new(
        DiagnosticIds.PreferPssOrEcdsaOverRsaPkcs1,
        "Prefer RSA-PSS or ECDSA P-384+ over RSASSA-PKCS1-v1_5 signature algorithms",
        "Signature algorithm '{0}' uses RSASSA-PKCS1-v1_5; prefer '{1}' (RSASSA-PSS) or ECDSA P-384+",
        DiagnosticCategories.Security,
        DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.PreferPssOrEcdsaOverRsaPkcs1));

    private static readonly DiagnosticDescriptor s_unauthenticatedLegacyCbcRule = new(
        DiagnosticIds.UnauthenticatedLegacyCbcEncryption,
        "Unauthenticated legacy AES-CBC encryption used without outer-signature guard",
        "'{0}' uses unauthenticated legacy AES-CBC (ISO 10126, no MAC); call 'XmlLegacyEncryptionPolicy.EnsureOuterSignatureIfUnauthenticated' in the enclosing scope or migrate to AES-256-GCM",
        DiagnosticCategories.Security,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.UnauthenticatedLegacyCbcEncryption));

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
    [
        s_deprecatedProfileRule,
        s_keyBelowStrictFloorRule,
        s_deprecatedAlgorithmRule,
        s_legacyCompatDependencyRule,
        s_preferPssOverPkcs1Rule,
        s_unauthenticatedLegacyCbcRule,
    ];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(static startContext =>
        {
            INamedTypeSymbol? lifecycleAttrType = startContext.Compilation.GetTypeByMetadataName(LifecycleAttributeMetadataName);
            INamedTypeSymbol? rsaType = startContext.Compilation.GetTypeByMetadataName("System.Security.Cryptography.RSA");
            INamedTypeSymbol? ecNamedCurvesType = startContext.Compilation.GetTypeByMetadataName("System.Security.Cryptography.ECCurve+NamedCurves");
            INamedTypeSymbol? xmlEcCurveType = startContext.Compilation.GetTypeByMetadataName("System.Text.Xml.Cryptography.XmlEcCurve");
            INamedTypeSymbol? sigAlgType = startContext.Compilation.GetTypeByMetadataName("System.Text.Xml.Cryptography.XmlSignatureAlgorithm");
            INamedTypeSymbol? contentEncAlgType = startContext.Compilation.GetTypeByMetadataName("System.Text.Xml.Cryptography.XmlContentEncryptionAlgorithm");
            INamedTypeSymbol? keyMgmtAlgType = startContext.Compilation.GetTypeByMetadataName("System.Text.Xml.Cryptography.XmlKeyManagementAlgorithm");
            INamedTypeSymbol? tierType = startContext.Compilation.GetTypeByMetadataName("System.Text.Xml.Cryptography.XmlAlgorithmSecurityTier");
            INamedTypeSymbol? sigProfileType = startContext.Compilation.GetTypeByMetadataName("System.Text.Xml.Cryptography.XmlSignatureProfile");
            INamedTypeSymbol? encProfileType = startContext.Compilation.GetTypeByMetadataName("System.Text.Xml.Cryptography.XmlEncryptionProfile");
            INamedTypeSymbol? keyPolicyType = startContext.Compilation.GetTypeByMetadataName("System.Text.Xml.Cryptography.XmlKeyConstraintPolicy");
            INamedTypeSymbol? legacyProfilesType = startContext.Compilation.GetTypeByMetadataName("System.Text.Xml.Cryptography.Legacy.XmlLegacyProfiles");
            INamedTypeSymbol? legacyCbcProviderType = startContext.Compilation.GetTypeByMetadataName("System.Text.Xml.Cryptography.Legacy.XmlLegacyCbcEncryptionProvider");
            INamedTypeSymbol? legacyUrisType = startContext.Compilation.GetTypeByMetadataName("System.Text.Xml.Cryptography.Legacy.XmlLegacyAlgorithmUris");
            INamedTypeSymbol? legacyPolicyType = startContext.Compilation.GetTypeByMetadataName("System.Text.Xml.Cryptography.Legacy.XmlLegacyEncryptionPolicy");

            startContext.RegisterSyntaxNodeAction(
                ctx => AnalyzeUsingDirective(ctx),
                SyntaxKind.UsingDirective);

            startContext.RegisterSyntaxNodeAction(
                ctx => AnalyzeMemberAccess(
                    ctx,
                    lifecycleAttrType,
                    ecNamedCurvesType,
                    xmlEcCurveType,
                    sigAlgType,
                    contentEncAlgType,
                    keyMgmtAlgType,
                    tierType,
                    legacyProfilesType,
                    legacyCbcProviderType,
                    legacyUrisType,
                    legacyPolicyType),
                SyntaxKind.SimpleMemberAccessExpression);

            startContext.RegisterSyntaxNodeAction(
                ctx => AnalyzeInvocation(ctx, rsaType, legacyProfilesType, legacyPolicyType),
                SyntaxKind.InvocationExpression);

            startContext.RegisterSyntaxNodeAction(
                ctx => AnalyzeObjectCreation(ctx, sigProfileType, encProfileType, keyPolicyType),
                SyntaxKind.ObjectCreationExpression);

            if (legacyCbcProviderType is not null)
            {
                startContext.RegisterSyntaxNodeAction(
                    ctx => AnalyzeLegacyCbcObjectCreation(ctx, legacyCbcProviderType, legacyPolicyType),
                    SyntaxKind.ObjectCreationExpression,
                    SyntaxKind.ImplicitObjectCreationExpression);
            }
        });
    }

    private static void AnalyzeUsingDirective(SyntaxNodeAnalysisContext context)
    {
        var directive = (UsingDirectiveSyntax)context.Node;
        if (directive.Name is null)
            return;

        string name = directive.Name.ToString();
        if (string.Equals(name, LegacyNamespacePrefix, StringComparison.Ordinal) ||
            name.StartsWith(LegacyNamespacePrefix + ".", StringComparison.Ordinal))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_legacyCompatDependencyRule,
                directive.Name.GetLocation(),
                name));
        }
    }

    private static void AnalyzeMemberAccess(
        SyntaxNodeAnalysisContext context,
        INamedTypeSymbol? lifecycleAttrType,
        INamedTypeSymbol? ecNamedCurvesType,
        INamedTypeSymbol? xmlEcCurveType,
        INamedTypeSymbol? sigAlgType,
        INamedTypeSymbol? contentEncAlgType,
        INamedTypeSymbol? keyMgmtAlgType,
        INamedTypeSymbol? tierType,
        INamedTypeSymbol? legacyProfilesType,
        INamedTypeSymbol? legacyCbcProviderType,
        INamedTypeSymbol? legacyUrisType,
        INamedTypeSymbol? legacyPolicyType)
    {
        var memberAccess = (MemberAccessExpressionSyntax)context.Node;
        ISymbol? symbol = context.SemanticModel.GetSymbolInfo(memberAccess, context.CancellationToken).Symbol;
        if (symbol is null)
            return;

        // STX9001: Deprecated Stage-2 preset decorated with [XmlAlgorithmLifecycle(Deprecated, ...)]
        if (lifecycleAttrType is not null &&
            (symbol is IPropertySymbol || (symbol is IFieldSymbol fieldSymbol && fieldSymbol.ContainingType.TypeKind != TypeKind.Enum)))
        {
            foreach (AttributeData attr in symbol.GetAttributes())
            {
                if (!SymbolEqualityComparer.Default.Equals(attr.AttributeClass, lifecycleAttrType))
                    continue;
                // XmlCryptoLifecycleStage: Preview = 0, Active = 1, Deprecated = 2, Evicted = 3
                if (attr.ConstructorArguments.Length < 1 || attr.ConstructorArguments[0].Value is not int stage || stage != 2)
                    continue;

                string? replacement = null;
                foreach (KeyValuePair<string, TypedConstant> named in attr.NamedArguments)
                {
                    if (string.Equals(named.Key, "Replacement", StringComparison.Ordinal) && named.Value.Value is string rep && !string.IsNullOrWhiteSpace(rep))
                    {
                        replacement = rep;
                        break;
                    }
                }

                var props = ImmutableDictionary.CreateBuilder<string, string?>(StringComparer.Ordinal);
                if (replacement is not null)
                {
                    props.Add(FixKindProperty, FixKindReplaceMember);
                    props.Add(ReplacementNameProperty, replacement);
                }

                context.ReportDiagnostic(Diagnostic.Create(
                    s_deprecatedProfileRule,
                    memberAccess.Name.GetLocation(),
                    props.ToImmutable(),
                    symbol.Name,
                    replacement ?? "a strict classical preset"));
                return;
            }
        }

        // STX9002: P-256 curve references
        if (xmlEcCurveType is not null &&
            SymbolEqualityComparer.Default.Equals(symbol.ContainingType, xmlEcCurveType) &&
            string.Equals(symbol.Name, "NistP256", StringComparison.Ordinal))
        {
            ReportReplaceMember(
                context,
                s_keyBelowStrictFloorRule,
                memberAccess.Name.GetLocation(),
                "NistP384",
                "Elliptic curve 'XmlEcCurve.NistP256' is below the strict classical P-384 floor; migrate to 'XmlEcCurve.NistP384'");
            return;
        }

        if (ecNamedCurvesType is not null &&
            SymbolEqualityComparer.Default.Equals(symbol.ContainingType, ecNamedCurvesType) &&
            string.Equals(symbol.Name, "nistP256", StringComparison.Ordinal) &&
            FileReferencesXmlCrypto(memberAccess.SyntaxTree, context.CancellationToken))
        {
            ReportReplaceMember(
                context,
                s_keyBelowStrictFloorRule,
                memberAccess.Name.GetLocation(),
                "nistP384",
                "Elliptic curve 'ECCurve.NamedCurves.nistP256' is below the strict classical P-384 floor; migrate to 'nistP384'");
            return;
        }

        // STX9003: Deprecated classical XML crypto algorithm enums
        if (sigAlgType is not null &&
            SymbolEqualityComparer.Default.Equals(symbol.ContainingType, sigAlgType) &&
            string.Equals(symbol.Name, "EcdsaSha256", StringComparison.Ordinal))
        {
            ReportReplaceMember(
                context,
                s_deprecatedAlgorithmRule,
                memberAccess.Name.GetLocation(),
                "EcdsaSha384",
                "XmlSignatureAlgorithm.EcdsaSha256",
                "XmlSignatureAlgorithm.EcdsaSha384");
            return;
        }

        if (contentEncAlgType is not null &&
            SymbolEqualityComparer.Default.Equals(symbol.ContainingType, contentEncAlgType) &&
            string.Equals(symbol.Name, "Aes128Gcm", StringComparison.Ordinal))
        {
            ReportReplaceMember(
                context,
                s_deprecatedAlgorithmRule,
                memberAccess.Name.GetLocation(),
                "Aes256Gcm",
                "XmlContentEncryptionAlgorithm.Aes128Gcm",
                "XmlContentEncryptionAlgorithm.Aes256Gcm");
            return;
        }

        if (keyMgmtAlgType is not null &&
            SymbolEqualityComparer.Default.Equals(symbol.ContainingType, keyMgmtAlgType) &&
            symbol.Name is "EcdhEsHkdfSha256Aes128KeyWrap" or "EcdhEsHkdfSha256Aes256KeyWrap")
        {
            ReportReplaceMember(
                context,
                s_deprecatedAlgorithmRule,
                memberAccess.Name.GetLocation(),
                "EcdhEsHkdfSha384Aes256KeyWrap",
                $"XmlKeyManagementAlgorithm.{symbol.Name}",
                "XmlKeyManagementAlgorithm.EcdhEsHkdfSha384Aes256KeyWrap");
            return;
        }

        // STX9004: LegacyCompat security tier reference
        if (tierType is not null &&
            SymbolEqualityComparer.Default.Equals(symbol.ContainingType, tierType) &&
            string.Equals(symbol.Name, "LegacyCompat", StringComparison.Ordinal))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_legacyCompatDependencyRule,
                memberAccess.Name.GetLocation(),
                "XmlAlgorithmSecurityTier.LegacyCompat"));
            return;
        }

        // STX9005: Prefer RSASSA-PSS over RSASSA-PKCS1-v1_5
        if (sigAlgType is not null && SymbolEqualityComparer.Default.Equals(symbol.ContainingType, sigAlgType))
        {
            string? pssReplacement = symbol.Name switch
            {
                "RsaSha256" => "RsaPssSha384",
                "RsaSha384" => "RsaPssSha384",
                "RsaSha512" => "RsaPssSha512",
                _ => null,
            };
            if (pssReplacement is not null)
            {
                ReportReplaceMember(
                    context,
                    s_preferPssOverPkcs1Rule,
                    memberAccess.Name.GetLocation(),
                    pssReplacement,
                    $"XmlSignatureAlgorithm.{symbol.Name}",
                    $"XmlSignatureAlgorithm.{pssReplacement}");
            }
            return;
        }

        // STX9006: Unauthenticated legacy AES-CBC member access without outer-signature guard
        bool isLegacyCbcMember =
            (legacyProfilesType is not null &&
             SymbolEqualityComparer.Default.Equals(symbol.ContainingType, legacyProfilesType) &&
             symbol.Name is "LegacyAes256CbcRsa15Encryption" or "CarequalityAes256CbcRsa15Encryption") ||
            (legacyCbcProviderType is not null &&
             SymbolEqualityComparer.Default.Equals(symbol.ContainingType, legacyCbcProviderType) &&
             symbol.Name is "Default" or "Aes256Only") ||
            (legacyUrisType is not null &&
             SymbolEqualityComparer.Default.Equals(symbol.ContainingType, legacyUrisType) &&
             symbol.Name is "Aes256Cbc" or "Aes128Cbc");
        if (isLegacyCbcMember &&
            !IsGuardedByOuterSignatureCheck(memberAccess, context.SemanticModel, legacyPolicyType, context.CancellationToken))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_unauthenticatedLegacyCbcRule,
                memberAccess.Name.GetLocation(),
                $"{symbol.ContainingType.Name}.{symbol.Name}"));
        }
    }

    private static void AnalyzeInvocation(
        SyntaxNodeAnalysisContext context,
        INamedTypeSymbol? rsaType,
        INamedTypeSymbol? legacyProfilesType,
        INamedTypeSymbol? legacyPolicyType)
    {
        var invocation = (InvocationExpressionSyntax)context.Node;
        IMethodSymbol? invokedMethod = context.SemanticModel.GetSymbolInfo(invocation, context.CancellationToken).Symbol as IMethodSymbol;
        if (invokedMethod is null)
            return;

        // STX9006: XmlLegacyProfiles.{WithLegacyAesCbcRsa15, CreateLegacyEncryptionProviderSet}
        if (legacyProfilesType is not null &&
            SymbolEqualityComparer.Default.Equals(invokedMethod.ContainingType, legacyProfilesType) &&
            invokedMethod.Name is "WithLegacyAesCbcRsa15" or "CreateLegacyEncryptionProviderSet" &&
            !IsGuardedByOuterSignatureCheck(invocation, context.SemanticModel, legacyPolicyType, context.CancellationToken))
        {
            Location diagLoc = invocation.Expression is MemberAccessExpressionSyntax ma
                ? ma.Name.GetLocation()
                : invocation.Expression.GetLocation();
            context.ReportDiagnostic(Diagnostic.Create(
                s_unauthenticatedLegacyCbcRule,
                diagLoc,
                $"XmlLegacyProfiles.{invokedMethod.Name}"));
            return;
        }

        if (rsaType is null)
            return;

        if (!FileReferencesXmlCrypto(invocation.SyntaxTree, context.CancellationToken))
            return;

        if (!SymbolEqualityComparer.Default.Equals(invokedMethod.ContainingType, rsaType) ||
            !string.Equals(invokedMethod.Name, "Create", StringComparison.Ordinal) ||
            invocation.ArgumentList.Arguments.Count != 1)
        {
            return;
        }

        ExpressionSyntax argExpr = invocation.ArgumentList.Arguments[0].Expression;
        Optional<object?> constant = context.SemanticModel.GetConstantValue(argExpr, context.CancellationToken);
        if (constant is { HasValue: true, Value: int keyBits } && keyBits < 3072)
        {
            var props = ImmutableDictionary.CreateBuilder<string, string?>(StringComparer.Ordinal);
            props.Add(FixKindProperty, FixKindRaiseRsaLiteral);
            props.Add(ReplacementNameProperty, "3072");

            context.ReportDiagnostic(Diagnostic.Create(
                s_keyBelowStrictFloorRule,
                argExpr.GetLocation(),
                props.ToImmutable(),
                $"RSA key size {keyBits.ToString(System.Globalization.CultureInfo.InvariantCulture)} bits is below the strict classical 3072-bit floor; raise to 3072 bits or higher"));
        }
    }

    private static void AnalyzeObjectCreation(
        SyntaxNodeAnalysisContext context,
        INamedTypeSymbol? sigProfileType,
        INamedTypeSymbol? encProfileType,
        INamedTypeSymbol? keyPolicyType)
    {
        var creation = (ObjectCreationExpressionSyntax)context.Node;
        if (creation.ArgumentList is null)
            return;

        if (context.SemanticModel.GetSymbolInfo(creation, context.CancellationToken).Symbol is not IMethodSymbol ctor)
            return;

        INamedTypeSymbol? type = ctor.ContainingType;
        if (!SymbolEqualityComparer.Default.Equals(type, sigProfileType) &&
            !SymbolEqualityComparer.Default.Equals(type, encProfileType) &&
            !SymbolEqualityComparer.Default.Equals(type, keyPolicyType))
        {
            return;
        }

        for (int i = 0; i < creation.ArgumentList.Arguments.Count; i++)
        {
            ArgumentSyntax arg = creation.ArgumentList.Arguments[i];
            string? paramName = arg.NameColon?.Name.Identifier.ValueText;
            if (paramName is null && i < ctor.Parameters.Length)
                paramName = ctor.Parameters[i].Name;
            if (!string.Equals(paramName, "minimumRsaKeySizeBits", StringComparison.Ordinal))
                continue;

            Optional<object?> constant = context.SemanticModel.GetConstantValue(arg.Expression, context.CancellationToken);
            if (constant is { HasValue: true, Value: int bits } && bits < 3072)
            {
                var props = ImmutableDictionary.CreateBuilder<string, string?>(StringComparer.Ordinal);
                props.Add(FixKindProperty, FixKindRaiseRsaLiteral);
                props.Add(ReplacementNameProperty, "3072");
                context.ReportDiagnostic(Diagnostic.Create(
                    s_keyBelowStrictFloorRule,
                    arg.Expression.GetLocation(),
                    props.ToImmutable(),
                    $"minimumRsaKeySizeBits ({bits.ToString(System.Globalization.CultureInfo.InvariantCulture)}) is below the strict classical 3072-bit floor; raise to 3072"));
            }
        }
    }

    private static void AnalyzeLegacyCbcObjectCreation(
        SyntaxNodeAnalysisContext context,
        INamedTypeSymbol legacyCbcProviderType,
        INamedTypeSymbol? legacyPolicyType)
    {
        var creation = (BaseObjectCreationExpressionSyntax)context.Node;
        if (context.SemanticModel.GetSymbolInfo(creation, context.CancellationToken).Symbol is not IMethodSymbol ctor ||
            !SymbolEqualityComparer.Default.Equals(ctor.ContainingType, legacyCbcProviderType))
        {
            return;
        }

        if (!IsGuardedByOuterSignatureCheck(creation, context.SemanticModel, legacyPolicyType, context.CancellationToken))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_unauthenticatedLegacyCbcRule,
                creation.GetLocation(),
                "new XmlLegacyCbcEncryptionProvider(...)"));
        }
    }

    private static bool IsGuardedByOuterSignatureCheck(
        SyntaxNode node,
        SemanticModel semanticModel,
        INamedTypeSymbol? legacyPolicyType,
        CancellationToken cancellationToken)
    {
        if (legacyPolicyType is null)
            return false;

        SyntaxNode? scope = null;
        foreach (SyntaxNode ancestor in node.Ancestors())
        {
            if (ancestor is BaseMethodDeclarationSyntax or AccessorDeclarationSyntax or LocalFunctionStatementSyntax or AnonymousFunctionExpressionSyntax)
            {
                scope = ancestor;
                break;
            }
        }

        if (scope is not null)
            return ScopeHasValidOuterSignatureGuard(scope, semanticModel, legacyPolicyType, cancellationToken);

        // Support top-level statements when the reference lives directly in a GlobalStatementSyntax.
        if (node.Ancestors().Any(static a => a is GlobalStatementSyntax) &&
            node.SyntaxTree.GetRoot(cancellationToken) is CompilationUnitSyntax root)
        {
            foreach (MemberDeclarationSyntax member in root.Members)
            {
                if (member is GlobalStatementSyntax globalStmt &&
                    ScopeHasValidOuterSignatureGuard(globalStmt, semanticModel, legacyPolicyType, cancellationToken))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool ScopeHasValidOuterSignatureGuard(
        SyntaxNode scope,
        SemanticModel semanticModel,
        INamedTypeSymbol legacyPolicyType,
        CancellationToken cancellationToken)
    {
        foreach (SyntaxNode candidate in scope.DescendantNodes(descendIntoChildren: n =>
            ReferenceEquals(n, scope) || n is not (LocalFunctionStatementSyntax or AnonymousFunctionExpressionSyntax)))
        {
            if (candidate is not InvocationExpressionSyntax inv)
                continue;
            if (semanticModel.GetSymbolInfo(inv, cancellationToken).Symbol is not IMethodSymbol method ||
                !SymbolEqualityComparer.Default.Equals(method.ContainingType, legacyPolicyType) ||
                !string.Equals(method.Name, "EnsureOuterSignatureIfUnauthenticated", StringComparison.Ordinal))
            {
                continue;
            }

            bool explicitlyDisabled = false;
            for (int i = 0; i < inv.ArgumentList.Arguments.Count; i++)
            {
                ArgumentSyntax arg = inv.ArgumentList.Arguments[i];
                string? paramName = arg.NameColon?.Name.Identifier.ValueText;
                if ((paramName is not null && string.Equals(paramName, "requireOuterSignature", StringComparison.Ordinal)) ||
                    (paramName is null && i == 2))
                {
                    Optional<object?> constant = semanticModel.GetConstantValue(arg.Expression, cancellationToken);
                    if (constant is { HasValue: true, Value: false })
                    {
                        explicitlyDisabled = true;
                        break;
                    }
                }
            }

            if (!explicitlyDisabled)
                return true;
        }

        return false;
    }

    private static void ReportReplaceMember(
        SyntaxNodeAnalysisContext context,
        DiagnosticDescriptor descriptor,
        Location location,
        string replacementMemberName,
        params object[] messageArgs)
    {
        var props = ImmutableDictionary.CreateBuilder<string, string?>(StringComparer.Ordinal);
        props.Add(FixKindProperty, FixKindReplaceMember);
        props.Add(ReplacementNameProperty, replacementMemberName);
        context.ReportDiagnostic(Diagnostic.Create(descriptor, location, props.ToImmutable(), messageArgs));
    }

    private static bool FileReferencesXmlCrypto(SyntaxTree tree, CancellationToken cancellationToken)
    {
        if (tree.GetRoot(cancellationToken) is not CompilationUnitSyntax root)
            return false;

        foreach (UsingDirectiveSyntax u in root.Usings)
        {
            string? name = u.Name?.ToString();
            if (name is null)
                continue;
            if (name.StartsWith("System.Text.Xml.Cryptography", StringComparison.Ordinal) ||
                name.StartsWith("System.Text.Xml.Saml2", StringComparison.Ordinal) ||
                name.StartsWith("System.Text.Xml.As4", StringComparison.Ordinal) ||
                name.StartsWith("System.Text.Xml.CoreWCF.Security", StringComparison.Ordinal) ||
                name.StartsWith("System.Text.Xml.Media.Imf", StringComparison.Ordinal) ||
                name.StartsWith("System.Text.Xml.Iso20022", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}
