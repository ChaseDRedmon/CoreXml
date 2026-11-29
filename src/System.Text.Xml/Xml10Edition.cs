namespace System.Text.Xml;

/// <summary>Selects the XML 1.0 recommendation edition for owned processing.</summary>
public enum Xml10Edition
{
    Fourth = 4,
    Fifth = 5
}

internal static class XmlEditionPolicy
{
    internal static bool IsFourth(Xml10Edition edition) => edition switch
    {
        Xml10Edition.Fourth => true,
        Xml10Edition.Fifth => false,
        _ => throw new ArgumentOutOfRangeException(nameof(edition))
    };
}
