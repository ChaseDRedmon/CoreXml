using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace System.Text.Xml.SourceGeneration;

public sealed partial class XmlSerializerGenerator
{
    private static readonly byte[] s_publicKeyToken1 = [0x7c, 0xec, 0x85, 0xd7, 0xbe, 0xa7, 0x79, 0x8e];
    private static readonly byte[] s_publicKeyToken2 = [0xb0, 0x3f, 0x5f, 0x7f, 0x11, 0xd5, 0x0a, 0x3a];
    private static readonly byte[] s_publicKeyToken3 = [0xcc, 0x7b, 0x13, 0xff, 0xcd, 0x2d, 0xdd, 0x51];
    private static readonly byte[] s_publicKeyToken4 = [0xb7, 0x7a, 0x5c, 0x56, 0x19, 0x34, 0xe0, 0x89];

    private static bool SupportsDirectCapability(IAssemblySymbol coreAssembly, string memberName) =>
        CoreAssemblyCache.Get(coreAssembly).GetCapability("Direct:" + memberName, asm =>
            CoreAssemblyCache.Get(asm).GetType("System.Text.Xml.Serialization.Metadata.XmlTypeInfo")
                ?.GetMembers(memberName).OfType<IFieldSymbol>().SingleOrDefault() is
                { DeclaredAccessibility: Accessibility.Public, IsConst: true, Type.SpecialType: SpecialType.System_Boolean, ConstantValue: true });

