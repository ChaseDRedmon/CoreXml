# Finite namespace copy (#148)

`XmlConformance --namespace-copy <absolute-corpus-xmlconf-root> <new-report.json> [--public-reader] [--stream-output [--sync-token-reread]]`

Only these ordered trailing flags are accepted; `--sync-token-reread` requires
`--stream-output` immediately before it. Reversed, repeated or unknown flags
and extra arguments reject before corpus or report effects. Without
`--public-reader`, the retained `namespace-copy-v1` logical schema selects the
nonshipping `HistoricalNativeReaderFactory` for source and output readers,
with the same options (not a removed `UseNativeReader` property). Native reread
descriptions below refer to that historical control, not a shipping Core wrapper.
`--public-reader` selects the actual
public default candidate for all source/output rereads and the distinct
`namespace-copy-public-v1` report with `Profile: public-default-reader`. The
independent event, token and byte-counter checks are unchanged. Legacy
`--stream-output` behavior and raw native route arrays are unchanged;
`SyncTokenReread` is omitted, not null. Both current schemas add
`RoutingContract: "consolidated-core-reader-source-v2"`, `ReaderBackend` and
`EngineIdentity` (the earlier marked generation was
`historical-native-reader-source-v1`). Backend is `nonshipping-historical-native-reader` without
`--public-reader`, or `owned-core-reader` with it. Historical identity roles are
`nonshipping-historical-native-reader-guard` (XmlConformance), `System.Xml-parser`
(the actual XmlReader assembly), and `historical-owned-reader-base`
(System.Text.Xml), in that order. Owned identity roles stay unchanged.
These additions label provenance; they confer no execution/readiness credit.

`NamespaceCopyCorpusAudit` now checks current marked metadata and original
fixture provenance in-process for all six native/public ordinary, stream and
stream-sync combinations. Its independent source-event fingerprints come from
the retained Expat oracle over the pinned originals. Bounded framework output
parsing is checked against those independent lexical-name, scope, attribute and
text fingerprints; token counters and observations are checked against the same
oracle. Live component-file hashes are bound without claiming source/binary or
loaded-image authentication. The original public stream-sync exact-wire signature
is retained. The ordinary historical operation now runs in the corpus tests
instead of a duplicate CI command.

