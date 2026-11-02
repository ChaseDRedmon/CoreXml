# M1 implementation contract (generator coordination)

Runtime target: net10.0. Namespace System.Text.Xml.
Attributes in System.Text.Xml.Serialization:
- XmlSerializableAttribute(Type type), AllowMultiple=true, on context class.
- XmlRootAttribute(string name) with public string Namespace { get; set; } = "" on class/struct.
- XmlElementAttribute(string name) with Namespace on property/field.
- XmlAttributeAttribute(string name) with Namespace on property/field.
- XmlTextAttribute(), XmlIgnoreAttribute(), XmlRequiredAttribute() on property/field.
Only public instance properties with public getter are serialized by default; public setters allow reads.
No fields in M1. Indexers and static properties ignored. Inherited public properties included.
Init-only, required C# members, structs, generic/nested contexts, and non-public types: diagnostic, not silent fallback.
Unconstructible types: factory null, serialize-only supported by runtime. Generator may reject these instead explicitly.

Namespace System.Text.Xml.Serialization.Metadata:
public enum XmlMemberKind { Element, Attribute, Text }
public sealed class XmlPropertyInfo
  ctor(string name, Type propertyType, Func<object,object?> get, Action<object,object?>? set,
       XmlMemberKind kind = XmlMemberKind.Element, string namespaceUri = "", bool isRequired = false)
public sealed class XmlTypeInfo
  ctor(Type type, string rootName, Func<object>? createObject, IEnumerable<XmlPropertyInfo> properties,
       string namespaceUri = "")
public interface IXmlTypeInfoResolver { XmlTypeInfo? GetTypeInfo(Type type); }

Namespace System.Text.Xml.Serialization:
public abstract class XmlSerializerContext : IXmlTypeInfoResolver
  public abstract XmlTypeInfo? GetTypeInfo(Type type);

Generator creates override GetTypeInfo with typeof(T) comparisons and cached static XmlTypeInfo instances.
Emit getters/setters using casts and direct property access, constructor new T().
Include transitive public object property types where safe; collections/scalars not object contracts.
Generator metadata must interpret these own attributes by full namespace, including Namespace named arguments,
ignore properties, required presence flags, duplicate XML names, and reject unsupported models clearly.
Generated code must use global:: fully-qualified names and escape C# identifiers/literals.
Generated contexts are partial nonnested nongeneric classes. Explicit base XmlSerializerContext is required.
Roslyn incremental generator; use SDK Roslyn references, no additional NuGet dependencies for initial source build.
Generator project is net10.0 initially (SDK10 consumer minimum); packaging/backcompat tracked separately.
No runtime reflection fallback when explicit resolver returns null. Collections currently runtime-reflection-backed;
do not advertise general NativeAOT safety. Basic generated object/scalar path is the initial tested scope.
