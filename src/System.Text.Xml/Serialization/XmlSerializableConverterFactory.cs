using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Text.Xml.Internal;
using System.Xml.Serialization;

namespace System.Text.Xml.Serialization;

/// <summary>
/// AOT-safe opt-in <see cref="XmlConverter{T}"/> that bridges a legacy <see cref="IXmlSerializable"/>
/// type over <see cref="CoreXmlReader"/> and <see cref="CoreXmlWriter"/> with strict subtree isolation,
/// quota enforcement, and DTD prohibition.
/// </summary>
public sealed class XmlSerializableConverter<T> : XmlConverter<T>
    where T : IXmlSerializable
{
    private readonly Func<T> _factory;

    /// <summary>Creates a converter using an explicit instance factory.</summary>
    public XmlSerializableConverter(Func<T> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _factory = factory;
    }

    /// <inheritdoc/>
    public override T? Read(CoreXmlReader reader, XmlSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(options);
        if (options.AllowDtd)
            ThrowHelper.ThrowNotSupportedException("IXmlSerializable bridge requires prohibited DTDs.");

        T instance = _factory();
        if (instance is null)
            ThrowHelper.ThrowInvalidOperationException($"IXmlSerializable factory for '{typeof(T)}' returned null.");

        using var adapter = new CoreXmlReaderToXmlReaderAdapter(reader, options);
        instance.ReadXml(adapter);
        XmlSerializer.ThrowIfReaderFailed(reader);
        if (!adapter.EOF)
            ThrowHelper.ThrowXmlProcessingException($"IXmlSerializable.ReadXml for '{typeof(T)}' must consume the entire element.");
        return instance;
    }

    /// <inheritdoc/>
    public override void Write(CoreXmlWriter writer, T value, XmlSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(value);

        using var adapter = new CoreXmlWriterToXmlWriterAdapter(writer, options);
        value.WriteXml(adapter);
        adapter.VerifyBalanced();
    }
}

/// <summary>
/// Opt-in <see cref="XmlConverterFactory"/> that bridges <see cref="IXmlSerializable"/> types onto
/// <see cref="XmlSerializer"/> without affecting default trimming or NativeAOT when unused.
/// </summary>
/// <remarks>
/// Use <see cref="CreateAotSafe"/> with <see cref="Register{T}()"/> for zero-warning NativeAOT and trimming,
/// or the parameterless constructor for dynamic reflection discovery of any concrete <see cref="IXmlSerializable"/>
/// type with a public parameterless constructor.
/// </remarks>
public sealed class XmlSerializableConverterFactory : XmlConverterFactory
{
    private readonly bool _allowDynamicReflection;
    private readonly Dictionary<Type, XmlConverter>? _explicitConverters;

    /// <summary>
    /// Creates an opt-in reflection-backed factory that adapts any concrete <see cref="IXmlSerializable"/> type
    /// with a public parameterless constructor.
    /// </summary>
    [RequiresUnreferencedCode("Dynamic IXmlSerializable discovery reflects over public parameterless constructors. Use XmlSerializableConverterFactory.CreateAotSafe() with Register<T>() for trimming and NativeAOT.")]
    [RequiresDynamicCode("Dynamic IXmlSerializable discovery uses runtime constructor invocation. Use XmlSerializableConverterFactory.CreateAotSafe() with Register<T>() for trimming and NativeAOT.")]
    public XmlSerializableConverterFactory()
    {
        _allowDynamicReflection = true;
    }

    private XmlSerializableConverterFactory(Dictionary<Type, XmlConverter> explicitConverters)
    {
        _allowDynamicReflection = false;
        _explicitConverters = explicitConverters;
    }

    /// <summary>Creates a NativeAOT-safe factory that adapts only explicitly registered <see cref="IXmlSerializable"/> types.</summary>
    public static XmlSerializableConverterFactory CreateAotSafe() => new(new Dictionary<Type, XmlConverter>());

    /// <summary>Creates an AOT-safe converter for <typeparamref name="T"/> using its public parameterless constructor.</summary>
    public static XmlSerializableConverter<T> CreateConverter<T>() where T : IXmlSerializable, new() =>
        new(static () => new T());

    /// <summary>Registers <typeparamref name="T"/> with its public parameterless constructor in an AOT-safe factory.</summary>
    public XmlSerializableConverterFactory Register<T>() where T : IXmlSerializable, new() =>
        Register(static () => new T());

