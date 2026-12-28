using System.Collections.Concurrent;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace CoreXml.Analyzers.Migration;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class BclSerializationMigrationAnalyzer : DiagnosticAnalyzer
{
    public const string FixKindProperty = "FixKind";
    public const string TargetTypeFullNameProperty = "TargetTypeFullName";
    public const string UseNonGenericOverloadProperty = "UseNonGenericOverload";
    public const string FixKindInlineSerialize = "InlineSerialize";
    public const string FixKindInlineDeserialize = "InlineDeserialize";
    public const string FixKindInlineDataContractWrite = "InlineDataContractWrite";
    public const string FixKindInlineDataContractRead = "InlineDataContractRead";
    public const string FixKindInlineDeserializeStringReader = "InlineDeserializeStringReader";
    public const string FixKindLocalSerializer = "LocalSerializer";
    public const string FixKindLocalDataContract = "LocalDataContract";
    public const string FixKindNamespacesCtor = "NamespacesCtor";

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

    private static readonly DiagnosticDescriptor s_migrateBclXmlSerializerRule = new(
        DiagnosticIds.MigrateBclXmlSerializer,
        "Migrate System.Xml.Serialization.XmlSerializer to CoreXml.XmlSerializer",
        "Consider migrating 'System.Xml.Serialization.XmlSerializer' to static 'CoreXml.XmlSerializer' (with XmlSerializerContext for NativeAOT)",
        DiagnosticCategories.Migration,
        DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.MigrateBclXmlSerializer));

    private static readonly DiagnosticDescriptor s_migrateLegacyAttributeRule = new(
        DiagnosticIds.MigrateLegacySerializationAttribute,
        "Migrate System.Xml.Serialization attribute to CoreXml.Serialization",
        "Consider migrating 'System.Xml.Serialization.{0}' on '{1}' to 'CoreXml.Serialization.{0}'",
        DiagnosticCategories.Migration,
        DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.MigrateLegacySerializationAttribute),
        customTags: WellKnownDiagnosticTags.CompilationEnd);

    private static readonly DiagnosticDescriptor s_migrateAttributeOverridesRule = new(
        DiagnosticIds.MigrateXmlAttributeOverrides,
        "Migrate XmlAttributeOverrides to IXmlTypeInfoResolver.WithAddedModifier or XmlRootOverride",
        "CoreXml does not use XmlAttributeOverrides; migrate to 'IXmlTypeInfoResolver.WithAddedModifier' or 'XmlRootOverride'",
        DiagnosticCategories.Migration,
        DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.MigrateXmlAttributeOverrides));

    private static readonly DiagnosticDescriptor s_migrateDataContractSerializerRule = new(
        DiagnosticIds.MigrateDataContractSerializer,
        "Migrate DataContractSerializer to CoreXml with DataContractXmlTypeInfoResolver",
        "Consider migrating 'DataContractSerializer' to 'CoreXml.XmlSerializer' with 'DataContractXmlTypeInfoResolver.CreateOptions()' or '[XmlSourceGenerationOptions(UseDataContractAttributes = true)]'",
        DiagnosticCategories.Migration,
        DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.MigrateDataContractSerializer));

    private static readonly DiagnosticDescriptor s_migrateIXmlSerializableRule = new(
        DiagnosticIds.MigrateIXmlSerializable,
        "Register IXmlSerializable types with XmlSerializableConverterFactory for CoreXml",
        "Type '{0}' implements IXmlSerializable; register 'XmlSerializableConverter<{0}>' or 'XmlSerializableConverterFactory.CreateAotSafe()' on XmlSerializerOptions.Converters when migrating to CoreXml",
        DiagnosticCategories.Migration,
        DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.MigrateIXmlSerializable));

    private static readonly DiagnosticDescriptor s_migrateNamespacesRule = new(
        DiagnosticIds.MigrateXmlSerializerNamespaces,
        "Migrate System.Xml.Serialization.XmlSerializerNamespaces to CoreXml.Serialization",
        "Consider migrating 'System.Xml.Serialization.XmlSerializerNamespaces' to 'CoreXml.Serialization.XmlSerializerNamespaces' on XmlSerializerOptions.Namespaces or XmlRootOverride",
        DiagnosticCategories.Migration,
        DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.MigrateXmlSerializerNamespaces));

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
    [
        s_migrateBclXmlSerializerRule,
        s_migrateLegacyAttributeRule,
        s_migrateAttributeOverridesRule,
        s_migrateDataContractSerializerRule,
        s_migrateIXmlSerializableRule,
        s_migrateNamespacesRule,
    ];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterCompilationStartAction(static startContext =>
        {
            var symbols = new WellKnownSymbols(startContext.Compilation);
            INamedTypeSymbol? xmlAttrOverridesType = startContext.Compilation.GetTypeByMetadataName("System.Xml.Serialization.XmlAttributeOverrides");
            INamedTypeSymbol? iXmlSerializableType = startContext.Compilation.GetTypeByMetadataName("System.Xml.Serialization.IXmlSerializable");
            INamedTypeSymbol? bclNamespacesType = startContext.Compilation.GetTypeByMetadataName("System.Xml.Serialization.XmlSerializerNamespaces");
            INamedTypeSymbol? streamType = startContext.Compilation.GetTypeByMetadataName("System.IO.Stream");
            INamedTypeSymbol? stringReaderType = startContext.Compilation.GetTypeByMetadataName("System.IO.StringReader");
            INamedTypeSymbol? coreWcfXmlFormatAttr = startContext.Compilation.GetTypeByMetadataName("CoreWCF.XmlSerializerFormatAttribute");

            if (symbols.BclXmlSerializer is null
                && symbols.BclDataContractSerializer is null
                && xmlAttrOverridesType is null
                && iXmlSerializableType is null
                && bclNamespacesType is null)
            {
                return;
            }

            var candidateTypes = new ConcurrentDictionary<INamedTypeSymbol, byte>(SymbolEqualityComparer.Default);
            var stxSerializedTypes = new ConcurrentDictionary<INamedTypeSymbol, byte>(SymbolEqualityComparer.Default);
            var wcfXmlFormatTypes = new ConcurrentDictionary<INamedTypeSymbol, byte>(SymbolEqualityComparer.Default);

            startContext.RegisterOperationAction(
                ctx => AnalyzeObjectCreation(ctx, symbols, xmlAttrOverridesType, bclNamespacesType, streamType, stringReaderType),
                OperationKind.ObjectCreation);

            if (symbols.HasCore)
            {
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
                        if (UnwrapConversion(arg.Value) is ITypeOfOperation typeOfOp)
                        {
                            CollectTypeGraph(typeOfOp.TypeOperand, stxSerializedTypes);
                        }
                    }
                }, OperationKind.Invocation);
            }

            startContext.RegisterSymbolAction(ctx =>
            {
                var typeSymbol = (INamedTypeSymbol)ctx.Symbol;

                // Collect [XmlSerializable(typeof(T))] registrations so CXML3002 doesn't duplicate CXML1005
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

                // Collect CoreWCF [XmlSerializerFormat] contract interfaces and DTOs (both interface-level and operation-level)
                if (coreWcfXmlFormatAttr is not null)
                {
                    bool typeHasXmlFormat = HasAttribute(typeSymbol, coreWcfXmlFormatAttr);
                    if (typeHasXmlFormat)
                    {
                        wcfXmlFormatTypes.TryAdd(typeSymbol, 0);
                    }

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

                if (!SymbolEqualityComparer.Default.Equals(typeSymbol.ContainingAssembly, ctx.Compilation.Assembly))
                {
                    return;
                }

                // CXML3005: Type implements System.Xml.Serialization.IXmlSerializable
                if (iXmlSerializableType is not null
                    && typeSymbol.TypeKind is TypeKind.Class or TypeKind.Struct
                    && typeSymbol.AllInterfaces.Contains(iXmlSerializableType, SymbolEqualityComparer.Default))
                {
                    ctx.ReportDiagnostic(Diagnostic.Create(
                        s_migrateIXmlSerializableRule,
                        typeSymbol.Locations.FirstOrDefault() ?? Location.None,
                        typeSymbol.Name));
                }

                candidateTypes.TryAdd(typeSymbol, 0);
            }, SymbolKind.NamedType);

            startContext.RegisterCompilationEndAction(endContext =>
            {
                foreach (INamedTypeSymbol typeSymbol in candidateTypes.Keys)
                {
                    if (wcfXmlFormatTypes.ContainsKey(typeSymbol))
                    {
                        continue;
                    }

                    // Avoid duplicating CXML1005 (Warning) when CoreXml already serializes this type
                    if (symbols.HasCore && stxSerializedTypes.ContainsKey(typeSymbol))
                    {
                        continue;
                    }

                    ReportLegacyAttributes(endContext, typeSymbol);
                    foreach (ISymbol member in typeSymbol.GetMembers())
                    {
                        if (member is IPropertySymbol or IFieldSymbol)
                        {
                            ReportLegacyAttributes(endContext, member);
                        }
                    }
                }
            });
        });
    }

    private static void AnalyzeObjectCreation(
        OperationAnalysisContext context,
        WellKnownSymbols symbols,
        INamedTypeSymbol? xmlAttrOverridesType,
        INamedTypeSymbol? bclNamespacesType,
        INamedTypeSymbol? streamType,
        INamedTypeSymbol? stringReaderType)
    {
        var creation = (IObjectCreationOperation)context.Operation;
        INamedTypeSymbol? createdType = creation.Type as INamedTypeSymbol;
        if (createdType is null)
        {
            return;
        }

        // CXML3001: new System.Xml.Serialization.XmlSerializer(...)
        if (symbols.BclXmlSerializer is not null && SymbolEqualityComparer.Default.Equals(createdType, symbols.BclXmlSerializer))
        {
            if (symbols.HasCore
                && streamType is not null
                && TryMatchInlineSerializerCall(
                    context.Compilation,
                    creation,
                    streamType,
                    stringReaderType,
                    "Serialize",
                    "Deserialize",
                    allowStringReader: true,
                    out IInvocationOperation? call,
                    out ITypeSymbol? targetType,
                    out bool isSerialize,
                    out bool isStringReader,
                    out bool useNonGeneric))
            {
                string fixKind = isSerialize
                    ? FixKindInlineSerialize
                    : (isStringReader ? FixKindInlineDeserializeStringReader : FixKindInlineDeserialize);
                ImmutableDictionary<string, string?> props = ImmutableDictionary.CreateBuilder<string, string?>(StringComparer.Ordinal)
                    .AddPair(FixKindProperty, fixKind)
                    .AddPair(TargetTypeFullNameProperty, targetType!.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat))
                    .AddPair(UseNonGenericOverloadProperty, useNonGeneric ? "true" : "false")
                    .ToImmutable();

                context.ReportDiagnostic(Diagnostic.Create(
                    s_migrateBclXmlSerializerRule,
                    call!.Syntax.GetLocation(),
                    props));
            }
            else if (symbols.HasCore
                && streamType is not null
                && TryMatchSafeLocalSerializer(
                    context.Compilation,
                    creation,
                    streamType,
                    stringReaderType,
                    "Serialize",
                    "Deserialize",
                    allowStringReader: true,
                    out ITypeSymbol? localTargetType))
            {
                ImmutableDictionary<string, string?> props = ImmutableDictionary.CreateBuilder<string, string?>(StringComparer.Ordinal)
                    .AddPair(FixKindProperty, FixKindLocalSerializer)
                    .AddPair(TargetTypeFullNameProperty, localTargetType!.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat))
                    .ToImmutable();

                context.ReportDiagnostic(Diagnostic.Create(
                    s_migrateBclXmlSerializerRule,
                    creation.Syntax.GetLocation(),
                    props));
            }
            else
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_migrateBclXmlSerializerRule,
                    creation.Syntax.GetLocation()));
            }

            return;
        }

        // CXML3003: new System.Xml.Serialization.XmlAttributeOverrides()
        if (xmlAttrOverridesType is not null && SymbolEqualityComparer.Default.Equals(createdType, xmlAttrOverridesType))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_migrateAttributeOverridesRule,
                creation.Syntax.GetLocation()));
            return;
        }

        // CXML3004: new System.Runtime.Serialization.DataContractSerializer(...)
        if (symbols.BclDataContractSerializer is not null && SymbolEqualityComparer.Default.Equals(createdType, symbols.BclDataContractSerializer))
        {
            if (symbols.HasCore
                && streamType is not null
                && TryMatchInlineSerializerCall(
                    context.Compilation,
                    creation,
                    streamType,
                    stringReaderType: null,
                    "WriteObject",
                    "ReadObject",
                    allowStringReader: false,
                    out IInvocationOperation? call,
                    out ITypeSymbol? targetType,
                    out bool isWrite,
                    out _,
                    out bool useNonGeneric))
            {
                ImmutableDictionary<string, string?> props = ImmutableDictionary.CreateBuilder<string, string?>(StringComparer.Ordinal)
                    .AddPair(FixKindProperty, isWrite ? FixKindInlineDataContractWrite : FixKindInlineDataContractRead)
                    .AddPair(TargetTypeFullNameProperty, targetType!.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat))
                    .AddPair(UseNonGenericOverloadProperty, useNonGeneric ? "true" : "false")
                    .ToImmutable();

                context.ReportDiagnostic(Diagnostic.Create(
                    s_migrateDataContractSerializerRule,
                    call!.Syntax.GetLocation(),
                    props));
            }
            else if (symbols.HasCore
                && streamType is not null
                && TryMatchSafeLocalSerializer(
                    context.Compilation,
                    creation,
                    streamType,
                    stringReaderType: null,
                    "WriteObject",
                    "ReadObject",
                    allowStringReader: false,
                    out ITypeSymbol? localDcTargetType))
            {
                ImmutableDictionary<string, string?> props = ImmutableDictionary.CreateBuilder<string, string?>(StringComparer.Ordinal)
                    .AddPair(FixKindProperty, FixKindLocalDataContract)
                    .AddPair(TargetTypeFullNameProperty, localDcTargetType!.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat))
                    .ToImmutable();

                context.ReportDiagnostic(Diagnostic.Create(
                    s_migrateDataContractSerializerRule,
                    creation.Syntax.GetLocation(),
                    props));
            }
            else
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_migrateDataContractSerializerRule,
                    creation.Syntax.GetLocation()));
            }

            return;
        }

        // CXML3006: new System.Xml.Serialization.XmlSerializerNamespaces(...)
        if (bclNamespacesType is not null && SymbolEqualityComparer.Default.Equals(createdType, bclNamespacesType))
        {
            bool canAutoFix = symbols.HasCore
                && creation.Arguments.Length == 0
                && IsSafeVarLocalForTypeReplacement(creation);
            ImmutableDictionary<string, string?> props = canAutoFix
                ? ImmutableDictionary<string, string?>.Empty.Add(FixKindProperty, FixKindNamespacesCtor)
                : ImmutableDictionary<string, string?>.Empty;

            context.ReportDiagnostic(Diagnostic.Create(
                s_migrateNamespacesRule,
                creation.Syntax.GetLocation(),
                props));
        }
    }

    private static void ReportLegacyAttributes(CompilationAnalysisContext context, ISymbol symbol)
    {
        foreach (AttributeData attr in symbol.GetAttributes())
        {
            if (attr.AttributeClass is not { } attrClass
                || !string.Equals(attrClass.ContainingNamespace?.ToDisplayString(), "System.Xml.Serialization", StringComparison.Ordinal)
                || !s_legacyXmlAttributeNames.Contains(attrClass.Name))
            {
                continue;
            }

            Location? loc = attr.ApplicationSyntaxReference?.GetSyntax(context.CancellationToken).GetLocation();
            if (loc is null)
            {
                continue;
            }

            context.ReportDiagnostic(Diagnostic.Create(
                s_migrateLegacyAttributeRule,
                loc,
                attrClass.Name,
                symbol.Name));
        }
    }

    private static bool TryMatchInlineSerializerCall(
        Compilation compilation,
        IObjectCreationOperation creation,
        INamedTypeSymbol streamType,
        INamedTypeSymbol? stringReaderType,
        string writeMethodName,
        string readMethodName,
        bool allowStringReader,
        out IInvocationOperation? invocation,
        out ITypeSymbol? targetType,
        out bool isWrite,
        out bool isStringReader,
        out bool useNonGeneric)
    {
        invocation = null;
        targetType = null;
        isWrite = false;
        isStringReader = false;
        useNonGeneric = false;

        if (creation.Arguments.Length != 1
            || UnwrapConversion(creation.Arguments[0].Value) is not ITypeOfOperation typeOfOp
            || !IsValidGenericTypeArgument(typeOfOp.TypeOperand))
        {
            return false;
        }

        if (creation.Parent is not IInvocationOperation parentCall
            || !ReferenceEquals(parentCall.Instance, creation))
        {
            return false;
        }

        targetType = typeOfOp.TypeOperand;
        if (TryMatchSerializerMethodCall(
                compilation,
                parentCall,
                targetType,
                streamType,
                stringReaderType,
                writeMethodName,
                readMethodName,
                allowStringReader,
                out isWrite,
                out isStringReader,
                out useNonGeneric))
        {
            invocation = parentCall;
            return true;
        }

        targetType = null;
        return false;
    }

    private static bool TryMatchSafeLocalSerializer(
        Compilation compilation,
        IObjectCreationOperation creation,
        INamedTypeSymbol streamType,
        INamedTypeSymbol? stringReaderType,
        string writeMethodName,
        string readMethodName,
        bool allowStringReader,
        out ITypeSymbol? targetType)
    {
        targetType = null;
        if (creation.Arguments.Length != 1
            || UnwrapConversion(creation.Arguments[0].Value) is not ITypeOfOperation typeOfOp
            || !IsValidGenericTypeArgument(typeOfOp.TypeOperand))
        {
            return false;
        }

        if (creation.Syntax.Parent is not EqualsValueClauseSyntax
            {
                Parent: VariableDeclaratorSyntax
                {
                    Parent: VariableDeclarationSyntax
                    {
                        Variables.Count: 1,
                        Parent: LocalDeclarationStatementSyntax { Parent: BlockSyntax block } localDecl
                    }
                }
            }
            || !localDecl.UsingKeyword.IsKind(Microsoft.CodeAnalysis.CSharp.SyntaxKind.None))
        {
            return false;
        }

        IOperation? parentOp = creation.Parent;
        while (parentOp is IConversionOperation { IsImplicit: true } conv
            && SymbolEqualityComparer.Default.Equals(conv.Type, creation.Type))
        {
            parentOp = conv.Parent;
        }

        if (parentOp is not IVariableInitializerOperation { Parent: IVariableDeclaratorOperation declarator })
        {
            return false;
        }

        ILocalSymbol local = declarator.Symbol;
        IOperation root = creation;
        while (root.Parent is not null)
        {
            root = root.Parent;
        }

        int callCount = 0;
        ITypeSymbol candidateTarget = typeOfOp.TypeOperand;
        foreach (IOperation op in root.Descendants())
        {
            if (op is not ILocalReferenceOperation localRef
                || !SymbolEqualityComparer.Default.Equals(localRef.Local, local))
            {
                continue;
            }

            if (localRef.Parent is not IInvocationOperation call
                || !ReferenceEquals(call.Instance, localRef)
                || !IsDescendantOf(call.Syntax, block)
                || ArgumentsReferenceLocal(call.Arguments, local)
                || !TryMatchSerializerMethodCall(
                    compilation,
                    call,
                    candidateTarget,
                    streamType,
                    stringReaderType,
                    writeMethodName,
                    readMethodName,
                    allowStringReader,
                    out _,
                    out _,
                    out _))
            {
                return false;
            }

            callCount++;
        }

        if (callCount == 0)
        {
            return false;
        }

        targetType = candidateTarget;
        return true;
    }

    private static bool ArgumentsReferenceLocal(ImmutableArray<IArgumentOperation> arguments, ILocalSymbol local)
    {
        foreach (IArgumentOperation arg in arguments)
        {
            foreach (IOperation descendant in arg.Value.DescendantsAndSelf())
            {
                if (descendant is ILocalReferenceOperation r && SymbolEqualityComparer.Default.Equals(r.Local, local))
                {
                    return true;
                }
            }
        }

        return false;
    }

    internal static bool TryMatchSerializerMethodCall(
        Compilation compilation,
        IInvocationOperation call,
        ITypeSymbol targetType,
        INamedTypeSymbol streamType,
        INamedTypeSymbol? stringReaderType,
        string writeMethodName,
        string readMethodName,
        bool allowStringReader,
        out bool isWrite,
        out bool isStringReader,
        out bool useNonGeneric)
    {
        isWrite = false;
        isStringReader = false;
        useNonGeneric = false;

        string name = call.TargetMethod.Name;
        if (string.Equals(name, writeMethodName, StringComparison.Ordinal)
            && call.Arguments.Length == 2
            && call.Arguments[0].Syntax is ArgumentSyntax { NameColon: null }
            && call.Arguments[1].Syntax is ArgumentSyntax { NameColon: null }
            && DerivesFromOrEquals(call.Arguments[0].Parameter?.Type as INamedTypeSymbol, streamType))
        {
            isWrite = true;
            IOperation rawValue = UnwrapConversion(call.Arguments[1].Value);
            ITypeSymbol? valueType = rawValue.Type;
            useNonGeneric = valueType is null
                || valueType.TypeKind == TypeKind.Dynamic
                || valueType.NullableAnnotation == NullableAnnotation.Annotated
                || !compilation.ClassifyCommonConversion(valueType, targetType).IsImplicit;
            return true;
        }

        if (string.Equals(name, readMethodName, StringComparison.Ordinal)
            && call.Arguments.Length == 1
            && call.Arguments[0].Syntax is ArgumentSyntax { NameColon: null })
        {
            if (DerivesFromOrEquals(call.Arguments[0].Parameter?.Type as INamedTypeSymbol, streamType))
            {
                isWrite = false;
                isStringReader = false;
                useNonGeneric = !IsGenericDeserializeContextSafe(call, targetType);
                return true;
            }

            if (allowStringReader
                && stringReaderType is not null
                && UnwrapConversion(call.Arguments[0].Value) is IObjectCreationOperation srCreation
                && SymbolEqualityComparer.Default.Equals(srCreation.Type, stringReaderType)
                && srCreation.Arguments.Length == 1
                && srCreation.Arguments[0].Syntax is ArgumentSyntax { NameColon: null }
                && IsNonNullStringArgument(srCreation.Arguments[0]))
            {
                isWrite = false;
                isStringReader = true;
                useNonGeneric = !IsGenericDeserializeContextSafe(call, targetType);
                return true;
            }
        }

        return false;
    }

    private static bool IsDescendantOf(SyntaxNode node, SyntaxNode ancestor)
    {
        for (SyntaxNode? cur = node.Parent; cur is not null; cur = cur.Parent)
        {
            if (cur == ancestor)
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsValidGenericTypeArgument(ITypeSymbol type)
    {
        if (type.SpecialType == SpecialType.System_Void
            || type.IsStatic
            || type.IsRefLikeType
            || type.TypeKind is TypeKind.Pointer or TypeKind.FunctionPointer or TypeKind.Error or TypeKind.Dynamic)
        {
            return false;
        }

        if (type is INamedTypeSymbol { IsUnboundGenericType: true })
        {
            return false;
        }

        return true;
    }

    private static bool IsGenericDeserializeContextSafe(IInvocationOperation deserializeCall, ITypeSymbol targetType)
    {
        // Expression statement (return value discarded): Deserialize<T>(stream);
        if (deserializeCall.Parent is IExpressionStatementOperation)
        {
            return true;
        }

        // Explicit cast directly to T or Nullable<T>: (Order?)new XmlSerializer(typeof(Order)).Deserialize(stream)
        if (deserializeCall.Parent is IConversionOperation { IsImplicit: false, Type: { } castTarget })
        {
            ITypeSymbol unwrappedCast = castTarget is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T, TypeArguments.Length: 1 } nullable
                ? nullable.TypeArguments[0]
                : castTarget;

            if (SymbolEqualityComparer.Default.Equals(unwrappedCast, targetType))
            {
                return true;
            }
        }

        // Otherwise emit non-generic Deserialize(stream, typeof(T), ...) returning object? for 100% drop-in compile compatibility
        return false;
    }

    internal static bool IsSafeVarLocalForTypeReplacement(IOperation initializerValue)
    {
        if (initializerValue.Syntax.Parent is not EqualsValueClauseSyntax
            {
                Parent: VariableDeclaratorSyntax
                {
                    Parent: VariableDeclarationSyntax { Type.IsVar: true }
                }
            })
        {
            return false;
        }

        if (initializerValue.Parent is not IVariableInitializerOperation { Parent: IVariableDeclaratorOperation declarator })
        {
            return false;
        }

        ILocalSymbol local = declarator.Symbol;
        IOperation root = initializerValue;
        while (root.Parent is not null)
        {
            root = root.Parent;
        }

        // Strict allowlist: only permit proven-compatible member usages on CoreXml.Serialization.XmlSerializerNamespaces
        foreach (IOperation op in root.Descendants())
        {
            if (op is not ILocalReferenceOperation localRef
                || !SymbolEqualityComparer.Default.Equals(localRef.Local, local))
            {
                continue;
            }

            // Allow: ns.Add(nonNullString, nonNullString)
            if (localRef.Parent is IInvocationOperation call
                && ReferenceEquals(call.Instance, localRef)
                && string.Equals(call.TargetMethod.Name, "Add", StringComparison.Ordinal)
                && call.Arguments.Length == 2
                && IsNonNullStringArgument(call.Arguments[0])
                && IsNonNullStringArgument(call.Arguments[1]))
            {
                continue;
            }

            // Allow: ns.Count
            if (localRef.Parent is IPropertyReferenceOperation prop
                && ReferenceEquals(prop.Instance, localRef)
                && string.Equals(prop.Property.Name, "Count", StringComparison.Ordinal))
            {
                continue;
            }

            // Allow: _ = ns;
            if (localRef.Parent is ISimpleAssignmentOperation { Target: IDiscardOperation } discardAssign
                && ReferenceEquals(discardAssign.Value, localRef))
            {
                continue;
            }

            return false;
        }

        return true;
    }

    private static bool IsNonNullStringArgument(IArgumentOperation arg)
    {
        if (arg.Parameter?.Type.SpecialType != SpecialType.System_String)
        {
            return false;
        }

        IOperation value = UnwrapConversion(arg.Value);
        if (value.ConstantValue is { HasValue: true, Value: null })
        {
            return false;
        }

        return value.Type?.SpecialType == SpecialType.System_String
            && value.Type.NullableAnnotation != NullableAnnotation.Annotated;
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

internal static class ImmutableDictionaryBuilderExtensions
{
    public static ImmutableDictionary<string, string?>.Builder AddPair(
        this ImmutableDictionary<string, string?>.Builder builder,
        string key,
        string? value)
    {
        builder[key] = value;
        return builder;
    }
}
