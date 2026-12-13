using System.Globalization;
using System.Text.Xml.Healthcare.Contracts.Fhir;
using System.Xml;

namespace System.Text.Xml.IntegrationBenchmarks;

// Independent, forward-only check of the synthetic searchset shared by the
// Directory and Zstandard suites. Runs outside the timed intervals.
internal static class DirectorySearchWire
{
    private enum EntryStep { Outside, Resource, Kind, Search, Mode, Complete }

    internal static void Verify(byte[] xml, int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        using var stream = new MemoryStream(xml, writable: false);
        using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        reader.MoveToContent();
        if (!reader.IsStartElement("Bundle", FhirNamespaces.Fhir)) throw new InvalidDataException("Unexpected FHIR root.");
        int entries = 0, organizations = 0, endpoints = 0, total = -1;
        bool searchset = false;
        EntryStep step = EntryStep.Outside;
        while (reader.Read())
        {
            if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == 1 && reader.LocalName is "entry")
            {
                if (step != EntryStep.Complete) throw new InvalidDataException("Missing Directory resource or search mode.");
                step = EntryStep.Outside;
                entries++;
                continue;
            }
            if (reader.NodeType != XmlNodeType.Element) continue;
            if (!string.Equals(reader.NamespaceURI, FhirNamespaces.Fhir, StringComparison.Ordinal)) throw new InvalidDataException("Unexpected FHIR namespace.");
            if (reader.Depth == 1)
            {
                switch (reader.LocalName)
                {
                    case "type":
                        if (searchset || reader.GetAttribute("value") is not "searchset")
                            throw new InvalidDataException("Expected one searchset type.");
                        searchset = true;
                        break;
                    case "total":
                        if (total >= 0 || !int.TryParse(reader.GetAttribute("value"), NumberStyles.None, CultureInfo.InvariantCulture, out total))
                            throw new InvalidDataException("Expected one unsigned search total.");
                        break;
                    case "entry":
                        if (reader.IsEmptyElement) throw new InvalidDataException("Empty search entry.");
                        step = EntryStep.Resource;
                        break;
                }
                continue;
            }
            if (step == EntryStep.Outside) continue;
            bool match = (entries & 1) == 0;
            if (reader.Depth == 2)
            {
                if (reader.LocalName is "fullUrl" && step == EntryStep.Resource) continue;
                step = (step, reader.LocalName) switch
                {
                    (EntryStep.Resource, "resource") => EntryStep.Kind,
                    (EntryStep.Search, "search") => EntryStep.Mode,
                    _ => throw new InvalidDataException("Unexpected search entry member."),
                };
            }
            else if (reader.Depth == 3)
            {
                if (step == EntryStep.Kind && string.Equals(reader.LocalName, match ? "Organization" : "Endpoint", StringComparison.Ordinal))
                {
                    if (match) organizations++;
                    else endpoints++;
                    step = EntryStep.Search;
                }
                else if (step == EntryStep.Mode && reader.LocalName is "mode" &&
                    string.Equals(reader.GetAttribute("value"), match ? "match" : "include", StringComparison.Ordinal))
                {
                    step = EntryStep.Complete;
                }
                else
                {
                    throw new InvalidDataException("Unexpected resource or search mode for Directory entry.");
                }
            }
        }
        if (!searchset || total != organizations || entries != count || organizations != count - count / 2 || endpoints != count / 2)
            throw new InvalidDataException("Incorrect Directory searchset counts.");
    }
}
