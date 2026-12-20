using System.Globalization;
using System.Text.Xml.Trivia;

namespace System.Text.Xml.LegalDocML;

/// <summary>Describes a minimal-diff temporal redline edit targeting an element by Akoma Ntoso <c>eId</c>.</summary>
/// <param name="TargetEid">Target element's <c>eId</c> attribute value.</param>
/// <param name="ChangeId">Unique <c>eId</c> prefix assigned to emitted <c>ins</c>/<c>del</c> elements.</param>
/// <param name="Kind">Amendment operation kind.</param>
/// <param name="OldText">Text being deleted or replaced (for deletion/substitution).</param>
/// <param name="NewText">Text being inserted (for insertion/substitution).</param>
/// <param name="EffectiveDate">Optional effective date recorded via <c>period</c>.</param>
public sealed record AkomaNtosoAmendmentEdit(
    string TargetEid,
    string ChangeId,
    TemporalAmendmentKind Kind,
    string? OldText,
    string? NewText,
    DateOnly? EffectiveDate = null);

/// <summary>Minimal-diff Akoma Ntoso redliner built on <see cref="XmlTriviaDocument"/> and <see cref="XmlSpanPatcher"/>.</summary>
public static class AkomaNtosoRedliner
{
    /// <summary>Applies a single temporal amendment to UTF-8 Akoma Ntoso XML while preserving untouched bytes verbatim.</summary>
    public static byte[] ApplyAmendment(ReadOnlySpan<byte> utf8Xml, AkomaNtosoAmendmentEdit edit, AkomaNtosoOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(edit);
        return ApplyAmendments(utf8Xml, [edit], options);
    }

    /// <summary>Applies one or more non-overlapping temporal amendments to UTF-8 Akoma Ntoso XML while preserving untouched bytes verbatim.</summary>
    public static byte[] ApplyAmendments(
        ReadOnlySpan<byte> utf8Xml,
        IReadOnlyList<AkomaNtosoAmendmentEdit> edits,
        AkomaNtosoOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(edits);
        AkomaNtosoOptions effective = options ?? new AkomaNtosoOptions();
        effective.Validate();

        if (utf8Xml.Length > effective.MaxInputBytes)
            throw new ArgumentException(string.Create(CultureInfo.InvariantCulture, $"Input exceeds MaxInputBytes ({effective.MaxInputBytes})."), nameof(utf8Xml));

        var triviaDoc = XmlTriviaDocument.Parse(utf8Xml, new XmlTriviaOptions
        {
            MaxInputBytes = effective.MaxInputBytes,
            MaxDepth = effective.MaxDepth,
        });

        var byEid = new Dictionary<string, XmlTriviaElement>(StringComparer.Ordinal);
        foreach (XmlTriviaElement el in triviaDoc.Root.Descendants())
        {
            XmlTriviaAttribute? eidAttr = el.GetAttribute("eId");
            if (eidAttr is not null && !string.IsNullOrEmpty(eidAttr.DecodedValue) && !byEid.TryAdd(eidAttr.DecodedValue, el))
                throw new InvalidOperationException($"Duplicate eId '{eidAttr.DecodedValue}' in Akoma Ntoso document.");
        }

        var patcher = new XmlSpanPatcher(triviaDoc);
        var seenTargets = new HashSet<string>(StringComparer.Ordinal);

        for (int i = 0; i < edits.Count; i++)
        {
            AkomaNtosoAmendmentEdit edit = edits[i];
            ArgumentNullException.ThrowIfNull(edit, nameof(edits));
            if (string.IsNullOrWhiteSpace(edit.TargetEid))
                throw new ArgumentException("TargetEid must not be empty.", nameof(edits));
            if (string.IsNullOrWhiteSpace(edit.ChangeId))
                throw new ArgumentException("ChangeId must not be empty.", nameof(edits));
            if (!seenTargets.Add(edit.TargetEid))
                throw new InvalidOperationException($"Duplicate redline edit targeting eId '{edit.TargetEid}'.");
            if (!byEid.TryGetValue(edit.TargetEid, out XmlTriviaElement? target))
                throw new KeyNotFoundException($"No element found with eId '{edit.TargetEid}'.");

            string periodAttr = edit.EffectiveDate is DateOnly d
                ? $" period=\"#{d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}\""
                : string.Empty;
            string escChangeId = EscapeXml(edit.ChangeId);

            if (edit.Kind == TemporalAmendmentKind.Substitution)
            {
                string escOld = EscapeXml(edit.OldText ?? string.Empty);
                string escNew = EscapeXml(edit.NewText ?? string.Empty);
                string fragment = $"<del eId=\"{escChangeId}_del\"{periodAttr}>{escOld}</del><ins eId=\"{escChangeId}_ins\"{periodAttr}>{escNew}</ins>";
                patcher.InsertElementAfter(target, fragment);
                patcher.SetAttribute(target, "status", "amended");
            }
            else if (edit.Kind == TemporalAmendmentKind.Insertion)
            {
                string escNew = EscapeXml(edit.NewText ?? string.Empty);
                string fragment = $"<ins eId=\"{escChangeId}\"{periodAttr}>{escNew}</ins>";
                patcher.InsertElementAfter(target, fragment);
            }
            else if (edit.Kind == TemporalAmendmentKind.Deletion)
            {
                string escOld = EscapeXml(edit.OldText ?? target.GetInnerText());
                string fragment = $"<del eId=\"{escChangeId}\"{periodAttr}>{escOld}</del>";
                patcher.InsertElementAfter(target, fragment);
                patcher.SetAttribute(target, "status", "repealed");
            }
            else if (edit.Kind == TemporalAmendmentKind.Repeal)
            {
                patcher.SetAttribute(target, "status", "repealed");
                if (edit.EffectiveDate is DateOnly repealDate)
                    patcher.SetAttribute(target, "period", $"#{repealDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}");
            }
            else if (edit.Kind == TemporalAmendmentKind.Renumbering)
            {
                if (edit.NewText is not null)
                    patcher.ReplaceElementText(target, edit.NewText);
                patcher.SetAttribute(target, "status", "renumbered");
            }
        }

        return patcher.ToUtf8Bytes();
    }

    /// <summary>Applies temporal amendments to an Akoma Ntoso XML string and returns the minimal-diff XML string.</summary>
    public static string ApplyAmendmentsToString(
        string xml,
        IReadOnlyList<AkomaNtosoAmendmentEdit> edits,
        AkomaNtosoOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(xml);
        byte[] result = ApplyAmendments(Encoding.UTF8.GetBytes(xml), edits, options);
        return Encoding.UTF8.GetString(result);
    }

    private static string EscapeXml(string value)
    {
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (c < 0x20 && c is not ('\t' or '\r' or '\n'))
                throw new ArgumentException(string.Create(CultureInfo.InvariantCulture, $"Redline text contains illegal XML 1.0 control character 0x{((int)c):X2}."), nameof(value));
        }

        if (value.AsSpan().IndexOfAny(['&', '<', '>', '"', '\'']) < 0)
            return value;

        var sb = new StringBuilder(value.Length + 16);
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            switch (c)
            {
                case '&': sb.Append("&amp;"); break;
                case '<': sb.Append("&lt;"); break;
                case '>': sb.Append("&gt;"); break;
                case '"': sb.Append("&quot;"); break;
                case '\'': sb.Append("&apos;"); break;
                default: sb.Append(c); break;
            }
        }

        return sb.ToString();
    }
}
