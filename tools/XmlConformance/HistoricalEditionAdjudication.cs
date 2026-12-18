using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;

namespace XmlConformance;

// Exact corpus exception, never a recommendation-wide version default.
internal static class HistoricalEditionAdjudication
{
    internal const string Digest = "14e0293032c394d0a9da3d8efa8db8c3e5b46b14cab4793f92f8daa2e1cc9d93";
    internal const string Rationale = "Authenticated 2013 corpus: W3C release notes explain Fifth Edition tagging; IBM README identifies XML 1.0 and XMLTEST is dated 1998. Exact frozen cohort attributed only to XML 1.0 editions 1–4; original VERSION remains absent.";

    internal static HashSet<XElement> Verify(IReadOnlyList<XElement> cases)
    {
        if (cases.Select(t => (string?)t.Attribute("ID")).Distinct(StringComparer.Ordinal).Count() != cases.Count)
            throw new InvalidDataException("Historical adjudication requires globally unique IDs.");
        var cohort = cases.Where(t => t.Attribute("VERSION") is null
            && string.Equals((string?)t.Attribute("EDITION"), "1 2 3 4", StringComparison.Ordinal)).ToArray();
        using var bytes = new MemoryStream();
        void Number(int value)
        {
            Span<byte> encoded = stackalloc byte[4];
            BinaryPrimitives.WriteInt32BigEndian(encoded, value); bytes.Write(encoded);
        }
        void Field(string value)
        {
            byte[] encoded = Encoding.UTF8.GetBytes(value); Number(encoded.Length); bytes.Write(encoded);
        }
        foreach (var test in cohort.OrderBy(t => (string?)t.Attribute("ID"), StringComparer.Ordinal))
        {
            var path = test.AncestorsAndSelf().Reverse().ToArray(); Number(path.Length);
            foreach (var element in path)
            {
                Field(element.Name.ToString());
                var attributes = element.Attributes().OrderBy(a => a.Name.ToString(), StringComparer.Ordinal).ToArray();
                Number(attributes.Length);
                foreach (var attribute in attributes) { Field(attribute.Name.ToString()); Field(attribute.Value); }
            }
        }
        string digest = Convert.ToHexStringLower(SHA256.HashData(bytes.GetBuffer().AsSpan(0, (int)bytes.Length)));
        if (cohort.Length != 309 || !string.Equals(digest, Digest, StringComparison.Ordinal))
            throw new InvalidDataException("Historical edition cohort identity/metadata/ancestor path drift.");
        return cohort.ToHashSet();
    }

    internal static (string Status, string Reason) Classify(EditionProfile profile, XElement test)
    {
        // A private classification copy preserves all policy/optional filters and original metadata.
        var attributed = new XElement(test);
        attributed.SetAttributeValue("VERSION", "1.0");
        var result = EditionProfiles.Classify(profile, attributed);
        return (result.Status, Rationale + " " + result.Reason);
    }
}