`NamespaceCopyAuditContractTests` retains unmarked/marked-v1/marked-v2 metadata
compatibility, the independent original root-slice controls, exact optional
shape and byte/token mutations, private input drift, bounded reads and actual
producer option refusals. Archived component hashes are metadata only. The
former Python verifier and its selftest module have been retired; explicit
fixture binding replaces the old offline verifier CLI input syntax. See
[the complete routing field/role deltas and migration list](ENGINE-IDENTITY.md#current-historical-source-routing-contract-7-source-only).

Offline, finite harness for only the original `eduni/namespaces/1.0/020.xml`,
`021.xml`, `022.xml`, `024.xml`, `027.xml`, `040.xml`, `028.xml`, `034.xml`,
`047.xml`, and `048.xml`, in that order. The first eight retain their `rmt-ns10-`
IDs; the appended originals use catalog IDs `ht-ns10-047` and `ht-ns10-048`. The root is the extracted `xmlconf`
directory, not its parent. No downloads or archive extraction occur at runtime.

The constants in `NamespaceCopy.cs` were independently obtained from members of
`corpus/w3c-20130923/original.zip` in the primary checkout. The ten original byte lengths are
126, 150, 184, 179, 118, 290, 156, 140, 59 and 88 respectively; the original `rmt-ns10.xml` catalog is 7383
bytes. All eleven byte lengths and SHA-256 digests must match before any XML is
parsed. `MatrixSnapshot` supplies bounded retained snapshots and rejects linked
paths/ancestors. The authenticated catalog is provenance, not a DTD validation
oracle: the first eight catalog `invalid` cases are legal namespace-aware
documents with no DTD in the originals. The two appended cases are catalog
`valid`, recommendation `NS1.0`, section `NE03`; this copy does not validate them.

Each original is read with the selected-profile factory (owned public
`XmlSerializerOptions.CreateReader` or the historical nonshipping control) through
three routes: MemoryStream, a genuinely nonseekable stream returning at most
three bytes per read, and TextReader after strict UTF-8 decoding. Each route
copies actual root structured events using public `Utf8XmlWriter` namespace
mode into a fixed 4096-byte sink. Explicit namespace declarations, attributes
and subtree whitespace are preserved. Prolog, outside-root comments and
outside-root whitespace and the two authenticated internal subsets are explicitly
omitted. No DTD reconstruction, raw XML injection or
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

Cases 028 and 034 were also authenticated directly from that primary ZIP.
Member `xmlconf/eduni/namespaces/1.0/028.xml` is 156 bytes, SHA-256
`7ab821f1f5505bb4b177ce3185b4eadb54255f8ca66a0bbba3869c4eaeb42814`;
member `xmlconf/eduni/namespaces/1.0/034.xml` is 140 bytes, SHA-256
`f8d035695aeba297ac17252602989eb2f3756b4364ee23d5e9715abf4da80719`.
The catalog is 7383 bytes, SHA-256
`c853f87e10180879e95bd1f924e91c9abd3d277acb654259d4479094dcb4d54e`;
both entries specify recommendation `NS1.0`, section `NE05`, type `invalid`,
not a namespace-fatal expectation or a DTD-validation verdict.

Each new independent oracle requires exactly three events: unprefixed `foo`
in the empty namespace at depth 0, its explicit declaration at depth 1, then
`foo` end at depth 0. Case 028 requires `xmlns:xml` (local `xml`, prefix
`xmlns`, namespace `http://www.w3.org/2000/xmlns/`) with value
`http://www.w3.org/XML/1998/namespace`. Case 034 requires `xmlns:xml2`
(local `xml2`, prefix `xmlns`, the same declaration namespace) with ordinary
URI value `http://example.org/namespace`; it introduces no fatal rule for
prefixes beginning with `xml`. Both retain empty default and absent `a`
bindings, and predefined `xml` and `xmlns` bindings on all three events.
Exact source and reread sequence equality requires the explicit declarations
to survive copying even when redundant, and rejects extra synthetic attributes.
The existing Event does not capture `LookupNamespace("xml2")`; no observed
xml2 lookup is claimed. The same three routes and both EOF gates apply.

Cases 047 and 048 were authenticated from the same primary shared ZIP (archive
SHA-256 above). Their member SHA-256 digests are respectively
`9a4ca77085652c81087d1b05b279d23aa68e75e92b38cee53b458a717567d119` and
`6f5ef7f5b2dcf696d84749898c3e523cfd4f9e96fc8a1d95a73022ae56dd2986`.
Only these two pins enable source `AllowDtd=true`, using the selected-profile rejecting
resolver and the same bounded reader limits. Each source must expose exactly one
top-level DocumentType before the root, named `xml:foo` or `x` respectively;
PUBLIC/SYSTEM identifiers are refused. No external retrieval is authorized, and
no retrieval trace is inferred from a successful copy. All other source routes
are unchanged. The writer receives only the root projection, and output rereads
always prohibit DTDs.

The independent 047 oracle is `xml:foo` start/end at depth 0, local name `foo`,
prefix `xml`, in the predefined XML namespace. The independent 048 oracle is
unprefixed `x` start at depth 0 in the empty namespace, the explicit empty-valued
`xml:foo` attribute at depth 1 in the XML namespace, then `x` end at depth 0.
Both require empty default, absent `a`, and predefined `xml`/`xmlns` bindings
on every event. Neither permits a synthetic `xmlns:xml` attribute. All three
routes compare source and output independently to these sequences and require
both source EOF and output EOF. The existing 047/048 NE03 negative controls
remain untouched; these originals confer no validity, prose-to-rule, broader
NE03 coverage or readiness credit.

The exclusively created JSON report has `Mode: "namespace-copy"`, `Results`,
per-case `Id`, `InputSha256`, and per-route `Route`, `OutputBase64`, `Matched`,
actual source/output events and detail. Output is base64 UTF-8, not canonical
XML. Exit 0 requires all thirty route comparisons to match; 1 indicates a
processing/oracle mismatch; 2 indicates invocation, authentication, bounded
input or report I/O refusal. An existing report is never overwritten.

With `--stream-output`, each of the ten authenticated cases and three existing
source routes adds one independent stream-output comparison (exactly 30).
After successful source Capture EOF, the actual captured event list—not Expected—is
replayed through a fresh shipping `Utf8XmlStreamWriter` in namespace mode.
Depth/name/attribute/document quotas remain 8/128/8/4096; staging and the fixed,
non-expandable memory destination are each 4096 bytes. Start, attribute, text and
end operations are awaited sequentially, followed by `CompleteAsync`. This is
buffered replay, not asynchronous input or a backpressure demonstration.

After successful stream writer completion, a separate mandatory `TokenReread`
observation reads the actual destination from position zero through terminal null
using a fresh shipping `Utf8XmlStreamReader`: bufferSize 3, namespaceAware true,
lexicalMode false, depth 8, attributes 8, name characters 128, document bytes 4096,
token scalars 4096, total tokens 4096 and output characters 16384. Owned tokens
are collected across batches. The exact sequence is compared to a projection of
the independently transcribed `Expected`, never source events or native output.
XMLNS-URI attributes project to `NamespaceDeclaration`, not `Attribute`; all named
tokens must also pass `HasExpandedName` against the expected LocalName/namespace.

`TokenReread` reports `Tokens` with actual readable `Kind` names, `Name`, `Value`,
`NamespaceUri` and nullable `HasExpandedName` (null for non-named tokens), plus
`BytesProcessed`, `CompletedReadBytes`, `HasUtf8Preamble`, `EOF`, `Matched` and
`Detail`. Success requires terminal null and
`BytesProcessed == CompletedReadBytes == DestinationLength`, with
`HasUtf8Preamble == false`. Faults retain earlier batches and settled counters;
unreached rereads are explicitly marked. Tokens provide no scope, depth or
prefix-lookup observations, and do not inherit the native reader's claims.

Independently, even when token reread fails, the stream output is reread through
the production DTD-prohibited reader to EOF and compared to the same independent
expected events. Native failures retain their detail and partial events without
replacing token observations. Native success also requires
`BytesWritten == CompletedWriteBytes == DestinationLength`. No byte identity with
the baseline output is required. Each route gains a nested `StreamOutput` with
actual `OutputBase64`, `OutputEvents`, these three counters, `Matched`, `Detail`
and the separate nested `TokenReread`. `Detail` describes the native/writer check;
`Matched` retains the native/writer verdict. Overall success requires both it and
`TokenReread.Matched`.
It is omitted when the flag is absent. Replay failures retain partial output,
counters and events; a source failure records that replay was not reached.
Stream mismatches do not replace baseline fields or destroy successful baseline
diagnostics. Exit 0 with the flag requires both baseline and stream comparisons
to succeed. These additional comparisons remain unexecuted pending the separate
coordinator-authorized gate; no SDK, test or verifier changes accompany this work.

With `--stream-output --sync-token-reread`, the ten cases × three source routes
expect **30 additional synchronous token passes**, not executed here. After
successful stream writer completion, each route additionally rewinds the same
actual destination and uses a fresh `Utf8XmlStreamReader` with synchronous
`Read()` through terminal null. It never calls `ReadAsync()` on that reader.
The async and sync passes share reading/projection logic but not reader state;
both use the same 3-byte buffer, finite quotas and independent `Expected` oracle,
including namespace-declaration kinds and expanded-name checks.

The nested `SyncTokenReread` uses the same fields and success requirements as
`TokenReread`: terminal-null EOF, exact token projection, expanded names,
`BytesProcessed == CompletedReadBytes == DestinationLength`, and no UTF-8 BOM.
Faults preserve collected batches and settled counters. When source capture or
stream writing fails, the selected sync result is explicitly unmatched/not reached,
with false EOF, empty tokens, zero counters and unknown preamble. Token mismatches
do not substitute for or gate the independent native reread, nor does an async
mismatch gate the sync pass. Exit 0 now requires all four independent verdicts:
baseline, native/writer, async token and sync token. No SDK, test, harness or
verification execution accompanies this extension; these 30 expected additional
passes remain pending coordinator-authorized verification.

This is not a generic XML translator, corpus certification, experimental writer
adoption or backend-readiness evidence. Implementation alone does not establish
execution success; independent source review and coordinator-authorized runtime
verification remain separate gates. The thirty specified route comparisons
have not been run for this extension; tests and Python verifier updates are
deferred. No parser change or new conformance/readiness claim is made.

Current source emits `RoutingContract: "consolidated-core-reader-source-v2"`;
the v1 marker above describes retained historical reports. Namespace-copy backend
roles, logical keys, rows and result oracles are unchanged. The shared routing
verifier distinguishes the exact markers; neither marker establishes execution
or binary provenance. See [the v2 distinction](ENGINE-IDENTITY.md#consolidated-core-source-contract-v2-execution-pending).
