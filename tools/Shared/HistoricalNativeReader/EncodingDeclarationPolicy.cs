namespace XmlTools.Shared.HistoricalNativeReader;

// Shared finite declaration policy for historical native-reader comparison controls.
internal static class EncodingDeclarationPolicy
{
    internal static bool ConflictsWithUtf8(ReadOnlySpan<char> name)
    {
        // Deliberately finite: do not resolve untrusted names through encoding providers.
        foreach (string conflict in ConflictingNames)
            if (name.Equals(conflict, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private static readonly string[] ConflictingNames =
    [
        "US-ASCII", "ASCII", "ISO-8859-1", "ISO_8859-1", "latin1", "l1", "IBM819", "CP819", "csISOLatin1",
        "iso_8859-1:1987", // Native compatibility; ':' is not a legal token EncName character.
        "utf-16", "utf-16le", "utf-16be", "unicode", "unicodeFFFE", "ucs-2", "iso-10646-ucs-2",
        "utf-32", "utf-32le", "utf-32be", "ucs-4", "iso-10646-ucs-4",
        "iso-8859-2", "windows-1252", "utf-7"
    ];
}
