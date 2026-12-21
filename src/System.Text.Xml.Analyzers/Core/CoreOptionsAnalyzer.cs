using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace System.Text.Xml.Analyzers.Core;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class CoreOptionsAnalyzer : DiagnosticAnalyzer
{
    public const string ConflictKindProperty = "ConflictKind";
    public const string ConflictIgnoreNullValues = "IgnoreNullValues";
    public const string ConflictIgnoreReferenceCycles = "IgnoreReferenceCycles";
    public const string ConflictXml11FourthEdition = "Xml11FourthEdition";

    private static readonly DiagnosticDescriptor s_invalidOptionsRule = new(
        DiagnosticIds.InvalidXmlOptions,
        "Invalid or mutually exclusive XML options configuration",
        "{0}",
        DiagnosticCategories.Usage,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.InvalidXmlOptions));

    private static readonly DiagnosticDescriptor s_mutatingFrozenOptionsRule = new(
        DiagnosticIds.MutatingFrozenOptions,
        "Do not mutate frozen or in-use XmlSerializerOptions",
        "Mutating '{0}' throws InvalidOperationException once frozen; clone with 'new XmlSerializerOptions(existing)' instead",
        DiagnosticCategories.Usage,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.MutatingFrozenOptions));

    private static readonly DiagnosticDescriptor s_incompatibleAsyncDeserializeRule = new(
        DiagnosticIds.IncompatibleAsyncDeserializeOptions,
        "Incompatible XmlSerializerOptions passed to async deserialization",
        "'{0}' does not support options with {1}; async deserialization throws NotSupportedException at runtime",
        DiagnosticCategories.Usage,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.IncompatibleAsyncDeserializeOptions));

    private static readonly DiagnosticDescriptor s_unsafeDtdOrExternalResourceRule = new(
        DiagnosticIds.UnsafeDtdOrExternalResourceOptIn,
        "Review DTD or external resource processing opt-in",
        "{0}",
        DiagnosticCategories.Security,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.UnsafeDtdOrExternalResourceOptIn));

    private static readonly DiagnosticDescriptor s_nonAotSerializableFactoryRule = new(
        DiagnosticIds.NonAotXmlSerializableConverterFactory,
        "Use XmlSerializableConverterFactory.CreateAotSafe in AOT or trimmed projects",
        "Use 'XmlSerializableConverterFactory.CreateAotSafe()' instead of 'new XmlSerializableConverterFactory()' in AOT or trimmed projects",
        DiagnosticCategories.Aot,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.NonAotXmlSerializableConverterFactory));

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
    [
        s_invalidOptionsRule,
        s_mutatingFrozenOptionsRule,
        s_incompatibleAsyncDeserializeRule,
        s_unsafeDtdOrExternalResourceRule,
        s_nonAotSerializableFactoryRule,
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

            INamedTypeSymbol? readerOptionsType = startContext.Compilation.GetTypeByMetadataName("System.Text.Xml.Utf8XmlReaderOptions");
            INamedTypeSymbol? writerOptionsType = startContext.Compilation.GetTypeByMetadataName("System.Text.Xml.XmlWriterOptions");
            INamedTypeSymbol? documentOptionsType = startContext.Compilation.GetTypeByMetadataName("System.Text.Xml.Dom.XmlDocumentOptions");
            INamedTypeSymbol? includeOptionsType = startContext.Compilation.GetTypeByMetadataName("System.Text.Xml.XInclude.XmlIncludeOptions");
            INamedTypeSymbol? serializableFactoryType = startContext.Compilation.GetTypeByMetadataName("System.Text.Xml.Serialization.XmlSerializableConverterFactory");
            bool isAotOrTrimmed = WellKnownSymbols.IsAotOrTrimmed(startContext.Options.AnalyzerConfigOptionsProvider);

            startContext.RegisterOperationAction(
                ctx => AnalyzeObjectCreation(
                    ctx,
                    symbols,
                    readerOptionsType,
                    writerOptionsType,
                    documentOptionsType,
                    includeOptionsType,
                    serializableFactoryType,
                    isAotOrTrimmed),
                OperationKind.ObjectCreation);

            startContext.RegisterOperationAction(
                ctx => AnalyzePropertyAssignment(ctx, symbols, readerOptionsType, documentOptionsType),
                OperationKind.SimpleAssignment);

            startContext.RegisterOperationAction(
                ctx => AnalyzeAsyncDeserializeInvocation(ctx, symbols),
                OperationKind.Invocation);

            startContext.RegisterOperationBlockAction(
                ctx => AnalyzeLocalOptionsMutations(ctx, symbols));

            if (symbols.StxXmlSerializerContext is not null && symbols.StxXmlSourceGenerationOptionsAttribute is not null)
            {
                startContext.RegisterSymbolAction(
                    ctx => AnalyzeContextAllowDtd(ctx, symbols),
                    SymbolKind.NamedType);
            }
        });
    }

    private static void AnalyzeContextAllowDtd(SymbolAnalysisContext context, WellKnownSymbols symbols)
    {
        var typeSymbol = (INamedTypeSymbol)context.Symbol;
        if (typeSymbol.IsAbstract || !DerivesFrom(typeSymbol, symbols.StxXmlSerializerContext!))
        {
            return;
        }

        foreach (AttributeData attr in typeSymbol.GetAttributes())
        {
            if (!SymbolEqualityComparer.Default.Equals(attr.AttributeClass, symbols.StxXmlSourceGenerationOptionsAttribute))
            {
                continue;
            }

            foreach (KeyValuePair<string, TypedConstant> named in attr.NamedArguments)
            {
                if (string.Equals(named.Key, "AllowDtd", StringComparison.Ordinal) && named.Value.Value is true)
                {
                    Location loc = attr.ApplicationSyntaxReference?.GetSyntax(context.CancellationToken).GetLocation()
                        ?? typeSymbol.Locations.FirstOrDefault()
                        ?? Location.None;
                    context.ReportDiagnostic(Diagnostic.Create(
                        s_unsafeDtdOrExternalResourceRule,
                        loc,
                        "Enabling AllowDtd expands the XML entity/DTD attack surface; verify MaxCharactersFromEntities and trust boundaries"));
                }
            }
        }
    }

    private static void AnalyzeObjectCreation(
        OperationAnalysisContext context,
        WellKnownSymbols symbols,
        INamedTypeSymbol? readerOptionsType,
        INamedTypeSymbol? writerOptionsType,
        INamedTypeSymbol? documentOptionsType,
        INamedTypeSymbol? includeOptionsType,
        INamedTypeSymbol? serializableFactoryType,
        bool isAotOrTrimmed)
    {
        var creation = (IObjectCreationOperation)context.Operation;
        INamedTypeSymbol? createdType = creation.Type as INamedTypeSymbol;
        if (createdType is null)
        {
            return;
        }

        // STX1012: new XmlSerializableConverterFactory() in AOT/trimmed projects
        if (isAotOrTrimmed
            && serializableFactoryType is not null
            && SymbolEqualityComparer.Default.Equals(createdType, serializableFactoryType))
        {
            context.ReportDiagnostic(Diagnostic.Create(s_nonAotSerializableFactoryRule, creation.Syntax.GetLocation()));
            return;
        }

        if (creation.Initializer is null)
        {
            return;
        }

        bool isSerializerOptions = SymbolEqualityComparer.Default.Equals(createdType, symbols.StxXmlSerializerOptions);
        bool isReaderOptions = readerOptionsType is not null && SymbolEqualityComparer.Default.Equals(createdType, readerOptionsType);
        bool isWriterOptions = writerOptionsType is not null && SymbolEqualityComparer.Default.Equals(createdType, writerOptionsType);
        bool isDocumentOptions = documentOptionsType is not null && SymbolEqualityComparer.Default.Equals(createdType, documentOptionsType);
        bool isIncludeOptions = includeOptionsType is not null && SymbolEqualityComparer.Default.Equals(createdType, includeOptionsType);

        if (!isSerializerOptions && !isReaderOptions && !isWriterOptions && !isDocumentOptions && !isIncludeOptions)
        {
            return;
        }

        var assignments = new Dictionary<string, ISimpleAssignmentOperation>(StringComparer.Ordinal);
        foreach (IOperation init in creation.Initializer.Initializers)
        {
            if (init is ISimpleAssignmentOperation assign && assign.Target is IPropertyReferenceOperation propRef)
            {
                assignments[propRef.Property.Name] = assign;
            }
        }

        // XmlVersion.Xml11 + Xml10Edition.Fourth conflict:
        // Utf8XmlReaderOptions uses Version/Edition; XmlSerializerOptions, XmlWriterOptions, XmlIncludeOptions use XmlVersion/XmlEdition.
        string versionProp = isReaderOptions ? "Version" : "XmlVersion";
        string editionProp = isReaderOptions ? "Edition" : "XmlEdition";
        if (assignments.TryGetValue(versionProp, out ISimpleAssignmentOperation? xmlVerAssign)
            && assignments.TryGetValue(editionProp, out ISimpleAssignmentOperation? xmlEdAssign)
            && IsEnumNamed(xmlVerAssign.Value, "Xml11")
            && IsEnumNamed(xmlEdAssign.Value, "Fourth"))
        {
            ImmutableDictionary<string, string?> props = ImmutableDictionary<string, string?>.Empty
                .Add(ConflictKindProperty, ConflictXml11FourthEdition);
            context.ReportDiagnostic(Diagnostic.Create(
                s_invalidOptionsRule,
                xmlEdAssign.Syntax.GetLocation(),
                props,
                "XmlVersion.Xml11 cannot be combined with Xml10Edition.Fourth"));
        }

        // STX1004: AllowDtd = true across options types
        if (assignments.TryGetValue("AllowDtd", out ISimpleAssignmentOperation? allowDtdAssign)
            && IsConstantBool(allowDtdAssign.Value, true))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_unsafeDtdOrExternalResourceRule,
                allowDtdAssign.Syntax.GetLocation(),
                "Enabling AllowDtd expands the XML entity/DTD attack surface; verify MaxCharactersFromEntities and trust boundaries"));
        }

        if (isSerializerOptions)
        {
            ValidateSerializerOptionsInitializer(context, assignments);
        }
        else if (isIncludeOptions)
        {
            ValidateIncludeOptionsInitializer(context, assignments);
        }
    }

    private static void ValidateSerializerOptionsInitializer(
        OperationAnalysisContext context,
        Dictionary<string, ISimpleAssignmentOperation> assignments)
    {
        // IgnoreNullValues = true + DefaultIgnoreCondition != Never (only when constant non-zero)
        if (assignments.TryGetValue("IgnoreNullValues", out ISimpleAssignmentOperation? ignoreNullAssign)
            && IsConstantBool(ignoreNullAssign.Value, true)
            && assignments.TryGetValue("DefaultIgnoreCondition", out ISimpleAssignmentOperation? ignoreCondAssign)
            && TryGetConstantInt(ignoreCondAssign.Value, out int ignoreCondVal)
            && ignoreCondVal != 0)
        {
            ImmutableDictionary<string, string?> props = ImmutableDictionary<string, string?>.Empty
                .Add(ConflictKindProperty, ConflictIgnoreNullValues);
            context.ReportDiagnostic(Diagnostic.Create(
                s_invalidOptionsRule,
                ignoreNullAssign.Syntax.GetLocation(),
                props,
                "IgnoreNullValues = true cannot be combined with DefaultIgnoreCondition; use DefaultIgnoreCondition alone"));
        }

        // IgnoreReferenceCycles = true + ReferenceHandler != null
        if (assignments.TryGetValue("IgnoreReferenceCycles", out ISimpleAssignmentOperation? ignoreCyclesAssign)
            && IsConstantBool(ignoreCyclesAssign.Value, true)
            && assignments.TryGetValue("ReferenceHandler", out ISimpleAssignmentOperation? refHandlerAssign)
            && !IsConstantNull(refHandlerAssign.Value))
        {
            ImmutableDictionary<string, string?> props = ImmutableDictionary<string, string?>.Empty
                .Add(ConflictKindProperty, ConflictIgnoreReferenceCycles);
            context.ReportDiagnostic(Diagnostic.Create(
                s_invalidOptionsRule,
                ignoreCyclesAssign.Syntax.GetLocation(),
                props,
                "IgnoreReferenceCycles = true cannot be combined with ReferenceHandler; configure ReferenceHandler alone"));
        }

        // UseXsiTypeDiscriminator = true + TypeDiscriminatorAttribute != null
        if (assignments.TryGetValue("UseXsiTypeDiscriminator", out ISimpleAssignmentOperation? xsiAssign)
            && IsConstantBool(xsiAssign.Value, true)
            && assignments.TryGetValue("TypeDiscriminatorAttribute", out ISimpleAssignmentOperation? discAssign)
            && !IsConstantNull(discAssign.Value))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_invalidOptionsRule,
                xsiAssign.Syntax.GetLocation(),
                "UseXsiTypeDiscriminator = true cannot be combined with TypeDiscriminatorAttribute"));
        }

        foreach (KeyValuePair<string, ISimpleAssignmentOperation> entry in assignments)
        {
            ValidateSingleSerializerOptionValue(context, entry.Key, entry.Value);
        }

        // STX1004: ExternalDtdResolver configured (dead config when AllowDtd is false; SSRF/DTD fetch surface when AllowDtd is true)
        if (assignments.TryGetValue("ExternalDtdResolver", out ISimpleAssignmentOperation? extResolverAssign)
            && !IsConstantNull(extResolverAssign.Value))
        {
            bool allowDtdTrue = assignments.TryGetValue("AllowDtd", out ISimpleAssignmentOperation? allowDtd)
                && IsConstantBool(allowDtd.Value, true);
            context.ReportDiagnostic(Diagnostic.Create(
                s_unsafeDtdOrExternalResourceRule,
                extResolverAssign.Syntax.GetLocation(),
                allowDtdTrue
                    ? "Configuring ExternalDtdResolver with AllowDtd = true enables external DTD fetching; restrict allowed URIs and configure ExternalDtdLimits"
                    : "ExternalDtdResolver is configured without AllowDtd = true and will not be invoked"));
        }
    }

    private static void ValidateSingleSerializerOptionValue(
        OperationAnalysisContext context,
        string propName,
        ISimpleAssignmentOperation assign)
    {
        switch (propName)
        {
            case "DefaultIgnoreCondition":
                if (TryGetConstantInt(assign.Value, out int condVal) && condVal is 1 or 4 or 5)
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        s_invalidOptionsRule,
                        assign.Syntax.GetLocation(),
                        "XmlSerializerOptions.DefaultIgnoreCondition only supports Never, WhenWritingDefault, or WhenWritingNull"));
                }
                break;

            case "MaxDepth":
                if (TryGetConstantInt(assign.Value, out int maxDepth) && (maxDepth < 1 || maxDepth > 1024))
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        s_invalidOptionsRule,
                        assign.Syntax.GetLocation(),
                        "XmlSerializerOptions.MaxDepth must be between 1 and 1024"));
                }
                break;

            case "IndentSize":
                if (TryGetConstantInt(assign.Value, out int indentSize) && (indentSize < 0 || indentSize > 127))
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        s_invalidOptionsRule,
                        assign.Syntax.GetLocation(),
                        "XmlSerializerOptions.IndentSize must be between 0 and 127"));
                }
                break;

            case "IndentCharacter":
                if (assign.Value.ConstantValue is { HasValue: true, Value: char indentChar }
                    && indentChar != ' ' && indentChar != '\t')
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        s_invalidOptionsRule,
                        assign.Syntax.GetLocation(),
                        "XmlSerializerOptions.IndentCharacter must be ' ' or '\\t'"));
                }
                break;

            case "NewLine":
                if (assign.Value.ConstantValue is { HasValue: true, Value: string newLine }
                    && !string.Equals(newLine, "\n", StringComparison.Ordinal)
                    && !string.Equals(newLine, "\r\n", StringComparison.Ordinal))
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        s_invalidOptionsRule,
                        assign.Syntax.GetLocation(),
                        "XmlSerializerOptions.NewLine must be \"\\n\" or \"\\r\\n\""));
                }
                break;

            case "MaxCharactersInDocument":
                if (TryGetConstantLong(assign.Value, out long maxDoc) && maxDoc <= 0)
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        s_invalidOptionsRule,
                        assign.Syntax.GetLocation(),
                        "XmlSerializerOptions.MaxCharactersInDocument must be greater than 0"));
                }
                break;

            case "MaxCharactersFromEntities":
                if (TryGetConstantLong(assign.Value, out long maxEnt) && maxEnt <= 0)
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        s_invalidOptionsRule,
                        assign.Syntax.GetLocation(),
                        "XmlSerializerOptions.MaxCharactersFromEntities must be greater than 0"));
                }
                break;
        }
    }

    private static void ValidateIncludeOptionsInitializer(
        OperationAnalysisContext context,
        Dictionary<string, ISimpleAssignmentOperation> assignments)
    {
        if (assignments.TryGetValue("Resolver", out ISimpleAssignmentOperation? resolverAssign)
            && !IsConstantNull(resolverAssign.Value)
            && !assignments.ContainsKey("BaseUri"))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_unsafeDtdOrExternalResourceRule,
                resolverAssign.Syntax.GetLocation(),
                "XmlIncludeOptions.Resolver is configured without setting BaseUri to constrain relative XInclude resolution"));
        }

        if (assignments.TryGetValue("MaxIncludeDepth", out ISimpleAssignmentOperation? maxIncDepth)
            && TryGetConstantInt(maxIncDepth.Value, out int depth)
            && (depth <= 0 || depth > 256))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_invalidOptionsRule,
                maxIncDepth.Syntax.GetLocation(),
                "XmlIncludeOptions.MaxIncludeDepth must be between 1 and 256"));
        }

        if (assignments.TryGetValue("MaxOutputBytes", out ISimpleAssignmentOperation? maxOutBytes)
            && TryGetConstantLong(maxOutBytes.Value, out long bytes)
            && bytes <= 0)
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_invalidOptionsRule,
                maxOutBytes.Syntax.GetLocation(),
                "XmlIncludeOptions.MaxOutputBytes must be greater than 0"));
        }
    }

    private static void AnalyzePropertyAssignment(
        OperationAnalysisContext context,
        WellKnownSymbols symbols,
        INamedTypeSymbol? readerOptionsType,
        INamedTypeSymbol? documentOptionsType)
    {
        var assignment = (ISimpleAssignmentOperation)context.Operation;
        // Skip object initializer assignments (already analyzed in AnalyzeObjectCreation)
        if (assignment.Parent is IObjectOrCollectionInitializerOperation)
        {
            return;
        }

        if (assignment.Target is not IPropertyReferenceOperation propRef)
        {
            return;
        }

        INamedTypeSymbol? containingType = propRef.Property.ContainingType;

        // Standalone AllowDtd = true assignment (STX1004)
        if (string.Equals(propRef.Property.Name, "AllowDtd", StringComparison.Ordinal)
            && IsConstantBool(assignment.Value, true)
            && (SymbolEqualityComparer.Default.Equals(containingType, symbols.StxXmlSerializerOptions)
                || (readerOptionsType is not null && SymbolEqualityComparer.Default.Equals(containingType, readerOptionsType))
                || (documentOptionsType is not null && SymbolEqualityComparer.Default.Equals(containingType, documentOptionsType))))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_unsafeDtdOrExternalResourceRule,
                assignment.Syntax.GetLocation(),
                "Enabling AllowDtd expands the XML entity/DTD attack surface; verify MaxCharactersFromEntities and trust boundaries"));
        }

        if (!SymbolEqualityComparer.Default.Equals(containingType, symbols.StxXmlSerializerOptions))
        {
            return;
        }

        // Standalone XmlSerializerOptions.ExternalDtdResolver = nonNull assignment (STX1004)
        if (string.Equals(propRef.Property.Name, "ExternalDtdResolver", StringComparison.Ordinal)
            && !IsConstantNull(assignment.Value))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_unsafeDtdOrExternalResourceRule,
                assignment.Syntax.GetLocation(),
                "Configuring ExternalDtdResolver enables external DTD fetching when AllowDtd is enabled; restrict allowed URIs and configure ExternalDtdLimits"));
        }

        // Standalone invalid XmlSerializerOptions property value (STX1001)
        ValidateSingleSerializerOptionValue(context, propRef.Property.Name, assignment);

        // STX1002: Direct mutation of XmlSerializerOptions.Default or context.Options
        if (propRef.Instance is IPropertyReferenceOperation ownerProp)
        {
            bool isDefault = SymbolEqualityComparer.Default.Equals(ownerProp.Property.ContainingType, symbols.StxXmlSerializerOptions)
                && string.Equals(ownerProp.Property.Name, "Default", StringComparison.Ordinal);

            bool isContextOptions = symbols.StxXmlSerializerContext is not null
                && string.Equals(ownerProp.Property.Name, "Options", StringComparison.Ordinal)
                && DerivesFrom(ownerProp.Property.ContainingType, symbols.StxXmlSerializerContext);

            if (isDefault || isContextOptions)
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_mutatingFrozenOptionsRule,
                    assignment.Syntax.GetLocation(),
                    ownerProp.Syntax.ToString()));
            }
        }
    }

    private static void AnalyzeLocalOptionsMutations(OperationBlockAnalysisContext context, WellKnownSymbols symbols)
    {
        if (symbols.StxXmlSerializerOptions is null)
        {
            return;
        }

        foreach (IOperation block in context.OperationBlocks)
        {
            // Collect freeze points: (FreezeSpanEnd, EnclosingBlock, EnclosingCallable) lazily
            Dictionary<ILocalSymbol, List<(int End, BlockSyntax? Block, SyntaxNode? Callable)>>? freezes = null;
            Dictionary<ILocalSymbol, List<int>>? reassignments = null;

            foreach (IOperation op in block.Descendants())
            {
                if (op is IInvocationOperation invocation)
                {
                    if (SymbolEqualityComparer.Default.Equals(invocation.TargetMethod.ContainingType, symbols.StxXmlSerializerOptions)
                        && string.Equals(invocation.TargetMethod.Name, "MakeReadOnly", StringComparison.Ordinal)
                        && invocation.Instance is ILocalReferenceOperation frozenLocal)
                    {
                        freezes ??= new Dictionary<ILocalSymbol, List<(int End, BlockSyntax? Block, SyntaxNode? Callable)>>(SymbolEqualityComparer.Default);
                        AddFreeze(freezes, frozenLocal.Local, invocation.Syntax);
                    }

                    if (SymbolEqualityComparer.Default.Equals(invocation.TargetMethod.ContainingType, symbols.StxXmlSerializer))
                    {
                        foreach (IArgumentOperation arg in invocation.Arguments)
                        {
                            if (UnwrapConversion(arg.Value) is ILocalReferenceOperation optLocal
                                && SymbolEqualityComparer.Default.Equals(optLocal.Type, symbols.StxXmlSerializerOptions))
                            {
                                freezes ??= new Dictionary<ILocalSymbol, List<(int End, BlockSyntax? Block, SyntaxNode? Callable)>>(SymbolEqualityComparer.Default);
                                AddFreeze(freezes, optLocal.Local, invocation.Syntax);
                            }
                        }
                    }
                }
                else if (op is ISimpleAssignmentOperation assign)
                {
                    if (freezes is not null
                        && assign.Target is ILocalReferenceOperation targetLocal
                        && SymbolEqualityComparer.Default.Equals(targetLocal.Type, symbols.StxXmlSerializerOptions)
                        && freezes.ContainsKey(targetLocal.Local))
                    {
                        reassignments ??= new Dictionary<ILocalSymbol, List<int>>(SymbolEqualityComparer.Default);
                        if (!reassignments.TryGetValue(targetLocal.Local, out List<int>? list))
                        {
                            list = [];
                            reassignments[targetLocal.Local] = list;
                        }

                        list.Add(assign.Syntax.SpanStart);
                    }
                    else if (freezes is not null
                        && assign.Parent is not IObjectOrCollectionInitializerOperation
                        && assign.Target is IPropertyReferenceOperation propRef
                        && SymbolEqualityComparer.Default.Equals(propRef.Property.ContainingType, symbols.StxXmlSerializerOptions)
                        && propRef.Instance is ILocalReferenceOperation localRef
                        && freezes.TryGetValue(localRef.Local, out List<(int End, BlockSyntax? Block, SyntaxNode? Callable)>? freezeList))
                    {
                        SyntaxNode? mutCallable = FindEnclosingCallable(assign.Syntax);
                        int mutPos = assign.Syntax.SpanStart;

                        foreach ((int freezeEnd, BlockSyntax? freezeBlock, SyntaxNode? freezeCallable) in freezeList)
                        {
                            if (mutPos <= freezeEnd
                                || !ReferenceEquals(mutCallable, freezeCallable)
                                || freezeBlock is null
                                || !freezeBlock.Span.Contains(assign.Syntax.Span))
                            {
                                continue;
                            }

                            // Skip if the local was reassigned between the freeze point and this mutation
                            if (reassignments is not null
                                && reassignments.TryGetValue(localRef.Local, out List<int>? reassignPositions)
                                && reassignPositions.Exists(p => p > freezeEnd && p < mutPos))
                            {
                                continue;
                            }

                            context.ReportDiagnostic(Diagnostic.Create(
                                s_mutatingFrozenOptionsRule,
                                assign.Syntax.GetLocation(),
                                localRef.Local.Name));
                            break;
                        }
                    }
                }
            }
        }
    }

    private static void AddFreeze(
        Dictionary<ILocalSymbol, List<(int End, BlockSyntax? Block, SyntaxNode? Callable)>> freezes,
        ILocalSymbol local,
        SyntaxNode freezeNode)
    {
        if (!freezes.TryGetValue(local, out List<(int End, BlockSyntax? Block, SyntaxNode? Callable)>? list))
        {
            list = [];
            freezes[local] = list;
        }

        // Only consider direct statement-level freezes (not inside conditional expressions)
        StatementSyntax? stmt = freezeNode.FirstAncestorOrSelf<StatementSyntax>();
        BlockSyntax? enclosingBlock = stmt?.Parent as BlockSyntax;
        SyntaxNode? callable = FindEnclosingCallable(freezeNode);
        list.Add((freezeNode.Span.End, enclosingBlock, callable));
    }

    private static SyntaxNode? FindEnclosingCallable(SyntaxNode node)
    {
        SyntaxNode? current = node.Parent;
        while (current is not null)
        {
            if (current is AnonymousFunctionExpressionSyntax
                or LocalFunctionStatementSyntax
                or BaseMethodDeclarationSyntax
                or AccessorDeclarationSyntax)
            {
                return current;
            }

            current = current.Parent;
        }

        return null;
    }

    private static void AnalyzeAsyncDeserializeInvocation(OperationAnalysisContext context, WellKnownSymbols symbols)
    {
        var invocation = (IInvocationOperation)context.Operation;
        if (!SymbolEqualityComparer.Default.Equals(invocation.TargetMethod.ContainingType, symbols.StxXmlSerializer))
        {
            return;
        }

        string methodName = invocation.TargetMethod.Name;
        if (!string.Equals(methodName, "DeserializeAsync", StringComparison.Ordinal)
            && !string.Equals(methodName, "DeserializeAsyncEnumerable", StringComparison.Ordinal))
        {
            return;
        }

        foreach (IArgumentOperation arg in invocation.Arguments)
        {
            IOperation value = UnwrapConversion(arg.Value);
            if (!SymbolEqualityComparer.Default.Equals(value.Type, symbols.StxXmlSerializerOptions))
            {
                continue;
            }

            if (value is IObjectCreationOperation creation)
            {
                CheckAsyncIncompatibleOptionsCreation(context, invocation, creation);
            }
            else if (value is ILocalReferenceOperation localRef)
            {
                CheckAsyncIncompatibleLocalOptions(context, invocation, localRef.Local, symbols);
            }
        }
    }

    private static bool CheckAsyncIncompatibleOptionsCreation(
        OperationAnalysisContext context,
        IInvocationOperation invocation,
        IObjectCreationOperation creation)
    {
        if (creation.Initializer is null)
        {
            return false;
        }

        foreach (IOperation init in creation.Initializer.Initializers)
        {
            if (init is ISimpleAssignmentOperation assign
                && assign.Target is IPropertyReferenceOperation propRef
                && string.Equals(propRef.Property.Name, "AllowDtd", StringComparison.Ordinal)
                && IsConstantBool(assign.Value, true))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_incompatibleAsyncDeserializeRule,
                    invocation.Syntax.GetLocation(),
                    invocation.TargetMethod.Name,
                    "AllowDtd = true"));
                return true;
            }

            // Handle Converters = { ... } nested collection initializer (Roslyn emits IMemberInitializerOperation for get-only collection properties)
            if (init is IMemberInitializerOperation memberInit
                && memberInit.InitializedMember is IPropertyReferenceOperation collProp
                && string.Equals(collProp.Property.Name, "Converters", StringComparison.Ordinal)
                && memberInit.Initializer.Initializers.Length > 0)
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_incompatibleAsyncDeserializeRule,
                    invocation.Syntax.GetLocation(),
                    invocation.TargetMethod.Name,
                    "custom Converters"));
                return true;
            }
        }

        return false;
    }

    private static void CheckAsyncIncompatibleLocalOptions(
        OperationAnalysisContext context,
        IInvocationOperation invocation,
        ILocalSymbol local,
        WellKnownSymbols symbols)
    {
        IOperation? root = invocation;
        while (root.Parent is not null)
        {
            root = root.Parent;
        }

        foreach (IOperation op in root.Descendants())
        {
            if (op.Syntax.SpanStart >= invocation.Syntax.SpanStart)
            {
                continue;
            }

            if (op is IVariableDeclaratorOperation decl
                && SymbolEqualityComparer.Default.Equals(decl.Symbol, local)
                && decl.Initializer?.Value is IObjectCreationOperation creation
                && CheckAsyncIncompatibleOptionsCreation(context, invocation, creation))
            {
                return;
            }

            if (op is ISimpleAssignmentOperation assign
                && assign.Target is IPropertyReferenceOperation propRef
                && propRef.Instance is ILocalReferenceOperation targetLocal
                && SymbolEqualityComparer.Default.Equals(targetLocal.Local, local)
                && string.Equals(propRef.Property.Name, "AllowDtd", StringComparison.Ordinal)
                && IsConstantBool(assign.Value, true))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_incompatibleAsyncDeserializeRule,
                    invocation.Syntax.GetLocation(),
                    invocation.TargetMethod.Name,
                    "AllowDtd = true"));
                return;
            }

            if (op is IInvocationOperation addCall
                && string.Equals(addCall.TargetMethod.Name, "Add", StringComparison.Ordinal)
                && addCall.Instance is IPropertyReferenceOperation convProp
                && string.Equals(convProp.Property.Name, "Converters", StringComparison.Ordinal)
                && SymbolEqualityComparer.Default.Equals(convProp.Property.ContainingType, symbols.StxXmlSerializerOptions)
                && convProp.Instance is ILocalReferenceOperation convLocal
                && SymbolEqualityComparer.Default.Equals(convLocal.Local, local))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_incompatibleAsyncDeserializeRule,
                    invocation.Syntax.GetLocation(),
                    invocation.TargetMethod.Name,
                    "custom Converters"));
                return;
            }
        }
    }

    private static IOperation UnwrapConversion(IOperation operation)
    {
        while (operation is IConversionOperation conv)
        {
            operation = conv.Operand;
        }

        return operation;
    }

    private static bool IsConstantBool(IOperation op, bool expected) =>
        op.ConstantValue is { HasValue: true, Value: bool b } && b == expected;

    private static bool IsConstantNull(IOperation op) =>
        op.ConstantValue is { HasValue: true, Value: null };

    private static bool TryGetConstantInt(IOperation op, out int value)
    {
        if (op.ConstantValue is { HasValue: true, Value: int i })
        {
            value = i;
            return true;
        }

        value = 0;
        return false;
    }

    private static bool TryGetConstantLong(IOperation op, out long value)
    {
        if (op.ConstantValue is { HasValue: true, Value: long l })
        {
            value = l;
            return true;
        }

        if (op.ConstantValue is { HasValue: true, Value: int i })
        {
            value = i;
            return true;
        }

        value = 0;
        return false;
    }

    private static bool IsEnumNamed(IOperation op, string memberName)
    {
        op = UnwrapConversion(op);
        return op is IFieldReferenceOperation fieldRef
            && fieldRef.Field.ContainingType.TypeKind == TypeKind.Enum
            && string.Equals(fieldRef.Field.Name, memberName, StringComparison.Ordinal);
    }

    private static bool DerivesFrom(INamedTypeSymbol? type, INamedTypeSymbol baseType)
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
