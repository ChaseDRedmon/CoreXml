using System.Buffers;
using System.Collections.Concurrent;
using System.IO.Pipelines;
using System.Runtime.CompilerServices;
using System.Text;
using CoreXml.Internal;

namespace CoreXml.Serialization;

[AttributeUsage(AttributeTargets.Class, AllowMultiple = true)]
public sealed class XmlSerializableAttribute : Attribute
{
    public XmlSerializableAttribute(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        Type = type;
    }

    public Type Type { get; }
    /// <summary>Logical C# metadata-property name; null uses the model name. Does not change XML names.</summary>
    /// <remarks>Property and get_ accessor names must not match existing or reserved context members;
    /// method signatures are not considered. Invalid names or conflicts produce generator diagnostics.</remarks>
    public string? TypeInfoPropertyName { get; set; }
    /// <summary>Default inherits this class's mode; Metadata supplies contracts for both reading and writing.</summary>
    public XmlSourceGenerationMode GenerationMode { get; set; }
    /// <summary>Opts this registration into bounded mutable scalar-property struct metadata. False preserves opaque-value behavior.</summary>
    /// <remarks>Requires a public top-level nongeneric ordinary struct with implicit construction.
    /// Does not discover nested structs or provide nullable adapters.</remarks>
    public bool StructuralStruct { get; set; }
}

/// <summary>Controls replacement or bounded existing-list population for a property.</summary>
public enum XmlObjectCreationHandling { Replace = 0, Populate = 1 }

/// <summary>Opts a property into bounded existing List&lt;int&gt; population.</summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class XmlObjectCreationHandlingAttribute : Attribute
{
    public XmlObjectCreationHandlingAttribute(XmlObjectCreationHandling handling)
    {
        if (!Enum.IsDefined(handling)) throw new ArgumentOutOfRangeException(nameof(handling));
        Handling = handling;
    }
    public XmlObjectCreationHandling Handling { get; }
}

/// <summary>Member ignore conditions; global write defaults support only Never, WhenWritingDefault and WhenWritingNull.</summary>
public enum XmlIgnoreCondition
{
    Never = 0,
    /// <summary>Excludes the entire property through XmlIgnoreAttribute; not a global or manual metadata write condition.</summary>
    Always = 1,
    WhenWritingDefault = 2,
    WhenWritingNull = 3,
    /// <summary>Omits optional element/attribute output after the getter and write predicate; reads are unchanged.</summary>
    WhenWriting = 4,
    /// <summary>Consumes element/attribute input without binding it; required and creator-associated members are unsupported.</summary>
    WhenReading = 5
}

/// <summary>Compile-time generation requests. Default currently emits metadata; no optimized writer is implemented.</summary>
[Flags]
public enum XmlSourceGenerationMode
{
    Default = 0,
    Metadata = 1,
    /// <summary>Reserved optimized-writing request; the generator currently reports CXMLG004 for this bit.</summary>
    Serialization = 2
}

/// <summary>Built-in naming policies; values match the corresponding serializer policy identifiers.</summary>
public enum XmlKnownNamingPolicy
{
    Unspecified = 0,
    CamelCase = 1,
    SnakeCaseLower = 2,
    SnakeCaseUpper = 3,
    KebabCaseLower = 4,
    KebabCaseUpper = 5,
    PascalCase = 6
}

/// <summary>Selects a naming policy for implicit XML member local names at the type or member level.</summary>
/// <remarks>Explicit <see cref="XmlElementAttribute"/> and <see cref="XmlAttributeAttribute"/> names always take precedence over naming policies.
/// Member-level attributes take precedence over type-level attributes, which take precedence over <see cref="XmlSerializerOptions.PropertyNamingPolicy"/>.</remarks>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Interface, AllowMultiple = false)]
public class XmlNamingPolicyAttribute : Attribute
{
    public XmlNamingPolicy NamingPolicy { get; }

    public XmlNamingPolicyAttribute(XmlKnownNamingPolicy namingPolicy)
    {
        NamingPolicy = ResolveNamingPolicy(namingPolicy);
    }

    protected XmlNamingPolicyAttribute(XmlNamingPolicy namingPolicy)
    {
        ArgumentNullException.ThrowIfNull(namingPolicy);
        NamingPolicy = namingPolicy;
    }

