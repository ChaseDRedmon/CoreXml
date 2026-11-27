# Finite namespace copy (#148)

`XmlConformance --namespace-copy <absolute-corpus-xmlconf-root> <new-report.json>`

Offline, finite harness for only the original `eduni/namespaces/1.0/020.xml`,
`021.xml`, `022.xml`, `024.xml`, `027.xml`, and `040.xml`, in that order. The root is the extracted `xmlconf`
directory, not its parent. No downloads or archive extraction occur at runtime.

The constants in `NamespaceCopy.cs` were independently obtained from members of
`corpus/w3c-20130923/original.zip` in the primary checkout. The six original byte lengths are
126, 150, 184, 179, 118 and 290 respectively; the original `rmt-ns10.xml` catalog is 7383
bytes. All seven byte lengths and SHA-256 digests must match before any XML is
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
have the same semantic projection. Case 027 requires `xml:lang="en"` in the predefined
XML namespace without adding an explicit `xmlns:xml` declaration.

Case 040 was authenticated directly from
`/home/chase/Coding/CSharp/Personal/Libraries/System.Text.Xml/corpus/w3c-20130923/original.zip`
(archive SHA-256 `f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb`).
Member `xmlconf/eduni/namespaces/1.0/040.xml` is 290 bytes, SHA-256
`051d767fc95489601c86cb04589070859a2c55a157b88f02518597d9787a1eb5`.
Its independent expected root-subtree events retain explicit `xmlns:a` then
`xmlns`, both bound to `http://example.org/~wilbur`; `foo` at depth 0 and
`bar` at depth 1 use that default namespace. The depth-2 attributes
`a:attr="1"` and `attr="2"` have the same local name but distinct namespaces
(the URI and empty namespace respectively). Both interior whitespace events
are exactly two LF characters at depth 1. The empty `bar` normalizes to a
start/end pair. Default and `a` bindings remain the URI throughout, including
attributes and end events; `xml` and `xmlns` retain their predefined bindings.
The existing capture requires EOF on both source and output reread.

The exclusively created JSON report has `Mode: "namespace-copy"`, `Results`,
per-case `Id`, `InputSha256`, and per-route `Route`, `OutputBase64`, `Matched`,
actual source/output events and detail. Output is base64 UTF-8, not canonical
XML. Exit 0 requires all eighteen route comparisons to match; 1 indicates a
processing/oracle mismatch; 2 indicates invocation, authentication, bounded
input or report I/O refusal. An existing report is never overwritten.

This is not a generic XML translator, corpus certification, experimental writer
adoption or backend-readiness evidence. Implementation alone does not establish
execution success; independent source review and coordinator-authorized runtime
verification remain separate gates. The eighteen specified route comparisons
have not been run for this extension; tests and Python verifier updates are
deferred. No parser change or new conformance/readiness claim is made.
