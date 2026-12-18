### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
STX1001 | System.Text.Xml.Usage | Warning | Invalid or mutually exclusive XML options configuration
STX1002 | System.Text.Xml.Usage | Warning | Do not mutate frozen or in-use XmlSerializerOptions
STX1003 | System.Text.Xml.Usage | Warning | Incompatible XmlSerializerOptions passed to async deserialization
STX1004 | System.Text.Xml.Security | Warning | Review DTD or external resource processing opt-in
STX1005 | System.Text.Xml.Usage | Warning | System.Xml.Serialization attribute is ignored by System.Text.Xml
STX1006 | System.Text.Xml.Usage | Warning | Invalid System.Text.Xml serialization attribute or XML NCName
STX1007 | System.Text.Xml.Usage | Warning | Dispose pooled or owned System.Text.Xml resource
STX1008 | System.Text.Xml.Usage | Warning | Do not escape XmlDocument view past using scope
STX1009 | System.Text.Xml.Usage | Warning | Complete System.Text.Xml streaming writer before disposing
STX1010 | System.Text.Xml.Usage | Warning | Unsafe Utf8XmlReader span access on segmented or escaped input
STX1011 | System.Text.Xml.Usage | Warning | Do not enumerate DeserializeAsyncEnumerable more than once
STX1012 | System.Text.Xml.AOT | Warning | Use XmlSerializableConverterFactory.CreateAotSafe in AOT or trimmed projects
