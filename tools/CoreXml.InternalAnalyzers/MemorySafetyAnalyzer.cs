using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace CoreXml.InternalAnalyzers;

/// <summary>
/// Repo-internal compile-time Roslyn analyzer enforcing CoreXml production library memory-safety invariants:
/// <list type="bullet">
///   <item><c>CXMS001</c>: Every <c>ArrayPool&lt;T&gt;.Return</c> call in <c>src/</c> must explicitly pass <c>clearArray: true</c> (or a non-constant configurable zeroing option), except the sole audited <c>CoreXml.Internal.ZeroingArrayPool</c> helper in assembly <c>CoreXml</c> which wipes <see cref="byte"/> or <see cref="char"/> arrays via <c>CryptographicOperations.ZeroMemory</c> immediately before returning them with <c>clearArray: false</c>.</item>
///   <item><c>CXMS002</c>: <c>stackalloc</c> expressions are forbidden in <c>src/</c>; use <c>StackBufferN&lt;T&gt;</c> inline-array <c>ref struct</c> buffers instead.</item>
///   <item><c>CXMS003</c>: Arguments to <c>bool zeroBuffersOnDispose</c> parameters in <c>src/</c> must not be constant <c>false</c>.</item>
///   <item><c>CXMS004</c>: <c>Regex</c> constructors and static <c>Regex</c> matching methods in <c>src/</c> must specify an explicit <c>TimeSpan</c> match timeout.</item>
/// </list>
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class MemorySafetyAnalyzer : DiagnosticAnalyzer
{
    public const string ArrayPoolReturnMustClearId = "CXMS001";
    public const string ForbiddenStackAllocId = "CXMS002";
    public const string ZeroBuffersOnDisposeMustNotBeFalseId = "CXMS003";
    public const string RegexMustSpecifyTimeoutId = "CXMS004";

    private const string SecurityCategory = "CoreXml.Security";

    private static readonly DiagnosticDescriptor s_arrayPoolReturnMustClearRule = new(
        ArrayPoolReturnMustClearId,
        "ArrayPool.Return must explicitly clear returned arrays",
        "'{0}' must explicitly pass 'clearArray: true' (or a default-true zeroing option) to prevent sensitive data residue in ArrayPool",
        SecurityCategory,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "Production libraries under src/ must not return arrays to ArrayPool<T> with omitted or constant-false clearArray, except CoreXml.Internal.ZeroingArrayPool in CoreXml after calling CryptographicOperations.ZeroMemory on the full byte[] or char[].");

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

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(
            s_arrayPoolReturnMustClearRule,
            s_forbiddenStackAllocRule,
            s_zeroBuffersOnDisposeMustNotBeFalseRule,
            s_regexMustSpecifyTimeoutRule);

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
            target.Parameters[0].Type is not IArrayTypeSymbol ||
            target.Parameters[1].Type.SpecialType != SpecialType.System_Boolean)
            return;

        IArgumentOperation? clearArg = FindArgumentByOrdinal(invocation, 1);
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
            if (IsAuditedZeroingArrayPoolReturn(context, invocation, target, cryptoOpsType, memoryMarshalType, memoryExtensionsType))
                return;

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
}
