using System.Xml.Linq;

namespace XmlConformance;

public static class Catalog
{
    public static IReadOnlyList<XElement> Validate(XDocument document)
    {
        if (document.Root?.Name != "TESTSUITE" && document.Root?.Name != "TESTCASES")
            throw new InvalidDataException("Expected TESTSUITE or TESTCASES catalog root.");
        var cases = document.Descendants("TEST").ToArray();
        if (cases.Length == 0) throw new InvalidDataException("Catalog contains no TEST cases.");
        foreach (var test in cases)
        {
            foreach (var required in new[] { "ID", "TYPE", "URI" })
                if (string.IsNullOrWhiteSpace((string?)test.Attribute(required)))
                    throw new InvalidDataException("A catalog TEST needs a nonempty " + required + ".");
            if ((string?)test.Attribute("TYPE") is not ("valid" or "invalid" or "not-wf" or "error"))
                throw new InvalidDataException("Unknown TEST category: " + (string?)test.Attribute("TYPE"));
        }
        return cases;
    }
}
