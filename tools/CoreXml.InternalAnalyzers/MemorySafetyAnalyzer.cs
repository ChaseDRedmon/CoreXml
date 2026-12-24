using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace CoreXml.InternalAnalyzers;

/// <summary>
/// Repo-internal compile-time Roslyn analyzer enforcing CoreXml production library memory-safety invariants:
/// <list type="bullet">
///   <item><c>CXMS001</c>: Every <c>ArrayPool&lt;T&gt;.Return</c> call in <c>src/</c> must explicitly pass <c>clearArray: true</c> (or a non-constant configurable zeroing option).</item>
///   <item><c>CXMS002</c>: <c>stackalloc</c> expressions are forbidden in <c>src/</c>; use <c>StackBufferN&lt;T&gt;</c> inline-array <c>ref struct</c> buffers instead.</item>
/// </list>
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class MemorySafetyAnalyzer : DiagnosticAnalyzer
{
    public const string ArrayPoolReturnMustClearId = "CXMS001";
    public const string ForbiddenStackAllocId = "CXMS002";

    private const string SecurityCategory = "CoreXml.Security";

    private static readonly DiagnosticDescriptor s_arrayPoolReturnMustClearRule = new(
        ArrayPoolReturnMustClearId,
        "ArrayPool.Return must explicitly clear returned arrays",
        "'{0}' must explicitly pass 'clearArray: true' (or a default-true zeroing option) to prevent sensitive data residue in ArrayPool",
        SecurityCategory,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "Production libraries under src/ must not return arrays to ArrayPool<T> with omitted or constant-false clearArray.");

    private static readonly DiagnosticDescriptor s_forbiddenStackAllocRule = new(
        ForbiddenStackAllocId,
        "Do not use stackalloc in CoreXml production libraries",
        "Do not use 'stackalloc' in src/; use a bounds-checked StackBufferN<T> inline-array ref struct instead",
        SecurityCategory,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "Production libraries under src/ use fixed-capacity [InlineArray] ref struct stack buffers (StackBufferN<T>) instead of stackalloc.");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(s_arrayPoolReturnMustClearRule, s_forbiddenStackAllocRule);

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
            if (arrayPoolType is not null)
            {
                startContext.RegisterOperationAction(
                    operationContext => AnalyzeInvocation(operationContext, arrayPoolType),
                    OperationKind.Invocation);
            }
        });
    }

    private static void AnalyzeStackAlloc(SyntaxNodeAnalysisContext context)
    {
        context.ReportDiagnostic(Diagnostic.Create(s_forbiddenStackAllocRule, context.Node.GetLocation()));
    }

    private static void AnalyzeInvocation(OperationAnalysisContext context, INamedTypeSymbol arrayPoolType)
    {
        var invocation = (IInvocationOperation)context.Operation;
        IMethodSymbol target = invocation.TargetMethod;

        if (target.IsStatic || !string.Equals(target.Name, "Return", StringComparison.Ordinal))
            return;

        if (!DerivesFromOpenGeneric(target.ContainingType, arrayPoolType))
            return;

        if (target.Parameters.Length != 2 ||
            target.Parameters[0].Type is not IArrayTypeSymbol ||
            target.Parameters[1].Type.SpecialType != SpecialType.System_Boolean)
            return;

        IArgumentOperation? clearArg = FindClearArrayArgument(invocation);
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

    private static bool DerivesFromOpenGeneric(INamedTypeSymbol? type, INamedTypeSymbol openGenericBase)
    {
        for (INamedTypeSymbol? current = type; current is not null; current = current.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(current.OriginalDefinition, openGenericBase))
                return true;
        }

        return false;
    }

    private static IArgumentOperation? FindClearArrayArgument(IInvocationOperation invocation)
    {
        foreach (IArgumentOperation arg in invocation.Arguments)
        {
            if (arg.Parameter is { Ordinal: 1 })
                return arg;
        }

        return null;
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
