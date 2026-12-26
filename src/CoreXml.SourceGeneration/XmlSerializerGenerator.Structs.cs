using System.Globalization;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace CoreXml.SourceGeneration;

public sealed partial class XmlSerializerGenerator
{
    private static readonly string[] s_valueTupleFieldNames =
        ["Item1", "Item2", "Item3", "Item4", "Item5", "Item6", "Item7", "Rest"];

    private static INamedTypeSymbol NormalizeTupleNamedType(INamedTypeSymbol named)
    {
        if (named.IsTupleType && named.TupleUnderlyingType is { } underlying)
            named = underlying;
        if (!named.IsGenericType || named.IsUnboundGenericType)
            return named;

        var args = named.TypeArguments;
        ITypeSymbol[]? replaced = null;
        for (int i = 0; i < args.Length; i++)
        {
            ITypeSymbol arg = args[i];
            if (arg is INamedTypeSymbol argNamed)
            {
                INamedTypeSymbol normArg = NormalizeTupleNamedType(argNamed);
                if (!ReferenceEquals(normArg, argNamed))
                {
                    if (replaced is null)
                    {
                        replaced = new ITypeSymbol[args.Length];
                        for (int j = 0; j < i; j++) replaced[j] = args[j];
                    }
                    replaced[i] = normArg;
                    continue;
                }
            }
            if (replaced is not null)
                replaced[i] = arg;
        }
        return replaced is not null ? named.OriginalDefinition.Construct(replaced) : named;
    }

    private static ITypeSymbol NormalizeTupleType(Compilation compilation, ITypeSymbol type)
    {
        if (type is IArrayTypeSymbol arr)
        {
            ITypeSymbol elem = NormalizeTupleType(compilation, arr.ElementType);
            return ReferenceEquals(elem, arr.ElementType)
                ? arr
                : (arr.Rank == 1 && arr.IsSZArray
                    ? compilation.CreateArrayTypeSymbol(elem)
                    : compilation.CreateArrayTypeSymbol(elem, arr.Rank));
        }
        if (type is INamedTypeSymbol named)
        {
            if (named.IsTupleType && named.TupleUnderlyingType is { } underlying)
                named = underlying;
            if (!named.IsGenericType || named.IsUnboundGenericType)
                return named;
            var args = named.TypeArguments;
            ITypeSymbol[]? replaced = null;
            for (int i = 0; i < args.Length; i++)
            {
                ITypeSymbol normArg = NormalizeTupleType(compilation, args[i]);
                if (!ReferenceEquals(normArg, args[i]))
                {
                    if (replaced is null)
                    {
                        replaced = new ITypeSymbol[args.Length];
                        for (int j = 0; j < i; j++) replaced[j] = args[j];
                    }
                    replaced[i] = normArg;
                    continue;
                }
                if (replaced is not null)
                    replaced[i] = args[i];
            }
            return replaced is not null ? named.OriginalDefinition.Construct(replaced) : named;
        }
        return type;
    }