    internal static XmlNamingPolicy ResolveNamingPolicy(XmlKnownNamingPolicy namingPolicy) => namingPolicy switch
    {
        XmlKnownNamingPolicy.CamelCase => XmlNamingPolicy.CamelCase,
        XmlKnownNamingPolicy.SnakeCaseLower => XmlNamingPolicy.SnakeCaseLower,
        XmlKnownNamingPolicy.SnakeCaseUpper => XmlNamingPolicy.SnakeCaseUpper,
        XmlKnownNamingPolicy.KebabCaseLower => XmlNamingPolicy.KebabCaseLower,
        XmlKnownNamingPolicy.KebabCaseUpper => XmlNamingPolicy.KebabCaseUpper,
        XmlKnownNamingPolicy.PascalCase => XmlNamingPolicy.PascalCase,
        _ => throw new ArgumentOutOfRangeException(nameof(namingPolicy))
    };
}

/// <summary>Controls registrations on this class; does not register types or create an empty context.</summary>
/// <remarks>Explicit runtime settings configure lazy defaults for zero/null context construction, not non-null supplied options.
/// Omitted settings retain General defaults; values are validated by the generator. Does not enable external XML resources.</remarks>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class XmlSourceGenerationOptionsAttribute : Attribute
{
    public XmlSourceGenerationMode GenerationMode { get; set; }
    /// <summary>Sets the default options' XML edition; supplied runtime options remain authoritative.</summary>
    public Xml10Edition XmlEdition { get; set; } = Xml10Edition.Fifth;
    /// <summary>Sets the default options' XML version (<see cref="XmlVersion.Xml10"/> or <see cref="XmlVersion.Xml11"/>); supplied runtime options remain authoritative.</summary>
    public XmlVersion XmlVersion { get; set; } = XmlVersion.Xml10;
    public XmlKnownNamingPolicy DictionaryKeyPolicy { get; set; }
    /// <summary>Transforms implicit XML member local names across the generated context unless overridden by explicit names or <see cref="XmlNamingPolicyAttribute"/>.</summary>
    public XmlKnownNamingPolicy PropertyNamingPolicy { get; set; }
    public bool WriteIndented { get; set; }
    public char IndentCharacter { get; set; } = ' ';
    public int IndentSize { get; set; } = 2;
    public string? NewLine { get; set; } = Environment.NewLine;
    public bool IgnoreNullValues { get; set; }
    public XmlIgnoreCondition DefaultIgnoreCondition { get; set; }
    public bool AllowDtd { get; set; }
    public int MaxDepth { get; set; } = 64;
    /// <summary>Positive reader quota in UTF16 character units, not bytes or an output limit.</summary>
    public long MaxCharactersInDocument { get; set; } = 16 * 1024 * 1024;
    /// <summary>Positive reader quota for expanded entity characters; external resources remain prohibited.</summary>
    public long MaxCharactersFromEntities { get; set; } = 1024 * 1024;
    public XmlUnmappedMemberHandling UnmappedMemberHandling { get; set; }
    /// <summary>Folds ordinary-member local names on read, not XML syntax or namespace URIs.</summary>
    public bool PropertyNameCaseInsensitive { get; set; }
    /// <summary>Requires metadata-declared constructor arguments on read; omitted settings retain false.</summary>
    public bool RespectRequiredConstructorParameters { get; set; }
    /// <summary>Checks member nullable metadata; omitted settings retain false, and supplied options remain authoritative.</summary>
    public bool RespectNullableAnnotations { get; set; }
    /// <summary>Infers polymorphic derived types from C# 15 <c>closed</c> hierarchies across the context unless opted out per type.</summary>
    public bool InferClosedTypePolymorphism { get; set; }
    /// <summary>Preserves constructor/property-initializer defaults for omitted <see langword="init"/>-only properties by invoking their setters only when present in XML; defaults to false to preserve legacy XML seed-overwrite behavior.</summary>
    public bool PreserveInitOnlyPropertyDefaults { get; set; }
    /// <summary>Applies <see cref="System.ComponentModel.DefaultValueAttribute"/> values to omitted members on deserialization; defaults to false.</summary>
    public bool ApplyDefaultValuesOnRead { get; set; }
    /// <summary>Enables WCF <see cref="System.Runtime.Serialization.DataContractAttribute"/> / <see cref="System.Runtime.Serialization.DataMemberAttribute"/> contract discovery and wire format in the generated context; defaults to false.</summary>
    public bool UseDataContractAttributes { get; set; }
    /// <summary>When <see cref="UseDataContractAttributes"/> is enabled, preserves references for all reference types using <c>z:Id</c>/<c>z:Ref</c>; defaults to false (preserving only <c>[DataContract(IsReference = true)]</c> types).</summary>
    public bool PreserveObjectReferences { get; set; }
}

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct)]
public sealed class XmlRootAttribute : Attribute
{
    public XmlRootAttribute(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        Name = name;
    }

