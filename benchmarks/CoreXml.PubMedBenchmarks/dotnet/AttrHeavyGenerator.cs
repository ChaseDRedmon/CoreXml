using System.Globalization;
using System.Text;

namespace PubMedBench;

internal static class AttrHeavyGenerator
{
    private const ulong InitialSeed = 0x5075624D65643235UL; // "PubMed25"

    private static readonly string[] s_types = ["clinical", "genomic", "proteomic", "imaging", "assay", "cohort", "panel", "metric"];
    private static readonly string[] s_statuses = ["verified", "pending", "archived", "active", "curated", "indexed"];
    private static readonly string[] s_regions = ["us-east", "us-west", "eu-central", "eu-north", "ap-east", "ap-south"];
    private static readonly string[] s_categories = ["alpha&amp;beta", "gamma&lt;delta", "epsilon&quot;zeta", "eta&apos;theta", "plain-cat", "ref-01"];
    private static readonly string[] s_owners = ["lab-01", "lab-02", "core-a", "core-b", "pipeline-x", "pipeline-y"];
    private static readonly string[] s_flags = ["none", "major", "minor", "priority", "reviewed", "published"];
    private static readonly string[] s_langs = ["en", "de", "fr", "es", "ja", "zh"];

    /// <summary>
    /// Generates a deterministic, well-formed, NO-DOCTYPE attribute-dense UTF-8 XML document
    /// approximating simdxml's Attr-heavy workload (high quote density, many attributes per element,
    /// mixed single/double quotes, predefined XML entities, nested + empty tags).
    /// </summary>
    public static long Generate(string outputPath, int targetMb)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        ArgumentOutOfRangeException.ThrowIfLessThan(targetMb, 1);

        string? parentDir = Path.GetDirectoryName(Path.GetFullPath(outputPath));
        if (!string.IsNullOrEmpty(parentDir))
        {
            Directory.CreateDirectory(parentDir);
        }

        long targetBytes = (long)targetMb * 1024L * 1024L;
        var encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        ulong rngState = InitialSeed;

        using var fileStream = new FileStream(outputPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536);
        using var writer = new StreamWriter(fileStream, encoding, 65536, leaveOpen: true);

        writer.Write("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n");
        writer.Write("<AttrHeavyDataset generator=\"PubMedBench\" seed=\"0x5075624D65643235\" version=\"1.0\" schema=\"attr-heavy\">\n");

        long recordId = 0;
        var sb = new StringBuilder(1024);
        const long closingReserve = 24; // "</AttrHeavyDataset>\n"

