# Controlled reader/DTD adaptation: decoded-input milestone

Experimental only; NOT wired into System.Text.Xml or a complete XmlReader/DTD implementation.
All types are internal. Only the test project references this assembly; it is not packable.

## Pinned upstream basis

dotnet/runtime v10.0.8, commit b82454cad0aaaae3db2cf18fbf2cccc36e201ccc:
- XmlTextReaderImpl.cs, SHA2565766642f85ee315ab84d36552b5184fe5c5d2b85411a27575fda6aae4df4d3f1:
  ReadData (around3330–3485), PushInternalEntity/RegisterEntity (8031–8088),
  RegisterConsumedCharacters (9518–9557).
- XmlTextReaderImplHelpers.cs, SHA25657eb268fb6c17e9cedbdbba476173783d88742e89b8c2f56ef03e45703c4b9c3:
  ParsingState (around24–115).
- DtdParser.cs, SHA2565cc771d9e587680eb9ef9aa699b28459636e4da73dc702f76cf5b46f8b9424e8:
  entity declarations, quoted literals, names and parameter-entity expansion.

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
- Input is synchronous and single-owner, not concurrently thread-safe. Source-read callbacks cannot
  reenter read/push/pop/close; detected reentrancy terminally faults even if the callback swallows it.
- InternalSubsetReader is a real lexical consumer: whitespace, quoted internal ENTITY declarations and
  top-level references to previously declared parameter entities. First declaration wins.
  No token/declaration/literal can span a popped entity boundary.
- This namespace-aware profile follows Namespaces1.0 §7 for entity NCNames: colons are malformed,
  not an unsupported valid namespace-aware name. Broader non-ASCII names are unsupported.
  This narrow profile supports ASCII NCName entity names and XML-character-checked literal values,
  including split surrogate pairs and source CR/CRLF normalization. References inside values, comments,
  PIs, other DTD declarations and broader names are unsupported, not silently skipped.
  External entity declarations are rejected even when unused: this is a stronger experimental profile,
  NOT a claim of equivalence with production internal-DTD processing.

## Still outside this milestone

Full ENTITY value normalization/references, ATTLIST/defaults/typed normalization, ELEMENT/content models,
notations, comments/PIs, full parameter-entity constraints, parsed general entity/markup nesting,
encoding-aware Stream input, XML5 names, full XmlReader events, async, DOM/converter integration and
production factory wiring. The unchanged four-file seed audit remains a separate failing baseline.
A passing lexical example cannot be reported as a W3C parser/conformance pass.