    internal static string FormatTypeNoTupleNames(ITypeSymbol type, bool includeNullable = false)
    {
        if (type is IArrayTypeSymbol arr)
        {
            string elem = FormatTypeNoTupleNames(arr.ElementType, includeNullable);
            string brackets = arr.Rank == 1 && arr.IsSZArray ? "[]" : "[" + new string(',', arr.Rank - 1) + "]";
            string suffix = includeNullable && arr.NullableAnnotation == NullableAnnotation.Annotated ? "?" : "";
            return elem + brackets + suffix;
        }
        if (type is INamedTypeSymbol named)
        {
            INamedTypeSymbol norm = NormalizeTupleNamedType(named);
            if (HasTupleOrValueTuple(norm))
            {
                return FormatNamedNoTupleNames(norm, includeNullable);
            }
            return norm.ToDisplayString(includeNullable ? NullableFullyQualifiedFormat : SymbolDisplayFormat.FullyQualifiedFormat);
        }
        return type.ToDisplayString(includeNullable ? NullableFullyQualifiedFormat : SymbolDisplayFormat.FullyQualifiedFormat);

        static bool HasTupleOrValueTuple(ITypeSymbol t)
        {
            if (t is IArrayTypeSymbol a) return HasTupleOrValueTuple(a.ElementType);
            if (t is not INamedTypeSymbol nt) return false;
            if (nt.IsTupleType || IsGenericValueTupleMetadataName(nt)) return true;
            if (nt.ContainingType is not null && HasTupleOrValueTuple(nt.ContainingType)) return true;
            for (int i = 0; i < nt.TypeArguments.Length; i++)
                if (HasTupleOrValueTuple(nt.TypeArguments[i])) return true;
            return false;
        }

        static string FormatNamedNoTupleNames(INamedTypeSymbol nt, bool withNullable)
        {
            if (nt.IsTupleType && nt.TupleUnderlyingType is { } u) nt = u;
            string prefix = nt.ContainingType is not null
                ? FormatNamedNoTupleNames(nt.ContainingType, withNullable: false) + "."
                : nt.ContainingNamespace.IsGlobalNamespace
                    ? "global::"
                    : nt.ContainingNamespace.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + ".";
            string args = nt.TypeArguments.Length > 0
                ? "<" + string.Join(", ", nt.TypeArguments.Select(a => FormatTypeNoTupleNames(a, withNullable))) + ">"
                : "";
            string suffix = withNullable && !nt.IsValueType && nt.NullableAnnotation == NullableAnnotation.Annotated ? "?" : "";
            return prefix + Escape(nt.Name) + args + suffix;
        }
    }

    private static bool IsKeyValuePairType(IModuleSymbol module, INamedTypeSymbol type) =>
        type.IsGenericType &&
        type.TypeArguments.Length == 2 &&
        IsFrameworkType(module, type.OriginalDefinition, "System.Collections.Generic.KeyValuePair`2");

    private static bool IsZeroArityValueTupleType(IModuleSymbol module, INamedTypeSymbol type) =>
        !type.IsGenericType &&
        IsFrameworkType(module, type, "System.ValueTuple");

    private static bool IsGenericValueTupleType(IModuleSymbol module, INamedTypeSymbol type)
    {
        if (type.IsTupleType && type.TupleUnderlyingType is { } underlying)
            type = underlying;
        if (!type.IsGenericType || type.Arity is < 1 or > 8)
            return false;
        string metaName = type.Arity switch
        {
            1 => "System.ValueTuple`1",
            2 => "System.ValueTuple`2",
            3 => "System.ValueTuple`3",
            4 => "System.ValueTuple`4",
            5 => "System.ValueTuple`5",
            6 => "System.ValueTuple`6",
            7 => "System.ValueTuple`7",
            8 => "System.ValueTuple`8",
            _ => ""
        };
        return IsFrameworkType(module, type.OriginalDefinition, metaName);
    }

    private static bool IsValidGenericValueTupleType(IModuleSymbol module, INamedTypeSymbol type)
    {
        if (type.IsTupleType && type.TupleUnderlyingType is { } underlying)
            type = underlying;
        if (!IsGenericValueTupleType(module, type))
            return false;
        if (type.Arity < 8)
            return true;
        if (type.TypeArguments[7] is not INamedTypeSymbol rest)
            return false;
        return IsZeroArityValueTupleType(module, rest) || IsValidGenericValueTupleType(module, rest);
    }

    private static bool IsGenericTupleType(IModuleSymbol module, INamedTypeSymbol type)
    {
        if (type.TypeKind != TypeKind.Class || !type.IsGenericType || type.Arity is < 1 or > 8)
            return false;
        string metaName = type.Arity switch
        {
            1 => "System.Tuple`1",
            2 => "System.Tuple`2",
            3 => "System.Tuple`3",
            4 => "System.Tuple`4",
            5 => "System.Tuple`5",
            6 => "System.Tuple`6",
            7 => "System.Tuple`7",
            8 => "System.Tuple`8",
            _ => ""
        };
        return IsFrameworkType(module, type.OriginalDefinition, metaName);
    }

