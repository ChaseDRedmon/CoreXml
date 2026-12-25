using System.Text;
using CoreXml.Media.Imf;
using Xunit;

namespace CoreXml.Media.Imf.Tests;

public sealed class TemporalVerticalHardeningTests
{
    [Theory]
    [InlineData("2026-01-01")]
    [InlineData("2026-01-01T00:00:10z")]
    [InlineData("2026-01-01t00:00:10Z")]
    public void ImfPackageReader_RejectsNonStrictIssueDate(string bad)
    {
        byte[] xml = Encoding.UTF8.GetBytes($"<PackingList xmlns=\"http://www.smpte-ra.org/schemas/2067-2/2020/PKL\"><Id>urn:uuid:1</Id><IssueDate>{bad}</IssueDate><AssetList/></PackingList>");
        Assert.Null(ImfPackageReader.ReadPackingList(xml).IssueDate);
    }

    [Fact]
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
        Assert.Equal("IMF_INVALID_DURATION", Assert.Throws<ImfException>(() => ImfPackageReader.ReadCompositionPlaylist(entryGtIntrinsic)).ErrorCode);

        byte[] sumGtIntrinsic = Encoding.UTF8.GetBytes("""
            <CompositionPlaylist xmlns="http://www.smpte-ra.org/schemas/2067-3/2016">
              <Id>urn:uuid:1</Id>
              <SegmentList><Segment><SequenceList><MainImageSequence><ResourceList>
                <Resource><Id>urn:uuid:r1</Id><IntrinsicDuration>100</IntrinsicDuration><EntryPoint>40</EntryPoint><SourceDuration>61</SourceDuration></Resource>
              </ResourceList></MainImageSequence></SequenceList></Segment></SegmentList>
            </CompositionPlaylist>
            """);
        Assert.Equal("IMF_INVALID_DURATION", Assert.Throws<ImfException>(() => ImfPackageReader.ReadCompositionPlaylist(sumGtIntrinsic)).ErrorCode);

        byte[] explicitZero = Encoding.UTF8.GetBytes("""
            <CompositionPlaylist xmlns="http://www.smpte-ra.org/schemas/2067-3/2016">
              <Id>urn:uuid:1</Id>
              <SegmentList><Segment><SequenceList><MainImageSequence><ResourceList>
                <Resource><Id>urn:uuid:r1</Id><IntrinsicDuration>100</IntrinsicDuration><EntryPoint>10</EntryPoint><SourceDuration>0</SourceDuration></Resource>
              </ResourceList></MainImageSequence></SequenceList></Segment></SegmentList>
            </CompositionPlaylist>
            """);
        ImfCompositionPlaylist cpl = ImfPackageReader.ReadCompositionPlaylist(explicitZero);
        Assert.Equal(0, cpl.Segments[0].Sequences[0].Resources[0].SourceDuration);
    }
}
