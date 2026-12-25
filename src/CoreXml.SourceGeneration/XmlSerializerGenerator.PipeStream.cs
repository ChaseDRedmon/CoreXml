using System.Globalization;
using System.Text;
using Microsoft.CodeAnalysis;

namespace CoreXml.SourceGeneration;

public sealed partial class XmlSerializerGenerator
{
    private static bool CanEmitTrySerializeAsyncPipe(IAssemblySymbol coreAssembly) =>
        CoreAssemblyCache.Get(coreAssembly).GetCapability("CanEmitTrySerializeAsyncPipe", static asm =>
        {
            var core = CoreAssemblyCache.Get(asm);
            if (core.GetType("CoreXml.Internal.PipeStreamingHelper") is null)
                return false;
            var ctx = core.GetType("CoreXml.Serialization.XmlSerializerContext");
            if (ctx is not INamedTypeSymbol ctxType) return false;
            return ctxType.GetMembers("TrySerializeAsync").OfType<IMethodSymbol>().Any(m =>
                !m.IsStatic && m.DeclaredAccessibility == Accessibility.Public && m.IsVirtual &&
                m.ReturnType.SpecialType == SpecialType.System_Boolean &&
                m.Parameters.Length == 5);
        });

    private static bool IsPipeStreamableCollection(IAssemblySymbol coreAssembly, IModuleSymbol module, IPropertySymbol p) =>
        TryClassifyFastCollection(coreAssembly, module, p.Type, out _, out _);

    private static bool IsPipeByteArrayProperty(IAssemblySymbol coreAssembly, IPropertySymbol p) =>
        UnwrapNullable(coreAssembly, p.Type) is IArrayTypeSymbol arr && IsByteArray(arr);

    private static HashSet<INamedTypeSymbol> ComputeStreamableModels(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        List<INamedTypeSymbol> writeModels)
    {
        var writeSet = new HashSet<INamedTypeSymbol>(writeModels, SymbolEqualityComparer.Default);
        var streamable = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);

        // Pass 1: models with direct collection properties or byte[] element/[XmlText] properties.
        foreach (var m in writeModels)
        {
            var textMember = GetTextMember(coreAssembly, m);
            if (textMember is not null && IsPipeByteArrayProperty(coreAssembly, textMember))
            {
                streamable.Add(m);
                continue;
            }
            foreach (var p in Properties(m))
            {
                if (!string.Equals(GetKind(coreAssembly, p), "Element", StringComparison.Ordinal))
                    continue;
                if (IsPipeStreamableCollection(coreAssembly, module, p) || IsPipeByteArrayProperty(coreAssembly, p))
                {
                    streamable.Add(m);
                    break;
                }
            }
        }

        // Pass 2: propagate to parent models that reference a streamable child element model.
        bool changed = true;
        while (changed)
        {
            changed = false;
            foreach (var m in writeModels)
            {
                if (streamable.Contains(m)) continue;
                foreach (var p in Properties(m))
                {
                    if (!string.Equals(GetKind(coreAssembly, p), "Element", StringComparison.Ordinal))
                        continue;
                    var t = UnwrapNullable(coreAssembly, p.Type);
                    if (t is INamedTypeSymbol nested && writeSet.Contains(nested) && streamable.Contains(nested))
                    {
                        streamable.Add(m);
                        changed = true;
                        break;
                    }
                }
            }
        }

