# Finite namespace copy (#148)

`XmlConformance --namespace-copy <absolute-corpus-xmlconf-root> <new-report.json>`

Offline, finite harness for only the original `eduni/namespaces/1.0/020.xml`,
`021.xml`, `022.xml`, and `024.xml`. The root is the extracted `xmlconf`
directory, not its parent. No downloads or archive extraction occur at runtime.

The constants in `NamespaceCopy.cs` were independently obtained from members of
`/var/tmp/stx-p3-corpuszip01/original.zip`. The four original byte lengths are
126, 150, 184 and 179 respectively; the original `rmt-ns10.xml` catalog is 7383
bytes. All five byte lengths and SHA-256 digests must match before any XML is
parsed. `MatrixSnapshot` supplies bounded retained snapshots and rejects linked
paths/ancestors. The authenticated catalog is provenance, not a DTD validation
oracle: these catalog `invalid` cases are legal namespace-aware documents with
no DTD in the originals.

Each original is read with public `XmlSerializerOptions.CreateReader` through
three routes: MemoryStream, a genuinely nonseekable stream returning at most
three bytes per read, and TextReader after strict UTF-8 decoding. Each route
copies actual root structured events using public `Utf8XmlWriter` namespace
mode into a fixed 4096-byte sink. Explicit namespace declarations, attributes
and subtree whitespace are preserved. Prolog, outside-root comments and
outside-root whitespace are explicitly omitted. No raw XML injection or
experimental writer is involved.

Both source events and a production-reader reread of the output are compared
directly against manually pinned semantic events, not merely against each
other. Events include QName/local/prefix/namespace/value/depth and scoped
`LookupNamespace` for default, `a`, `xml`, and `xmlns` bindings. Child binding
changes and restoration on following whitespace/root end are checked. Empty
start tags normalize to start plus end; `<foo/>` and `<foo></foo>` therefore
have the same semantic projection.

The exclusively created JSON report has `Mode: "namespace-copy"`, `Results`,
per-case `Id`, `InputSha256`, and per-route `Route`, `OutputBase64`, `Matched`,
actual source/output events and detail. Output is base64 UTF-8, not canonical
XML. Exit 0 requires all twelve route comparisons to match; 1 indicates a
processing/oracle mismatch; 2 indicates invocation, authentication, bounded
input or report I/O refusal. An existing report is never overwritten.

This is not a generic XML translator, corpus certification, experimental writer
adoption or backend-readiness evidence. Implementation alone does not establish
execution success; independent source review and coordinator-authorized runtime
verification remain separate gates.