    /// <summary>Registers <typeparamref name="T"/> with an explicit instance factory in an AOT-safe factory.</summary>
    public XmlSerializableConverterFactory Register<T>(Func<T> factory) where T : IXmlSerializable
    {
        ArgumentNullException.ThrowIfNull(factory);
        if (_explicitConverters is null)
            ThrowHelper.ThrowInvalidOperationException("Register<T>() can only be called on a factory created with XmlSerializableConverterFactory.CreateAotSafe().");
        _explicitConverters[typeof(T)] = new XmlSerializableConverter<T>(factory);
        return this;
    }

    /// <inheritdoc/>
    public override bool CanConvert(Type typeToConvert)
    {
        ArgumentNullException.ThrowIfNull(typeToConvert);
        if (_explicitConverters is not null)
            return _explicitConverters.ContainsKey(typeToConvert);
        return _allowDynamicReflection &&
               !typeToConvert.IsAbstract &&
               !typeToConvert.IsInterface &&
               !typeToConvert.ContainsGenericParameters &&
               typeof(IXmlSerializable).IsAssignableFrom(typeToConvert);
    }

    /// <inheritdoc/>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Dynamic reflection branch is only reachable when the caller invoked the [RequiresUnreferencedCode] parameterless constructor.")]
    [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "Dynamic reflection branch is only reachable when the caller invoked the [RequiresUnreferencedCode] parameterless constructor.")]
    [UnconditionalSuppressMessage("Trimming", "IL2067", Justification = "Dynamic reflection branch is only reachable when the caller invoked the [RequiresUnreferencedCode] parameterless constructor.")]
    [UnconditionalSuppressMessage("AotAnalysis", "IL3050", Justification = "Dynamic reflection branch is only reachable when the caller invoked the [RequiresDynamicCode] parameterless constructor.")]
    public override XmlConverter? CreateConverter(Type typeToConvert, XmlSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(typeToConvert);
        ArgumentNullException.ThrowIfNull(options);

        if (_explicitConverters is not null)
            return _explicitConverters.TryGetValue(typeToConvert, out XmlConverter? explicitConverter) ? explicitConverter : null;

        if (!_allowDynamicReflection || typeToConvert.IsAbstract || typeToConvert.IsInterface || typeToConvert.ContainsGenericParameters || !typeof(IXmlSerializable).IsAssignableFrom(typeToConvert))
            return null;

        ConstructorInfo? ctor = typeToConvert.GetConstructor(BindingFlags.Public | BindingFlags.Instance, Type.EmptyTypes);
        if (ctor is not null)
        {
            ConstructorInvoker invoker = ConstructorInvoker.Create(ctor);
            return new ReflectionXmlSerializableConverter(typeToConvert, () => (IXmlSerializable)invoker.Invoke());
        }
        if (typeToConvert.IsValueType)
            return new ReflectionXmlSerializableConverter(typeToConvert, () => (IXmlSerializable)Activator.CreateInstance(typeToConvert)!);

        ThrowHelper.ThrowNotSupportedException($"IXmlSerializable type '{typeToConvert}' requires a public parameterless constructor.");
        return null;
    }

    private sealed class ReflectionXmlSerializableConverter(Type type, Func<IXmlSerializable> factory) : XmlConverter
    {
        public override Type Type => type;

        internal override object? ReadCore(CoreXmlReader reader, XmlSerializerOptions options)
        {
            if (options.AllowDtd)
                ThrowHelper.ThrowNotSupportedException("IXmlSerializable bridge requires prohibited DTDs.");

            IXmlSerializable instance = factory();
            using var adapter = new CoreXmlReaderToXmlReaderAdapter(reader, options);
            instance.ReadXml(adapter);
            XmlSerializer.ThrowIfReaderFailed(reader);
            if (!adapter.EOF)
                ThrowHelper.ThrowXmlProcessingException($"IXmlSerializable.ReadXml for '{type}' must consume the entire element.");
            return instance;
        }

        internal override void WriteCore(CoreXmlWriter writer, object value, XmlSerializerOptions options)
        {
            using var adapter = new CoreXmlWriterToXmlWriterAdapter(writer, options);
            ((IXmlSerializable)value).WriteXml(adapter);
            adapter.VerifyBalanced();
        }

        internal override bool IsDefaultValue(object value) => value is null;
    }
}
