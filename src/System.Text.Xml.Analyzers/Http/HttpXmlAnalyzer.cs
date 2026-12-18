using System.Collections.Immutable;
using System.Text.Xml.Analyzers.Core;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace System.Text.Xml.Analyzers.Http;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class HttpXmlAnalyzer : DiagnosticAnalyzer
{
    public const string ReplacementMethodProperty = "ReplacementMethod";
    public const string ContextTypeFullNameProperty = "ContextTypeFullName";
    public const string ContextTypeShortNameProperty = "ContextTypeShortName";
    public const string TargetTypeFullNameProperty = "TargetTypeFullName";
    public const string TargetTypeShortNameProperty = "TargetTypeShortName";
    public const string IsXmlContentCreateProperty = "IsXmlContentCreate";
    public const string CancellationTokenParamProperty = "CancellationTokenParam";
    public const string FixKindProperty = "FixKind";
    public const string FixKindReadFromXml = "ReadFromXml";
    public const string FixKindGetFromXml = "GetFromXml";
    public const string FixKindBclStreamRead = "BclStreamRead";

    private static readonly DiagnosticDescriptor s_useStreamingWriteRule = new(
        DiagnosticIds.UseHttpStreamingXmlWrite,
        "Use PostAsXmlAsync/PutAsXmlAsync/PatchAsXmlAsync or XmlContent.Create instead of StringContent",
        "Use streaming '{0}' instead of buffering XML into StringContent",
        DiagnosticCategories.Performance,
        DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.UseHttpStreamingXmlWrite));

    private static readonly DiagnosticDescriptor s_useStreamingReadRule = new(
        DiagnosticIds.UseHttpStreamingXmlRead,
        "Use streaming ReadFromXmlAsync or GetFromXmlAsync instead of buffering string or byte[]",
        "Use streaming '{0}' instead of buffering the entire HTTP payload into memory before deserializing",
        DiagnosticCategories.Performance,
        DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.UseHttpStreamingXmlRead));

    private static readonly DiagnosticDescriptor s_preferAsyncEnumerableRule = new(
        DiagnosticIds.PreferHttpXmlAsyncEnumerable,
        "Consider GetFromXmlAsAsyncEnumerable for streaming XML collection enumeration",
        "Consider 'GetFromXmlAsAsyncEnumerable<{0}>' instead of buffering all items via 'GetFromXmlAsync'",
        DiagnosticCategories.Performance,
        DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.PreferHttpXmlAsyncEnumerable));

    private static readonly DiagnosticDescriptor s_preferContextRule = new(
        DiagnosticIds.PreferHttpSerializerContext,
        "Prefer XmlSerializerContext overload on HTTP XML extension methods and XmlContent.Create",
        "Use the XmlSerializerContext overload with '{0}.Default' for '{1}' to avoid reflection and enable NativeAOT",
        DiagnosticCategories.Aot,
        DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.PreferHttpSerializerContext));

    private static readonly DiagnosticDescriptor s_unregisteredContextTypeRule = new(
        DiagnosticIds.UnregisteredHttpContextType,
        "Type passed to HTTP XML helper is not registered on XmlSerializerContext",
        "Type '{0}' is not registered via [XmlSerializable] on '{1}' and will fail at runtime",
        DiagnosticCategories.Usage,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.UnregisteredHttpContextType));

    private static readonly DiagnosticDescriptor s_undisposedHttpResourceRule = new(
        DiagnosticIds.UndisposedHttpXmlResource,
        "Dispose HttpResponseMessage or standalone XmlContent",
        "'{0}' should be disposed with 'using' when no longer needed",
        DiagnosticCategories.Usage,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.UndisposedHttpXmlResource));

    private static readonly DiagnosticDescriptor s_forwardCancellationTokenRule = new(
        DiagnosticIds.ForwardHttpCancellationToken,
        "Forward CancellationToken to HTTP XML helper method",
        "Forward in-scope CancellationToken '{0}' to '{1}'",
        DiagnosticCategories.Usage,
        DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.ForwardHttpCancellationToken));

    private static readonly DiagnosticDescriptor s_migrateManualHttpBclXmlRule = new(
        DiagnosticIds.MigrateManualHttpBclXml,
        "Migrate manual HttpClient + System.Xml.Serialization.XmlSerializer to System.Net.Http.Xml",
        "Consider migrating manual HttpClient + System.Xml.Serialization.XmlSerializer usage to streaming 'System.Net.Http.Xml' helpers",
        DiagnosticCategories.Migration,
        DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        helpLinkUri: DiagnosticIds.HelpLink(DiagnosticIds.MigrateManualHttpBclXml));

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
    [
        s_useStreamingWriteRule,
        s_useStreamingReadRule,
        s_preferAsyncEnumerableRule,
        s_preferContextRule,
        s_unregisteredContextTypeRule,
        s_undisposedHttpResourceRule,
        s_forwardCancellationTokenRule,
        s_migrateManualHttpBclXmlRule,
    ];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterCompilationStartAction(static startContext =>
        {
            var symbols = new WellKnownSymbols(startContext.Compilation);
            INamedTypeSymbol? httpClientType = startContext.Compilation.GetTypeByMetadataName("System.Net.Http.HttpClient");
            INamedTypeSymbol? httpContentType = startContext.Compilation.GetTypeByMetadataName("System.Net.Http.HttpContent");
            INamedTypeSymbol? stringContentType = startContext.Compilation.GetTypeByMetadataName("System.Net.Http.StringContent");
            INamedTypeSymbol? cancellationTokenType = startContext.Compilation.GetTypeByMetadataName("System.Threading.CancellationToken");

            bool hasHttpXml = symbols.StxHttpClientXmlExtensions is not null
                || symbols.StxHttpContentXmlExtensions is not null
                || symbols.StxXmlContent is not null;

            if (!hasHttpXml && (httpClientType is null || symbols.BclXmlSerializer is null))
            {
                return;
            }

            XmlSerializerContextIndex contextIndex = hasHttpXml
                ? XmlSerializerContextIndex.Build(startContext.Compilation, symbols)
                : XmlSerializerContextIndex.Empty;
            bool isAotOrTrimmed = WellKnownSymbols.IsAotOrTrimmed(startContext.Options.AnalyzerConfigOptionsProvider);

            startContext.RegisterOperationAction(
                ctx => AnalyzeInvocation(
                    ctx,
                    symbols,
                    contextIndex,
                    isAotOrTrimmed,
                    hasHttpXml,
                    httpClientType,
                    stringContentType,
                    cancellationTokenType),
                OperationKind.Invocation);

            startContext.RegisterOperationBlockAction(
                ctx => AnalyzeBlockPatterns(ctx, symbols, hasHttpXml, httpClientType, httpContentType));
        });
    }

    private static void AnalyzeInvocation(
        OperationAnalysisContext context,
        WellKnownSymbols symbols,
        XmlSerializerContextIndex contextIndex,
        bool isAotOrTrimmed,
        bool hasHttpXml,
        INamedTypeSymbol? httpClientType,
        INamedTypeSymbol? stringContentType,
        INamedTypeSymbol? cancellationTokenType)
    {
        var invocation = (IInvocationOperation)context.Operation;
        IMethodSymbol method = invocation.TargetMethod;
        INamedTypeSymbol? containing = method.ContainingType;

        // STX4001: httpClient.PostAsync/PutAsync/PatchAsync(uri, new StringContent(XmlSerializer.Serialize(...), ...))
        if (hasHttpXml
            && httpClientType is not null
            && stringContentType is not null
            && SymbolEqualityComparer.Default.Equals(containing, httpClientType)
            && TryGetAsXmlReplacement(method.Name, out string? replacementName)
            && invocation.Arguments.Length >= 2
            && UnwrapConversion(invocation.Arguments[1].Value) is IObjectCreationOperation contentCreation
            && SymbolEqualityComparer.Default.Equals(contentCreation.Type, stringContentType)
            && contentCreation.Arguments.Length >= 1)
        {
            IOperation firstContentArg = UnwrapConversion(contentCreation.Arguments[0].Value);
            if (firstContentArg is IInvocationOperation serCall
                && symbols.StxXmlSerializer is not null
                && SymbolEqualityComparer.Default.Equals(serCall.TargetMethod.ContainingType, symbols.StxXmlSerializer)
                && string.Equals(serCall.TargetMethod.Name, "Serialize", StringComparison.Ordinal))
            {
                bool canFix = CanAutoFixStringContentSerialize(invocation, contentCreation, serCall);
                ImmutableDictionary<string, string?> props = canFix
                    ? ImmutableDictionary<string, string?>.Empty.Add(ReplacementMethodProperty, replacementName)
                    : ImmutableDictionary<string, string?>.Empty;
                context.ReportDiagnostic(Diagnostic.Create(
                    s_useStreamingWriteRule,
                    invocation.Syntax.GetLocation(),
                    props,
                    replacementName));
                return;
            }
        }

        bool isHttpClientExt = symbols.StxHttpClientXmlExtensions is not null
            && SymbolEqualityComparer.Default.Equals(containing, symbols.StxHttpClientXmlExtensions);
        bool isHttpContentExt = symbols.StxHttpContentXmlExtensions is not null
            && SymbolEqualityComparer.Default.Equals(containing, symbols.StxHttpContentXmlExtensions);
        bool isXmlContentCreate = symbols.StxXmlContent is not null
            && SymbolEqualityComparer.Default.Equals(containing, symbols.StxXmlContent)
            && string.Equals(method.Name, "Create", StringComparison.Ordinal);

        if (!isHttpClientExt && !isHttpContentExt && !isXmlContentCreate)
        {
            return;
        }

        // STX4004 & STX4005: Context availability and registration checks
        CheckContextUsage(context, invocation, symbols, contextIndex, isAotOrTrimmed, isXmlContentCreate);

        // STX4007: Forward in-scope CancellationToken on HttpClientXmlExtensions / HttpContentXmlExtensions
        if ((isHttpClientExt || isHttpContentExt) && cancellationTokenType is not null)
        {
            CheckCancellationTokenForwarding(context, invocation, cancellationTokenType);
        }
    }

    private static void CheckContextUsage(
        OperationAnalysisContext context,
        IInvocationOperation invocation,
        WellKnownSymbols symbols,
        XmlSerializerContextIndex contextIndex,
        bool isAotOrTrimmed,
        bool isXmlContentCreate)
    {
        IMethodSymbol method = invocation.TargetMethod;
        ITypeSymbol? targetType = ExtractTargetType(invocation);
        if (targetType is null || targetType.TypeKind == TypeKind.TypeParameter)
        {
            return;
        }

        IArgumentOperation? contextArg = null;
        foreach (IArgumentOperation arg in invocation.Arguments)
        {
            if (symbols.StxXmlSerializerContext is not null
                && SymbolEqualityComparer.Default.Equals(arg.Parameter?.Type, symbols.StxXmlSerializerContext))
            {
                contextArg = arg;
                break;
            }
        }

        // STX4005: Context overload used with unregistered type
        if (contextArg is not null)
        {
            ITypeSymbol? actualCtxType = UnwrapConversion(contextArg.Value).Type;
            if (actualCtxType is INamedTypeSymbol ctxNamed
                && contextIndex.IsKnownGeneratedContext(ctxNamed)
                && !contextIndex.IsTypeRegisteredOrBuiltIn(ctxNamed, targetType))
            {
                ITypeSymbol unwrappedTarget = XmlSerializerContextIndex.UnwrapNullable(targetType);
                ImmutableDictionary<string, string?>.Builder props = ImmutableDictionary.CreateBuilder<string, string?>(StringComparer.Ordinal);
                props[ContextTypeFullNameProperty] = ctxNamed.ToDisplayString();
                props[TargetTypeFullNameProperty] = unwrappedTarget.ToDisplayString();
                props[TargetTypeShortNameProperty] = unwrappedTarget.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);

                context.ReportDiagnostic(Diagnostic.Create(
                    s_unregisteredContextTypeRule,
                    invocation.Syntax.GetLocation(),
                    props.ToImmutable(),
                    unwrappedTarget.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat),
                    ctxNamed.Name));
            }

            return;
        }

        // STX4004: Reflection overload used when a unique XmlSerializerContext exists for targetType
        INamedTypeSymbol? matchingContext = contextIndex.FindUniqueContextForType(XmlSerializerContextIndex.UnwrapNullable(targetType));
        if (matchingContext is null)
        {
            return;
        }

        // Only auto-fix when options argument is omitted/null (never silently discard custom XmlSerializerOptions)
        bool hasCustomOptions = false;
        foreach (IArgumentOperation arg in invocation.Arguments)
        {
            if (symbols.StxXmlSerializerOptions is not null
                && SymbolEqualityComparer.Default.Equals(arg.Parameter?.Type, symbols.StxXmlSerializerOptions)
                && arg.ArgumentKind != ArgumentKind.DefaultValue
                && arg.Value.ConstantValue is not { HasValue: true, Value: null })
            {
                hasCustomOptions = true;
                break;
            }
        }

        ImmutableDictionary<string, string?>.Builder fixProps = ImmutableDictionary.CreateBuilder<string, string?>(StringComparer.Ordinal);
        if (!hasCustomOptions && !HasOutOfOrderNamedArguments(invocation))
        {
            fixProps[ContextTypeFullNameProperty] = matchingContext.ToDisplayString();
            fixProps[ContextTypeShortNameProperty] = matchingContext.Name;
            fixProps[IsXmlContentCreateProperty] = isXmlContentCreate ? "true" : "false";
        }

        DiagnosticSeverity severity = isAotOrTrimmed ? DiagnosticSeverity.Warning : DiagnosticSeverity.Info;
        context.ReportDiagnostic(Diagnostic.Create(
            s_preferContextRule,
            invocation.Syntax.GetLocation(),
            severity,
            additionalLocations: null,
            properties: fixProps.ToImmutable(),
            matchingContext.Name,
            targetType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)));
    }

    private static void CheckCancellationTokenForwarding(
        OperationAnalysisContext context,
        IInvocationOperation invocation,
        INamedTypeSymbol cancellationTokenType)
    {
        IArgumentOperation? ctArg = null;
        foreach (IArgumentOperation arg in invocation.Arguments)
        {
            if (SymbolEqualityComparer.Default.Equals(arg.Parameter?.Type, cancellationTokenType))
            {
                ctArg = arg;
                break;
            }
        }

        if (ctArg is null || ctArg.ArgumentKind != ArgumentKind.DefaultValue)
        {
            return;
        }

        IParameterSymbol? enclosingCt = FindEnclosingCancellationTokenParameter(context, invocation.Syntax, cancellationTokenType);
        if (enclosingCt is null)
        {
            return;
        }

        ImmutableDictionary<string, string?> props = ImmutableDictionary<string, string?>.Empty
            .Add(CancellationTokenParamProperty, enclosingCt.Name);
        context.ReportDiagnostic(Diagnostic.Create(
            s_forwardCancellationTokenRule,
            invocation.Syntax.GetLocation(),
            props,
            enclosingCt.Name,
            invocation.TargetMethod.Name));
    }

    private static void AnalyzeBlockPatterns(
        OperationBlockAnalysisContext context,
        WellKnownSymbols symbols,
        bool hasHttpXml,
        INamedTypeSymbol? httpClientType,
        INamedTypeSymbol? httpContentType)
    {
        foreach (IOperation block in context.OperationBlocks)
        {
            foreach (IOperation op in block.DescendantsAndSelf())
            {
                if (op is not IBlockOperation blockOp)
                {
                    continue;
                }

                AnalyzeBlockStatements(context, blockOp, block, symbols, hasHttpXml, httpClientType, httpContentType);
            }
        }
    }

    private static void AnalyzeBlockStatements(
        OperationBlockAnalysisContext context,
        IBlockOperation blockOp,
        IOperation rootBlock,
        WellKnownSymbols symbols,
        bool hasHttpXml,
        INamedTypeSymbol? httpClientType,
        INamedTypeSymbol? httpContentType)
    {
        ImmutableArray<IOperation> statements = blockOp.Operations;
        for (int i = 0; i < statements.Length; i++)
        {
            IOperation stmt = statements[i];

            // STX4006: Undisposed HttpResponseMessage from PostAsXmlAsync/PutAsXmlAsync/PatchAsXmlAsync or standalone XmlContent
            if (hasHttpXml && stmt is IVariableDeclarationGroupOperation varGroup)
            {
                CheckUndisposedHttpLocals(context, varGroup, rootBlock, symbols);
            }

            IVariableDeclarationGroupOperation? declGroup = stmt switch
            {
                IVariableDeclarationGroupOperation g => g,
                IUsingDeclarationOperation u => u.DeclarationGroup,
                _ => null,
            };

            if (declGroup is null
                || declGroup.Declarations.Length != 1
                || declGroup.Declarations[0].Declarators.Length != 1)
            {
                continue;
            }

            IVariableDeclaratorOperation declarator = declGroup.Declarations[0].Declarators[0];
            IOperation? initVal = declarator.Initializer?.Value;
            if (initVal is null)
            {
                continue;
            }

            ILocalSymbol local = declarator.Symbol;
            IOperation unwrappedInit = UnwrapAwaitAndConversion(initVal);

            // STX4003: var list = await client.GetFromXmlAsync<List<T>>(...); foreach (var x in list) ...
            if (hasHttpXml
                && unwrappedInit is IInvocationOperation getCall
                && symbols.StxHttpClientXmlExtensions is not null
                && SymbolEqualityComparer.Default.Equals(getCall.TargetMethod.ContainingType, symbols.StxHttpClientXmlExtensions)
                && string.Equals(getCall.TargetMethod.Name, "GetFromXmlAsync", StringComparison.Ordinal)
                && getCall.TargetMethod.TypeArguments.Length == 1
                && TryGetEnumerableElementType(getCall.TargetMethod.TypeArguments[0], out ITypeSymbol? elemType)
                && IsLocalOnlyEnumeratedInForEach(local, rootBlock))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_preferAsyncEnumerableRule,
                    getCall.Syntax.GetLocation(),
                    elemType!.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)));
            }

            // Look ahead at the immediately following statement for STX4002 & STX4008
            if (i + 1 >= statements.Length)
            {
                continue;
            }

            IOperation nextStmt = statements[i + 1];

            // STX4002: await content.ReadAsStringAsync() / ReadAsByteArrayAsync() / client.GetStringAsync() + XmlSerializer.Deserialize<T>
            if (hasHttpXml
                && unwrappedInit is IInvocationOperation readCall
                && IsBufferedHttpRead(readCall, httpClientType, httpContentType, out bool isGetString)
                && TryFindSingleDeserializeUsingLocal(nextStmt, local, rootBlock, symbols.StxXmlSerializer, out IInvocationOperation? deserCall))
            {
                string replacement = isGetString ? "GetFromXmlAsync" : "ReadFromXmlAsync";
                bool canFix = initVal is IAwaitOperation
                    && deserCall!.TargetMethod.TypeArguments.Length == 1
                    && deserCall.Arguments.Length <= 2
                    && ReferenceEquals(FindEnclosingCallable(stmt.Syntax), FindEnclosingCallable(deserCall.Syntax))
                    && AreExplicitArgumentsPositional(readCall)
                    && AreExplicitArgumentsPositional(deserCall);

                ImmutableDictionary<string, string?> props = canFix
                    ? ImmutableDictionary<string, string?>.Empty.Add(FixKindProperty, isGetString ? FixKindGetFromXml : FixKindReadFromXml)
                    : ImmutableDictionary<string, string?>.Empty;

                context.ReportDiagnostic(Diagnostic.Create(
                    s_useStreamingReadRule,
                    stmt.Syntax.GetLocation(),
                    props,
                    replacement));
            }

            // STX4008: await content.ReadAsStreamAsync() + new System.Xml.Serialization.XmlSerializer(typeof(T)).Deserialize(stream)
            if (unwrappedInit is IInvocationOperation streamCall
                && httpContentType is not null
                && SymbolEqualityComparer.Default.Equals(streamCall.TargetMethod.ContainingType, httpContentType)
                && string.Equals(streamCall.TargetMethod.Name, "ReadAsStreamAsync", StringComparison.Ordinal)
                && symbols.BclXmlSerializer is not null
                && TryFindBclDeserializeUsingLocal(nextStmt, local, rootBlock, symbols.BclXmlSerializer, out IInvocationOperation? bclDeser, out ITypeSymbol? bclTargetType))
            {
                bool canFix = hasHttpXml
                    && initVal is IAwaitOperation
                    && bclTargetType is not null
                    && bclDeser!.Syntax.Parent is not null
                    && ReferenceEquals(FindEnclosingCallable(stmt.Syntax), FindEnclosingCallable(bclDeser.Syntax))
                    && AreExplicitArgumentsPositional(streamCall);
                ImmutableDictionary<string, string?> props = canFix
                    ? ImmutableDictionary<string, string?>.Empty.Add(FixKindProperty, FixKindBclStreamRead)
                    : ImmutableDictionary<string, string?>.Empty;

                context.ReportDiagnostic(Diagnostic.Create(
                    s_migrateManualHttpBclXmlRule,
                    stmt.Syntax.GetLocation(),
                    props));
            }
        }
    }

    private static void CheckUndisposedHttpLocals(
        OperationBlockAnalysisContext context,
        IVariableDeclarationGroupOperation varGroup,
        IOperation rootBlock,
        WellKnownSymbols symbols)
    {
        if (varGroup.Syntax is not LocalDeclarationStatementSyntax localDecl
            || !localDecl.UsingKeyword.IsKind(SyntaxKind.None))
        {
            return;
        }

        // Ignore locals inside a `using (...)` header statement
        if (varGroup.Parent is IUsingDeclarationOperation or IUsingOperation)
        {
            return;
        }

        foreach (IVariableDeclarationOperation decl in varGroup.Declarations)
        {
            foreach (IVariableDeclaratorOperation declarator in decl.Declarators)
            {
                IOperation? init = declarator.Initializer?.Value;
                if (init is null)
                {
                    continue;
                }

                IOperation unwrapped = UnwrapAwaitAndConversion(init);
                if (unwrapped is not IInvocationOperation call)
                {
                    continue;
                }

                string? resourceName = null;
                if (symbols.StxHttpClientXmlExtensions is not null
                    && SymbolEqualityComparer.Default.Equals(call.TargetMethod.ContainingType, symbols.StxHttpClientXmlExtensions)
                    && call.TargetMethod.Name is "PostAsXmlAsync" or "PutAsXmlAsync" or "PatchAsXmlAsync")
                {
                    resourceName = "HttpResponseMessage";
                }
                else if (symbols.StxXmlContent is not null
                    && SymbolEqualityComparer.Default.Equals(call.TargetMethod.ContainingType, symbols.StxXmlContent)
                    && string.Equals(call.TargetMethod.Name, "Create", StringComparison.Ordinal))
                {
                    resourceName = "XmlContent";
                }

                if (resourceName is null)
                {
                    continue;
                }

                if (IsLocalDisposedOrEscapes(declarator.Symbol, rootBlock))
                {
                    continue;
                }

                context.ReportDiagnostic(Diagnostic.Create(
                    s_undisposedHttpResourceRule,
                    localDecl.GetLocation(),
                    resourceName));
            }
        }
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

    private static bool IsBufferedHttpRead(
        IInvocationOperation call,
        INamedTypeSymbol? httpClientType,
        INamedTypeSymbol? httpContentType,
        out bool isGetString)
    {
        isGetString = false;
        if (httpContentType is not null
            && SymbolEqualityComparer.Default.Equals(call.TargetMethod.ContainingType, httpContentType)
            && call.TargetMethod.Name is "ReadAsStringAsync" or "ReadAsByteArrayAsync")
        {
            return true;
        }

        if (httpClientType is not null
            && SymbolEqualityComparer.Default.Equals(call.TargetMethod.ContainingType, httpClientType)
            && string.Equals(call.TargetMethod.Name, "GetStringAsync", StringComparison.Ordinal))
        {
            isGetString = true;
            return true;
        }

        return false;
    }

    private static bool TryFindSingleDeserializeUsingLocal(
        IOperation nextStmt,
        ILocalSymbol local,
        IOperation rootBlock,
        INamedTypeSymbol? stxXmlSerializer,
        out IInvocationOperation? deserializeCall)
    {
        deserializeCall = null;
        if (stxXmlSerializer is null)
        {
            return false;
        }

        // Verify local has exactly ONE reference in the entire block, and it is inside nextStmt's XmlSerializer.Deserialize call
        ILocalReferenceOperation? singleRef = null;
        foreach (IOperation op in rootBlock.Descendants())
        {
            if (op is ILocalReferenceOperation localRef
                && SymbolEqualityComparer.Default.Equals(localRef.Local, local))
            {
                if (singleRef is not null)
                {
                    return false;
                }

                singleRef = localRef;
            }
        }

        if (singleRef is null)
        {
            return false;
        }

        IOperation? argOp = singleRef.Parent;
        while (argOp is IConversionOperation)
        {
            argOp = argOp.Parent;
        }

        if (argOp is not IArgumentOperation { Parent: IInvocationOperation inv }
            || !SymbolEqualityComparer.Default.Equals(inv.TargetMethod.ContainingType, stxXmlSerializer)
            || !string.Equals(inv.TargetMethod.Name, "Deserialize", StringComparison.Ordinal)
            || !nextStmt.Syntax.Span.Contains(inv.Syntax.Span))
        {
            return false;
        }

        deserializeCall = inv;
        return true;
    }

    private static bool TryFindBclDeserializeUsingLocal(
        IOperation nextStmt,
        ILocalSymbol local,
        IOperation rootBlock,
        INamedTypeSymbol bclXmlSerializer,
        out IInvocationOperation? bclDeserialize,
        out ITypeSymbol? targetType)
    {
        bclDeserialize = null;
        targetType = null;

        ILocalReferenceOperation? singleRef = null;
        foreach (IOperation op in rootBlock.Descendants())
        {
            if (op is ILocalReferenceOperation localRef
                && SymbolEqualityComparer.Default.Equals(localRef.Local, local))
            {
                if (singleRef is not null)
                {
                    return false;
                }

                singleRef = localRef;
            }
        }

        if (singleRef is null)
        {
            return false;
        }

        IOperation? argOp = singleRef.Parent;
        while (argOp is IConversionOperation)
        {
            argOp = argOp.Parent;
        }

        if (argOp is not IArgumentOperation { Parent: IInvocationOperation inv }
            || !SymbolEqualityComparer.Default.Equals(inv.TargetMethod.ContainingType, bclXmlSerializer)
            || !string.Equals(inv.TargetMethod.Name, "Deserialize", StringComparison.Ordinal)
            || !nextStmt.Syntax.Span.Contains(inv.Syntax.Span))
        {
            return false;
        }

        if (inv.Instance is IObjectCreationOperation { Arguments.Length: 1 } creation
            && UnwrapConversion(creation.Arguments[0].Value) is ITypeOfOperation typeOfOp)
        {
            targetType = typeOfOp.TypeOperand;
        }

        bclDeserialize = inv;
        return true;
    }

    private static bool TryGetEnumerableElementType(ITypeSymbol type, out ITypeSymbol? elementType)
    {
        elementType = null;
        if (type is IArrayTypeSymbol { ElementType.SpecialType: not SpecialType.System_Byte } arr)
        {
            elementType = arr.ElementType;
            return true;
        }

        if (type is INamedTypeSymbol { IsGenericType: true, TypeArguments.Length: 1 } named)
        {
            string meta = named.OriginalDefinition.ToDisplayString();
            if (meta is "System.Collections.Generic.List<T>"
                or "System.Collections.Generic.IList<T>"
                or "System.Collections.Generic.IReadOnlyList<T>"
                or "System.Collections.Generic.ICollection<T>"
                or "System.Collections.Generic.IReadOnlyCollection<T>"
                or "System.Collections.Generic.IEnumerable<T>")
            {
                elementType = named.TypeArguments[0];
                return true;
            }
        }

        return false;
    }

    private static bool IsLocalOnlyEnumeratedInForEach(ILocalSymbol local, IOperation rootBlock)
    {
        bool seenForEach = false;
        foreach (IOperation op in rootBlock.Descendants())
        {
            if (op is not ILocalReferenceOperation localRef
                || !SymbolEqualityComparer.Default.Equals(localRef.Local, local))
            {
                continue;
            }

            // Allow null-check guard (e.g., if (items is not null)) or direct foreach collection
            IOperation? parent = localRef.Parent;
            while (parent is IConversionOperation)
            {
                parent = parent.Parent;
            }

            if (parent is IForEachLoopOperation loop && ReferenceEquals(UnwrapConversion(loop.Collection), localRef))
            {
                if (seenForEach)
                {
                    return false;
                }

                seenForEach = true;
                continue;
            }

            return false;
        }

        return seenForEach;
    }

    private static bool CanAutoFixStringContentSerialize(
        IInvocationOperation httpCall,
        IObjectCreationOperation contentCreation,
        IInvocationOperation serCall)
    {
        // Only auto-fix simple positional calls: PostAsync(uri, new StringContent(XmlSerializer.Serialize(val[, opts]), [Encoding.UTF8[, "application/xml"]]), [ct])
        if (httpCall.Arguments.Length is < 2 or > 3
            || !AreExplicitArgumentsPositional(httpCall)
            || !AreExplicitArgumentsPositional(serCall)
            || !AreExplicitArgumentsPositional(contentCreation))
        {
            return false;
        }

        if (serCall.Arguments.Length is < 1 or > 2)
        {
            return false;
        }

        if (serCall.Arguments.Length == 2
            && string.Equals(serCall.Arguments[1].Parameter?.Type.ToDisplayString(), "System.Type", StringComparison.Ordinal))
        {
            return false;
        }

        // Reject StringContent(string, MediaTypeHeaderValue) and non-UTF-8 Encoding arguments
        if (contentCreation.Arguments.Length >= 2)
        {
            ITypeSymbol? secondParamType = contentCreation.Arguments[1].Parameter?.Type
                .WithNullableAnnotation(NullableAnnotation.NotAnnotated);
            if (!string.Equals(secondParamType?.ToDisplayString(), "System.Text.Encoding", StringComparison.Ordinal))
            {
                return false;
            }

            IOperation encVal = UnwrapConversion(contentCreation.Arguments[1].Value);
            bool isUtf8OrNull = encVal.ConstantValue is { HasValue: true, Value: null }
                || (encVal is IPropertyReferenceOperation encProp
                    && string.Equals(encProp.Property.Name, "UTF8", StringComparison.Ordinal)
                    && string.Equals(encProp.Property.ContainingType.ToDisplayString(), "System.Text.Encoding", StringComparison.Ordinal));
            if (!isUtf8OrNull)
            {
                return false;
            }
        }

        // If StringContent specifies a 3rd mediaType argument, require a constant standard XML media type
        if (contentCreation.Arguments.Length >= 3)
        {
            if (contentCreation.Arguments[2].Value.ConstantValue is not { HasValue: true, Value: string media }
                || (!string.Equals(media, "application/xml", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(media, "text/xml", StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }
        }

        return true;
    }

    private static bool AreExplicitArgumentsPositional(IInvocationOperation invocation)
    {
        foreach (IArgumentOperation arg in invocation.Arguments)
        {
            if (arg.ArgumentKind == ArgumentKind.Explicit && arg.Syntax is ArgumentSyntax { NameColon: not null })
            {
                return false;
            }
        }

        return true;
    }

    private static bool AreExplicitArgumentsPositional(IObjectCreationOperation creation)
    {
        foreach (IArgumentOperation arg in creation.Arguments)
        {
            if (arg.ArgumentKind == ArgumentKind.Explicit && arg.Syntax is ArgumentSyntax { NameColon: not null })
            {
                return false;
            }
        }

        return true;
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

    private static SyntaxNode? FindEnclosingCallable(SyntaxNode node)
    {
        for (SyntaxNode? current = node.Parent; current is not null; current = current.Parent)
        {
            if (current is AnonymousFunctionExpressionSyntax
                or LocalFunctionStatementSyntax
                or BaseMethodDeclarationSyntax
                or AccessorDeclarationSyntax)
            {
                return current;
            }
        }

        return null;
    }

    private static bool TryGetAsXmlReplacement(string methodName, out string? replacement)
    {
        replacement = methodName switch
        {
            "PostAsync" => "PostAsXmlAsync",
            "PutAsync" => "PutAsXmlAsync",
            "PatchAsync" => "PatchAsXmlAsync",
            _ => null,
        };
        return replacement is not null;
    }

    private static ITypeSymbol? ExtractTargetType(IInvocationOperation invocation)
    {
        if (invocation.TargetMethod.TypeArguments.Length == 1)
        {
            return invocation.TargetMethod.TypeArguments[0];
        }

        foreach (IArgumentOperation arg in invocation.Arguments)
        {
            if (UnwrapConversion(arg.Value) is ITypeOfOperation typeOfOp)
            {
                return typeOfOp.TypeOperand;
            }
        }

        return null;
    }

    private static IParameterSymbol? FindEnclosingCancellationTokenParameter(
        OperationAnalysisContext context,
        SyntaxNode syntax,
        INamedTypeSymbol cancellationTokenType)
    {
        SyntaxNode? current = syntax.Parent;
        while (current is not null)
        {
            if (current is LocalFunctionStatementSyntax localFn)
            {
                if (context.Operation.SemanticModel?.GetDeclaredSymbol(localFn, context.CancellationToken) is IMethodSymbol localSym)
                {
                    IParameterSymbol? found = FindCtParam(localSym.Parameters, cancellationTokenType);
                    if (found is not null)
                    {
                        return found;
                    }
                }

                if (localFn.Modifiers.Any(SyntaxKind.StaticKeyword))
                {
                    return null;
                }
            }
            else if (current is AnonymousFunctionExpressionSyntax anonFn)
            {
                if (context.Operation.SemanticModel?.GetSymbolInfo(anonFn, context.CancellationToken).Symbol is IMethodSymbol anonSym)
                {
                    IParameterSymbol? found = FindCtParam(anonSym.Parameters, cancellationTokenType);
                    if (found is not null)
                    {
                        return found;
                    }
                }

                if (anonFn.Modifiers.Any(SyntaxKind.StaticKeyword))
                {
                    return null;
                }
            }
            else if (current is BaseMethodDeclarationSyntax)
            {
                if (context.ContainingSymbol is IMethodSymbol methodSym)
                {
                    return FindCtParam(methodSym.Parameters, cancellationTokenType);
                }

                break;
            }

            current = current.Parent;
        }

        return null;
    }

    private static IParameterSymbol? FindCtParam(ImmutableArray<IParameterSymbol> parameters, INamedTypeSymbol cancellationTokenType)
    {
        foreach (IParameterSymbol param in parameters)
        {
            if (SymbolEqualityComparer.Default.Equals(param.Type, cancellationTokenType))
            {
                return param;
            }
        }

        return null;
    }

    private static IOperation UnwrapConversion(IOperation op)
    {
        while (op is IConversionOperation conv)
        {
            op = conv.Operand;
        }

        return op;
    }

    private static IOperation UnwrapAwaitAndConversion(IOperation op)
    {
        while (true)
        {
            if (op is IConversionOperation conv)
            {
                op = conv.Operand;
            }
            else if (op is IAwaitOperation awaitOp)
            {
                op = awaitOp.Operation;
            }
            else
            {
                return op;
            }
        }
    }
}
