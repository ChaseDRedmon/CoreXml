using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Schema;
using XmlConformance;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

public sealed class StandaloneWhitespaceControlTests
{
    [CorpusFact, Category("Corpus")]
    public void Each_direct_whitespace_group_independently_triggers_validation()
    {
        var pin = DtdValidationOracle.Cases.Single(p => string.Equals(p.Id, "ibm-invalid-P32-ibm32i04.xml", StringComparison.Ordinal));
        var dep = pin.Dependencies.ShouldHaveSingleItem();
        byte[] Read(DtdFilePin file)
        {
            file.Path.ShouldStartWith("xmlconf/",Shouldly.Case.Sensitive);
            var bytes = File.ReadAllBytes(Path.Combine(CorpusRepository.CorpusRoot, file.Path[8..]));
            bytes.Length.ShouldBe(file.Length);
            Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant().ShouldBe(file.Sha256);
            return bytes;
        }
        string original = Encoding.UTF8.GetString(Read(pin.Input));
        byte[] dtd = Read(dep);
        const string target = "</a> <b/>\r\n<c/>\r\n\r\n</animal>";
        original.ShouldContain(target,Shouldly.Case.Sensitive);
        // Keep one direct group at a time; whitespace inside <a> never changes.
        foreach (string tail in new[] { "</a> <b/><c/></animal>", "</a><b/>\r\n<c/></animal>", "</a><b/><c/>\r\n\r\n</animal>" })
        {
            var resolver = new DtdValidationComparison.FixtureResolver(new(pin, new(StringComparer.Ordinal) { [dep.Path] = dtd }), 15);
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Parse, ValidationType = ValidationType.DTD,
                XmlResolver = resolver, MaxCharactersInDocument = 4096, MaxCharactersFromEntities = 4096,
                ValidationFlags = XmlSchemaValidationFlags.ProcessIdentityConstraints | XmlSchemaValidationFlags.ReportValidationWarnings };
            var events = new List<XmlSeverityType>();
            settings.ValidationEventHandler += (_, e) => events.Add(e.Severity);
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(original.Replace(target, tail, StringComparison.Ordinal)));
            using var reader = XmlReader.Create(input, settings, resolver.Origin(pin.Input.Path).AbsoluteUri);
            while (reader.Read()) { }
            reader.EOF.ShouldBeTrue();
            resolver.Complete(pin.Dependencies).ShouldBeTrue();
            events.ShouldHaveSingleItem().ShouldBe(XmlSeverityType.Error);
        }
    }
}
