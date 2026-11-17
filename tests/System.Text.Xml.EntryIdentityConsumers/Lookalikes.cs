#if HAS_CORE
extern alias core;
#endif
#if FORWARDER
[assembly: global::System.Runtime.CompilerServices.TypeForwardedTo(typeof(core::System.Text.Xml.XmlSerializer))]
#endif
#if ANCHOR || SOURCE_ANCHOR
namespace System.Text.Xml { public static class XmlSerializer { } }
#endif
#if SOURCE_REGISTRATION || FOREIGN_CONTRACTS
namespace System.Text.Xml.Serialization
{
    [global::System.AttributeUsage(global::System.AttributeTargets.Class)]
    public sealed class XmlSerializableAttribute(global::System.Type type) : global::System.Attribute
    {
        public global::System.Type Type { get; } = type;
        public string? TypeInfoPropertyName { get; set; }
    }
}
#endif
#if SOURCE_SETTINGS || SOURCE_MIXED_SETTINGS || FOREIGN_CONTRACTS
namespace System.Text.Xml.Serialization
{
    [global::System.AttributeUsage(global::System.AttributeTargets.Class)]
    public sealed class XmlSourceGenerationOptionsAttribute : global::System.Attribute
    {
        public int GenerationMode { get; set; }
        public int MaxDepth { get; set; }
        public bool WriteIndented { get; set; }
    }
}
#endif
#if SOURCE_BASE || FOREIGN_CONTRACTS
namespace System.Text.Xml.Serialization
{
    public class XmlSerializerContext
    {
        protected XmlSerializerContext() { }
        public core::System.Text.Xml.XmlSerializerOptions Options => new();
        public virtual core::System.Text.Xml.Serialization.Metadata.XmlTypeInfo? GetTypeInfo(global::System.Type type) => null;
    }
}
#endif
#if METADATA_MODEL_DEFINITION
namespace MetadataModels { public class External { public int Value { get; set; } } }
#endif