    public string Name { get; }
    public string Namespace { get; set; } = "";
}

[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field, AllowMultiple = true)]
public sealed class XmlElementAttribute : Attribute
{
    public XmlElementAttribute()
    {
        Name = "";
    }

    public XmlElementAttribute(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        Name = name;
    }

    public XmlElementAttribute(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        Name = "";
        Type = type;
    }

    public XmlElementAttribute(string name, Type type)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(type);
        Name = name;
        Type = type;
    }

    public string Name { get; }
    public string Namespace { get; set; } = "";
    public Type? Type { get; set; }
    /// <summary>
    /// When <see langword="true"/> on a non-dictionary collection member, serializes and deserializes
    /// items directly as repeated sibling elements with <see cref="Name"/> and <see cref="Namespace"/>
    /// instead of wrapping them in an outer collection element.
    /// </summary>
    public bool IsUnwrapped { get; set; }
}

/// <summary>Links an XML choice member to a companion enum (or enum collection) member that disambiguates branches sharing the same CLR type.</summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field, AllowMultiple = false)]
public sealed class XmlChoiceIdentifierAttribute : Attribute
{
    public XmlChoiceIdentifierAttribute() { }
    public XmlChoiceIdentifierAttribute(string memberName) => MemberName = memberName;
    public string? MemberName { get; set; }
}

/// <summary>Overrides the XML wire name emitted and accepted for an enumeration member.</summary>
[AttributeUsage(AttributeTargets.Field, AllowMultiple = false)]
public sealed class XmlEnumAttribute : Attribute
{
    public XmlEnumAttribute() { }
    public XmlEnumAttribute(string? name) => Name = name;
    public string? Name { get; set; }
}

/// <summary>Configures the outer XML element name, namespace, and nullability of a collection member.</summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field, AllowMultiple = false)]
public sealed class XmlArrayAttribute : Attribute
{
    public XmlArrayAttribute() { }
    public XmlArrayAttribute(string? elementName) => ElementName = elementName;
    public string? ElementName { get; set; }
    public string? Namespace { get; set; }
    public bool IsNullable { get; set; } = true;
}

/// <summary>Configures collection item element name, namespace, concrete type, nullability, and nesting level.</summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field, AllowMultiple = true)]
public sealed class XmlArrayItemAttribute : Attribute
{
    public XmlArrayItemAttribute() { }
    public XmlArrayItemAttribute(string? elementName) => ElementName = elementName;
    public XmlArrayItemAttribute(Type? type) => Type = type;
    public XmlArrayItemAttribute(string? elementName, Type? type)
    {
        ElementName = elementName;
        Type = type;
    }
    public string? ElementName { get; set; }
    public string? Namespace { get; set; }
    public Type? Type { get; set; }
    public bool IsNullable { get; set; } = true;
    public int NestingLevel { get; set; }
}

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Interface, AllowMultiple = true)]
public sealed class XmlIncludeAttribute : Attribute
{
    public XmlIncludeAttribute(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        Type = type;
    }

    public Type Type { get; }
}

[AttributeUsage(AttributeTargets.Property)]
public sealed class XmlAttributeAttribute : Attribute
{
    public XmlAttributeAttribute(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        Name = name;
    }

    public string Name { get; }
    public string Namespace { get; set; } = "";
}

[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field)]
public sealed class XmlTextAttribute : Attribute
{
    public XmlTextAttribute() { }
    public XmlTextAttribute(Type? type) => Type = type;
    public Type? Type { get; }
}

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Interface, AllowMultiple = false)]
public sealed class XmlIgnoreAttribute : Attribute
{
    /// <summary>Always excludes the member (invalid at the type level); other conditions set member or type-level omission behavior.</summary>
    public XmlIgnoreCondition Condition { get; set; } = XmlIgnoreCondition.Always;
}

