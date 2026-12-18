using System.Collections.Concurrent;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace System.Text.Xml.Analyzers.Core;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class CoreAttributesAnalyzer : DiagnosticAnalyzer
{
    private static readonly ImmutableHashSet<string> s_legacyXmlAttributeNames = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "XmlRootAttribute",
        "XmlElementAttribute",
        "XmlAttributeAttribute",
        "XmlIgnoreAttribute",
        "XmlArrayAttribute",
        "XmlArrayItemAttribute",
        "XmlEnumAttribute",
        "XmlTextAttribute",
        "XmlIncludeAttribute",
        "XmlAnyElementAttribute",
        "XmlAnyAttributeAttribute",
        "XmlChoiceIdentifierAttribute",
        "XmlNamespaceDeclarationsAttribute");

    private static readonly ImmutableHashSet<string> s_stxNamedAttributes = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "XmlRootAttribute",
        "XmlElementAttribute",
        "XmlAttributeAttribute",
        "XmlArrayAttribute",
        "XmlArrayItemAttribute");

    private static readonly DiagnosticDescriptor s_legacyAttributeIgnoredRule = new(
        DiagnosticIds.LegacySerializationAttributeIgnored,
        "System.Xml.Serialization attribute is ignored by System.Text.Xml",
        "Attribute 'System.Xml.Serialization.{0}' on '{1}' is ignored by System.Text.Xml; use 'System.Text.Xml.Serialization.{0}' instead",
        DiagnosticCategories.Usage,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.LegacySerializationAttributeIgnored),
        customTags: WellKnownDiagnosticTags.CompilationEnd);

    private static readonly DiagnosticDescriptor s_invalidAttributeOrNameRule = new(
        DiagnosticIds.InvalidSerializationAttributeOrName,
        "Invalid System.Text.Xml serialization attribute or XML NCName",
        "{0}",
        DiagnosticCategories.Usage,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.InvalidSerializationAttributeOrName));

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
    [
        s_legacyAttributeIgnoredRule,
        s_invalidAttributeOrNameRule,
    ];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterCompilationStartAction(static startContext =>
        {
            var symbols = new WellKnownSymbols(startContext.Compilation);
            if (!symbols.HasCore)
            {
                return;
            }

            INamedTypeSymbol? ienumerableType = startContext.Compilation.GetSpecialType(SpecialType.System_Collections_IEnumerable);
            INamedTypeSymbol? coreWcfXmlFormatAttr = startContext.Compilation.GetTypeByMetadataName("CoreWCF.XmlSerializerFormatAttribute");

            // Track types serialized by System.Text.Xml in this compilation for STX1005
            var stxSerializedTypes = new ConcurrentDictionary<INamedTypeSymbol, byte>(SymbolEqualityComparer.Default);
            var wcfXmlFormatTypes = new ConcurrentDictionary<INamedTypeSymbol, byte>(SymbolEqualityComparer.Default);

            // 1. Collect [XmlSerializable(typeof(T))] registrations & check STX1006 on every named type
            startContext.RegisterSymbolAction(ctx =>
            {
                var typeSymbol = (INamedTypeSymbol)ctx.Symbol;

                // Collect [XmlSerializable(typeof(T))] on XmlSerializerContext classes
                if (symbols.StxXmlSerializableAttribute is not null)
                {
                    foreach (AttributeData attr in typeSymbol.GetAttributes())
                    {
                        if (SymbolEqualityComparer.Default.Equals(attr.AttributeClass, symbols.StxXmlSerializableAttribute)
                            && attr.ConstructorArguments.Length > 0
                            && attr.ConstructorArguments[0].Value is INamedTypeSymbol targetType)
                        {
                            CollectTypeGraph(targetType, stxSerializedTypes);
                        }
                    }
                }

                // Collect CoreWCF [XmlSerializerFormat] contract DTOs (on either contract type or individual operation methods)
                if (coreWcfXmlFormatAttr is not null)
                {
                    bool typeHasXmlFormat = HasAttribute(typeSymbol, coreWcfXmlFormatAttr);
                    foreach (ISymbol member in typeSymbol.GetMembers())
                    {
                        if (member is IMethodSymbol method
                            && (typeHasXmlFormat || HasAttribute(method, coreWcfXmlFormatAttr)))
                        {
                            CollectTypeGraph(method.ReturnType, wcfXmlFormatTypes);
                            foreach (IParameterSymbol param in method.Parameters)
                            {
                                CollectTypeGraph(param.Type, wcfXmlFormatTypes);
                            }
                        }
                    }
                }

                ValidateStxAttributesOnType(ctx, typeSymbol, ienumerableType);
            }, SymbolKind.NamedType);

            // 2. Collect types passed directly to System.Text.Xml.XmlSerializer.*<T> or typeof(T)
            startContext.RegisterOperationAction(ctx =>
            {
                var invocation = (IInvocationOperation)ctx.Operation;
                if (!SymbolEqualityComparer.Default.Equals(invocation.TargetMethod.ContainingType, symbols.StxXmlSerializer))
                {
                    return;
                }

                foreach (ITypeSymbol typeArg in invocation.TargetMethod.TypeArguments)
                {
                    CollectTypeGraph(typeArg, stxSerializedTypes);
                }

                foreach (IArgumentOperation arg in invocation.Arguments)
                {
                    if (arg.Value is ITypeOfOperation typeOfOp)
                    {
                        CollectTypeGraph(typeOfOp.TypeOperand, stxSerializedTypes);
                    }
                }
            }, OperationKind.Invocation);

            // 3. Report STX1005 at compilation end for every collected System.Text.Xml model type
            startContext.RegisterCompilationEndAction(endContext =>
            {
                foreach (INamedTypeSymbol modelType in stxSerializedTypes.Keys)
                {
                    if (!SymbolEqualityComparer.Default.Equals(modelType.ContainingAssembly, endContext.Compilation.Assembly)
                        || wcfXmlFormatTypes.ContainsKey(modelType))
                    {
                        continue;
                    }

                    ReportLegacyAttributesOnSymbol(endContext, modelType);
                    foreach (ISymbol member in modelType.GetMembers())
                    {
                        if (member is IPropertySymbol or IFieldSymbol)
                        {
                            ReportLegacyAttributesOnSymbol(endContext, member);
                        }
                    }
                }
            });
        });
    }

    private static void ValidateStxAttributesOnType(
        SymbolAnalysisContext context,
        INamedTypeSymbol typeSymbol,
        INamedTypeSymbol? ienumerableType)
    {
        foreach (AttributeData attr in typeSymbol.GetAttributes())
        {
            if (!IsStxSerializationAttribute(attr, out string? attrName))
            {
                continue;
            }

            if (s_stxNamedAttributes.Contains(attrName!))
            {
                ValidateAttributeNCName(context, attr, attrName!);
            }

            if (string.Equals(attrName, "XmlIgnoreAttribute", StringComparison.Ordinal))
            {
                int condVal = 1; // Default XmlIgnoreAttribute.Condition is XmlIgnoreCondition.Always
                foreach (KeyValuePair<string, TypedConstant> named in attr.NamedArguments)
                {
                    if (string.Equals(named.Key, "Condition", StringComparison.Ordinal)
                        && named.Value.Value is int explicitVal)
                    {
                        condVal = explicitVal;
                    }
                }

                // Only Always (1) and undefined enum values are invalid at type level; WhenWriting (4) and WhenReading (5) are valid defaults
                if (condVal == 1 || condVal is < 0 or > 5)
                {
                    Location? loc = attr.ApplicationSyntaxReference?.GetSyntax(context.CancellationToken).GetLocation();
                    context.ReportDiagnostic(Diagnostic.Create(
                        s_invalidAttributeOrNameRule,
                        loc ?? typeSymbol.Locations.FirstOrDefault() ?? Location.None,
                        $"Type '{typeSymbol.Name}' cannot specify [XmlIgnore(Condition = XmlIgnoreCondition.Always)]"));
                }
            }

            if (string.Equals(attrName, "XmlUnmappedMemberHandlingAttribute", StringComparison.Ordinal))
            {
                bool isInvalidTarget = typeSymbol.TypeKind == TypeKind.Struct
                    || (typeSymbol.SpecialType != SpecialType.System_String
                        && ienumerableType is not null
                        && typeSymbol.AllInterfaces.Contains(ienumerableType, SymbolEqualityComparer.Default));

                if (isInvalidTarget)
                {
                    Location? loc = attr.ApplicationSyntaxReference?.GetSyntax(context.CancellationToken).GetLocation();
                    context.ReportDiagnostic(Diagnostic.Create(
                        s_invalidAttributeOrNameRule,
                        loc ?? typeSymbol.Locations.FirstOrDefault() ?? Location.None,
                        $"[XmlUnmappedMemberHandling] is not supported on struct or collection type '{typeSymbol.Name}'"));
                }
            }
        }

        int xmlTextCount = 0;
        foreach (ISymbol member in typeSymbol.GetMembers())
        {
            if (member is not (IPropertySymbol or IFieldSymbol) || member.IsStatic)
            {
                continue;
            }

            foreach (AttributeData attr in member.GetAttributes())
            {
                if (!IsStxSerializationAttribute(attr, out string? attrName))
                {
                    continue;
                }

                if (s_stxNamedAttributes.Contains(attrName!))
                {
                    ValidateAttributeNCName(context, attr, attrName!);
                }

                if (string.Equals(attrName, "XmlTextAttribute", StringComparison.Ordinal))
                {
                    xmlTextCount++;
                    if (xmlTextCount > 1)
                    {
                        Location? loc = attr.ApplicationSyntaxReference?.GetSyntax(context.CancellationToken).GetLocation();
                        context.ReportDiagnostic(Diagnostic.Create(
                            s_invalidAttributeOrNameRule,
                            loc ?? member.Locations.FirstOrDefault() ?? Location.None,
                            $"Type '{typeSymbol.Name}' declares more than one [XmlText] member"));
                    }
                }
            }
        }
    }

    private static void ValidateAttributeNCName(SymbolAnalysisContext context, AttributeData attr, string attrName)
    {
        string? literalName = null;

        if (attr.ConstructorArguments.Length > 0 && attr.ConstructorArguments[0].Value is string ctorName)
        {
            literalName = ctorName;
        }

        foreach (KeyValuePair<string, TypedConstant> named in attr.NamedArguments)
        {
            if (string.Equals(named.Key, "ElementName", StringComparison.Ordinal) && named.Value.Value is string propName)
            {
                literalName = propName;
            }
        }

        if (literalName is null)
        {
            return;
        }

        // Empty string is permitted on XmlElement, XmlArray, and XmlArrayItem (means inferred/default name)
        bool allowEmpty = string.Equals(attrName, "XmlElementAttribute", StringComparison.Ordinal)
            || string.Equals(attrName, "XmlArrayAttribute", StringComparison.Ordinal)
            || string.Equals(attrName, "XmlArrayItemAttribute", StringComparison.Ordinal);

        if (allowEmpty && literalName.Length == 0)
        {
            return;
        }

        if (!XmlNameValidator.IsValidNCName(literalName))
        {
            Location? loc = attr.ApplicationSyntaxReference?.GetSyntax(context.CancellationToken).GetLocation();
            context.ReportDiagnostic(Diagnostic.Create(
                s_invalidAttributeOrNameRule,
                loc ?? Location.None,
                $"'{literalName}' in [{attrName}] is not a valid XML NCName"));
        }
    }

    private static void ReportLegacyAttributesOnSymbol(CompilationAnalysisContext context, ISymbol symbol)
    {
        foreach (AttributeData attr in symbol.GetAttributes())
        {
            if (attr.AttributeClass is not { } attrClass)
            {
                continue;
            }

            if (!string.Equals(attrClass.ContainingNamespace?.ToDisplayString(), "System.Xml.Serialization", StringComparison.Ordinal))
            {
                continue;
            }

            if (!s_legacyXmlAttributeNames.Contains(attrClass.Name))
            {
                continue;
            }

            Location? loc = attr.ApplicationSyntaxReference?.GetSyntax(context.CancellationToken).GetLocation();
            if (loc is null)
            {
                continue;
            }

            context.ReportDiagnostic(Diagnostic.Create(
                s_legacyAttributeIgnoredRule,
                loc,
                attrClass.Name,
                symbol.Name));
        }
    }

    private static bool IsStxSerializationAttribute(AttributeData attr, out string? name)
    {
        if (attr.AttributeClass is { } attrClass
            && string.Equals(attrClass.ContainingNamespace?.ToDisplayString(), "System.Text.Xml.Serialization", StringComparison.Ordinal))
        {
            name = attrClass.Name;
            return true;
        }

        name = null;
        return false;
    }

    private static bool HasAttribute(ISymbol symbol, INamedTypeSymbol attributeType)
    {
        foreach (AttributeData attr in symbol.GetAttributes())
        {
            if (SymbolEqualityComparer.Default.Equals(attr.AttributeClass, attributeType))
            {
                return true;
            }
        }

        return false;
    }

    private static void CollectTypeGraph(ITypeSymbol type, ConcurrentDictionary<INamedTypeSymbol, byte> visited)
    {
        if (type is IArrayTypeSymbol arrayType)
        {
            CollectTypeGraph(arrayType.ElementType, visited);
            return;
        }

        if (type is not INamedTypeSymbol named)
        {
            return;
        }

        // Unwrap generic arguments (e.g., List<Order>, Task<Order>, Nullable<T>)
        foreach (ITypeSymbol arg in named.TypeArguments)
        {
            CollectTypeGraph(arg, visited);
        }

        if (named.SpecialType != SpecialType.None
            || named.TypeKind is not (TypeKind.Class or TypeKind.Struct or TypeKind.Enum))
        {
            return;
        }

        INamedTypeSymbol canonical = named.IsGenericType ? named.OriginalDefinition : named;
        if (!visited.TryAdd(canonical, 0))
        {
            return;
        }

        if (canonical.BaseType is not null && canonical.BaseType.SpecialType == SpecialType.None)
        {
            CollectTypeGraph(canonical.BaseType, visited);
        }

        foreach (ISymbol member in canonical.GetMembers())
        {
            if (member is IPropertySymbol prop && !prop.IsStatic)
            {
                CollectTypeGraph(prop.Type, visited);
            }
            else if (member is IFieldSymbol field && !field.IsStatic && !field.IsImplicitlyDeclared)
            {
                CollectTypeGraph(field.Type, visited);
            }
        }
    }
}
