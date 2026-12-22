using System.Xml;

namespace P4Performance;

internal static class BclDocument
{
    // A successful BCL deserialize can leave the top-level end tag on the
    // cursor in .NET 11. The document benchmarks must still reach EOF.
    internal static bool IsComplete(XmlReader reader)
    {
        if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == 0)
            reader.ReadEndElement();
        return reader.MoveToContent() == XmlNodeType.None && reader.EOF;
    }
}