/// <summary>Specifies a custom <see cref="XmlConverter"/> or <see cref="XmlConverterFactory"/> (including open generic converters) on a type or member.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Enum | AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Interface, AllowMultiple = false)]
public class XmlConverterAttribute : Attribute
{
    [System.Diagnostics.CodeAnalysis.DynamicallyAccessedMembers(System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)]
    public Type? ConverterType { get; }

    public XmlConverterAttribute([System.Diagnostics.CodeAnalysis.DynamicallyAccessedMembers(System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] Type converterType)
    {
        ArgumentNullException.ThrowIfNull(converterType);
        ConverterType = converterType;
    }

    protected XmlConverterAttribute()
    {
    }

    public virtual XmlConverter? CreateConverter(Type typeToConvert) => null;
}

/// <summary>Marks a property or field to capture unmapped XML elements/attributes on read and emit them directly into the containing element on write.</summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field, AllowMultiple = false)]
public sealed class XmlExtensionDataAttribute : Attribute;

/// <summary>Marks a property or field to supply namespace prefix declarations on serialization and capture declared namespaces on deserialization.</summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field, AllowMultiple = false)]
public sealed class XmlNamespaceDeclarationsAttribute : Attribute;

[AttributeUsage(AttributeTargets.Property)]
public sealed class XmlRequiredAttribute : Attribute;

/// <summary>
/// Explicitly includes a non-public property, non-public property accessor, or field (public or non-public)
/// in XML serialization and deserialization across reflection and Roslyn source generation.
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field, AllowMultiple = false)]
public sealed class XmlIncludeMemberAttribute : Attribute;

/// <summary>Selects a public or explicitly attributed inaccessible instance constructor for deserialization.</summary>
/// <remarks>Argument constructors support by-value, <see langword="in"/>, <see langword="ref"/>, <c>ref readonly</c>, and <see langword="out"/> parameters on supported flat scalar root contracts. Conflicting selections fail without fallback.</remarks>
[AttributeUsage(AttributeTargets.Constructor, AllowMultiple = false)]
public sealed class XmlConstructorAttribute : Attribute
{
    public XmlConstructorAttribute() { }
}

/// <summary>Orders supported properties within the attribute/content phases; ties retain definition order.</summary>
/// <remarks>All signed values are valid. Does not impose input sequence validation or canonical XML.</remarks>
[AttributeUsage(AttributeTargets.Property)]
public sealed class XmlPropertyOrderAttribute(int order) : Attribute
{
    public int Order { get; } = order;
}

/// <summary>Overrides unknown-member handling when this class's ordinary-object metadata is selected.</summary>
/// <remarks>Declared-only; nil, scalar, collection and structural hosts retain global options.
/// Collection/converter execution does not discover unselected object metadata.</remarks>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class XmlUnmappedMemberHandlingAttribute : Attribute
{
    public XmlUnmappedMemberHandlingAttribute(XmlUnmappedMemberHandling unmappedMemberHandling)
    {
        if (!Enum.IsDefined(unmappedMemberHandling)) throw new ArgumentOutOfRangeException(nameof(unmappedMemberHandling));
        UnmappedMemberHandling = unmappedMemberHandling;
    }

    public XmlUnmappedMemberHandling UnmappedMemberHandling { get; }
}

/// <summary>Called before supported ordinary-class members are read for serialization.</summary>
public interface IXmlOnSerializing { void OnSerializing(); }
/// <summary>Called after successful object content, not after host close, flush or document completion.</summary>
public interface IXmlOnSerialized { void OnSerialized(); }
/// <summary>Called after compatible construction, before ordinary member assignments.</summary>
public interface IXmlOnDeserializing { void OnDeserializing(); }
/// <summary>Called after successful object binding and required checks, not after document completion.</summary>
public interface IXmlOnDeserialized { void OnDeserialized(); }

public abstract class XmlSerializerContext : Metadata.IXmlTypeInfoResolver
{
    private XmlSerializerOptions? _resolvedOptions;
    private Lazy<XmlSerializerOptions>? _options;

    protected XmlSerializerContext() { }

    /// <summary>Binds and freezes the supplied options without cloning; null defers creation until Options is read.</summary>
    /// <remarks>Options must be mutable with no resolver. Binding rejects invalid state without mutation.
    /// A later derived-constructor failure leaves supplied options frozen and bound; no rollback is performed.
    /// Configure before construction; concurrent configuration/binding or use during construction is unsupported.</remarks>
    /// <exception cref="InvalidOperationException">Options are read-only or already have a resolver.</exception>
    protected XmlSerializerContext(XmlSerializerOptions? options)
    {
        if (options is null) return;
        _resolvedOptions = BindOptions(options);
    }

