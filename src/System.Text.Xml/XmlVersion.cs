namespace System.Text.Xml;

/// <summary>
/// Selects the XML recommendation version (and matching Namespaces in XML version) for owned processing.
/// Defaults to <see cref="Xml10"/> (XML 1.0 Fifth Edition / Namespaces 1.0).
/// </summary>
public enum XmlVersion
{
    /// <summary>XML 1.0 and Namespaces in XML 1.0 (default).</summary>
    Xml10 = 0,
    /// <summary>XML 1.1 (Second Edition) and Namespaces in XML 1.1 (Second Edition).</summary>
    Xml11 = 1
}
