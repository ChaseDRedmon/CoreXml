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
using Registration = global::CoreXml.Serialization.XmlSerializableAttribute;
#elif FOREIGN_REGISTRATION
using Registration = foreign::CoreXml.Serialization.XmlSerializableAttribute;
#elif HAS_CORE
using Registration = core::CoreXml.Serialization.XmlSerializableAttribute;
#endif
#if SOURCE_SETTINGS || SOURCE_MIXED_SETTINGS
using Settings = global::CoreXml.Serialization.XmlSourceGenerationOptionsAttribute;
#elif FOREIGN_SETTINGS || FOREIGN_MIXED_SETTINGS
using Settings = foreign::CoreXml.Serialization.XmlSourceGenerationOptionsAttribute;
#elif HAS_CORE
using Settings = core::CoreXml.Serialization.XmlSourceGenerationOptionsAttribute;
#endif
#if SOURCE_BASE
using Base = global::CoreXml.Serialization.XmlSerializerContext;
#elif FOREIGN_BASE
using Base = foreign::CoreXml.Serialization.XmlSerializerContext;
#elif HAS_CORE
using Base = core::CoreXml.Serialization.XmlSerializerContext;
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
[global::CoreXml.Serialization.XmlSerializable(typeof(Model), TypeInfoPropertyName = "Entry")]
public partial class Context : global::CoreXml.Serialization.XmlSerializerContext { }
[global::CoreXml.Serialization.XmlSourceGenerationOptions(WriteIndented = true, MaxDepth = 23, PropertyNameCaseInsensitive = true)]
public partial class Context { }
#else
[Registration(typeof(Model), TypeInfoPropertyName = "Entry")] public partial class Context : Base { }
[Settings(WriteIndented = true, MaxDepth = 23, PropertyNameCaseInsensitive = true)] public partial class Context { }
#endif
#if !METADATA_MODEL
public class Model { public int Value { get; set; } }
#endif
