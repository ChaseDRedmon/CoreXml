using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace System.Text.Xml.Analyzers.SvgAndTrivia;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class SvgSanitizerAnalyzer : DiagnosticAnalyzer
{
    public const string FixKindProperty = "FixKind";
    public const string FixKindHoistSanitizer = "HoistSanitizer";
    public const string FixKindAvoidUtf8GetString = "AvoidUtf8GetString";

    private enum AllowlistKind
    {
        None = 0,
        Elements = 1,
        Attributes = 2,
    }

    private static readonly ImmutableHashSet<string> s_highRiskElements = ImmutableHashSet.Create(
        StringComparer.OrdinalIgnoreCase,
        "script",
        "foreignobject",
        "iframe",
        "object",
        "embed",
        "set");

    private static readonly ImmutableHashSet<string> s_endpointMapMethods = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "Map",
        "MapGet",
        "MapPost",
        "MapPut",
        "MapPatch",
        "MapDelete",
        "MapMethods",
        "Use",
        "Run");

    private static readonly DiagnosticDescriptor s_weakenedOptionsRule = new(
        DiagnosticIds.WeakenedSvgSanitizerOptions,
        "Weakened SvgSanitizerOptions policy or high-risk SVG allowlist entry",
        "{0}",
        DiagnosticCategories.Security,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.WeakenedSvgSanitizerOptions));

    private static readonly DiagnosticDescriptor s_uncachedOrDecodedRule = new(
        DiagnosticIds.UncachedOrDecodedSvgSanitizer,
        "Cache SvgSanitizer instance and avoid UTF-8 string decode before Sanitize",
        "{0}",
        DiagnosticCategories.Performance,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.UncachedOrDecodedSvgSanitizer));

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
    [
        s_weakenedOptionsRule,
        s_uncachedOrDecodedRule,
    ];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterCompilationStartAction(static startContext =>
        {
            INamedTypeSymbol? svgSanitizerType = startContext.Compilation.GetTypeByMetadataName("System.Text.Xml.Svg.Sanitizer.SvgSanitizer");
            INamedTypeSymbol? svgOptionsType = startContext.Compilation.GetTypeByMetadataName("System.Text.Xml.Svg.Sanitizer.SvgSanitizerOptions");
            if (svgSanitizerType is null && svgOptionsType is null)
            {
                return;
            }

            INamedTypeSymbol? encodingType = startContext.Compilation.GetTypeByMetadataName("System.Text.Encoding");
            INamedTypeSymbol? httpContextType = startContext.Compilation.GetTypeByMetadataName("Microsoft.AspNetCore.Http.HttpContext");
            INamedTypeSymbol? controllerBaseType = startContext.Compilation.GetTypeByMetadataName("Microsoft.AspNetCore.Mvc.ControllerBase");
            INamedTypeSymbol? httpMethodAttributeType = startContext.Compilation.GetTypeByMetadataName("Microsoft.AspNetCore.Mvc.Routing.HttpMethodAttribute");

            if (svgOptionsType is not null)
            {
                startContext.RegisterOperationAction(
                    ctx => AnalyzeSimpleAssignment(ctx, svgOptionsType),
                    OperationKind.SimpleAssignment);
            }

            startContext.RegisterOperationAction(
                ctx => AnalyzeInvocation(ctx, svgSanitizerType, svgOptionsType, encodingType),
                OperationKind.Invocation);

            if (svgSanitizerType is not null || svgOptionsType is not null)
            {
                startContext.RegisterOperationAction(
                    ctx => AnalyzeObjectCreation(ctx, svgSanitizerType, svgOptionsType, httpContextType, controllerBaseType, httpMethodAttributeType),
                    OperationKind.ObjectCreation);
            }
        });
    }

    private static void AnalyzeSimpleAssignment(OperationAnalysisContext context, INamedTypeSymbol svgOptionsType)
    {
        var assignment = (ISimpleAssignmentOperation)context.Operation;
        if (assignment.Target is not IPropertyReferenceOperation propRef
            || !SymbolEqualityComparer.Default.Equals(propRef.Property.ContainingType, svgOptionsType))
        {
            return;
        }

        string propName = propRef.Property.Name;
        IOperation rhs = UnwrapConversion(assignment.Value);

        switch (propName)
        {
            case "AllowStyleElement":
                if (rhs.ConstantValue is { HasValue: true, Value: true })
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        s_weakenedOptionsRule,
                        assignment.Syntax.GetLocation(),
                        "Setting 'SvgSanitizerOptions.AllowStyleElement = true' keeps <style> elements in sanitized output; verify strict CSS filtering or set it to false"));
                }
                return;

            case "AllowExternalLinks":
                if (rhs.ConstantValue is { HasValue: true, Value: true })
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        s_weakenedOptionsRule,
                        assignment.Syntax.GetLocation(),
                        "Setting 'SvgSanitizerOptions.AllowExternalLinks = true' permits external HTTP/HTTPS hyperlinks in sanitized SVG output"));
                }
                return;

            case "AllowDataImageRasterUris":
                if (rhs.ConstantValue is { HasValue: true, Value: true })
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        s_weakenedOptionsRule,
                        assignment.Syntax.GetLocation(),
                        "Setting 'SvgSanitizerOptions.AllowDataImageRasterUris = true' permits inline base64 raster data URIs in sanitized SVG output"));
                }
                return;

            case "StripComments":
                if (rhs.ConstantValue is { HasValue: true, Value: false })
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        s_weakenedOptionsRule,
                        assignment.Syntax.GetLocation(),
                        "Setting 'SvgSanitizerOptions.StripComments = false' disables comment stripping in sanitized SVG output"));
                }
                return;

            case "StripProcessingInstructions":
                if (rhs.ConstantValue is { HasValue: true, Value: false })
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        s_weakenedOptionsRule,
                        assignment.Syntax.GetLocation(),
                        "Setting 'SvgSanitizerOptions.StripProcessingInstructions = false' disables processing instruction stripping in sanitized SVG output"));
                }
                return;

            case "AllowedElements":
                InspectAllowlistAssignment(context, rhs, AllowlistKind.Elements);
                return;

            case "AllowedAttributes":
                InspectAllowlistAssignment(context, rhs, AllowlistKind.Attributes);
                return;
        }
    }

    private static void AnalyzeInvocation(
        OperationAnalysisContext context,
        INamedTypeSymbol? svgSanitizerType,
        INamedTypeSymbol? svgOptionsType,
        INamedTypeSymbol? encodingType)
    {
        var invocation = (IInvocationOperation)context.Operation;
        IMethodSymbol method = invocation.TargetMethod;

        // STX8011: Sanitize(Encoding.UTF8.GetString(bytes), out report)
        if (svgSanitizerType is not null
            && encodingType is not null
            && SymbolEqualityComparer.Default.Equals(method.ContainingType, svgSanitizerType)
            && string.Equals(method.Name, "Sanitize", StringComparison.Ordinal)
            && invocation.Arguments.Length >= 1
            && invocation.Arguments[0].Parameter?.Type.SpecialType == SpecialType.System_String
            && IsUtf8GetStringSingleArgCall(UnwrapConversion(invocation.Arguments[0].Value), encodingType))
        {
            ImmutableDictionary<string, string?> props = ImmutableDictionary<string, string?>.Empty
                .Add(FixKindProperty, FixKindAvoidUtf8GetString);
            context.ReportDiagnostic(Diagnostic.Create(
                s_uncachedOrDecodedRule,
                invocation.Syntax.GetLocation(),
                props,
                "Pass UTF-8 bytes directly to 'SvgSanitizer.Sanitize(ReadOnlySpan<byte>, ...)' instead of decoding to a string via 'Encoding.UTF8.GetString'"));
            return;
        }

        // STX8010: AllowedElements.Add("script") / AllowedAttributes.Add("onclick") / CreateDefaultAllowedElements().Add(...)
        if (svgOptionsType is not null
            && string.Equals(method.Name, "Add", StringComparison.Ordinal)
            && invocation.Arguments.Length == 1
            && invocation.Arguments[0].Value.ConstantValue is { HasValue: true, Value: string candidate }
            && invocation.Instance is not null)
        {
            AllowlistKind kind = ResolveAllowlistKind(invocation.Instance, svgOptionsType, context.CancellationToken);
            if (kind != AllowlistKind.None && IsHighRiskEntry(kind, candidate))
            {
                ReportHighRiskEntry(context, invocation.Arguments[0].Syntax.GetLocation(), kind, candidate);
            }
        }
    }

    private static void AnalyzeObjectCreation(
        OperationAnalysisContext context,
        INamedTypeSymbol? svgSanitizerType,
        INamedTypeSymbol? svgOptionsType,
        INamedTypeSymbol? httpContextType,
        INamedTypeSymbol? controllerBaseType,
        INamedTypeSymbol? httpMethodAttributeType)
    {
        var creation = (IObjectCreationOperation)context.Operation;
        if (svgOptionsType is not null
            && SymbolEqualityComparer.Default.Equals(creation.Type, svgOptionsType)
            && creation.Initializer is { } optionsInit)
        {
            foreach (IOperation member in optionsInit.Initializers)
            {
                if (member is IMemberInitializerOperation memberInit
                    && memberInit.InitializedMember is IPropertyReferenceOperation propRef
                    && SymbolEqualityComparer.Default.Equals(propRef.Property.ContainingType, svgOptionsType))
                {
                    AllowlistKind kind = propRef.Property.Name switch
                    {
                        "AllowedElements" => AllowlistKind.Elements,
                        "AllowedAttributes" => AllowlistKind.Attributes,
                        _ => AllowlistKind.None,
                    };
                    if (kind != AllowlistKind.None)
                    {
                        InspectInitializerElements(context, memberInit.Initializer, kind);
                    }
                }
            }

            return;
        }

        if (svgSanitizerType is null || !SymbolEqualityComparer.Default.Equals(creation.Type, svgSanitizerType))
        {
            return;
        }

        if (IsInStaticInitializerOrCtor(creation.Syntax, context.ContainingSymbol))
        {
            return;
        }

        if (IsInsideLoop(creation.Syntax)
            || IsInRequestHandler(creation, context.ContainingSymbol, httpContextType, controllerBaseType, httpMethodAttributeType))
        {
            ImmutableDictionary<string, string?> props = ImmutableDictionary<string, string?>.Empty
                .Add(FixKindProperty, FixKindHoistSanitizer);
            context.ReportDiagnostic(Diagnostic.Create(
                s_uncachedOrDecodedRule,
                creation.Syntax.GetLocation(),
                props,
                "Cache and reuse 'SvgSanitizer' instead of allocating a new instance inside a loop or request handler; 'SvgSanitizer' is immutable and thread-safe"));
        }
    }

    private static void InspectAllowlistAssignment(
        OperationAnalysisContext context,
        IOperation rhs,
        AllowlistKind kind)
    {
        if (rhs is ILocalReferenceOperation localRef)
        {
            if (localRef.Local.DeclaringSyntaxReferences.Length == 1
                && localRef.Local.DeclaringSyntaxReferences[0].GetSyntax(context.CancellationToken) is VariableDeclaratorSyntax declarator
                && declarator.Initializer is not null
                && localRef.SemanticModel is { } model)
            {
                IOperation? initOp = model.GetOperation(declarator.Initializer.Value, context.CancellationToken);
                if (initOp is not null)
                {
                    InspectAllowlistInitializer(context, UnwrapConversion(initOp), kind);
                }
            }

            return;
        }

        InspectAllowlistInitializer(context, rhs, kind);
    }

    private static void InspectAllowlistInitializer(
        OperationAnalysisContext context,
        IOperation rhs,
        AllowlistKind kind)
    {
        if (rhs is ICollectionExpressionOperation collectionExpr)
        {
            foreach (IOperation element in collectionExpr.Elements)
            {
                CheckAllowlistEntry(context, element, kind);
            }

            return;
        }

        if (rhs is IObjectCreationOperation { Initializer: { } initializer })
        {
            InspectInitializerElements(context, initializer, kind);
        }
    }

    private static void InspectInitializerElements(
        OperationAnalysisContext context,
        IObjectOrCollectionInitializerOperation initializer,
        AllowlistKind kind)
    {
        foreach (IOperation element in initializer.Initializers)
        {
            if (element is IInvocationOperation addCall
                && string.Equals(addCall.TargetMethod.Name, "Add", StringComparison.Ordinal)
                && addCall.Arguments.Length == 1)
            {
                CheckAllowlistEntry(context, addCall.Arguments[0].Value, kind);
            }
            else
            {
                CheckAllowlistEntry(context, element, kind);
            }
        }
    }

    private static void CheckAllowlistEntry(OperationAnalysisContext context, IOperation valueOp, AllowlistKind kind)
    {
        IOperation unwrapped = UnwrapConversion(valueOp);
        if (unwrapped.ConstantValue is { HasValue: true, Value: string entry } && IsHighRiskEntry(kind, entry))
        {
            ReportHighRiskEntry(context, valueOp.Syntax.GetLocation(), kind, entry);
        }
    }

    private static AllowlistKind ResolveAllowlistKind(
        IOperation receiver,
        INamedTypeSymbol svgOptionsType,
        CancellationToken cancellationToken)
    {
        IOperation unwrapped = UnwrapConversion(receiver);

        if (unwrapped is IConditionalAccessInstanceOperation)
        {
            for (IOperation? parent = unwrapped.Parent; parent is not null; parent = parent.Parent)
            {
                if (parent is IConditionalAccessOperation condAccessOp)
                {
                    return ResolveAllowlistKind(condAccessOp.Operation, svgOptionsType, cancellationToken);
                }
            }
        }

        if (unwrapped is IPropertyReferenceOperation propRef
            && SymbolEqualityComparer.Default.Equals(propRef.Property.ContainingType, svgOptionsType))
        {
            return propRef.Property.Name switch
            {
                "AllowedElements" => AllowlistKind.Elements,
                "AllowedAttributes" => AllowlistKind.Attributes,
                _ => AllowlistKind.None,
            };
        }

        if (unwrapped is IInvocationOperation inv
            && SymbolEqualityComparer.Default.Equals(inv.TargetMethod.ContainingType, svgOptionsType))
        {
            return inv.TargetMethod.Name switch
            {
                "CreateDefaultAllowedElements" => AllowlistKind.Elements,
                "CreateDefaultAllowedAttributes" => AllowlistKind.Attributes,
                _ => AllowlistKind.None,
            };
        }

        if (unwrapped is ILocalReferenceOperation localRef
            && localRef.Local.DeclaringSyntaxReferences.Length == 1
            && localRef.Local.DeclaringSyntaxReferences[0].GetSyntax(cancellationToken) is VariableDeclaratorSyntax declarator
            && declarator.Initializer is not null
            && localRef.SemanticModel is { } model)
        {
            IOperation? initOp = model.GetOperation(declarator.Initializer.Value, cancellationToken);
            if (initOp is not null && initOp is not ILocalReferenceOperation)
            {
                return ResolveAllowlistKind(initOp, svgOptionsType, cancellationToken);
            }
        }

        return AllowlistKind.None;
    }

    private static bool IsHighRiskEntry(AllowlistKind kind, string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        return kind switch
        {
            AllowlistKind.Elements => s_highRiskElements.Contains(name)
                || name.StartsWith("animate", StringComparison.OrdinalIgnoreCase),
            AllowlistKind.Attributes => name.Length > 2
                && name.StartsWith("on", StringComparison.OrdinalIgnoreCase),
            _ => false,
        };
    }

    private static void ReportHighRiskEntry(
        OperationAnalysisContext context,
        Location location,
        AllowlistKind kind,
        string entry)
    {
        string listName = kind == AllowlistKind.Elements ? "AllowedElements" : "AllowedAttributes";
        string entryKind = kind == AllowlistKind.Elements ? "element" : "attribute";
        context.ReportDiagnostic(Diagnostic.Create(
            s_weakenedOptionsRule,
            location,
            $"Adding high-risk SVG {entryKind} '{entry}' to 'SvgSanitizerOptions.{listName}' can enable script execution or active-content injection"));
    }

    private static bool IsInRequestHandler(
        IObjectCreationOperation creation,
        ISymbol? containingSymbol,
        INamedTypeSymbol? httpContextType,
        INamedTypeSymbol? controllerBaseType,
        INamedTypeSymbol? httpMethodAttributeType)
    {
        // Check enclosing lambdas/local functions for HttpContext parameters or endpoint Map*/Use/Run handlers
        for (SyntaxNode? current = creation.Syntax.Parent; current is not null; current = current.Parent)
        {
            if (current is AnonymousFunctionExpressionSyntax anon)
            {
                if (creation.SemanticModel?.GetOperation(anon, default) is IAnonymousFunctionOperation anonOp
                    && HasHttpContextParameter(anonOp.Symbol, httpContextType))
                {
                    return true;
                }

                if (anon.Parent is ArgumentSyntax { Parent: ArgumentListSyntax { Parent: InvocationExpressionSyntax mapCall } }
                    && IsEndpointMappingInvocation(mapCall, creation.SemanticModel))
                {
                    return true;
                }

                break;
            }

            if (current is LocalFunctionStatementSyntax localFn)
            {
                if (creation.SemanticModel?.GetDeclaredSymbol(localFn) is IMethodSymbol localMethod
                    && HasHttpContextParameter(localMethod, httpContextType))
                {
                    return true;
                }

                break;
            }

            if (current is BaseMethodDeclarationSyntax)
            {
                break;
            }
        }

        if (containingSymbol is IMethodSymbol { MethodKind: MethodKind.Ordinary } method)
        {
            if (HasHttpContextParameter(method, httpContextType))
            {
                return true;
            }

            if (controllerBaseType is not null
                && method.DeclaredAccessibility == Accessibility.Public
                && !method.IsStatic
                && DerivesFromOrEquals(method.ContainingType, controllerBaseType))
            {
                return true;
            }

            if (HasHttpMethodAttribute(method, httpMethodAttributeType))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasHttpContextParameter(IMethodSymbol method, INamedTypeSymbol? httpContextType)
    {
        if (httpContextType is null)
        {
            return false;
        }

        foreach (IParameterSymbol param in method.Parameters)
        {
            if (SymbolEqualityComparer.Default.Equals(param.Type, httpContextType))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasHttpMethodAttribute(IMethodSymbol method, INamedTypeSymbol? httpMethodAttributeType)
    {
        if (httpMethodAttributeType is null)
        {
            return false;
        }

        foreach (AttributeData attr in method.GetAttributes())
        {
            if (attr.AttributeClass is not null && DerivesFromOrEquals(attr.AttributeClass, httpMethodAttributeType))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsEndpointMappingInvocation(InvocationExpressionSyntax invocation, SemanticModel? semanticModel)
    {
        string? name = invocation.Expression switch
        {
            MemberAccessExpressionSyntax ma => ma.Name.Identifier.ValueText,
            IdentifierNameSyntax id => id.Identifier.ValueText,
            _ => null,
        };

        if (name is null || !s_endpointMapMethods.Contains(name))
        {
            return false;
        }

        if (semanticModel?.GetSymbolInfo(invocation).Symbol is IMethodSymbol method)
        {
            string? ns = method.ContainingNamespace?.ToDisplayString();
            return ns is not null && ns.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal);
        }

        return false;
    }

    private static bool IsUtf8GetStringSingleArgCall(IOperation op, INamedTypeSymbol encodingType)
    {
        if (op is not IInvocationOperation inv
            || !string.Equals(inv.TargetMethod.Name, "GetString", StringComparison.Ordinal)
            || inv.Arguments.Length != 1
            || !DerivesFromOrEquals(inv.TargetMethod.ContainingType, encodingType)
            || inv.Instance is not IPropertyReferenceOperation propRef
            || !string.Equals(propRef.Property.Name, "UTF8", StringComparison.Ordinal)
            || !SymbolEqualityComparer.Default.Equals(propRef.Property.ContainingType, encodingType))
        {
            return false;
        }

        ITypeSymbol? argType = UnwrapConversion(inv.Arguments[0].Value).Type;
        return argType is IArrayTypeSymbol { ElementType.SpecialType: SpecialType.System_Byte }
            || (argType is INamedTypeSymbol { Name: "ReadOnlySpan" or "Span", TypeArguments.Length: 1 } spanType
                && spanType.TypeArguments[0].SpecialType == SpecialType.System_Byte);
    }

    private static bool IsInStaticInitializerOrCtor(SyntaxNode node, ISymbol? containingSymbol)
    {
        if (containingSymbol is IMethodSymbol { MethodKind: MethodKind.StaticConstructor })
        {
            return true;
        }

        if (containingSymbol is IFieldSymbol { IsStatic: true } or IPropertySymbol { IsStatic: true })
        {
            return node.FirstAncestorOrSelf<ArrowExpressionClauseSyntax>() is null
                && node.FirstAncestorOrSelf<AccessorDeclarationSyntax>() is null;
        }

        return false;
    }

    private static bool IsInsideLoop(SyntaxNode node)
    {
        SyntaxNode? current = node.Parent;
        while (current is not null)
        {
            if (current is ForStatementSyntax or CommonForEachStatementSyntax or WhileStatementSyntax or DoStatementSyntax)
            {
                return true;
            }

            if (current is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax or BaseMethodDeclarationSyntax)
            {
                return false;
            }

            current = current.Parent;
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

    private static bool DerivesFromOrEquals(INamedTypeSymbol? type, INamedTypeSymbol baseType)
    {
        for (INamedTypeSymbol? current = type; current is not null; current = current.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(current, baseType))
            {
                return true;
            }
        }

        return false;
    }
}