        while (true)
        {
            writer.Flush();
            if (fileStream.Position >= targetBytes - closingReserve)
            {
                break;
            }

            // Emit batches of 32 records between Position checks to stay fast and deterministic.
            for (int batch = 0; batch < 32; batch++)
            {
                recordId++;
                ulong r1 = NextRandom(ref rngState);
                ulong r2 = NextRandom(ref rngState);
                ulong r3 = NextRandom(ref rngState);

                string type = s_types[r1 % (ulong)s_types.Length];
                string status = s_statuses[(r1 >> 8) % (ulong)s_statuses.Length];
                string region = s_regions[(r1 >> 16) % (ulong)s_regions.Length];
                string category = s_categories[(r1 >> 24) % (ulong)s_categories.Length];
                string owner = s_owners[(r1 >> 32) % (ulong)s_owners.Length];
                string flag = s_flags[(r1 >> 40) % (ulong)s_flags.Length];
                string lang = s_langs[(r1 >> 48) % (ulong)s_langs.Length];
                uint score = (uint)(r2 & 0xFFFFu);
                uint batchNum = (uint)((r2 >> 16) & 0x3FFu);
                uint checksum = (uint)(r3 & 0xFFFFFFFFu);

                sb.Clear();
                if ((recordId & 3) == 0)
                {
                    // Attribute-dense self-closing record (16 attributes, mixed quotes & entities).
                    sb.Append("  <Record id=\"R");
                    sb.Append(recordId.ToString("D8", CultureInfo.InvariantCulture));
                    sb.Append("\" code='C");
                    sb.Append((recordId % 99991).ToString("D5", CultureInfo.InvariantCulture));
                    sb.Append("' type=\"");
                    sb.Append(type);
                    sb.Append("\" status='");
                    sb.Append(status);
                    sb.Append("' region=\"");
                    sb.Append(region);
                    sb.Append("\" category=\"");
                    sb.Append(category);
                    sb.Append("\" owner='");
                    sb.Append(owner);
                    sb.Append("' flag=\"");
                    sb.Append(flag);
                    sb.Append("\" lang=\"");
                    sb.Append(lang);
                    sb.Append("\" score=\"");
                    sb.Append(score.ToString(CultureInfo.InvariantCulture));
                    sb.Append("\" batch=\"");
                    sb.Append(batchNum.ToString(CultureInfo.InvariantCulture));
                    sb.Append("\" priority='");
                    sb.Append((r2 % 5).ToString(CultureInfo.InvariantCulture));
                    sb.Append("' major=\"");
                    sb.Append((r3 & 1) == 0 ? "Y" : "N");
                    sb.Append("\" ref=\"REF-");
                    sb.Append((r3 >> 8 & 0xFFFFFu).ToString("X5", CultureInfo.InvariantCulture));
                    sb.Append("\" tag=\"k=v&amp;n=");
                    sb.Append((recordId & 255).ToString(CultureInfo.InvariantCulture));
                    sb.Append("\" checksum=\"");
                    sb.Append(checksum.ToString("x8", CultureInfo.InvariantCulture));
                    sb.Append("\"/>\n");
                }
                else
                {
                    // Attribute-dense parent + two attribute-dense children (30+ attributes total per record).
                    sb.Append("  <Record id=\"R");
                    sb.Append(recordId.ToString("D8", CultureInfo.InvariantCulture));
                    sb.Append("\" type=\"");
                    sb.Append(type);
                    sb.Append("\" status=\"");
                    sb.Append(status);
                    sb.Append("\" region='");
                    sb.Append(region);
                    sb.Append("' category=\"");
                    sb.Append(category);
                    sb.Append("\" owner=\"");
                    sb.Append(owner);
                    sb.Append("\" flag='");
                    sb.Append(flag);
                    sb.Append("' lang=\"");
                    sb.Append(lang);
                    sb.Append("\" score=\"");
                    sb.Append(score.ToString(CultureInfo.InvariantCulture));
                    sb.Append("\" batch=\"");
                    sb.Append(batchNum.ToString(CultureInfo.InvariantCulture));
                    sb.Append("\" revision=\"");
                    sb.Append((r2 % 16).ToString(CultureInfo.InvariantCulture));
                    sb.Append("\" checksum=\"");
                    sb.Append(checksum.ToString("x8", CultureInfo.InvariantCulture));
                    sb.Append("\">\n");

                    sb.Append("    <AttrItem idx=\"0\" key=\"k0\" val='v");
                    sb.Append((r1 & 0xFF).ToString(CultureInfo.InvariantCulture));
                    sb.Append("' unit=\"ms\" min=\"0\" max=\"1000\" flag=\"");
                    sb.Append(flag);
                    sb.Append("\" src=\"");
                    sb.Append(owner);
                    sb.Append("\" label=\"A &amp; B\" active=\"true\"/>\n");

                    sb.Append("    <MeshHeading id=\"MH");
                    sb.Append(recordId.ToString("D8", CultureInfo.InvariantCulture));
                    sb.Append("\" scheme=\"mesh\" lang=\"");
                    sb.Append(lang);
                    sb.Append("\" region='");
                    sb.Append(region);
                    sb.Append("' owner=\"");
                    sb.Append(owner);
                    sb.Append("\" flag=\"");
                    sb.Append(flag);
                    sb.Append("\" status='");
                    sb.Append(status);
                    sb.Append("' batch=\"");
                    sb.Append(batchNum.ToString(CultureInfo.InvariantCulture));
                    sb.Append("\"><DescriptorName UI=\"D");
                    sb.Append((recordId % 999999).ToString("D6", CultureInfo.InvariantCulture));
                    sb.Append("\" MajorTopicYN=\"");
                    sb.Append((r3 & 1) == 0 ? "Y" : "N");
                    sb.Append("\" type='");
                    sb.Append(type);
                    sb.Append("' category=\"");
                    sb.Append(category);
                    sb.Append("\" owner=\"");
                    sb.Append(owner);
                    sb.Append("\" score='");
                    sb.Append(score.ToString(CultureInfo.InvariantCulture));
                    sb.Append("' active=\"true\" ref=\"R");
                    sb.Append((r3 >> 8 & 0xFFFFFu).ToString("X5", CultureInfo.InvariantCulture));
                    sb.Append("\"/></MeshHeading>\n");

                    sb.Append("    <AbstractText Label=\"RESULTS\" NlmCategory=\"RESULTS\" idx='1' key=\"k1\" val='v");
                    sb.Append(((r2 >> 8) & 0xFF).ToString(CultureInfo.InvariantCulture));
                    sb.Append("' unit=\"kb\" min='1' max='4096' flag=\"");
                    sb.Append(status);
                    sb.Append("\" src='");
                    sb.Append(region);
                    sb.Append("' active=\"false\">n");
                    sb.Append((recordId & 0xFFF).ToString(CultureInfo.InvariantCulture));
                    sb.Append(" &amp; ");
                    sb.Append(type);
                    sb.Append("</AbstractText>\n");

                    sb.Append("  </Record>\n");
                }

                writer.Write(sb);

                if ((batch & 7) == 7)
                {
                    writer.Flush();
                    if (fileStream.Position >= targetBytes - closingReserve)
                    {
                        break;
                    }
                }
            }
        }

        writer.Write("</AttrHeavyDataset>\n");
        writer.Flush();
        return fileStream.Position;
    }

    private static ulong NextRandom(ref ulong state)
    {
        // SplitMix64 deterministic PRNG.
        state += 0x9E3779B97F4A7C15UL;
        ulong z = state;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }
}
