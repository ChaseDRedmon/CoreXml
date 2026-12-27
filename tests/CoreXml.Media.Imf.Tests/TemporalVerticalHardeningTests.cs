using System.Text;
using CoreXml.Media.Imf;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Media.Imf.Tests;

public sealed class TemporalVerticalHardeningTests
{
    [TestCase("2026-01-01")]
    [TestCase("2026-01-01T00:00:10z")]
    [TestCase("2026-01-01t00:00:10Z")]
    public void ImfPackageReader_RejectsNonStrictIssueDate(string bad)
    {
        byte[] xml = Encoding.UTF8.GetBytes($"<PackingList xmlns=\"http://www.smpte-ra.org/schemas/2067-2/2020/PKL\"><Id>urn:uuid:1</Id><IssueDate>{bad}</IssueDate><AssetList/></PackingList>");
        ImfPackageReader.ReadPackingList(xml).IssueDate.ShouldBeNull();
    }

    [Test]
    public void ImfPackageReader_Resource_RejectsOutOfBoundsDurationAndPreservesExplicitZero()
    {
        byte[] entryGtIntrinsic = Encoding.UTF8.GetBytes("""
            <CompositionPlaylist xmlns="http://www.smpte-ra.org/schemas/2067-3/2016">
              <Id>urn:uuid:1</Id>
              <SegmentList><Segment><SequenceList><MainImageSequence><ResourceList>
                <Resource><Id>urn:uuid:r1</Id><IntrinsicDuration>100</IntrinsicDuration><EntryPoint>101</EntryPoint></Resource>
              </ResourceList></MainImageSequence></SequenceList></Segment></SegmentList>
            </CompositionPlaylist>
            """);
        ShouldlyTestExtensions.ShouldThrowExact<ImfException>(() => ImfPackageReader.ReadCompositionPlaylist(entryGtIntrinsic)).ErrorCode.ShouldBe("IMF_INVALID_DURATION");

        byte[] sumGtIntrinsic = Encoding.UTF8.GetBytes("""
            <CompositionPlaylist xmlns="http://www.smpte-ra.org/schemas/2067-3/2016">
              <Id>urn:uuid:1</Id>
              <SegmentList><Segment><SequenceList><MainImageSequence><ResourceList>
                <Resource><Id>urn:uuid:r1</Id><IntrinsicDuration>100</IntrinsicDuration><EntryPoint>40</EntryPoint><SourceDuration>61</SourceDuration></Resource>
              </ResourceList></MainImageSequence></SequenceList></Segment></SegmentList>
            </CompositionPlaylist>
            """);
        ShouldlyTestExtensions.ShouldThrowExact<ImfException>(() => ImfPackageReader.ReadCompositionPlaylist(sumGtIntrinsic)).ErrorCode.ShouldBe("IMF_INVALID_DURATION");

        byte[] explicitZero = Encoding.UTF8.GetBytes("""
            <CompositionPlaylist xmlns="http://www.smpte-ra.org/schemas/2067-3/2016">
              <Id>urn:uuid:1</Id>
              <SegmentList><Segment><SequenceList><MainImageSequence><ResourceList>
                <Resource><Id>urn:uuid:r1</Id><IntrinsicDuration>100</IntrinsicDuration><EntryPoint>10</EntryPoint><SourceDuration>0</SourceDuration></Resource>
              </ResourceList></MainImageSequence></SequenceList></Segment></SegmentList>
            </CompositionPlaylist>
            """);
        ImfCompositionPlaylist cpl = ImfPackageReader.ReadCompositionPlaylist(explicitZero);
        cpl.Segments[0].Sequences[0].Resources[0].SourceDuration.ShouldBe(0);
    }
}
