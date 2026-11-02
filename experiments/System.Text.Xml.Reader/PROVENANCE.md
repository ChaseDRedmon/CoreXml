# Controlled reader/DTD adaptation: decoded input and DTD lexical milestones

Experimental only; NOT wired into System.Text.Xml or a complete XmlReader/DTD implementation.
All types are internal. Only the test project references this assembly; it is not packable.

## Pinned upstream basis

dotnet/runtime v10.0.8, commit b82454cad0aaaae3db2cf18fbf2cccc36e201ccc:
- XmlTextReaderImpl.cs, SHA2565766642f85ee315ab84d36552b5184fe5c5d2b85411a27575fda6aae4df4d3f1:
  ReadData (around3330–3485), PushInternalEntity/RegisterEntity (8031–8088),
  RegisterConsumedCharacters (9518–9557); PI scanners (6189–6446), comment scanners (6447 onward),
  ParseNumericCharRefInline (7211 onward), DTD comment/PI bridge (2473–2513).
- XmlTextReaderImplHelpers.cs, SHA25657eb268fb6c17e9cedbdbba476173783d88742e89b8c2f56ef03e45703c4b9c3:
  ParsingState (around24–115).
- DtdParser.cs, SHA2565cc771d9e587680eb9ef9aa699b28459636e4da73dc702f76cf5b46f8b9424e8:
  ParseEntityDecl, ScanLiteral (2391 onward), HandleEntityReference (3242 onward),
  comment/PI dispatch (1366–1410), names and top-level parameter-entity expansion.

Original files are locally hash-pinned by tools/XmlParserAudit/source-pins.json, not copied wholesale here.
The state/accounting/grammar concepts were rewritten into a deliberately smaller contract.
The upstream MIT notice/permission/disclaimer is preserved in DOTNET-LICENSE.txt.
No upstream Unicode tables, SR diagnostic resources, schema validators, XHTML resources or corpus files
are imported. Their dependencies/notices require a fresh review if a later milestone imports them.
This is bounded provenance documentation, not legal assurance for a future full fork.

## Explicit adaptation decisions

- One caller-owned decoded TextReader; fixed-size root refill buffer. No Stream decoder or declaration
  encoding switching. Root text is charged on refill, with at most one excess character read to detect
  the quota boundary; rejected characters are not published.
- Replacement text is immutable memory, charged eagerly and atomically against document AND entity
  limits. Frame and invocation metadata remain operation-local; no per-expansion copy of replacement text.
- Parent buffer/cursor, CR state, line origin, base URI, normalization flag and invocation ID are restored.
  Entity exhaustion is explicit: Peek/Read return-1 without consuming the parent; PopEntity is mandatory.
- Active names are keyed by name plus general/parameter kind, preventing recursion through freshly
  allocated equivalent definitions while allowing later reuse. Entity-depth policy is separate from
  element depth; this component has no document element events.
- Structured ParserFailure derives from the real framework XmlException using its public constructor.
  No framework public types are copied and no internal settings/base/exception hooks are referenced.
- External-reference operations fail without resolver or URI I/O. Errors terminally release frames and
  active registrations; close is idempotent and leaves caller input open.
- Input is synchronous and single-owner, not concurrently thread-safe. Source-read and markup callbacks
  cannot reenter peek/read/push/pop/close or callback dispatch; detected reentrancy terminally faults even
  if the callback swallows it. Escaping callback exceptions retain identity and terminally fault input.
- InternalSubsetReader is a real lexical consumer: whitespace, quoted internal ENTITY declarations and
  top-level references to previously declared parameter entities, plus comments and PIs. First declaration
  wins. No token/declaration/literal can span a popped entity boundary. Top-level entry/exit is an implicit
  separating boundary equivalent to §4.4.8 padding for this complete-token grammar; spaces are not
  materialized or charged. This does not implement external-PE/declaration-internal padding behavior.
  Missing parameter declarations remain strict profile errors, not nonvalidating validity classification.
- This namespace-aware profile follows Namespaces1.0 §7 for entity names/references and PI targets:
  colons are malformed; broader non-ASCII names are unsupported. Literal values/comments/PI data share
  XML-character and surrogate checks, normalizing source CR/CRLF but not already-normalized PE text.
- EntityValue decodes decimal/lowercase-x hexadecimal CharRefs once, checking Unicode overflow and
  XML character legality. Decoded delimiters are data, not rescanned in the same declaration.
  General references, including predefined and forward references, remain textual for later expansion.
  PE references within internal-subset declarations (including declarations in internal PE frames) are
  malformed per §2.8; no external-entity context exists. CharRef-produced CR survives later internal-PE use.
- Comment/PI scanners validate complete delimiters and emit optional callbacks only after token completion.
  PI targets cannot be case-insensitive xml; data requires delimiter whitespace unless empty.
  References inside comments/PIs remain literal. Callback locations identify the opening '<', not
  framework XmlReader value positions. Callbacks stream prefixes; later failure does not retract events.
  Omitting a handler discards that markup value; this component is not a public XmlReader event profile.
- External entity declarations are rejected even when unused: this is a stronger experimental profile,
  NOT a claim of equivalence with production internal-DTD processing.

Normative basis: [XML1.0 Fifth Edition](https://www.w3.org/TR/2008/REC-xml-20081126/) productions
[9], [15]–[17], [66]–[69], §2.8/§2.11/§4.4.7–8/§4.5; and
[Namespaces1.0 Third Edition §7](https://www.w3.org/TR/2009/REC-xml-names-20091208/#Conformance).

## Still outside this milestone

ATTLIST/defaults/typed normalization, ELEMENT/content models, notations, full nonvalidating DTD modeling,
standalone/declaration-origin rules, external-PE contexts, parsed general entity expansion/markup nesting,
encoding-aware Stream input, XML5 names, full XmlReader events, async, DOM/converter integration and
production factory wiring. The unchanged four-file seed audit remains a separate failing baseline.
A passing lexical example cannot be reported as a W3C parser/conformance pass.