    /// <summary>Gets this context's frozen options, created lazily if none were supplied; the resolver is this context.</summary>
    /// <remarks>Concurrent reads are supported after safe publication. Uncaught factory/binding failures are cached.
    /// Uncaught same-thread recursive access fails; a factory that catches that nested exception may still succeed.
    /// Arbitrary cross-thread callback cycles are not supported. Custom converters and user context state
    /// remain responsible for their own thread safety. Generated metadata remains option-independent.</remarks>
    public XmlSerializerOptions Options => Volatile.Read(ref _resolvedOptions) ?? ResolveOptions();

    [MethodImpl(MethodImplOptions.NoInlining)]
    private XmlSerializerOptions ResolveOptions()
    {
        var lazy = Volatile.Read(ref _options) ??
            LazyInitializer.EnsureInitialized(ref _options,
                () => new Lazy<XmlSerializerOptions>(CreateOptions, LazyThreadSafetyMode.ExecutionAndPublication));
        var value = lazy.Value;
        Volatile.Write(ref _resolvedOptions, value);
        return value;
    }

    /// <summary>Creates optional defaults on first Options access; null uses General defaults.</summary>
    /// <remarks>Override to opt in even without a settings attribute. Return fresh, mutable options with no resolver;
    /// the exact instance is bound to this context and frozen, not cloned. Neither base constructor calls this method.
    /// Non-null supplied constructor options bypass it entirely. Configure before publication; concurrent binding
    /// or reuse of the returned instance by another context is unsupported. User effects are not rolled back.</remarks>
    protected virtual XmlSerializerOptions? CreateGeneratedOptions() => null;

    private XmlSerializerOptions CreateOptions() => BindOptions(CreateGeneratedOptions() ?? new XmlSerializerOptions());

    private XmlSerializerOptions BindOptions(XmlSerializerOptions options)
    {
        if (options.IsReadOnly || options.TypeInfoResolver is not null)
            throw new InvalidOperationException("Context options must be mutable and must not already specify a type-info resolver.");
        options.TypeInfoResolver = this;
        options.MakeReadOnly();
        return options;
    }

    public abstract Metadata.XmlTypeInfo? GetTypeInfo(Type type);

    /// <summary>Returns true when this context overrides <see cref="TryDeserialize(Type, ReadOnlySpan{byte}, out object?)"/> with a generated fast deserializer.</summary>
    protected virtual bool SupportsFastDeserialize() => false;

    /// <summary>Attempts a fast one-pass deserialization of a UTF-8 document into the given type.</summary>
    /// <remarks>Generated contexts override this to dispatch to emitted one-pass deserializers for supported
    /// shapes (scalars, nested objects, arrays, collections). Returning false leaves the existing reflection-based
    /// (general reader) path in charge; returning true must yield a result identical to that path for the accepted
    /// input. The base implementation is always false, so contexts without generated deserializers never take the fast path.</remarks>
    public virtual bool TryDeserialize(Type type, ReadOnlySpan<byte> xml, out object? value)
    {
        value = null;
        return false;
    }

    internal bool TryDeserializeFast(Type type, ReadOnlySpan<byte> xml, out object? value)
    {
        XmlSerializerOptions options = Options;
        if (Internal.XmlInputRouteClassifier.ClassifyUtf8ByteHeader(xml, options) != Internal.XmlByteRouteKind.FastUtf8Eligible ||
            (options.PreservesReferences && !Internal.ReflectionFastCommon.IsPreserveDataContractIsReference(options)) ||
            options.XopResolver is not null ||
            (options.TypeDiscriminatorAttribute is not null && xml.IndexOf(":nil"u8) >= 0))
        {
            value = null;
            return false;
        }
        return TryDeserialize(type, xml, out value);
    }

