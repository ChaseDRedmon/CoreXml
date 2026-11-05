namespace System.Text.Xml;

/// <summary>Transforms logical names using caller-provided behavior.</summary>
/// <remarks>DictionaryKeyPolicy uses the result as an XML attribute value, not an element name.
/// Implementations are responsible for their own state and concurrent use.</remarks>
public abstract class XmlNamingPolicy
{
    /// <summary>Returns the transformed name. Dictionary writes reject a null result.</summary>
    public abstract string ConvertName(string name);
}
