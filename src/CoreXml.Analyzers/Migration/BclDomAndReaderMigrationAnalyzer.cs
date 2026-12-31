using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace CoreXml.Analyzers.Migration;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class BclDomAndReaderMigrationAnalyzer : DiagnosticAnalyzer
{
    public const string ReplacementTargetProperty = "ReplacementTarget";
    public const string FixKindProperty = "FixKind";
    public const string FixKindXmlDocumentLoad = "XmlDocumentLoad";
    public const string TargetXmlElementNodeParse = "XmlElementNode.Parse";
    public const string TargetXmlDocumentNodeParse = "XmlDocumentNode.Parse";
    public const string TargetXmlNamespaceGet = "XmlNamespace.Get";
    public const string TargetXmlExpandedNameGet = "XmlExpandedName.Get";

    private static readonly DiagnosticDescriptor s_migrateXmlLinqRule = new(
        DiagnosticIds.MigrateXmlLinq,
        "Migrate System.Xml.Linq types to CoreXml.Nodes or Dom.XmlDocument",
        "Consider migrating '{0}' to '{1}' (or pooled 'CoreXml.Dom.XmlDocument' for read-only traversal)",
        DiagnosticCategories.Migration,
        DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.MigrateXmlLinq));

    private static readonly DiagnosticDescriptor s_migrateBclXmlDocumentRule = new(
        DiagnosticIds.MigrateBclXmlDocument,
        "Migrate System.Xml.XmlDocument to Dom.XmlDocument or Nodes.XmlDocumentNode",
        "Consider migrating 'System.Xml.XmlDocument' to pooled read-only 'CoreXml.Dom.XmlDocument' (IDisposable) or mutable 'CoreXml.Nodes.XmlDocumentNode'",
        DiagnosticCategories.Migration,
        DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.MigrateBclXmlDocument));

    private static readonly DiagnosticDescriptor s_migrateBclXmlReaderRule = new(
        DiagnosticIds.MigrateBclXmlReader,
        "Migrate System.Xml.XmlReader to Utf8XmlReader or CoreXmlReader",
        "Consider migrating 'System.Xml.XmlReader.Create' to zero-allocation UTF-8 'Utf8XmlReader' (ref struct) or 'CoreXmlReader'",
        DiagnosticCategories.Migration,
        DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.MigrateBclXmlReader));

    private static readonly DiagnosticDescriptor s_migrateBclXmlWriterRule = new(
        DiagnosticIds.MigrateBclXmlWriter,
        "Migrate System.Xml.XmlWriter to Utf8XmlWriter or Utf8XmlStreamWriter",
        "Consider migrating 'System.Xml.XmlWriter.Create' to 'Utf8XmlWriter' (IBufferWriter<byte>) or 'Utf8XmlStreamWriter'",
        DiagnosticCategories.Migration,
        DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.MigrateBclXmlWriter));

    private static readonly DiagnosticDescriptor s_migrateXmlSerializerAssemblyRule = new(
        DiagnosticIds.MigrateXmlSerializerAssembly,
        "Migrate XmlSerializerAssembly or sgen to CoreXml.SourceGeneration",
        "Consider migrating '[XmlSerializerAssembly]' / sgen build-time serialization to compile-time 'CoreXml.SourceGeneration' (XmlSerializerContext)",
        DiagnosticCategories.Migration,
        DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.MigrateXmlSerializerAssembly));

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
    [
        s_migrateXmlLinqRule,
        s_migrateBclXmlDocumentRule,
        s_migrateBclXmlReaderRule,
        s_migrateBclXmlWriterRule,
        s_migrateXmlSerializerAssemblyRule,
    ];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterCompilationStartAction(static startContext =>
        {
            var symbols = new WellKnownSymbols(startContext.Compilation);
            INamedTypeSymbol? xNamespaceType = startContext.Compilation.GetTypeByMetadataName("System.Xml.Linq.XNamespace");
            INamedTypeSymbol? xNameType = startContext.Compilation.GetTypeByMetadataName("System.Xml.Linq.XName");
            INamedTypeSymbol? xmlSerializerAssemblyAttr = startContext.Compilation.GetTypeByMetadataName("System.Xml.Serialization.XmlSerializerAssemblyAttribute");
            INamedTypeSymbol? streamType = startContext.Compilation.GetTypeByMetadataName("System.IO.Stream");

            if (symbols.BclXElement is null
                && symbols.BclXDocument is null
                && xNamespaceType is null
                && xNameType is null
                && symbols.BclXmlDocument is null
                && symbols.BclXmlReader is null
                && symbols.BclXmlWriter is null
                && xmlSerializerAssemblyAttr is null)
            {
                return;
            }

            startContext.RegisterOperationAction(
                ctx => AnalyzeObjectCreation(ctx, symbols, streamType),
                OperationKind.ObjectCreation);

            startContext.RegisterOperationAction(
                ctx => AnalyzeInvocation(ctx, symbols, xNamespaceType, xNameType, streamType),
                OperationKind.Invocation);

            if (xmlSerializerAssemblyAttr is not null)
            {
                startContext.RegisterSymbolAction(
                    ctx => AnalyzeTypeForSgenAttribute(ctx, xmlSerializerAssemblyAttr),
                    SymbolKind.NamedType);
            }
        });
    }

    private static void AnalyzeObjectCreation(OperationAnalysisContext context, WellKnownSymbols symbols, INamedTypeSymbol? streamType)
    {
        var creation = (IObjectCreationOperation)context.Operation;
        if (symbols.BclXmlDocument is not null
            && SymbolEqualityComparer.Default.Equals(creation.Type, symbols.BclXmlDocument))
        {
            bool canAutoFix = symbols.HasCore
                && creation.Arguments.Length == 0
                && IsSafeXmlDocumentLoadLocal(creation, streamType);
            ImmutableDictionary<string, string?> props = canAutoFix
                ? ImmutableDictionary<string, string?>.Empty.Add(FixKindProperty, FixKindXmlDocumentLoad)
                : ImmutableDictionary<string, string?>.Empty;
            context.ReportDiagnostic(Diagnostic.Create(
                s_migrateBclXmlDocumentRule,
                creation.Syntax.GetLocation(),
                props));
        }
    }

    private static void AnalyzeInvocation(
        OperationAnalysisContext context,
        WellKnownSymbols symbols,
        INamedTypeSymbol? xNamespaceType,
        INamedTypeSymbol? xNameType,
        INamedTypeSymbol? streamType)
    {
        var invocation = (IInvocationOperation)context.Operation;
        IMethodSymbol method = invocation.TargetMethod;
        INamedTypeSymbol? containing = method.ContainingType;

        // CXML3010: XElement.Parse / XElement.Load(Stream) / XDocument.Parse / XDocument.Load(Stream) / XNamespace.Get / XName.Get
        if (symbols.BclXElement is not null
            && SymbolEqualityComparer.Default.Equals(containing, symbols.BclXElement)
            && string.Equals(method.Name, "Parse", StringComparison.Ordinal))
        {
            bool canAutoFix = symbols.HasCore
                && invocation.Arguments.Length == 1
                && IsConcreteNonNullStringArgument(invocation.Arguments[0])
                && IsSafeVarLocalForLinqReplacement(invocation, TargetXmlElementNodeParse);
            ImmutableDictionary<string, string?> props = canAutoFix
                ? ImmutableDictionary<string, string?>.Empty.Add(ReplacementTargetProperty, TargetXmlElementNodeParse)
                : ImmutableDictionary<string, string?>.Empty;
            context.ReportDiagnostic(Diagnostic.Create(
                s_migrateXmlLinqRule,
                invocation.Syntax.GetLocation(),
                props,
                "XElement.Parse",
                "XmlElementNode.Parse"));
            return;
        }

        if (symbols.BclXElement is not null
            && SymbolEqualityComparer.Default.Equals(containing, symbols.BclXElement)
            && string.Equals(method.Name, "Load", StringComparison.Ordinal))
        {
            bool canAutoFix = symbols.HasCore
                && IsSinglePositionalStreamArgument(invocation, streamType)
                && IsSafeVarLocalForLinqReplacement(invocation, TargetXmlElementNodeParse);
            ImmutableDictionary<string, string?> props = canAutoFix
                ? ImmutableDictionary<string, string?>.Empty.Add(ReplacementTargetProperty, TargetXmlElementNodeParse)
                : ImmutableDictionary<string, string?>.Empty;
            context.ReportDiagnostic(Diagnostic.Create(
                s_migrateXmlLinqRule,
                invocation.Syntax.GetLocation(),
                props,
                "XElement.Load",
                "XmlElementNode.Parse"));
            return;
        }

        if (symbols.BclXDocument is not null
            && SymbolEqualityComparer.Default.Equals(containing, symbols.BclXDocument)
            && string.Equals(method.Name, "Parse", StringComparison.Ordinal))
        {
            bool canAutoFix = symbols.HasCore
                && invocation.Arguments.Length == 1
                && IsConcreteNonNullStringArgument(invocation.Arguments[0])
                && IsSafeVarLocalForLinqReplacement(invocation, TargetXmlDocumentNodeParse);
            ImmutableDictionary<string, string?> props = canAutoFix
                ? ImmutableDictionary<string, string?>.Empty.Add(ReplacementTargetProperty, TargetXmlDocumentNodeParse)
                : ImmutableDictionary<string, string?>.Empty;
            context.ReportDiagnostic(Diagnostic.Create(
                s_migrateXmlLinqRule,
                invocation.Syntax.GetLocation(),
                props,
                "XDocument.Parse",
                "XmlDocumentNode.Parse"));
            return;
        }

        if (symbols.BclXDocument is not null
            && SymbolEqualityComparer.Default.Equals(containing, symbols.BclXDocument)
            && string.Equals(method.Name, "Load", StringComparison.Ordinal))
        {
            bool canAutoFix = symbols.HasCore
                && IsSinglePositionalStreamArgument(invocation, streamType)
                && IsSafeVarLocalForLinqReplacement(invocation, TargetXmlDocumentNodeParse);
            ImmutableDictionary<string, string?> props = canAutoFix
                ? ImmutableDictionary<string, string?>.Empty.Add(ReplacementTargetProperty, TargetXmlDocumentNodeParse)
                : ImmutableDictionary<string, string?>.Empty;
            context.ReportDiagnostic(Diagnostic.Create(
                s_migrateXmlLinqRule,
                invocation.Syntax.GetLocation(),
                props,
                "XDocument.Load",
                "XmlDocumentNode.Parse"));
            return;
        }

        if (xNamespaceType is not null
            && SymbolEqualityComparer.Default.Equals(containing, xNamespaceType)
            && string.Equals(method.Name, "Get", StringComparison.Ordinal))
        {
            bool canAutoFix = symbols.HasCore
                && invocation.Arguments.Length == 1
                && invocation.Arguments[0].Parameter?.Type.SpecialType == SpecialType.System_String
                && IsSafeVarLocalForLinqReplacement(invocation, TargetXmlNamespaceGet);
            ImmutableDictionary<string, string?> props = canAutoFix
                ? ImmutableDictionary<string, string?>.Empty.Add(ReplacementTargetProperty, TargetXmlNamespaceGet)
                : ImmutableDictionary<string, string?>.Empty;
            context.ReportDiagnostic(Diagnostic.Create(
                s_migrateXmlLinqRule,
                invocation.Syntax.GetLocation(),
                props,
                "XNamespace.Get",
                "XmlNamespace.Get"));
            return;
        }

        if (xNameType is not null
            && SymbolEqualityComparer.Default.Equals(containing, xNameType)
            && string.Equals(method.Name, "Get", StringComparison.Ordinal))
        {
            bool canAutoFix = symbols.HasCore
                && invocation.Arguments.Length is 1 or 2
                && AllPositionalNonNullStringArguments(invocation.Arguments)
                && IsSafeVarLocalForLinqReplacement(invocation, TargetXmlExpandedNameGet);
            ImmutableDictionary<string, string?> props = canAutoFix
                ? ImmutableDictionary<string, string?>.Empty.Add(ReplacementTargetProperty, TargetXmlExpandedNameGet)
                : ImmutableDictionary<string, string?>.Empty;
            context.ReportDiagnostic(Diagnostic.Create(
                s_migrateXmlLinqRule,
                invocation.Syntax.GetLocation(),
                props,
                "XName.Get",
                "XmlExpandedName"));
            return;
        }

        // CXML3012: System.Xml.XmlReader.Create(...)
        if (symbols.BclXmlReader is not null
            && SymbolEqualityComparer.Default.Equals(containing, symbols.BclXmlReader)
            && string.Equals(method.Name, "Create", StringComparison.Ordinal))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_migrateBclXmlReaderRule,
                invocation.Syntax.GetLocation()));
            return;
        }

        // CXML3013: System.Xml.XmlWriter.Create(...)
        if (symbols.BclXmlWriter is not null
            && SymbolEqualityComparer.Default.Equals(containing, symbols.BclXmlWriter)
            && string.Equals(method.Name, "Create", StringComparison.Ordinal))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_migrateBclXmlWriterRule,
                invocation.Syntax.GetLocation()));
        }
    }

    private static void AnalyzeTypeForSgenAttribute(SymbolAnalysisContext context, INamedTypeSymbol xmlSerializerAssemblyAttr)
    {
        var typeSymbol = (INamedTypeSymbol)context.Symbol;
        foreach (AttributeData attr in typeSymbol.GetAttributes())
        {
            if (SymbolEqualityComparer.Default.Equals(attr.AttributeClass, xmlSerializerAssemblyAttr))
            {
                Location loc = attr.ApplicationSyntaxReference?.GetSyntax(context.CancellationToken).GetLocation()
                    ?? typeSymbol.Locations.FirstOrDefault()
                    ?? Location.None;
                context.ReportDiagnostic(Diagnostic.Create(s_migrateXmlSerializerAssemblyRule, loc));
            }
        }
    }

    private static bool IsSinglePositionalStreamArgument(IInvocationOperation invocation, INamedTypeSymbol? streamType)
    {
        if (streamType is null
            || invocation.Arguments.Length != 1
            || invocation.Arguments[0].Syntax is not ArgumentSyntax { NameColon: null })
        {
            return false;
        }

        IOperation value = invocation.Arguments[0].Value;
        while (value is IConversionOperation conv)
        {
            value = conv.Operand;
        }

        if (value.ConstantValue is { HasValue: true, Value: null } || value is IDefaultValueOperation)
        {
            return false;
        }

        for (INamedTypeSymbol? cur = invocation.Arguments[0].Parameter?.Type as INamedTypeSymbol; cur is not null; cur = cur.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(cur, streamType))
            {
                return true;
            }
        }

        return false;
    }

    private static bool AllPositionalNonNullStringArguments(ImmutableArray<IArgumentOperation> arguments)
    {
        foreach (IArgumentOperation arg in arguments)
        {
            if (arg.Syntax is not ArgumentSyntax { NameColon: null } || !IsConcreteNonNullStringArgument(arg))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsSafeXmlDocumentLoadLocal(IObjectCreationOperation creation, INamedTypeSymbol? streamType)
    {
        if (creation.Syntax.Parent is not EqualsValueClauseSyntax
            {
                Parent: VariableDeclaratorSyntax
                {
                    Parent: VariableDeclarationSyntax
                    {
                        Type.IsVar: true,
                        Variables.Count: 1,
                        Parent: LocalDeclarationStatementSyntax { Parent: BlockSyntax block } localDecl
                    }
                }
            }
            || !localDecl.UsingKeyword.IsKind(Microsoft.CodeAnalysis.CSharp.SyntaxKind.None))
        {
            return false;
        }

        if (creation.Parent is not IVariableInitializerOperation { Parent: IVariableDeclaratorOperation declarator })
        {
            return false;
        }

        int idx = block.Statements.IndexOf(localDecl);
        if (idx < 0 || idx + 1 >= block.Statements.Count)
        {
            return false;
        }

        if (block.Statements[idx + 1] is not ExpressionStatementSyntax { Expression: InvocationExpressionSyntax loadSyntax })
        {
            return false;
        }

        ILocalSymbol local = declarator.Symbol;
        IOperation root = creation;
        while (root.Parent is not null)
        {
            root = root.Parent;
        }

        IInvocationOperation? loadCall = null;
        foreach (IOperation op in root.Descendants())
        {
            if (op is IInvocationOperation inv && inv.Syntax == loadSyntax)
            {
                loadCall = inv;
                break;
            }
        }

        if (loadCall is null
            || loadCall.Instance is not ILocalReferenceOperation loadReceiver
            || !SymbolEqualityComparer.Default.Equals(loadReceiver.Local, local)
            || loadCall.Arguments.Length != 1
            || loadCall.Arguments[0].Syntax is not ArgumentSyntax { NameColon: null })
        {
            return false;
        }

        bool validLoad = (string.Equals(loadCall.TargetMethod.Name, "LoadXml", StringComparison.Ordinal)
                && IsConcreteNonNullStringArgument(loadCall.Arguments[0]))
            || (string.Equals(loadCall.TargetMethod.Name, "Load", StringComparison.Ordinal)
                && IsSinglePositionalStreamArgument(loadCall, streamType));
        if (!validLoad)
        {
            return false;
        }

        foreach (IOperation op in root.Descendants())
        {
            if (op is not ILocalReferenceOperation localRef
                || !SymbolEqualityComparer.Default.Equals(localRef.Local, local)
                || ReferenceEquals(localRef, loadReceiver))
            {
                continue;
            }

            if (IsInsideNestedFunction(localRef.Syntax, block))
            {
                return false;
            }

            if (localRef.Parent is ISimpleAssignmentOperation { Target: IDiscardOperation } discardAssign
                && ReferenceEquals(discardAssign.Value, localRef))
            {
                continue;
            }

            if (localRef.Parent is IPropertyReferenceOperation docElemProp
                && ReferenceEquals(docElemProp.Instance, localRef)
                && string.Equals(docElemProp.Property.Name, "DocumentElement", StringComparison.Ordinal))
            {
                IOperation? memberOp = docElemProp.Parent switch
                {
                    IConditionalAccessOperation cond when ReferenceEquals(cond.Operation, docElemProp) => cond.WhenNotNull,
                    IPropertyReferenceOperation p when ReferenceEquals(p.Instance, docElemProp) => p,
                    IInvocationOperation inv when ReferenceEquals(inv.Instance, docElemProp) => inv,
                    _ => null,
                };

                if (memberOp is IInvocationOperation getAttrCall
                    && string.Equals(getAttrCall.TargetMethod.Name, "GetAttribute", StringComparison.Ordinal)
                    && getAttrCall.Arguments.Length == 1
                    && getAttrCall.Arguments[0].Syntax is ArgumentSyntax { NameColon: null }
                    && IsConcreteNonNullStringArgument(getAttrCall.Arguments[0])
                    && !OperationReferencesLocal(getAttrCall.Arguments[0].Value, local))
                {
                    continue;
                }

                if (memberOp is IPropertyReferenceOperation leafProp
                    && leafProp.Property.Name is "LocalName" or "NamespaceURI" or "InnerText")
                {
                    continue;
                }
            }

            return false;
        }

        return true;
    }

    private static bool OperationReferencesLocal(IOperation operation, ILocalSymbol local)
    {
        foreach (IOperation descendant in operation.DescendantsAndSelf())
        {
            if (descendant is ILocalReferenceOperation r && SymbolEqualityComparer.Default.Equals(r.Local, local))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsInsideNestedFunction(SyntaxNode node, BlockSyntax declaringBlock)
    {
        for (SyntaxNode? cur = node.Parent; cur is not null && cur != declaringBlock; cur = cur.Parent)
        {
            if (cur is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax)
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsConcreteNonNullStringArgument(IArgumentOperation arg)
    {
        if (arg.Parameter?.Type.SpecialType != SpecialType.System_String)
        {
            return false;
        }

        IOperation value = arg.Value;
        while (value is IConversionOperation conv)
        {
            value = conv.Operand;
        }

        if (value.Type?.SpecialType != SpecialType.System_String)
        {
            return false;
        }

        if (value.ConstantValue is { HasValue: true, Value: null })
        {
            return false;
        }

        if (value is IDefaultValueOperation)
        {
            return false;
        }

        return true;
    }

    private static bool IsSafeVarLocalForLinqReplacement(IInvocationOperation invocation, string targetKind)
    {
        if (invocation.Syntax.Parent is not EqualsValueClauseSyntax
            {
                Parent: VariableDeclaratorSyntax
                {
                    Parent: VariableDeclarationSyntax { Type.IsVar: true }
                }
            })
        {
            return false;
        }

        if (invocation.Parent is not IVariableInitializerOperation { Parent: IVariableDeclaratorOperation declarator })
        {
            return false;
        }

        ILocalSymbol local = declarator.Symbol;
        IOperation root = invocation;
        while (root.Parent is not null)
        {
            root = root.Parent;
        }

        // Strict per-target allowlist: reject all other reference sites (operators, casts, conditional access, arguments, returns, etc.)
        foreach (IOperation op in root.Descendants())
        {
            if (op is not ILocalReferenceOperation localRef
                || !SymbolEqualityComparer.Default.Equals(localRef.Local, local))
            {
                continue;
            }

            // Allow discard assignment: _ = local;
            if (localRef.Parent is ISimpleAssignmentOperation { Target: IDiscardOperation } discardAssign
                && ReferenceEquals(discardAssign.Value, localRef))
            {
                continue;
            }

            if (localRef.Parent is IInvocationOperation call
                && ReferenceEquals(call.Instance, localRef)
                && call.Arguments.Length == 0)
            {
                if (string.Equals(call.TargetMethod.Name, "GetHashCode", StringComparison.Ordinal))
                {
                    continue;
                }

                // Only XNamespace.ToString() and XName.ToString() (0 args) are behaviorally equivalent
                if (string.Equals(targetKind, TargetXmlNamespaceGet, StringComparison.Ordinal)
                    || string.Equals(targetKind, TargetXmlExpandedNameGet, StringComparison.Ordinal))
                {
                    if (string.Equals(call.TargetMethod.Name, "ToString", StringComparison.Ordinal))
                    {
                        continue;
                    }
                }

                return false;
            }

            if (localRef.Parent is IPropertyReferenceOperation prop
                && ReferenceEquals(prop.Instance, localRef))
            {
                if (string.Equals(targetKind, TargetXmlElementNodeParse, StringComparison.Ordinal)
                    && string.Equals(prop.Property.Name, "Value", StringComparison.Ordinal))
                {
                    continue;
                }

                if (string.Equals(targetKind, TargetXmlNamespaceGet, StringComparison.Ordinal)
                    && string.Equals(prop.Property.Name, "NamespaceName", StringComparison.Ordinal))
                {
                    continue;
                }

                return false;
            }

            return false;
        }

        return true;
    }
}
