using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace CoreXml.InternalAnalyzers;

/// <summary>
/// Repo-internal compile-time Roslyn analyzer enforcing CoreXml production library memory-safety invariants:
/// <list type="bullet">
///   <item><c>CXMS001</c>: <c>ArrayPool&lt;byte&gt;.Return</c> and <c>ArrayPool&lt;char&gt;.Return</c> in <c>src/</c> must go through <c>CoreXml.Internal.ZeroingArrayPool.Return</c> (the sole audited helper in assembly <c>CoreXml</c> which wipes full <see cref="byte"/>/<see cref="char"/> arrays via <c>CryptographicOperations.ZeroMemory</c> immediately before returning them with <c>clearArray: false</c>); other <c>ArrayPool&lt;T&gt;.Return</c> calls must explicitly pass <c>clearArray: true</c> (or a non-constant configurable zeroing option).</item>
///   <item><c>CXMS002</c>: <c>stackalloc</c> expressions are forbidden in <c>src/</c>; use <c>StackBufferN&lt;T&gt;</c> inline-array <c>ref struct</c> buffers instead.</item>
///   <item><c>CXMS003</c>: Arguments to <c>bool zeroBuffersOnDispose</c> parameters in <c>src/</c> must not be constant <c>false</c>.</item>
///   <item><c>CXMS004</c>: <c>Regex</c> constructors and static <c>Regex</c> matching methods in <c>src/</c> must specify an explicit <c>TimeSpan</c> match timeout.</item>
///   <item><c>CXMS005</c>: Locally created CoreXml pooled <see cref="IDisposable"/> wrappers in <c>src/</c> must be disposed (<c>using</c> / <c>await using</c> / <c>finally</c>) unless ownership escapes via return or field/out/ref assignment.</item>
/// </list>
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class MemorySafetyAnalyzer : DiagnosticAnalyzer
{
    public const string ArrayPoolReturnMustClearId = "CXMS001";
    public const string ForbiddenStackAllocId = "CXMS002";
    public const string ZeroBuffersOnDisposeMustNotBeFalseId = "CXMS003";
    public const string RegexMustSpecifyTimeoutId = "CXMS004";
    public const string PooledDisposableMustBeDisposedId = "CXMS005";

    private const string SecurityCategory = "CoreXml.Security";

    private static readonly string[] s_trackedPooledDisposableMetadataNames =
    [
        "CoreXml.Utf8XmlStreamWriter",
        "CoreXml.Utf8XmlStreamWriter+Stage",
        "CoreXml.XmlPooledBufferWriter",
        "CoreXml.Utf8XmlStreamBuffer",
        "CoreXml.Utf8XmlWriter",
        "CoreXml.XmlStreamBufferWriter",
        "CoreXml.Internal.XmlEncryptedTempFile",
        "CoreXml.Internal.Utf8ByteArena",
        "CoreXml.Internal.Writer.CoreUtf8XmlWriter",
        "CoreXml.Mtom.XmlMultipartReader",
    ];

    private static readonly DiagnosticDescriptor s_arrayPoolReturnMustClearRule = new(
        ArrayPoolReturnMustClearId,
        "ArrayPool.Return must use ZeroingArrayPool for byte[]/char[] or explicitly clear returned arrays",
        "'{0}' must use CoreXml.Internal.ZeroingArrayPool.Return for byte[]/char[] arrays or explicitly pass 'clearArray: true' for other array types to prevent sensitive data residue in ArrayPool",
        SecurityCategory,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "Production libraries under src/ must route byte[] and char[] pool returns through CoreXml.Internal.ZeroingArrayPool (which calls CryptographicOperations.ZeroMemory before Return(..., clearArray: false)) and must not return other ArrayPool<T> arrays with omitted or constant-false clearArray.");

    private static readonly DiagnosticDescriptor s_forbiddenStackAllocRule = new(
        ForbiddenStackAllocId,
        "Do not use stackalloc in CoreXml production libraries",
        "Do not use 'stackalloc' in src/; use a bounds-checked StackBufferN<T> inline-array ref struct instead",
        SecurityCategory,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "Production libraries under src/ use fixed-capacity [InlineArray] ref struct stack buffers (StackBufferN<T>) instead of stackalloc.");

    private static readonly DiagnosticDescriptor s_zeroBuffersOnDisposeMustNotBeFalseRule = new(
        ZeroBuffersOnDisposeMustNotBeFalseId,
        "zeroBuffersOnDispose must not be constant false",
        "'{0}' must not pass constant 'false' to 'zeroBuffersOnDispose' in src/; keep pooled buffer zeroing enabled or forward a caller option",
        SecurityCategory,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "Production libraries under src/ must not hard-code zeroBuffersOnDispose: false when creating or configuring pooled buffers.");

    private static readonly DiagnosticDescriptor s_regexMustSpecifyTimeoutRule = new(
        RegexMustSpecifyTimeoutId,
        "Regex usage must specify an explicit match timeout",
        "'{0}' must supply an explicit TimeSpan match timeout in src/ to prevent unbounded backtracking ReDoS",
        SecurityCategory,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "Production libraries under src/ must pass an explicit TimeSpan timeout to Regex constructors and static Regex matching methods.");

    private static readonly DiagnosticDescriptor s_pooledDisposableMustBeDisposedRule = new(
        PooledDisposableMustBeDisposedId,
        "Locally created CoreXml pooled IDisposable instances must be disposed",
        "Pooled disposable '{0}' must be disposed via 'using', 'await using', or a 'finally' block (or returned/stored) to prevent pooled buffer leaks and residual payload retention",
        SecurityCategory,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "Production libraries under src/ must deterministically dispose locally created CoreXml pooled IDisposable buffers, readers, and writers so rented ArrayPool buffers are zeroed and returned on both happy and exception/cancellation paths.");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(
            s_arrayPoolReturnMustClearRule,
            s_forbiddenStackAllocRule,
            s_zeroBuffersOnDisposeMustNotBeFalseRule,
            s_regexMustSpecifyTimeoutRule,
            s_pooledDisposableMustBeDisposedRule);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterCompilationStartAction(static startContext =>
        {
            startContext.RegisterSyntaxNodeAction(
                AnalyzeStackAlloc,
                SyntaxKind.StackAllocArrayCreationExpression,
                SyntaxKind.ImplicitStackAllocArrayCreationExpression);

            INamedTypeSymbol? arrayPoolType = startContext.Compilation.GetTypeByMetadataName("System.Buffers.ArrayPool`1");
            INamedTypeSymbol? cryptoOpsType = startContext.Compilation.GetTypeByMetadataName("System.Security.Cryptography.CryptographicOperations");
            INamedTypeSymbol? memoryMarshalType = startContext.Compilation.GetTypeByMetadataName("System.Runtime.InteropServices.MemoryMarshal");
            INamedTypeSymbol? memoryExtensionsType = startContext.Compilation.GetTypeByMetadataName("System.MemoryExtensions");
            INamedTypeSymbol? regexType = startContext.Compilation.GetTypeByMetadataName("System.Text.RegularExpressions.Regex");
            INamedTypeSymbol? timeSpanType = startContext.Compilation.GetTypeByMetadataName("System.TimeSpan");

            startContext.RegisterOperationAction(
                operationContext => AnalyzeInvocation(operationContext, arrayPoolType, cryptoOpsType, memoryMarshalType, memoryExtensionsType, regexType, timeSpanType),
                OperationKind.Invocation);

            startContext.RegisterOperationAction(
                operationContext => AnalyzeObjectCreation(operationContext, regexType, timeSpanType),
                OperationKind.ObjectCreation);

            ImmutableArray<INamedTypeSymbol>.Builder trackedBuilder = ImmutableArray.CreateBuilder<INamedTypeSymbol>();
            foreach (string metadataName in s_trackedPooledDisposableMetadataNames)
            {
                if (startContext.Compilation.GetTypeByMetadataName(metadataName) is { } trackedType)
                    trackedBuilder.Add(trackedType);
            }

            if (trackedBuilder.Count > 0)
            {
                ImmutableArray<INamedTypeSymbol> trackedTypes = trackedBuilder.ToImmutable();
                startContext.RegisterOperationBlockAction(
                    blockContext => AnalyzePooledDisposables(blockContext, trackedTypes));
            }
        });
    }

    private static void AnalyzeStackAlloc(SyntaxNodeAnalysisContext context)
    {
        context.ReportDiagnostic(Diagnostic.Create(s_forbiddenStackAllocRule, context.Node.GetLocation()));
    }

    private static void AnalyzeInvocation(
        OperationAnalysisContext context,
        INamedTypeSymbol? arrayPoolType,
        INamedTypeSymbol? cryptoOpsType,
        INamedTypeSymbol? memoryMarshalType,
        INamedTypeSymbol? memoryExtensionsType,
        INamedTypeSymbol? regexType,
        INamedTypeSymbol? timeSpanType)
    {
        var invocation = (IInvocationOperation)context.Operation;
        IMethodSymbol target = invocation.TargetMethod;

        CheckZeroBuffersOnDispose(context, target, invocation.Arguments);

        if (target.IsStatic &&
            regexType is not null &&
            timeSpanType is not null &&
            SymbolEqualityComparer.Default.Equals(target.ContainingType, regexType) &&
            IsStaticRegexMatchingMethod(target.Name) &&
            !HasTimeSpanParameter(target, timeSpanType))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_regexMustSpecifyTimeoutRule,
                invocation.Syntax.GetLocation(),
                target.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat)));
        }

        if (arrayPoolType is null || target.IsStatic || !string.Equals(target.Name, "Return", StringComparison.Ordinal))
            return;

        if (!DerivesFromOpenGeneric(target.ContainingType, arrayPoolType))
            return;

        if (target.Parameters.Length != 2 ||
            target.Parameters[0].Type is not IArrayTypeSymbol arrayType ||
            target.Parameters[1].Type.SpecialType != SpecialType.System_Boolean)
            return;

        bool isByteOrCharArray = arrayType.ElementType.SpecialType is SpecialType.System_Byte or SpecialType.System_Char;
        IArgumentOperation? clearArg = FindArgumentByOrdinal(invocation, 1);

        if (isByteOrCharArray)
        {
            if (clearArg is not null &&
                clearArg.ArgumentKind != ArgumentKind.DefaultValue &&
                IsConstantFalse(clearArg.Value) &&
                IsAuditedZeroingArrayPoolReturn(context, invocation, target, cryptoOpsType, memoryMarshalType, memoryExtensionsType))
            {
                return;
            }

            context.ReportDiagnostic(Diagnostic.Create(
                s_arrayPoolReturnMustClearRule,
                invocation.Syntax.GetLocation(),
                target.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat)));
            return;
        }

        if (clearArg is null || clearArg.ArgumentKind == ArgumentKind.DefaultValue)
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_arrayPoolReturnMustClearRule,
                invocation.Syntax.GetLocation(),
                target.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat)));
            return;
        }

        if (IsConstantFalse(clearArg.Value))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_arrayPoolReturnMustClearRule,
                clearArg.Syntax.GetLocation(),
                target.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat)));
        }
    }

    private static bool IsAuditedZeroingArrayPoolReturn(
        OperationAnalysisContext context,
        IInvocationOperation returnInvocation,
        IMethodSymbol target,
        INamedTypeSymbol? cryptoOpsType,
        INamedTypeSymbol? memoryMarshalType,
        INamedTypeSymbol? memoryExtensionsType)
    {
        if (cryptoOpsType is null)
            return false;

        if (!string.Equals(context.Compilation.AssemblyName, "CoreXml", StringComparison.Ordinal))
            return false;

        if (context.ContainingSymbol is not IMethodSymbol { ContainingType: { Name: "ZeroingArrayPool", Arity: 0, ContainingType: null } containingType })
            return false;

        if (!string.Equals(containingType.ContainingNamespace?.ToDisplayString(), "CoreXml.Internal", StringComparison.Ordinal))
            return false;

        if (target.Parameters[0].Type is not IArrayTypeSymbol { ElementType.SpecialType: SpecialType.System_Byte or SpecialType.System_Char } arrayType)
            return false;

        bool isCharArray = arrayType.ElementType.SpecialType == SpecialType.System_Char;
        if (isCharArray && memoryMarshalType is null)
            return false;

        IArgumentOperation? arrayArg = FindArgumentByOrdinal(returnInvocation, 0);
        if (arrayArg is null || !TryGetDirectSymbol(arrayArg.Value, out ISymbol? returnedSymbol) || returnedSymbol is null)
            return false;

        // Require pool.Return(array, clearArray: false) to be a direct statement inside an IBlockOperation,
        // and require the immediately preceding sibling statement in that same block to wipe the exact same
        // array via CryptographicOperations.ZeroMemory (no goto/else/dead-branch/lambda/argument-mismatch bypasses).
        if (returnInvocation.Parent is not IExpressionStatementOperation returnStmt ||
            returnStmt.Parent is not IBlockOperation block)
        {
            return false;
        }

        // Also disallow labeled return statements so a goto cannot jump over the immediately preceding wipe.
        if (returnStmt.Syntax.Parent is Microsoft.CodeAnalysis.CSharp.Syntax.LabeledStatementSyntax)
            return false;

        int returnIndex = -1;
        for (int i = 0; i < block.Operations.Length; i++)
        {
            if (ReferenceEquals(block.Operations[i], returnStmt))
            {
                returnIndex = i;
                break;
            }
        }

        if (returnIndex <= 0)
            return false;

        IOperation prevStmt = block.Operations[returnIndex - 1];
        if (IsZeroMemoryStatementForSymbol(prevStmt, cryptoOpsType, memoryMarshalType, memoryExtensionsType, returnedSymbol, isCharArray))
            return true;

        if (prevStmt is IConditionalOperation { WhenFalse: null } conditional &&
            IsZeroMemoryStatementOrSingleBlock(conditional.WhenTrue, cryptoOpsType, memoryMarshalType, memoryExtensionsType, returnedSymbol, isCharArray) &&
            IsAllowedZeroMemoryGuard(conditional.Condition, returnedSymbol))
        {
            return true;
        }

        return false;
    }

    private static bool IsZeroMemoryStatementOrSingleBlock(
        IOperation operation,
        INamedTypeSymbol cryptoOpsType,
        INamedTypeSymbol? memoryMarshalType,
        INamedTypeSymbol? memoryExtensionsType,
        ISymbol targetSymbol,
        bool isCharArray)
    {
        if (operation is IBlockOperation singleBlock)
            return singleBlock.Operations.Length == 1 &&
                   IsZeroMemoryStatementForSymbol(singleBlock.Operations[0], cryptoOpsType, memoryMarshalType, memoryExtensionsType, targetSymbol, isCharArray);

        return IsZeroMemoryStatementForSymbol(operation, cryptoOpsType, memoryMarshalType, memoryExtensionsType, targetSymbol, isCharArray);
    }

    private static bool IsZeroMemoryStatementForSymbol(
        IOperation operation,
        INamedTypeSymbol cryptoOpsType,
        INamedTypeSymbol? memoryMarshalType,
        INamedTypeSymbol? memoryExtensionsType,
        ISymbol targetSymbol,
        bool isCharArray)
    {
        if (operation is not IExpressionStatementOperation { Operation: IInvocationOperation inv })
            return false;

        if (!inv.TargetMethod.IsStatic ||
            !string.Equals(inv.TargetMethod.Name, "ZeroMemory", StringComparison.Ordinal) ||
            !SymbolEqualityComparer.Default.Equals(inv.TargetMethod.ContainingType, cryptoOpsType) ||
            inv.Arguments.Length != 1)
        {
            return false;
        }

        if (!isCharArray)
        {
            return TryGetDirectSymbol(inv.Arguments[0].Value, out ISymbol? wipedSymbol) &&
                   SymbolEqualityComparer.Default.Equals(wipedSymbol, targetSymbol);
        }

        // For char[], require MemoryMarshal.AsBytes(array.AsSpan()) or MemoryMarshal.AsBytes<char>(array)
        // over the full array (never a sliced span).
        IOperation zeroArg = inv.Arguments[0].Value;
        while (zeroArg is IConversionOperation { IsImplicit: true } conv)
            zeroArg = conv.Operand;

        if (zeroArg is not IInvocationOperation asBytesInv ||
            !asBytesInv.TargetMethod.IsStatic ||
            !string.Equals(asBytesInv.TargetMethod.Name, "AsBytes", StringComparison.Ordinal) ||
            memoryMarshalType is null ||
            !SymbolEqualityComparer.Default.Equals(asBytesInv.TargetMethod.ContainingType, memoryMarshalType) ||
            asBytesInv.Arguments.Length != 1)
        {
            return false;
        }

        IOperation spanArg = asBytesInv.Arguments[0].Value;
        while (spanArg is IConversionOperation { IsImplicit: true } spanConv)
            spanArg = spanConv.Operand;

        if (TryGetDirectSymbol(spanArg, out ISymbol? directCharSymbol) &&
            SymbolEqualityComparer.Default.Equals(directCharSymbol, targetSymbol))
        {
            return true;
        }

        if (spanArg is IInvocationOperation asSpanInv &&
            asSpanInv.TargetMethod.IsStatic &&
            string.Equals(asSpanInv.TargetMethod.Name, "AsSpan", StringComparison.Ordinal) &&
            memoryExtensionsType is not null &&
            SymbolEqualityComparer.Default.Equals(asSpanInv.TargetMethod.ContainingType, memoryExtensionsType) &&
            asSpanInv.Arguments.Length == 1 &&
            TryGetDirectSymbol(asSpanInv.Arguments[0].Value, out ISymbol? spanCharSymbol) &&
            SymbolEqualityComparer.Default.Equals(spanCharSymbol, targetSymbol))
        {
            return true;
        }

        return false;
    }

    private static bool IsAllowedZeroMemoryGuard(IOperation condition, ISymbol targetSymbol)
    {
        if (IsArrayLengthPositive(condition, targetSymbol))
            return true;

        if (condition is IBinaryOperation { OperatorKind: BinaryOperatorKind.ConditionalAnd } andOp &&
            IsZeroBuffersOnDisposeParameter(andOp.LeftOperand) &&
            IsArrayLengthPositive(andOp.RightOperand, targetSymbol))
        {
            return true;
        }

        return false;
    }

    private static bool IsZeroBuffersOnDisposeParameter(IOperation op) =>
        TryGetDirectSymbol(op, out ISymbol? sym) &&
        sym is IParameterSymbol { Type.SpecialType: SpecialType.System_Boolean, Name: "zeroBuffersOnDispose" };

    private static bool IsArrayLengthPositive(IOperation op, ISymbol targetSymbol)
    {
        if (op is not IBinaryOperation { OperatorKind: BinaryOperatorKind.GreaterThan } gt)
            return false;

        if (gt.RightOperand.ConstantValue is not { HasValue: true, Value: 0 })
            return false;

        if (gt.LeftOperand is IPropertyReferenceOperation { Property.Name: "Length", Instance: { } instance })
        {
            return TryGetDirectSymbol(instance, out ISymbol? instSym) &&
                   SymbolEqualityComparer.Default.Equals(instSym, targetSymbol);
        }

        return false;
    }

    private static bool TryGetDirectSymbol(IOperation operation, out ISymbol? symbol)
    {
        IOperation current = operation;
        while (current is IConversionOperation { IsImplicit: true } conv)
        {
            current = conv.Operand;
        }

        switch (current)
        {
            case IParameterReferenceOperation paramRef:
                symbol = paramRef.Parameter;
                return true;
            case ILocalReferenceOperation localRef:
                symbol = localRef.Local;
                return true;
            default:
                symbol = null;
                return false;
        }
    }

    private static IArgumentOperation? FindArgumentByOrdinal(IInvocationOperation invocation, int ordinal)
    {
        foreach (IArgumentOperation arg in invocation.Arguments)
        {
            if (arg.Parameter is { Ordinal: int paramOrdinal } && paramOrdinal == ordinal)
                return arg;
        }

        return null;
    }

    private static void AnalyzeObjectCreation(
        OperationAnalysisContext context,
        INamedTypeSymbol? regexType,
        INamedTypeSymbol? timeSpanType)
    {
        var creation = (IObjectCreationOperation)context.Operation;
        IMethodSymbol? ctor = creation.Constructor;
        if (ctor is null)
            return;

        CheckZeroBuffersOnDispose(context, ctor, creation.Arguments);

        if (regexType is not null &&
            timeSpanType is not null &&
            SymbolEqualityComparer.Default.Equals(creation.Type, regexType) &&
            !HasTimeSpanParameter(ctor, timeSpanType))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_regexMustSpecifyTimeoutRule,
                creation.Syntax.GetLocation(),
                ctor.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat)));
        }
    }

    private static void CheckZeroBuffersOnDispose(
        OperationAnalysisContext context,
        IMethodSymbol target,
        ImmutableArray<IArgumentOperation> arguments)
    {
        foreach (IArgumentOperation arg in arguments)
        {
            if (arg.ArgumentKind == ArgumentKind.DefaultValue || arg.Parameter is not { } param)
                continue;

            if (param.Type.SpecialType == SpecialType.System_Boolean &&
                string.Equals(param.Name, "zeroBuffersOnDispose", StringComparison.Ordinal) &&
                IsConstantFalse(arg.Value))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_zeroBuffersOnDisposeMustNotBeFalseRule,
                    arg.Syntax.GetLocation(),
                    target.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat)));
            }
        }
    }

    private static bool IsStaticRegexMatchingMethod(string name) =>
        name is "IsMatch" or "Match" or "Matches" or "Replace" or "Split";

    private static bool HasTimeSpanParameter(IMethodSymbol method, INamedTypeSymbol timeSpanType)
    {
        foreach (IParameterSymbol param in method.Parameters)
        {
            if (SymbolEqualityComparer.Default.Equals(param.Type, timeSpanType))
                return true;
        }

        return false;
    }

    private static bool DerivesFromOpenGeneric(INamedTypeSymbol? type, INamedTypeSymbol openGenericBase)
    {
        for (INamedTypeSymbol? current = type; current is not null; current = current.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(current.OriginalDefinition, openGenericBase))
                return true;
        }

        return false;
    }

    private static bool IsConstantFalse(IOperation operation)
    {
        if (operation.ConstantValue is { HasValue: true, Value: bool topConst })
            return !topConst;

        IOperation current = operation;
        while (current is IConversionOperation { OperatorMethod: null } conversion)
        {
            current = conversion.Operand;
        }

        if (current is IDefaultValueOperation { Type.SpecialType: SpecialType.System_Boolean })
            return true;

        if (current is IObjectCreationOperation { Type.SpecialType: SpecialType.System_Boolean, Arguments.IsEmpty: true })
            return true;

        Optional<object?> constant = current.ConstantValue;
        return constant.HasValue && constant.Value is false;
    }

    private static void AnalyzePooledDisposables(
        OperationBlockAnalysisContext context,
        ImmutableArray<INamedTypeSymbol> trackedTypes)
    {
        var createdLocals = new Dictionary<ILocalSymbol, (Location Location, ITypeSymbol Type)>(SymbolEqualityComparer.Default);
        var handledLocals = new HashSet<ILocalSymbol>(SymbolEqualityComparer.Default);

        foreach (IOperation block in context.OperationBlocks)
        {
            WalkOperation(block, insideFinally: false, enclosingCallbackSymbol: null, context, trackedTypes, createdLocals, handledLocals);
        }

        foreach (KeyValuePair<ILocalSymbol, (Location Location, ITypeSymbol Type)> entry in createdLocals)
        {
            if (!handledLocals.Contains(entry.Key))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    s_pooledDisposableMustBeDisposedRule,
                    entry.Value.Location,
                    entry.Value.Type.Name));
            }
        }
    }

    private static void WalkOperation(
        IOperation operation,
        bool insideFinally,
        IMethodSymbol? enclosingCallbackSymbol,
        OperationBlockAnalysisContext context,
        ImmutableArray<INamedTypeSymbol> trackedTypes,
        Dictionary<ILocalSymbol, (Location Location, ITypeSymbol Type)> createdLocals,
        HashSet<ILocalSymbol> handledLocals)
    {
        switch (operation)
        {
            case IUsingDeclarationOperation usingDecl:
                foreach (IVariableDeclaratorOperation declarator in usingDecl.DeclarationGroup.Declarations.SelectMany(static d => d.Declarators))
                {
                    handledLocals.Add(declarator.Symbol);
                }
                break;

            case IUsingOperation usingOp:
                if (usingOp.Resources is IVariableDeclarationGroupOperation group)
                {
                    foreach (IVariableDeclaratorOperation declarator in group.Declarations.SelectMany(static d => d.Declarators))
                    {
                        handledLocals.Add(declarator.Symbol);
                    }
                }
                else if (usingOp.Resources is not null && TryExtractUsingResourceLocal(usingOp.Resources, out ILocalSymbol? usedLocal))
                {
                    handledLocals.Add(usedLocal!);
                }
                break;

            case IVariableDeclaratorOperation declarator:
                if (declarator.Initializer?.Value is { } initVal &&
                    IsTrackedPooledCreation(initVal, trackedTypes, out ITypeSymbol? createdType) &&
                    !createdLocals.ContainsKey(declarator.Symbol))
                {
                    createdLocals[declarator.Symbol] = (initVal.Syntax.GetLocation(), createdType!);
                }
                break;

            case ISimpleAssignmentOperation assignment:
                if (TryExtractLocalSymbol(assignment.Target, out ILocalSymbol? targetLocal) &&
                    IsTrackedPooledCreation(assignment.Value, trackedTypes, out ITypeSymbol? assignedType))
                {
                    if (!createdLocals.ContainsKey(targetLocal!))
                        createdLocals[targetLocal!] = (assignment.Value.Syntax.GetLocation(), assignedType!);
                }
                else if (TryExtractLocalSymbol(assignment.Value, out ILocalSymbol? escapingLocal) &&
                         IsOwnershipTransferTarget(assignment.Target))
                {
                    handledLocals.Add(escapingLocal!);
                }
                break;

            case IReturnOperation returnOp:
                if (returnOp.ReturnedValue is not null && TryExtractLocalSymbol(returnOp.ReturnedValue, out ILocalSymbol? returnedLocal))
                {
                    handledLocals.Add(returnedLocal!);
                }
                break;

            case IInvocationOperation invocation:
                if (IsDisposalMethodName(invocation.TargetMethod.Name) &&
                    invocation.Instance is not null &&
                    TryExtractDisposedLocal(invocation.Instance, out ILocalSymbol? disposedLocal) &&
                    (insideFinally ||
                     (enclosingCallbackSymbol is not null &&
                      !SymbolEqualityComparer.Default.Equals(disposedLocal!.ContainingSymbol, enclosingCallbackSymbol))))
                {
                    handledLocals.Add(disposedLocal!);
                }

                if (IsOwnershipTransferringStreamView(invocation) &&
                    invocation.Instance is not null &&
                    TryExtractLocalSymbol(invocation.Instance, out ILocalSymbol? transferredLocal))
                {
                    handledLocals.Add(transferredLocal!);
                }

                foreach (IArgumentOperation arg in invocation.Arguments)
                {
                    if (arg.Parameter is { RefKind: RefKind.Out or RefKind.Ref } &&
                        TryExtractLocalSymbol(arg.Value, out ILocalSymbol? refLocal))
                    {
                        handledLocals.Add(refLocal!);
                    }
                }
                break;

            case IAnonymousFunctionOperation anonFunc:
                WalkOperation(anonFunc.Body, insideFinally: false, enclosingCallbackSymbol: anonFunc.Symbol, context, trackedTypes, createdLocals, handledLocals);
                return;

            case IExpressionStatementOperation exprStmt:
                if (IsTrackedPooledCreation(exprStmt.Operation, trackedTypes, out ITypeSymbol? discardedType))
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        s_pooledDisposableMustBeDisposedRule,
                        exprStmt.Operation.Syntax.GetLocation(),
                        discardedType!.Name));
                }
                break;

            case ITryOperation tryOp:
                WalkOperation(tryOp.Body, insideFinally, enclosingCallbackSymbol, context, trackedTypes, createdLocals, handledLocals);
                foreach (ICatchClauseOperation catchClause in tryOp.Catches)
                    WalkOperation(catchClause, insideFinally, enclosingCallbackSymbol, context, trackedTypes, createdLocals, handledLocals);
                if (tryOp.Finally is not null)
                    WalkOperation(tryOp.Finally, insideFinally: true, enclosingCallbackSymbol, context, trackedTypes, createdLocals, handledLocals);
                return;
        }

        foreach (IOperation child in operation.ChildOperations)
        {
            WalkOperation(child, insideFinally, enclosingCallbackSymbol, context, trackedTypes, createdLocals, handledLocals);
        }
    }

    private static bool IsTrackedPooledCreation(
        IOperation value,
        ImmutableArray<INamedTypeSymbol> trackedTypes,
        out ITypeSymbol? createdType)
    {
        IOperation unwrapped = UnwrapConversions(value);
        if (unwrapped is IObjectCreationOperation creation && IsTrackedType(creation.Type, trackedTypes))
        {
            createdType = creation.Type;
            return true;
        }

        if (unwrapped is IInvocationOperation inv &&
            inv.TargetMethod.IsStatic &&
            IsTrackedType(inv.Type, trackedTypes) &&
            SymbolEqualityComparer.Default.Equals(inv.TargetMethod.ContainingType, inv.Type))
        {
            createdType = inv.Type;
            return true;
        }

        createdType = null;
        return false;
    }

    private static bool IsTrackedType(ITypeSymbol? type, ImmutableArray<INamedTypeSymbol> trackedTypes)
    {
        if (type is not INamedTypeSymbol named)
            return false;

        foreach (INamedTypeSymbol tracked in trackedTypes)
        {
            if (SymbolEqualityComparer.Default.Equals(named, tracked))
                return true;
        }

        return false;
    }

    private static bool IsDisposalMethodName(string name) =>
        name is "Dispose" or "DisposeAsync" or "Close" or "AbortAndDispose";

    private static bool IsOwnershipTransferTarget(IOperation target) =>
        target is IFieldReferenceOperation
            or IPropertyReferenceOperation
            or IArrayElementReferenceOperation
            or IParameterReferenceOperation;

    private static bool TryExtractDisposedLocal(IOperation instance, out ILocalSymbol? local)
    {
        IOperation current = UnwrapConversions(instance);
        if (current is IConditionalAccessInstanceOperation condInstance &&
            condInstance.Parent is IConditionalAccessOperation condAccess)
        {
            return TryExtractLocalSymbol(condAccess.Operation, out local);
        }

        // In Roslyn IOperation trees, `x?.Dispose()` sets `invocation.Instance` to an
        // IConditionalAccessInstanceOperation whose enclosing ancestor is IConditionalAccessOperation.
        for (IOperation? ancestor = current.Parent; ancestor is not null; ancestor = ancestor.Parent)
        {
            if (current is IConditionalAccessInstanceOperation && ancestor is IConditionalAccessOperation outerCond)
                return TryExtractLocalSymbol(outerCond.Operation, out local);
        }

        return TryExtractLocalSymbol(current, out local);
    }

    private static bool TryExtractUsingResourceLocal(IOperation operation, out ILocalSymbol? local)
    {
        IOperation current = UnwrapConversions(operation);
        if (current is IInvocationOperation inv &&
            string.Equals(inv.TargetMethod.Name, "ConfigureAwait", StringComparison.Ordinal))
        {
            if (inv.Instance is not null)
                return TryExtractLocalSymbol(inv.Instance, out local);
            if (inv.Arguments.Length >= 1)
                return TryExtractLocalSymbol(inv.Arguments[0].Value, out local);
        }

        return TryExtractLocalSymbol(current, out local);
    }

    private static bool IsOwnershipTransferringStreamView(IInvocationOperation invocation)
    {
        if (invocation.TargetMethod.Name is not ("AsReadStream" or "AsWriteStream"))
            return false;

        foreach (IArgumentOperation arg in invocation.Arguments)
        {
            if (arg.Parameter is { Name: "leaveOpen", Type.SpecialType: SpecialType.System_Boolean } &&
                arg.ArgumentKind != ArgumentKind.DefaultValue &&
                IsConstantFalse(arg.Value))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryExtractLocalSymbol(IOperation operation, out ILocalSymbol? local)
    {
        IOperation current = UnwrapConversions(operation);
        if (current is ILocalReferenceOperation localRef)
        {
            local = localRef.Local;
            return true;
        }

        local = null;
        return false;
    }

    private static IOperation UnwrapConversions(IOperation operation)
    {
        IOperation current = operation;
        while (current is IConversionOperation conv)
            current = conv.Operand;
        return current;
    }
}