    internal bool TryDeserializeChars(Type type, ReadOnlySpan<char> xml, out object? value)
    {
        // Decoded text must not silently strip a leading U+FEFF (which UTF-8 encoding would turn into a UTF-8 BOM).
        if (!SupportsFastDeserialize() ||
            xml.Length > 4 * 1024 * 1024 ||
            !Internal.XmlInputRouteClassifier.IsFastCharHeaderEligible(xml, Options))
        {
            value = null;
            return false;
        }
        if (xml.Length <= 85)
            return TryDeserializeTinyChars(type, xml, out value);
        if (xml.Length <= 680)
            return TryDeserializeShortChars(type, xml, out value);
        int maxBytes = xml.Length <= 65536
            ? Encoding.UTF8.GetMaxByteCount(xml.Length)
            : Encoding.UTF8.GetByteCount(xml);
        byte[] rented = ArrayPool<byte>.Shared.Rent(maxBytes);
        try
        {
            if (System.Text.Unicode.Utf8.FromUtf16(xml, rented, out _, out int written, replaceInvalidSequences: false) == OperationStatus.Done &&
                TryDeserializeFast(type, rented.AsSpan(0, written), out value))
                return true;
            value = null;
            return false;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented, clearArray: true);
        }
    }

    internal bool TryDeserializeStream(Type type, Stream xml, out object? value)
    {
        _ = Options;
        if (!xml.CanRead)
        {
            value = null;
            return false;
        }
        // Zero-copy fast path for plain publicly-visible MemoryStream buffers (never bypassing subclass Read overrides).
        if (xml.GetType() == typeof(MemoryStream) && ((MemoryStream)xml).TryGetBuffer(out ArraySegment<byte> seg))
        {
            var ms = (MemoryStream)xml;
            long pos = ms.Position;
            long rem = ms.Length - pos;
            if (rem is > 0 and <= int.MaxValue &&
                TryDeserializeFast(type, seg.AsSpan((int)pos, (int)rem), out value))
            {
                ms.Position = ms.Length;
                return true;
            }
            value = null;
            return false;
        }
        // Seekable stream fast path (including non-publicly-visible MemoryStream(byte[], false) and FileStream) when a generated deserializer exists.
        if (SupportsFastDeserialize() && xml.CanSeek)
        {
            long startPos = xml.Position;
            long remaining = xml.Length - startPos;
            if (remaining is > 0 and <= 4 * 1024 * 1024)
            {
                int len = (int)remaining;
                if (len <= 256)
                    return TryDeserializeTinyStream(type, xml, startPos, len, out value);
                if (len <= 2048)
                    return TryDeserializeShortStream(type, xml, startPos, len, out value);
                byte[] rented = ArrayPool<byte>.Shared.Rent(len);
                try
                {
                    int read = xml.ReadAtLeast(rented.AsSpan(0, len), len, throwOnEndOfStream: false);
                    if (read == len && TryDeserializeFast(type, rented.AsSpan(0, len), out value))
                        return true;
                    xml.Position = startPos;
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(rented, clearArray: true);
                }
            }
        }
        value = null;
        return false;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool TryDeserializeTinyChars(Type type, ReadOnlySpan<char> xml, out object? value)
    {
        StackBuffer256<byte> storage = default;
        Span<byte> stackBuf = storage.AsSpan();
        if (System.Text.Unicode.Utf8.FromUtf16(xml, stackBuf, out _, out int written, replaceInvalidSequences: false) == OperationStatus.Done &&
            TryDeserializeFast(type, stackBuf[..written], out value))
            return true;
        value = null;
        return false;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool TryDeserializeShortChars(Type type, ReadOnlySpan<char> xml, out object? value)
    {
        StackBuffer2048<byte> storage = default;
        Span<byte> stackBuf = storage.AsSpan();
        if (System.Text.Unicode.Utf8.FromUtf16(xml, stackBuf, out _, out int written, replaceInvalidSequences: false) == OperationStatus.Done &&
            TryDeserializeFast(type, stackBuf[..written], out value))
            return true;
        value = null;
        return false;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool TryDeserializeTinyStream(Type type, Stream xml, long startPos, int len, out object? value)
    {
        StackBuffer256<byte> storage = default;
        Span<byte> stackBuf = storage.AsSpan(len);
        int read = xml.ReadAtLeast(stackBuf, len, throwOnEndOfStream: false);
        if (read == len && TryDeserializeFast(type, stackBuf, out value))
            return true;
        xml.Position = startPos;
        value = null;
        return false;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool TryDeserializeShortStream(Type type, Stream xml, long startPos, int len, out object? value)
    {
        StackBuffer2048<byte> storage = default;
        Span<byte> stackBuf = storage.AsSpan(len);
        int read = xml.ReadAtLeast(stackBuf, len, throwOnEndOfStream: false);
        if (read == len && TryDeserializeFast(type, stackBuf, out value))
            return true;
        xml.Position = startPos;
        value = null;
        return false;
    }

    /// <summary>Attempts a fast one-pass serialization of value into a UTF-8 byte array.</summary>
    /// <remarks>Generated contexts override this to dispatch to emitted one-pass serializers for supported
    /// shapes (scalars, nested objects, arrays, collections). Returning false leaves the existing reflection-based
    /// (general writer) path in charge; returning true must yield output identical to that path for the accepted
    /// input. The base implementation is always false, so contexts without generated serializers never take the fast path.</remarks>
    public virtual bool TrySerialize(Type type, object? value, out byte[]? bytes)
    {
        bytes = null;
        return false;
    }

    /// <summary>Attempts a fast one-pass serialization of value directly into a UTF-8 buffer writer without allocating an intermediate byte array.</summary>
    /// <remarks>Generated contexts override this to dispatch to emitted one-pass serializers for supported shapes.
    /// Returning false leaves the destination untouched and delegates to the general writer path.</remarks>
    public virtual bool TrySerialize(Type type, object? value, IBufferWriter<byte> destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        return false;
    }

    /// <summary>Attempts a fast one-pass serialization of value directly into a UTF-8 stream without allocating an intermediate byte array.</summary>
    /// <remarks>Generated contexts override this to dispatch to emitted one-pass serializers for supported shapes.
    /// Returning false leaves the stream untouched and delegates to the general writer path.</remarks>
    public virtual bool TrySerialize(Type type, object? value, Stream destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        return false;
    }

    /// <summary>Attempts a fast one-pass serialization of value into a UTF-16 XML string without allocating an intermediate byte array.</summary>
    /// <remarks>Generated contexts override this to dispatch to emitted one-pass serializers for supported shapes.
    /// Returning false leaves the general writer path in charge.</remarks>
    public virtual bool TrySerializeToString(Type type, object? value, out string? xml)
    {
        xml = null;
        return false;
    }

    /// <summary>Attempts a fast one-pass serialization of value directly into a <see cref="CoreXmlWriter"/> without intermediate buffering.</summary>
    /// <remarks>Generated contexts override this to dispatch to emitted direct-writer serializers for supported shapes.
    /// Returning false leaves the writer untouched and delegates to the general writer path.</remarks>
    public virtual bool TrySerialize(Type type, object? value, CoreXmlWriter writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        return false;
    }

    /// <summary>Attempts a fast one-pass serialization of value directly into a <see cref="CoreXmlWriter"/> using per-call root and inherited-namespace overrides without intermediate buffering.</summary>
    /// <remarks>The default implementation adapts eligible contracts onto <see cref="TrySerialize(Type, object?, CoreXmlWriter)"/> using a lightweight pooled root-override writer shim.
    /// Returning false leaves the writer untouched and delegates to the general writer path.</remarks>
    public virtual bool TrySerialize(Type type, object? value, CoreXmlWriter writer, XmlRootOverride rootOverride)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(writer);
        if (rootOverride.IsDefault)
        {
            return TrySerialize(type, value, writer);
        }
        return Internal.RootOverrideFastPath.TrySerialize(this, type, value, writer, rootOverride);
    }

    /// <summary>Attempts a fast one-pass deserialization of type directly from a <see cref="CoreXmlReader"/> without intermediate buffering.</summary>
    /// <remarks>Generated contexts override this to dispatch to emitted direct-reader deserializers for supported shapes.
    /// The reader must be positioned on the root element. Returning false leaves the reader untouched and delegates to the general reader path.</remarks>
    public virtual bool TryDeserialize(Type type, CoreXmlReader reader, out object? value)
    {
        ArgumentNullException.ThrowIfNull(reader);
        value = null;
        return false;
    }

    /// <summary>Attempts a fast one-pass deserialization of type directly from a <see cref="CoreXmlReader"/> using per-call root and inherited-namespace overrides without intermediate buffering.</summary>
    /// <remarks>The default implementation adapts eligible contracts onto <see cref="TryDeserialize(Type, CoreXmlReader, out object?)"/> using a lightweight pooled root-override reader shim.
    /// The reader must be positioned on the root element. Returning false leaves the reader untouched and delegates to the general reader path.</remarks>
    public virtual bool TryDeserialize(Type type, CoreXmlReader reader, XmlRootOverride rootOverride, out object? value)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(reader);
        if (rootOverride.IsDefault)
        {
            return TryDeserialize(type, reader, out value);
        }
        return Internal.RootOverrideFastPath.TryDeserialize(this, type, reader, rootOverride, out value);
    }

    private ConcurrentDictionary<(Type, bool), Internal.RootOverrideFastPath.FastPlan>? _rootOverrideFastPlans;

    internal ConcurrentDictionary<(Type, bool), Internal.RootOverrideFastPath.FastPlan> GetRootOverrideFastPlanCache() =>
        _rootOverrideFastPlans ?? Interlocked.CompareExchange(ref _rootOverrideFastPlans, new(), null) ?? _rootOverrideFastPlans;

    /// <summary>
    /// Attempts an incremental chunked UTF-8 serialization of <paramref name="value"/> directly into
    /// a <see cref="PipeWriter"/> with threshold flushing, without buffering the full document.
    /// </summary>
    /// <remarks>Generated contexts override this to stream supported shapes directly into <see cref="PipeWriter"/>
    /// segments. Returning false leaves <paramref name="destination"/> untouched and delegates to the general
    /// streaming serializer path.</remarks>
    public virtual bool TrySerializeAsync(Type type, object? value, PipeWriter destination,
        CancellationToken cancellationToken, out Task? task)
    {
        ArgumentNullException.ThrowIfNull(destination);
        task = null;
        return false;
    }
}

/// <summary>Converts the contents of an XML element. Read must consume exactly that element.</summary>
public abstract class XmlConverter
{
    /// <summary>Gets the exact converted type, or null for a converter factory.</summary>
    public abstract Type? Type { get; }
    internal abstract object? ReadCore(CoreXmlReader reader, XmlSerializerOptions options);
    internal abstract void WriteCore(CoreXmlWriter writer, object value, XmlSerializerOptions options);
    internal abstract bool IsDefaultValue(object value);
}

/// <summary>Creates exact element converters for a family of types from an ordered options registration.</summary>
/// <remarks>The first matching registration wins. Resolution can precede reading or writing, including
/// naming and contract checks. Callbacks receive the actual frozen options and run without a resolution lock.
/// Concurrent cold lookups may call callbacks multiple times; one result (including a miss) wins per options/type.
/// Callback failures are not cached. Implementations and returned converters must support concurrent use.
/// Synchronous same-thread resolution cycles throw InvalidOperationException; callbacks must not construct
/// cross-thread waits. Copies share registrations but not resolved results. No Nullable adaptation is performed.</remarks>
public abstract class XmlConverterFactory : XmlConverter
{
    /// <summary>Always returns null; a factory does not itself convert an element.</summary>
    public sealed override Type? Type => null;

    /// <summary>Determines whether this factory handles the exact requested type.</summary>
    public abstract bool CanConvert(Type typeToConvert);

    /// <summary>Creates a converter for the exact requested type using the actual frozen options.</summary>
    /// <remarks>Returning null, another factory, or a converter declaring another type throws
    /// InvalidOperationException without falling back to later registrations. May be called more than once
    /// during concurrent resolution; only the published winner is used by successful lookups.</remarks>
    public abstract XmlConverter? CreateConverter(Type typeToConvert, XmlSerializerOptions options);

    internal sealed override object? ReadCore(CoreXmlReader reader, XmlSerializerOptions options) =>
        throw new InvalidOperationException("A converter factory cannot read elements directly.");
    internal sealed override void WriteCore(CoreXmlWriter writer, object value, XmlSerializerOptions options) =>
        throw new InvalidOperationException("A converter factory cannot write elements directly.");
    internal sealed override bool IsDefaultValue(object value) =>
        throw new InvalidOperationException("A converter factory cannot compare values directly.");
}

public abstract class XmlConverter<T> : XmlConverter
{
    public sealed override Type Type => typeof(T);
    public abstract T? Read(CoreXmlReader reader, XmlSerializerOptions options);
    public abstract void Write(CoreXmlWriter writer, T value, XmlSerializerOptions options);
    internal sealed override object? ReadCore(CoreXmlReader reader, XmlSerializerOptions options) => Read(reader, options);
    internal sealed override void WriteCore(CoreXmlWriter writer, object value, XmlSerializerOptions options) => Write(writer, (T)value, options);
    internal sealed override bool IsDefaultValue(object value) => EqualityComparer<T>.Default.Equals(default, (T)value);
}
