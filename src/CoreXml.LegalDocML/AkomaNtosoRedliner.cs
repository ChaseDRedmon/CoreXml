using System.Globalization;
using CoreXml.Trivia;
using System.Text;

namespace CoreXml.LegalDocML;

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

            if (edit.Kind == TemporalAmendmentKind.Substitution)
            {
                string oldText = edit.OldText ?? string.Empty;
                string newText = edit.NewText ?? string.Empty;
                patcher.InsertElementAfter(target, writer =>
                {
                    WriteRedlineElement(writer, "del", edit.ChangeId + "_del", edit.EffectiveDate, oldText);
                    WriteRedlineElement(writer, "ins", edit.ChangeId + "_ins", edit.EffectiveDate, newText);
                });
                patcher.SetAttribute(target, "status", "amended");
            }
            else if (edit.Kind == TemporalAmendmentKind.Insertion)
            {
                string newText = edit.NewText ?? string.Empty;
                patcher.InsertElementAfter(target, writer =>
                    WriteRedlineElement(writer, "ins", edit.ChangeId, edit.EffectiveDate, newText));
            }
            else if (edit.Kind == TemporalAmendmentKind.Deletion)
            {
                string oldText = edit.OldText ?? target.GetInnerText();
                patcher.InsertElementAfter(target, writer =>
                    WriteRedlineElement(writer, "del", edit.ChangeId, edit.EffectiveDate, oldText));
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
        byte[] utf8;
        try
        {
            utf8 = XmlEncoding.GetStrictEncoding(XmlDetectedEncoding.Utf8).GetBytes(xml);
        }
        catch (EncoderFallbackException ex)
        {
            throw new FormatException("Input contains invalid UTF-16 surrogate sequences.", ex);
        }

        byte[] result = ApplyAmendments(utf8, edits, options);
        return Encoding.UTF8.GetString(result);
    }

    private static void WriteRedlineElement(
        Utf8XmlWriter writer,
        string elementName,
        string eId,
        DateOnly? effectiveDate,
        string text)
    {
        writer.StartElement(elementName);
        writer.Attribute("eId", eId);
        if (effectiveDate is DateOnly d)
        {
            writer.Attribute("period", string.Create(CultureInfo.InvariantCulture, $"#{d:yyyy-MM-dd}"));
        }

        writer.Text(text);
        writer.FullEndElement();
    }
}
