using System.Collections.Immutable;
using System.Text.Xml.Analyzers.Core;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace System.Text.Xml.Analyzers.Compression;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class XmlCompressionAnalyzer : DiagnosticAnalyzer
{
    public const string NeedsAwaitUsingProperty = "NeedsAwaitUsing";
    public const string WriterNameProperty = "WriterName";
    public const string IsAsyncCallProperty = "IsAsyncCall";
    public const string ContextTypeFullNameProperty = "ContextTypeFullName";
    public const string ContextTypeShortNameProperty = "ContextTypeShortName";

    private static readonly DiagnosticDescriptor s_unboundedDecompressionRule = new(
        DiagnosticIds.UnboundedZstdDecompression,
        "Specify a finite maxDecompressedBytes limit on ZstandardPipeReader",
        "ZstandardPipeReader defaults maxDecompressedBytes to long.MaxValue; specify a finite maxDecompressedBytes bound to guard against decompression bombs",
        DiagnosticCategories.Security,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.UnboundedZstdDecompression));

    private static readonly DiagnosticDescriptor s_undisposedZstdResourceRule = new(
        DiagnosticIds.UndisposedZstdResource,
        "Dispose ZstandardPipeReader, ZstandardPipeWriter, or ZstdXmlDirectory resource properly",
        "{0}",
        DiagnosticCategories.Usage,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.UndisposedZstdResource));

    private static readonly DiagnosticDescriptor s_missingZstdCompletionRule = new(
        DiagnosticIds.MissingZstdWriterCompletion,
        "Complete ZstandardPipeWriter before disposing after direct XmlSerializer.SerializeAsync",
        "Call '{0}' after writing directly to '{1}' with XmlSerializer so the Zstandard frame is flushed and closed",
        DiagnosticCategories.Usage,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.MissingZstdWriterCompletion));

    private static readonly DiagnosticDescriptor s_preferZstdContextRule = new(
        DiagnosticIds.PreferZstdSerializerContext,
        "Prefer XmlSerializerContext overload on ZstandardPipeWriter.SerializeAsync",
        "Use 'SerializeAsync<{0}>(..., {1}.Default)' instead of reflection-based options overload",
        DiagnosticCategories.Aot,
        DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.PreferZstdSerializerContext));

    private static readonly DiagnosticDescriptor s_ignoredTryWriteHttpRule = new(
        DiagnosticIds.IgnoredTryWriteHttpResult,
        "Check the boolean return value of ZstdXmlDirectoryStore.TryWriteHttpAsync",
        "Check the boolean return value of 'TryWriteHttpAsync' and return HTTP 406 Not Acceptable when false",
        DiagnosticCategories.Usage,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.IgnoredTryWriteHttpResult));

    private static readonly DiagnosticDescriptor s_invalidHttpDictNegotiationRule = new(
        DiagnosticIds.InvalidZstdHttpDictionaryNegotiation,
        "Review ZstdXmlDictionary HTTP negotiation and RFC 9842 authorization requirements",
        "{0}",
        DiagnosticCategories.Security,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.InvalidZstdHttpDictionaryNegotiation));

    private static readonly DiagnosticDescriptor s_builderOnRequestPathRule = new(
        DiagnosticIds.ZstdDirectoryBuilderOnRequestPath,
        "Build ZstdXmlDirectoryBuilder off the ASP.NET Core request path",
        "Construct 'ZstdXmlDirectoryBuilder' off the HTTP request path and publish the built store atomically via Interlocked.Exchange",
        DiagnosticCategories.Performance,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.ZstdDirectoryBuilderOnRequestPath));

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
    [
        s_unboundedDecompressionRule,
        s_undisposedZstdResourceRule,
        s_missingZstdCompletionRule,
        s_preferZstdContextRule,
        s_ignoredTryWriteHttpRule,
        s_invalidHttpDictNegotiationRule,
        s_builderOnRequestPathRule,
    ];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterCompilationStartAction(static startContext =>
        {
            var symbols = new WellKnownSymbols(startContext.Compilation);
            INamedTypeSymbol? zstdBuilderType = startContext.Compilation.GetTypeByMetadataName("System.Text.Xml.Compression.ZstdXmlDirectoryBuilder`1");
            INamedTypeSymbol? zstdDictType = startContext.Compilation.GetTypeByMetadataName("System.Text.Xml.Compression.ZstdXmlDictionary");
            INamedTypeSymbol? httpContextType = startContext.Compilation.GetTypeByMetadataName("Microsoft.AspNetCore.Http.HttpContext");

            if (symbols.StxZstandardPipeReader is null
                && symbols.StxZstandardPipeWriter is null
                && symbols.StxZstdXmlDirectoryStore is null
                && zstdBuilderType is null)
            {
                return;
            }

            XmlSerializerContextIndex contextIndex = XmlSerializerContextIndex.Build(startContext.Compilation, symbols);
            bool isAotOrTrimmed = WellKnownSymbols.IsAotOrTrimmed(startContext.Options.AnalyzerConfigOptionsProvider);

            startContext.RegisterOperationAction(
                ctx => AnalyzeObjectCreation(ctx, symbols, zstdBuilderType, httpContextType),
                OperationKind.ObjectCreation);

            startContext.RegisterOperationAction(
                ctx => AnalyzeInvocation(ctx, symbols, contextIndex, isAotOrTrimmed, zstdBuilderType, zstdDictType),
                OperationKind.Invocation);

            startContext.RegisterOperationBlockAction(
                ctx => AnalyzeBlockLifetimes(ctx, symbols, zstdBuilderType));
        });
    }

    private static void AnalyzeObjectCreation(
        OperationAnalysisContext context,
        WellKnownSymbols symbols,
        INamedTypeSymbol? zstdBuilderType,
        INamedTypeSymbol? httpContextType)
    {
        var creation = (IObjectCreationOperation)context.Operation;
        INamedTypeSymbol? createdType = creation.Type as INamedTypeSymbol;
        if (createdType is null)
        {
            return;
        }

        // STX4060: new ZstandardPipeReader(source) without finite maxDecompressedBytes
        if (symbols.StxZstandardPipeReader is not null
            && SymbolEqualityComparer.Default.Equals(createdType, symbols.StxZstandardPipeReader))
        {
            IArgumentOperation? maxBytesArg = null;
            foreach (IArgumentOperation arg in creation.Arguments)
            {
                if (string.Equals(arg.Parameter?.Name, "maxDecompressedBytes", StringComparison.Ordinal))
                {
                    maxBytesArg = arg;
                    break;
                }
            }

            bool isUnbounded = maxBytesArg is null
                || maxBytesArg.ArgumentKind == ArgumentKind.DefaultValue
                || (maxBytesArg.Value.ConstantValue is { HasValue: true, Value: long l } && (l == long.MaxValue || l <= 0));

            if (isUnbounded)
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_unboundedDecompressionRule,
                    creation.Syntax.GetLocation()));
            }

            return;
        }

        // STX4066: new ZstdXmlDirectoryBuilder<TKey>(...) inside an ASP.NET Core request handler
        if (zstdBuilderType is not null
            && SymbolEqualityComparer.Default.Equals(createdType.OriginalDefinition, zstdBuilderType)
            && IsInsideAspNetCoreRequestHandler(context, creation.Syntax, httpContextType))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_builderOnRequestPathRule,
                creation.Syntax.GetLocation()));
        }
    }

    private static void AnalyzeInvocation(
        OperationAnalysisContext context,
        WellKnownSymbols symbols,
        XmlSerializerContextIndex contextIndex,
        bool isAotOrTrimmed,
        INamedTypeSymbol? zstdBuilderType,
        INamedTypeSymbol? zstdDictType)
    {
        var invocation = (IInvocationOperation)context.Operation;
        IMethodSymbol method = invocation.TargetMethod;
        INamedTypeSymbol? containing = method.ContainingType;

        // STX4063: ZstandardPipeWriter.SerializeAsync<T>(value, options) when XmlSerializerContext exists
        if (symbols.StxZstandardPipeWriter is not null
            && SymbolEqualityComparer.Default.Equals(containing, symbols.StxZstandardPipeWriter)
            && string.Equals(method.Name, "SerializeAsync", StringComparison.Ordinal)
            && method.TypeArguments.Length == 1)
        {
            bool usesContext = false;
            bool hasCustomOptions = false;
            foreach (IArgumentOperation arg in invocation.Arguments)
            {
                if (symbols.StxXmlSerializerContext is not null
                    && SymbolEqualityComparer.Default.Equals(arg.Parameter?.Type, symbols.StxXmlSerializerContext))
                {
                    usesContext = true;
                }
                else if (symbols.StxXmlSerializerOptions is not null
                    && SymbolEqualityComparer.Default.Equals(arg.Parameter?.Type, symbols.StxXmlSerializerOptions)
                    && arg.ArgumentKind != ArgumentKind.DefaultValue
                    && arg.Value.ConstantValue is not { HasValue: true, Value: null })
                {
                    hasCustomOptions = true;
                }
            }

            if (!usesContext)
            {
                ITypeSymbol targetType = method.TypeArguments[0];
                INamedTypeSymbol? matchingContext = contextIndex.FindUniqueContextForType(XmlSerializerContextIndex.UnwrapNullable(targetType));
                if (matchingContext is not null)
                {
                    ImmutableDictionary<string, string?>.Builder props = ImmutableDictionary.CreateBuilder<string, string?>(StringComparer.Ordinal);
                    if (!hasCustomOptions && !HasOutOfOrderNamedArguments(invocation))
                    {
                        props[ContextTypeFullNameProperty] = matchingContext.ToDisplayString();
                        props[ContextTypeShortNameProperty] = matchingContext.Name;
                    }

                    DiagnosticSeverity severity = isAotOrTrimmed ? DiagnosticSeverity.Warning : DiagnosticSeverity.Info;
                    context.ReportDiagnostic(Diagnostic.Create(
                        s_preferZstdContextRule,
                        invocation.Syntax.GetLocation(),
                        severity,
                        additionalLocations: null,
                        properties: props.ToImmutable(),
                        targetType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat),
                        matchingContext.Name));
                }
            }

            return;
        }

        // STX4064 & STX4065 on ZstdXmlDirectoryStore<TKey>
        if (symbols.StxZstdXmlDirectoryStore is null
            || containing is null
            || !SymbolEqualityComparer.Default.Equals(containing.OriginalDefinition, symbols.StxZstdXmlDirectoryStore))
        {
            return;
        }

        // STX4064: Ignoring bool return value of TryWriteHttpAsync (including .ConfigureAwait(...) / .AsTask())
        if (string.Equals(method.Name, "TryWriteHttpAsync", StringComparison.Ordinal))
        {
            IOperation? parent = invocation.Parent;
            while (true)
            {
                if (parent is IAwaitOperation or IConversionOperation)
                {
                    parent = parent.Parent;
                }
                else if (parent is IInvocationOperation wrapperInv
                    && wrapperInv.TargetMethod.Name is "ConfigureAwait" or "AsTask")
                {
                    parent = wrapperInv.Parent;
                }
                else
                {
                    break;
                }
            }

            if (parent is IExpressionStatementOperation)
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_ignoredTryWriteHttpRule,
                    invocation.Syntax.GetLocation()));
            }
        }

        // STX4065: allowDictionary: true on a store built with ZstdXmlDictionary.Train (or unconditional constant true)
        if (method.Name is "TryWriteHttpAsync" or "TrySelectHttpEncoding")
        {
            foreach (IArgumentOperation arg in invocation.Arguments)
            {
                if (!string.Equals(arg.Parameter?.Name, "allowDictionary", StringComparison.Ordinal))
                {
                    continue;
                }

                if (arg.Value.ConstantValue is { HasValue: true, Value: true })
                {
                    bool builtFromTrainedDict = IsStoreBuiltFromTrainedDictionary(invocation, zstdBuilderType, zstdDictType);
                    string message = builtFromTrainedDict
                        ? "Passing allowDictionary: true on a store built with ZstdXmlDictionary.Train will not negotiate HTTP dcz dictionaries; use ZstdXmlDictionary.ForHttp and gate allowDictionary on RFC 9842 section 9 authorization"
                        : "Unconditionally passing allowDictionary: true violates RFC 9842 section 9 when dictionary access requires authorization; verify trust boundaries and use ZstdXmlDictionary.ForHttp";

                    context.ReportDiagnostic(Diagnostic.Create(
                        s_invalidHttpDictNegotiationRule,
                        arg.Syntax.GetLocation(),
                        message));
                }

                break;
            }
        }
    }

    private static void AnalyzeBlockLifetimes(
        OperationBlockAnalysisContext context,
        WellKnownSymbols symbols,
        INamedTypeSymbol? zstdBuilderType)
    {
        foreach (IOperation block in context.OperationBlocks)
        {
            Dictionary<ILocalSymbol, LocalDeclarationStatementSyntax>? writerLocals = null;
            HashSet<ILocalSymbol>? completedWriters = null;
            List<(IInvocationOperation Call, ILocalSymbol Writer)>? directSerializeCalls = null;

            foreach (IOperation op in block.Descendants())
            {
                if (op is IInvocationOperation inv)
                {
                    if (writerLocals is not null && symbols.StxXmlSerializer is not null)
                    {
                        if (inv.Instance is ILocalReferenceOperation instLocal
                            && writerLocals.ContainsKey(instLocal.Local)
                            && inv.TargetMethod.Name is "CompleteAsync" or "Complete")
                        {
                            (completedWriters ??= new HashSet<ILocalSymbol>(SymbolEqualityComparer.Default)).Add(instLocal.Local);
                            continue;
                        }

                        if (SymbolEqualityComparer.Default.Equals(inv.TargetMethod.ContainingType, symbols.StxXmlSerializer)
                            && inv.TargetMethod.Name is "SerializeAsync" or "Serialize"
                            && inv.Arguments.Length >= 1
                            && UnwrapConversion(inv.Arguments[0].Value) is ILocalReferenceOperation writerArg
                            && writerLocals.ContainsKey(writerArg.Local))
                        {
                            (directSerializeCalls ??= []).Add((inv, writerArg.Local));
                        }
                    }

                    continue;
                }

                if (op is not IVariableDeclarationGroupOperation varGroup
                    || varGroup.Syntax is not LocalDeclarationStatementSyntax localDecl)
                {
                    continue;
                }

                bool hasUsing = !localDecl.UsingKeyword.IsKind(SyntaxKind.None)
                    || varGroup.Parent is IUsingDeclarationOperation or IUsingOperation;
                bool hasAwaitUsing = !localDecl.AwaitKeyword.IsKind(SyntaxKind.None);
                bool isAsyncCallable = IsInsideAsyncCallable(localDecl);

                foreach (IVariableDeclarationOperation decl in varGroup.Declarations)
                {
                    foreach (IVariableDeclaratorOperation declarator in decl.Declarators)
                    {
                        if (declarator.Initializer?.Value is null)
                        {
                            continue;
                        }

                        ITypeSymbol localType = declarator.Symbol.Type;
                        bool isWriter = symbols.StxZstandardPipeWriter is not null
                            && SymbolEqualityComparer.Default.Equals(localType, symbols.StxZstandardPipeWriter);
                        bool isReader = symbols.StxZstandardPipeReader is not null
                            && SymbolEqualityComparer.Default.Equals(localType, symbols.StxZstandardPipeReader);
                        bool isBuilder = zstdBuilderType is not null
                            && localType is INamedTypeSymbol namedB
                            && SymbolEqualityComparer.Default.Equals(namedB.OriginalDefinition, zstdBuilderType);
                        bool isStore = symbols.StxZstdXmlDirectoryStore is not null
                            && localType is INamedTypeSymbol namedS
                            && SymbolEqualityComparer.Default.Equals(namedS.OriginalDefinition, symbols.StxZstdXmlDirectoryStore);

                        if (!isWriter && !isReader && !isBuilder && !isStore)
                        {
                            continue;
                        }

                        if (isWriter)
                        {
                            writerLocals ??= new Dictionary<ILocalSymbol, LocalDeclarationStatementSyntax>(SymbolEqualityComparer.Default);
                            writerLocals[declarator.Symbol] = localDecl;
                        }

                        // STX4061(a): Synchronous `using` on ZstandardPipeWriter inside an async method
                        if (isWriter && hasUsing && !hasAwaitUsing && isAsyncCallable)
                        {
                            ImmutableDictionary<string, string?> props = ImmutableDictionary<string, string?>.Empty
                                .Add(NeedsAwaitUsingProperty, "true");
                            context.ReportDiagnostic(Diagnostic.Create(
                                s_undisposedZstdResourceRule,
                                localDecl.GetLocation(),
                                props,
                                "Use 'await using' instead of synchronous 'using' on ZstandardPipeWriter inside an async method"));
                            continue;
                        }

                        // STX4061(b): Undisposed Zstd resource
                        if (!hasUsing && !IsLocalDisposedOrEscapes(declarator.Symbol, block))
                        {
                            bool useAwaitUsing = isWriter && isAsyncCallable;
                            ImmutableDictionary<string, string?> props = useAwaitUsing
                                ? ImmutableDictionary<string, string?>.Empty.Add(NeedsAwaitUsingProperty, "true")
                                : ImmutableDictionary<string, string?>.Empty;
                            context.ReportDiagnostic(Diagnostic.Create(
                                s_undisposedZstdResourceRule,
                                localDecl.GetLocation(),
                                props,
                                $"Dispose '{localType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}' with '{(useAwaitUsing ? "await using" : "using")}'"));
                        }
                    }
                }
            }

            // STX4062: XmlSerializer.SerializeAsync(zstdWriter, ...) without zstdWriter.CompleteAsync()
            if (directSerializeCalls is not null)
            {
                ReportMissingZstdCompletions(context, directSerializeCalls, completedWriters);
            }
        }
    }

    private static void ReportMissingZstdCompletions(
        OperationBlockAnalysisContext context,
        List<(IInvocationOperation Call, ILocalSymbol Writer)> directSerializeCalls,
        HashSet<ILocalSymbol>? completedWriters)
    {
        foreach ((IInvocationOperation call, ILocalSymbol writer) in directSerializeCalls)
        {
            if (completedWriters is not null && completedWriters.Contains(writer))
            {
                continue;
            }

            bool isAsyncCallSite = IsInsideAsyncCallable(call.Syntax);
            StatementSyntax? enclosingStmt = call.Syntax.FirstAncestorOrSelf<StatementSyntax>();
            bool canInsertAfter = enclosingStmt is { Parent: BlockSyntax } and not ReturnStatementSyntax;

            ImmutableDictionary<string, string?>.Builder props = ImmutableDictionary.CreateBuilder<string, string?>(StringComparer.Ordinal);
            if (canInsertAfter)
            {
                props[WriterNameProperty] = writer.Name;
                props[IsAsyncCallProperty] = isAsyncCallSite ? "true" : "false";
            }

            string completionCall = isAsyncCallSite ? $"await {writer.Name}.CompleteAsync()" : $"{writer.Name}.Complete()";
            context.ReportDiagnostic(Diagnostic.Create(
                s_missingZstdCompletionRule,
                call.Syntax.GetLocation(),
                props.ToImmutable(),
                completionCall,
                writer.Name));
        }
    }

    private static bool IsStoreBuiltFromTrainedDictionary(
        IInvocationOperation storeCall,
        INamedTypeSymbol? zstdBuilderType,
        INamedTypeSymbol? zstdDictType)
    {
        if (zstdBuilderType is null || zstdDictType is null || storeCall.Instance is not ILocalReferenceOperation storeLocal)
        {
            return false;
        }

        IOperation root = storeCall;
        while (root.Parent is not null)
        {
            root = root.Parent;
        }

        ILocalSymbol? builderLocal = null;
        var trainedDictLocals = new HashSet<ILocalSymbol>(SymbolEqualityComparer.Default);

        foreach (IOperation op in root.Descendants())
        {
            if (op is IVariableDeclaratorOperation decl && decl.Initializer?.Value is { } initVal)
            {
                IOperation unwrapped = UnwrapConversion(initVal);

                // Track locals initialized from ZstdXmlDictionary.Train(...)
                if (unwrapped is IInvocationOperation trainCall
                    && SymbolEqualityComparer.Default.Equals(trainCall.TargetMethod.ContainingType, zstdDictType)
                    && string.Equals(trainCall.TargetMethod.Name, "Train", StringComparison.Ordinal))
                {
                    trainedDictLocals.Add(decl.Symbol);
                }

                // Track store local initialized from builder.Build(...)
                if (SymbolEqualityComparer.Default.Equals(decl.Symbol, storeLocal.Local)
                    && unwrapped is IInvocationOperation buildCall
                    && string.Equals(buildCall.TargetMethod.Name, "Build", StringComparison.Ordinal)
                    && buildCall.Instance is ILocalReferenceOperation bRef)
                {
                    builderLocal = bRef.Local;
                }
            }
        }

        if (builderLocal is null)
        {
            return false;
        }

        foreach (IOperation op in root.Descendants())
        {
            if (op is IVariableDeclaratorOperation decl
                && SymbolEqualityComparer.Default.Equals(decl.Symbol, builderLocal)
                && decl.Initializer?.Value is IObjectCreationOperation { Arguments.Length: >= 3 } builderCtor)
            {
                IOperation dictArg = UnwrapConversion(builderCtor.Arguments[2].Value);
                if (dictArg is IInvocationOperation directTrain
                    && SymbolEqualityComparer.Default.Equals(directTrain.TargetMethod.ContainingType, zstdDictType)
                    && string.Equals(directTrain.TargetMethod.Name, "Train", StringComparison.Ordinal))
                {
                    return true;
                }

                if (dictArg is ILocalReferenceOperation dictLocal && trainedDictLocals.Contains(dictLocal.Local))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool IsInsideAspNetCoreRequestHandler(
        OperationAnalysisContext context,
        SyntaxNode syntax,
        INamedTypeSymbol? httpContextType)
    {
        // Check 1: Lambda passed to MapGet / MapPost / MapPut / MapDelete / MapMethods / Use
        for (SyntaxNode? cur = syntax.Parent; cur is not null; cur = cur.Parent)
        {
            if (cur is AnonymousFunctionExpressionSyntax anon
                && anon.Parent is ArgumentSyntax { Parent: ArgumentListSyntax { Parent: InvocationExpressionSyntax inv } }
                && inv.Expression is MemberAccessExpressionSyntax ma
                && ma.Name.Identifier.ValueText is "MapGet" or "MapPost" or "MapPut" or "MapDelete" or "MapPatch" or "MapMethods")
            {
                return true;
            }
        }

        // Check 2: Method accepting HttpContext or inside a ControllerBase/Controller class with HTTP verb attribute
        if (context.ContainingSymbol is IMethodSymbol method)
        {
            if (httpContextType is not null)
            {
                foreach (IParameterSymbol param in method.Parameters)
                {
                    if (SymbolEqualityComparer.Default.Equals(param.Type, httpContextType))
                    {
                        return true;
                    }
                }
            }

            foreach (AttributeData attr in method.GetAttributes())
            {
                string? attrName = attr.AttributeClass?.Name;
                if (attrName is "HttpGetAttribute" or "HttpPostAttribute" or "HttpPutAttribute" or "HttpDeleteAttribute" or "HttpPatchAttribute")
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool IsInsideAsyncCallable(SyntaxNode syntax)
    {
        for (SyntaxNode? cur = syntax; cur is not null; cur = cur.Parent)
        {
            switch (cur)
            {
                case MethodDeclarationSyntax m:
                    return m.Modifiers.Any(SyntaxKind.AsyncKeyword);
                case LocalFunctionStatementSyntax lf:
                    return lf.Modifiers.Any(SyntaxKind.AsyncKeyword);
                case AnonymousFunctionExpressionSyntax af:
                    return af.AsyncKeyword.IsKind(SyntaxKind.AsyncKeyword);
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
                && (ReferenceEquals(UnwrapConversion(assign.Value), localRef)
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

    private static bool HasOutOfOrderNamedArguments(IInvocationOperation invocation)
    {
        if (invocation.Syntax is not InvocationExpressionSyntax invSyntax)
        {
            return false;
        }

        int lastOrdinal = -1;
        foreach (ArgumentSyntax argSyntax in invSyntax.ArgumentList.Arguments)
        {
            foreach (IArgumentOperation argOp in invocation.Arguments)
            {
                if (ReferenceEquals(argOp.Syntax, argSyntax) && argOp.Parameter is not null)
                {
                    if (argOp.Parameter.Ordinal < lastOrdinal)
                    {
                        return true;
                    }

                    lastOrdinal = argOp.Parameter.Ordinal;
                    break;
                }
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
}