    // Optional capability: a binding miss leaves the existing metadata expression untouched.
    private static string? DirectHandler(IAssemblySymbol coreAssembly, IModuleSymbol module,
        (SemanticModel Model, int Position) binding, INamedTypeSymbol model, bool contextPreserveInitOnly = false, int contextPropertyNamingPolicy = 0)
    {
        if (IsCSharpUnion(module, model)) return null;
        if (HasIncludedMembers(coreAssembly, model)) return null;
        if (HasAnyP7FFeature(coreAssembly, module, model, contextPropertyNamingPolicy)) return null;
        if (model.TypeKind != TypeKind.Class || !model.IsSealed || model.IsAbstract || model.IsRecord ||
            model.ContainingType is not null || model.IsGenericType || model.DeclaredAccessibility != Accessibility.Public ||
            model.BaseType?.SpecialType != SpecialType.System_Object ||
            model.AllInterfaces.Any(i => i.SpecialType == SpecialType.System_Collections_IEnumerable) ||
            AllMappedFields(coreAssembly, model).Length != 0 || UnmappedAttribute(model, coreAssembly) is not null ||
            ScalarConstructor(coreAssembly, module, model, out _, contextPreserveInitOnly) is not null ||
            model.InstanceConstructors.Any(c => Find(coreAssembly, c, Constructor) is not null) ||
            ModelSymbolCache.Get(model).GetCoreFacts(coreAssembly).HasXmlInclude ||
            AllProperties(model).Any(p => p.IsRequired || p.SetMethod?.IsInitOnly == true ||
                GetCreationHandling(coreAssembly, p) is not null || GetIgnoreCondition(coreAssembly, p) is not (null or 0 or 3)) ||
            AllFields(model).Any(f => f.IsRequired) ||
            ModelSymbolCache.Get(model).GetCoreFacts(coreAssembly).HasXmlOnCallback)
            return null;
        var zero = model.InstanceConstructors.FirstOrDefault(c => c.Parameters.Length == 0 &&
            c.DeclaredAccessibility == Accessibility.Public && !c.IsVararg && !IsErrorObsolete(c));
        if (zero is null || !CanEmitConstructor(coreAssembly, module, binding, model, zero)) return null;
        var allProperties = Properties(model);
        int propCount = 0;
        for (int i = 0; i < allProperties.Length; i++)
        {
            if (GetKind(coreAssembly, allProperties[i]) is not null)
                propCount++;
        }
        if (propCount == 0) return null;
        var properties = new IPropertySymbol[propCount];
        int propWriteIdx = 0;
        for (int i = 0; i < allProperties.Length; i++)
        {
            if (GetKind(coreAssembly, allProperties[i]) is not null)
                properties[propWriteIdx++] = allProperties[i];
        }
        string rootNamespace = GetRootNamespace(coreAssembly, model);
        bool defaultNamespace = rootNamespace.Length != 0;
        bool hasText = false;
        for (int i = 0; i < properties.Length; i++)
        {
            if (string.Equals(GetKind(coreAssembly, properties[i]), "Text", StringComparison.Ordinal))
            {
                hasText = true;
                break;
            }
        }
        for (int i = 0; i < properties.Length; i++)
        {
            var p = properties[i];
            var sk = ScalarKind(p);
            if (sk is SpecialType.System_Int64 or SpecialType.System_Decimal &&
                (defaultNamespace || hasText || !SupportsDirectCapability(coreAssembly, "SupportsDirectWideNumericHandlers")))
                return null;
            if (AdditionalIntegral(sk) &&
                (defaultNamespace || hasText || NullableScalar(p) || !SupportsDirectCapability(coreAssembly, "SupportsDirectIntegralWidthHandlers")))
                return null;
        }
        var modelAllProps = AllProperties(model);
        bool hasNullOmitted = false;
        for (int i = 0; i < modelAllProps.Length; i++)
        {
            var p = modelAllProps[i];
            if (GetIgnoreCondition(coreAssembly, p) != 3) continue;
            hasNullOmitted = true;
            if (defaultNamespace || hasText ||
                !properties.Contains(p, SymbolEqualityComparer.Default) ||
                !string.Equals(GetKind(coreAssembly, p), "Element", StringComparison.Ordinal) ||
                Find(coreAssembly, p, Required) is not null ||
                (p.Type.SpecialType != SpecialType.System_String && !NullableScalar(p)))
                return null;
        }
        if (hasNullOmitted && !SupportsDirectCapability(coreAssembly, "SupportsDirectNullOmissionHandlers"))
            return null;
        if (defaultNamespace && (!DirectNamespace(rootNamespace) || hasText ||
            !properties.Any(p => string.Equals(GetKind(coreAssembly, p), "Element", StringComparison.Ordinal)) ||
            properties.Any(p => string.Equals(GetKind(coreAssembly, p), "Attribute", StringComparison.Ordinal)
                ? GetNamespace(coreAssembly, p).Length != 0 || p.Type.SpecialType is not (SpecialType.System_Int32 or SpecialType.System_Boolean)
                : !DirectNamespace(GetNamespace(coreAssembly, p)) || NullableScalar(p)) ||
            !SupportsDirectCapability(coreAssembly, "SupportsDirectDefaultNamespaceHandlers")))
            return null;
        bool hasNullableAttr = false;
        for (int i = 0; i < properties.Length; i++)
        {
            var p = properties[i];
            if (string.Equals(GetKind(coreAssembly, p), "Attribute", StringComparison.Ordinal) && NullableScalar(p))
            {
                hasNullableAttr = true;
                if (defaultNamespace || hasText ||
                    ScalarKind(p) is not (SpecialType.System_Int32 or SpecialType.System_Boolean) ||
                    Find(coreAssembly, p, Required) is not null)
                    return null;
            }
        }
        if (hasNullableAttr && !SupportsDirectCapability(coreAssembly, "SupportsDirectNullableAttributeHandlers"))
            return null;
        if (properties.Length == 0 || properties.Any(p => p.RefKind != RefKind.None ||
            GetKind(coreAssembly, p) is not ("Element" or "Attribute" or "Text") ||
            (!defaultNamespace && GetNamespace(coreAssembly, p).Length != 0) ||
            (ScalarKind(p) is not (SpecialType.System_Int32 or SpecialType.System_Int64 or SpecialType.System_Decimal or SpecialType.System_Boolean or SpecialType.System_String) &&
                !AdditionalIntegral(ScalarKind(p))) ||
            (NullableScalar(p) && string.Equals(GetKind(coreAssembly, p), "Text", StringComparison.Ordinal)) ||
            (string.Equals(GetKind(coreAssembly, p), "Text", StringComparison.Ordinal) && p.Type.SpecialType != SpecialType.System_String) ||
            (hasText && string.Equals(GetKind(coreAssembly, p), "Attribute", StringComparison.Ordinal) && p.Type.SpecialType == SpecialType.System_String))) return null;
        if (hasText && (properties.Where(p => string.Equals(GetKind(coreAssembly, p), "Text", StringComparison.Ordinal)).Take(2).Count() != 1 ||
            properties.Any(p => string.Equals(GetKind(coreAssembly, p), "Element", StringComparison.Ordinal)) ||
            !SupportsDirectCapability(coreAssembly, "SupportsDirectTextHandlers")))
            return null;

        // Nullable elements use the same constructor but need explicit admission by the actual Core.
        if (properties.Any(p => NullableScalar(p) && string.Equals(GetKind(coreAssembly, p), "Element", StringComparison.Ordinal)) &&
            !SupportsDirectCapability(coreAssembly, "SupportsDirectNullableElementHandlers"))
            return null;

        // The original handler constructor also exists on older Core binaries, but their
        // metadata guard allows elements only. Don't emit the widened contract against them.
        if (properties.Any(p => string.Equals(GetKind(coreAssembly, p), "Attribute", StringComparison.Ordinal)) &&
            !SupportsDirectCapability(coreAssembly, "SupportsDirectAttributeHandlers"))
            return null;

        var compilation = binding.Model.Compilation;
        var core = CoreAssemblyCache.Get(coreAssembly);
        var writer = core.GetType("System.Text.Xml.Utf8XmlWriter");
        var info = core.GetType("System.Text.Xml.Serialization.Metadata.XmlTypeInfo`1");
        var propertyInfo = core.GetType("System.Text.Xml.Serialization.Metadata.XmlPropertyInfo");
        var framework = compilation.GetSpecialType(SpecialType.System_Object).ContainingAssembly;
        INamedTypeSymbol? Framework(string name) => framework.GetTypeByMetadataName(name) ?? framework.ResolveForwardedType(name);
        var action = Framework("System.Action`2");
        var func = Framework("System.Func`1");
        if (writer is not { TypeKind: TypeKind.Class, DeclaredAccessibility: Accessibility.Public, IsSealed: true } ||
            info is null || propertyInfo is null || action is not { TypeKind: TypeKind.Delegate } ||
            func is not { TypeKind: TypeKind.Delegate } ||
            IsErrorObsolete(writer) || IsErrorObsolete(action) || IsErrorObsolete(func) ||
            !IsFrameworkType(module, action, "System.Action`2") || !IsFrameworkType(module, func, "System.Func`1") ||
            !CanEmitType(binding, writer) ||
            !CanEmitType(binding, action.Construct(writer, model))) return null;
        var text = compilation.GetSpecialType(SpecialType.System_String);
        if (hasText)
        {
            // Null text has no ordinary wire representation. Bind the actual Core's error constructor,
            // including all optional arguments explicitly, before emitting a handler that can throw it.
            var failure = coreAssembly.GetTypeByMetadataName("System.Text.Xml.XmlProcessingException");
            var exception = Framework("System.Exception");
            var integer = compilation.GetSpecialType(SpecialType.System_Int32);
            var constructor = Bound(SyntaxFactory.ParseExpression("new global::System.Text.Xml.XmlProcessingException(\"\", null, 0, 0, null)"));
            if (failure is not { TypeKind: TypeKind.Class, DeclaredAccessibility: Accessibility.Public } || exception is null ||
                !SymbolEqualityComparer.Default.Equals(failure.BaseType, exception) || !IsFrameworkType(module, exception, "System.Exception") ||
                !CanEmitType(binding, failure) || IsErrorObsolete(failure) ||
                constructor is not { MethodKind: MethodKind.Constructor, DeclaredAccessibility: Accessibility.Public, IsVararg: false } ||
                IsErrorObsolete(constructor) || !SymbolEqualityComparer.Default.Equals(constructor.ContainingType, failure) ||
                !constructor.Parameters.All(p => p.RefKind == RefKind.None && !p.IsParams) ||
                !constructor.Parameters.Select(p => p.Type).SequenceEqual(new ITypeSymbol[] { text, exception, integer, integer, text }, SymbolEqualityComparer.Default))
                return null;
        }
        const string invariant = "global::System.Globalization.CultureInfo.InvariantCulture";
        const string invariantNumber = "global::System.Globalization.NumberFormatInfo.InvariantInfo";
        var formats = new Dictionary<SpecialType, IMethodSymbol>();
        var seenKinds = new HashSet<SpecialType>();
        for (int i = 0; i < properties.Length; i++)
        {
            var kind = ScalarKind(properties[i]);
            if ((kind is not (SpecialType.System_Int32 or SpecialType.System_Int64 or SpecialType.System_Decimal) && !AdditionalIntegral(kind)) ||
                !seenKinds.Add(kind))
                continue;
            var scalar = compilation.GetSpecialType(kind);
            string scalarName = kind switch
            {
                SpecialType.System_Int32 => "System.Int32", SpecialType.System_Int64 => "System.Int64",
                SpecialType.System_SByte => "System.SByte", SpecialType.System_Byte => "System.Byte",
                SpecialType.System_Int16 => "System.Int16", SpecialType.System_UInt16 => "System.UInt16",
                SpecialType.System_UInt32 => "System.UInt32", SpecialType.System_UInt64 => "System.UInt64",
                _ => "System.Decimal"
            };
            string cultureName = kind == SpecialType.System_Decimal ? "System.Globalization.NumberFormatInfo" : "System.Globalization.CultureInfo";
            string invariantExpression = kind == SpecialType.System_Decimal ? invariantNumber : invariant;
            var provider = Framework("System.IFormatProvider");
            var culture = Framework(cultureName);
            if (!FormatterType(scalar, scalarName) ||
                provider is not { TypeKind: TypeKind.Interface } || !FormatterType(provider, "System.IFormatProvider") ||
                culture is not { TypeKind: TypeKind.Class } || !FormatterType(culture, cultureName) ||
                !culture.AllInterfaces.Contains(provider, SymbolEqualityComparer.Default) ||
                binding.Model.GetSpeculativeSymbolInfo(binding.Position, SyntaxFactory.ParseExpression(invariantExpression),
                    SpeculativeBindingOption.BindAsExpression).Symbol is not IPropertySymbol invariantProperty ||
                !SymbolEqualityComparer.Default.Equals(invariantProperty.ContainingType, culture) ||
                !SymbolEqualityComparer.Default.Equals(invariantProperty.Type, culture) ||
                invariantProperty.DeclaredAccessibility != Accessibility.Public || !invariantProperty.IsStatic ||
                invariantProperty.IsIndexer || invariantProperty.RefKind != RefKind.None || IsErrorObsolete(invariantProperty) ||
                invariantProperty.GetMethod is not { IsStatic: true, MethodKind: MethodKind.PropertyGet, Parameters.Length: 0 } getter ||
                !Ordinary(getter) || !SymbolEqualityComparer.Default.Equals(getter.ReturnType, culture)) return null;
            string keyword = kind switch
            {
                SpecialType.System_Int32 => "int", SpecialType.System_Int64 => "long",
                SpecialType.System_SByte => "sbyte", SpecialType.System_Byte => "byte",
                SpecialType.System_Int16 => "short", SpecialType.System_UInt16 => "ushort",
                SpecialType.System_UInt32 => "uint", SpecialType.System_UInt64 => "ulong",
                _ => "decimal"
            };
            var format = Bound(SyntaxFactory.ParseExpression("default(" + keyword + ").ToString(" + invariantExpression + ")"));
            if (format is null || !Ordinary(format) || format.MethodKind != MethodKind.Ordinary || format.IsStatic ||
                !SymbolEqualityComparer.Default.Equals(format.ContainingType, scalar) ||
                !SymbolEqualityComparer.Default.Equals(format.ReturnType, text) || format.Parameters.Length != 1 ||
                !SymbolEqualityComparer.Default.Equals(format.Parameters[0].Type, provider)) return null;
            formats.Add(kind, format);
        }
        var members = compilation.GetSpecialType(SpecialType.System_Collections_Generic_IEnumerable_T).Construct(propertyInfo);
        ITypeSymbol[] expected = [text, func.Construct(model), members, text, action.Construct(writer, model)];
        IMethodSymbol? matchedCtor = null;
        foreach (var c in info.Construct(model).InstanceConstructors)
        {
            if (Ordinary(c) && expected.SequenceEqual(c.Parameters.Select(p => p.Type), SymbolEqualityComparer.Default))
            {
                if (matchedCtor is not null) return null;
                matchedCtor = c;
            }
        }
        if (matchedCtor is null) return null;
        string full = model.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        string writerName = writer.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        bool needsAttribute = defaultNamespace || properties.Any(p => p.Type.SpecialType == SpecialType.System_String || NullableScalar(p) || string.Equals(GetKind(coreAssembly, p), "Attribute", StringComparison.Ordinal));
        foreach (string name in needsAttribute ? new[] { "StartElement", "Text", "EndElement", "Attribute" } : new[] { "StartElement", "Text", "EndElement" })
        {
            var call = SyntaxFactory.ParseExpression("default(" + writerName + ")!." + name +
                (string.Equals(name, "EndElement", StringComparison.Ordinal) ? "()" : string.Equals(name, "Attribute", StringComparison.Ordinal) ? "(\"\", \"\")" : "(\"\")"));
            if (Bound(call) is not { } method || !Ordinary(method) || method.MethodKind != MethodKind.Ordinary || method.IsStatic || !method.ReturnsVoid ||
                !SymbolEqualityComparer.Default.Equals(method.ContainingType, writer) ||
                !method.Parameters.Select(p => p.Type).SequenceEqual(string.Equals(name, "EndElement", StringComparison.Ordinal) ? Array.Empty<ITypeSymbol>() : string.Equals(name, "Attribute", StringComparison.Ordinal) ? new ITypeSymbol[] { text, text } : new ITypeSymbol[] { text }, SymbolEqualityComparer.Default))
                return null;
        }
        var b = new StringBuilder("static (" + writerName + " writer, " + full + " value) => { writer.StartElement(");
        b.Append(Literal(GetRoot(coreAssembly, model))).Append(");");
        bool rootNamespaceWritten = false;
        // Ordinary binding evaluates all attributes before content, preserving the metadata order within each group.
        foreach (var property in properties.OrderBy(p => !string.Equals(GetKind(coreAssembly, p), "Attribute", StringComparison.Ordinal))
                     .ThenBy(p => Find(coreAssembly, p, PropertyOrder)?.ConstructorArguments.FirstOrDefault().Value as int? ?? 0))
        {
            string access = "default(" + full + ")!." + Escape(property.Name);
            if (!SymbolEqualityComparer.Default.Equals(property, binding.Model.GetSpeculativeSymbolInfo(binding.Position,
                SyntaxFactory.ParseExpression(access), SpeculativeBindingOption.BindAsExpression).Symbol)) return null;
            bool isString = property.Type.SpecialType == SpecialType.System_String;
            bool nullable = NullableScalar(property);
            SpecialType scalarKind = ScalarKind(property);
            string formatProvider = scalarKind == SpecialType.System_Decimal ? invariantNumber : invariant;
            if (formats.TryGetValue(scalarKind, out var format) &&
                !SymbolEqualityComparer.Default.Equals(format,
                    Bound(SyntaxFactory.ParseExpression(access + (nullable ? ".Value" : "") + ".ToString(" + formatProvider + ")")))) return null;
            if (defaultNamespace && !rootNamespaceWritten && !string.Equals(GetKind(coreAssembly, property), "Attribute", StringComparison.Ordinal))
            {
                b.Append("writer.Attribute(\"xmlns\", ").Append(Literal(rootNamespace)).Append("); ");
                rootNamespaceWritten = true;
            }
            // Match ordinary serialization: evaluate the getter once, before emitting its member.
            b.Append("{ var member = value.").Append(Escape(property.Name)).Append("; ");
            string name = Literal(GetMemberName(coreAssembly, property));
            if (string.Equals(GetKind(coreAssembly, property), "Attribute", StringComparison.Ordinal))
            {
                if (isString || nullable) b.Append("if (member is not null) ");
                string attributeValue = nullable ? "member.Value" : "member";
                b.Append("writer.Attribute(").Append(name).Append(", ").Append(scalarKind switch
                {
                    SpecialType.System_String => attributeValue,
                    SpecialType.System_Boolean => attributeValue + " ? \"true\" : \"false\"",
                    _ => attributeValue + ".ToString(" + formatProvider + ")"
                }).Append("); }");
                continue;
            }
            if (string.Equals(GetKind(coreAssembly, property), "Text", StringComparison.Ordinal))
            {
                b.Append("if (member is null) global::System.Text.Xml.Internal.XmlThrowHelper.ThrowNullTextMember(")
                    .Append(Literal(GetMemberName(coreAssembly, property)))
                    .Append("); writer.Text(member); }");
                continue;
            }
            bool omitNull = GetIgnoreCondition(coreAssembly, property) == 3;
            if (omitNull) b.Append("if (member is not null) { ");
            b.Append("writer.StartElement(").Append(name).Append("); ");
            string memberNamespace = GetNamespace(coreAssembly, property);
            string declaration = defaultNamespace && !string.Equals(memberNamespace, rootNamespace
, StringComparison.Ordinal) ? "writer.Attribute(\"xmlns\", " + Literal(memberNamespace) + "); " : "";
            if (omitNull)
            {
                // Stock-aligned empty-content spelling (#392): a non-null string whose value formats to ""
                // stages no text, so EndElement self-closes; member is guaranteed non-null under omitNull.
                b.Append(isString ? "if (member.Length > 0) writer.Text(member);" : scalarKind == SpecialType.System_Boolean
                    ? "writer.Text(member.Value ? \"true\" : \"false\");"
                    : "writer.Text(member.Value.ToString(" + formatProvider + "));");
            }
            else if (isString)
            {
                // Stock-aligned empty-content spelling (#392, oracle runs 1-3): a non-null string whose value
                // formats to "" stages no text so the element self-closes; null still writes xsi:nil as before.
                if (declaration.Length == 0)
                    b.Append("if (member is not null) { if (member.Length > 0) writer.Text(member); } else { writer.Attribute(\"xsi:nil\", \"true\"); writer.Attribute(\"xmlns:xsi\", \"http://www.w3.org/2001/XMLSchema-instance\"); }");
                else
                    b.Append("if (member is not null) { ").Append(declaration).Append("if (member.Length > 0) writer.Text(member); } else { writer.Attribute(\"xsi:nil\", \"true\"); writer.Attribute(\"xmlns:xsi\", \"http://www.w3.org/2001/XMLSchema-instance\"); ").Append(declaration).Append('}');
            }
            else if (nullable)
            {
                b.Append("if (member is { } scalar) writer.Text(")
                    .Append(scalarKind == SpecialType.System_Boolean ? "scalar ? \"true\" : \"false\"" : "scalar.ToString(" + formatProvider + ")")
                    .Append("); else { writer.Attribute(\"xsi:nil\", \"true\"); writer.Attribute(\"xmlns:xsi\", \"http://www.w3.org/2001/XMLSchema-instance\"); }");
            }
            else if (scalarKind == SpecialType.System_Boolean)
                b.Append(declaration).Append("writer.Text(member ? \"true\" : \"false\");");
            else
                b.Append(declaration).Append("writer.Text(member.ToString(").Append(formatProvider).Append("));");
            b.Append(" writer.EndElement(); }");
            if (omitNull) b.Append(" }");
        }
        b.Append("writer.EndElement(); }");
        string handler = b.ToString();
        var creation = SyntaxFactory.ParseExpression("new global::System.Text.Xml.Serialization.Metadata.XmlTypeInfo<" + full + ">(" +
            Literal(GetRoot(coreAssembly, model)) + ", static () => new " + full +
            "(), new global::System.Text.Xml.Serialization.Metadata.XmlPropertyInfo[0], " + Literal(rootNamespace) + ", " + handler + ")");
        return SymbolEqualityComparer.Default.Equals(matchedCtor, Bound(creation)) ? handler : null;

        static bool DirectNamespace(string uri) => uri is not ("http://www.w3.org/XML/1998/namespace" or "http://www.w3.org/2000/xmlns/") &&
            uri.All(static c => c is >= '!' and <= '~');
        static bool AdditionalIntegral(SpecialType kind) => kind is SpecialType.System_SByte or SpecialType.System_Byte or
            SpecialType.System_Int16 or SpecialType.System_UInt16 or SpecialType.System_UInt32 or SpecialType.System_UInt64;
        static bool NullableScalar(IPropertySymbol p) => p.Type is INamedTypeSymbol
            { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T };
        static SpecialType ScalarKind(IPropertySymbol p) => NullableScalar(p)
            ? ((INamedTypeSymbol)p.Type).TypeArguments[0].SpecialType : p.Type.SpecialType;

        // References remain trusted inputs, not authenticated publishers. Require genuine framework
        // definitions and their exact global spellings, never a source or name-only formatter.
        bool FormatterType(INamedTypeSymbol type, string name) =>
            SymbolEqualityComparer.Default.Equals(type, Framework(name)) && IsFrameworkType(module, type, name) &&
            !type.Locations.Any(l => l.IsInSource) && !IsErrorObsolete(type) && CanEmitType(binding, type) &&
            type.ContainingAssembly.Identity.Name is ("System.Runtime" or "System.Private.CoreLib" or "mscorlib" or "System.Globalization" or "netstandard") &&
            (type.ContainingAssembly.Identity.PublicKeyToken.SequenceEqual(s_publicKeyToken1) ||
             type.ContainingAssembly.Identity.PublicKeyToken.SequenceEqual(s_publicKeyToken2) ||
             type.ContainingAssembly.Identity.PublicKeyToken.SequenceEqual(s_publicKeyToken3) ||
             type.ContainingAssembly.Identity.PublicKeyToken.SequenceEqual(s_publicKeyToken4));
        IMethodSymbol? Bound(ExpressionSyntax expression) => binding.Model.GetSpeculativeSymbolInfo(binding.Position,
            expression, SpeculativeBindingOption.BindAsExpression).Symbol as IMethodSymbol;
        static bool Ordinary(IMethodSymbol method) => method.DeclaredAccessibility == Accessibility.Public &&
            !method.IsVararg && method.Arity == 0 && !method.ReturnsByRef && !method.ReturnsByRefReadonly && !IsErrorObsolete(method) &&
            method.Parameters.All(p => p.RefKind == RefKind.None && !p.IsOptional && !p.IsParams);
    }
}