        return streamable;
    }

    private static void EmitPipeStreamSerializer(
        StringBuilder b,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        List<INamedTypeSymbol> writeModels,
        HashSet<INamedTypeSymbol> modelsWithNonNullableImmutableArray,
        HashSet<INamedTypeSymbol> nsModels,
        bool supportIndentation,
        bool supportsUtf8Literals,
        string editionCheck,
        string writeInteropCheck,
        bool canBufferWriter,
        bool contextPreserveInitOnly)
    {
        var streamable = ComputeStreamableModels(coreAssembly, module, writeModels);
        var writeSet = new HashSet<INamedTypeSymbol>(writeModels, SymbolEqualityComparer.Default);
        var flatModels = canBufferWriter
            ? writeModels.Where(m => !streamable.Contains(m) &&
                CanEmitFlatSmallPipeCheck(coreAssembly, m, writeSet, streamable, new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default))).ToList()
            : [];
        if (streamable.Count == 0 && flatModels.Count == 0)
            return;

        var streamableList = writeModels.Where(m => streamable.Contains(m)).ToList();
        var w = new SourceWriter(b);

        foreach (var m in streamableList)
        {
            EmitPipeModelHelpers(b, w, coreAssembly, module, m, writeModels, writeSet, streamable, nsModels, supportIndentation, supportsUtf8Literals, contextPreserveInitOnly);
        }

        foreach (var m in flatModels)
        {
            if (HasFlatRuntimeCheck(coreAssembly, m, writeSet, streamable, new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default)))
                EmitFlatSmallPipeHelper(w, coreAssembly, m, writeSet, streamable);
        }

        using (w.Method("public override bool TrySerializeAsync(global::System.Type type, global::System.Object? value, global::System.IO.Pipelines.PipeWriter destination, global::System.Threading.CancellationToken cancellationToken, out global::System.Threading.Tasks.Task? task)"))
        {
            w.WriteThrowIfNull("destination");
            w.WriteIndented("if (")
                .Append(editionCheck).Append(writeInteropCheck)
                .Append(supportIndentation ? "" : "Options.WriteIndented || ")
                .AppendLine("Options.IgnoreReferenceCycles || Options.Converters.Count != 0 || ((int)Options.DefaultIgnoreCondition != 0 && (int)Options.DefaultIgnoreCondition != 2 && (int)Options.DefaultIgnoreCondition != 3) || Options.PropertyNameCaseInsensitive || Options.RespectRequiredConstructorParameters || Options.RespectNullableAnnotations || Options.DictionaryKeyPolicy is not null || Options.MaxDepth != 64) { task = null; return false; }");
            if (streamableList.Count > 0)
            {
                w.WriteLine("bool __ignoreNull = Options.IgnoreNullValues || (int)Options.DefaultIgnoreCondition != 0;");
                w.WriteLine("bool __ignoreDefault = (int)Options.DefaultIgnoreCondition == 2;");
            }

            foreach (var m in streamableList)
            {
                var full = ModelSymbolCache.Get(m).FullyQualifiedName;
                var simple = FastMethodName(m);
                using (w.If($"type == typeof({full})"))
                {
                    if (modelsWithNonNullableImmutableArray.Contains(m))
                        w.WriteLine("if (__ignoreDefault) { task = null; return false; }");
                    w.WriteLine($"var __v = value as {full};");
                    w.WriteLine($"if (__v is null || ((global::System.Object)__v).GetType() != typeof({full})) {{ task = null; return false; }}");
                    if (CanEmitSmallPipeCheck(coreAssembly, module, m, writeSet, streamable))
                    {
                        using (w.If($"!Options.WriteIndented && Options.DefaultBufferSize >= 4096"))
                        {
                            using (w.If("cancellationToken.IsCancellationRequested"))
                            {
                                w.WriteLine("task = global::System.Threading.Tasks.Task.FromCanceled(cancellationToken);");
                                w.WriteReturn("true");
                            }
                            using (w.Try())
                            {
                                using (w.If($"__IsSmallPipe_{simple}(__v)"))
                                {
                                    w.WriteLine($"__WriteSmallPipe_{simple}(destination, __v, __ignoreNull, __ignoreDefault);");
                                    w.WriteLine("task = global::CoreXml.Internal.PipeStreamingHelper.FlushFinalTask(destination, cancellationToken);");
                                    w.WriteReturn("true");
                                }
                            }
                            using (w.Catch("global::System.Exception __ex"))
                            {
                                w.WriteLine("task = global::System.Threading.Tasks.Task.FromException(__ex);");
                                w.WriteReturn("true");
                            }
                        }
                    }
                    w.WriteLine($"task = __SerializePipeRoot_{simple}(destination, __v, __ignoreNull, __ignoreDefault, cancellationToken);");
                    w.WriteReturn("true");
                }
            }

            foreach (var m in flatModels)
            {
                var full = ModelSymbolCache.Get(m).FullyQualifiedName;
                var simple = FastMethodName(m);
                bool hasCheck = HasFlatRuntimeCheck(coreAssembly, m, writeSet, streamable, new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default));
                using (w.If($"type == typeof({full})"))
                {
                    w.WriteLine($"var __v = value as {full};");
                    w.WriteLine($"if (__v is null || ((global::System.Object)__v).GetType() != typeof({full})) {{ task = null; return false; }}");
                    using (w.If("!Options.WriteIndented && Options.DefaultBufferSize >= 4096"))
                    {
                        using (w.If("cancellationToken.IsCancellationRequested"))
                        {
                            w.WriteLine("task = global::System.Threading.Tasks.Task.FromCanceled(cancellationToken);");
                            w.WriteReturn("true");
                        }
                        using (w.Try())
                        {
                            string condition = hasCheck
                                ? $"__IsSmallPipeFlat_{simple}(__v) && TrySerialize(type, value, destination)"
                                : "TrySerialize(type, value, destination)";
                            using (w.If(condition))
                            {
                                w.WriteLine("task = global::CoreXml.Internal.PipeStreamingHelper.FlushFinalTask(destination, cancellationToken);");
                                w.WriteReturn("true");
                            }
                        }
                        using (w.Catch("global::System.Exception __ex"))
                        {
                            w.WriteLine("task = global::System.Threading.Tasks.Task.FromException(__ex);");
                            w.WriteReturn("true");
                        }
                    }
                    w.WriteLine("task = null;");
                    w.WriteReturn("false");
                }
            }

            w.WriteLine("task = null;");
            w.WriteReturn("false");
        }
    }

    private static bool CanEmitFlatSmallPipeCheck(
        IAssemblySymbol coreAssembly,
        INamedTypeSymbol m,
        HashSet<INamedTypeSymbol> writeSet,
        HashSet<INamedTypeSymbol> streamable,
        HashSet<INamedTypeSymbol> visiting)
    {
        if (!visiting.Add(m))
            return false;
        try
        {
            foreach (var p in Properties(m))
            {
                var kind = GetKind(coreAssembly, p);
                if (kind is null)
                    continue;
                if (!string.Equals(kind, "Element", StringComparison.Ordinal) &&
                    !string.Equals(kind, "Attribute", StringComparison.Ordinal) &&
                    !string.Equals(kind, "Text", StringComparison.Ordinal))
                {
                    return false;
                }

                var t = UnwrapNullable(coreAssembly, p.Type);
                if (IsFlatBoundedScalar(coreAssembly, t) ||
                    t.SpecialType == SpecialType.System_String ||
                    IsPipeByteArrayProperty(coreAssembly, p) ||
                    IsPipeVariableLengthExtendedScalar(coreAssembly, t))
                {
                    continue;
                }

                if (t is INamedTypeSymbol nested && writeSet.Contains(nested) && !streamable.Contains(nested))
                {
                    if (!CanEmitFlatSmallPipeCheck(coreAssembly, nested, writeSet, streamable, visiting))
                        return false;
                    continue;
                }

                return false;
            }
            return true;
        }
        finally
        {
            visiting.Remove(m);
        }
    }

    private static bool IsPipeVariableLengthExtendedScalar(IAssemblySymbol coreAssembly, ITypeSymbol unwrappedType) =>
        unwrappedType is INamedTypeSymbol named &&
        CoreAssemblyCache.Get(coreAssembly).IsVariableLengthExtendedFastScalar(named);

    private static bool IsFlatBoundedScalar(IAssemblySymbol coreAssembly, ITypeSymbol t)
    {
        switch (t.SpecialType)
        {
            case SpecialType.System_Boolean:
            case SpecialType.System_Char:
            case SpecialType.System_SByte:
            case SpecialType.System_Byte:
            case SpecialType.System_Int16:
            case SpecialType.System_UInt16:
            case SpecialType.System_Int32:
            case SpecialType.System_UInt32:
            case SpecialType.System_Int64:
            case SpecialType.System_UInt64:
            case SpecialType.System_Single:
            case SpecialType.System_Double:
            case SpecialType.System_Decimal:
                return true;
        }

        if (t is not INamedTypeSymbol named)
            return false;
        if (named.TypeKind == TypeKind.Enum)
            return IsSmallBoundedFastEnum(coreAssembly, named);
        var cache = CoreAssemblyCache.Get(coreAssembly);
        return cache.IsExtendedFastScalar(named) && !cache.IsVariableLengthExtendedFastScalar(named);
    }

    private static bool IsSmallBoundedFastEnum(IAssemblySymbol coreAssembly, INamedTypeSymbol enumType) =>
        TryAnalyzeFastEnum(coreAssembly, enumType, out var plan) &&
        plan is not null &&
        !plan.HasOversizedUlongMember &&
        plan.MaxEscapedUtf8Bytes <= MaxSmallBoundedEnumUtf8Bytes;

    private static bool ContainsLargeFastEnum(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        INamedTypeSymbol model,
        HashSet<INamedTypeSymbol> writeSet,
        HashSet<INamedTypeSymbol> visiting)
    {
        if (!visiting.Add(model))
            return false;
        try
        {
            foreach (var p in Properties(model))
            {
                var kind = GetKind(coreAssembly, p);
                if (kind is null)
                    continue;
                var t = UnwrapNullable(coreAssembly, p.Type);
                if (t is INamedTypeSymbol enumNamed && enumNamed.TypeKind == TypeKind.Enum &&
                    !IsSmallBoundedFastEnum(coreAssembly, enumNamed))
                {
                    return true;
                }
                if (TryClassifyFastCollection(coreAssembly, module, p.Type, out _, out var itemType))
                {
                    var unwrappedItem = UnwrapNullable(coreAssembly, itemType);
                    if (unwrappedItem is INamedTypeSymbol itemEnum && itemEnum.TypeKind == TypeKind.Enum &&
                        !IsSmallBoundedFastEnum(coreAssembly, itemEnum))
                    {
                        return true;
                    }
                    if (unwrappedItem is INamedTypeSymbol itemModel && writeSet.Contains(itemModel) &&
                        ContainsLargeFastEnum(coreAssembly, module, itemModel, writeSet, visiting))
                    {
                        return true;
                    }
                }
                else if (t is INamedTypeSymbol nested && writeSet.Contains(nested) &&
                         ContainsLargeFastEnum(coreAssembly, module, nested, writeSet, visiting))
                {
                    return true;
                }
            }
            return false;
        }
        finally
        {
            visiting.Remove(model);
        }
    }

    private static void EmitPipeVariableLengthGuard(SourceWriter w, IAssemblySymbol coreAssembly, IPropertySymbol p, string propAccess, int idx)
    {
        var t = UnwrapNullable(coreAssembly, p.Type);
        if (t is not INamedTypeSymbol named)
            return;
        var cache = CoreAssemblyCache.Get(coreAssembly);
        string suffix = idx.ToString(CultureInfo.InvariantCulture);
        if (cache.IsUriType(named))
        {
            w.WriteLine($"if ({propAccess} is {{ }} __pu{suffix} && __pu{suffix}.OriginalString.Length > 4096) return false;");
        }
        else if (cache.IsXmlHexBinaryType(named))
        {
            if (IsNullableValueType(p.Type))
                w.WriteLine($"if ({propAccess} is {{ }} __ph{suffix} && __ph{suffix}.Bytes.Length > 2048) return false;");
            else
                w.WriteLine($"if ({propAccess}.Bytes.Length > 2048) return false;");
        }
        else if (cache.IsMemoryByteType(named) || cache.IsReadOnlyMemoryByteType(named))
        {
            if (IsNullableValueType(p.Type))
                w.WriteLine($"if ({propAccess} is {{ }} __pm{suffix} && __pm{suffix}.Length > 3072) return false;");
            else
                w.WriteLine($"if ({propAccess}.Length > 3072) return false;");
        }
    }

    private static bool HasFlatRuntimeCheck(
        IAssemblySymbol coreAssembly,
        INamedTypeSymbol m,
        HashSet<INamedTypeSymbol> writeSet,
        HashSet<INamedTypeSymbol> streamable,
        HashSet<INamedTypeSymbol> visiting)
    {
        if (!visiting.Add(m))
            return false;
        try
        {
            foreach (var p in Properties(m))
            {
                var kind = GetKind(coreAssembly, p);
                if (!string.Equals(kind, "Element", StringComparison.Ordinal) &&
                    !string.Equals(kind, "Attribute", StringComparison.Ordinal) &&
                    !string.Equals(kind, "Text", StringComparison.Ordinal))
                {
                    continue;
                }

                var t = UnwrapNullable(coreAssembly, p.Type);
                if (IsPipeByteArrayProperty(coreAssembly, p) ||
                    t.SpecialType == SpecialType.System_String ||
                    IsPipeVariableLengthExtendedScalar(coreAssembly, t))
                    return true;
                if (t is INamedTypeSymbol nested && writeSet.Contains(nested) && !streamable.Contains(nested) &&
                    HasFlatRuntimeCheck(coreAssembly, nested, writeSet, streamable, visiting))
                {
                    return true;
                }
            }
            return false;
        }
        finally
        {
            visiting.Remove(m);
        }
    }

    private static void EmitFlatSmallPipeHelper(
        SourceWriter w,
        IAssemblySymbol coreAssembly,
        INamedTypeSymbol m,
        HashSet<INamedTypeSymbol> writeSet,
        HashSet<INamedTypeSymbol> streamable)
    {
        var full = ModelSymbolCache.Get(m).FullyQualifiedName;
        var simple = FastMethodName(m);
        using (w.Method($"private static bool __IsSmallPipeFlat_{simple}({full} o)"))
        {
            int propIdx = 0;
            foreach (var p in Properties(m))
            {
                var kind = GetKind(coreAssembly, p);
                if (!string.Equals(kind, "Element", StringComparison.Ordinal) &&
                    !string.Equals(kind, "Attribute", StringComparison.Ordinal) &&
                    !string.Equals(kind, "Text", StringComparison.Ordinal))
                {
                    continue;
                }

                var propAccess = FormatFastPropertyAccess(m, p, "o");
                var t = UnwrapNullable(coreAssembly, p.Type);
                if (IsPipeByteArrayProperty(coreAssembly, p))
                {
                    w.WriteLine($"if ({propAccess} is {{ Length: > 3072 }}) return false;");
                }
                else if (t.SpecialType == SpecialType.System_String)
                {
                    w.WriteLine($"if ({propAccess} is {{ Length: > 4096 }}) return false;");
                }
                else if (IsPipeVariableLengthExtendedScalar(coreAssembly, t))
                {
                    EmitPipeVariableLengthGuard(w, coreAssembly, p, propAccess, propIdx++);
                }
                else if (t is INamedTypeSymbol nested && writeSet.Contains(nested) && !streamable.Contains(nested) &&
                    HasFlatRuntimeCheck(coreAssembly, nested, writeSet, streamable, new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default)))
                {
                    var nestedSimple = FastMethodName(nested);
                    if (nested.IsValueType && IsNullableValueType(p.Type))
                        w.WriteLine($"if ({propAccess}.HasValue && !__IsSmallPipeFlat_{nestedSimple}({propAccess}.GetValueOrDefault())) return false;");
                    else if (nested.IsValueType)
                        w.WriteLine($"if (!__IsSmallPipeFlat_{nestedSimple}({propAccess})) return false;");
                    else
                        w.WriteLine($"if ({propAccess} is not null && !__IsSmallPipeFlat_{nestedSimple}({propAccess})) return false;");
                }
            }
            w.WriteReturn("true");
        }
    }

    private static bool CanEmitSmallPipeCheck(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        INamedTypeSymbol m,
        HashSet<INamedTypeSymbol> writeSet,
        HashSet<INamedTypeSymbol> streamable)
    {
        if (GetTextMember(coreAssembly, m) is not null)
            return false;
        if (ContainsLargeFastEnum(coreAssembly, module, m, writeSet, new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default)))
            return false;
        foreach (var p in Properties(m))
        {
            if (!string.Equals(GetKind(coreAssembly, p), "Element", StringComparison.Ordinal))
                continue;
            var t = UnwrapNullable(coreAssembly, p.Type);
            if (t is INamedTypeSymbol nested && streamable.Contains(nested))
                return false;
            if (TryClassifyFastCollection(coreAssembly, module, p.Type, out var colKind, out var itemType))
            {
                if (colKind is not (FastCollectionKind.Array or FastCollectionKind.ExactList or FastCollectionKind.ImmutableArray or FastCollectionKind.ObjectModelCollection or FastCollectionKind.HashSet))
                    return false;
                var unwrappedItem = UnwrapNullable(coreAssembly, itemType);
                if (IsByteArray(unwrappedItem) || IsPipeVariableLengthExtendedScalar(coreAssembly, unwrappedItem))
                    return false;
            }
        }
        return true;
    }

    private static void EmitPipeModelHelpers(
        StringBuilder b,
        SourceWriter w,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        INamedTypeSymbol m,
        List<INamedTypeSymbol> writeModels,
        HashSet<INamedTypeSymbol> writeSet,
        HashSet<INamedTypeSymbol> streamable,
        HashSet<INamedTypeSymbol> nsModels,
        bool supportIndentation,
        bool supportsUtf8Literals,
        bool contextPreserveInitOnly)
    {
        var full = ModelSymbolCache.Get(m).FullyQualifiedName;
        var simple = FastMethodName(m);
        var rootName = GetFastRoot(coreAssembly, m);
        var rootNs = GetRootNamespace(coreAssembly, m);
        var rootNsSuffix = rootNs.Length == 0 ? "" : " xmlns=\"" + EscapeXmlAttribute(rootNs) + "\"";
        bool modelHasNs = nsModels.Contains(m);
        var rootNsArg = !modelHasNs ? "" : (rootNs.Length == 0 ? ", null" : ", " + Literal(rootNs));
        var textMember = GetTextMember(coreAssembly, m);

        var elemProps = Properties(m)
            .Where(p => string.Equals(GetKind(coreAssembly, p), "Element", StringComparison.Ordinal))
            .OrderBy(p => Find(coreAssembly, p, PropertyOrder)?.ConstructorArguments.FirstOrDefault().Value as int? ?? 0)
            .ToArray();

        // 1. Small-payload synchronous fast path (avoids async state machine for tiny orders/DTOs).
        if (CanEmitSmallPipeCheck(coreAssembly, module, m, writeSet, streamable))
        {
            using (w.Method($"private static bool __IsSmallPipe_{simple}({full} o)"))
            {
                int varIdx = 0;
                foreach (var p in Properties(m))
                {
                    if (!string.Equals(GetKind(coreAssembly, p), "Attribute", StringComparison.Ordinal))
                        continue;
                    var attrAccess = FormatFastPropertyAccess(m, p, "o");
                    var at = UnwrapNullable(coreAssembly, p.Type);
                    if (at.SpecialType == SpecialType.System_String)
                        w.WriteLine($"if ({attrAccess} is {{ Length: > 4096 }}) return false;");
                    else if (IsPipeVariableLengthExtendedScalar(coreAssembly, at))
                        EmitPipeVariableLengthGuard(w, coreAssembly, p, attrAccess, varIdx++);
                }
                foreach (var p in elemProps)
                {
                    var propAccess = FormatFastPropertyAccess(m, p, "o");
                    var t = UnwrapNullable(coreAssembly, p.Type);
                    if (TryClassifyFastCollection(coreAssembly, module, p.Type, out var colKind, out _))
                    {
                        if (colKind == FastCollectionKind.ImmutableArray)
                        {
                            string scVar = "__sc" + (varIdx++).ToString(CultureInfo.InvariantCulture);
                            if (IsNullableValueType(p.Type))
                                w.WriteLine($"if ({propAccess} is {{ }} {scVar} && ({scVar}.IsDefault || {scVar}.Length > 32)) return false;");
                            else
                                w.WriteLine($"{{ var {scVar} = {propAccess}; if ({scVar}.IsDefault || {scVar}.Length > 32) return false; }}");
                        }
                        else
                        {
                            var lenExpr = colKind == FastCollectionKind.Array ? "Length" : "Count";
                            w.WriteLine($"if ({propAccess} is {{ {lenExpr}: > 32 }}) return false;");
                        }
                    }
                    else if (IsPipeByteArrayProperty(coreAssembly, p))
                    {
                        w.WriteLine($"if ({propAccess} is {{ Length: > 3072 }}) return false;");
                    }
                    else if (t.SpecialType == SpecialType.System_String)
                    {
                        w.WriteLine($"if ({propAccess} is {{ Length: > 4096 }}) return false;");
                    }
                    else if (IsPipeVariableLengthExtendedScalar(coreAssembly, t))
                    {
                        EmitPipeVariableLengthGuard(w, coreAssembly, p, propAccess, varIdx++);
                    }
                }
                w.WriteReturn("true");
            }

            using (w.Method($"private void __WriteSmallPipe_{simple}(global::System.IO.Pipelines.PipeWriter writer, {full} __v, bool __ignoreNull, bool __ignoreDefault)"))
            {
                w.WriteLine("var sb = new global::CoreXml.Internal.FastUtf8Buffer(writer.GetSpan(512));");
                using (w.Try())
                {
                    if (HasAttributeProperties(coreAssembly, m))
                    {
                        w.WriteLine($"sb.Write({Utf8BytesExpr("<" + rootName, supportsUtf8Literals)});");
                        w.WriteLine($"AppendAttributes{simple}(ref sb, __v, __ignoreDefault);");
                        if (rootNsSuffix.Length != 0)
                            w.WriteLine($"sb.Write({Utf8BytesExpr(rootNsSuffix, supportsUtf8Literals)});");
                        w.WriteLine("int __tagEnd = sb.Length;");
                        w.WriteLine("sb.WriteByte((byte)'>');");
                        w.WriteLine($"Serialize{simple}(ref sb, __v{(supportIndentation ? ", 0" : "")}{rootNsArg}, __ignoreNull, __ignoreDefault);");
                        w.WriteLine($"if (sb.Length > __tagEnd + 1) sb.Write({Utf8BytesExpr("</" + rootName + ">", supportsUtf8Literals)});");
                        w.WriteLine($"else {{ sb.Length = __tagEnd; sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)}); }}");
                    }
                    else
                    {
                        w.WriteLine($"sb.Write({Utf8BytesExpr("<" + rootName + rootNsSuffix + ">", supportsUtf8Literals)});");
                        w.WriteLine("int __bodyC = sb.Length;");
                        w.WriteLine($"Serialize{simple}(ref sb, __v{(supportIndentation ? ", 0" : "")}{rootNsArg}, __ignoreNull, __ignoreDefault);");
                        w.WriteLine($"if (sb.Length > __bodyC) sb.Write({Utf8BytesExpr("</" + rootName + ">", supportsUtf8Literals)});");
                        w.WriteLine($"else {{ sb.Length = __bodyC - 1; sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)}); }}");
                    }
                    w.WriteLine("global::CoreXml.Internal.PipeStreamingHelper.CommitBuffer(writer, ref sb);");
                }
                using (w.Finally())
                {
                    w.WriteLine("sb.Dispose();");
                }
            }
        }

        // 2. Open-prefix helper (writes "<Tag ...attrs... xmlns=..." without '>' so empty bodies self-close cleanly).
        using (w.Method($"private static void __WritePipeOpenPrefix_{simple}(global::System.IO.Pipelines.PipeWriter writer, {full} o, global::System.ReadOnlySpan<byte> openPrefix, global::System.ReadOnlySpan<byte> nsDecl, bool ignoreDefault)"))
        {
            w.WriteLine("var sb = new global::CoreXml.Internal.FastUtf8Buffer(writer.GetSpan(256));");
            using (w.Try())
            {
                w.WriteLine("sb.Write(openPrefix);");
                if (HasAttributeProperties(coreAssembly, m))
                    w.WriteLine($"AppendAttributes{simple}(ref sb, o, ignoreDefault);");
                w.WriteLine("if (!nsDecl.IsEmpty) sb.Write(nsDecl);");
                w.WriteLine("global::CoreXml.Internal.PipeStreamingHelper.CommitBuffer(writer, ref sb);");
            }
            using (w.Finally())
            {
                w.WriteLine("sb.Dispose();");
            }
        }

        // 3. Partition element properties into non-streaming slices and streaming properties (collections, byte[], nested streamable).
        var segments = new List<(bool IsStreaming, int StartIdx, int EndIdx)>();
        int cursor = 0;
        while (cursor < elemProps.Length)
        {
            var p = elemProps[cursor];
            var t = UnwrapNullable(coreAssembly, p.Type);
            bool isStreamProp = IsPipeStreamableCollection(coreAssembly, module, p) ||
                IsPipeByteArrayProperty(coreAssembly, p) ||
                (t is INamedTypeSymbol nested && streamable.Contains(nested));
            if (isStreamProp)
            {
                segments.Add((true, cursor, cursor));
                cursor++;
            }
            else
            {
                int start = cursor;
                cursor++;
                while (cursor < elemProps.Length)
                {
                    var np = elemProps[cursor];
                    var nt = UnwrapNullable(coreAssembly, np.Type);
                    bool nextIsStream = IsPipeStreamableCollection(coreAssembly, module, np) ||
                        IsPipeByteArrayProperty(coreAssembly, np) ||
                        (nt is INamedTypeSymbol nn && streamable.Contains(nn));
                    if (nextIsStream) break;
                    cursor++;
                }
                segments.Add((false, start, cursor - 1));
            }
        }

        // Emit synchronous slice helpers for non-streaming element runs, and batch helpers for collection properties.
        for (int segIdx = 0; segIdx < segments.Count; segIdx++)
        {
            var seg = segments[segIdx];
            if (!seg.IsStreaming)
            {
                EmitPipeNonStreamingSliceHelper(b, w, coreAssembly, module, m, writeModels, nsModels, elemProps, seg.StartIdx, seg.EndIdx, segIdx, supportIndentation, supportsUtf8Literals, contextPreserveInitOnly);
            }
            else
            {
                var p = elemProps[seg.StartIdx];
                if (IsPipeStreamableCollection(coreAssembly, module, p))
                {
                    EmitPipeCollectionBatchHelper(b, w, coreAssembly, module, m, p, seg.StartIdx, writeModels, nsModels, supportIndentation, supportsUtf8Literals);
                }
            }
        }

        // 4. Body async streaming method (shared by root and nested streamable occurrences).
        // Return codes: 0 = empty (self-close), 1 = opened (close tag), 2 = pipe completed early (abort).
        string depthParam = supportIndentation ? ", int depth" : "";
        string nsParam = modelHasNs ? ", string? parentNs" : "";

        using (w.Method($"private async global::System.Threading.Tasks.ValueTask<int> __SerializePipeBody_{simple}(global::System.IO.Pipelines.PipeWriter writer, {full} o{depthParam}{nsParam}, bool ignoreNull, bool ignoreDefault, int flushThreshold, global::System.Threading.CancellationToken ct)"))
        {
            if (textMember is not null)
            {
                // Root/element with [XmlText] byte[]
                var propAccess = FormatFastPropertyAccess(m, textMember, "o");
                var memberName = GetMemberName(coreAssembly, textMember);
                w.WriteLine($"var __tx = {propAccess};");
                using (w.If("__tx is null"))
                {
                    w.WriteLine($"global::CoreXml.Internal.XmlThrowHelper.ThrowNullTextMember({Literal(memberName)});");
                }
                w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr(">", supportsUtf8Literals)});");
                using (w.If("__tx.Length > 0"))
                {
                    using (w.If("await global::CoreXml.Internal.PipeStreamingHelper.WriteLargeBase64StreamingAsync(writer, __tx, flushThreshold, ct).ConfigureAwait(false)"))
                    {
                        w.WriteReturn("2");
                    }
                }
                w.WriteReturn("1");
            }
            else
            {
                w.WriteLine("bool __opened = false;");
                for (int segIdx = 0; segIdx < segments.Count; segIdx++)
                {
                    var seg = segments[segIdx];
                    if (!seg.IsStreaming)
                    {
                        w.WriteLine($"__WritePipeSlice_{simple}_{segIdx.ToString(CultureInfo.InvariantCulture)}(writer, o, ref __opened{(supportIndentation ? ", depth" : "")}{(modelHasNs ? ", parentNs" : "")}, ignoreNull, ignoreDefault);");
                        continue;
                    }

                    var p = elemProps[seg.StartIdx];
                    var t = UnwrapNullable(coreAssembly, p.Type);
                    if (IsPipeStreamableCollection(coreAssembly, module, p))
                    {
                        EmitPipeCollectionPropertyAsyncCalls(w, coreAssembly, module, m, p, seg.StartIdx, nsModels, supportIndentation, supportsUtf8Literals, contextPreserveInitOnly);
                    }
                    else if (IsPipeByteArrayProperty(coreAssembly, p))
                    {
                        EmitPipeByteArrayPropertyAsyncCalls(w, coreAssembly, module, m, p, seg.StartIdx, nsModels, supportIndentation, supportsUtf8Literals, contextPreserveInitOnly);
                    }
                    else if (t is INamedTypeSymbol nested && streamable.Contains(nested))
                    {
                        EmitPipeNestedStreamablePropertyAsyncCalls(w, coreAssembly, module, m, p, nested, seg.StartIdx, nsModels, supportIndentation, supportsUtf8Literals, contextPreserveInitOnly);
                    }
                }

                w.WriteReturn("__opened ? 1 : 0");
            }
        }

        // 5. Root async entry method.
        using (w.Method($"private async global::System.Threading.Tasks.Task __SerializePipeRoot_{simple}(global::System.IO.Pipelines.PipeWriter writer, {full} o, bool ignoreNull, bool ignoreDefault, global::System.Threading.CancellationToken ct)"))
        {
            w.WriteLine("int __flush = Options.DefaultBufferSize;");
            w.WriteLine($"__WritePipeOpenPrefix_{simple}(writer, o, {Utf8BytesExpr("<" + rootName, supportsUtf8Literals)}, {Utf8BytesExpr(rootNsSuffix, supportsUtf8Literals)}, ignoreDefault);");
            w.WriteLine($"int __state = await __SerializePipeBody_{simple}(writer, o{(supportIndentation ? ", 0" : "")}{rootNsArg}, ignoreNull, ignoreDefault, __flush, ct).ConfigureAwait(false);");
            w.WriteLine("if (__state == 2) return;");
            w.WriteLine("ct.ThrowIfCancellationRequested();");
            using (w.If("__state == 1"))
            {
                if (supportIndentation && textMember is null)
                {
                    w.WriteLine("if (Options.WriteIndented) global::CoreXml.Internal.PipeStreamingHelper.WriteLayout(writer, Options, 0);");
                }
                w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr("</" + rootName + ">", supportsUtf8Literals)});");
            }
            using (w.Else())
            {
                w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr(" />", supportsUtf8Literals)});");
            }
            w.WriteLine("await global::CoreXml.Internal.PipeStreamingHelper.FlushFinalAsync(writer, ct).ConfigureAwait(false);");
        }
    }

    private static void EmitPipeNonStreamingSliceHelper(
        StringBuilder b,
        SourceWriter w,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        INamedTypeSymbol m,
        List<INamedTypeSymbol> writeModels,
        HashSet<INamedTypeSymbol> nsModels,
        IPropertySymbol[] elemProps,
        int startIdx,
        int endIdx,
        int segIdx,
        bool supportIndentation,
        bool supportsUtf8Literals,
        bool contextPreserveInitOnly)
    {
        var full = ModelSymbolCache.Get(m).FullyQualifiedName;
        var simple = FastMethodName(m);
        bool modelHasNs = nsModels.Contains(m);
        string depthParam = supportIndentation ? ", int depth" : "";
        string nsParam = modelHasNs ? ", string? parentNs" : "";

        using (w.Method($"private void __WritePipeSlice_{simple}_{segIdx.ToString(CultureInfo.InvariantCulture)}(global::System.IO.Pipelines.PipeWriter writer, {full} o, ref bool opened{depthParam}{nsParam}, bool ignoreNull, bool ignoreDefault)"))
        {
            w.WriteLine("var sb = new global::CoreXml.Internal.FastUtf8Buffer(writer.GetSpan(512));");
            using (w.Try())
            {
                w.WriteLine("int __start = 0;");
                using (w.If("!opened"))
                {
                    w.WriteLine("sb.WriteByte((byte)'>');");
                    w.WriteLine("__start = 1;");
                }
                if (supportIndentation)
                {
                    w.WriteLine("bool __wrote = false;");
                }
                for (int i = startIdx; i <= endIdx; i++)
                {
                    EmitWriteProperty(b, coreAssembly, module, elemProps[i], writeModels, nsModels, m, i, supportIndentation, supportsUtf8Literals, contextPreserveInitOnly);
                }
                if (supportIndentation)
                {
                    w.WriteLine("_ = __wrote;");
                }
                using (w.If("sb.Length > __start"))
                {
                    w.WriteLine("opened = true;");
                    w.WriteLine("global::CoreXml.Internal.PipeStreamingHelper.CommitBuffer(writer, ref sb);");
                }
            }
            using (w.Finally())
            {
                w.WriteLine("sb.Dispose();");
            }
        }
    }

    private static void EmitPipeCollectionBatchHelper(
        StringBuilder b,
        SourceWriter w,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        INamedTypeSymbol m,
        IPropertySymbol p,
        int propIdx,
        List<INamedTypeSymbol> writeModels,
        HashSet<INamedTypeSymbol> nsModels,
        bool supportIndentation,
        bool supportsUtf8Literals)
    {
        var simple = FastMethodName(m);
        var t = UnwrapNullable(coreAssembly, p.Type);
        TryClassifyFastCollection(coreAssembly, module, p.Type, out var colKind, out var itemType);
        bool isIndexable = colKind is FastCollectionKind.Array or FastCollectionKind.ExactList or FastCollectionKind.ImmutableArray;
        var itemNamed = UnwrapNullable(coreAssembly, itemType);
        var colFull = t.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString(s_fullyQualifiedNullableFormat);
        var itemFull = itemType.ToDisplayString(s_fullyQualifiedNullableFormat);
        bool isUnwrapped = IsUnwrappedElement(coreAssembly, p);
        bool modelHasNs = nsModels.Contains(m);

        string depthParam = supportIndentation ? ", int depth" : "";
        string nsParam = isUnwrapped && modelHasNs ? ", string? parentNs" : "";

        string propIdxText = propIdx.ToString(CultureInfo.InvariantCulture);
        string sig = isIndexable
            ? $"private int __WritePipeBatch_{simple}_{propIdxText}(global::System.IO.Pipelines.PipeWriter writer, {colFull} col, int idx, int count{depthParam}{nsParam}, bool ignoreNull, bool ignoreDefault, int flushThreshold)"
            : $"private bool __WritePipeBatch_{simple}_{propIdxText}(global::System.IO.Pipelines.PipeWriter writer, global::System.Collections.Generic.IEnumerator<{itemFull}> en{depthParam}{nsParam}, bool ignoreNull, bool ignoreDefault, int flushThreshold)";

        using (w.Method(sig))
        {
            w.WriteLine("var sb = new global::CoreXml.Internal.FastUtf8Buffer(writer.GetSpan(flushThreshold));");
            using (w.Try())
            {
                if (isIndexable)
                {
                    using (w.For("; idx < count; idx++"))
                    {
                        w.WriteLine("var __it = col[idx];");
                        EmitPipeSingleCollectionItemBody(b, w, coreAssembly, m, p, itemType, itemNamed, isUnwrapped, writeModels, nsModels, supportIndentation, supportsUtf8Literals);
                        using (w.If("sb.Length >= flushThreshold"))
                        {
                            w.WriteLine("idx++;");
                            w.WriteLine("break;");
                        }
                    }
                    w.WriteLine("global::CoreXml.Internal.PipeStreamingHelper.CommitBuffer(writer, ref sb);");
                    w.WriteReturn("idx");
                }
                else
                {
                    w.WriteLine("bool __hasMore = true;");
                    using (w.While("__hasMore"))
                    {
                        w.WriteLine("var __it = en.Current;");
                        EmitPipeSingleCollectionItemBody(b, w, coreAssembly, m, p, itemType, itemNamed, isUnwrapped, writeModels, nsModels, supportIndentation, supportsUtf8Literals);
                        w.WriteLine("__hasMore = en.MoveNext();");
                        using (w.If("sb.Length >= flushThreshold"))
                        {
                            w.WriteLine("break;");
                        }
                    }
                    w.WriteLine("global::CoreXml.Internal.PipeStreamingHelper.CommitBuffer(writer, ref sb);");
                    w.WriteReturn("__hasMore");
                }
            }
            using (w.Finally())
            {
                w.WriteLine("sb.Dispose();");
            }
        }
    }

    private static void EmitPipeSingleCollectionItemBody(
        StringBuilder b,
        SourceWriter w,
        IAssemblySymbol coreAssembly,
        INamedTypeSymbol model,
        IPropertySymbol p,
        ITypeSymbol itemType,
        ITypeSymbol itemNamed,
        bool isUnwrapped,
        List<INamedTypeSymbol> writeModels,
        HashSet<INamedTypeSymbol> nsModels,
        bool supportIndentation,
        bool supportsUtf8Literals)
    {
        bool modelHasNs = nsModels.Contains(model);
        string itemDepthDeltaText = isUnwrapped ? "1" : "2";
        if (supportIndentation)
        {
            w.WriteLine($"if (Options.WriteIndented) AppendLayout(ref sb, depth + {itemDepthDeltaText});");
        }

        string itemName;
        string? itemNsOrNull;
        bool dynamicNs;
        bool emitStaticNsAttr;
        string nsAttrLiteral;

        if (isUnwrapped)
        {
            itemName = GetMemberName(coreAssembly, p);
            itemNsOrNull = PropertyNamespace(coreAssembly, p);
            dynamicNs = modelHasNs;
            emitStaticNsAttr = false;
            nsAttrLiteral = dynamicNs ? " xmlns=\"" + (itemNsOrNull is null ? "" : EscapeXmlAttribute(itemNsOrNull)) + "\"" : "";
        }
        else
        {
            var propNs = GetNamespace(coreAssembly, p);
            GetArrayItem(coreAssembly, p, out var rawItemName, out var rawItemNs);
            itemName = rawItemName ?? "Item";
            var itemNsValue = rawItemNs ?? "";
            itemNsOrNull = itemNsValue.Length == 0 ? null : itemNsValue;
            dynamicNs = false;
            emitStaticNsAttr = !string.Equals(itemNsValue, propNs, StringComparison.Ordinal);
            nsAttrLiteral = emitStaticNsAttr ? " xmlns=\"" + EscapeXmlAttribute(itemNsValue) + "\"" : "";
        }

        if (IsByteArray(itemNamed) || (itemNamed is INamedTypeSymbol n && IsWriteSupportedScalarOrEnum(coreAssembly, n, extendedWriteScalars: true)))
        {
            EmitWriteScalarCollectionItem(b, coreAssembly, itemType, itemNamed, itemName, nsAttrLiteral, itemNsOrNull, dynamicNs, supportsUtf8Literals, "        ");
        }
        else if (itemNamed is INamedTypeSymbol nn && nn.TypeKind == TypeKind.Class && writeModels.Contains(nn))
        {
            var itemHasText = GetTextMember(coreAssembly, nn) is not null;
            using (w.If("__it is null"))
            {
                if (dynamicNs)
                {
                    w.WriteLine($"sb.Write({Utf8BytesExpr("<" + itemName + " xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"", supportsUtf8Literals)}); if ({NamespaceCondition(itemNsOrNull)}) sb.Write({Utf8BytesExpr(nsAttrLiteral, supportsUtf8Literals)}); sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)});");
                }
                else
                {
                    w.WriteLine($"sb.Write({Utf8BytesExpr("<" + itemName + " xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"" + nsAttrLiteral + " />", supportsUtf8Literals)});");
                }
            }
            using (w.Else())
            {
                var nnFull = nn.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                w.WriteLine("global::System.Object? __idI = __it;");
                w.WriteLine($"if (__idI is not null && __idI.GetType() != typeof({nnFull})) global::CoreXml.Internal.XmlThrowHelper.ThrowPolymorphismNotSupported();");
                w.WriteLine($"sb.Write({Utf8BytesExpr("<" + itemName, supportsUtf8Literals)});");
                if (HasAttributeProperties(coreAssembly, nn))
                    w.WriteLine($"AppendAttributes{FastMethodName(nn)}(ref sb, __it, ignoreDefault);");
                if (dynamicNs)
                    w.WriteLine($"if ({NamespaceCondition(itemNsOrNull)}) sb.Write({Utf8BytesExpr(nsAttrLiteral, supportsUtf8Literals)});");
                else if (emitStaticNsAttr)
                    w.WriteLine($"sb.Write({Utf8BytesExpr(nsAttrLiteral, supportsUtf8Literals)});");
                if (!itemHasText)
                    w.WriteLine("int __tei = sb.Length;");
                w.WriteLine("sb.WriteByte((byte)'>');");
                var childDepthArg = supportIndentation ? $", depth + {itemDepthDeltaText}" : "";
                var childNsArg = nsModels.Contains(nn) ? ", " + NamespaceArgument(itemNsOrNull) : "";
                w.WriteLine($"Serialize{FastMethodName(nn)}(ref sb, __it{childDepthArg}{childNsArg}, ignoreNull, ignoreDefault);");
                if (itemHasText)
                {
                    w.WriteLine($"sb.Write({Utf8BytesExpr("</" + itemName + ">", supportsUtf8Literals)});");
                }
                else
                {
                    w.WriteLine($"if (sb.Length > __tei + 1) sb.Write({Utf8BytesExpr("</" + itemName + ">", supportsUtf8Literals)});");
                    w.WriteLine($"else {{ sb.Length = __tei; sb.Write({Utf8BytesExpr(" />", supportsUtf8Literals)}); }}");
                }
            }
        }
    }

    private static void EmitPipeNilElement(SourceWriter w, string xmlName, string? childNs, string nsAttrLiteral,
        bool modelHasNs, bool supportIndentation, bool supportsUtf8Literals, bool neverIgnore)
    {
        using (w.ConditionalBlock(!neverIgnore, "if (!ignoreNull)"))
        {
            EmitPipeEnsureOpened(w, supportsUtf8Literals);
            if (supportIndentation)
                w.WriteLine("if (Options.WriteIndented) global::CoreXml.Internal.PipeStreamingHelper.WriteLayout(writer, Options, depth + 1);");
            if (modelHasNs)
            {
                w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr("<" + xmlName + " xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"", supportsUtf8Literals)});");
                w.WriteLine($"if ({NamespaceCondition(childNs)}) global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr(nsAttrLiteral, supportsUtf8Literals)});");
                w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr(" />", supportsUtf8Literals)});");
            }
            else
            {
                w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr("<" + xmlName + " xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" />", supportsUtf8Literals)});");
            }
        }
    }

    private static void EmitPipeCollectionPropertyAsyncCalls(
        SourceWriter w,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        INamedTypeSymbol m,
        IPropertySymbol p,
        int propIdx,
        HashSet<INamedTypeSymbol> nsModels,
        bool supportIndentation,
        bool supportsUtf8Literals,
        bool contextPreserveInitOnly)
    {
        var simple = FastMethodName(m);
        var propAccess = FormatFastPropertyAccess(m, p, "o");
        var xmlName = GetMemberName(coreAssembly, p);
        var childNs = PropertyNamespace(coreAssembly, p);
        bool modelHasNs = nsModels.Contains(m);
        bool isUnwrapped = IsUnwrappedElement(coreAssembly, p);
        bool isRequired = IsEffectivelyRequired(coreAssembly, module, m, p, contextPreserveInitOnly);
        bool neverIgnore = isRequired || GetIgnoreCondition(coreAssembly, p) == 0;
        TryClassifyFastCollection(coreAssembly, module, p.Type, out var colKind, out var itemType);
        bool isImm = colKind == FastCollectionKind.ImmutableArray;
        bool isNullableImm = isImm && IsNullableValueType(p.Type);
        bool isIndexable = colKind is FastCollectionKind.Array or FastCollectionKind.ExactList or FastCollectionKind.ImmutableArray;
        var itemFull = itemType.ToDisplayString(s_fullyQualifiedNullableFormat);
        var nsAttrLiteral = " xmlns=\"" + (childNs is null ? "" : EscapeXmlAttribute(childNs)) + "\"";

        string propIdxText = propIdx.ToString(CultureInfo.InvariantCulture);
        string colVar = "__col" + propIdxText;
        string depthArg = supportIndentation ? ", depth" : "";
        string nsArg = isUnwrapped && modelHasNs ? ", parentNs" : "";

        void EmitIndexableBody(string sourceVar)
        {
            string lenProp = colKind is FastCollectionKind.Array or FastCollectionKind.ImmutableArray ? "Length" : "Count";
            string countVar = "__cnt" + propIdxText;
            w.WriteLine($"int {countVar} = {sourceVar}.{lenProp};");
            using (w.If($"{countVar} == 0"))
            {
                if (!isUnwrapped)
                {
                    EmitPipeEnsureOpened(w, supportsUtf8Literals);
                    if (supportIndentation)
                        w.WriteLine("if (Options.WriteIndented) global::CoreXml.Internal.PipeStreamingHelper.WriteLayout(writer, Options, depth + 1);");
                    if (modelHasNs)
                    {
                        w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr("<" + xmlName, supportsUtf8Literals)});");
                        w.WriteLine($"if ({NamespaceCondition(childNs)}) global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr(nsAttrLiteral, supportsUtf8Literals)});");
                        w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr(" />", supportsUtf8Literals)});");
                    }
                    else
                    {
                        w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr("<" + xmlName + " />", supportsUtf8Literals)});");
                    }
                }
            }
            using (w.Else())
            {
                EmitPipeEnsureOpened(w, supportsUtf8Literals);
                if (!isUnwrapped)
                {
                    if (supportIndentation)
                        w.WriteLine("if (Options.WriteIndented) global::CoreXml.Internal.PipeStreamingHelper.WriteLayout(writer, Options, depth + 1);");
                    if (modelHasNs)
                    {
                        w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr("<" + xmlName, supportsUtf8Literals)});");
                        w.WriteLine($"if ({NamespaceCondition(childNs)}) global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr(nsAttrLiteral, supportsUtf8Literals)});");
                        w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr(">", supportsUtf8Literals)});");
                    }
                    else
                    {
                        w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr("<" + xmlName + ">", supportsUtf8Literals)});");
                    }
                }

                string idxVar = "__idx" + propIdxText;
                w.WriteLine($"int {idxVar} = 0;");
                using (w.While($"{idxVar} < {countVar}"))
                {
                    w.WriteLine("ct.ThrowIfCancellationRequested();");
                    w.WriteLine($"{idxVar} = __WritePipeBatch_{simple}_{propIdxText}(writer, {sourceVar}, {idxVar}, {countVar}{depthArg}{nsArg}, ignoreNull, ignoreDefault, flushThreshold);");
                    using (w.If($"{idxVar} < {countVar}"))
                    {
                        using (w.If("await global::CoreXml.Internal.PipeStreamingHelper.FlushChunkAsync(writer, ct).ConfigureAwait(false)"))
                        {
                            w.WriteReturn("2");
                        }
                    }
                }

                if (!isUnwrapped)
                {
                    if (supportIndentation)
                        w.WriteLine("if (Options.WriteIndented) global::CoreXml.Internal.PipeStreamingHelper.WriteLayout(writer, Options, depth + 1);");
                    w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)});");
                }
            }
        }

        if (isImm && !isNullableImm)
        {
            w.WriteLine($"var {colVar} = {propAccess};");
            w.WriteLine($"if ({colVar}.IsDefault) throw new global::System.InvalidOperationException(\"Cannot serialize an uninitialized ImmutableArray.\");");
            EmitIndexableBody(colVar);
            return;
        }

        if (isNullableImm)
        {
            string rawVar = colVar + "Raw";
            w.WriteLine($"var {rawVar} = {propAccess};");
            using (w.If($"!{rawVar}.HasValue"))
            {
                if (isUnwrapped)
                {
                    if (isRequired)
                    {
                        w.WriteLine($"global::CoreXml.Internal.XmlThrowHelper.ThrowRequiredMemberNull({Literal(xmlName)});");
                    }
                }
                else
                {
                    if (GetIgnoreCondition(coreAssembly, p) != 3 || isRequired)
                        EmitPipeNilElement(w, xmlName, childNs, nsAttrLiteral, modelHasNs, supportIndentation, supportsUtf8Literals, neverIgnore);
                }
            }
            using (w.Else())
            {
                w.WriteLine($"var {colVar} = {rawVar}.Value;");
                w.WriteLine($"if ({colVar}.IsDefault) throw new global::System.InvalidOperationException(\"Cannot serialize an uninitialized ImmutableArray.\");");
                EmitIndexableBody(colVar);
            }
            return;
        }

        w.WriteLine($"var {colVar} = {propAccess};");
        using (w.If($"{colVar} is null"))
        {
            if (isUnwrapped)
            {
                if (isRequired)
                {
                    w.WriteLine($"global::CoreXml.Internal.XmlThrowHelper.ThrowRequiredMemberNull({Literal(xmlName)});");
                }
            }
            else
            {
                if (GetIgnoreCondition(coreAssembly, p) != 3 || isRequired)
                    EmitPipeNilElement(w, xmlName, childNs, nsAttrLiteral, modelHasNs, supportIndentation, supportsUtf8Literals, neverIgnore);
            }
        }
        using (w.Else())
        {
            if (isIndexable)
            {
                EmitIndexableBody(colVar);
            }
            else
            {
                string enVar = "__en" + propIdxText;
                w.WriteLine($"using global::System.Collections.Generic.IEnumerator<{itemFull}> {enVar} = {colVar}.GetEnumerator();");
                using (w.If($"!{enVar}.MoveNext()"))
                {
                    if (!isUnwrapped)
                    {
                        EmitPipeEnsureOpened(w, supportsUtf8Literals);
                        if (supportIndentation)
                            w.WriteLine("if (Options.WriteIndented) global::CoreXml.Internal.PipeStreamingHelper.WriteLayout(writer, Options, depth + 1);");
                        if (modelHasNs)
                        {
                            w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr("<" + xmlName, supportsUtf8Literals)});");
                            w.WriteLine($"if ({NamespaceCondition(childNs)}) global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr(nsAttrLiteral, supportsUtf8Literals)});");
                            w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr(" />", supportsUtf8Literals)});");
                        }
                        else
                        {
                            w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr("<" + xmlName + " />", supportsUtf8Literals)});");
                        }
                    }
                }
                using (w.Else())
                {
                    EmitPipeEnsureOpened(w, supportsUtf8Literals);
                    if (!isUnwrapped)
                    {
                        if (supportIndentation)
                            w.WriteLine("if (Options.WriteIndented) global::CoreXml.Internal.PipeStreamingHelper.WriteLayout(writer, Options, depth + 1);");
                        if (modelHasNs)
                        {
                            w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr("<" + xmlName, supportsUtf8Literals)});");
                            w.WriteLine($"if ({NamespaceCondition(childNs)}) global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr(nsAttrLiteral, supportsUtf8Literals)});");
                            w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr(">", supportsUtf8Literals)});");
                        }
                        else
                        {
                            w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr("<" + xmlName + ">", supportsUtf8Literals)});");
                        }
                    }

                    string moreVar = "__more" + propIdxText;
                    w.WriteLine($"bool {moreVar} = true;");
                    using (w.While(moreVar))
                    {
                        w.WriteLine("ct.ThrowIfCancellationRequested();");
                        w.WriteLine($"{moreVar} = __WritePipeBatch_{simple}_{propIdxText}(writer, {enVar}{depthArg}{nsArg}, ignoreNull, ignoreDefault, flushThreshold);");
                        using (w.If(moreVar))
                        {
                            using (w.If("await global::CoreXml.Internal.PipeStreamingHelper.FlushChunkAsync(writer, ct).ConfigureAwait(false)"))
                            {
                                w.WriteReturn("2");
                            }
                        }
                    }

                    if (!isUnwrapped)
                    {
                        if (supportIndentation)
                            w.WriteLine("if (Options.WriteIndented) global::CoreXml.Internal.PipeStreamingHelper.WriteLayout(writer, Options, depth + 1);");
                        w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)});");
                    }
                }
            }
        }
    }

    private static void EmitPipeByteArrayPropertyAsyncCalls(
        SourceWriter w,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        INamedTypeSymbol m,
        IPropertySymbol p,
        int propIdx,
        HashSet<INamedTypeSymbol> nsModels,
        bool supportIndentation,
        bool supportsUtf8Literals,
        bool contextPreserveInitOnly)
    {
        var propAccess = FormatFastPropertyAccess(m, p, "o");
        var xmlName = GetMemberName(coreAssembly, p);
        var childNs = PropertyNamespace(coreAssembly, p);
        bool modelHasNs = nsModels.Contains(m);
        bool isRequired = IsEffectivelyRequired(coreAssembly, module, m, p, contextPreserveInitOnly);
        bool neverIgnore = isRequired || GetIgnoreCondition(coreAssembly, p) == 0;
        var nsAttrLiteral = " xmlns=\"" + (childNs is null ? "" : EscapeXmlAttribute(childNs)) + "\"";
        string bVar = "__b" + propIdx.ToString(CultureInfo.InvariantCulture);

        w.WriteLine($"var {bVar} = {propAccess};");
        using (w.If($"{bVar} is null"))
        {
            if (GetIgnoreCondition(coreAssembly, p) != 3 || isRequired)
                EmitPipeNilElement(w, xmlName, childNs, nsAttrLiteral, modelHasNs, supportIndentation, supportsUtf8Literals, neverIgnore);
        }
        using (w.ElseIf($"{bVar}.Length == 0"))
        {
            EmitPipeEnsureOpened(w, supportsUtf8Literals);
            if (supportIndentation)
                w.WriteLine("if (Options.WriteIndented) global::CoreXml.Internal.PipeStreamingHelper.WriteLayout(writer, Options, depth + 1);");
            if (modelHasNs)
            {
                w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr("<" + xmlName, supportsUtf8Literals)});");
                w.WriteLine($"if ({NamespaceCondition(childNs)}) global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr(nsAttrLiteral, supportsUtf8Literals)});");
                w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr(" />", supportsUtf8Literals)});");
            }
            else
            {
                w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr("<" + xmlName + " />", supportsUtf8Literals)});");
            }
        }
        using (w.Else())
        {
            EmitPipeEnsureOpened(w, supportsUtf8Literals);
            if (supportIndentation)
                w.WriteLine("if (Options.WriteIndented) global::CoreXml.Internal.PipeStreamingHelper.WriteLayout(writer, Options, depth + 1);");
            if (modelHasNs)
            {
                w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr("<" + xmlName, supportsUtf8Literals)});");
                w.WriteLine($"if ({NamespaceCondition(childNs)}) global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr(nsAttrLiteral, supportsUtf8Literals)});");
                w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr(">", supportsUtf8Literals)});");
            }
            else
            {
                w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr("<" + xmlName + ">", supportsUtf8Literals)});");
            }
            using (w.If($"await global::CoreXml.Internal.PipeStreamingHelper.WriteLargeBase64StreamingAsync(writer, {bVar}, flushThreshold, ct).ConfigureAwait(false)"))
            {
                w.WriteReturn("2");
            }
            w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)});");
        }
    }

    private static void EmitPipeNestedStreamablePropertyAsyncCalls(
        SourceWriter w,
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        INamedTypeSymbol m,
        IPropertySymbol p,
        INamedTypeSymbol nested,
        int propIdx,
        HashSet<INamedTypeSymbol> nsModels,
        bool supportIndentation,
        bool supportsUtf8Literals,
        bool contextPreserveInitOnly)
    {
        var propAccess = FormatFastPropertyAccess(m, p, "o");
        var xmlName = GetMemberName(coreAssembly, p);
        var childNs = PropertyNamespace(coreAssembly, p);
        bool modelHasNs = nsModels.Contains(m);
        bool isRequired = IsEffectivelyRequired(coreAssembly, module, m, p, contextPreserveInitOnly);
        bool neverIgnore = isRequired || GetIgnoreCondition(coreAssembly, p) == 0;
        var nsAttrLiteral = " xmlns=\"" + (childNs is null ? "" : EscapeXmlAttribute(childNs)) + "\"";
        var nestedFull = nested.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        var nestedSimple = FastMethodName(nested);
        string mVar = "__nm" + propIdx.ToString(CultureInfo.InvariantCulture);

        w.WriteLine($"var {mVar} = {propAccess};");
        using (w.If($"{mVar} is null"))
        {
            if (GetIgnoreCondition(coreAssembly, p) != 3 || isRequired)
                EmitPipeNilElement(w, xmlName, childNs, nsAttrLiteral, modelHasNs, supportIndentation, supportsUtf8Literals, neverIgnore);
        }
        using (w.Else())
        {
            w.WriteLine($"if (((global::System.Object){mVar}).GetType() != typeof({nestedFull})) global::CoreXml.Internal.XmlThrowHelper.ThrowPolymorphismNotSupported();");
            EmitPipeEnsureOpened(w, supportsUtf8Literals);
            if (supportIndentation)
                w.WriteLine("if (Options.WriteIndented) global::CoreXml.Internal.PipeStreamingHelper.WriteLayout(writer, Options, depth + 1);");
            string nsDeclExpr = modelHasNs
                ? $"({NamespaceCondition(childNs)} ? {Utf8BytesExpr(nsAttrLiteral, supportsUtf8Literals)} : global::System.ReadOnlySpan<byte>.Empty)"
                : "global::System.ReadOnlySpan<byte>.Empty";
            w.WriteLine($"__WritePipeOpenPrefix_{nestedSimple}(writer, {mVar}, {Utf8BytesExpr("<" + xmlName, supportsUtf8Literals)}, {nsDeclExpr}, ignoreDefault);");
            string childDepthArg = supportIndentation ? ", depth + 1" : "";
            string childNsArg = nsModels.Contains(nested) ? ", " + NamespaceArgument(childNs) : "";
            string childStateVar = "__cs" + propIdx.ToString(CultureInfo.InvariantCulture);
            bool nestedHasText = GetTextMember(coreAssembly, nested) is not null;
            w.WriteLine($"int {childStateVar} = await __SerializePipeBody_{nestedSimple}(writer, {mVar}{childDepthArg}{childNsArg}, ignoreNull, ignoreDefault, flushThreshold, ct).ConfigureAwait(false);");
            w.WriteLine($"if ({childStateVar} == 2) return 2;");
            using (w.If($"{childStateVar} == 1"))
            {
                if (supportIndentation && !nestedHasText)
                    w.WriteLine("if (Options.WriteIndented) global::CoreXml.Internal.PipeStreamingHelper.WriteLayout(writer, Options, depth + 1);");
                w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr("</" + xmlName + ">", supportsUtf8Literals)});");
            }
            using (w.Else())
            {
                w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr(" />", supportsUtf8Literals)});");
            }
        }
    }

    private static void EmitPipeEnsureOpened(SourceWriter w, bool supportsUtf8Literals)
    {
        using (w.If("!__opened"))
        {
            w.WriteLine($"global::CoreXml.Internal.PipeStreamingHelper.WriteSpan(writer, {Utf8BytesExpr(">", supportsUtf8Literals)});");
            w.WriteLine("__opened = true;");
        }
    }
}
