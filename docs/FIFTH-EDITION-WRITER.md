# Finite Fifth Edition writer bridge

`System.Text.Xml.Experimental.Writer.FifthEditionXmlWriter` is an internal,
synchronous, namespace-free `System.Xml.XmlWriter` bridge over a borrowed
`IBufferWriter<byte>`. It lives in the nonpackable
`experiments/System.Text.Xml.Writer` project, which references Core and exposes
internals only to the test assembly. The Reader experiment remains independent
of Core. The linked name helper uses its default `System.Text.Xml.Internal`
namespace (the writer does not define `XML_EXPERIMENTAL_READER`):

```csharp
new FifthEditionXmlWriter(sink,
    maxDepth: 64, maxNameLength: 256, maxAttributes: 64,
    maxDocumentBytes: 1048576);
```

The assigned finite contract admits Fifth Edition NCNames, including additional
BMP and supplementary name characters, for elements and attributes. Spelling is
preserved, without normalization or case folding. This is not native
`XmlConvert` name validation: native rejection of a supplementary name is a
negative control, not an oracle that the name is invalid XML.

## Exercised surface

- Start elements, ordinary end elements and explicit full end elements; one root.
- Attributes, including multiple `WriteString` fragments between
  `WriteStartAttribute` and `WriteEndAttribute`; character data via `WriteString`.
- UTF-8 bytes without a BOM, escaped markup, and character references preserving
  carriage returns and attribute whitespace. Invalid XML characters and malformed
  UTF-16 are rejected, not replaced.
- Empty prefixes/namespaces only. Nonempty prefixes or namespace URIs, colonized
  local names, namespace declarations and namespaced qualified names reject.
  Raw XML is not an escape hatch.
- Finite depth, name length, attribute-count and emitted-document-byte budgets.
  Constructor arguments must be positive and the sink non-null. Byte accounting
  includes UTF-8 multibyte output and markup, not just input character counts.
- Terminal error/closed write states; no subsequent output after a rejected
  operation. `Flush` and `Close` do not dispose the borrowed sink. Repeated flush
  of a completed document does not duplicate bytes; close is idempotent.

`tests/System.Text.Xml.Tests/FifthEditionXmlWriterTests.cs` specifies literal
wire bytes independently of any writer implementation. It parses the actual
output using `CandidateXmlReader` with one-character buffering and
`Utf8XmlReader` at every byte split, checking element/attribute spelling and
values. Empty and full end tags have separate literal expectations. Negative
cases cover names, values, namespace misuse, raw writes, structural errors and
budget excess.

## Optional namespace-aware contract (source-only)

The additive `namespaceAware: true` constructor option targets automatic
namespace declarations at first use. Callers supply prefix/local-name/URI
triples, not `xmlns` attributes. The omitted option and explicit `false` retain
the namespace-free contract above; existing tests and oracles remain unchanged.

```csharp
using var writer = new FifthEditionXmlWriter(sink, namespaceAware: true);
writer.WriteStartElement("p", "root", "urn:example");
writer.WriteAttributeString("p", "id", "urn:example", "42");
writer.WriteEndElement();
// <p:root xmlns:p="urn:example" p:id="42"/>
```

Ordinary attributes are submitted to Core at `WriteEndAttribute` in caller order.
Generated declarations are submitted at first use, immediately before their
requesting attribute (or after the element start), and are reused in children.
Core namespace mode stages the entire tag; there is no second adapter attribute queue.
Child shadow mappings disappear on scope exit. Unprefixed elements bind the
default namespace, including `xmlns=""` resets; unprefixed attributes remain
in no namespace. Namespaced attributes require a supplied nonempty prefix: no
prefix synthesis. The predefined `xml` binding supports `xml:lang` without an
emitted declaration. Lookup returns an in-scope alias, the empty prefix for an
available default/empty binding, or null for a missing URI; callers must not
rely on a particular alias when several prefixes map to the same URI.

The contract rejects explicit declarations, reserved prefix/URI misuse,
nonempty prefixes with empty URIs, conflicting uses of a prefix on one tag
(including an inherited mapping already used by that tag's element), and
duplicate expanded attribute names even with different prefix aliases. Expanded-name
collisions are checked by Core when the tag commits (for example at
`WriteEndElement`), not necessarily at `WriteEndAttribute`.
Generated declarations consume attribute-count and emitted-byte quotas. A
rejected tag emits no current-tag bytes, including generated declarations;
previously emitted parent bytes remain. Errors are terminal and repeated close
must neither retry output nor flush rejected staged attributes.

`tests/System.Text.Xml.Tests/FifthEditionNamespaceWriterTests.cs` adds literal
wire expectations and expanded-name/value readback through `CandidateXmlReader`
and the namespace-aware Core tokenizer at every byte split. Coverage includes
BMP/supplementary names, default reset/restore, inherited/shadow mappings,
attributes, aliases, conflicts, quotas and namespace-free compatibility. These
are source-level acceptance assertions, not execution or readiness evidence.
The implementation exposes the option; fresh independent review and a
coordinator-authorized SDK gate remain required. No SDK invocation is authorized
by this section.

## Evidence and limits

The adapter's cumulative URI-comparison budget covers `SameUri` comparisons,
including lookup; identical string references bypass that comparison charge.
It does not cover Core's `Utf8XmlNamespaceScope.Push`: its expanded-name tuple
set hashes URI content for every ordinary attribute, even when attributes reuse
an inherited URI string reference. For A ordinary attributes and longest resolved
URI length U, URI hashing alone can cost O(A × U) per tag. Attribute count,
URI length, depth and emitted bytes are finite configured limits, but inherited
URIs need not be re-emitted, so emitted-byte accounting is not a cumulative
URI-hashing work quota. Dictionary collisions, scope lookup and name processing
add costs; this is not a worst-case linear-time or denial-of-service guarantee.
Core is unchanged by this correction. A shared Core work budget or URI identity
optimization requires separate scope and verification if hostile-input CPU
bounds or measured workloads warrant it.

Sink calls are fenced before and after each delegated GetSpan, GetMemory and
Advance. Even if a callback catches a nested-operation rejection, no subsequent
sink callback or advancement is permitted. Prior advances are not rolled back.
`tests/System.Text.Xml.Tests/FifthEditionXmlWriterFailureTests.cs` covers caught
callback reentry, short buffers, primary sink failures and failed Close.

This revision is source-only pending fresh independent review and the
coordinator-authorized SDK gate. No compilation or execution result is claimed;
wire formatting and failure-state expectations are acceptance assertions, not
observations of a running writer.

This finite bridge does not establish a replacement serializer backend,
whole-library Fifth Edition support, complete `XmlWriter` parity, general namespace or
DTD support, XML certification, async/streaming transport guarantees, performance
or general AOT safety. Native serializer, metadata, generator, converter and DOM
name-validation boundaries remain separate. Existing reader/token test oracles
are unchanged. See [PLAN](PLAN.md), [FEATURES](FEATURES.md),
[NEXT-DESIGN-STAGE](NEXT-DESIGN-STAGE.md) and [VERIFICATION](VERIFICATION.md) for
broader scope and evidence gates.
