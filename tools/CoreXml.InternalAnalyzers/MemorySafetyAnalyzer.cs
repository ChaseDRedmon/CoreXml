using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace CoreXml.InternalAnalyzers;

/// <summary>
/// Repo-internal compile-time Roslyn analyzer enforcing CoreXml production library memory-safety invariants:
/// <list type="bullet">
///   <item><c>CXMS001</c>: <c>ArrayPool&lt;byte&gt;.Return</c> and <c>ArrayPool&lt;char&gt;.Return</c> in <c>src/</c> must go through <c>CoreXml.XmlZeroingArrayPool.Return</c> (the sole audited helper in assembly <c>CoreXml</c> which wipes full <see cref="byte"/>/<see cref="char"/> arrays via <c>CryptographicOperations.ZeroMemory</c> immediately before returning them with <c>clearArray: false</c>); other <c>ArrayPool&lt;T&gt;.Return</c> calls must explicitly pass <c>clearArray: true</c> (or a non-constant configurable zeroing option).</item>
///   <item><c>CXMS002</c>: <c>stackalloc</c> expressions are forbidden in <c>src/</c>; use <c>StackBufferN&lt;T&gt;</c> inline-array <c>ref struct</c> buffers instead.</item>
///   <item><c>CXMS003</c>: Arguments to <c>bool zeroBuffersOnDispose</c> parameters in <c>src/</c> must not be constant <c>false</c>.</item>
///   <item><c>CXMS004</c>: <c>Regex</c> constructors and static <c>Regex</c> matching methods in <c>src/</c> must specify an explicit <c>TimeSpan</c> match timeout.</item>
///   <item><c>CXMS005</c>: Locally created CoreXml pooled <see cref="IDisposable"/> wrappers in <c>src/</c> must be disposed (<c>using</c> / <c>await using</c> / <c>finally</c>) unless ownership escapes via return or field/out/ref assignment.</item>
///   <item><c>CXMS006</c>: Mutable array fields in <c>src/</c> must be copied to a local and cleared/swapped before calling <c>ZeroingArrayPool.Return</c> or <c>ArrayPool&lt;T&gt;.Return</c> (CWE-415 double-return prevention).</item>
///   <item><c>CXMS007</c>: <c>try</c> blocks touching ZIP/deflate streams or <c>CoreXml.Packaging.Zip</c> that catch <c>IOException</c> must also handle <c>InvalidDataException</c>.</item>
///   <item><c>CXMS008</c>: <c>Dispose</c>/<c>DisposeAsync</c> methods disposing multiple owned fields must isolate them with nested <c>try/finally</c>.</item>
///   <item><c>CXMS009</c>: Sequential live unguarded <c>ArrayPool&lt;T&gt;.Rent</c>/<c>MemoryPool&lt;T&gt;.Rent</c> calls in the same block must be guarded with <c>try/finally</c> or <c>using</c>.</item>
///   <item><c>CXMS010</c>: Caught exception <c>.Message</c> must not be interpolated or concatenated into thrown exception messages without a privacy-safe opt-out guard.</item>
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
    public const string PoolReturnMustClearFieldFirstId = "CXMS006";
    public const string CatchIoWithoutInvalidDataOnZipOrDeflateId = "CXMS007";
    public const string DisposeMustIsolateMultipleOwnedResourcesId = "CXMS008";
    public const string DualPooledRentalMustBeGuardedId = "CXMS009";
    public const string CatchMustNotInterpolateExceptionMessageInThrowId = "CXMS010";

    private const string SecurityCategory = "CoreXml.Security";

    private static readonly string[] s_trackedPooledDisposableMetadataNames =
    [
        "CoreXml.Utf8XmlStreamWriter",
        "CoreXml.Utf8XmlStreamWriter+Stage",
        "CoreXml.XmlPooledBufferWriter",
        "CoreXml.XmlZeroingMemoryPool",
        "CoreXml.XmlEncryptedSpillBuffer",
        "CoreXml.Utf8XmlStreamBuffer",
        "CoreXml.Utf8XmlWriter",
        "CoreXml.XmlStreamBufferWriter",
        "CoreXml.Internal.XmlEncryptedTempFile",
        "CoreXml.Internal.Utf8ByteArena",
        "CoreXml.Internal.Writer.CoreUtf8XmlWriter",
        "CoreXml.Mtom.XmlMultipartReader",
        "CoreXml.Mtom.XmlMultipartWriter",
    ];

    private static readonly DiagnosticDescriptor s_arrayPoolReturnMustClearRule = new(
        ArrayPoolReturnMustClearId,
        "ArrayPool.Return must use XmlZeroingArrayPool for byte[]/char[] or explicitly clear returned arrays",
        "'{0}' must use CoreXml.XmlZeroingArrayPool.Return for byte[]/char[] arrays or explicitly pass 'clearArray: true' for other array types to prevent sensitive data residue in ArrayPool",
        SecurityCategory,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "Production libraries under src/ must route byte[] and char[] pool returns through CoreXml.XmlZeroingArrayPool (which calls CryptographicOperations.ZeroMemory before Return(..., clearArray: false)) and must not return other ArrayPool<T> arrays with omitted or constant-false clearArray.");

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

    private static readonly DiagnosticDescriptor s_poolReturnMustClearFieldFirstRule = new(
        PoolReturnMustClearFieldFirstId,
        "Clear or swap mutable array fields before returning them to an ArrayPool",
        "Do not pass mutable field '{0}' directly to '{1}'; copy to a local and clear/swap the field first to prevent CWE-415 double-return",
        SecurityCategory,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "Passing a mutable field directly into ArrayPool.Return or ZeroingArrayPool.Return risks a double-return if an exception or re-entrant disposal occurs before the field is nulled or overwritten.");

    private static readonly DiagnosticDescriptor s_catchIoWithoutInvalidDataRule = new(
        CatchIoWithoutInvalidDataOnZipOrDeflateId,
        "Catch InvalidDataException alongside IOException around ZIP or deflate operations",
        "Catch clause handles IOException around ZIP/deflate operations without also handling InvalidDataException",
        SecurityCategory,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "In .NET, System.IO.InvalidDataException derives from SystemException rather than IOException; catching only IOException around ZIP or deflate streams leaves corrupt-stream failures unhandled.");

    private static readonly DiagnosticDescriptor s_disposeMustIsolateResourcesRule = new(
        DisposeMustIsolateMultipleOwnedResourcesId,
        "Isolate disposal of multiple owned resources with try/finally",
        "Sequential disposal of '{0}' in '{1}' is not isolated from prior field disposal; wrap owned resource disposals in nested try/finally blocks",
        SecurityCategory,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "When Dispose or DisposeAsync sequentially disposes multiple owned fields without try/finally isolation, an exception from the first disposal skips releasing and zeroing subsequent resources.");

    private static readonly DiagnosticDescriptor s_dualPooledRentalMustBeGuardedRule = new(
        DualPooledRentalMustBeGuardedId,
        "Guard sequential pooled rentals with try/finally or using",
        "Sequential pooled rental '{0}' occurs in the same block as an earlier unguarded rental; protect the first rental with try/finally or using before renting again",
        SecurityCategory,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "If a second ArrayPool.Rent or MemoryPool.Rent throws OutOfMemoryException before entering a try/finally, the earlier rented buffer leaks undisposed.");

    private static readonly DiagnosticDescriptor s_catchMustNotInterpolateExMessageRule = new(
        CatchMustNotInterpolateExceptionMessageInThrowId,
        "Do not interpolate raw caught exception messages into thrown exceptions",
        "Do not interpolate '{0}.Message' directly into a thrown exception message in src/ without an explicit privacy-safe opt-out guard",
        SecurityCategory,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "Interpolating raw inner exception messages into re-wrapped public exceptions can leak untrusted wire payloads, file paths, or parser/crypto oracles.");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(
            s_arrayPoolReturnMustClearRule,
            s_forbiddenStackAllocRule,
            s_zeroBuffersOnDisposeMustNotBeFalseRule,
            s_regexMustSpecifyTimeoutRule,
            s_pooledDisposableMustBeDisposedRule,
            s_poolReturnMustClearFieldFirstRule,
            s_catchIoWithoutInvalidDataRule,
            s_disposeMustIsolateResourcesRule,
            s_dualPooledRentalMustBeGuardedRule,
            s_catchMustNotInterpolateExMessageRule);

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
            INamedTypeSymbol? memoryPoolType = startContext.Compilation.GetTypeByMetadataName("System.Buffers.MemoryPool`1");
            INamedTypeSymbol? publicZeroingArrayPoolType = startContext.Compilation.GetTypeByMetadataName("CoreXml.XmlZeroingArrayPool");
            INamedTypeSymbol? legacyZeroingArrayPoolType = startContext.Compilation.GetTypeByMetadataName("CoreXml.Internal.ZeroingArrayPool");
            INamedTypeSymbol? zeroingMemoryPoolType = startContext.Compilation.GetTypeByMetadataName("CoreXml.XmlZeroingMemoryPool");
            INamedTypeSymbol? cryptoOpsType = startContext.Compilation.GetTypeByMetadataName("System.Security.Cryptography.CryptographicOperations");
            INamedTypeSymbol? memoryMarshalType = startContext.Compilation.GetTypeByMetadataName("System.Runtime.InteropServices.MemoryMarshal");
            INamedTypeSymbol? memoryExtensionsType = startContext.Compilation.GetTypeByMetadataName("System.MemoryExtensions");
            INamedTypeSymbol? regexType = startContext.Compilation.GetTypeByMetadataName("System.Text.RegularExpressions.Regex");
            INamedTypeSymbol? timeSpanType = startContext.Compilation.GetTypeByMetadataName("System.TimeSpan");
            INamedTypeSymbol? ioExceptionType = startContext.Compilation.GetTypeByMetadataName("System.IO.IOException");
            INamedTypeSymbol? invalidDataExceptionType = startContext.Compilation.GetTypeByMetadataName("System.IO.InvalidDataException");
            INamedTypeSymbol? exceptionType = startContext.Compilation.GetTypeByMetadataName("System.Exception");

            startContext.RegisterOperationAction(
                operationContext => AnalyzeInvocation(operationContext, arrayPoolType, publicZeroingArrayPoolType, legacyZeroingArrayPoolType, cryptoOpsType, memoryMarshalType, memoryExtensionsType, regexType, timeSpanType),
                OperationKind.Invocation);

            startContext.RegisterOperationAction(
                operationContext => AnalyzeObjectCreation(operationContext, regexType, timeSpanType),
                OperationKind.ObjectCreation);

            if (ioExceptionType is not null && invalidDataExceptionType is not null && exceptionType is not null)
            {
                startContext.RegisterOperationAction(
                    operationContext => AnalyzeTryCatchForZipInvalidData(operationContext, ioExceptionType, invalidDataExceptionType, exceptionType),
                    OperationKind.Try);
            }

            if (exceptionType is not null)
            {
                startContext.RegisterOperationAction(
                    operationContext => AnalyzeThrowForInterpolatedExceptionMessage(operationContext, exceptionType),
                    OperationKind.Throw);
            }

            ImmutableArray<INamedTypeSymbol>.Builder trackedBuilder = ImmutableArray.CreateBuilder<INamedTypeSymbol>();
            foreach (string metadataName in s_trackedPooledDisposableMetadataNames)
            {
                if (startContext.Compilation.GetTypeByMetadataName(metadataName) is { } trackedType)
                    trackedBuilder.Add(trackedType);
            }

            ImmutableArray<INamedTypeSymbol> trackedTypes = trackedBuilder.ToImmutable();
            startContext.RegisterOperationBlockAction(
                blockContext =>
                {
                    if (trackedTypes.Length > 0 || zeroingMemoryPoolType is not null)
                        AnalyzePooledDisposables(blockContext, trackedTypes, zeroingMemoryPoolType);

                    AnalyzeDisposeIsolation(blockContext);

                    if (arrayPoolType is not null || memoryPoolType is not null)
                        AnalyzeDualPooledRentals(blockContext, arrayPoolType, memoryPoolType, publicZeroingArrayPoolType, legacyZeroingArrayPoolType);
                });
        });
    }

    private static void AnalyzeStackAlloc(SyntaxNodeAnalysisContext context)
    {
        context.ReportDiagnostic(Diagnostic.Create(s_forbiddenStackAllocRule, context.Node.GetLocation()));
    }

    private static void AnalyzeInvocation(
        OperationAnalysisContext context,
        INamedTypeSymbol? arrayPoolType,
        INamedTypeSymbol? publicZeroingArrayPoolType,
        INamedTypeSymbol? legacyZeroingArrayPoolType,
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
            string.Equals(target.Name, "Return", StringComparison.Ordinal) &&
            IsZeroingArrayPoolType(target.ContainingType, publicZeroingArrayPoolType, legacyZeroingArrayPoolType))
        {
            CheckPoolReturnNotDirectMutableField(context, invocation, target);
        }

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

        CheckPoolReturnNotDirectMutableField(context, invocation, target);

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

        if (context.ContainingSymbol is not IMethodSymbol { ContainingType: { Name: "XmlZeroingArrayPool", Arity: 0, ContainingType: null } containingType })
            return false;

        if (!string.Equals(containingType.ContainingNamespace?.ToDisplayString(), "CoreXml", StringComparison.Ordinal))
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
        ImmutableArray<INamedTypeSymbol> trackedTypes,
        INamedTypeSymbol? zeroingMemoryPoolType)
    {
        var createdLocals = new Dictionary<ILocalSymbol, (Location Location, ITypeSymbol Type)>(SymbolEqualityComparer.Default);
        var handledLocals = new HashSet<ILocalSymbol>(SymbolEqualityComparer.Default);

        foreach (IOperation block in context.OperationBlocks)
        {
            WalkOperation(block, insideFinally: false, enclosingCallbackSymbol: null, context, trackedTypes, zeroingMemoryPoolType, createdLocals, handledLocals);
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
        INamedTypeSymbol? zeroingMemoryPoolType,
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
                    IsTrackedPooledCreation(initVal, trackedTypes, zeroingMemoryPoolType, out ITypeSymbol? createdType) &&
                    !createdLocals.ContainsKey(declarator.Symbol))
                {
                    createdLocals[declarator.Symbol] = (initVal.Syntax.GetLocation(), createdType!);
                }
                break;

            case ISimpleAssignmentOperation assignment:
                if (TryExtractLocalSymbol(assignment.Target, out ILocalSymbol? targetLocal) &&
                    IsTrackedPooledCreation(assignment.Value, trackedTypes, zeroingMemoryPoolType, out ITypeSymbol? assignedType))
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
                WalkOperation(anonFunc.Body, insideFinally: false, enclosingCallbackSymbol: anonFunc.Symbol, context, trackedTypes, zeroingMemoryPoolType, createdLocals, handledLocals);
                return;

            case IExpressionStatementOperation exprStmt:
                if (IsTrackedPooledCreation(exprStmt.Operation, trackedTypes, zeroingMemoryPoolType, out ITypeSymbol? discardedType))
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        s_pooledDisposableMustBeDisposedRule,
                        exprStmt.Operation.Syntax.GetLocation(),
                        discardedType!.Name));
                }
                break;

            case ITryOperation tryOp:
                WalkOperation(tryOp.Body, insideFinally, enclosingCallbackSymbol, context, trackedTypes, zeroingMemoryPoolType, createdLocals, handledLocals);
                foreach (ICatchClauseOperation catchClause in tryOp.Catches)
                    WalkOperation(catchClause, insideFinally, enclosingCallbackSymbol, context, trackedTypes, zeroingMemoryPoolType, createdLocals, handledLocals);
                if (tryOp.Finally is not null)
                    WalkOperation(tryOp.Finally, insideFinally: true, enclosingCallbackSymbol, context, trackedTypes, zeroingMemoryPoolType, createdLocals, handledLocals);
                return;
        }

        foreach (IOperation child in operation.ChildOperations)
        {
            WalkOperation(child, insideFinally, enclosingCallbackSymbol, context, trackedTypes, zeroingMemoryPoolType, createdLocals, handledLocals);
        }
    }

    private static bool IsTrackedPooledCreation(
        IOperation value,
        ImmutableArray<INamedTypeSymbol> trackedTypes,
        INamedTypeSymbol? zeroingMemoryPoolType,
        out ITypeSymbol? createdType)
    {
        IOperation unwrapped = UnwrapConversions(value);
        if (unwrapped is IObjectCreationOperation creation && IsTrackedType(creation.Type, trackedTypes))
        {
            createdType = creation.Type;
            return true;
        }

        if (unwrapped is IInvocationOperation inv)
        {
            if (inv.TargetMethod.IsStatic && IsTrackedType(inv.Type, trackedTypes))
            {
                if (SymbolEqualityComparer.Default.Equals(inv.TargetMethod.ContainingType, inv.Type) ||
                    IsTrackedFactoryMethodName(inv.TargetMethod.Name))
                {
                    createdType = inv.Type;
                    return true;
                }
            }

            if (!inv.TargetMethod.IsStatic &&
                zeroingMemoryPoolType is not null &&
                string.Equals(inv.TargetMethod.Name, "Rent", StringComparison.Ordinal) &&
                SymbolEqualityComparer.Default.Equals(inv.TargetMethod.ContainingType, zeroingMemoryPoolType) &&
                inv.Type is not null)
            {
                createdType = inv.Type;
                return true;
            }
        }

        createdType = null;
        return false;
    }

    private static bool IsTrackedFactoryMethodName(string name) =>
        name.StartsWith("Create", StringComparison.Ordinal) ||
        name.StartsWith("Rent", StringComparison.Ordinal) ||
        name.StartsWith("Open", StringComparison.Ordinal) ||
        name.StartsWith("Begin", StringComparison.Ordinal) ||
        name.StartsWith("Allocate", StringComparison.Ordinal);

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

    // --- CXMS006: CWE-415 guard (no direct mutable field passed into pool Return) ---

    private static void CheckPoolReturnNotDirectMutableField(
        OperationAnalysisContext context,
        IInvocationOperation invocation,
        IMethodSymbol target)
    {
        IArgumentOperation? arrayArg = FindArgumentByOrdinal(invocation, 0);
        if (arrayArg is null)
            return;

        IOperation unwrapped = UnwrapConversions(arrayArg.Value);
        if (unwrapped is IFieldReferenceOperation { Field: { IsReadOnly: false, IsConst: false } field })
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_poolReturnMustClearFieldFirstRule,
                arrayArg.Syntax.GetLocation(),
                field.Name,
                target.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat)));
        }
    }

    // --- CXMS007: .NET InvalidDataException blind spot around ZIP / Deflate ---

    private static void AnalyzeTryCatchForZipInvalidData(
        OperationAnalysisContext context,
        INamedTypeSymbol ioExceptionType,
        INamedTypeSymbol invalidDataExceptionType,
        INamedTypeSymbol exceptionType)
    {
        var tryOp = (ITryOperation)context.Operation;
        if (tryOp.Catches.IsEmpty)
            return;

        if (!BodyTouchesZipOrDeflate(tryOp.Body))
            return;

        bool handlesInvalidData = false;
        ICatchClauseOperation? ioCatchWithoutInvalidData = null;

        foreach (ICatchClauseOperation catchClause in tryOp.Catches)
        {
            ITypeSymbol? caughtType = catchClause.ExceptionType;
            if (caughtType is null)
            {
                // catch { ... } handles everything including InvalidDataException.
                handlesInvalidData = true;
                continue;
            }

            if (catchClause.Filter is null)
            {
                if (SymbolEqualityComparer.Default.Equals(caughtType, exceptionType) ||
                    DerivesFromType(invalidDataExceptionType, caughtType))
                {
                    handlesInvalidData = true;
                }
                else if (SymbolEqualityComparer.Default.Equals(caughtType, ioExceptionType))
                {
                    ioCatchWithoutInvalidData ??= catchClause;
                }
            }
            else
            {
                bool filterMentionsInvalidData = FilterChecksType(catchClause.Filter, invalidDataExceptionType);
                bool filterMentionsIo = FilterChecksType(catchClause.Filter, ioExceptionType);
                if (filterMentionsInvalidData)
                    handlesInvalidData = true;
                else if (filterMentionsIo || SymbolEqualityComparer.Default.Equals(caughtType, ioExceptionType))
                    ioCatchWithoutInvalidData ??= catchClause;
            }
        }

        if (ioCatchWithoutInvalidData is not null && !handlesInvalidData)
        {
            context.ReportDiagnostic(Diagnostic.Create(
                s_catchIoWithoutInvalidDataRule,
                ioCatchWithoutInvalidData.Syntax.GetLocation()));
        }
    }

    private static bool BodyTouchesZipOrDeflate(IOperation root)
    {
        foreach (IOperation op in root.DescendantsAndSelf())
        {
            ITypeSymbol? type = op switch
            {
                IInvocationOperation inv => inv.TargetMethod.ContainingType,
                IObjectCreationOperation obj => obj.Type,
                IPropertyReferenceOperation prop => prop.Property.ContainingType,
                _ => null,
            };

            if (type is INamedTypeSymbol named && IsZipOrDeflateType(named))
                return true;
        }

        return false;
    }

    private static bool IsZipOrDeflateType(INamedTypeSymbol type)
    {
        string ns = type.ContainingNamespace?.ToDisplayString() ?? string.Empty;
        if (string.Equals(ns, "System.IO.Compression", StringComparison.Ordinal))
        {
            return type.Name is "ZipArchive" or "ZipArchiveEntry" or "DeflateStream" or "GZipStream" or "BrotliStream" or "ZLibStream";
        }

        if (string.Equals(ns, "CoreXml.Packaging.Zip", StringComparison.Ordinal))
        {
            return !type.Name.EndsWith("Limits", StringComparison.Ordinal) &&
                   !type.Name.EndsWith("Options", StringComparison.Ordinal) &&
                   !type.Name.EndsWith("Exception", StringComparison.Ordinal);
        }

        return false;
    }

    private static bool DerivesFromType(ITypeSymbol candidate, ITypeSymbol baseType)
    {
        for (ITypeSymbol? cur = candidate; cur is not null; cur = cur.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(cur, baseType))
                return true;
        }

        return false;
    }

    private static bool FilterChecksType(IOperation filter, INamedTypeSymbol targetType)
    {
        foreach (IOperation op in filter.DescendantsAndSelf())
        {
            if (op is IIsTypeOperation isType && SymbolEqualityComparer.Default.Equals(isType.TypeOperand, targetType))
                return true;
            if (op is ITypePatternOperation typePat && SymbolEqualityComparer.Default.Equals(typePat.MatchedType, targetType))
                return true;
            if (op is IDeclarationPatternOperation declPat && SymbolEqualityComparer.Default.Equals(declPat.MatchedType, targetType))
                return true;
        }

        return false;
    }

    // --- CXMS008: Unisolated multi-resource Dispose / DisposeAsync ---

    private static void AnalyzeDisposeIsolation(OperationBlockAnalysisContext context)
    {
        if (context.OwningSymbol is not IMethodSymbol method ||
            method.Name is not ("Dispose" or "DisposeAsync"))
        {
            return;
        }

        var fieldAliases = new Dictionary<ILocalSymbol, IFieldSymbol>(SymbolEqualityComparer.Default);
        foreach (IOperation root in context.OperationBlocks)
        {
            CollectFieldAliases(root, fieldAliases);
            WalkBlocksForDisposeIsolation(root, method.Name, fieldAliases, context);
        }
    }

    private static void CollectFieldAliases(IOperation op, Dictionary<ILocalSymbol, IFieldSymbol> fieldAliases)
    {
        switch (op)
        {
            case IVariableDeclaratorOperation decl when decl.Initializer?.Value is { } initVal:
                if (TryExtractSourceField(initVal, fieldAliases, out IFieldSymbol? srcField) && srcField is not null)
                    fieldAliases[decl.Symbol] = srcField;
                break;

            case ISimpleAssignmentOperation assign when UnwrapConversions(assign.Target) is ILocalReferenceOperation localRef:
                if (TryExtractSourceField(assign.Value, fieldAliases, out IFieldSymbol? assignField) && assignField is not null)
                    fieldAliases[localRef.Local] = assignField;
                break;

            case IIsPatternOperation isPat:
                if (TryExtractSourceField(isPat.Value, fieldAliases, out IFieldSymbol? patField) && patField is not null)
                    RegisterPatternDeclaredLocals(isPat.Pattern, patField, fieldAliases);
                break;
        }

        foreach (IOperation child in op.ChildOperations)
        {
            if (child is IAnonymousFunctionOperation)
                continue;
            CollectFieldAliases(child, fieldAliases);
        }
    }

    private static void RegisterPatternDeclaredLocals(
        IPatternOperation pattern,
        IFieldSymbol sourceField,
        Dictionary<ILocalSymbol, IFieldSymbol> fieldAliases)
    {
        if (pattern is IDeclarationPatternOperation { DeclaredSymbol: ILocalSymbol declLocal })
            fieldAliases[declLocal] = sourceField;
        else if (pattern is IRecursivePatternOperation { DeclaredSymbol: ILocalSymbol recLocal })
            fieldAliases[recLocal] = sourceField;
    }

    private static bool TryExtractSourceField(
        IOperation expr,
        Dictionary<ILocalSymbol, IFieldSymbol> fieldAliases,
        out IFieldSymbol? field)
    {
        IOperation unwrapped = UnwrapConversions(expr);
        if (unwrapped is IFieldReferenceOperation fieldRef)
        {
            field = fieldRef.Field;
            return true;
        }

        if (unwrapped is ILocalReferenceOperation localRef && fieldAliases.TryGetValue(localRef.Local, out IFieldSymbol? aliased))
        {
            field = aliased;
            return true;
        }

        // Handle Interlocked.Exchange(ref _field, null)
        if (unwrapped is IInvocationOperation inv &&
            inv.TargetMethod.IsStatic &&
            string.Equals(inv.TargetMethod.Name, "Exchange", StringComparison.Ordinal) &&
            string.Equals(inv.TargetMethod.ContainingType?.Name, "Interlocked", StringComparison.Ordinal) &&
            inv.Arguments.Length >= 1 &&
            UnwrapConversions(inv.Arguments[0].Value) is IFieldReferenceOperation interlockedField)
        {
            field = interlockedField.Field;
            return true;
        }

        field = null;
        return false;
    }

    private static void WalkBlocksForDisposeIsolation(
        IOperation op,
        string methodName,
        Dictionary<ILocalSymbol, IFieldSymbol> fieldAliases,
        OperationBlockAnalysisContext context)
    {
        if (op is IBlockOperation block)
        {
            var disposedFieldsInBlock = new HashSet<IFieldSymbol>(SymbolEqualityComparer.Default);
            foreach (IOperation stmt in block.Operations)
            {
                if (TryExtractDisposedFieldInStatement(stmt, fieldAliases, out IFieldSymbol? field, out Location? loc))
                {
                    if (disposedFieldsInBlock.Count > 0 && !disposedFieldsInBlock.Contains(field!))
                    {
                        context.ReportDiagnostic(Diagnostic.Create(
                            s_disposeMustIsolateResourcesRule,
                            loc!,
                            field!.Name,
                            methodName));
                    }
                    disposedFieldsInBlock.Add(field!);
                }
            }
        }

        foreach (IOperation child in op.ChildOperations)
        {
            if (child is IAnonymousFunctionOperation)
                continue;
            WalkBlocksForDisposeIsolation(child, methodName, fieldAliases, context);
        }
    }

    private static bool TryExtractDisposedFieldInStatement(
        IOperation statement,
        Dictionary<ILocalSymbol, IFieldSymbol> fieldAliases,
        out IFieldSymbol? field,
        out Location? location)
    {
        if (TryExtractDirectDisposedField(statement, fieldAliases, out field, out location))
            return true;

        // Unwrap null-guard conditionals like `if (_field is not null) { await _field.DisposeAsync(); _field = null; }`
        // or `if (localAlias is not null) await localAlias.DisposeAsync();` (without `else` and without `try/finally`).
        if (statement is IConditionalOperation { WhenFalse: null } cond &&
            IsNullGuardOnFieldOrAlias(cond.Condition, fieldAliases))
        {
            if (TryExtractDirectDisposedField(cond.WhenTrue, fieldAliases, out field, out location))
                return true;

            if (cond.WhenTrue is IBlockOperation guardBlock)
            {
                foreach (IOperation innerStmt in guardBlock.Operations)
                {
                    if (innerStmt is ITryOperation)
                        break;
                    if (TryExtractDirectDisposedField(innerStmt, fieldAliases, out field, out location))
                        return true;
                }
            }
        }

        field = null;
        location = null;
        return false;
    }

    private static bool IsNullGuardOnFieldOrAlias(IOperation condition, Dictionary<ILocalSymbol, IFieldSymbol> fieldAliases)
    {
        IOperation current = UnwrapConversions(condition);

        if (current is IIsPatternOperation isPat &&
            TryExtractSourceField(isPat.Value, fieldAliases, out _))
        {
            return true;
        }

        if (current is IBinaryOperation { OperatorKind: BinaryOperatorKind.NotEquals } neq)
        {
            bool leftIsNull = neq.LeftOperand.ConstantValue is { HasValue: true, Value: null };
            bool rightIsNull = neq.RightOperand.ConstantValue is { HasValue: true, Value: null };
            if (rightIsNull && TryExtractSourceField(neq.LeftOperand, fieldAliases, out _))
                return true;
            if (leftIsNull && TryExtractSourceField(neq.RightOperand, fieldAliases, out _))
                return true;
        }

        return false;
    }

    private static bool TryExtractDirectDisposedField(
        IOperation statement,
        Dictionary<ILocalSymbol, IFieldSymbol> fieldAliases,
        out IFieldSymbol? field,
        out Location? location)
    {
        IOperation current = statement;
        if (current is IExpressionStatementOperation exprStmt)
            current = exprStmt.Operation;
        if (current is IAwaitOperation awaitOp)
            current = awaitOp.Operation;

        current = UnwrapConversions(current);

        // Unwrap ConfigureAwait(false)
        if (current is IInvocationOperation cfgInv &&
            string.Equals(cfgInv.TargetMethod.Name, "ConfigureAwait", StringComparison.Ordinal) &&
            cfgInv.Instance is not null)
        {
            current = UnwrapConversions(cfgInv.Instance);
        }

        // Handle _field?.Dispose() / _field?.DisposeAsync() / localAlias?.Dispose()
        if (current is IConditionalAccessOperation condAccess &&
            TryExtractFieldFromDisposeTarget(condAccess.WhenNotNull, out bool isDisposeCall) &&
            isDisposeCall &&
            TryExtractSourceField(condAccess.Operation, fieldAliases, out field) &&
            field is not null)
        {
            location = statement.Syntax.GetLocation();
            return true;
        }

        // Handle _field.Dispose() / _field.DisposeAsync() / localAlias.Dispose()
        if (current is IInvocationOperation inv &&
            inv.TargetMethod.Name is "Dispose" or "DisposeAsync" &&
            inv.Arguments.IsEmpty &&
            inv.Instance is not null &&
            TryExtractSourceField(inv.Instance, fieldAliases, out field) &&
            field is not null)
        {
            location = statement.Syntax.GetLocation();
            return true;
        }

        field = null;
        location = null;
        return false;
    }

    private static bool TryExtractFieldFromDisposeTarget(IOperation op, out bool isDisposeCall)
    {
        IOperation current = UnwrapConversions(op);
        if (current is IInvocationOperation cfgInv &&
            string.Equals(cfgInv.TargetMethod.Name, "ConfigureAwait", StringComparison.Ordinal) &&
            cfgInv.Instance is not null)
        {
            current = UnwrapConversions(cfgInv.Instance);
        }

        isDisposeCall = current is IInvocationOperation inv &&
                        inv.TargetMethod.Name is "Dispose" or "DisposeAsync" &&
                        inv.Arguments.IsEmpty &&
                        inv.Instance is IConditionalAccessInstanceOperation;
        return isDisposeCall;
    }

    // --- CXMS009: Unguarded sequential pooled rentals in same block ---

    private static bool IsZeroingArrayPoolType(
        INamedTypeSymbol? containingType,
        INamedTypeSymbol? publicZeroingArrayPoolType,
        INamedTypeSymbol? legacyZeroingArrayPoolType) =>
        containingType is not null &&
        ((publicZeroingArrayPoolType is not null && SymbolEqualityComparer.Default.Equals(containingType, publicZeroingArrayPoolType)) ||
         (legacyZeroingArrayPoolType is not null && SymbolEqualityComparer.Default.Equals(containingType, legacyZeroingArrayPoolType)));

    private static void AnalyzeDualPooledRentals(
        OperationBlockAnalysisContext context,
        INamedTypeSymbol? arrayPoolType,
        INamedTypeSymbol? memoryPoolType,
        INamedTypeSymbol? publicZeroingArrayPoolType,
        INamedTypeSymbol? legacyZeroingArrayPoolType)
    {
        if (context.OwningSymbol is IMethodSymbol { MethodKind: MethodKind.Constructor })
            return;

        foreach (IOperation root in context.OperationBlocks)
        {
            WalkBlocksForDualRentals(root, arrayPoolType, memoryPoolType, publicZeroingArrayPoolType, legacyZeroingArrayPoolType, context);
        }
    }

    private static void WalkBlocksForDualRentals(
        IOperation op,
        INamedTypeSymbol? arrayPoolType,
        INamedTypeSymbol? memoryPoolType,
        INamedTypeSymbol? publicZeroingArrayPoolType,
        INamedTypeSymbol? legacyZeroingArrayPoolType,
        OperationBlockAnalysisContext context)
    {
        if (op is IBlockOperation block)
        {
            var activeUnguarded = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
            bool hasAnonymousRental = false;

            foreach (IOperation stmt in block.Operations)
            {
                if (stmt is ITryOperation)
                {
                    activeUnguarded.Clear();
                    hasAnonymousRental = false;
                    continue;
                }

                if (stmt is IUsingDeclarationOperation or IUsingOperation)
                    continue;

                if (TryExtractReleasedRentalSymbol(stmt, arrayPoolType, publicZeroingArrayPoolType, legacyZeroingArrayPoolType, out ISymbol? releasedSymbol) &&
                    releasedSymbol is not null)
                {
                    activeUnguarded.Remove(releasedSymbol);
                    continue;
                }

                if (stmt is IVariableDeclarationGroupOperation group)
                {
                    foreach (IVariableDeclarationOperation decl in group.Declarations)
                    {
                        foreach (IVariableDeclaratorOperation declarator in decl.Declarators)
                        {
                            if (declarator.Initializer?.Value is { } initVal &&
                                TryMatchDirectPoolRent(initVal, arrayPoolType, memoryPoolType, out IInvocationOperation? rentInv))
                            {
                                if (activeUnguarded.Count > 0 || hasAnonymousRental)
                                {
                                    context.ReportDiagnostic(Diagnostic.Create(
                                        s_dualPooledRentalMustBeGuardedRule,
                                        rentInv!.Syntax.GetLocation(),
                                        rentInv.TargetMethod.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat)));
                                }
                                activeUnguarded.Add(declarator.Symbol);
                            }
                        }
                    }
                    continue;
                }

                if (stmt is IExpressionStatementOperation { Operation: ISimpleAssignmentOperation assign } &&
                    TryMatchDirectPoolRent(assign.Value, arrayPoolType, memoryPoolType, out IInvocationOperation? assignRentInv))
                {
                    if (activeUnguarded.Count > 0 || hasAnonymousRental)
                    {
                        context.ReportDiagnostic(Diagnostic.Create(
                            s_dualPooledRentalMustBeGuardedRule,
                            assignRentInv!.Syntax.GetLocation(),
                            assignRentInv.TargetMethod.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat)));
                    }

                    if (!IsGuardedByEnclosingTryFinally(block, assign.Target))
                    {
                        if (TryExtractDirectRentalTargetSymbol(assign.Target, out ISymbol? targetSym) && targetSym is not null)
                            activeUnguarded.Add(targetSym);
                        else
                            hasAnonymousRental = true;
                    }
                }
            }
        }

        foreach (IOperation child in op.ChildOperations)
        {
            if (child is IAnonymousFunctionOperation)
                continue;
            WalkBlocksForDualRentals(child, arrayPoolType, memoryPoolType, publicZeroingArrayPoolType, legacyZeroingArrayPoolType, context);
        }
    }

    private static bool TryMatchDirectPoolRent(
        IOperation valueOp,
        INamedTypeSymbol? arrayPoolType,
        INamedTypeSymbol? memoryPoolType,
        out IInvocationOperation? rentInv)
    {
        if (UnwrapConversions(valueOp) is IInvocationOperation inv &&
            !inv.TargetMethod.IsStatic &&
            string.Equals(inv.TargetMethod.Name, "Rent", StringComparison.Ordinal) &&
            ((arrayPoolType is not null && DerivesFromOpenGeneric(inv.TargetMethod.ContainingType, arrayPoolType)) ||
             (memoryPoolType is not null && DerivesFromOpenGeneric(inv.TargetMethod.ContainingType, memoryPoolType))))
        {
            rentInv = inv;
            return true;
        }

        rentInv = null;
        return false;
    }

    private static bool IsGuardedByEnclosingTryFinally(IBlockOperation block, IOperation assignTarget)
    {
        if (UnwrapConversions(assignTarget) is not ILocalReferenceOperation localRef)
            return false;

        // If the local is declared inside this block, an enclosing finally cannot see it.
        if (block.Locals.Contains(localRef.Local, SymbolEqualityComparer.Default))
            return false;

        for (IOperation? cur = block; cur is not null; cur = cur.Parent)
        {
            if (cur is ITryOperation { Finally: not null } tryOp && IsDescendantOf(block, tryOp.Body))
                return true;
            if (cur is IBlockOperation ancestorBlock &&
                ancestorBlock.Locals.Contains(localRef.Local, SymbolEqualityComparer.Default))
            {
                return false;
            }
        }

        return false;
    }

    private static bool IsDescendantOf(IOperation candidate, IOperation ancestor)
    {
        for (IOperation? cur = candidate; cur is not null; cur = cur.Parent)
        {
            if (ReferenceEquals(cur, ancestor))
                return true;
        }
        return false;
    }

    private static bool TryExtractDirectRentalTargetSymbol(IOperation target, out ISymbol? symbol)
    {
        IOperation unwrapped = UnwrapConversions(target);
        switch (unwrapped)
        {
            case ILocalReferenceOperation localRef:
                symbol = localRef.Local;
                return true;
            case IFieldReferenceOperation fieldRef:
                symbol = fieldRef.Field;
                return true;
            default:
                symbol = null;
                return false;
        }
    }

    private static bool TryExtractReleasedRentalSymbol(
        IOperation statement,
        INamedTypeSymbol? arrayPoolType,
        INamedTypeSymbol? publicZeroingArrayPoolType,
        INamedTypeSymbol? legacyZeroingArrayPoolType,
        out ISymbol? symbol)
    {
        IOperation current = statement;
        if (current is IExpressionStatementOperation exprStmt)
            current = exprStmt.Operation;
        if (current is IAwaitOperation awaitOp)
            current = awaitOp.Operation;

        current = UnwrapConversions(current);

        if (current is IInvocationOperation cfgInv &&
            string.Equals(cfgInv.TargetMethod.Name, "ConfigureAwait", StringComparison.Ordinal) &&
            cfgInv.Instance is not null)
        {
            current = UnwrapConversions(cfgInv.Instance);
        }

        // sym?.Dispose() / sym?.DisposeAsync()
        if (current is IConditionalAccessOperation condAccess &&
            TryExtractFieldFromDisposeTarget(condAccess.WhenNotNull, out bool isDispose) &&
            isDispose &&
            TryExtractDirectRentalTargetSymbol(condAccess.Operation, out symbol))
        {
            return true;
        }

        if (current is IInvocationOperation inv)
        {
            // sym.Dispose() / sym.DisposeAsync()
            if (inv.TargetMethod.Name is "Dispose" or "DisposeAsync" &&
                inv.Arguments.IsEmpty &&
                inv.Instance is not null &&
                TryExtractDirectRentalTargetSymbol(inv.Instance, out symbol))
            {
                return true;
            }

            // ArrayPool<T>.Return(sym, ...) or XmlZeroingArrayPool.Return(sym, ...) / ZeroingArrayPool.Return(sym, ...)
            if (string.Equals(inv.TargetMethod.Name, "Return", StringComparison.Ordinal))
            {
                bool isPoolReturn =
                    (inv.TargetMethod.IsStatic &&
                     IsZeroingArrayPoolType(inv.TargetMethod.ContainingType, publicZeroingArrayPoolType, legacyZeroingArrayPoolType)) ||
                    (!inv.TargetMethod.IsStatic &&
                     arrayPoolType is not null &&
                     DerivesFromOpenGeneric(inv.TargetMethod.ContainingType, arrayPoolType));

                if (isPoolReturn &&
                    FindArgumentByOrdinal(inv, 0) is { } arrayArg &&
                    TryExtractDirectRentalTargetSymbol(arrayArg.Value, out symbol))
                {
                    return true;
                }
            }
        }

        symbol = null;
        return false;
    }

    // --- CXMS010: Do not interpolate or concatenate caught exception .Message in throw ---

    private static void AnalyzeThrowForInterpolatedExceptionMessage(
        OperationAnalysisContext context,
        INamedTypeSymbol exceptionType)
    {
        var throwOp = (IThrowOperation)context.Operation;
        if (throwOp.Exception is null)
            return;

        if (IsInsidePrivacyOptOutBranch(throwOp))
            return;

        IOperation thrownExpr = UnwrapConversions(throwOp.Exception);
        if (thrownExpr is not IObjectCreationOperation creation)
            return;

        var reportedLocations = new HashSet<Location>();

        foreach (IArgumentOperation arg in creation.Arguments)
        {
            foreach (IOperation desc in arg.Value.DescendantsAndSelf())
            {
                if (desc is IInterpolatedStringOperation interp)
                {
                    foreach (IOperation part in interp.Parts)
                    {
                        if (part is IInterpolationOperation interpolation)
                            ReportExceptionMessageReferences(context, interpolation.Expression, exceptionType, reportedLocations);
                        else if (part is IInterpolatedStringAppendOperation append)
                            ReportExceptionMessageReferences(context, append.AppendCall, exceptionType, reportedLocations);
                    }
                }
                else if (desc is IBinaryOperation { OperatorKind: BinaryOperatorKind.Add, Type.SpecialType: SpecialType.System_String } concat)
                {
                    ReportExceptionMessageReferences(context, concat.LeftOperand, exceptionType, reportedLocations);
                    ReportExceptionMessageReferences(context, concat.RightOperand, exceptionType, reportedLocations);
                }
            }
        }
    }

    private static void ReportExceptionMessageReferences(
        OperationAnalysisContext context,
        IOperation expression,
        INamedTypeSymbol exceptionType,
        HashSet<Location> reportedLocations)
    {
        foreach (IOperation inner in expression.DescendantsAndSelf())
        {
            if (inner is IPropertyReferenceOperation { Property.Name: "Message", Instance: { } inst } &&
                inst.Type is not null &&
                DerivesFromType(inst.Type, exceptionType))
            {
                if (IsInsidePrivacyOptOutBranch(inner))
                    continue;

                Location loc = inner.Syntax.GetLocation();
                if (!reportedLocations.Add(loc))
                    continue;

                string varName = inst switch
                {
                    ILocalReferenceOperation l => l.Local.Name,
                    IParameterReferenceOperation p => p.Parameter.Name,
                    _ => "ex",
                };
                context.ReportDiagnostic(Diagnostic.Create(
                    s_catchMustNotInterpolateExMessageRule,
                    loc,
                    varName));
            }
        }
    }

    private static bool IsInsidePrivacyOptOutBranch(IOperation op)
    {
        for (IOperation? cur = op.Parent; cur is not null; cur = cur.Parent)
        {
            if (cur is IConditionalOperation cond &&
                cond.Condition.Syntax.ToString().IndexOf("PrivacySafe", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }
        }

        return false;
    }
}