    private static bool IsWellKnownTupleOrPairMetadataName(INamedTypeSymbol type)
    {
        if (type.IsTupleType && type.TupleUnderlyingType is { } underlying)
            type = underlying;
        if (type.ContainingType is not null || !type.IsGenericType)
            return false;
        if (type.Arity == 2 &&
            string.Equals(type.OriginalDefinition.MetadataName, "KeyValuePair`2", StringComparison.Ordinal) &&
            type.ContainingNamespace is
            {
                Name: "Generic",
                ContainingNamespace:
                {
                    Name: "Collections",
                    ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true }
                }
            })
        {
            return true;
        }
        if (type.Arity is >= 1 and <= 8 &&
            type.ContainingNamespace is { Name: "System", ContainingNamespace.IsGlobalNamespace: true })
        {
            string md = type.OriginalDefinition.MetadataName;
            return md is "ValueTuple`1" or "ValueTuple`2" or "ValueTuple`3" or "ValueTuple`4"
                or "ValueTuple`5" or "ValueTuple`6" or "ValueTuple`7" or "ValueTuple`8"
                or "Tuple`1" or "Tuple`2" or "Tuple`3" or "Tuple`4"
                or "Tuple`5" or "Tuple`6" or "Tuple`7" or "Tuple`8";
        }
        return false;
    }

    private static bool IsGenericValueTupleMetadataName(INamedTypeSymbol type)
    {
        if (type.IsTupleType && type.TupleUnderlyingType is { } underlying)
            type = underlying;
        return type.ContainingType is null &&
            type.IsGenericType &&
            type.Arity is >= 1 and <= 8 &&
            type.ContainingNamespace is { Name: "System", ContainingNamespace.IsGlobalNamespace: true } &&
            type.OriginalDefinition.MetadataName is "ValueTuple`1" or "ValueTuple`2" or "ValueTuple`3" or "ValueTuple`4"
                or "ValueTuple`5" or "ValueTuple`6" or "ValueTuple`7" or "ValueTuple`8";
    }

    private static IFieldSymbol[] GetValueTupleFields(INamedTypeSymbol model)
    {
        if (model.IsTupleType && model.TupleUnderlyingType is { } underlying)
            model = underlying;
        int arity = model.Arity;
        if (arity is < 1 or > 8)
            return [];
        var result = new IFieldSymbol[arity];
        for (int i = 0; i < arity; i++)
        {
            string fieldName = s_valueTupleFieldNames[i];
            IFieldSymbol? field = model.GetMembers(fieldName).OfType<IFieldSymbol>()
                .FirstOrDefault(f => !f.IsStatic && f.DeclaredAccessibility == Accessibility.Public);
            if (field is null)
                return [];
            result[i] = field;
        }
        return result;
    }

    private static bool IsExcludedBclStruct(IModuleSymbol module, INamedTypeSymbol type)
    {
        if (type.SpecialType == SpecialType.System_Void)
            return true;
        INamedTypeSymbol target = type.IsGenericType ? type.OriginalDefinition : type;
        if (target.ContainingType is not null)
            return false;
        var modCache = ModuleTypeCache.Get(module);
        return target.ContainingNamespace switch
        {
            { Name: "System", ContainingNamespace.IsGlobalNamespace: true } =>
                target.MetadataName switch
                {
                    "TypedReference" => modCache.IsFrameworkType(target, "System.TypedReference"),
                    "ArgIterator" => modCache.IsFrameworkType(target, "System.ArgIterator"),
                    "RuntimeArgumentHandle" => modCache.IsFrameworkType(target, "System.RuntimeArgumentHandle"),
                    "RuntimeTypeHandle" => modCache.IsFrameworkType(target, "System.RuntimeTypeHandle"),
                    "RuntimeMethodHandle" => modCache.IsFrameworkType(target, "System.RuntimeMethodHandle"),
                    "RuntimeFieldHandle" => modCache.IsFrameworkType(target, "System.RuntimeFieldHandle"),
                    "ModuleHandle" => modCache.IsFrameworkType(target, "System.ModuleHandle"),
                    "Memory`1" => modCache.IsFrameworkType(target, "System.Memory`1"),
                    "ReadOnlyMemory`1" => modCache.IsFrameworkType(target, "System.ReadOnlyMemory`1"),
                    _ => false,
                },
            { Name: "Threading", ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true } } =>
                string.Equals(target.MetadataName, "CancellationToken", StringComparison.Ordinal) &&
                modCache.IsFrameworkType(target, "System.Threading.CancellationToken"),
            { Name: "Tasks", ContainingNamespace: { Name: "Threading", ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true } } } =>
                target.MetadataName switch
                {
                    "ValueTask" => modCache.IsFrameworkType(target, "System.Threading.Tasks.ValueTask"),
                    "ValueTask`1" => modCache.IsFrameworkType(target, "System.Threading.Tasks.ValueTask`1"),
                    _ => false,
                },
            { Name: "InteropServices", ContainingNamespace: { Name: "Runtime", ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true } } } =>
                target.MetadataName switch
                {
                    "GCHandle" => modCache.IsFrameworkType(target, "System.Runtime.InteropServices.GCHandle"),
                    "GCHandle`1" => modCache.IsFrameworkType(target, "System.Runtime.InteropServices.GCHandle`1"),
                    "WeakGCHandle`1" => modCache.IsFrameworkType(target, "System.Runtime.InteropServices.WeakGCHandle`1"),
                    "PinnedGCHandle`1" => modCache.IsFrameworkType(target, "System.Runtime.InteropServices.PinnedGCHandle`1"),
                    _ => false,
                },
            { Name: "Numerics", ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true } } =>
                string.Equals(target.MetadataName, "Complex`1", StringComparison.Ordinal) &&
                modCache.IsFrameworkType(target, "System.Numerics.Complex`1"),
            _ => false,
        };
    }

    private static bool IsOpaqueFieldOnlyStruct(IAssemblySymbol coreAssembly, IModuleSymbol module, INamedTypeSymbol type)
    {
        if (type.TypeKind != TypeKind.Struct)
            return false;
        if (type.IsTupleType && type.TupleUnderlyingType is { } underlying)
            type = underlying;
        if (IsKeyValuePairType(module, type) || IsZeroArityValueTupleType(module, type) || IsGenericValueTupleType(module, type))
            return false;
        if (FindDirectAttributeOrSubclass(coreAssembly, type, ConverterAttr) is not null)
            return false;
        if (Find(coreAssembly, type, Root) is not null)
            return false;
        var facts = ModelSymbolCache.Get(type).GetCoreFacts(coreAssembly);
        if (facts.ExtensionDataMembers.Length != 0 ||
            facts.NamespaceDeclarationsMembers.Length != 0 ||
            facts.MixedContentMembers.Length != 0 ||
            facts.WildcardMembers.Length != 0)
            return false;
        for (int i = 0; i < facts.ReadableProperties.Length; i++)
        {
            if (GetKind(coreAssembly, facts.ReadableProperties[i]) is not null)
                return false;
        }
        if (facts.MappedFields.Length != 0 || facts.IncludedFields.Length != 0)
            return false;
        foreach (var field in AllFields(type))
        {
            if (!field.IsStatic && !field.IsConst)
                return true;
        }
        return false;
    }

    private static bool IsSupportedStructModel(IAssemblySymbol coreAssembly, IModuleSymbol module, INamedTypeSymbol type)
    {
        if (type.TypeKind != TypeKind.Struct || type.IsRefLikeType || type.SpecialType != SpecialType.None)
            return false;
        if (type.IsTupleType && type.TupleUnderlyingType is { } underlying)
            type = underlying;
        if (IsOpenGeneric(type) || type.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
            return false;
        if (type.ContainingType is null &&
            type.ContainingNamespace is { Name: "System", ContainingNamespace.IsGlobalNamespace: true } &&
            type.OriginalDefinition.MetadataName is "Nullable`1" or "Guid" or "DateTime" or "DateTimeOffset" or "TimeSpan"
                or "Half" or "Int128" or "UInt128" or "DateOnly" or "TimeOnly" or "Decimal"
                or "Boolean" or "Byte" or "SByte" or "Int16" or "UInt16" or "Int32" or "UInt32"
                or "Int64" or "UInt64" or "Single" or "Double" or "Char")
            return false;
        if (IsScalar(coreAssembly, type) || IsExcludedBclStruct(module, type) || IsCSharpUnion(module, type))
            return false;
        if (type.AllInterfaces.Any(i => i.SpecialType == SpecialType.System_Collections_IEnumerable) ||
            TryAsyncEnumerable(module, type, out _))
            return false;
        if (IsGenericValueTupleType(module, type))
            return IsValidGenericValueTupleType(module, type);
        return !IsOpaqueFieldOnlyStruct(coreAssembly, module, type);
    }

    private static bool IsFastEligibleModelKind(IAssemblySymbol coreAssembly, IModuleSymbol module, INamedTypeSymbol model) =>
        model.TypeKind is TypeKind.Class or TypeKind.Interface || IsSupportedStructModel(coreAssembly, module, model) || IsCSharpUnion(module, model);

    private static bool HasNonReadOnlyStructGetter(IAssemblySymbol coreAssembly, INamedTypeSymbol model)
    {
        if (model.TypeKind != TypeKind.Struct || model.IsReadOnly)
            return false;
        bool hasChoice = ModelSymbolCache.Get(model).GetCoreFacts(coreAssembly).HasChoiceProperties;
        if (hasChoice)
        {
            foreach (var p in model.GetMembers().OfType<IPropertySymbol>())
            {
                if (p.IsStatic || p.IsIndexer)
                    continue;
                if (p.GetMethod is { IsReadOnly: false })
                    return true;
            }
            return false;
        }
        foreach (var p in ReadableProperties(coreAssembly, model))
        {
            if (GetKind(coreAssembly, p) is null)
                continue;
            if (p.GetMethod is { IsReadOnly: false })
                return true;
        }
        return false;
    }

    private static string StructWriteParamMod(IAssemblySymbol coreAssembly, INamedTypeSymbol model)
    {
        if (model.TypeKind != TypeKind.Struct)
            return "";
        return HasNonReadOnlyStructGetter(coreAssembly, model) ? "ref " : "in ";
    }

    private static bool IsSupportedRootNullableStruct(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        ITypeSymbol rootType,
        INamedTypeSymbol? contextType,
        out INamedTypeSymbol? underlyingStruct)
    {
        underlyingStruct = null;
        if (!IsNullableValueType(rootType) || rootType is not INamedTypeSymbol nullable)
            return false;
        if (!IsAccessibleTypeTree(rootType, contextType))
            return false;
        if (nullable.TypeArguments[0] is not INamedTypeSymbol inner)
            return false;
        inner = NormalizeTupleNamedType(inner);
        if (IsScalar(coreAssembly, inner) || TryClassifyFastCollection(coreAssembly, module, rootType, out _, out _))
            return false;
        if (FindDirectAttributeOrSubclass(coreAssembly, inner, ConverterAttr) is not null ||
            IsCSharpUnion(module, inner) ||
            IsSupportedStructModel(coreAssembly, module, inner))
        {
            underlyingStruct = inner;
            return true;
        }
        return false;
    }

    private static bool IsExplicitMetadataNullableRoot(IAssemblySymbol coreAssembly, Dictionary<ITypeSymbol, int> requests, INamedTypeSymbol structModel)
    {
        foreach (var kv in requests)
        {
            if (kv.Value != 0 &&
                IsNullableValueType(kv.Key) &&
                UnwrapNullable(coreAssembly, kv.Key) is INamedTypeSymbol rawInner &&
                SymbolEqualityComparer.Default.Equals(NormalizeTupleNamedType(rawInner), structModel))
            {
                return true;
            }
        }
        return false;
    }

    private static bool HasNonPublicParameterlessStructCtor(INamedTypeSymbol model) =>
        model.TypeKind == TypeKind.Struct &&
        model.InstanceConstructors.Any(c => !c.IsImplicitlyDeclared && c.Parameters.Length == 0 && c.DeclaredAccessibility != Accessibility.Public);

    private static bool HasExplicitPublicParameterlessStructCtor(INamedTypeSymbol model) =>
        model.TypeKind == TypeKind.Struct &&
        model.InstanceConstructors.Any(c => !c.IsImplicitlyDeclared && c.Parameters.Length == 0 && c.DeclaredAccessibility == Accessibility.Public);

    private static bool StructNeedsUnsafeUnboxForMetadata(
        IAssemblySymbol coreAssembly,
        IModuleSymbol module,
        INamedTypeSymbol model,
        bool structural,
        bool contextPreserveInitOnly)
    {
        if (model.TypeKind != TypeKind.Struct || structural)
            return false;
        if (IsCSharpUnion(module, model) || FindDirectAttributeOrSubclass(coreAssembly, model, ConverterAttr) is not null)
            return false;
        if (IsGenericValueTupleType(module, model))
            return false;
        var facts = ModelSymbolCache.Get(model).GetCoreFacts(coreAssembly);
        if (facts.HasChoiceProperties)
            return true;
        for (int i = 0; i < facts.ExtensionDataMembers.Length; i++)
        {
            ISymbol ext = facts.ExtensionDataMembers[i];
            if (ext is IPropertySymbol ep)
            {
                if (NeedsUnsafeExtensionDataGetter(ep) || ep.GetMethod is { IsReadOnly: false } ||
                    (ep.SetMethod is not null && !IsErrorObsolete(ep.SetMethod)))
                    return true;
            }
            else if (ext is IFieldSymbol ef)
            {
                if (!ef.IsReadOnly || NeedsUnsafeExtensionDataField(ef))
                    return true;
            }
        }
        var ctor = ScalarConstructor(coreAssembly, module, model, out _, contextPreserveInitOnly);
        foreach (var p in ReadableProperties(coreAssembly, model))
        {
            if (GetKind(coreAssembly, p) is null)
                continue;
            if (NeedsUnsafeGetter(p) || p.GetMethod is { IsReadOnly: false })
                return true;
            bool bound = ConstructorBound(ctor, p);
            if (GetCreationHandling(coreAssembly, p) != 1 && !bound && HasWritableSetter(coreAssembly, p) &&
                (!p.SetMethod!.IsInitOnly || contextPreserveInitOnly))
                return true;
        }
        foreach (var f in AllMappedFields(coreAssembly, model))
        {
            if (GetFieldIgnoreCondition(coreAssembly, f, null, out _) == 1)
                continue;
            if (!f.IsReadOnly || (IsExplicitlyIncludedField(coreAssembly, f) && NeedsUnsafeField(f)))
                return true;
        }
        return false;
    }

    private static bool CanBindFrameworkUnsafeUnbox(IModuleSymbol module, (SemanticModel Model, int Position) binding, INamedTypeSymbol model)
    {
        var objectAssembly = binding.Model.Compilation.GetSpecialType(SpecialType.System_Object).ContainingAssembly;
        var unsafeType = objectAssembly.GetTypeByMetadataName("System.Runtime.CompilerServices.Unsafe") ??
            objectAssembly.ResolveForwardedType("System.Runtime.CompilerServices.Unsafe");
        if (unsafeType is null)
        {
            var definitions = module.ReferencedAssemblySymbols.Where(a => string.Equals(a.Identity.Name, "System.Runtime.CompilerServices.Unsafe", StringComparison.Ordinal) &&
                a.Identity.PublicKeyToken.SequenceEqual(new byte[] { 0xb0, 0x3f, 0x5f, 0x7f, 0x11, 0xd5, 0x0a, 0x3a }))
                .Select(a => a.GetTypeByMetadataName("System.Runtime.CompilerServices.Unsafe") ??
                    a.ResolveForwardedType("System.Runtime.CompilerServices.Unsafe"))
                .OfType<INamedTypeSymbol>().Distinct<INamedTypeSymbol>(SymbolEqualityComparer.Default).Take(2).ToArray();
            unsafeType = definitions.Length == 1 ? definitions[0] : null;
        }
        if (unsafeType is null || !IsFrameworkType(module, unsafeType, "System.Runtime.CompilerServices.Unsafe") ||
            !CanEmitType(binding, unsafeType) || !CanEmitType(binding, model))
            return false;
        var methods = unsafeType.GetMembers("Unbox").OfType<IMethodSymbol>().Where(m =>
            m.IsStatic && m.DeclaredAccessibility == Accessibility.Public && !m.IsVararg && !IsErrorObsolete(m) &&
            m.Arity == 1 && m.ReturnsByRef && !m.ReturnsByRefReadonly &&
            SymbolEqualityComparer.Default.Equals(m.ReturnType, m.TypeParameters[0]) &&
            m.TypeParameters[0].HasValueTypeConstraint && !m.TypeParameters[0].AllowsRefLikeType &&
            !m.TypeParameters[0].HasUnmanagedTypeConstraint && !m.TypeParameters[0].HasReferenceTypeConstraint &&
            m.TypeParameters[0].ConstraintTypes.All(t => SymbolEqualityComparer.Default.Equals(t,
                binding.Model.Compilation.GetSpecialType(SpecialType.System_ValueType))) &&
            m.Parameters.Length == 1 && m.Parameters[0].RefKind == RefKind.None &&
            !m.Parameters[0].IsOptional && !m.Parameters[0].IsParams &&
            m.Parameters[0].Type.SpecialType == SpecialType.System_Object).ToArray();
        if (methods.Length != 1) return false;
        string receiver = StructReceiver(model, "default(object)!");
        var invocation = SyntaxFactory.ParseExpression(receiver);
        return binding.Model.GetSpeculativeSymbolInfo(binding.Position, invocation, SpeculativeBindingOption.BindAsExpression).Symbol is IMethodSymbol bound &&
            SymbolEqualityComparer.Default.Equals(bound.OriginalDefinition, methods[0]) &&
            bound.ReturnsByRef && !bound.ReturnsByRefReadonly &&
            SymbolEqualityComparer.Default.Equals(bound.ReturnType, model);
    }

    private static bool HasUnsupportedIncludedMembersForFastPath(IAssemblySymbol coreAssembly, INamedTypeSymbol model, bool isRead)
    {
        var facts = ModelSymbolCache.Get(model).GetCoreFacts(coreAssembly);
        if (!facts.HasIncludedMembers)
            return false;
        // Non-public properties marked [XmlIncludeMember] require UnsafeAccessor — keep on Metadata path.
        for (int i = 0; i < facts.ReadableProperties.Length; i++)
        {
            var p = facts.ReadableProperties[i];
            if (IsExplicitlyIncludedProperty(coreAssembly, p) &&
                (p.GetMethod?.DeclaredAccessibility != Accessibility.Public ||
                 (isRead && p.SetMethod?.DeclaredAccessibility != Accessibility.Public)))
                return true;
        }
        // [XmlIncludeMember] fields are fast-path eligible only when public (and writable for read).
        for (int i = 0; i < facts.IncludedFields.Length; i++)
        {
            var f = facts.IncludedFields[i];
            if (f.DeclaredAccessibility != Accessibility.Public)
                return true;
            if (isRead && f.IsReadOnly)
                return true;
            if (TryGetFieldArrayInfo(coreAssembly, f, out _, out _, out _, out _) &&
                !(isRead ? CoreAssemblyCache.Get(coreAssembly).CanEmitComplexArrayFastRead : CoreAssemblyCache.Get(coreAssembly).CanEmitComplexArrayFastWrite))
                return true;
        }
        return false;
    }

    private static IFieldSymbol[] GetFastFieldsForModel(IAssemblySymbol coreAssembly, INamedTypeSymbol model)
    {
        if (IsGenericValueTupleMetadataName(model))
            return GetValueTupleFields(model);
        var facts = ModelSymbolCache.Get(model).GetCoreFacts(coreAssembly);
        if (facts.IncludedFields.Length == 0)
            return facts.MappedFields;
        if (facts.MappedFields.Length == 0)
            return facts.IncludedFields;
        var combined = new IFieldSymbol[facts.MappedFields.Length + facts.IncludedFields.Length];
        Array.Copy(facts.MappedFields, combined, facts.MappedFields.Length);
        Array.Copy(facts.IncludedFields, 0, combined, facts.MappedFields.Length, facts.IncludedFields.Length);
        return combined;
    }

    private static string FormatTypeForNonNullableGenericOwner(ITypeSymbol origType, ITypeSymbol closedType, INamedTypeSymbol owner)
    {
        if (!owner.IsGenericType)
            return FormatTypeNoTupleNames(closedType, includeNullable: true);
        return FormatCore(origType, closedType, includeOuterNullability: true);

        static string FormatCore(ITypeSymbol orig, ITypeSymbol closed, bool includeOuterNullability)
        {
            if (orig is ITypeParameterSymbol)
            {
                string baseType = FormatTypeNoTupleNames(closed, includeNullable: false);
                return includeOuterNullability && !closed.IsValueType && orig.NullableAnnotation == NullableAnnotation.Annotated
                    ? baseType + "?"
                    : baseType;
            }
            if (orig is IArrayTypeSymbol origArr && closed is IArrayTypeSymbol closedArr)
            {
                string elem = FormatCore(origArr.ElementType, closedArr.ElementType, includeOuterNullability: true);
                string brackets = closedArr.Rank == 1 && closedArr.IsSZArray ? "[]" : "[" + new string(',', closedArr.Rank - 1) + "]";
                string suffix = includeOuterNullability && origArr.NullableAnnotation == NullableAnnotation.Annotated ? "?" : "";
                return elem + brackets + suffix;
            }
            if (orig is INamedTypeSymbol origNamed && closed is INamedTypeSymbol closedNamed &&
                origNamed.IsGenericType && closedNamed.IsGenericType &&
                origNamed.TypeArguments.Length == closedNamed.TypeArguments.Length)
            {
                if (!ContainsTypeParameter(origNamed))
                    return FormatTypeNoTupleNames(closed, includeNullable: includeOuterNullability);
                INamedTypeSymbol normClosed = NormalizeTupleNamedType(closedNamed);
                INamedTypeSymbol normOrig = origNamed.IsTupleType && origNamed.TupleUnderlyingType is { } ou ? ou : origNamed;
                string prefix = normClosed.ContainingType is not null && normOrig.ContainingType is not null
                    ? FormatCore(normOrig.ContainingType, normClosed.ContainingType, includeOuterNullability: false) + "."
                    : normClosed.ContainingType is not null
                        ? FormatTypeNoTupleNames(normClosed.ContainingType, includeNullable: false) + "."
                        : normClosed.ContainingNamespace.IsGlobalNamespace
                            ? "global::"
                            : normClosed.ContainingNamespace.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + ".";
                string typeArgs = "";
                if (normClosed.TypeArguments.Length > 0)
                {
                    var argTexts = new string[normClosed.TypeArguments.Length];
                    for (int i = 0; i < argTexts.Length; i++)
                        argTexts[i] = FormatCore(normOrig.TypeArguments[i], normClosed.TypeArguments[i], includeOuterNullability: true);
                    typeArgs = "<" + string.Join(", ", argTexts) + ">";
                }
                string suffix = includeOuterNullability && !normClosed.IsValueType && origNamed.NullableAnnotation == NullableAnnotation.Annotated ? "?" : "";
                return prefix + Escape(normClosed.Name) + typeArgs + suffix;
            }
            return FormatTypeNoTupleNames(closed, includeNullable: includeOuterNullability);
        }

        static bool ContainsTypeParameter(ITypeSymbol t)
        {
            if (t is ITypeParameterSymbol) return true;
            if (t is IArrayTypeSymbol a) return ContainsTypeParameter(a.ElementType);
            if (t is INamedTypeSymbol n)
            {
                if (n.IsTupleType && n.TupleUnderlyingType is { } u) n = u;
                if (n.ContainingType is not null && ContainsTypeParameter(n.ContainingType)) return true;
                for (int i = 0; i < n.TypeArguments.Length; i++)
                    if (ContainsTypeParameter(n.TypeArguments[i])) return true;
            }
            return false;
        }
    }
}
