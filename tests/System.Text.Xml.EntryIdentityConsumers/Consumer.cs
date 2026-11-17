#if HAS_CORE
extern alias core;
#endif
#if FOREIGN_REGISTRATION || FOREIGN_SETTINGS || FOREIGN_BASE || FOREIGN_MIXED_SETTINGS
extern alias foreign;
#endif
#if METADATA_MODEL
extern alias model;
using Model = model::MetadataModels.External;
#endif
#if SOURCE_REGISTRATION
using Registration = global::System.Text.Xml.Serialization.XmlSerializableAttribute;
#elif FOREIGN_REGISTRATION
using Registration = foreign::System.Text.Xml.Serialization.XmlSerializableAttribute;
#elif HAS_CORE
using Registration = core::System.Text.Xml.Serialization.XmlSerializableAttribute;
#endif
#if SOURCE_SETTINGS || SOURCE_MIXED_SETTINGS
using Settings = global::System.Text.Xml.Serialization.XmlSourceGenerationOptionsAttribute;
#elif FOREIGN_SETTINGS || FOREIGN_MIXED_SETTINGS
using Settings = foreign::System.Text.Xml.Serialization.XmlSourceGenerationOptionsAttribute;
#elif HAS_CORE
using Settings = core::System.Text.Xml.Serialization.XmlSourceGenerationOptionsAttribute;
#endif
#if SOURCE_BASE
using Base = global::System.Text.Xml.Serialization.XmlSerializerContext;
#elif FOREIGN_BASE
using Base = foreign::System.Text.Xml.Serialization.XmlSerializerContext;
#elif HAS_CORE
using Base = core::System.Text.Xml.Serialization.XmlSerializerContext;
#endif

#if SOURCE_REGISTRATION || FOREIGN_REGISTRATION
[Registration(typeof(Model))] public class Marked { }
#elif SOURCE_SETTINGS || FOREIGN_SETTINGS
[Settings(GenerationMode = 2, MaxDepth = 0)] public class Marked { }
#elif BAD_SETTINGS
[Settings(MaxDepth = 0)] public class Plain { }
#elif BAD_BASE
[Registration(typeof(Model))] public partial class Context { }
#elif SOURCE_BASE || FOREIGN_BASE
[Registration(typeof(Model))] public partial class Context : Base { }
#elif SOURCE_MIXED_SETTINGS || FOREIGN_MIXED_SETTINGS
[Registration(typeof(Model), TypeInfoPropertyName = "Entry")]
[Settings(GenerationMode = 2, MaxDepth = 0)] public partial class Context : Base { }
#elif FQN
[global::System.Text.Xml.Serialization.XmlSerializable(typeof(Model), TypeInfoPropertyName = "Entry")]
public partial class Context : global::System.Text.Xml.Serialization.XmlSerializerContext { }
[global::System.Text.Xml.Serialization.XmlSourceGenerationOptions(WriteIndented = true, MaxDepth = 23, PropertyNameCaseInsensitive = true)]
public partial class Context { }
#else
[Registration(typeof(Model), TypeInfoPropertyName = "Entry")] public partial class Context : Base { }
[Settings(WriteIndented = true, MaxDepth = 23, PropertyNameCaseInsensitive = true)] public partial class Context { }
#endif
#if !METADATA_MODEL
public class Model { public int Value { get; set; } }
#endif
