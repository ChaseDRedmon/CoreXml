# Namespaces Third Edition remaining production dispositions

Issue #4. This is a finite positive-grammar relevance ledger, not new execution,
validation or complete namespace conformance. Identity is `NS10-ed3` + kind + key
from [registry.json](registry.json), with anchors in the dated
[8 December 2009 Recommendation](https://www.w3.org/TR/2009/REC-xml-names-20091208/).
The retained authority is `/var/tmp/stx-core-independent-edition-contract01/ns-third.html`,
SHA-256 `b4a649e5fdab9852d68eca21442481599164949bcdee5549f2ec7e38fb3cd3a8`.

## Existing inventory and distinct evidence sources

The historical `/var/tmp/stx-final-local-scope-28fa456-gate01/v2-rule-index.json`
(SHA-256 `e7263dc0740594efadbbe6e5c3798a525af7498654a034396618fac6c2ab5e57`)
contains 9/23 curated NS identities. Its 14 unlinked identities are all
productions; this ledger accounts for those identities without changing that
index or its counts.

The same retained index has 116/117 curated XML10-ed5 identities (79
productions, 12 WFCs and 26 VCs in the inventory). The only unlinked identity,
VC `vc-PEinMarkupDecl`, already has a `bounded-structural-positive` disposition
in [sealed-validity-453d668.json](sealed-validity-453d668.json) (SHA-256
`dc559255b103eae35013bb5c23ca9cd34b95d7845ac37bb2110a87877a47b2b6`): Fifth
zero-based rows 559, 682, 805, 928, fixture `pe.one-level.no`. All 117 Fifth
identities therefore have traceable locations across those two existing
evidence sources; no new or duplicated VC evidence is needed. The Fourth
inventory remains accounted for separately in the
[remaining-disposition ledger](fourth-remaining-dispositions.md).

## Retained positive originals

The original corpus archive is `corpus/w3c-20130923/original.zip`, 1,574,648
bytes, SHA-256 `f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb`.
These three catalog `TYPE=valid` originals total 816 bytes; selection is finite,
not a claim of global minimality. Ordinals are one-based archive-binding
ordinals. The table uses exact original member identities.

| Original ID | Ordinal | Archive member | Bytes | SHA-256 |
| --- | ---: | --- | ---: | --- |
| `rmt-ns10-007` | 2118 | `xmlconf/eduni/namespaces/1.0/007.xml` | 529 | `f3541e84b6a28dc9f22ab5fbe784699f37b55e16789893017011078db357deb6` |
| `valid-sa-059` | 262 | `xmlconf/xmltest/valid/sa/059.xml` | 227 | `3ed293d5b7626e52670bdfc7b5fb98c632e06889bbd2275bc505005212bd8d22` |
| `valid-sa-001` | 203 | `xmlconf/xmltest/valid/sa/001.xml` | 60 | `de65b0aef0514bd49ec2b2a415b0cc77c5af509ae0292111bb539f008a71fa0b` |

Catalog `xmlconf/eduni/namespaces/1.0/rmt-ns10.xml` (7,383 bytes, SHA-256
`c853f87e10180879e95bd1f924e91c9abd3d277acb654259d4479094dcb4d54e`): 007's
explicit attributes are `RECOMMENDATION=NS1.0`, `SECTIONS=1`, `URI=007.xml`,
`ID=rmt-ns10-007`, `TYPE=valid`; `ENTITIES=none`, `NAMESPACE=yes` are effective
defaults. No `OUTPUT`, `VERSION` or `EDITION`.

Catalog `xmlconf/xmltest/xmltest.xml` (80,073 bytes, SHA-256
`f4b3f9b7a2200f53a35cf4995da12aa851e196fcd517d90d93ff00480ce89102`): 059/001
explicitly specify `TYPE=valid`, `ENTITIES=none`, ID as above, respectively
`URI=valid/sa/059.xml` or `valid/sa/001.xml`, `SECTIONS=3.2 3.3 [46] [53]`
or `3.2.2 [51]`, `OUTPUT=valid/sa/out/059.xml` or `valid/sa/out/001.xml`.
Effective defaults add `RECOMMENDATION=XML1.0`, `NAMESPACE=yes`. Neither has
`VERSION` or `EDITION`. No original citation is promoted to exact NS Third
Edition attribution; OUTPUTs are not evaluated here.

Retained reports under `/var/tmp/stx-reader-consolidation-453d668-reports01/`
are attributable to the earlier independently qualified `453d668` gate (not a
current runtime run). Exact raw identities:

| Report | SHA-256 |
| --- | --- |
| `fourth-ordinary.json` | `105b9713a81f382c9a6c2cf391abfcc0ff996f1eb1dc735c43a290e48ac0b9a2` |
| `fourth-capped.json` | `a1853423ba60b9ae9222c8f48bce61a3d5cc2fce33745189b06e2299099ec296` |
| `fifth-ordinary.json` | `2a27f314e8254c0bbc684e8ae9a2f42fa30f0c927ffe995c303f5c7f4bfb002f` |
| `fifth-capped.json` | `8d7f2fc8f54b870262701f821cf3c96df6517f04cc8bda2ded1b2d0c195e5dcd` |

In all four reports, 007 appears at `NS10-ed3` `Results[2117]`. 059 and 001
appear at `Results[261]` and `Results[202]` of the respective `XML10-ed4` or
`XML10-ed5` row, **not** the NS10-ed3 row. Both XML profile routes are
namespace-aware (`XML10-ed4/NS10-ed3` or `XML10-ed5/NS10-ed3` processing
combination); the latter two originals provide unprefixed QName syntax
relevance, not separate NS-profile executions. These 12 retained records
all report applicable/pass/pass/accepted-to-eof with a syntax-only expectation.
Capped input was nonseekable, maximum three bytes per read. Catalog type is
provenance, not a delivered validity verdict. The raw observations establish
acceptance, not actual values or every alternative.

## Remaining NS productions (14)

| Key | Name | Anchor | Retained original / bounded positive syntax relevance |
| --- | --- | --- | --- |
| `1` | NSAttName | `NT-NSAttName` | 007: `xmlns:a`, `xmlns:b`, `xmlns:c`; prefixed declaration alternative, not all namespace declaration forms. |
| `8` | PrefixedName | `NT-PrefixedName` | 007: `a:attr`, `b:attr`, `c:attr` on `bar`; actual prefixed attributes, not prefixed elements. |
| `10` | Prefix | `NT-Prefix` | 007: `a`, `b`, `c` in declarations and attribute QNames. |
| `11` | LocalPart | `NT-LocalPart` | 007: `attr` in prefixed names, unprefixed names `foo` and `bar`. |
| `12` | STag | `NT-STag` | 059: literal `<doc>`; unprefixed start tag, not all attribute/namespace layouts. |
| `13` | ETag | `NT-ETag` | 059: literal `</doc>`; source end-tag syntax, not inferred from normalized events. |
| `14` | EmptyElemTag | `NT-EmptyElemTag` | 007: actual empty `bar` tag with three prefixed attributes. |
| `15` | Attribute | `NT-Attribute` | 007: namespace declarations on `foo`, ordinary prefixed attributes on `bar`; both syntax branches, quoted values. No assertion of delivered expanded names. |
| `16` | doctypedecl | `NT-doctypedecl` | 059: internal `<!DOCTYPE doc […]>` with unprefixed QName; no external context. |
| `17` | elementdecl | `NT-elementdecl` | 059: `<!ELEMENT doc (e*)>` and `<!ELEMENT e EMPTY>`, unprefixed names. |
| `18` | cp | `NT-cp` | 059: actual unprefixed `e*` content particle, not all recursive alternatives. |
| `19` | Mixed | `NT-Mixed` | 001: `<!ELEMENT doc (#PCDATA)>`, text-only alternative, not named mixed content. |
| `20` | AttlistDecl | `NT-AttlistDecl` | 059: complete internal `<!ATTLIST e …>` with three unprefixed attribute definitions. |
| `21` | AttDef | `NT-AttDef` | 059: `a1 CDATA #IMPLIED`, `a2 CDATA #IMPLIED`, `a3 CDATA #IMPLIED`; finite unprefixed definition syntax. |

007's namespace URI strings differ by capitalization. The original spelling
supports the syntax relevance above; a literal value, namespace equality,
expanded-name or validity oracle is a separate assessment. No new evidence
of prefixed elements, all grammar alternatives, namespace-disabled behavior
or external-resource processing is asserted. Combining this ledger with the
existing 9 curated identities accounts for all 23 NS Third Edition identities,
not 23 satisfied rules or exhaustive conformance. The historical Fifth/NS
index remains byte-identical and no parser/producer execution, policy change,
or new XML input was performed.
