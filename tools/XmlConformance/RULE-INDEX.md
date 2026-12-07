# Offline rule citation index (#4 / #148)

### Sun standalone originals: §2.9, not catalog prose

The 13 `inv-not-sa01`, `02`, `04`–`14` originals are pinned to XML10-ed5
VC `vc-check-rmd`. Source: the private pinned original archive
`STX_XML5_CORPUS_ARCHIVE`
(1,574,648 bytes, SHA-256 `f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb`).
Catalog `xmlconf/sun/sun-invalid.xml`: 15,563 bytes, SHA-256
`4aa482d6450add2c8fc9e8dbf7dae7e479894ca02e9c148540e518f4243ef132`.
Each effective TEST has exactly `URI="invalid/not-saNN.xml"`,
`ID="inv-not-saNN"`, `ENTITIES="parameter"`, `TYPE="invalid"`,
defaulted `RECOMMENDATION="XML1.0"` and `NAMESPACE="yes"`,
and `SECTIONS="2.9"` except 14 (`SECTIONS="3"`). No selected OUTPUT:
`OUTPUT` is absent for all 13, not an empty value or an inferred valid/out path.
All inputs declare `standalone='yes'` and SYSTEM `../valid/sa.dtd`.
The sole required companion is `xmlconf/sun/valid/sa.dtd` (1,062 bytes,
SHA-256 `e7e377a4d1cc47387984267490f2402fef5519f455101efb99594ef6db3e2c20`).

The four §2.9 clauses concern (1) external attribute defaults used on omitted
attributes, (2) external entity declarations whose entities are referenced,
(3) externally declared attribute types changing normalization, and (4)
externally declared element content with whitespace directly inside an instance.
These cases witness clauses 1, 3 and 4, not clause 2. External declarations
alone, or names in ENTITY/ENTITIES values, are not entity references.
External IDs are values, not instructions to retrieve `file:/dev/null`,
`file:/dev/tty`, `file:/dev/console` or `scheme://host/data`; neither notation
resources nor unparsed entity resources are required companions.

Members below are relative to `xmlconf/sun/invalid/`; `\\r`, `\\n`, `\\t`
in witness text denote actual characters, not literal backslash sequences.

| ID suffix | Bytes | SHA-256 | Actual witness |
|---|---:|---|---|
| 01 | 213 | `20e19d8c195fa8ab48b459c39ed9906423b13229f76b338bbea8c033f1cde8b2` | Clause 4: root has externally declared element content (child\|attributes)* and literal whitespace directly before and after child. The text inside child is permitted by its (#PCDATA) declaration, not the standalone witness. |
| 02 | 734 | `f3f1ef3c2ba56b132a3b0de61ce18a92049d6428ecab161a793c1c5adc098ceb` | Clauses 1 and 3: token is absent and receives external enumeration default a. Explicit notation is ENUMERATION (nonce\|foo\|bar), not NOTATION, and normalizes to nonce; nmtoken NMTOKEN becomes this-gets-normalized; nmtokens NMTOKENS becomes this\r\n also gets normalized (CR/LF remain). id ID and idref IDREF become number99; idrefs IDREFS becomes number99 number99 number99. First internal-subset entity internal, replacement " number99", wins over the later external declaration; the shadowed replacement containing &number; is not used. entity ENTITY becomes unparsed-1; entities ENTITIES becomes unparsed-1 unparsed-2. cdata CDATA remains nothing happens to this one!. The declared unparsed entities are attribute values, not parsed entity references or retrieval requests. |
| 04 | 172 | `9b8829bde896d1818fcec9115ee5406ec839e7e196abc905f7ad4ee761ef1999` | Clause 1: attributes has no explicit attributes; external token enumeration (a\|b\|c) defaults to a. Every other attribute is #IMPLIED and stays absent, including id/idref/idrefs: no internal or external entity substitution occurs. The trailing PI supplies no attribute value. |
| 05 | 173 | `9f7998f22f55c874b3e2675e9244d3d15ff9e30d7266c4561485bb32265f68ec` | Clause 3: explicit token enumeration (a\|b\|c) value " c " normalizes to c; its default a is not used. |
| 06 | 200 | `bb249d8e1ce88ad08e31b441442c618405811891f2be5b6dc8f8fdd445366996` | Clause 3: explicit notation=" nonce " normalizes to nonce. Despite the catalog/comment label, its effective type is ENUMERATION (nonce\|foo\|bar), not NOTATION. Explicit token=b is unchanged, so no default is used. |
| 07 | 212 | `6d99b4bc15cbe3f5b2fe71d7168e8e90dd86a0d8b57a2de7526f098070108afc` | Clause 3: explicit nmtoken NMTOKEN value " this-gets-normalized " becomes this-gets-normalized. Explicit token=b is unchanged. |
| 08 | 238 | `db8d47280f1560054f5c416179aef47e478508ec8d8caa604574e0a6ecc6d2e0` | Clause 3: explicit nmtokens NMTOKENS value " this&#x0d;&#x0a; also\t gets&#x20; normalized " becomes this\r\n also gets normalized. Literal tab maps to space, direct numeric CR/LF remain, and only #x20 is trimmed/collapsed in the final non-CDATA step. Explicit token=b is unchanged. |
| 09 | 187 | `2433b15bbe22a1df5548f976fafe7ae035691c557a0c1427d0de2b5ce2132331` | Clause 3: explicit id ID value tab+cindy+space normalizes to cindy. Explicit token=b is unchanged. |
| 10 | 212 | `3a736581993d541e66189797c617d8ac8294de7d271de253e3806689c0a71beb` | Clause 3: explicit idref IDREF value with leading space and trailing literal newline/spaces normalizes to id43, matching explicit id ID id43. Explicit token=b is unchanged. |
| 11 | 234 | `af9211925b64028cf5045b0ebfcd7c8a64728f5c3fc85e666fac94139d8201b2` | Clause 3: explicit idrefs IDREFS value with literal spaces/newline/tab normalizes to date28 date28 date28, each matching explicit id ID date28. Explicit token=b is unchanged. |
| 12 | 200 | `e0ebc38bd784f0a1212a2a7f39c580bcc594c043bc277f54ab911800ea75bf09` | Clause 3: explicit entity ENTITY value " unparsed-1 " becomes unparsed-1, an externally declared unparsed entity name, not a parsed entity reference or retrieval. Explicit token=b is unchanged. |
| 13 | 232 | `e56afb23b31fd225a33233cd4ffd96f56bbdb38a5a2415b4e0046da0a06ce354` | Clause 3: explicit entities ENTITIES value with literal newlines/spaces/tabs becomes unparsed-1 unparsed-2, both declared unparsed entity names, not retrieval requests. Explicit token=b is unchanged. |
| 14 | 291 | `2457653d2adc9b4dc7fc2636c570861e2dec37b0a9bbe00d9c64b047147160dc` | Clause 4: root has externally declared element content (child\|attributes)* and whitespace directly inside root, supplied by CDATA sections before and after child. This is character data, not lexical S; independently Element Valid clause 2 is violated. The ordinary text inside child is permitted by (#PCDATA). |

For 05–13 all omitted #IMPLIED attributes remain absent; only 02/04 use
the omitted token default. CDATA cdata in 02 is unchanged. Non-CDATA
normalization first maps literal whitespace to #x20 and expands references,
then trims/collapses **only #x20**. Direct numeric CR/LF in 02/08 survive;
the resulting `this\r\n also gets normalized` fails [8] Nmtokens, so both
also link to VC `nmtok` (Name Token), independently of §2.9. In 02, the first
internal-subset `internal` binding yields ` number99`; the later external
`internal`/`number` declarations do not replace it. No entity substitution
is inferred in documents without a reference.

14 additionally links to `elementvalid`, clause 2: whitespace-only CDATA is
character data, not lexical S. This differs from 01's literal inter-child S.
The catalog NOTATION label for 06 does not override the actual ENUMERATION
declaration. These are static source adjudications, not isolated runtime
diagnostics, validation, output comparison, resource resolution or certification.
No new resolver, cohort, test, SDK or harness is introduced; all old oracles remain.


## Observation consistency

Bound and legacy-unbound index projections and the production transport comparator share
observation-status consistency checks. A `pass` or `fail` requires an input hash.
A hashed observation permits only `pass`, `fail`, `policy-excluded`, `unverified`
or `harness-error`, with applicable coverage in its catalog recommendation family
(XML or Namespaces). `ExecutionStatus` is derived from hash and raw status: every
null hash means `not-run`; hashed pass/fail means pass/mismatch, hashed
policy-excluded stays policy-excluded, and other permitted hashed statuses mean
indeterminate.

Producer inventory statuses `applicable` and `not-evaluated` require a null hash,
`ExecutionStatus=not-run`, `CoverageStatus=applicable` and the matching catalog
recommendation family. They are not execution results. The legacy raw `not-run`
null-hash shape remains accepted; other previously accepted null-hash shapes are
not broadly revalidated as inventory statuses. A harness error before input
hashing can still be unattempted; one after hashing can be attempted.

The comparator separately retains selection/profile execution bounds, its allowed
coverage set, outcome-field size/type and input-hash checks. Null-hash not-run
observations do not require hashes. Neither tool infers selection rules from
`Reason` or `CoverageReason` messages. These checks reject contradictions, not
shared failures, do not change the output schema and do not authenticate execution.

## Opt-in evidence summary

The `-summary.json` test report variants include `EvidenceSummary` in each profile.
It derives only from the validated index `Cases` and `Rules`, with no new I/O
or tracker. `StatusCounts` lists observed Status values lexicographically;
each case contributes exactly once to `WithCuratedFixtureEvidence` or
`WithoutCuratedFixtureEvidence`, regardless of link count. Raw citations are
not curated evidence. `FailIds` and `HarnessErrorIds` separately retain case
order, including null-input-hash errors, using Status alone (not ExecutionStatus).
`RulesWithoutCuratedFixtureIds` lists Kind/Key pairs sorted lexicographically
by Kind then Key; raw citations do not remove a rule from this list.

Cases and observations remain unchanged. Unknown/indeterminate, optional and
policy statuses are not passes; counts infer neither applicability beyond
Status, completeness, adjudication nor conformance. The supplied historical
matrix is not a fresh run. Reports without `-summary` omit it, independently
of the bound/unbound and optional historical OUTPUT variants.

The C# corpus suite independently checks the ordered 262-rule registry inventory,
strict citation qualification, and summary counting. `RuleIndexMetadataAudit`
projects all 5,170 target rows from the existing archive-bound Fifth report,
including unchanged observation fields, qualified citations, full ordered curated
fixture evidence, all 140 reverse rules and per-profile evidence summaries. The
new `original-curated-details.json` contains only previously reviewed source
metadata (omitted default attributes, rationale, expectation, flags and related
recommendation links). Original identities, raw catalog attributes and companion
hashes are independently derived from the private pinned archive; rule keys and
member presence reuse the existing compact projections. The source-only lane
checks all 1,592 identities and 2,494 links with null input hashes. Optional
`STX_XML_TEST_REC_ROOT` checks both exact dated recommendations and all named-rule
and related anchors. Raw report and registry hashes identify actual projected
inputs. The C# finite actual-report lane now emits the complete index schema for
the ordinary archive-bound candidate, with each combination of optional evidence
summary and historical OUTPUT identities. The retained noncandidate historical
case also emits the legacy assertion-only output without `ArchiveBinding`, and
separate archive-bound outputs without a selected-snapshot authentication claim.
To reproject a genuine retained ordinary report, use its absolute path:

```sh
STX_XML_TEST_RULE_INDEX_REPORT=/approved/ordinary.json \
  dotnet test tests/System.Text.Xml.Tests/System.Text.Xml.Tests.csproj \
  --filter FullyQualifiedName~RuleIndexArchiveProjectionTests
```

This test-only lane uses the authentic original archive even when checking legacy
unbound output shape; it does not authenticate historical execution. Its shared
index API validates the old ordinary candidate's own metadata and registry shape,
including partial supplied observations under all-applicable selection (not the
stronger transport comparison requirements). Synthetic metadata controls retain
three supplied observations, a four-member authenticated snapshot, independent
registry/route variants and refusal-before-output tests. `RuleIndexFileAudit`
checks trusted local files with bounded duplicate-key rejecting reads and exclusive
output. Actual unauthenticated smoke, selected/capped and unverified native reports
are refused before output; the full original/candidate index is retained.

The standalone Python index and smoke launcher, their CLI syntax, exit-code and
child-process contracts are retired after independent current/archived/metadata
parity and actual CLI refusal checks. The C# test path is not an arbitrary-file CLI,
atomic no-follow sandbox, or process supervisor. Historical `--archive`,
`--fixture-outputs` and `--evidence-summary` references below describe the retired
interface and its preserved report shapes, not runnable commands.

## IBM P56 originals — XML10-ed5 TokenizedType

All 34 catalog rows: 7 not-wf, 17 invalid (no cataloged i04), 10 valid.
Original ZIP members, not inferred filenames, supply the full TEST attributes in
the reviewed original-source pins; OUTPUT is explicitly absent for the seven not-wf rows.
The table paths are relative to `xmlconf/ibm/`. OUTPUT columns pin historical
bytes only, not a comparison oracle or execution result.

| Original XML | Bytes | SHA-256 | Catalog OUTPUT (absent explicitly marked) | OUTPUT bytes / SHA-256 |
|---|---:|---|---|---|
| not-wf/P56/ibm56n01.xml | 204 | `de7d83c846fd10dbdba76f583afa81c8aa0b7b7f9da7293f39413ba88b184f0c` | absent | absent |
| not-wf/P56/ibm56n02.xml | 215 | `8a5526ed574a47f5e48f24c6f580d959118441fd923024f31478f9d8333ca0fc` | absent | absent |
| not-wf/P56/ibm56n03.xml | 217 | `79ca795c09d5382b3678a33ddd973b595a4a5a7cb43da895d6c4f74b471b6969` | absent | absent |
| not-wf/P56/ibm56n04.xml | 217 | `2c11105a51b174dd1055f70f4cfbc2adccabb21bd3b0a04fed8f8227cdfa6226` | absent | absent |
| not-wf/P56/ibm56n05.xml | 219 | `82cbd9c5b49c5d1d8e37c88932e9532318cb5b7b318ce4f0d1f64f96dc26204c` | absent | absent |
| not-wf/P56/ibm56n06.xml | 221 | `d0f05b98cf6815c51d62acce0174d249eb38fac3b7aa6a2f8e195c577d3c450a` | absent | absent |
| not-wf/P56/ibm56n07.xml | 212 | `3e57ce9626f9671996cba6714b74485e00353bf6d1bb12be405e7ab5f3a792e0` | absent | absent |
| invalid/P56/ibm56i01.xml | 370 | `26aa4b7221163e858604ae1f81168a5090d09e1f8b2b0b79c675d56660690d51` | invalid/P56/out/ibm56i01.xml | 181 / `d9aa3934beab6cddd584320c7f96b9a9c9a0b8dd078f0f1654aa0e3099cff687` |
| invalid/P56/ibm56i02.xml | 459 | `93ba9ec9570ccbe50f1354ca81dffeeafe713555446209fe273cdbfc03d9ba9c` | invalid/P56/out/ibm56i02.xml | 214 / `c09373d4014c752e14a7529967a797a31456d7b5ecf7141e98244721b7a66d16` |
| invalid/P56/ibm56i03.xml | 329 | `af548a90fb254a0141936f7340eed241b25c1863e1dde02ae24b6bc01a663b05` | invalid/P56/out/ibm56i03.xml | 154 / `a85829ea465d681b205b5d8aa184345fba9fc8a0c4f130e38fb29269ab4f3096` |
| invalid/P56/ibm56i05.xml | 350 | `073686635d3e4e0e0abc25bbf46660662486f496b69c405f180587bea1016485` | invalid/P56/out/ibm56i05.xml | 161 / `f848c1aba79057ac055bff35cf8530bbe220dd06ac7f153ed871020a1fd4e576` |
| invalid/P56/ibm56i06.xml | 411 | `55f1717be79d219de71280e142118a9880469b865cbe0f175557acf4c5386d2e` | invalid/P56/out/ibm56i06.xml | 183 / `9f4c30953e4cdccb2dadd7ed501223f53b3b1dba39e760f3a16ca9656ffd2a00` |
| invalid/P56/ibm56i07.xml | 481 | `e874cd07fe254b096dc0a7d350ceafb329a499607bb5d267c90b7512b427e96a` | invalid/P56/out/ibm56i07.xml | 222 / `6220f63661cdce3652b5563a2d59f45ad1802beb4c11ff354610eb9f6616e604` |
| invalid/P56/ibm56i08.xml | 576 | `2b245006b69393516dc0d50dd3d60d56ccff6a2c8daaba83297da371b702673a` | invalid/P56/out/ibm56i08.xml | 323 / `9bf19865314747f9f78124fcf8761dba50f64ccc50829e5c0fb5332562f934b7` |
| invalid/P56/ibm56i09.xml | 585 | `393861cbc7c1653b01fb30eb17846e61dc72cc7eb5207ba99316a4ec9f4b148e` | invalid/P56/out/ibm56i09.xml | 264 / `5d72b3d613e1d35c0bbe0e4e28e9d0731abea53eff99b6a9a18936b52f6122af` |
| invalid/P56/ibm56i10.xml | 688 | `a5919fb6f75ca8c80d3b38eceb6c3c2cb88176ee77ef4784ef5d4ba2315c38e8` | invalid/P56/out/ibm56i10.xml | 373 / `9c5f1a72caa284f729386513e78420742d5ba43808f5fb328624277a72353e01` |
| invalid/P56/ibm56i11.xml | 411 | `2088d29f148246fe3b0f8fa0d5ff0c99af8ceba7fb03c50a421daaa6c87dc265` | invalid/P56/out/ibm56i11.xml | 141 / `045874ef16bd50c30dff77cac1105118840f8fd83ef803475548266e8bf42fa1` |
| invalid/P56/ibm56i12.xml | 469 | `eb4d5036a4a3f13a1a1e3a685b9ae932427375cc3f12404fbe1a692632974702` | invalid/P56/out/ibm56i12.xml | 202 / `7fcd0377f0daf216d17195d0b088d4d5839c7fb08fca3d3eb6988b863f83d257` |
| invalid/P56/ibm56i13.xml | 478 | `da43c257ae5fe9e5d9c8515760d474923bbbd89ed67d84c594667ae70de28327` | invalid/P56/out/ibm56i13.xml | 229 / `f923af70a6cd01ecba88632857fc8a25f42d4628770f6850b4c58ac38850284e` |
| invalid/P56/ibm56i14.xml | 502 | `6ec528246ae25fa8fdeb9d58a157575b77d44e9b9b6bf9f46614c1b79656b556` | invalid/P56/out/ibm56i14.xml | 158 / `610eaab3bd2cf3fb910a27243f4f71b6a84ea61dbc4282559955796fb2d5a257` |
| invalid/P56/ibm56i15.xml | 583 | `2bea7adda9eba3e5086f33773d9ec66d2a6cd26138fed3527ed92b5e537c8a9b` | invalid/P56/out/ibm56i15.xml | 243 / `5399cadf4dacceaa371d28e8f66f87564dcac2af66d77ded886562a6db5295da` |
| invalid/P56/ibm56i16.xml | 558 | `51e3fd150917a79f64f5640f89772cf7121e0e4af6a22352b0421452f74e88b4` | invalid/P56/out/ibm56i16.xml | 258 / `b82e0c4e8bc959fb121ce052a97a0a378c744a084420d59b80743c9f4d53a0b0` |
| invalid/P56/ibm56i17.xml | 372 | `4849f180d87fb180e33883692f551fa59404d354991e183c7711703c6d79d51d` | invalid/P56/out/ibm56i17.xml | 162 / `198f23641c38db1e9fa09b9b3d0c491e995e4458b004cbc442d2ccd35c63dcca` |
| invalid/P56/ibm56i18.xml | 387 | `9a895a40beacdb47919f902f443596aef34671f6bd924b4b9afc0d8ec7a8bf96` | invalid/P56/out/ibm56i18.xml | 174 / `97b86d96708ee28d515132bb0980ceca0d82cd37ffed72925e0577e5ac164bda` |
| valid/P56/ibm56v01.xml | 530 | `693e2925c66cfbdcde2ef43fb4c4a07139a9111c8b42f1cc5af0f804723f23be` | valid/P56/out/ibm56v01.xml | 13 / `b71e4d17274636b97179ba2d97c742735b6510eb54f22893d3a2daff2ceb28db` |
| valid/P56/ibm56v02.xml | 374 | `169222f217e21b251c777118a84d4858e1ea5350039cd3af99e88616c1ba63ab` | valid/P56/out/ibm56v02.xml | 183 / `14e206dc4107a349563b8941438b3cdf51dd69bbf39f51d3ef2c23121e639dd2` |
| valid/P56/ibm56v03.xml | 333 | `e23f097135e6275b15a5f4fcb62387bedae59656e0550b17b8a16204304ec4a2` | valid/P56/out/ibm56v03.xml | 145 / `d62b75c5f422bdb437c52bedf9273b06fe44ff6fd806bf2f530b4956b75aec2e` |
| valid/P56/ibm56v04.xml | 467 | `19e29d15159b30acc0b2f2f1359e4de53b6ebdfe43972884d8efef888a9eb6f0` | valid/P56/out/ibm56v04.xml | 222 / `152219b95466120fe5e640f2507f65810026080a46f3f667a018d26016216a15` |
| valid/P56/ibm56v05.xml | 449 | `27f4d4d8e1b17052fdd9fa4ed351236f4a804687f0323a9bc4901168cfdd5031` | valid/P56/out/ibm56v05.xml | 200 / `584d228166aba74b440b48dd00a14a5993732477094d80656b3298f75864e07f` |
| valid/P56/ibm56v06.xml | 572 | `8b599ebb373e0a0441a9da03d4d283a1bf6e2bfd04655600657da7122751a0ee` | valid/P56/out/ibm56v06.xml | 319 / `e4e1f27e97e73fadf11f4e30255e27fb89e4bbb456def110472084cdcf3b2c67` |
| valid/P56/ibm56v07.xml | 673 | `754afd187ff58e17d8c665752a6ead5399352b0f8c283b737cac453b939e17db` | valid/P56/out/ibm56v07.xml | 360 / `a69c7a7c41b126d69bdca8b57c3ff876feabc5bc1bfc131e5e19839b1bad13dc` |
| valid/P56/ibm56v08.xml | 503 | `45541baacc8196643df2b0df6c6942f05f4fd762956efc0e849a8fad466cc90a` | valid/P56/out/ibm56v08.xml | 244 / `dfc9cb2fa59999661cc0847b488f2fcc9e4d80c0cb28eaf255b4dc36763be7c9` |
| valid/P56/ibm56v09.xml | 361 | `760543ad58f8c4542b695b93c0b13c274b466b304b3fc557ddb17a4066ff4442` | valid/P56/out/ibm56v09.xml | 151 / `b913c1960f6e3910840b151cd3729cacd0b97675d95562dc4514d68f7f3a789c` |
| valid/P56/ibm56v10.xml | 377 | `7209f83e6d6a6027604a3c27c9163df6832b08baa4ee9dbbec8e193d9d95317e` | valid/P56/out/ibm56v10.xml | 164 / `ab5fee9d8e88155cdb02413ea8b78fb898c972e316db1a36361a77a0890f200a` |

[56] requires exact case-sensitive keywords, independently of attribute-value
validity. The seven malformed declarations are unused but still syntax errors.
The following are scoped static source conclusions under REC §3.3.1, not parser
results or whole-document validity claims:

- **i01** (VC `id`): @c999 is not a Name.
- **i02** (VC `id`): Ac999 occurs as two explicit ID values.
- **i03** (VC `id-default`): ID has forbidden #FIXED "AC1999"; UniqueName is omitted in the instance, not explicitly supplied.
- **i05** (VC `id-default`): ID has forbidden literal default "BOGUS", even though explicit UniqueName="AC1999" overrides it.
- **i06** (VC `one-id-per-el`): Element type a declares two ID attributes first and second; their explicit distinct values do not cure the declaration violation.
- **i07** (VC `idref`): @456 is not a Name and cannot resolve to the sole ID AC456.
- **i08** (VC `idref`): BC456 is a Name but has no matching ID; the explicit ID is AC456.
- **i09** (VC `idref`): AC456 #567 fails Names because #567 is not a Name; explicit IDs are AC456 and BC567.
- **i10** (VC `idref`): EF456 DE355 matches Names but neither token matches the explicit IDs BC456 and AC567.
- **i11** (VC `entname`): ENTITY value "ima ge" is not one Name and does not name declared unparsed image.
- **i13** (VC `entname`): parsedentity is a Name but denotes a parsed external entity, not an unparsed entity.
- **i14** (VC `entname`): ENTITIES value #image1 @image fails Names and does not identify the declared unparsed image1/image2.
- **i15** (VC `entname`): image3 image4 matches Names but neither names declared unparsed image1/image2.
- **i16** (VC `entname`): parsedentity1 parsedentity2 matches Names but both declarations are parsed, not unparsed entities.
- **i17** (VC `nmtok`): NMTOKEN value "x : image" contains spaces, so is not one Nmtoken; colon itself is legal.
- **i18** (VC `nmtok`): NMTOKENS value "@lang y: #country" fails Nmtokens because @ and # are excluded; y: is legal.
- **v01**: All seven exact keywords are declared on a through g with #IMPLIED; root is empty, so no tokenized attribute values are exercised.
- **v02** (VC `id`): Explicit AC1999 is a unique Name; declared ID default is #REQUIRED.
- **v03** (VC `id`): Explicit AC1999 is a unique Name; #IMPLIED does not mean this attribute is omitted.
- **v04** (VC `id`): Explicit Ac999 and BC999 are distinct Names on tokenizer and b.
- **v05** (VC `one-id-per-el`): a and b each declare one ID, first and second respectively; explicit AC1999 and CD345 are distinct Names.
- **v06** (VC `idref`): Explicit IDREF AC456 is a Name matching explicit ID AC456.
- **v07** (VC `idref`): Explicit IDREFS AC456 Q123 matches Names and both explicit IDs AC456 and Q123; implied UName is present, not omitted.
- **v08** (VC `entname`): Explicit ENTITY image is a Name denoting declared unparsed image; gif is explicitly declared as a notation.
- **v09** (VC `nmtok`): Explicit x:image is a single legal Nmtoken, including its colon.
- **v10** (VC `nmtok`): Explicit x:lang y:country is a legal Nmtokens list; colons are legal XML NameChar characters.

- **i12** retains its existing primary `entname` pin and every field, including
  the missing-notation additional-cause note; only a satisfied [56] lexical
  link is appended. No duplicate production record shadows that pin.
- **i11/i12/i14/i15** also omit the declaration of notation `gif` used by NDATA.
  Entity Name links do not erase this ancillary validity failure. i13/i16 name
  parsed external entities; neither their system identifiers nor the image
  resource paths are retrieval instructions or required companions here.
- v02–v05 also satisfy the scoped ID/default/one-ID declaration constraints:
  #REQUIRED or #IMPLIED is legal; one ID per element **type** does not forbid
  IDs on distinct types. v03 and v07 explicitly supply their implied IDs.
- Names (ID/IDREF/ENTITY and plural lists) require Name starts; Nmtokens admit
  NameChar sequences. Spaces distinguish one token from a list. Colons in
  v09/v10 (and y: in i18) are legal here; no NS10 projection is made.
- v01 witnesses declarations only: its empty root supplies no values, IDREF
  targets or entities to validate. No invented i04, resource acquisition,
  changed finite validator cohort or changed output policy is implied.


### IBM XML10 P41 originals: Attribute

All 17 original members `xmlconf/ibm/{category}/P41/ibm41{suffix}.xml`
are pinned in `CURATED_PRODUCTIONS` by original-byte SHA-256 and XML10-ed5
profile, with individual rationales. The primary shared archive
`/home/chase/Coding/CSharp/Personal/Libraries/System.Text.Xml/corpus/w3c-20130923/original.zip`
was read directly; SHA-256 is
`f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb`.
Catalogs `xmlconf/ibm/ibm_oasis_{category}.xml` authenticate as:

| category | Catalog SHA-256 |
| --- | --- |
| not-wf | `86e535b523bced01e7de61d3e3c5596123173a97e94313a5a79453c0bbb2ab0e` |
| invalid | `1ea2a220ad9c1ffdb54bdc95d7857c3f0138d46a9cf1615cd91197f8b036399b` |
| valid | `821680178f03a3e74ca5488a512c5c758e7a74086637fe85d4b58a9461f5183f` |

Exact explicit TEST attributes are URI=`{category}/P41/ibm41{suffix}.xml`,
TYPE=`{category}`, ID=`ibm-{category}-P41-ibm41{suffix}.xml`,
ENTITIES=`none`, SECTIONS=`3.1`; invalid i01/i02 and valid v01 additionally
have OUTPUT=`{category}/P41/out/ibm41{suffix}.xml`. OUTPUT is absent for
not-wf n01–n14, including the external-reference cases; their ENTITIES remains
literally `none`. No catalog attributes are repaired or inferred.

The supplied REC `/var/tmp/stx-rule-registry-evidence-20261126T051046Z/xml.html`
was rehashed as `f58a4b9e1e5b8bac13fb55c4e5c7c8c5e2c176aa45ee68e2f1ab2498511927ec`.
Targets are XML10-ed5 §3.1 [41] Attribute (`Name Eq AttValue`), ValueType,
NoExternalRefs and CleanAttrVals; §4.1 textent; §3.3.2 RequiredAttr and
FixedAttr. Original SECTIONS=3.1 remains section-only, with no original
production or exact-rule citation. These are curated relevance links, not
original raw exact citations.

| Originals | Curated judgments |
| --- | --- |
| n01–n06 | [41] violated: missing Name, Eq, AttValue, Name+Eq, Eq+AttValue, Name+AttValue respectively. |
| n07–n09 | [41] violated: wrong order, respectively Name AttValue Eq, AttValue Eq Name, Eq Name AttValue. |
| n10/n11 | [41] satisfied lexically; NoExternalRefs violated directly/indirectly. Internal declarations establish this without external reads. |
| n12 | [41] satisfied lexically; textent (Parsed Entity) and NoExternalRefs violated by direct reference to external unparsed aImage. No image/notation fetch. |
| n13/n14 | [41] satisfied lexically; CleanAttrVals violated by direct/indirect replacement containing literal `<` in `have <lessthan> inside`, not an escaped lt reference. |
| i01 | [41] satisfied; ValueType violated because b@attr1 is undeclared. attr2=def and attr3=fixed are otherwise legal. |
| i02 | [41] and ValueType satisfied; FixedAttr violated by explicit attr3=shoudbefixed versus fixed, not by omission. CDATA admits that spelling. |
| v01 | [41], ValueType, RequiredAttr and FixedAttr satisfied: explicit value1/def/fixed meet their declarations. |

In i02, root `(PCDATA|b)*` is a children model naming an element PCDATA,
not mixed content `(#PCDATA|b)*`. The actual b child and inter-element
whitespace fit the children model; text inside b fits its own `(#PCDATA)`.
Potential undeclared PCDATA instances or root character data are not actual
content in this original. The catalog comment does not turn the fixed-value
mismatch into a CDATA-type violation.

No RequiredCompanions are added. Original n10/n11 `.ent` bytes contain
`<?xml verison="1.0"?>`; no claim that they parse is made or needed.
Per-link existing output semantics remain: VC links require validation,
WFC links do not, lexical [41] links add no validation flag. Satisfied lexical
syntax is not a document validity or acceptance verdict. No policy rejection,
processing credit, SDK, tests or harness execution is claimed; old oracles,
observations and schema are unchanged.


```sh
STX_XML_TEST_SOURCE_ROOT="$PWD" dotnet test tests/System.Text.Xml.Tests/System.Text.Xml.Tests.csproj \
  --filter 'FullyQualifiedName~FastCorpusRegressionTests.Fifth|FullyQualifiedName~RuleIndexOriginalCorpusTests|FullyQualifiedName~RuleIndexArchiveProjectionTests|FullyQualifiedName~CorpusEditionAuditTests'
```

The C# test-only audit uses the pinned private fixture and explicit trusted local
report paths, never follows paths/URLs selected by reports, and runs no index child
process. File preflight rejects directories, final links and empty files before
opening; stable trusted directories are required. Index inputs are bounded to
128 MiB, JSON duplicate keys rejected; output is bounded to 32 MiB and created
exclusively (existing output is never replaced). Bounds limit serialized bytes,
not heap or CPU time. An interrupted write can leave a partial invalid output.
The retired Python launcher formerly enforced atomic no-final-symlink opens,
nonblocking regular-file admission and process-group timeout/log limits; those
standalone process/CLI promises are not emulated by this local test lane.

## Inputs and trust

The registry contract is `Profiles:[{Id,RecommendationUri,SourceSha256,Rules:
[{Kind,Key,Name,Anchor}]}]`. Kinds are `production`, `WFC`, `VC`, `NSC`.
Production keys are raw numbers with optional lowercase suffix (`4a`, not
`[4a]` or `NT-Name`); named constraint keys equal their actual anchors.
The independent registry owner authenticates recommendation bytes. This tool
checks registry shape and target recommendation URIs, not the source digest
against remotely fetched bytes. Registry and matrix file hashes identify the
actual supplied inputs; neither is a signature or execution authentication.

Only XML10-ed5 / NS10-ed3 rows of the production Stream edition matrix are
indexed. Both require exactly 2,585 unique, ordered IDs and the pinned full
attribute fingerprint (canonical ASCII JSON of `[Id,Attributes]` pairs, sorted
object keys, compact separators, SHA-256). This includes every original
attribute, not just SECTIONS. Other matrix rows are not indexed. Matrix engine,
processing axes, baseline identity assertions, manifest/archive pins, selected
snapshot assertion and member/hash shape are checked. Observed input hashes
must occur in that snapshot assertion. Engine component hashes remain
**observed on disk, not verified loaded images**. Supplied provenance assertions
are not an independently authenticated execution or clean-source build.
No arbitrary report-level `pass` or exit code is used as acceptance evidence.

## Opt-in original archive member binding

The private original archive authenticates catalog and input identities. It is
snapshotted once (64 MiB bound), then its SHA-256 must match the fixed original
pin **before** ZIP or XML parsing. Parsing consumes those same retained bytes,
not a reopened file. C# `CanonicalCorpusAudit.BindCatalog` and `RuleIndexArchiveAudit`
replace the former Python catalog/binding call. No verifier child process or external
binary is executed by the index audit.

`RuleIndexOriginalCorpusTests` independently verifies the original catalog tuple
fingerprint, all 1,587 curated original identities and raw TEST attributes, and
five literal validity-control entries against the private pinned archive. A
compact independently pinned selection mask avoids duplicating the full curated
source tables. The former live-table drift guards passed before their source
retirement; C# independently pinned projections remain. Optional dated REC bytes
require explicit `STX_XML_TEST_REC_ROOT`; absence is reported, not claimed verified.
No checkout-local original fallback. The actual emitted unauthenticated-smoke is
refused in `CorpusEditionAuditTests` by the same index file/API path, preserving
unchanged input bytes and no index output.

`RuleIndexArchiveAudit` additionally checks the existing full Fifth Edition
report and the canonical reference inventory in-process. A compact independent
metadata mapping binds the reviewed 1,131 static originals, 179 companion
receipts and 277 existing historical OUTPUT identities (other fixtures retain
explicit null in output mode). Old independent complete binding fingerprints
fix both with/without-OUTPUT schemas, including the exact 1,670 + 48 observed
Fifth input bindings and all-null inventory. Each supplied snapshot member is
checked against the pinned archive; a separate metadata-only witness refuses a
hash present under the wrong name even without full-snapshot verification.
`RuleIndexArchiveContractTests` retains the direct binding metadata controls,
including explicit/null/omitted historical OUTPUT declarations, strict identity
fields, exact nine corrected overlay receipts and same-member snapshot refusal.
The independent static fixture digest pins membership/companion/output declarations;
the superseded Python projection and direct binding tests have been retired.

`RuleIndexCoverageAudit` retains the full finite source-coverage test: mandatory
1,670 XML/48 namespace original identities, the disjoint 1,352 curated + five
transport + 313 name-pin partition, original source hashes, and 1,592 linked
cases / 2,494 links / 125 rule records. Both forward/reverse projections and
nonexecution summaries match the independently pinned old source-only index.
The compact graph and independently captured former link/hash projections are separately pinned.
This source-only projection is not execution evidence; no source link supplies
runtime credit. The separate C# index builder checks actual observations and
citations. The former Python API/CLI and process-safety tests passed before the
standalone tool and launcher were retired.

Both target rows must match the original 2,585 ordered catalog IDs and full
attributes. Every non-null input hash must match the bytes and length of its
catalog-selected ZIP member and the **same named** selected-snapshot Member
record, not merely a hash found elsewhere. Both rows share one catalog inventory
and one digest per distinct observed input member. Member reads are bounded
at 4 MiB (the fixed authenticated archive bounds the population).

Only the nine original misc cases (`hst-bh-001`–`006`, `hst-lhs-007`–`009`)
receive the known path correction. Their authenticated raw catalog paths must
be exactly `xmlconf/eduni/namespaces/misc/001.xml`–`009.xml`; actual bytes
come only from the corresponding `xmlconf/eduni/misc/` members. The supplied
`AppliedOverlay` must equal the existing canonical correction fields and
ordered nine IDs, including its reason. No returned path is opened or used
to select an archive member. Null hashes remain not-run; null pass/fail is
rejected in this mode.

`ArchiveBinding` records the authenticated archive hash/length, scope and each
non-null binding's profile, ordinal, ID, raw catalog path and actual member
hash/length. This authenticates selected input identity, **not execution,
loaded binaries, outcomes or conformance**. Other snapshot entries and null
inputs are not independently byte-verified except the reviewed sources with `RequiredCompanions` below. All validation and serialization
finish before the existing exclusive output creation. Without `--archive`,
the legacy report shape and `build(matrix, registry)` interface are unchanged.
Source authorship alone is not execution/readiness approval; new-mode runtime
verification remains deferred to the coordinator-authorized gate.

## Citation versus observation

Every target registry rule is emitted, including rules with an empty
`ExplicitCitationIds`. Every corpus ID retains all attributes, raw SECTIONS,
status, execution status, input hash, coverage classification and reasons.
A null hash means not-run; non-null hashes use EditionMatrix's execution
mapping (`pass`, `fail` -> `mismatch`, `policy-excluded`, otherwise
`indeterminate`). Shared parser observations are not independent rule tests.

Authentic metadata includes adjacent brackets (`[48][49]`), comma lists
(`[77, 78]`), section-only forms (`B.`, `2.2,4.1`), and erratum brackets
(`[E2]`). Only whole numeric production brackets are accepted, never ranges,
partial matches, errata or arbitrary anchor strings. Malformed groups make the
citation ambiguous. Section numbers alone never become production references.
Multiple productions remain qualified, not exact one-rule evidence.

RECOMMENDATION is provenance, not an edition override. VERSION 1.1,
other recommendation families, historical editions and missing/unspecific
EDITION do not yield exact target links. EDITION is target test applicability,
not authentication of the original SECTIONS citation edition. Even an exact
RECOMMENDATION token (`XML1.0` or `NS1.0`) and EDITION matching the target
cannot authenticate that citation. No original citation-edition authority is
available here, so this catalog yields no exact production links. Tokens with
suffixes are not accepted as the target recommendation. In particular,
`invalid-sa-140/141` cite `XML1.0-errata4e` [4]/[5] with EDITION=5;
both remain qualified, never silently linked to fifth-edition productions.
Original XML productions **84–89** mean **Letter, BaseChar, Ideographic,
CombiningChar, Digit, Extender**; later editions renumbered these. Original
names are shown as historical context, never silently linked by number to a
later edition. XML1.0 corpus citations with no edition remain qualified even
when a number looks unchanged. This intentionally underclaims exact evidence.

## Separate curated fixture evidence

`CuratedFixtureEvidence` and rule-level `CuratedFixtureIds` are a finite manual
mapping, not original exact SECTIONS. Five transport witnesses were checked
against the pinned original.zip (archive SHA-256 above/in the tool) and current
`tests/System.Text.Xml.Tests/CorpusTransportAgreementTests.cs`:

| ID | XML10-ed5 production | Archived original member | Rationale |
| --- | --- | --- | --- |
| element00 | 42 ETag | sun/not-wf/element00.xml | Truncated end tag |
| element01 | 42 ETag | sun/not-wf/element01.xml | Missing final > |
| encoding01 | 81 EncName | sun/not-wf/encoding01.xml | Leading space |
| hst-lhs-007 | 80 EncodingDecl (related grammar only) | eduni/misc/007.xml | BOM/declaration conflict is 4.3.3 prose, not production 80 syntax |
| o-p01pass1 | 1 document | oasis/p01pass1.xml | Optional prolog; nonvalidating ordered-event fixture |

The exact ID/SHA-256 tuples are frozen in `CURATED_TRANSPORT` and emitted as
`PinnedInputSha256`. Original catalog entries are in sun/sun-not-wf.xml,
eduni/misc/ht-bh.xml and oasis/oasis.xml. These transport links remain unchanged; named constraints below are separate.
A non-null mismatching matrix input hash fails closed, even if that hash occurs
elsewhere in the snapshot. Null inputs retain relevance metadata with
`InputHashMatched=false`, not an execution result. Policy/nonexecuted rows
never gain a behavioral pass or diagnostic from this mapping. Supplied matrix
observations remain separate and unchanged. No test execution is inferred from
reviewing current test source; this mapping is fixture-level relevance, not
proof of general rule conformance. Mutation checks cover mismatched hashes and
missing registry rules. Future additions require independent original-byte,
catalog and test-oracle review, not inference from numeric citations.

## Metadata-pinned production relevance (original bytes, not diagnostics)

XML10-ed5 **production [26] VersionNum** has one additional curated witness,
`x-rmt-008b`. Its `CURATED_PRODUCTIONS` entry uses the same catalog, byte-hash and kind/key checks as the named constraints.
Directly read the shared `/home/chase/Coding/CSharp/Personal/Libraries/System.Text.Xml/corpus/w3c-20130923/original.zip`: 1,574,648 bytes,
SHA-256 `f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb`.
Member `xmlconf/eduni/errata-4e/008.xml` is 110 bytes, SHA-256
`47edc0a393831164e8d8003cb2581903dfd86f7d6639e4dd19a9b25fce013fbf`,
and begins with raw `<?xml version="1.7"?>`. It contains an internal
`<!ELEMENT foo ANY>` declaration and `<foo/>`, not rewritten input.

The original TEST in `xmlconf/eduni/errata-4e/errata4e.xml` has exactly
`VERSION="1.0" RECOMMENDATION="XML1.0-errata4e" SECTIONS="2.8 4.3.4"
URI="008.xml" ID="x-rmt-008b" TYPE="valid" EDITION="5"`.
The same catalog selects the same member separately as `ID="x-rmt-008"`,
`TYPE="error"`, `EDITION="1 2 3 4"`, with the other attributes unchanged.
That earlier-edition ID gains no curated link. The pinned XML REC bytes below
were rehashed and [26] reads `VersionNum ::= '1.' [0-9]+`; `1.7` satisfies
that production. This is not a named WFC/VC, a validity assertion, or an
isolated whole-document oracle.

The primary flat evidence entry retains `Kind=production`, `Key=26`,
`Expectation=production-satisfied` and omits `RequiresValidation` entirely.
Additive `AdditionalRules` link satisfied local [23] XMLDecl, [24] VersionInfo
and [28] doctypedecl syntax on the **actual original**, not a DTD-free variant.
The declaration has VersionInfo with S, literal version, Eq and matching quotes;
EncodingDecl and SDDecl are absent. The DOCTYPE has Name foo, no ExternalID,
and a legal internal subset declaring foo ANY. These are local grammar claims,
not whole-document validity or parser diagnostic attribution.

Explicit `RequiredCompanions=[]` admits this pin to the existing optional
`--archive` static source verification, including null/not-run inputs; the
original needs no external member. With `--fixture-outputs`, it emits
`HistoricalOutput=null`: the original TEST omits OUTPUT. Absence of a historical
output oracle is not absence of actual parser behavior, an empty output, or a
successful output comparison. The ROOT catalog DTD (`xmlconf/testcases.dtd`)
defaults ENTITIES to none, NAMESPACE to yes and RECOMMENDATION to XML1.0;
explicit RECOMMENDATION XML1.0-errata4e wins. OUTPUT is #IMPLIED, not defaulted.
The pin preserves literal TEST attributes rather than adding effective defaults.

The shared ZIP and `/var/tmp/stx-rule-registry-evidence-20261126T051046Z/xml.html`
were rehashed for this extension against their existing pins. Inspection of the
same catalog's version-related descriptions and §2.8/§4.3.4 entries found only
the 008/008b same-member pair, not another directly applicable unpinned ed5
VersionNum original pair. Name-character edition cases are not VersionNum pins.

Native System.Xml rejection of version 1.7 is a backend limitation, not an ed5
syntax violation or a pass. Token-reader default/exact-version rejection is
policy; its opt-in admits VersionNum but the original's DTD remains unsupported.
Neither rejection nor a DTD-free token witness earns original-corpus credit.
The existing decoded candidate original-fixture control is separate from token
policy and native behavior; source expectations are not execution evidence.
No input is rewritten to version 1.0, no earlier-edition error selection is
linked as an ed5 pass, and no observations or old oracles are changed.
Existing named-constraint output is unchanged. All metadata/hash/kind-key
checks apply, including null-input relevance without execution credit.
Raw `SECTIONS="2.8 4.3.4"` remains section-only, with no [26] citation and
no exact rule keys; this curated link does not change its qualification.
Matrix observations remain untouched: no native acceptance or rejection is
inferred from grammar relevance. The production-engine-only matrix guard
is unchanged; this does not admit candidate/validation matrices.

### First-binding originals: grammar versus declaration semantics

Directly inspected catalog, XML, companion and OUTPUT bytes in the shared
`/home/chase/Coding/CSharp/Personal/Libraries/System.Text.Xml/corpus/w3c-20130923/original.zip`.
The six `CURATED_PRODUCTIONS` pins retain exact original catalog attributes and
input SHA-256. All have TYPE=valid; sa has ENTITIES=none, not-sa has ENTITIES=both.
Catalog SECTIONS is `3.3 [52]` for 045/006/010/026 and `4.2` for 086/025.
Thus [52] is already exact raw evidence: these curated links corroborate it,
not create another raw citation. [71]/[72] are curated lexical relevance only.

| ID suffix | Grammar satisfied | Separate first-binding semantics and original OUTPUT |
|---|---|---|
| valid-sa-045 | [52] AttlistDecl, both declarations | §3.3: first a1=v1 wins over z1; `<doc a1="v1"></doc>` |
| valid-sa-086 | [71] GEDecl, both declarations | §4.2: first e is empty; later quoted `<foo>` is a legal EntityValue but is never expanded; `<doc></doc>` |
| valid-not-sa-006 | [52] AttlistDecl | Internal subset is processed before external subset: v1 beats w1, external a2=w2 survives; `<doc a1="v1" a2="w2"></doc>` |
| valid-not-sa-010 | [52] AttlistDecl | Internal v1 beats external v2; `<doc a1="v1"></doc>` |
| valid-not-sa-025 | [72] PEDecl | External subset declares **internal** PEs: e=x, e=y, then v with quoted %e;. First e wins under §4.2; expansion builds quoted x, and %v; supplies the ATTLIST default; `<doc a1="x"></doc>` |
| valid-not-sa-026 | [52] AttlistDecl | Internal subset declares external PE e and expands %e; **before** the local ATTLIST. Companion a1=w1 is first; local a1=x1 loses, local a2=x2 survives; `<doc a1="w1" a2="x2"></doc>` |

[52] is `AttlistDecl ::= '<!ATTLIST' S Name AttDef* S? '>'`, not
[53] AttDef or an invented first-binding constraint. Production satisfaction
alone establishes neither §3.3 attribute binding nor §4.2 entity binding.
In particular, internal-subset location does not make 026's later local
attribute declaration override a previously encountered PE declaration.

The four required companions use the existing P32 Member/Bytes/Sha256 schema
(all members below are under `xmlconf/xmltest/valid/not-sa/`):

| Member | Bytes | SHA-256 |
|---|---:|---|
| 006.ent | 66 | `d1f65cf046b0b16c192c8d03702c056d787f2bf4854fa244190cdb0403f718a4` |
| 010.ent | 56 | `fb16517ede1980858afdab438156b07761ef8c8438b6f7df5fb61d7804769f58` |
| 025.ent | 112 | `af647d960a92aeb75906108eb856018852adce9c757682f554520f93e17af8ea` |
| 026.ent | 30 | `c8d780d44b86d55f8e82023a00ddea5cbbbc96e9b4c56b45b6ac4a14af5f7a48` |

Archive binding now checks companions on production pins as well as named
pins, including with null observed input hashes. Existing input hash, null
status, metadata and policy checks are unchanged. These source identities and
static OUTPUT expectations are not actual retrieval evidence. Nonvalidating
processors may omit external subset/parameter-entity processing (§5.1); an
observed output, particularly 010's identical internal-only result, does not
by itself prove retrieval. In 026, if a nonvalidating processor skips `%e;`,
§5.1 bars processing the subsequent local attribute-list declaration: the
original has no `standalone="yes"` declaration. Skipping the PE does not make
`x1` the binding default. No resolver permission or execution credit is added.

### Namespace NE08: names and validity-only ID/IDREF tokens

Five complete original members from the primary shared
`corpus/w3c-20130923/original.zip` (archive pin above) have curated
NS10-ed3 **[4] NCName** violations under
[§7](https://www.w3.org/TR/2009/REC-xml-names-20091208/#Conformance):

| ID | Member under `xmlconf/eduni/namespaces/1.0/` | SHA-256 | Name context |
| --- | --- | --- | --- |
| rmt-ns10-042 | 042.xml | `2ff7553efa457354141c5f61a7560112f22b528203ecd052d298da9eebfaa8e2` | PI target `a:b` in the prolog, not a subset |
| rmt-ns10-043 | 043.xml | `8adddafc4435c4303a3e0a6b823cc6aeffa9f6e1a4983a228f0a94ffb0734bc7` | Internal entity declaration `a:b` |
| rmt-ns10-044 | 044.xml | `47555bc24bcb1b73f0c01d060614b4d994296ef9d225860ab8261748a7511ed2` | Internal NOTATION declaration `a:b` |
| rmt-ns10-045 | 045.xml | `185ed22b1d5adaf1c1e1d9ed9198e6af78fae94180b8e42aba74d2b2662e65ce` | Declared ID value `a:b` (validity only) |
| rmt-ns10-046 | 046.xml | `b2747ef9b0b31a7402a275553b2d64e759057eea8ece882b90c7f2b941c5f92d` | Parent IDREF `a:b` and matching child ID `a:b` (validity only) |

The authenticated catalog `xmlconf/eduni/namespaces/1.0/rmt-ns10.xml`
has exactly `RECOMMENDATION="NS1.0" SECTIONS="NE08" URI="042.xml"
ID="rmt-ns10-042" TYPE="not-wf"` for 042; 043/044 substitute only
URI and ID. For 045/046, URI and ID also substitute their suffix and
`TYPE="invalid"`. These full per-case attributes and original hashes are pinned in
`CURATED_PRODUCTIONS`. The 044 comment/catalog description says entity,
but its actual declaration is NOTATION. Its `SYSTEM "notation"` literal
is not an external subset or evidence of retrieval; no companion is required.

The registry identifies `(NS10-ed3, production, 4)` as `NCName`, anchor
`NT-NCName`, distinct from XML10-ed5 [4] `NameStartChar`. Section 7's
colon-free requirement for the first three name contexts is distinct from its
namespace-validity requirement for tokens required to be XML Names for XML
validity. In 045 the declared ID **value**, not its attribute name, is `a:b`.
In 046 the parent's IDREF points to the actual matching child ID `a:b`.
These tokens are legal XML Names but contain colons, violating NCName for
namespace validity; no WFC or undeclared-IDREF claim is made.

All five entries use `Expectation=production-violated` and route only to
NS10-ed3. Only the 045/046 links explicitly emit `RequiresValidation=true`
and claim that nonvalidating observations cannot prove namespace validity.
The 042–044 links still omit the flag; [4] has no global validation flag.
Existing VC/NSC flags and all prior link shapes are preserved. Raw NE08 stays section-only,
with empty production/exact-rule keys: the catalog does **not** cite [4].
Existing observations/counts, prior records, hash guards, null-input semantics
and optional `--archive` binding are unchanged. This is curated relevance,
not an execution verdict, parser diagnostic or source/readiness approval.

### IBM P32: standalone declaration VC

Three originals, `ibm-invalid-P32-ibm32i01.xml`, `ibm-invalid-P32-ibm32i03.xml`
and `ibm-invalid-P32-ibm32i04.xml`, link only to XML10-ed5 VC
[`vc-check-rmd`](https://www.w3.org/TR/2008/REC-xml-20081126/#vc-check-rmd).
Raw catalog `SECTIONS="2.9"` remains section-only. Original XML, catalog
attributes and required external-subset member/Bytes/Sha256 are pinned in
`CURATED_NAMED`, derived directly from the authenticated original.zip.
The four external first-binding fixtures also emit `RequiredCompanions`.

The XML and DTD declarations, not instance comments, establish the relevance:
i01 omits externally defaulted color; i03's external NMTOKEN declaration
changes whitespace normalization; i04 has direct whitespace in externally
declared element-only content, regardless of xml:space. All specify
standalone=yes. These are validity-only witnesses, not isolated diagnostics.

With `--archive`, `ArchiveBinding.StaticFixtureSourceVerification` separately
records verified original XML and exact required DTD bytes/hash/length even
for null/not-run inputs. The pinned XML member must equal the original catalog
mapping for that same ID. Cached member identities are reused. This is static
fixture/source verification: it does **not establish parser retrieval**, matrix
snapshot membership or execution. The existing non-null input snapshot gate is
unchanged; reviewed companions neither satisfy nor extend it. No report-supplied
path or URI is read, and no resolver, repairs, validation behavior or
diagnostic-count credit is added. No execution/readiness approval is implied.

### Opt-in historical fixture OUTPUT identities

Add `--fixture-outputs` with `--archive` to emit `HistoricalOutput` on each
existing `ArchiveBinding.StaticFixtureSourceVerification.Fixtures` entry.
The flag requires `--archive`; omission is rejected before loading inputs or
creating output. The Python `bind_archive` keyword `fixture_outputs` defaults
to `False`. With the option off, archive and no-archive shapes are unchanged.

The scope is exactly the source-pinned original-plus-required-companions
fixtures for the matching target/profile and case identity, not all curated
cases or all catalog OUTPUTs. Pinned `CatalogAttributes` must equal the trusted
original attributes, including OUTPUT presence and spelling. A present but
empty OUTPUT or an orphan OUTPUT/member join is rejected. Selection uses only
the trusted fixed-archive inventory's `ExpectedMember`, never matrix, report
or output paths, guessed paths or OUTPUT3. The existing cached `identity()`
records `Member`, `Bytes` and `Sha256` from archive bytes. No I/O outside the
archive is used to obtain OUTPUT bytes. A missing referenced member fails
through the main error handler before final output creation.

`HistoricalOutput` is a separate historical identity, or explicit JSON `null`
when the original catalog has no OUTPUT. Of the current 80 XML10-ed5 fixtures
with required companions, 49 name nonempty output files and 31 omit OUTPUT.
These counts describe the pinned sources, not parser outcomes. The field is independent of the observed
input/hash, including null inputs. `HistoricalOutputScope` describes this
limited claim without changing the existing source-verification `Claim`.
This establishes no snapshot membership, execution, output comparison,
validation or parser retrieval; it does not expand the selected snapshot or
weaken the existing non-null input binding gate.

### IBM P51 originals: Mixed syntax and separate validity constraints

Exactly 11 originals are mapped: n01–07/i01/i03/v01/v02; no i02.
All add XML10-ed5 [51] Mixed, violated for n01–07 and lexically satisfied
for the other four. The unchanged IBM catalog attributes are URI
`{category}/P51/ibm51{suffix}.xml`, TYPE `{category}`, ID
`ibm-{category}-P51-ibm51{suffix}.xml`, SECTIONS `3.2.2`, and ENTITIES
`parameter` only for i01/v02, otherwise `none`. Categories are `not-wf`,
`invalid`, and `valid` for n/i/v. Only the four i/v entries explicitly name
OUTPUT, `{category}/P51/out/ibm51{suffix}.xml`; n entries omit it.
Catalog hashes are the unchanged IBM hashes at the top of this document.

All paths below are relative to `xmlconf/ibm/` in the pinned archive.

| XML member | Bytes | SHA-256 | Source evidence |
|---|---:|---|---|
| not-wf/P51/ibm51n01.xml | 213 | `deca7aefd3dc593ee2be8beb68b1f6a22332a44e3ab873279e1a2d222c5dfff2` | Wrong-case #pcdata. |
| not-wf/P51/ibm51n02.xml | 222 | `f67057a9bf2c2eda2d0b44ed9afc39da3f3bc347cbcab8ad285ae2c4eb00e2b6` | #PCDATA follows Names instead of coming first. |
| not-wf/P51/ibm51n03.xml | 205 | `da08375141aca968a6565b4b7d471717addc982019011cc6ebf6b45d33e570ae` | Missing pipe before a. |
| not-wf/P51/ibm51n04.xml | 209 | `619c3f6dd3dedb25f4c172297b0b4d9dc089e53ee57bb277ed6561131d3f1865` | #CDATA is not #PCDATA. |
| not-wf/P51/ibm51n05.xml | 213 | `429ef19fc9bd673b32af73ec6a28407a12cd653de0c38f6eb7848cbe80087611` | Names require adjacent )*. |
| not-wf/P51/ibm51n06.xml | 217 | `15028efca3d6d47cd25c0249c3070a3ee1717f5fe1362e30395434ca49a48348` | ] replaces ). |
| not-wf/P51/ibm51n07.xml | 213 | `56508db3441bdf538145457d5663100ac0dca943a93483baee681397ec618c07` | Missing ); bare * cannot follow #PCDATA. |
| invalid/P51/ibm51i01.xml | 225 | `daee97bdd1c378d95f43c216a84a2bdf47441ed437ef31837044664a1ad5ae11` | Expanded e is legal Mixed; separate nesting VC violated. |
| invalid/P51/ibm51i03.xml | 409 | `cd366ef30f6afa170fcd12a1cf992628ad7297d82dfb11c6b54be3cf6eccf1e3` | e (#PCDATA\|a\|a\|b\|c)* is lexical Mixed; a occurs twice. |
| valid/P51/ibm51v01.xml | 604 | `d4cd10d0a95f8fdd15ccb22f3f69eedf0d67f2ea53d6c9e2e72936eefcf0ee5e` | a–i are lexical Mixed examples. |
| valid/P51/ibm51v02.xml | 336 | `c536cc8f463d440a0b895da067c46ea442e364c13eb1cbf323a55e0bce6a0f77` | Expanded Mixed and properly nested groups. |

Only two referenced DTDs enter `RequiredCompanions`:

| Member | Bytes | SHA-256 |
|---|---:|---|
| invalid/P51/ibm51i01.dtd | 375 | `ee142998a57a5391a542e0ce05517e0f86a311579171f5ab39cd99e5b61f4a33` |
| valid/P51/ibm51v02.dtd | 495 | `153022f97bc8794b8852abe35a07927843b697eda711cf56b6226a499a260893` |

For i01, DTD inclusion pads mixed1 and mixed2, yielding
` (#PCDATA|  c|b|a)* ` for e. This satisfies [51], but mixed1 contains the
opening parenthesis and mixed2 the closing one: separate `vc-PEinGroup`
constraint-violated. e is unused; root instantiates only a and b.
i03 instead uses an internal subset with no SYSTEM identifier: the archived
`ibm51i03.dtd` is unrelated and is not required. Its unused e repeats **a**,
not b, so `vc-MixedChildrenUnique` is constraint-violated independently of
[51] and instance use. Root again instantiates only a and b.

v01 exercises legal `(#PCDATA)*` (a/c, with optional S) as well as
`(#PCDATA)` (b/g/h/i, with optional S). d/f name c and e names c,b,a;
when Names occur, the trailing adjacent `)*` is mandatory. Actual root
children are a,b,c,d,e; d contains c and e contains a,b,c, alongside text.
f/g/h/i are declaration-only examples, not instance coverage.

In v02, mixed0 `(#PCDATA|c)*` is included **inside mixed1's EntityValue**
under §4.4.5, without §4.4.8 padding. Later DTD inclusion of mixed1 adds
padding and supplies d's whole group. mixed1.5 supplies only `c| b`, no
parentheses, inside e's literal `(#PCDATA|  c| b  |a)*`. mixed2 supplies i's
whole `( #PCDATA )` group. `vc-PEinGroup` is constraint-satisfied. Actual
instance use is the same as v01; f/g/h/i remain unused.

All four explicit OUTPUT members were inspected in the archive: i01/i03
are each 78 bytes, SHA-256
`bf253cd00d7b083193ba8afaa51c93fd272ce392e551240b43013165b728d619`;
v01/v02 are each 200 bytes, SHA-256
`9946b682f7a8a68c6e92c480aa1e0ff6fd9773cacfe73bbdb309c7bf5b2cb0be`.
These are historical identities, not output comparisons or validation.
The required-companion tally increases by only two (both have OUTPUT).

Normative basis: dated XML10-ed5 REC §3.2.2
[[51] Mixed](https://www.w3.org/TR/2008/REC-xml-20081126/#NT-Mixed),
[No Duplicate Types](https://www.w3.org/TR/2008/REC-xml-20081126/#vc-MixedChildrenUnique),
[Proper Group/PE Nesting](https://www.w3.org/TR/2008/REC-xml-20081126/#vc-PEinGroup),
[§4.4.5](https://www.w3.org/TR/2008/REC-xml-20081126/#inliteral) and
[§4.4.8](https://www.w3.org/TR/2008/REC-xml-20081126/#as-PE).
Static source review only: no source correction, parser execution, broad
validity, retrieval, output-comparison or backend-conformance credit.

### IBM P23: XML declaration grammar

The six valid P23 originals, ibm23v01–06, cover VersionInfo alone, with
EncodingDecl, with SDDecl, and with both optional fields in order, including
permitted trailing whitespace. The six negatives, ibm23n01–06, respectively
omit VersionInfo, put encoding first, put both optional fields first, use
`<?XML`, omit the closing question mark, or open with `<!xml`. The uppercase
case cannot be a processing instruction either: [17] PITarget excludes XML
in every case combination.

`XMLDECL_FIXTURES` pins the twelve original byte hashes, with individual
rationales and the raw IBM catalog attributes. Each gets a curated XML10-ed5
[23] XMLDecl link; only n04 gets a second link to [17]. Their original
`SECTIONS="2.8"` remains a section citation, not an exact production citation.
These links express grammar judgments, not parser results. Runtime and report
verification remain pending.

### IBM P49/P50: choice, sequence and group/PE nesting

All 17 cataloged originals are pinned: P49 n01–n06, P50 n01–n07,
and i01/v01 for each. The shared primary ZIP was read directly and matched
`f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb`.
The dated `xml.html` REC matched
`f58a4b9e1e5b8bac13fb55c4e5c7c8c5e2c176aa45ee68e2f1ab2498511927ec`.
Exact XML member hashes and raw TEST attributes remain in the curated rows:
`URI`, `TYPE`, `ID`, `ENTITIES`, `SECTIONS="3.2.1"`, plus OUTPUT only
for i01/v01. Raw section-only citations gain no exact rule keys.

The thirteen syntax cases violate their local [49] choice or [50] seq.
P49 n06 `(a |b *` both lacks `)` and separates `b` from `*` by S;
the star is not an adjacent occurrence suffix. P50 n03 `(a,a|b)` mixes
separators at one group level. P50 n05 `((a|b),,a)?` and n06
`((a|b) (b|a))` contain legal nested choices, which cannot repair the
missing outer particle or comma. The malformed aElement is unused by the
text-only root instance; that does not excuse declaration syntax.

After §4.4.8 PE space padding, the four external subsets have legal local
group grammar. Proper Group/PE Nesting (§3.2.1 `vc-PEinGroup`) is a separate,
validation-only judgment:

| Case | Expanded declaration model (spaces retained) | Nesting and instance use |
| --- | --- | --- |
| P49 i01 | child1 ` (a\|b  \|c) ` | violated: opening in choice1, closing in choice2; child1 unused |
| P49 v01 | child1 `(a , (a\|b\|c) ,c )`; child2 `( a\|b \|c)` | satisfied: choice1 contains a whole group; choice2 contains no parentheses; both child types unused |
| P50 i01 | child1 `( (a,b,c )\|c)` | violated: inner opening in choice1, inner closing literal; outer parentheses literal; child1 unused |
| P50 v01 | child1 ` (a,b,c) `; child2 `( a,b ,c)` | satisfied: seq1 contains a whole group; seq2 contains no parentheses; both child types instantiated with a,b,c in order |

Every instance has root containing a then b; b has c and text. P50 v01
has two c elements containing child1 and child2 respectively. These are
static original-content observations, not validating executions or whole-document
validity verdicts. P50 i01 additionally links its legal expanded outer [49]
choice, separately from its inner [50] sequence and nesting violation.

Only these four new rows require DTD companions:

| Original DTD under `xmlconf/ibm/` | Bytes | SHA-256 |
| --- | --- | --- |
| `invalid/P49/ibm49i01.dtd` | 241 | `c901bd03f969cde24ceb93e67bea2cc78fba62d21ff6d345d3b818efc4c70f6a` |
| `valid/P49/ibm49v01.dtd` | 334 | `1495b552019fef9f24c1d998d2f491f4e5193ef2a811960485f0b29b2f8db07e` |
| `invalid/P50/ibm50i01.dtd` | 194 | `51283b40322018cc6e976de4ac8f16e6371b2ddf4e6de72339e3d2c4d79f9b2d` |
| `valid/P50/ibm50v01.dtd` | 315 | `2870d0ffbbba001f8cde59be9591c98ffa0cd76ef6792461531b6203363c3c41` |

The ZIP also contains `invalid/P49/ibm49i02.xml` and its `out/` member,
but no matching DTD or original catalog TEST. They are orphan archive
members, not catalog IDs: no curated row or matrix exclusion is added.
The four cataloged OUTPUT members are nonempty; the revised fixture-output
tally records archive identity only, not retrieval, comparison or execution.
No tests, SDK or harness were run; independent review and verification remain
coordinator gates.

### Internal entity content: `not-wf-sa-074`

The catalog cites §4.3.2, not a numbered production. That section requires an
internal general parsed entity’s replacement text to match [43] `content`.
The declared `e` starts with `</foo>` and opens a new `<foo>`; it cannot close
and reopen the caller’s element. This curated [43] violation applies to the
replacement text, not the flattened document. In the literal, the declaration
is well-spelled under [9] and [71], and `&e;` is a correct [68] reference.
[78] applies to external parsed entities. No RequiredCompanions are needed.
The links do not change the syntax verdict or attribute a diagnostic.

### IBM P11: contextual SystemLiteral grammar

`SYSTEMLITERAL_FIXTURES` pins exactly eight original IBM P11 members and their
SHA-256 hashes. All link to XML10-ed5 **production [11] SystemLiteral**:
v01/v02 contain empty double/single-quoted literals; v03/v04 contain quoted
`student.dtd`. In n01/n02 the first matching quote closes the legal literal
`"student"` / `'student'`: [11] is satisfied, despite catalog `TYPE="not-wf"`.
The following `.dtd` is outside the complete ExternalID, so these two also link
to violated **production [28] doctypedecl**. In n03/n04 no matching closing
quote occurs by EOF, violating [11]. No [75] link is needed.

Categories are explicit original catalog data, never inferred from the rule
expectation. Raw TYPE/ID/URI, `SECTIONS="2.3"`, and ENTITIES are retained:
only v03/v04 have `ENTITIES="parameter"`; all others have `none`. Only valid
cases have OUTPUT. The section citation remains non-exact. Curated links use
the dated REC registry's anchored production kind/key, not filenames or titles.
Contextual subproduction satisfaction is not document well-formedness,
validity, or a parser pass. No retrieval or companion is required for this
lexical judgment, including v03/v04; no external-subset validation is claimed.
Runtime and report verification remain pending.

### IBM P54/P55: AttType and exact StringType

Nine additional XML10-ed5 pins were read directly from the shared primary
`corpus/w3c-20130923/original.zip` (SHA-256
`f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb`).
The supplied dated `xml.html` was rehashed to
`f58a4b9e1e5b8bac13fb55c4e5c7c8c5e2c176aa45ee68e2f1ab2498511927ec`.
Its §3.3.1 [54] AttType chooses StringType, TokenizedType or EnumeratedType;
[55] StringType is exactly the case-sensitive literal `CDATA`.

| Original member under `xmlconf/ibm/` | Bytes | SHA-256 |
| --- | --- | --- |
| not-wf/P54/ibm54n01.xml | 217 | `9b38e4726dc336835316aec5a0f1dc0d324870baa6137b8a081f1789959d77f1` |
| not-wf/P54/ibm54n02.xml | 249 | `70fb852eda97a9e4401efa67848cfbf88b638853cb16211037b051399bd2dfbc` |
| valid/P54/ibm54v01.xml | 1857 | `dec5604c178f9f1bb6be67d72c6bd3d07cf555e1fa4d0a281cd19aed32472370` |
| valid/P54/ibm54v02.xml | 368 | `cd31b75ac43ed938d93f8aa4ee85b6531663c192a91c0280e51fabaf9922c92f` |
| valid/P54/ibm54v03.xml | 220 | `25e4290f9767e52f3c18d04a59073a945bca7fb879fda5c2be58b88c983070f6` |
| not-wf/P55/ibm55n01.xml | 248 | `5b1eab0e52885db5e475184d76a40ffe675e675fa52237f5dce61430ec8ec8bd` |
| not-wf/P55/ibm55n02.xml | 235 | `7ba25ba4da1c3cd5839937181360916c22fba64c59bf46f0f2de3532f54fcd21` |
| not-wf/P55/ibm55n03.xml | 251 | `81bca19ba482a2bc2d139f6f43a4e80c202d2323d31ef708d54b0fb11242a3e0` |
| valid/P55/ibm55v01.xml | 254 | `11a182287d068fc8fec405244bc32be9cb951405eff07ec2baa2e82798e86b12` |

Exact explicit catalog TEST attributes are pinned in source. Each has
`URI` equal to the table path, `TYPE` equal to its first component,
`ID="ibm-{TYPE}-P{production}-{stem}.xml"`, `ENTITIES="none"`, and
`SECTIONS="3.3.1"`. Catalogs are `xmlconf/ibm/ibm_oasis_{TYPE}.xml`.
Only P54 v02/v03 and P55 v01 have explicit
`OUTPUT="valid/P{production}/out/{stem}.xml"`; P54 v01 has **no OUTPUT
attribute**, despite an existing archived out member. No companions are added.

P54 n01's unused declaration has `BOGUSATTR`; n02 has bare `PCDATA`,
not an AttType. `#PCDATA` belongs to Mixed element content; it is not an
attribute type either. P55 n01/n02/n03 use `cdata`, `#CDATA`, `CData`:
all violate [55] even though their a declarations are unused. `#CDATA`
is neither `CDATA` nor `#PCDATA`. P55 v01 declares CDATA and supplies `Hello`.

P54 v01 declares CDATA, all seven [56] tokenized types (ID, IDREF, IDREFS,
ENTITY, ENTITIES, NMTOKEN, NMTOKENS), [59] `(good|bad)`, and one [58]
NOTATION attribute with the single alternative `UTF-8`. Both [57]
alternatives are witnessed. The ENTITY/ENTITIES values are unparsed entity
**names** `xmltech` and `IBMlogo`; their system identifiers are not retrieved.
The two notation declarations gif and UTF-8 do not mean two NOTATION
attributes or alternatives. jattr2=`good` and jattr3=`fixed` are explicit
instance attributes; implied jattr4 is absent. No default insertion is shown.

P54 v02 instantiates x's CDATA with `Madhu` and y's NMTOKENS with the
single digit-leading token `1.a.name.token.but.not.a.name`: legal Nmtoken,
not Name. z's [57]/[59] `(x|y)` declaration is unused. Additional links are
[55]/[56]/[57]/[59], not [58]. P54 v03 witnesses [55] with `hello world`.
These scoped declaration links are not attribute-value VC judgments or full
conformance credit. Earlier independent P54 validation report evidence remains
independent and unchanged; neither these source links nor historical outputs
replace it. A derived Third Form is not the original historical OUTPUT oracle.

All four historical valid out members actually exist and their attributes
match the originals: v01 retains all explicit attributes above and omits
jattr4 (also retaining a notation-only DOCTYPE); v02 retains x/y attr values,
v03 retains `att="hello world"`, and P55 v01 retains `att="Hello"`.
This is static byte inspection, not a canonical-output comparison run.

| Historical out member under `xmlconf/ibm/valid/` | Bytes | SHA-256 |
| --- | --- | --- |
| P54/out/ibm54v01.xml | 660 | `1ebe45f5fb5036e72f31ae46d67ca23b4d60c2a4de6b2bfad2b1a8354584a004` |
| P54/out/ibm54v02.xml | 92 | `0e37fa1284be2a50873fe3e36c56857e8eb788aee01292730d95e4c95cbe4bb6` |
| P54/out/ibm54v03.xml | 61 | `610af6ce31e24b3b099bf962d267fb8abc05c0e36d025eb8a9178117c5cb6a08` |
| P55/out/ibm55v01.xml | 93 | `41c2fb60788482a05f279d23da173e6120679e20a7da09791af9a8b4fa79220c` |

No SDK, tests, harness or parser execution was performed. Independent review
and coordinator verification remain pending.

### IBM P57/P58/P59: enumerated types, original bytes only

Exactly 23 cataloged originals are pinned: 15 not-wf, three invalid and five
valid. The shared primary ZIP SHA-256 is
`f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb`;
the supplied dated REC xml.html SHA-256 is
`f58a4b9e1e5b8bac13fb55c4e5c7c8c5e2c176aa45ee68e2f1ab2498511927ec`.
No companion, resolver or retrieval behavior is added.

Complete explicit catalog attributes are preserved by the data-driven builder:
URI is the member path below, TYPE its first component, ID is
`ibm-{TYPE}-P{production}-{stem}.xml`, ENTITIES is `none`, SECTIONS is
`3.3.1`. Catalog is `xmlconf/ibm/ibm_oasis_{TYPE}.xml`.
Only invalid/valid entries explicitly have OUTPUT, equal to
`{TYPE}/P{production}/out/{stem}.xml`; all 15 not-wf entries omit it.
Section citations remain section-only; these curated links do not rewrite them.

All member paths below are relative to `xmlconf/ibm/`.

| Original XML member | Bytes | SHA-256 |
| --- | ---: | --- |
| not-wf/P57/ibm57n01.xml | 224 | `a6721cd0b7c8e70724837c9d236e1ae9697f06320c7cff23b46fca6c6821f7cd` |
| not-wf/P58/ibm58n01.xml | 300 | `87c20d95395eaf1dd24f74eade5ec4c6c822608542c2d61408235043a52f0b54` |
| not-wf/P58/ibm58n02.xml | 298 | `833b13dc002b5c82429cb20c86fdd63e7c0eed96adc31546fffad25d1d3b5779` |
| not-wf/P58/ibm58n03.xml | 298 | `e61e4cf246dd8ae308d6c6c83730ee95afbbbb454ac400ff1933048580d79d45` |
| not-wf/P58/ibm58n04.xml | 306 | `ab851eadfac45941e3444b4e058085a45b5e0b304a46b066e8defb64b6638a50` |
| not-wf/P58/ibm58n05.xml | 294 | `addf93fd49f139cb2d913a935e9a7427ed287a7e420c8afd0d5bfc0dcac57bab` |
| not-wf/P58/ibm58n06.xml | 392 | `027125a2fc69ee42c0f38c10cdbba84ac4786f311f6cb67875bb0461f7b242be` |
| not-wf/P58/ibm58n07.xml | 299 | `c284375b01607f1d1b58248cb53cdf9fecf4aa30c24d012aaed23e7f94b94a60` |
| not-wf/P58/ibm58n08.xml | 309 | `dc737932b039871c9fa54d06577497106f1c560e20a84d8614facc862d922568` |
| not-wf/P59/ibm59n01.xml | 264 | `eecfa7e7c2251b8c28f911a6c61ba2eb3b121a5641c9c88b4a8ef274d1320bec` |
| not-wf/P59/ibm59n02.xml | 269 | `0e21c19bf386e79a02588c0de6b64b764b9b481c4e254f6f0f2ee4658fa351d8` |
| not-wf/P59/ibm59n03.xml | 300 | `aeff664bd082bdecb42940032eeb0fefa944123bc2490216d51052fa06bed029` |
| not-wf/P59/ibm59n04.xml | 287 | `1cb5d12549c90339a01aafa91c4e2e1ec3143dc41b01d77cc7f999b8a7166c4d` |
| not-wf/P59/ibm59n05.xml | 271 | `24ac0a2c7ad0de39273338a5445d9d67ed2194178aa8b5cd651e51c56cea9acd` |
| not-wf/P59/ibm59n06.xml | 269 | `780fd6fad177d276e0086077e22aaa262526bcfdf6d3d471dcb9038ea268d143` |
| invalid/P58/ibm58i01.xml | 560 | `0c8573d3eb53d4f55a70744ed0dc96a94776d7898b807c52afc67931be2b615d` |
| invalid/P58/ibm58i02.xml | 547 | `33f8c0dc09df4f6119aab7183f73e5fa7103bff0b50b3ea1b03b08a033894c00` |
| invalid/P59/ibm59i01.xml | 394 | `5ec1c803b02a7500bde0aa6a0e17835ba389f0d515b0758efd951d848ccb3e5f` |
| valid/P57/ibm57v01.xml | 370 | `10cbdab9916cda152db7e788a0306dbd31c792f01b096102f4ca546c996146eb` |
| valid/P58/ibm58v01.xml | 618 | `6f7a5228dea3db4001039d77905d34683a16cc9886ccb6ec00776920fc7aa6fa` |
| valid/P58/ibm58v02.xml | 548 | `3872de709aee34c8e5c8225128ec83a2a56a46bd25408b9fd55cbade9d035f14` |
| valid/P59/ibm59v01.xml | 476 | `97c94faeda93a5c01b248c138fd631e783a21fe6c0a3b139c78761b119e71bf3` |
| valid/P59/ibm59v02.xml | 385 | `35366668a5f2d18b28fe1863ed19e829d4c8bb77a5649369b0c10dae89cec691` |

Local source judgments (not diagnostic attribution):

- **P57n01**: NMTOKEN is a complete legal TokenizedType [56] and AttType [54]. The next (a|b) occupies DefaultDecl [60], not a second type: it violates [60] and AttDef [53]. NMTOKEN (a|b) is not EnumeratedType [57]. Independently root is EMPTY but contains text; the syntax failure precedes that validity issue.
- **P58n01**: Lowercase notation is not the exact NOTATION keyword; the unused one declaration violates [58].
- **P58n02**: NOTATION this) lacks the required opening parenthesis.
- **P58n03**: NOTATION () lacks the required Name.
- **P58n04**: NOTATION (this lacks the closing parenthesis before #IMPLIED.
- **P58n05**: (this) is a legal Enumeration [59], hence EnumeratedType [57] and AttType [54]. NOTATION then appears in the DefaultDecl slot and violates [60]/[53]; this is not a corrupt enumeration. The whole reordered (this) NOTATION is not NotationType [58].
- **P58n06**: NOTATION (this,that) uses comma instead of pipe. three is unused and undeclared as an element; neither fact repairs the declaration syntax.
- **P58n07**: NOTATION(this) lacks mandatory S after NOTATION; three is unused.
- **P58n08**: NOTATION ("this") has quotes where Name is required; three is unused.
- **P59n01**: () lacks the mandatory first Nmtoken; pipe and further tokens are optional, not mandatory.
- **P59n02**: (enum lacks the closing parenthesis.
- **P59n03**: (enum,two) uses comma instead of pipe.
- **P59n04**: ("enum") quotes a token where bare Nmtoken is required.
- **P59n05**: enum) lacks opening parenthesis, just like n06. Catalog prose claims missing white space, but the archived declaration and instance comment show missing opening parenthesis. Distinct full XML bytes and IDs are retained.
- **P59n06**: enum) lacks opening parenthesis, just like n05; full XML hash differs because the instance prose differs.
- **P58i01**: NOTATION (base64|uuencode) satisfies [58]. Selected raw is declared as a notation but is NOT listed; Notation Attributes is violated by membership, not missing declaration. blob is non-EMPTY; no default or resource retrieval is involved.
- **P58i02**: NOTATION (base64|uuencode|raw|ascii) satisfies [58]. Selected raw IS listed, but raw AND unselected ascii lack notation declarations. Notation Attributes is violated independently of selection; declaring only raw would leave ascii erroneous. No repaired input substitutes for these original bytes.
- **P59i01**: (one|two) satisfies [59]; explicit ONE matches neither case-sensitive Nmtoken, violating Enumeration. Element declarations named one/two are irrelevant to token membership.
- **P57v01**: a att (a|b) and b att NOTATION (a|b) witness both [57] alternatives, [59] and [58]. a and b notation names are declared; both elements are ANY, not EMPTY. Actual <a/><b/> omit both #IMPLIED attributes: no selected enumeration or notation value and no default insertion are witnessed. Separate notation/element namespaces allow the shared names; no ancillary validity violation is established by this source inspection.
- **P58v01**: Five declarations witness singleton/multiple notation names and optional S. this/that are declared, each element is ANY and has one NOTATION attribute, with distinct alternatives. None of one through five is instantiated: declaration-only, no selected value witness.
- **P58v02**: blob uses explicit base64, listed in (base64|uuencode|raw); all three are declared notations. blob is #PCDATA, not EMPTY, and has only one NOTATION attribute; alternatives are distinct. No default insertion or system-identifier retrieval is witnessed.
- **P59v01**: Six lexical enumeration patterns are legal; repeated two attr declarations do not combine into one list: XML uses the first binding (enum). The later declarations are ignored for binding. No one/two instance appears, hence no value-membership or default-insertion witness.
- **P59v02**: num value is explicitly one, a listed Nmtoken in (one|two). This witnesses Enumeration membership, not a reference to the separately declared element one.

The dated REC §3.3.1 distinguishes
[[57] EnumeratedType](https://www.w3.org/TR/2008/REC-xml-20081126/#NT-EnumeratedType),
[[58] NotationType](https://www.w3.org/TR/2008/REC-xml-20081126/#NT-NotationType) and
[[59] Enumeration](https://www.w3.org/TR/2008/REC-xml-20081126/#NT-Enumeration).
P57n01 and P58n05 separately link their satisfied local types and violated
[[60] DefaultDecl](https://www.w3.org/TR/2008/REC-xml-20081126/#NT-DefaultDecl)/
[[53] AttDef](https://www.w3.org/TR/2008/REC-xml-20081126/#NT-AttDef).
The attempted production named by the catalog is not a substitute for the first
failing grammar slot. Other negative declarations are unused too; unused
declarations still must have legal syntax.

[Notation Attributes](https://www.w3.org/TR/2008/REC-xml-20081126/#notatn),
[Enumeration](https://www.w3.org/TR/2008/REC-xml-20081126/#enum),
[One Notation Per Element Type](https://www.w3.org/TR/2008/REC-xml-20081126/#OneNotationPer),
[No Notation on Empty Element](https://www.w3.org/TR/2008/REC-xml-20081126/#NoNotationEmpty)
and [No Duplicate Tokens](https://www.w3.org/TR/2008/REC-xml-20081126/#NoDuplicateTokens)
are validation-only VCs, not mandatory nonvalidating rejection requirements.
The existing link emitter retains its VC validation-only flag.
Declaration-level satisfaction is not evidence that an absent instance attribute
selected a value. In P59v01, repeated declarations are governed by §3.3's
first-binding rule, not the within-one-list No Duplicate Tokens constraint.

Historical validation evidence remains independent and unchanged, including
independent errors and repaired-input observations. A validator rejecting P58i02
for undeclared raw need not report undeclared ascii too; that does not erase the
second source error. Repairing only the selected name cannot establish original
validity. Neither repaired witnesses, these curated source judgments, nor
historical OUTPUT identities replace any original validation oracle or broaden
its scope.

All eight explicitly named OUTPUT members were inspected directly in the ZIP:

| Historical OUTPUT member | Bytes | SHA-256 |
| --- | ---: | --- |
| invalid/P58/out/ibm58i01.xml | 357 | `8e20bbd462ce5d5a334fb86454cf49a9e503c7c423861b50e9813afaa92a3df0` |
| invalid/P58/out/ibm58i02.xml | 336 | `a768d4359901337485c372757e79cd9c70f4b23224d50bcb88f41c5cff5ebbff` |
| invalid/P59/out/ibm59i01.xml | 180 | `2b01e8bc23b36bac44608b9aa85a3d1aa850dd797655f401a566f4908d4c1f08` |
| valid/P57/out/ibm57v01.xml | 162 | `379b36000bd142e033e7a3ce95f112b1f45f43622e18ef7cf1019e88ec33d1d2` |
| valid/P58/out/ibm58v01.xml | 166 | `39b8d11045be4ab67d81256c22977f2d8d66771c085fe29bfc2a25367dac3af8` |
| valid/P58/out/ibm58v02.xml | 357 | `df8e23c26f802d8703b6f61f6e884aea53ebf67390ba671e9a898ecedd74dbb9` |
| valid/P59/out/ibm59v01.xml | 46 | `b21d402e66d6796908a152bf4a9b639bb10988077052e3ed5b74b78601b24378` |
| valid/P59/out/ibm59v02.xml | 171 | `5fd152c8bed75594d6c76cb06a557d15a57b18721980c0432b313cb7e2b44283` |

P57v01 OUTPUT retains the notation declarations and empty a/b instances without
att; P58v01 retains notation declarations but no one–five instances.
P58i01/i02 OUTPUT preserves explicit raw (even though invalid); P58v02 preserves
base64. P59i01 preserves ONE, v02 preserves one, and v01 has no typed instances.
These are historical source identities, not successful validation or a canonical
comparison. No new OUTPUT emission scope is added: the existing opt-in
required-companion output mechanism is unchanged and these rows have no
RequiredCompanions. No SDK, tests, harness or parser execution was performed;
independent review and coordinator verification remain pending.

## Named-constraint adjudication (original bytes, not diagnostics)

The additional finite `CURATED_NAMED` pins retain original catalog attributes,
archive member path, ID and original-byte SHA-256. Effective matrix attributes
must contain every pinned original attribute unchanged; inherited attributes
remain untouched. Non-null wrong hashes, wrong metadata and missing **kind +
key** registry entries fail closed. Same titles or keys in WFC and VC do not
alias: rule-level IDs are joined by both kind and key, never title alone.
Each pin retains its primary `Kind`, `Key`, `Expectation`, `Rationale`; id04 has `AdditionalRules`, a list with those same four fields; the production
pins for IBM P23 n04 and P11 n01/n02 also use it. The production pins above share metadata
checks, not named-constraint output semantics. Links are
emitted primary first, then additional rules in listed order. Every exact
kind/key pair must exist before any links are returned; duplicate pairs in
one pin are rejected. All links share the same original-byte hash, catalog
attributes and case identity; each has its own rationale. Output schema remains
version 1, with separate flat evidence entries, not an AdditionalRules field.

For `rmt-e2e-9a` and `rmt-e2e-9b`, `defattrvalid` applies to the unused default:
`undeclared` satisfies the `Name` syntax, whereas `7` does not. `entname` applies
to the explicit instance value `declared`, which names an unparsed entity in both
originals. Both links require validation; neither is a parser observation or a
reason to retrieve a system identifier. The raw catalog citation remains `E9`.

For `rmt-e2e-2a` and `rmt-e2e-2b`, the catalog cites `E2`. The curated XML10-ed5
links distinguish the violated `NoDuplicateTokens` validity constraint from the
satisfied list grammar: [59] Enumeration accepts the two Nmtokens in E2a, and
[58] NotationType accepts the two Names in E2b. Neither production requires the
alternatives to be distinct. Only the VC link requires validation; neither link
is an observed validating diagnostic or a change to the matrix verdict.

The exact dated REC snapshots reviewed were
`/var/tmp/stx-rule-registry-evidence-20261126T051046Z/{xml,ns}.html`:
XML SHA-256 `f58a4b9e1e5b8bac13fb55c4e5c7c8c5e2c176aa45ee68e2f1ab2498511927ec`;
NS SHA-256 `b4a649e5fdab9852d68eca21442481599164949bcdee5549f2ec7e38fb3cd3a8`.
Named mappings require those registry source hashes (still input assertions,
not independent authentication). Recommendation URIs and case observations
are unchanged. No exception message, aggregate result or existing test name
is used to allocate named-rule credit.

Nine XML10-ed5 **WFC wf-entdeclared** witnesses are the six xmltest originals
072/073/076/077/078/180 and IBM P68 04/05/07. Direct byte review shows missing
or case-mismatched general entities, indirect missing references, or entity
use before declaration in an attribute default. Each has no external subset
or parameter references, so the WFC applies. Catalog descriptions alone are
not authoritative: IBM 05 actually references the entity in content, although
its description says attribute. WFC and VC Entity Declared are distinct
anchors (`wf-entdeclared` / `vc-entdeclared`); those nine witnesses make no
VC Entity Declared claim.

XML10-ed5 **VC vc-entdeclared (§4.1)**: original `rmt-e3e-13` is a separate
validity-only witness. Independently read from
`/var/tmp/stx-p3-corpuszip01/original.zip` (the pinned archive hash above),
`xmlconf/eduni/errata-3e/E13.xml` is 252 bytes, SHA-256
`40470ff5f2281476ed4521e066d85122e9cc240f1fa916f97bd095644540fa14`.
Its explicit TEST attributes in `xmlconf/eduni/errata-3e/errata3e.xml` are
`RECOMMENDATION="XML1.0-errata3e" SECTIONS="E13" URI="E13.xml"
ID="rmt-e3e-13" TYPE="invalid"`. The internal `%pe;` expands to
`<!ENTITY ent1 'text'>`; content instead references undeclared `&ent2;`.
There is no standalone declaration and no external subset. The pinned Fifth
Edition REC §4.1 applies the VC to non-standalone documents with parameter
entity references, even internal ones; the WFC's internal-subset-only branch
requires no parameter entity references. This is the E13 boundary, not a
same-title WFC mapping or an inference from the catalog description alone.
Original `SECTIONS="E13"`, historical recommendation and existing citation
qualification remain unchanged; this curated link does not authenticate E13
as an exact Fifth Edition citation. `%pe;` occurs between declarations ([28a],
[69]); `&ent2;` is spelled as a correct [68] reference but `ent2` has no
entity declaration. The issue is the VC, not well-formedness. No
RequiredCompanions are needed. The existing facility emits
`RequiresValidation=true`; no validity execution, nonvalidating credit or
original-byte rewrite is claimed.

### E15a–l: Element Valid

`ELEMENTVALID_FIXTURES` explicitly pins twelve original members
`xmlconf/eduni/errata-2e/E15{a–l}.xml`, individually reviewed from the shared
primary `corpus/w3c-20130923/original.zip` with the archive hash above, against
the pinned XML REC's §3 VC
[`elementvalid`](https://www.w3.org/TR/2008/REC-xml-20081126/#elementvalid).
Each row has its own original-byte SHA-256, expectation and rationale.
The original catalog is `xmlconf/eduni/errata-2e/errata2e.xml`; exactly five
raw TEST attributes are retained: `RECOMMENDATION="XML1.0-errata2e"`,
`SECTIONS="E15"`, `URI="E15{suffix}.xml"`, `ID="rmt-e2e-15{suffix}"`
and explicit `TYPE` (`invalid` for a–d/g/h; `valid` for e/f/i–l).

| Case | VC expectation | Independent original-content rationale |
| --- | --- | --- |
| E15a | violated | EMPTY forbids `&empty;` even though its replacement text is empty. |
| E15b | violated | EMPTY forbids the comment. |
| E15c | violated | EMPTY forbids `<?pi xxx?>`. |
| E15d | violated | EMPTY forbids even the literal space (S). |
| E15e | satisfied | `(foo*)` children match; the internal entity's literal-space replacement text matches permitted S. |
| E15f | satisfied | `(foo*)` children match; `&#32;` in the internal entity value expands at declaration time, leaving S as replacement text. |
| E15g | violated | Direct `&#32;` between children is a character reference, not S, despite yielding a space. |
| E15h | violated | `&#38;#32;` in the entity value leaves `&#32;` as replacement text: a character reference, not S. |
| E15i | satisfied | `(foo*)` children match; the intervening comment is permitted. |
| E15j | satisfied | `(foo*)` children match; the intervening PI is permitted. |
| E15k | satisfied | Literal `(PCDATA\|foo)*` is children, not Mixed: PCDATA is a Name, without `#`. The foo children match and the comment is permitted. |
| E15l | satisfied | Literal `(PCDATA\|foo)*` is children, not Mixed: PCDATA is a Name, without `#`. The foo children match and the PI is permitted. |

These are curated XML10-ed5 named-VC judgments, not authentication of the
historical E15 citation as a Fifth Edition citation. Raw SECTIONS remains
section-only and gains no exact rule key. Existing descriptors, observations,
status, hash guards and projections are unchanged. All twelve links use the
existing `RequiresValidation=true` facility, including satisfied expectations;
none establishes document validity, a validating diagnostic or a nonvalidating
pass. No validating run or report was added; runtime verification remains pending.

NS10-ed3 **NSC nsc-AttrsUnique**: 035 repeats the identical attribute;
036 uses distinct prefixes bound to the same URI and the same local name.
037 is the positive control: same local name but different URIs is allowed.

The additional originals 038–041 also satisfy **NS10-ed3 NSC
nsc-AttrsUnique**, despite their explicit catalog `TYPE="invalid"`. In each,
`a:attr` has expanded name `{http://example.org/~wilbur}attr`, whereas
unprefixed `attr` has no namespace. Their equal local names do not collide.
The pinned Third Edition REC places this constraint in §6.3 (`uniqAttrs`,
`nsc-AttrsUnique`), explicitly permitting this prefixed/unprefixed combination
because the default namespace does not apply to attribute names. The historical
catalog's raw `SECTIONS="5.3"` remains section-only, not an exact rule citation.

| ID suffix | Element bearing the attributes | Default namespace binding | Original XML bytes | Original byte SHA-256 |
| --- | --- | --- | --- | --- |
| 038 | `bar`, no namespace | absent | 193 | `79977d740500941275ced9bd9be883d1c31fbc972dfc2559d6b20b0f4259474e` |
| 039 | `b:bar`, `http://example.org/~kipper` | `http://example.org/~wilbur` | 301 | `1a8cc7d5962271c8dc4197e8daca681359e47f88c334cf4fdd9308b101203899` |
| 040 | `bar`, `http://example.org/~wilbur` | `http://example.org/~wilbur` | 290 | `051d767fc95489601c86cb04589070859a2c55a157b88f02518597d9787a1eb5` |
| 041 | `a:bar`, `http://example.org/~wilbur` | absent | 244 | `ba24c9a10d3a32279d4b1682941e7938969ce4106a7ade3f45b7d5bd70333fa5` |

These bytes and the catalog were read directly from the shared primary archive
`/home/chase/Coding/CSharp/Personal/Libraries/System.Text.Xml/corpus/w3c-20130923/original.zip`,
whose SHA-256 matches the pin above. Members are
`xmlconf/eduni/namespaces/1.0/{038,039,040,041}.xml`. Their catalog
`xmlconf/eduni/namespaces/1.0/rmt-ns10.xml` has exactly five explicit TEST
attributes for each: `RECOMMENDATION="NS1.0" SECTIONS="5.3"
URI="{suffix}.xml" ID="rmt-ns10-{suffix}" TYPE="invalid"`.
All are pinned in `CURATED_NAMED`, with separate original-content rationales.
The dated `ns.html` snapshot above was also hash-checked against its pin.

Only these four new curated links are added, each `constraint-satisfied` with
the existing NSC `RequiresValidation=false` semantics. No production, WFC or VC
link is inferred. Element namespace bindings do not determine attribute
uniqueness; neither the catalog's invalid category nor this NSC judgment is a
DTD validity verdict. Original 035–037 pins, raw citations, observations, schema,
hash/metadata guards and per-link semantics are unchanged. No parser execution,
report verification or readiness approval is claimed.

### Default declaration names and namespace values: originals 001–006

The six links target only NS10-ed3 §3 [3]
[DefaultAttName](https://www.w3.org/TR/2009/REC-xml-names-20091208/#NT-DefaultAttName),
`production-satisfied`: each lexical attribute name is exactly `xmlns`.
This production says nothing about the attribute value or processor outcome.

Authentication read the primary archive
`/home/chase/Coding/CSharp/Personal/Libraries/System.Text.Xml/corpus/w3c-20130923/original.zip`
directly (1,574,648 bytes; SHA-256
`f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb`).
Original catalog `xmlconf/eduni/namespaces/1.0/rmt-ns10.xml` has SHA-256
`c853f87e10180879e95bd1f924e91c9abd3d277acb654259d4479094dcb4d54e`.
Each TEST has exactly five explicit attributes: `RECOMMENDATION="NS1.0"`,
`SECTIONS="2"`, `URI="{suffix}.xml"`, `ID="rmt-ns10-{suffix}"`, and
TYPE as below. These are pinned unchanged beside the individual hashes.
Members are `xmlconf/eduni/namespaces/1.0/{suffix}.xml`.

| Suffix | Bytes | Original member SHA-256 | Raw TYPE | Literal namespace value and separate judgment |
| --- | --- | --- | --- | --- |
| 001 | 196 | `c82dbe9e3b0c14d9da9c25184728788f57ef17277f0546ecd89106c1931a660f` | valid | `http://example.org/namespace`: absolute HTTP URI reference. |
| 002 | 234 | `7903ce7786c42f79f60e928b3209e108c0437aee925ea9087b649fffa83920a7` | valid | `zarquon://example.org/namespace`: absolute URI-reference syntax with a fictitious/unregistered scheme; syntax is not scheme registration or retrieval. |
| 003 | 219 | `3b21fb5fd926db91838d77b991f611acf5d625118168b982cf22cf24badb9ff8` | valid | `http://example.org/namespace#apples`: absolute URI reference with a fragment, not prohibited by §2.2. |
| 004 | 187 | `6cc982131ac3ce84997b5359ad5410bb4f6cf820941f148aba93a84acba8ddcb` | error | `namespaces/zaphod`: relative-path URI reference, deprecated, not prohibited. |
| 005 | 195 | `88b32168a25d64933cde5d0e8e30f01ab1e5c6795f99637506063bdc5cee6a72` | error | `#beeblebrox`: fragment-only same-document relative URI reference, deprecated, not prohibited. |
| 006 | 217 | `2bfb967623cb35d22aa796498824d321d03178315fb1f9f9b253a9f0d73017ec` | error | `http://example.org/rosé`: original `encoding="iso-8859-1"` makes raw byte E9 U+00E9. This IRI spelling is not an RFC3986 URI reference; no percent-encoding repair is applied. |

The dated source `/var/tmp/stx-rule-registry-evidence-20261126T051046Z/ns.html`
was rehashed as `b4a649e5fdab9852d68eca21442481599164949bcdee5549f2ec7e38fb3cd3a8`,
matching the NS10-ed3 pin. [§2.1](https://www.w3.org/TR/2009/REC-xml-names-20091208/#concepts)
defines namespace identification by an RFC3986 URI reference;
[§2.2](https://www.w3.org/TR/2009/REC-xml-names-20091208/#iri-use)
deprecates relative references, including same-document ones, rather than
prohibiting them. §3 separately requires the normalized declaration value to
be a URI reference or empty string; lexical [3] satisfaction does not establish
that requirement for 006. §3 also says direct schema retrieval is not a goal.
[§7](https://www.w3.org/TR/2009/REC-xml-names-20091208/#Conformance)
addresses document conformance. The processor exception in the authenticated
Third Edition is actually in
[§8](https://www.w3.org/TR/2009/REC-xml-names-20091208/#ProcessorConformance),
not §7: checking namespace names for URI-reference syntax is **NOT REQUIRED**.
Thus even 006 supplies no forced fatal-error or acceptance expectation.

These value judgments are prose, not fabricated registry rules, URI observations,
or execution credit. Raw section-only citations, catalog valid/error categories,
optional matrix, old oracles, observations and archive-binding behavior remain
unchanged. No SDK, tests, harness or parser execution was performed; this is
source authorship only, pending independent review and coordinator verification.

### Namespace comparison: originals 007–012

Six additional original members link only to NS10-ed3 §6.3
[`nsc-AttrsUnique`](https://www.w3.org/TR/2009/REC-xml-names-20091208/#nsc-AttrsUnique).
The reasoning applies NS10-ed3 §2.3 namespace-name comparison after XML
§3.3.3 attribute-value normalization, not URI equivalence. Raw `SECTIONS="1"`
is retained as section-only: it supplies no generic or exact rule citation.
No production, WFC or VC link is inferred from it.

The shared primary `corpus/w3c-20130923/original.zip` named above was read
directly and its SHA-256 matched
`f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb`.
All six members are under `xmlconf/eduni/namespaces/1.0/`.
The original catalog `xmlconf/eduni/namespaces/1.0/rmt-ns10.xml` has SHA-256
`c853f87e10180879e95bd1f924e91c9abd3d277acb654259d4479094dcb4d54e`.
Each TEST has exactly five explicit attributes: `RECOMMENDATION="NS1.0"`,
`SECTIONS="1"`, `URI="{suffix}.xml"`, `ID="rmt-ns10-{suffix}"`, and
`TYPE="valid"` for 007/008 or `TYPE="not-wf"` for 009–012.
These exact attributes and individual member digests are pinned in `CURATED_NAMED`.

| Suffix | Bytes | Original member SHA-256 | Attributes Unique judgment |
| --- | --- | --- | --- |
| 007 | 529 | `f3541e84b6a28dc9f22ab5fbe784699f37b55e16789893017011078db357deb6` | satisfied: `http://example.org/wine`, `http://Example.org/wine`, `http://example.org/Wine` differ by exact codepoints, including host/path case. |
| 008 | 536 | `4735825bcc0f7f6b3d831324ec1fd13770aafdc691b50763852bd98c9e61e1d8` | satisfied: `http://example.org/~wilbur`, `http://example.org/%7ewilbur`, `http://example.org/%7Ewilbur` differ by exact codepoints; no percent decoding or escape-case normalization. |
| 009 | 475 | `f502fb7c36fe61a0cdc67bb98efe6962d92eb6b5e94202a627a621db88f6f70c` | violated: both namespace names literally equal `http://example.org/~wilbur`. |
| 010 | 490 | `fe52417b26d98d7741f9b8c6a2d1077303096deb852180dcbedf3587591f9974` | violated: numeric character reference `&#x7E;` becomes `~`, not a URI normalization operation. |
| 011 | 508 | `5eb43e37937dc0569199c74b9556e7eed725b605dc0dac20e2f7b15366ca91d4` | violated: internal general entity `tilde` has replacement text `~`; `&tilde;` produces the same namespace name. |
| 012 | 472 | `4dede8c9498eadf6d39dbec5f1afa489d5ef6df95b9a1bdc4d453bb99344671b` | violated: internally declared non-CDATA `xmlns:b NMTOKEN` loses edge spaces in `" urn:xyzzy "`, equaling `xmlns:a="urn:xyzzy"`. |

All have local name `attr`: distinct namespace names make the expanded names
distinct in 007/008; equal normalized namespace names make `a:attr` and
`b:attr` duplicates in 009–012. The 012 comment calls it an inequality test,
but the original declaration and values establish equality after normalization.
For 011/012 the declarations are in the internal subset with no intervening
unread parameter entity. XML §5.1 requires even nonvalidating XML processors
to use those declarations for entity replacement and attribute normalization.
This is not a DTD validity judgment. No external subset/resource, synthetic
input, parser diagnostic or execution result is needed or claimed.

Each new link retains the existing NSC `RequiresValidation=false` semantics.
Prior shapes, observations, catalog categories, optional original-ZIP binding,
hash/metadata guards and schema are unchanged. No tests, SDK, harness or
report execution was performed; independent review and runtime verification
remain separate coordinator gates.

### QName syntax and declaration scope: originals 013–026

Each original was read individually from the shared primary ZIP above
(SHA-256 `f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb`).
Members are `xmlconf/eduni/namespaces/1.0/{suffix}.xml`; catalog
`xmlconf/eduni/namespaces/1.0/rmt-ns10.xml` hashes to
`c853f87e10180879e95bd1f924e91c9abd3d277acb654259d4479094dcb4d54e`.
Every TEST has exactly five explicit attributes:
`RECOMMENDATION="NS1.0"`, `URI="{suffix}.xml"`,
`ID="rmt-ns10-{suffix}"`, plus the raw SECTIONS and TYPE below.
These attributes and individual original-byte hashes are pinned in the existing
curated dictionaries, not a new tracking system.

The registry's exact NS10-ed3 production keys are [7] QName (§4),
[2] PrefixedAttName and [3] DefaultAttName (§3), and [9] UnprefixedName (§4).
The named NSCs below are §5 Prefix Declared and No Prefix Undeclaring.
The supplied `/var/tmp/stx-rule-registry-evidence-20261126T051046Z/ns.html`
was rehashed to `b4a649e5fdab9852d68eca21442481599164949bcdee5549f2ec7e38fb3cd3a8`,
matching the registry's dated Third Edition REC pin.

| Suffix | Raw SECTIONS | Raw TYPE | Original byte SHA-256 | Curated target and expectation |
| --- | --- | --- | --- | --- |
| 013 | `3` | not-wf | `13a6b7c98a6234a32cc662a5ed8040c2a9029cbb78bb714c121f1f3776975dda` | [7] production-violated |
| 014 | `3` | not-wf | `7e6fc99e94f977a932a1e4914306831cc1d47688f3a77c8dab56d7eea77b9137` | [7] production-violated |
| 015 | `3` | not-wf | `9b7a43c8c2e28a0c596578611d7660535b2da69c8c58a20ae11a6e6248d910ac` | [7] production-violated |
| 016 | `2` | not-wf | `8b79faca6c5bcff48fc9b27ccbadeb79e966d9192a3f2ee5e8815f6666afe124` | [2] production-violated |
| 017 | `-` | invalid | `92bc5636cbf15fc1805f9af2cbcb1a5d753c8dac841f7be254dc238eaa71f52c` | [9] production-satisfied |
| 018 | `5.2` | invalid | `7553ea188d8a9f48894513012f470d8ed2708330bacba84617cca20ee41e1a91` | [3] production-satisfied |
| 019 | `4` | invalid | `30870398793901d9f2bf29afdf1a4d201753806d87b2535d86879dc2b73ac31b` | nsc-NSDeclared constraint-satisfied |
| 020 | `4` | invalid | `4e2a874b1f498459612513f9f2df2786d5cd1965b39ee255fd744e3b1558ef06` | nsc-NSDeclared constraint-satisfied |
| 021 | `5.2` | invalid | `2640a64e246c774fbeebb4988cb73614e2585096b08c88c2687ac73ec7c1254e` | [3] production-satisfied |
| 022 | `5.2` | invalid | `eb1608f45edbe1e891d56ef8d5ed295024003fe58da43cdb3f6c98df4e93b003` | [3] production-satisfied |
| 023 | `2` | not-wf | `58e0b5ac0bfc7b30302159a3fe634365168bc43db1f9769366ec50ae393013a3` | nsc-NoPrefixUndecl constraint-violated |
| 024 | `5.1` | invalid | `b132e36f940d41123d5588acde29ab7c0bb4a733a0941f71b6527eec3b207cfe` | nsc-NSDeclared constraint-satisfied |
| 025 | `4` | not-wf | `9253b2b7ad5d82698fbaf3aef5f0f31510ce35cab3e596e916ba6f7b8e3d0ec9` | nsc-NSDeclared constraint-violated |
| 026 | `4` | not-wf | `d3eef8afc317f5e0d90160df2f345c006df9783263a226cfa68c8262fef8692b` | nsc-NSDeclared constraint-violated |

Individual content rationales:

- **013:** Attribute name a:b:attr has two colons; neither QName alternative permits it.
- **014:** Element name foo: lacks the required NCName LocalPart after the colon.
- **015:** Element name :foo lacks the required NCName Prefix before the colon.
- **016:** Declaration name xmlns: lacks the NCName required after xmlns: by PrefixedAttName.
- **017:** Element name foo matches UnprefixedName via LocalPart and NCName; no namespace declaration is present. This is not DTD validity.
- **018:** Declaration name xmlns matches DefaultAttName. Separately, section 6.2 places the empty-element foo in http://example.org/namespace; production 3 alone proves no scope behavior.
- **019:** Element prefix a in a:foo is declared on that same empty-element tag as http://example.org/namespace.
- **020:** Attribute prefix a in a:attr is declared on the containing start-tag as http://example.org/namespace; unprefixed foo needs no prefix declaration.
- **021:** Both xmlns names match DefaultAttName. Separately, section 6.2 gives outer foo http://example.org/namespace and inner foo no namespace: xmlns="" legally clears the default in its scope. Production 3 alone proves no scope behavior; this is not named-prefix undeclaring.
- **022:** Both xmlns names match DefaultAttName. Separately, section 6.2 gives outer foo http://example.org/namespace and inner foo http://example.org/other-namespace, excluding the inner declaration scope from the outer. Production 3 alone proves no scope behavior.
- **023:** Inner xmlns:a="" is a named-prefix declaration with an empty value, forbidden in NS1.0. Unlike 021, it is not an empty default namespace declaration.
- **024:** Both a:foo elements declare a on their own start-tags: outer http://example.org/namespace, inner http://example.org/other-namespace. Section 6.1 scopes the inner rebinding; neither use is undeclared.
- **025:** Element name a:foo is a syntactically valid QName, but prefix a has no declaration on that tag or an ancestor. This is a binding violation, not a QName syntax violation.
- **026:** Attribute name a:attr is a syntactically valid QName, but prefix a has no declaration on the containing tag or an ancestor. This is a binding violation, not a QName syntax violation.

[§6.2 Namespace Defaulting](https://www.w3.org/TR/2009/REC-xml-names-20091208/#defaulting)
governs actual default scope: from the declaration's start-tag through its
end-tag, excluding inner default declarations; for an empty tag, that tag
itself. It applies to unprefixed element names, not directly to attribute
names. An empty default is valid and removes the default namespace within
its scope (021); a named empty binding is forbidden by nsc-NoPrefixUndecl
(023). These prose explanations add no fabricated normative NSC or scope
execution credit. Matching [3] alone proves only the declaration name syntax.
025/026 violate declaration requirements despite valid QName syntax;
no additional production links are inferred for them.

Raw citation policy and outputs are unchanged: `references("-")` finds no
bracket groups and returns an empty list, so 017 remains
`Qualification=section-only`, `ProductionKeys=[]`, `ExactRuleKeys=[]`.
The other raw section-only values likewise gain no exact rule citation.
The new links are curated relevance, not authentication of historical SECTIONS.
Existing rows, observations, hash/metadata guards and per-link output semantics
remain untouched: NSCs retain `RequiresValidation=false`; these syntax-only
production links add no validation flag. No DTD validity, parser result,
general conformance or readiness approval is claimed. No SDK, tests or
harness execution was performed; independent review and verification belong
to the coordinator.

### Reserved prefixes: NS10-ed3 §3 xmlReserved

The complete 027–034 family links only to
[§3 xmlReserved](https://www.w3.org/TR/2009/REC-xml-names-20091208/#xmlReserved).
The primary shared ZIP named above was read directly: 1,574,648 bytes,
SHA-256 `f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb`.
The supplied `/var/tmp/stx-rule-registry-evidence-20261126T051046Z/ns.html`
was rehashed as `b4a649e5fdab9852d68eca21442481599164949bcdee5549f2ec7e38fb3cd3a8`,
matching the pinned NS10-ed3 source. Original members are under
`xmlconf/eduni/namespaces/1.0/`; none were rewritten.

| ID suffix | Original member SHA-256 | Original form and curated expectation |
| --- | --- | --- |
| 027 | `37201b398a41bef883c8f058b924a71b0c885f8648d8f78703d97acd78d85ca4` | `xml:lang="en"` without a declaration: implicit xml binding, constraint-satisfied |
| 028 | `7ab821f1f5505bb4b177ce3185b4eadb54255f8ca66a0bbba3869c4eaeb42814` | `xmlns:xml="http://www.w3.org/XML/1998/namespace"`: permitted explicit binding, constraint-satisfied |
| 029 | `4290b4117adcee0ae6c0d68bd0f0d0e023a33c4146e9efade4b2de80c5b1c5c9` | `xmlns:xml="http://example.org/namespace"`: prohibited rebinding, constraint-violated; original pin unchanged |
| 030 | `91da4d93ff82a6474d76d6fbf018241073676c76caf1d6130bef70f3ef6a4e92` | `xmlns:yml="http://www.w3.org/XML/1998/namespace"`: another prefix bound to xml namespace, constraint-violated |
| 031 | `61cd2e3484747174488b93231bc7ec23f083e9ea4ef02d1e64b52ca807b2bb81` | `xmlns:xmlns="http://www.w3.org/2000/xmlns/"`: declaring xmlns is prohibited even with its predefined URI, constraint-violated |
| 032 | `6512b88f9728d000d2c33daacfd25dab4a043bab4509dd2859a831366b9785ee` | `xmlns:xmlns="http://example.org/namespace"`: prohibited xmlns declaration with incorrect URI, constraint-violated |
| 033 | `c2eb1ce79f56e54d2f22bcc4d31117936190554ff3a899843bf541772713a92a` | `xmlns:ymlns="http://www.w3.org/2000/xmlns/"`: another prefix bound to xmlns namespace, constraint-violated |
| 034 | `f8d035695aeba297ac17252602989eb2f3756b4364ee23d5e9715abf4da80719` | `xmlns:xml2="http://example.org/namespace"`: processor-must-not-treat-as-fatal-error |

All eight original TEST entries in `rmt-ns10.xml` have exactly
`RECOMMENDATION="NS1.0" URI="{suffix}.xml" ID="rmt-ns10-{suffix}"`,
plus raw `SECTIONS="2"` for 027 and `SECTIONS="NE05"` for 028–034.
Original TYPE is `invalid` for 027/028/034 and `not-wf` for 029–033.
These attributes remain pinned unchanged: raw 2 and NE05 remain section-only,
with no production or exact-rule keys; the curated target is §3, not a rewrite
of the original citation. Satisfied binding expectations do not assert DTD validity.

For 034, authors **SHOULD NOT** use other xml-prefixed prefixes except as
defined by later specifications; processors **MUST NOT** treat that use as a
fatal error. Its distinct `Expectation=processor-must-not-treat-as-fatal-error`
is a processor obligation, not measured acceptance or blanket author compliance.
It is not a fatal-violation witness or a `constraint-satisfied` author judgment.
047/048 remain unmapped negative controls; no production credit is added.

All eight NSC links retain per-link `RequiresValidation=false`; no global flag
or output field is added. The original 029 record, prior link shapes, metadata
and hash guards, null-input semantics, observations and counts are unchanged.
This source-only addition does not authenticate execution or readiness.

XML10-ed5 **VC entname**: IBM invalid P56 12 gives an ENTITY attribute the
value notimage, with no matching unparsed entity declaration. This is genuine
validity-only relevance; the fixture also lacks the gif notation declaration,
another VC, so it is not an isolated one-rule oracle. No external retrieval is
needed to inspect that attribute constraint. `RequiresValidation=true` is
explicit: a nonvalidating syntax pass cannot prove this expectation, and no
validating execution was run or inferred. Catalog TYPE remains invalid.

### End-tag syntax, completeness and name equality: XML10-ed5 originals

The shared primary ZIP at
`/home/chase/Coding/CSharp/Personal/Libraries/System.Text.Xml/corpus/w3c-20130923/original.zip`
was read directly and rehashed to the existing archive pin
`f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb`.
The dated `/var/tmp/stx-rule-registry-evidence-20261126T051046Z/xml.html`
rehashes to the existing XML10-ed5 source pin
`f58a4b9e1e5b8bac13fb55c4e5c7c8c5e2c176aa45ee68e2f1ab2498511927ec`.
[§3.1](https://www.w3.org/TR/2008/REC-xml-20081126/#sec-starttags)
defines [39] element as EmptyElemTag or STag content ETag, [40] STag,
and [42] ETag as `'</' Name S? '>'`.
[WFC GIMatch](https://www.w3.org/TR/2008/REC-xml-20081126/#GIMatch)
separately requires the end-tag Name to match the start-tag element type.

| Original | Bytes | Original byte SHA-256 | Curated links and actual bytes |
| --- | --- | --- | --- |
| IBM P42 n01 | 147 | `cb1ac68e7c72dabab5e3fa0e4750307e6f85d285536ec47452b393a738f2817d` | [42] violated: `</>` lacks Name. |
| IBM P42 n02 | 163 | `0edd1b2a26e7a80d8196b2c6a8d29f2508e4e69e84af60da5ebf99e3d5e4e76e` | [42] violated: less-than, backslash, `root>` cannot begin ETag or STag; no mismatching end Name exists. |
| IBM P42 n03 | 162 | `c529dd0dc73dcfaaf13cb8f4856c0e2aca0a8640274906d256312e565d2a3618` | [40] satisfied by final nested `<root>`; [39] violated because both elements remain unclosed at EOF. Not malformed [42] or unequal Names. |
| IBM P42 n04 | 170 | `4553f2af64906a33bc7b10f02990059f1a3b5fa897c93d2abc4a7013dbfe140f` | [42] violated: `</ root>` has whitespace before Name. |
| IBM P42 n05 | 150 | `67937ddb9a110fb7a888b113a54a30640424a5a4663aff11df9ea3f923e6e9ea` | [42] violated: `</root attr1="any">` has an attribute-shaped tail. |
| IBM P42 v01 | 261 | `9d937fc252a71e82bfc4d63c14729e51b436d15e20456689f31049f0155fb33e` | [42] satisfied: `</c >` uses permitted trailing S. |
| XMLTEST not-wf-sa-039 | 21 | `fa11ba659490a24760aed638ca38eab9b44e3dd769555f0b82c4ea1f0b7250e0` | [42] satisfied; GIMatch violated: `<doc><a></aa></doc>`. |
| XMLTEST not-wf-sa-053 | 13 | `06f37a58e1a949304cd5d79752d3e60faa4557a113a95967498c164a2e511c68` | [42] satisfied; GIMatch violated: `<doc></DOC>` differs in case. |
| XMLTEST not-wf-sa-176 | 50 | `ac4c7634e9a53dce11917f81e6eb4860db982e2a4010a3b1880160541115ef2f` | [39] violated: EOF after `<doc>` and newline, with no ETag, not a mismatching end Name. |

IBM members are `xmlconf/ibm/{not-wf,valid}/P42/ibm42{suffix}.xml`.
Their catalogs `xmlconf/ibm/ibm_oasis_not-wf.xml` and
`xmlconf/ibm/ibm_oasis_valid.xml` hash respectively to
`86e535b523bced01e7de61d3e3c5596123173a97e94313a5a79453c0bbb2ab0e` and
`821680178f03a3e74ca5488a512c5c758e7a74086637fe85d4b58a9461f5183f`.
Each n01–n05 TEST has exactly five explicit attributes:
`URI="not-wf/P42/ibm42{suffix}.xml" TYPE="not-wf"`,
`ID="ibm-not-wf-P42-ibm42{suffix}.xml" ENTITIES="none" SECTIONS="3.1"`.
OUTPUT is absent. v01 has the corresponding valid URI/TYPE/ID, the same
ENTITIES/SECTIONS, and a sixth attribute
`OUTPUT="valid/P42/out/ibm42v01.xml"`. OUTPUT is historical metadata,
not a new companion or execution oracle. The n03 catalog describes a wrong
ETag beginning; the actual nested STag and missing closing tags govern this mapping.

XMLTEST members are `xmlconf/xmltest/not-wf/sa/{039,053,176}.xml`;
`xmlconf/xmltest/xmltest.xml` hashes to
`f4b3f9b7a2200f53a35cf4995da12aa851e196fcd517d90d93ff00480ce89102`.
Each TEST has exactly five explicit attributes: `TYPE="not-wf"`,
`ENTITIES="none"`, `ID="not-wf-sa-{suffix}"`,
`URI="not-wf/sa/{suffix}.xml"`, and SECTIONS respectively `3`,
`3.1 [42]`, `3 [39]`. OUTPUT is absent in all three. The curated dictionaries
pin these explicit attributes unchanged; raw citation qualification is unchanged.
These are syntax/completeness and non-validating WFC relevance links only,
with no VC, validity, parser execution, companion or readiness credit.
Old observations, oracles and guards are untouched. No tests, SDK or harness
were run; independent review and verification remain coordinator gates.

Five further XML10-ed5 validity-only pins were adjudicated directly from the
same original ZIP and pinned XML REC bytes, not validation reports:

- **id05 — VC id-default (§3.3.1):** id2 is ID with `#FIXED "x23"`,
  not the required `#IMPLIED` or `#REQUIRED`.
- **id04 — VC id-default, then VC elementvalid:** id2 has literal default
  `"x23"`; independently, root has no element declaration at all. The second
  link is Element Valid in **§3**, established by the raw internal subset and
  root instance, not inferred from the catalog's unchanged `SECTIONS="3.3.1"`.
  This is deliberately a multi-rule witness, not an isolated ID-default oracle.
- **ibm-invalid-P60-ibm60i02.xml — VC FixedAttr (§3.3.2):** chapter is
  `JavaBeans`, not its declared fixed value `Introduction` (case preserved).
- **id08 — VC idref (§3.3.1):** IDREF `d36d` has no matching ID.
- **id09 — VC idref (§3.3.1):** IDREFS `d36 ee38` has a matching `d36`
  but no matching `ee38`; one resolved token does not satisfy the entire list.

All six links require validation; no validating execution or new execution
credit is claimed. Null hashes retain relevance only. Nonvalidating pass,
fail, policy exclusion and not-run observations are not validity verdicts.
These five fixtures do not authorize neighboring ID fixtures, all defaults,
all IDREFS, production links, or additional inferred constraints. Original
SECTIONS, existing pins, registry rules and observations remain unchanged.

| ID | Original ZIP member | Original byte SHA-256 |
| --- | --- | --- |
| id05 | xmlconf/sun/invalid/id05.xml | `64fd94120f0f5a1551a6f06ea2bcfdde543c2dcc35ef7383b04e93d5fc36165a` |
| id04 | xmlconf/sun/invalid/id04.xml | `dd0762f3dfc0be4c98368cdd5a5b3ad00b8bbfafe75ebd3238f9bdac9247527d` |
| ibm-invalid-P60-ibm60i02.xml | xmlconf/ibm/invalid/P60/ibm60i02.xml | `b97e39541df86a9492bf34816b889dd597549f630f6d860540f6e0a19adb8cb9` |
| id08 | xmlconf/sun/invalid/id08.xml | `3ab56a1a41817eda6dc7cd277b6c5961a1b46efb23e02281dae4ea1f6d81301a` |
| id09 | xmlconf/sun/invalid/id09.xml | `dda7506ded4bb02835af6d8ea62a2536dda271f9af9212d3024f6b7f0a4f1c8f` |

Existing pins:

| ID | Original ZIP member | Original byte SHA-256 |
| --- | --- | --- |
| rmt-ns10-029 | xmlconf/eduni/namespaces/1.0/029.xml | `4290b4117adcee0ae6c0d68bd0f0d0e023a33c4146e9efade4b2de80c5b1c5c9` |
| rmt-ns10-035 | xmlconf/eduni/namespaces/1.0/035.xml | `2cadfe2a5630e4ba7fe6a01ac33c1315bbabe801c79f87f81d93313f21941175` |
| rmt-ns10-036 | xmlconf/eduni/namespaces/1.0/036.xml | `5709143331c580c18181173d9581976545a85fd861dbef5eeeebd23309ac2b2a` |
| rmt-ns10-037 | xmlconf/eduni/namespaces/1.0/037.xml | `43e727c68d00f8f7f69bb0809e5c1a4a02a1bb0dfea4c3d4b641f60fe8924c9f` |
| ibm-invalid-P56-ibm56i12.xml | xmlconf/ibm/invalid/P56/ibm56i12.xml | `eb4d5036a4a3f13a1a1e3a685b9ae932427375cc3f12404fbe1a692632974702` |
| ibm-not-wf-P68-ibm68n04.xml | xmlconf/ibm/not-wf/P68/ibm68n04.xml | `ee4199c5f500da9e7b9ea58c1f5118fad418bec73f3b40eb0ff175e49fc602bf` |
| ibm-not-wf-P68-ibm68n05.xml | xmlconf/ibm/not-wf/P68/ibm68n05.xml | `c8745c3cce99c967601fbe2e1a84db74dbcc30b30681e972607bd90df74e60b5` |
| ibm-not-wf-P68-ibm68n07.xml | xmlconf/ibm/not-wf/P68/ibm68n07.xml | `f94ef66da341326af15331a6d0ebd26cacbdfd40d340c0d5fcf34f3857b72025` |
| not-wf-sa-072 | xmlconf/xmltest/not-wf/sa/072.xml | `f60dea67fd4e9ca6e320e0d56daeda0fc4612b301478910972d3d85fadc2a8d5` |
| not-wf-sa-073 | xmlconf/xmltest/not-wf/sa/073.xml | `7bf6c2dd7d68c8a98dc2d5e9325839861596ec2b476224cb7f012cd0a307006c` |
| not-wf-sa-076 | xmlconf/xmltest/not-wf/sa/076.xml | `caa48e307322b74dcebe20cbd28314a36bb989d7c6f9e0f1b9bc543b1842033c` |
| not-wf-sa-077 | xmlconf/xmltest/not-wf/sa/077.xml | `fe4d6c42168ae093b85d0445a76f79e71900fa50e5e9477d9c17829c12befb21` |
| not-wf-sa-078 | xmlconf/xmltest/not-wf/sa/078.xml | `e8cbbda56fcd2eca08b813c3166e7b63cf73b4c9b27a50719cb2b71526168007` |
| not-wf-sa-180 | xmlconf/xmltest/not-wf/sa/180.xml | `7336ca347c971ae9adadfd1deffde9e53fb25b01b977fff19f8d0e26924eac86` |

Catalog paths and all original TEST attributes are embedded beside these
hashes in the source and emitted as inert metadata. Unit controls exercise
all pins with pass/fail/policy-excluded/not-run observations without changing
those observations, wrong hashes, wrong kinds sharing a key/title, metadata
mutation, cross-profile exclusion and prior reserved-prose nonmapping. Those
prior controls are not verification of the new 027–034 links; no tests were run
for this source-only addition. The optional
original-ZIP check independently reads member bytes and catalog TEST tags;
it skips explicitly if that supplied archive is absent. No parser, validator,
SDK or network execution is part of these Python checks.

### External parsed general entities: valid-ext-sa-001/002/004/006/009/011

Reviewed directly in the same pinned shared `original.zip` and original
`xmlconf/xmltest/xmltest.xml` catalog identified below. Each TEST has exactly
six explicit attributes: TYPE=`valid`, ENTITIES=`both`, ID=`valid-ext-sa-{suffix}`,
URI=`valid/ext-sa/{suffix}.xml`, OUTPUT=`valid/ext-sa/out/{suffix}.xml`, and
SECTIONS as recorded here. All six attributes and the document input hashes
are pinned in `CURATED_PRODUCTIONS`; raw SECTIONS is never rewritten.

| Suffix | Raw SECTIONS | Document bytes | Document SHA-256 |
| --- | --- | --- | --- |
| 001 | `2.11` | 93 | `4844b0782236032a6232da17cd6907300b7aa94c7156b440bad41ab971d0024f` |
| 002 | `2.11` | 93 | `a21bb4efbbb6f1020846ecf7da734576f465a32f497fbd7680dd1c147465c564` |
| 004 | `2.11` | 93 | `08e2d2ba237a5985b49dcb2ab9453329c678c492cd7cddba8218f3c6d988c7a3` |
| 006 | `2.11 3.2.1 3.2.2 4.2.2 [48] [51] [75]` | 116 | `d2087725919a792b82da03a9654df30867b9eef0f92cc2aef3d0baaa83e98bc7` |
| 009 | `2.11` | 93 | `63e417df35ef9048f151959e1ecc9853c919793a355c3271a4c6e2c3eccb6833` |
| 011 | `2.11 4.2.2 [75]` | 123 | `b0a9b635d65106b859546ca951ec72436f38d5161c56baf2a8c14ac376395bf5` |

Each adds one authenticated XML10-ed5 **[78] extParsedEnt**, expectation
`production-satisfied`. In the dated XML REC snapshot cited above, §4.3.2
specifies `TextDecl? content` for external general parsed entities. The link
is about the **companion**, not [1] document grammar for the `.xml` member.
None of these companions has a TextDecl. Exact `RequiredCompanions` pins use
members `xmlconf/xmltest/valid/ext-sa/{suffix}.ent`:

| Suffix | Bytes | SHA-256 | Complete companion bytes (Python notation) |
| --- | --- | --- | --- |
| 001 | 6 | `88e850796c1971e0a772e56fff14bb1bbf38bbca4278129b89eb9b51c0466142` | `b'Data\r\n'` |
| 002 | 4 | `cec3a9b89b2e391393d0f68e4bc12a9fa6cf358b3cdf79496dc442d52b8dd528` | `b'Data'` |
| 004 | 5 | `33b856bd5d62470e1ac0ff19b94de1d1e0e6890e7fdd6b710fe4ac8002db19dc` | `b'Data\r'` |
| 006 | 29 | `dc562259324eb46655ddb2c4ee8ef7ae13cd6ee897f613a238c69e86c3ab2074` | `b'Data\r\n<e/>\r\nMore data\r\n<e/>\r\n'` |
| 009 | 1 | `9d1e0e2d9459d06523ad13e28a4093c2316baafe7aec5b25f30eba2e113599c4` | `b'\r'` |
| 011 | 7 | `1038889577ed3cafab85d810185fa404f7fd6726d96da8157376eef69a982a6b` | `b'xyzzy\r\n'` |

Independently of [78], **§2.11** requires physical CRLF and lone CR to become
LF before parsing: 001 has one CRLF; 004 has final lone CR; 009 is only CR;
006 has four CRLF pairs and embedded, complete `<e/>` markup. **002 is exactly
four bytes `Data`, NO CR/LF**, despite its catalog prose describing CR/CRLF;
there is no companion EOL normalization witness in those bytes. Document
CRLF cannot substitute for missing companion EOL. In 011 the declaration is
`<!ENTITY e PUBLIC "a not very interesting file" "011.ent">`: PUBLIC includes
the required system literal, and the companion ends in CRLF.

Raw [48]/[51]/[75] remain historical catalog citations, not authenticated
companion grammar. The document in 006 declares `(#PCDATA|e)*`, which matches
[51] Mixed. Its `|` is not [49] choice, and this declaration does not exercise
[48] cp. [75] describes ExternalID, including 011's PUBLIC form. No extra curated links are inferred from them.
Section-only raw entries stay section-only; no raw citation becomes [78].

These are external parsed **GENERAL** entities referenced as `&e;` in content,
not the earlier external subset/parameter-entity first-binding cases. Under
**§4.4.3**, a validating processor must include replacement text; a
nonvalidating processor may omit the external entity, but must inform the
application when it recognizes but does not read it. Grammar satisfaction
needs no `RequiresValidation` flag and proves neither inclusion nor validation.
`RequiredCompanions` uses the existing optional archive static-verification
mechanism, including null/not-run inputs; it does not extend snapshot gates,
prove actual retrieval or grant external I/O permission.

These are the exact **catalog OUTPUT** members, not OUTPUT3, observations or
newly generated oracles. Members are
`xmlconf/xmltest/valid/ext-sa/out/{suffix}.xml`; none has a trailing newline.

| Suffix | Bytes | SHA-256 | Complete historical OUTPUT bytes |
| --- | --- | --- | --- |
| 001 | 20 | `592375cafd0333dce30d2590ac50ec5c0c5706ae3faff51449e35d0e0488617c` | `b'<doc>Data&#10;</doc>'` |
| 002 | 15 | `bedeeeb6b577f8838729c715400b3940f492f8f272a0e75fd1e92dbccde1f470` | `b'<doc>Data</doc>'` |
| 004 | 20 | `592375cafd0333dce30d2590ac50ec5c0c5706ae3faff51449e35d0e0488617c` | `b'<doc>Data&#10;</doc>'` |
| 006 | 58 | `b2f555fda18c0e0680a1fb26e9d89f096ca06cc0d0dfef8e58a8cbedb8da1ff7` | `b'<doc>Data&#10;<e></e>&#10;More data&#10;<e></e>&#10;</doc>'` |
| 009 | 16 | `be6c4d7029fa008a06a57af1a356a92dadd759741a34b98b88755f2075163e67` | `b'<doc>&#10;</doc>'` |
| 011 | 21 | `3776ea00c923fb8ead6f3aa7a149be98f4fee3a58e489b10206d69bb3ccd59a2` | `b'<doc>xyzzy&#10;</doc>'` |

Reference spellings and expanded empty-element tags above are historical
serialized expectations, not literal text values or parser results. Existing
oracles, observations, schema and snapshot routing remain unchanged. No SDK,
tests, harness or parser execution was performed; independent review and
coordinator verification remain separate gates.

### Remaining external parsed general entities: valid-ext-sa-003/005/007/008/012/013/014

Direct inspection of the same shared pinned archive, original catalog, XML,
companions and catalog OUTPUT completes this cohort (001–009 and 011–014).
No 010 is inferred. All six catalog attributes follow the preceding table's
schema; raw SECTIONS below is preserved exactly, including 008's trailing
period in `4.3.3.`.

| Suffix | Raw SECTIONS |
| --- | --- |
| 003 | `3.1 4.1 [43] [68]` |
| 005 | `3.2.1 4.2.2 [48] [75]` |
| 007 | `4.2.2 4.4.3 [75]` |
| 008 | `4.2.2 4.3.3. 4.4.3 [75] [80]` |
| 012 | `4.2.1 4.2.2` |
| 013 | `3.3.3` |
| 014 | `4.1 4.4.3 [68]` |

Each adds curated XML10-ed5 [78] extParsedEnt, production-satisfied, concerning
the companion rather than the document entity. Only 008 has a TextDecl; its
additional scoped [77] link recognizes `<?xml encoding="UTF-16"?>`, with
optional VersionInfo absent and required EncodingDecl present. It is not an
XMLDecl. Raw section-only citations stay section-only, and raw bracketed
citations remain historical exact citations, not new authenticated [78]/[77]
citations or execution credit.

Document member identities (`xmlconf/xmltest/valid/ext-sa/{suffix}.xml`):

| Suffix | Bytes | SHA-256 |
| --- | --- | --- |
| 003 | 93 | `fe1032121dac1e7fc44f44ea9d2517526b9f87d9191a5039d773ee1cb30901ff` |
| 005 | 108 | `05cb6f6ae116abc41fc591d10a0ac864a7dc80461bd7a9290b1d8b66a8b45a31` |
| 007 | 95 | `1793603be7fe8e19d6e91e6507d4e3ed7369d9205c922011b999e5dc4daa28b1` |
| 008 | 95 | `90b0c697fa6ff2d3bbc8e11118c370a5392d30e5ccd0e3021a95c6e428f6622d` |
| 012 | 179 | `a029dbd3f2a6cb0789d4d235352cb2619d628cb47567b55d6e7a154960c75981` |
| 013 | 180 | `1723060ac407c832ac214328d2b239da5780ad58625c5035537759ccefa74377` |
| 014 | 93 | `f207ef640e0f7f54063461010925fb9f3a2975fd85b2bbaed2c948258208488c` |

Required companion identities (`xmlconf/xmltest/valid/ext-sa/{suffix}.ent`):

| Suffix | Bytes | SHA-256 | Complete bytes |
| --- | --- | --- | --- |
| 003 | 0 | `e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855` | `b''` |
| 005 | 12 | `c292234fe40dcb0fc1f607a2800dfe490f36ef5f177c56fe2e8015c4caaa3e83` | `b'<e/><e/><e/>'` |
| 007 | 4 | `61b1aa38c5a8f5435365a305d8599596174b488061f4be92529a7744ac7d0d19` | `b'\xff\xfeY\x00'` |
| 008 | 54 | `ea540f674582133e7e1acef49cf827ff84f05aaeddb7730cc3674a5d9c9f9c6e` | `b'\xff\xfe<\x00?\x00x\x00m\x00l\x00 \x00e\x00n\x00c\x00o\x00d\x00i\x00n\x00g\x00=\x00"\x00U\x00T\x00F\x00-\x001\x006\x00"\x00?\x00>\x00Y\x00'` |
| 012 | 4 | `32f13a974afa450e890ed58f71607354f33a315c7d10bacb7ae8b7001165c763` | `b'&e4;'` |
| 013 | 4 | `7346fe36a6a63ecad9e4bd4759c96bb68bde1e20415729063803ca1fde0fb9ae` | `b'<e/>'` |
| 014 | 12 | `1d7f05ec53de9d2f12ee64a073b30bf01914b072eee2e53f36df2278c72f19c2` | `b'\xff\xfe\xff\xfed\x00a\x00t\x00a\x00'` |

- **003:** 003.ent is present and authenticated, exactly zero bytes: empty content satisfies [78]; this is not an absent member. Archived OUTPUT is <doc></doc>.
- **005:** 005.ent is <e/><e/><e/>: three complete empty elements in ONE parsed entity, not three entities or a document with three roots. The document declares doc (e*) and e EMPTY; archived OUTPUT expands each empty-element tag.
- **007:** 007.ent starts FF FE, a UTF-16LE encoding signature, followed by Y. The signature is not content; archived OUTPUT is <doc>XYZ</doc>.
- **008:** 008.ent has a UTF-16LE signature and TextDecl <?xml encoding="UTF-16"?> followed by Y. Neither signature nor TextDecl is replacement content; archived OUTPUT is <doc>XYZ</doc>. Raw 4.3.3. punctuation and [75]/[80] are retained.
- **012:** The full chain is document &e1; -> internal e1=&e2; -> internal e2=&e3; -> external e3 SYSTEM "012.ent" -> companion &e4; -> internal e4=&e5; -> internal e5="(e5)". Archived OUTPUT is <doc>(e5)</doc>; these are general references, not parameter entities.
- **013:** 013.ent is only <e/>, with NO explicit attributes. The document internal DTD supplies a1 CDATA "a1 default" and a2 NMTOKENS "a2 default"; archived OUTPUT includes both defaults. [78] alone does not establish defaulting or attribute normalization.
- **014:** 014.ent starts FF FE FF FE: the first pair is the UTF-16LE encoding signature, the second decodes to literal U+FEFF content followed by data. Archived UTF-8 OUTPUT retains U+FEFF before data; stripping both pairs would lose content.

Historical catalog OUTPUT (`xmlconf/xmltest/valid/ext-sa/out/{suffix}.xml`),
not OUTPUT3 or newly generated oracles; none has a trailing newline:

| Suffix | Bytes | SHA-256 | Complete bytes |
| --- | --- | --- | --- |
| 003 | 11 | `cb80096267f115dc1bf811dc7a6297fa988cd00e80124eee3afbdf366f8be191` | `b'<doc></doc>'` |
| 005 | 32 | `c0544bcf71eb41963b3fb85aea869c1892a4f3d604b16671e624651fca0e519a` | `b'<doc><e></e><e></e><e></e></doc>'` |
| 007 | 14 | `d6a0670cf07c07716462e6521b6a9824b6a83a4cf74e097befc111e5c2651f90` | `b'<doc>XYZ</doc>'` |
| 008 | 14 | `d6a0670cf07c07716462e6521b6a9824b6a83a4cf74e097befc111e5c2651f90` | `b'<doc>XYZ</doc>'` |
| 012 | 15 | `0fa1d036f5b1a0aaea2fb2660341b8df798b37df513da26c944366482d2ddef6` | `b'<doc>(e5)</doc>'` |
| 013 | 50 | `ce26569973a2af352730bbbc3d987b4372a7a13ebf07d90c5d34b93cb4fcedbb` | `b'<doc><e a1="a1 default" a2="a2 default"></e></doc>'` |
| 014 | 18 | `24f034c34107994a916121b5ddbb6ef400564cf4861673f440ef35e992e4f24e` | `b'<doc>\xef\xbb\xbfdata</doc>'` |


The existing archive binding reads a pinned member by name, then compares the
entire Member/Bytes/Sha256 identity. Zero is a valid exact byte count, not a
truthiness check: 003.ent must exist and hash to the empty SHA-256. Missing
members still fail archive reads; altered companions still fail exact identity
comparison. The archive digest, layout, member size bound, ordered catalog,
original XML hash and snapshot checks are unchanged; no check is relaxed.

The preceding §4.4.3 validating/nonvalidating inclusion distinction applies
to these external parsed GENERAL entities too. Static authenticated presence
(including an empty entity) is not actual retrieval. Grammar satisfaction is
separate from encoding, inclusion, defaulting and normalization semantics.
Archived OUTPUT is not parser execution evidence. No resource-policy grants,
SDK, tests, harness runs, new oracles or snapshot/schema changes are implied.

### Physical EOL and character references: originals valid-sa-068/108/116

Read directly from the primary shared archive
`/home/chase/Coding/CSharp/Personal/Libraries/System.Text.Xml/corpus/w3c-20130923/original.zip`:
1,574,648 bytes, SHA-256
`f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb`.
The original catalog `xmlconf/xmltest/xmltest.xml` is 80,073 bytes, SHA-256
`f4b3f9b7a2200f53a35cf4995da12aa851e196fcd517d90d93ff00480ce89102`.
Each TEST has exactly six explicit attributes: `TYPE="valid"`,
`ENTITIES="none"`, `ID="valid-sa-{suffix}"`, `URI="valid/sa/{suffix}.xml"`,
`OUTPUT="valid/sa/out/{suffix}.xml"`, and the raw SECTIONS below.
All six attributes and input-byte hashes are bound in `CURATED_PRODUCTIONS`.

| Suffix | Raw SECTIONS | Input bytes | Input SHA-256 | XML10-ed5 lexical links |
| --- | --- | --- | --- | --- |
| 068 | `2.11, 4.5` | 84 | `70554ede2f457750980a032908c348ef1dec605a15edb76ba3c4d8a673be2566` | [66] CharRef and [9] EntityValue, production-satisfied |
| 108 | `2.11, 3.3.3` | 121 | `75c81335a7a4bd62b1c56d50690b82b51cbfcb8996547144129d3008d013a62e` | [10] AttValue, production-satisfied |
| 116 | `2.11` | 74 | `ae776a7be0ccdfc140c350193f48211c8a9c29e20ced187e7ff2d9e840542078` | [18] CDSect, production-satisfied |

Inputs are `xmlconf/xmltest/valid/sa/{suffix}.xml`. Their raw section-only
citations stay section-only: no ProductionKeys or ExactRuleKeys are inferred
from SECTIONS. These are separate curated lexical links, not prose rules,
normalization execution credit, or newly authenticated parser observations.

- **068:** `<!ENTITY e "&#13;">` contains a [66] CharRef inside a [9]
  EntityValue. Under §4.5 its replacement text contains CR (U+000D).
  This character-reference result is not physical input EOL subject to §2.11;
  physical CRLF line endings elsewhere in the source do not change that fact.
- **108:** `a="x&e;y"` satisfies [10] AttValue via its entity Reference.
  The internal declaration is byte-exact `b'<!ENTITY e "\r\n">'`:
  actual physical CRLF, not `&#13;`, `&#10;`, or escaped source text.
  §2.11 first makes that CRLF one LF; §3.3.3 then recursively processes the
  replacement text and makes its whitespace a space, producing `x y`.
  Lexical AttValue satisfaction alone proves neither normalization step.
- **116:** `b'<![CDATA[\r\n]]>'` satisfies [18] CDSect. Independently,
  §2.11 applies before parsing even inside CDATA, making physical CRLF one LF.

The following are the **real catalog OUTPUT members**, read directly from
that ZIP, not OUTPUT3, parser observations, or newly generated expectations.
Python bytes notation below is exact; none has a trailing newline.

| Original OUTPUT member | Bytes | SHA-256 | Complete bytes |
| --- | --- | --- | --- |
| `xmlconf/xmltest/valid/sa/out/068.xml` | 16 | `886ba8cce2d9afa8079bc756d14203ef9486cfec6ada9dbfeaf58c34380b9844` | `b'<doc>&#13;</doc>'` |
| `xmlconf/xmltest/valid/sa/out/108.xml` | 19 | `1b95ade1bd056634666ffe8e9c520a0f73984ee9cf8218bec810bf49a3150494` | `b'<doc a="x y"></doc>'` |
| `xmlconf/xmltest/valid/sa/out/116.xml` | 16 | `be6c4d7029fa008a06a57af1a356a92dadd759741a34b98b88755f2075163e67` | `b'<doc>&#10;</doc>'` |

These serialized reference spellings describe the archived OUTPUT bytes;
they are not literal document text values or observed parser outputs.
Schema, snapshot routing/expectations, prior oracles and observations are
unchanged. No SDK, tests, harness or parser execution was performed.
Independent review and coordinator verification remain separate gates.

### Malformed external general entities: XMLTEST originals 001–003

These XML10-ed5-only links reuse the existing multi-rule and required-companion
metadata, not new routing or relaxed guards. The primary shared ZIP named above
was read directly and rehashed to
`f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb`.
Catalog `xmlconf/xmltest/xmltest.xml` hashes to
`f4b3f9b7a2200f53a35cf4995da12aa851e196fcd517d90d93ff00480ce89102`.
Each original TEST has exactly five explicit attributes: `TYPE="not-wf"`,
`ENTITIES="both"`, `ID="not-wf-ext-sa-{suffix}"`,
`URI="not-wf/ext-sa/{suffix}.xml"`, and SECTIONS below. There is **no OUTPUT**.
Members are `xmlconf/xmltest/not-wf/ext-sa/{suffix}.{xml,ent}`.

| Suffix | Raw SECTIONS | Document bytes / SHA-256 | Companion bytes / SHA-256 |
| --- | --- | --- | --- |
| 001 | `4.1` | 67 / `7413c78c5585ab099ba5a97d53dd4ecfb7e746163ace96fa466a1cfa83420067` | 3 / `49b6786f2e0c8eeb84fb4a05205c849cca90235160ffbf8b4bc722317bb7bfe0` |
| 002 | `4.3.1 4.3.2 [77, 78]` | 93 / `a21bb4efbbb6f1020846ecf7da734576f465a32f497fbd7680dd1c147465c564` | 48 / `b072c32fb4e974a4f37abe54f662c39498b39a4465efe37ad298da4620c6e478` |
| 003 | `2.6 [17]` | 93 / `fe1032121dac1e7fc44f44ea9d2517526b9f87d9191a5039d773ee1cb30901ff` | 84 / `6d8b899804ebd90ad920a49858c44b91274bd3ed8270f4b187a0837270d55084` |

The supplied XML REC `xml.html` at
`/var/tmp/stx-rule-registry-evidence-20261126T051046Z/` was rehashed to
`f58a4b9e1e5b8bac13fb55c4e5c7c8c5e2c176aa45ee68e2f1ab2498511927ec`,
matching XML10-ed5. Role-specific judgments:

- **001:** Companion is exactly `&e;`, satisfying lexical
  [[68] EntityRef](https://www.w3.org/TR/2008/REC-xml-20081126/#NT-EntityRef).
  The document declares `e SYSTEM "001.ent"` and references `&e;`; the
  companion references that same entity directly. This independently violates
  [WFC No Recursion](https://www.w3.org/TR/2008/REC-xml-20081126/#norecursion),
  not EntityRef syntax. Declaration context is essential to that WFC judgment.
- **002:** Initial `<?xml version="1.0" standalone="yes"?>` violates
  [[77] TextDecl](https://www.w3.org/TR/2008/REC-xml-20081126/#NT-TextDecl):
  required EncodingDecl is missing and standalone is not permitted.
  [[78] extParsedEnt](https://www.w3.org/TR/2008/REC-xml-20081126/#NT-extParsedEnt)
  is also violated: omitting optional TextDecl leaves reserved `xml` in content,
  so there is no legal alternative parse. Raw comma spelling `[77, 78]` stays
  unchanged; its parsed keys remain 77 and 78, not exact edition authentication.
- **003:** The first `<?xml version="1.0" encoding="UTF-8"?>` satisfies
  [[77]](https://www.w3.org/TR/2008/REC-xml-20081126/#NT-TextDecl), providing
  prior context only. The immediately following identical construct cannot be
  another declaration: content would require a PI, but `xml` violates
  [[17] PITarget](https://www.w3.org/TR/2008/REC-xml-20081126/#NT-PITarget).
  Consequently [[78]](https://www.w3.org/TR/2008/REC-xml-20081126/#NT-extParsedEnt)
  fails after its single optional TextDecl. These are distinct satisfied-prior,
  violated-content and violated-external-entity roles, not a claim that the
  second construct itself has malformed TextDecl spelling.

Raw 001 stays section-only; raw 002/003 retain their historical/edition-unspecified
qualification. Curated links do not upgrade raw citations. These are external
parsed general entities, not external subsets or parameter entities. The document
bytes for 002 and 003 even match their respective `valid-ext-sa` counterparts;
the companion paths and bytes differ. A policy refusal or an unread companion
does not show that a processor diagnosed the fault. These static links assert
neither a validating nor a nonvalidating execution result. Old records,
oracles, observations, optional ZIP binding and schema are unchanged. No tests,
SDK, harness or parser execution was performed. Source authorship is not
execution or readiness approval; independent review remains the parent's gate.

### External-subset conditional sections: eleven XMLTEST originals

The primary shared ZIP was read directly (1,574,648 bytes; SHA-256
`f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb`).
Catalog `xmlconf/xmltest/xmltest.xml` SHA-256:
`f4b3f9b7a2200f53a35cf4995da12aa851e196fcd517d90d93ff00480ce89102`.
The supplied `/var/tmp/stx-rule-registry-evidence-20261126T051046Z/xml.html`
rehashes to the XML10-ed5 pin
`f58a4b9e1e5b8bac13fb55c4e5c7c8c5e2c176aa45ee68e2f1ab2498511927ec`.
Its §3.4 [62] [includeSect](https://www.w3.org/TR/2008/REC-xml-20081126/#NT-includeSect)
requires INCLUDE, opening `[`, extSubsetDecl and closing `]]>`;
[63] [ignoreSect](https://www.w3.org/TR/2008/REC-xml-20081126/#NT-ignoreSect)
uses IGNORE and ignoreSectContents*. Optional S permits compact literal forms.
These are production judgments, not inferred VCs.

Every TEST has exactly TYPE, ENTITIES="both", ID, URI and SECTIONS;
only the seven positives additionally have OUTPUT. TYPE is valid or not-wf
as indicated by the ID prefix; URI is `{TYPE}/not-sa/{suffix}.xml`,
and positive OUTPUT is exactly `valid/not-sa/out/{suffix}.xml`.
Malformed entries have no OUTPUT attribute, not an empty value.
SECTIONS is verbatim `3.4 [62]` except 015's `3.4 [63]`.
The existing curated dictionary pins this complete explicit attribute set.
All document inputs are 46 bytes except 014/016 (76) and 015 (75).
Members below are under `xmlconf/xmltest/{TYPE}/not-sa/`.

| ID | Input SHA-256 | Required .ent bytes | Required .ent SHA-256 | XML10-ed5 production |
| --- | --- | --- | --- | --- |
| not-wf-not-sa-001 | `b5112e4143639fcb62e75a14686d2b0db3cffcbdd92c64666ad8e2d4032ad661` | 45 | `611a7402c45b31b0bf81cf03f80ae6e8e1e0cb484488e0869755e9458ac06bd7` | [62], violated |
| not-wf-not-sa-003 | `19ae73f88dce9ad1a74fe10c685e43d5dcc3c6ed4c165d73e0c290a18eab7929` | 40 | `4a065297be981bd380418bd7a4f48e914f5b5ffbda3f77b6083f5a6698110b6d` | [63], violated |
| not-wf-not-sa-004 | `635bc6b7fa6c53c0fbde687fd35ac5bd9845dc96a905b81d4d113deacc28fb49` | 41 | `c82dfa6928b69d03645de6a0387f753e6eba9a88d85ff270b4980c7e7ac73f2c` | [62], violated |
| not-wf-not-sa-006 | `9d1c3a8b30cd41f5727819366c7f9c6ffa1bc0e6c92e1d7fac1200f97511dd88` | 43 | `fabb23ce739661f3761489a5101ba34dae11b9bd9a8df24c3cc7e4330527206c` | [62], violated |
| valid-not-sa-013 | `a9d463fd81e3789f58d7346cc5a99d12f8dffd0846fbe134090c5fe358b80e09` | 76 | `ee1876d2522600510fab7f3683e5c1cb1d16a1a15de5e3de72de9bc8b66fd98b` | [62], satisfied |
| valid-not-sa-014 | `f952de508d3f7f0c31680828b5d9573d9360b2b24eb7929895970ae3ef536638` | 72 | `64a71d75804caf6205d2f1a0bdfc514714d9ed3e07a5621799d0974085a3a91c` | [62], satisfied |
| valid-not-sa-015 | `8b08e3f1cc4084cd5c72f66db64e19698f06d22b9560e23be28a1a2325e49eb4` | 102 | `581efa0da2ee6ab812e92b2905c3084418db207033a987682dbe58e19f600f4c` | [63], satisfied |
| valid-not-sa-016 | `4f00a2c7c4f7b6398544494596b00218b17f5b34fe9ab1a228925237a99eb2a8` | 70 | `011c2c06b222683e1ca89b136598fccd2b6fdbf327abd9179533ef2435e03d33` | [62], satisfied |
| valid-not-sa-028 | `54ff25efe5fb6fa48bc51a3ebf48ee64ed07baa5de4ff5403267b9d4bfb672af` | 70 | `f97a3b22c87ca5da4105020b51d58376d61d6ada61f70ce818b18587d903427a` | [62], satisfied |
| valid-not-sa-029 | `25cf799bca8135959efd948c681cabca9778aba2ee0553b6bfa5ab705c2688d7` | 99 | `f1bad605527c7896c8fc3ddf3a07f78539f7c949677c8924b342226d90a0a223` | [63], satisfied |
| valid-not-sa-030 | `12623056e79c1a01bebafd417e0a8f5c1cce915a766459b656ac855f54c98eb0` | 57 | `7e41ca5b731b791b7332ef74917969cd4e3d4008cfd3878ec097a074eace2383` | [63] and [62], satisfied |

- **not-wf-not-sa-001:** Literal INCLUDE opens a section but the physical closing bytes are ]> instead of required ]]>, violating [62].
- **not-wf-not-sa-003:** Literal IGNORE opens a section and reaches EOF without ]]>, violating [63]. Raw SECTIONS [62] is retained verbatim, not the actual keyword grammar.
- **not-wf-not-sa-004:** Literal INCLUDE opens a section and reaches EOF without ]]>, violating [62].
- **not-wf-not-sa-006:** Literal INCLUDE is followed by CRLF then <!ELEMENT: the required opening [ after INCLUDE is missing, despite a later ]]>. This violates [62], not an absent closing delimiter.
- **valid-not-sa-013:** Literal spaced INCLUDE includes the a1 CDATA v1 declaration; historical OUTPUT has a1="v1".
- **valid-not-sa-014:** Internal PE e supplies INCLUDE in the external subset keyword position; the included a1 CDATA v1 declaration appears in historical OUTPUT as a1="v1".
- **valid-not-sa-015:** Internal PE e supplies IGNORE in the keyword position; the apparent a1 default declaration inside is ignored, while the following a2 CDATA v2 declaration is included. Historical OUTPUT has only a2="v2".
- **valid-not-sa-016:** Physical bytes are <![%e;[ with no spaces around the PE reference. Internal e is INCLUDE; section 4.4.8 pads its replacement with a leading and trailing space on inclusion, not physical source bytes. The included a1 CDATA v1 declaration yields historical OUTPUT a1="v1".
- **valid-not-sa-028:** Literal <![INCLUDE[ needs no optional S; its a1 CDATA v1 declaration is included. Historical OUTPUT has a1="v1".
- **valid-not-sa-029:** Literal <![IGNORE[ ignores the apparent a1 v1 declaration; the following a1 CDATA v2 declaration supplies historical OUTPUT a1="v2". Raw SECTIONS cites [62], retained verbatim; actual keyword selects [63].
- **valid-not-sa-030:** Literal <![IGNORE[]]> has empty ignored contents and satisfies [63]. No defaults are declared; historical OUTPUT is <doc></doc>.

For 030 the separate literal `<![INCLUDE[]]>` also satisfies [62] with
empty extSubsetDecl; both actual sections receive satisfied links.
For 016, §4.4.8 replacement-text padding is distinct from physical whitespace;
014's physical spaces do not make it the same byte-level witness.
For 029 and malformed 003, raw [62] remains historical citation data,
while curated [63] follows the actual IGNORE keyword. No citation is repaired
or upgraded to edition-authenticated raw evidence.

Historical OUTPUT bytes above were inspected, not produced by an execution.
Included versus ignored declarations describe static subset semantics, not
proof of retrieval, default application by a processor, validity or conformance.
Nonvalidating processors may omit the external subset. Existing oracles,
observations, optional archive binding and lookup mechanisms are unchanged.
No SDK, tests, harness or parser execution was performed; source authorship
is not execution/readiness approval. Independent review and coordinator
verification remain separate gates.

### Remaining original not-wf/not-sa entries (XML10-ed5)

These five pins use the same curated dictionaries and optional archive binding.
Catalog: `xmlconf/xmltest/xmltest.xml`; inputs:
`xmlconf/xmltest/not-wf/not-sa/{suffix}.xml`. Every TEST has exactly
TYPE, ENTITIES="both", ID=`not-wf-not-sa-{suffix}`,
URI=`not-wf/not-sa/{suffix}.xml` and the raw SECTIONS below. All five
lack OUTPUT (absent, not empty). TYPE is `not-wf` except **005 is `error`**,
regardless of its ID/path. Inputs are 46 bytes except 002 (119 bytes).
The four companions are in the same directory; 002 has no `.ent`.
No records are renamed or invented for 010/011.

| Suffix | Raw SECTIONS | Input SHA-256 | .ent bytes | .ent SHA-256 |
| --- | --- | --- | --- | --- |
| 002 | 2.6 [17] | `fdb66d0e7c565da0482247fa717299f8e90032fb35c01c7e5d5d3c80e199b7dd` | — | absent |
| 005 | 4.1 | `d7d9a7f712d012c5e5fe73e00e9471f3c658801618e0445713043c9debe538b5` | 31 | `352b71e6b5af77592424ff2828f232dec44bcd31c680a4bf80484bf79ceb52aa` |
| 007 | 4.3.2 [79] | `8d7dfd7e48e0137737b830e16c37633e1993b770fddbf0259ff8cf2514367511` | 47 | `203ae5ceb7512616d3cc440d6d19f6c541a3d863f329955530d536305659cfe8` |
| 008 | 4.1 [69] | `0a50276e3dbe8463df8e057685a7380dadf192e06bd2d6b273693c559772908f` | 40 | `985359d0915b44c55350887280f687f0486eccdb207ad062fa7c1f645fd2f9ce` |
| 009 | 2.8 | `1988a52dbd0fde9911fd29f452cd84fa3946c24428de5936b23e535ba6db1c8a` | 53 | `a02ebed63d6eac9f7ac391fa6e9ab00c17b62930c7eedf2e36a485781b707331` |

- **002:** Internal PE e is lexically declared before use. The declaration's
  EntityValue is legal; expansion between declarations produces `<?xml ...?>`
  whose reserved `xml` PITarget violates [17]. This is not an initial TextDecl.
- **005:** `%e;` satisfies [69] lexically, but e is undeclared. With an external
  subset and no standalone declaration, [VC Entity Declared](https://www.w3.org/TR/2008/REC-xml-20081126/#vc-entdeclared)
  is violated. This is validation-only, not a mandatory WF failure. The actual
  row disposition is unchanged; TYPE=error must not be inferred as not-wf.
- **007:** The external subset contains a nested DOCTYPE, forbidden by [30]/[31]
  and [WFC External Subset](https://www.w3.org/TR/2008/REC-xml-20081126/#ExtSubset).
  It is not an external general parsed entity. Historical raw [79] is retained.
- **008:** Bare `%` inside the double-quoted EntityValue `"100%"` violates [9]:
  it is neither an allowed literal character nor a PEReference matching [69].
  Raw [69] is retained, not treated as the actual matched production.
- **009:** Internal PE e is used between declarations in the external subset.
  Its replacement `<!--` (even with inclusion padding) is not a complete
  extSubsetDecl [31]. The physical `-->` after the reference is outside that
  replacement. [WFC PE Between Declarations](https://www.w3.org/TR/2008/REC-xml-20081126/#PE-between-Decls)
  requires the replacement itself to match extSubsetDecl; no VC is substituted.

These are static fixture judgments against the actual XML 1.0 Fifth Edition
REC, not retrieval, execution or general conformance evidence. Nonvalidating
processors may omit external subset processing. No row, oracle, lookup or
binding mechanism changes accompany these additions.

### INCLUDE originals: IBM P62 and XMLTEST invalid-not-sa-022

All IBM P62 n01–08/v01–05 now link to XML10-ed5 [62] includeSect.
The primary ZIP and supplied `xml.html` were rehashed against the existing
archive and REC pins. Each document and required external DTD was read directly;
individual document SHA-256 and companion SHA-256/size are pinned in the existing
curated mechanism. No registry, binding algorithm or oracle is changed.

| Case | Distinct byte-based [62] judgment |
| --- | --- |
| n01 | violated: lowercase `include`, not `INCLUDE` |
| n02 | violated: extra `[` in `<![[INCLUDE[` |
| n03 | violated: `<?[` instead of `<![` |
| n04 | violated: `<![[` lacks `INCLUDE` |
| n05 | violated: no inner `[` after `INCLUDE` |
| n06 | violated: declarations precede `[INCLUDE`, reversing required order |
| n07 | violated: correctly opened section reaches EOF without `]]>` |
| n08 | violated: `]>` instead of `]]>`; declarations exist outside the section, contrary to document prose |
| v01 | satisfied: `<![INCLUDE[`, neither optional space |
| v02 | satisfied: `<![ INCLUDE[`, space before keyword only |
| v03 | satisfied: `<![INCLUDE [`, space after keyword only |
| v04 | satisfied: `<![ INCLUDE [`, spaces on both sides |
| v05 | satisfied: whitespace-only extSubsetDecl; animal/tiger declarations are in the internal subset |

Exact explicit IBM TEST attributes remain `URI`, `TYPE`, `ID`,
`ENTITIES="parameter"`, `SECTIONS="3.4"`, plus `OUTPUT` only for v01–05.
No recommendation/version or other absent attribute is invented.

XMLTEST **invalid-not-sa-022** primarily links to the named
[VC condsec-nesting](https://www.w3.org/TR/2008/REC-xml-20081126/#condsec-nesting),
constraint-violated and requiring validation. The 94-byte `022.ent` declares
internal PE e with replacement `INCLUDE[`: its inner `[` comes through `%e;`,
whereas `<![` and `]]>` are physical external-subset bytes. The VC requires
all three delimiters in the same replacement text if any is there.
The additional [62] link is production-satisfied **after PE inclusion**, with
§4.4.8 padding; its included ATTLIST is legal extSubsetDecl. Grammar satisfaction
does not discharge the VC. Historical OUTPUT `<doc a1="v1"></doc>` records
included defaulting, not validation. Exact TYPE/ENTITIES/ID/URI/SECTIONS/OUTPUT
are preserved, including `TYPE="invalid"` and `SECTIONS="3.4 [62]"`.
Nonvalidating processors may omit external subset processing. These are static
source judgments only; no tests, SDK, harness or parser execution was performed.

### IGNORE originals: IBM P63

IBM P63 n01–07/v01–05 link only to XML10-ed5 §3.4
[63] [ignoreSect](https://www.w3.org/TR/2008/REC-xml-20081126/#NT-ignoreSect):
`'<![' S? 'IGNORE' S? '[' ignoreSectContents* ']]>'`.
The shared P62/P63 loop pins each original XML SHA-256, exact explicit TEST
attributes and required DTD byte size/SHA-256; the prior 13 P62 records,
including rationales, are unchanged. Members are
`xmlconf/ibm/{TYPE}/P63/{stem}.{xml,dtd}`. TEST attributes are exactly
`URI="{TYPE}/P63/{stem}.xml"`, `TYPE="not-wf"` for n01–07 or `"valid"`
for v01–05, `ID="ibm-{TYPE}-P63-{stem}.xml"`, `ENTITIES="parameter"`,
`SECTIONS="3.4"`, plus `OUTPUT="valid/P63/out/{stem}.xml"` only for v01–05.
No defaulted or inferred attributes are added.

| Case | Distinct byte-based [63] judgment |
| --- | --- |
| n01 | violated: lowercase `ignore`, not `IGNORE` |
| n02 | violated: extra `[` in `<![[IGNORE[` |
| n03 | violated: `<?[IGNORE[` is not the required section opener; no parser diagnostic inferred |
| n04 | violated: `<![[` lacks `IGNORE` |
| n05 | violated: CRLF and `]]>` follow `IGNORE`, with no inner `[` |
| n06 | violated: declaration-shaped text precedes `[IGNORE`, not the required keyword/inner-bracket order |
| n07 | violated: `<![IGNORE[` has no `]]>` through EOF; declaration-shaped and comment-looking text remain ignored through EOF |
| v01 | satisfied: `<![IGNORE[`, neither optional space; CRLF-only body |
| v02 | satisfied: `<![ IGNORE[`, space before keyword only; CRLF-only body |
| v03 | satisfied: `<![IGNORE [`, space after keyword only; CRLF-only body |
| v04 | satisfied: `<![IGNORE[`, neither optional space; declaration-shaped body |
| v05 | satisfied: `<![ IGNORE [`, spaces on both sides; declaration-shaped body |

IGNORE content is not parsed as XML declarations or comments. In v04/v05,
`animal EMPTY` and `tiger EMPTY` are ignored text, not active declarations;
the document internal subset's `animal ANY`, `tiger (#PCDATA)` and ATTLIST
remain active (also present in v01–03). Grammar satisfaction is not a validity
or processor-outcome judgment. Nonvalidating processors may omit the external
subset; no retrieval, diagnostic, validation or execution credit is claimed.

Authentication read the pinned primary ZIP directly (SHA-256
`f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb`).
Original catalogs `xmlconf/ibm/ibm_oasis_not-wf.xml` and `ibm_oasis_valid.xml`
hash respectively to `86e535b523bced01e7de61d3e3c5596123173a97e94313a5a79453c0bbb2ab0e`
and `821680178f03a3e74ca5488a512c5c758e7a74086637fe85d4b58a9461f5183f`.
The supplied dated REC `/var/tmp/stx-rule-registry-evidence-20261126T051046Z/xml.html`
rehashes to `f58a4b9e1e5b8bac13fb55c4e5c7c8c5e2c176aa45ee68e2f1ab2498511927ec`.
No SDK, tests or harness ran; independent review and verification remain separate.

### Ignored-content originals: IBM P64/P65

Ten finite original pins cover P64 n01–03/v01–03 and P65 n01–02/v01–02,
only for XML10-ed5 §3.4. They reuse `RequiredCompanions` and
`AdditionalRules`; previous P62/P63 pins and all observations are unchanged.
Each pins the XML SHA-256, required sibling DTD size/SHA-256 and exact
explicit catalog attributes, not category-derived grammar polarity.
Members are `xmlconf/ibm/{TYPE}/P{64|65}/{stem}.{xml,dtd}`;
attributes are `URI="{TYPE}/P{64|65}/{stem}.xml"`, the exact `TYPE` and
`ID="ibm-{TYPE}-P{64|65}-{stem}.xml"`, `ENTITIES="parameter"`,
`SECTIONS="3.4"`, and only for the five positives
`OUTPUT="valid/P{64|65}/out/{stem}.xml"`. Direct catalog inspection found
no ENTITIES/OUTPUT exceptions among these ten. All five named output
members exist; their literal animal text matches the original positive XML,
including P65 v01's misleading “Empty string” wording. Outputs are catalog
metadata, not execution observations or additional required companions.

The supplied REC defines [64]
[ignoreSectContents](https://www.w3.org/TR/2008/REC-xml-20081126/#NT-ignoreSectContents)
as `Ignore ('<![' ignoreSectContents ']]>' Ignore)*`; [65]
[Ignore](https://www.w3.org/TR/2008/REC-xml-20081126/#NT-Ignore)
excludes the delimiter sequences, not markup-shaped text in general.
Delimiters are counted even in quotes or comment-like ignored text.

| Case | Local grammar versus subsequent context |
| --- | --- |
| 64n01 | [64] and outer [63] complete at the first `]]>`; `<?[` is ordinary ignored data. Following `end` violates [31] extSubsetDecl. |
| 64n02 | Legal nested `<![` closes at the sole `]]>`; the outer [63] remains unclosed at EOF. No illegal-opener claim. |
| 64n03 | [64] and [63] complete at the first `]]>`; following `end` violates [31]. |
| 65n01 | Actual local [65] run and [64]/[63] complete at the first `]]>`; following ordinary `this is illegal` fails [31], not [65]. |
| 65n02 | Two nested opens balance with two closes, leaving the outer section open. Final comment-like text is still ignored; quoted `<![` at zero-based byte 348 raises depth to 2 at EOF. [63] is violated; local [65] runs exclude delimiters, not blanket grammar failure. |
| 64v01 | One nested pair in quoted prose; `<!ok` is not an opener. [64]/[63] satisfied. |
| 64v02 | Two nested pairs, including quoted prose; [64]/[63] satisfied. |
| 64v03 | Four nested pairs, including quoted prose; [64]/[63] satisfied. |
| 65v01 | Actual [65] runs contain CRLF and nested declaration-shaped text, not empty strings; [64]/[63] satisfied. |
| 65v02 | Actual [65] runs contain CRLF, prose and nested declaration-shaped text; [64]/[63] satisfied. |

[31] [extSubsetDecl](https://www.w3.org/TR/2008/REC-xml-20081126/#NT-extSubsetDecl)
permits declarations, conditional sections and declaration separators, not
ordinary trailing text. These are static companion-local judgments, not
retrieval, validation or processor verdicts. Nonvalidating processors may omit
the external subset. No tests, SDK or harness were run for this source change.

### IBM P03: S versus end-tag syntax

The two original inputs were read directly from the absolute primary ZIP
`/home/chase/Coding/CSharp/Personal/Libraries/System.Text.Xml/corpus/w3c-20130923/original.zip`.
Its SHA-256 is
`f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb`.
The supplied XML10-ed5 REC
`/var/tmp/stx-rule-registry-evidence-20261126T051046Z/xml.html`
hashes to `f58a4b9e1e5b8bac13fb55c4e5c7c8c5e2c176aa45ee68e2f1ab2498511927ec`.

| Member under `xmlconf/ibm/` | Bytes | SHA-256 | Curated XML10-ed5 link |
| --- | --- | --- | --- |
| `valid/P03/ibm03v01.xml` | 269 | `8bb41248ddfa811853c01117d84c53425c1cc587844dd7b474b8872603b9a05b` | [3] S, production-satisfied |
| `not-wf/P03/ibm03n01.xml` | 138 | `025284ab684dbd2161581db63108e52edef47afdefb5e1adfaf4a73987c8d3b8` | [42] ETag, production-violated |

The respective original catalogs are `xmlconf/ibm/ibm_oasis_valid.xml`
(SHA-256 `821680178f03a3e74ca5488a512c5c758e7a74086637fe85d4b58a9461f5183f`)
and `xmlconf/ibm/ibm_oasis_not-wf.xml`
(SHA-256 `86e535b523bced01e7de61d3e3c5596123173a97e94313a5a79453c0bbb2ab0e`).
Each TEST has exactly five explicit attributes: `URI` equal to the member path
above without `xmlconf/ibm/`, `TYPE="valid"` or `TYPE="not-wf"`,
`ID="ibm-valid-P03-ibm03v01.xml"` or `ID="ibm-not-wf-P03-ibm03n01.xml"`,
`ENTITIES="none"`, and `SECTIONS="2.3"`. Neither has OUTPUT.
These exact attributes and original input hashes are pinned in
`CURATED_PRODUCTIONS`. Raw 2.3 remains section-only with no production or
exact-rule keys; curated links do not rewrite the historical citation.

For v01, genuine [3] S occurs after `xml`, before `encoding` and `?>`,
between `DOCTYPE` and `book`, before `[`, between `ELEMENT`, `book` and `ANY`,
between internal-subset declarations, and between the PI target and data.
The target is exactly `NAME_20-`: the first ASCII space ends it under [16] PI.
The subsequent `_09-`, `_0D-`, `_0A-` labels and `This is a PI target` text
are PI data despite that text's claim. The labeled tab and line breaks are
legal data, not target characters or additional required S separators.
[§2.11](https://www.w3.org/TR/2008/REC-xml-20081126/#sec-line-ends)
normalizes each physical CR CRLF sequence to LF LF, and the lone CR after
`_0D-` to LF, before parsing. Physical CR bytes do not survive as CR tokens
matching S; [3]'s CR alternative does not prove otherwise.

For n01, the original UTF-8 bytes `E3 80 80` encode U+3000 twice: inside a
comment and after the ASCII space in `</book \u3000>`.
U+3000 is legal [2] Char (within `[#x20-#xD7FF]`); its comment occurrence is
not illegal. [3] S is only `(#x20 | #x9 | #xD | #xA)+`.
The end tag's ASCII space already matches optional S. The extra U+3000
cannot be consumed as S, leaving it where [42] ETag requires `>` after
`'</' Name S?`. This is an ETag grammar violation, not an assertion that no
S matched or that U+3000 is an illegal scalar everywhere. No separate
blanket S-violated or Char-violated link is added.

An archived output exists at `xmlconf/ibm/valid/P03/out/ibm03v01.xml`
(63 bytes, SHA-256
`d918a6bd1cad88878351053c584136473a21d6ae40d258720e721f661f521d14`).
Its exact bytes, with escapes for controls, are
`<?NAME_20- _09-\t_0D-\n_0A-\n\n This is a PI target ?><book></book>`.
It is not catalog-declared OUTPUT and is not made a required companion.
Neither input needs an external companion; the book declarations are internal.
No XML1.1 link, DTD execution, validation, canonical comparison, parser result
or readiness credit is inferred. No tests, SDK or harness were run;
independent review and verification remain coordinator gates.

### Original IBM XML10 start-tags ([40])

Six original P40 members are pinned in `CURATED_PRODUCTIONS` for XML10-ed5.
The five negatives use `xmlconf/ibm/ibm_oasis_not-wf.xml`, with exact explicit
attributes `URI="not-wf/P40/ibm40n01.xml" TYPE="not-wf"
ID="ibm-not-wf-P40-ibm40n01.xml" ENTITIES="none" SECTIONS="3.1"`;
n02–n05 substitute only the suffix in URI and ID. None has OUTPUT.
v01 uses `xmlconf/ibm/ibm_oasis_valid.xml` and
`URI="valid/P40/ibm40v01.xml" TYPE="valid"
ID="ibm-valid-P40-ibm40v01.xml" ENTITIES="none" SECTIONS="3.1"
OUTPUT="valid/P40/out/ibm40v01.xml"`. Member paths prefix URI with
`xmlconf/ibm/`. Raw section-only `3.1` remains distinct from these curated
[40] and named-WFC links; it is not an exact production citation.

| Suffix | Bytes | Original XML SHA-256 | [40] judgment |
|---|---|---|---|
| n01 | 195 | `610fe19f4b5c56352e8b3d3dccbadebb574acd3ee80a22f46ecd39169ad550b8` | violated: `<attr1="any">` has legal Name `attr1`, then illegal `=`; not simply missing Name |
| n02 | 200 | `a9f4bb97ba98d7716f14b406d810b8654ce87d181c2a2aa61b98253716f9525d` | violated: `<rootattr1="any">` has contiguous legal Name `rootattr1`, then illegal `=`; no inferred root/attr1 separation |
| n03 | 196 | `cb27fa30d50e1a4e2d7afaaef19403e9503d7bd60408e36a13f6fe2cb79470fc` | violated: `<attr1="any" root>` has Name `attr1`, then illegal `=` before the later root token; not simply missing Name |
| n04 | 206 | `2bd9b7fe217cb3518a48e5423eb8cd7b59608331473269775ac7a4772eaf7233` | violated: `<!root attr1="any">` is not a legal STag opener; `!` cannot begin Name |
| n05 | 220 | `c088bfac64b5c94c5298af74e2307be1f2f2ccc467660dd1011aa3bfbbab3ce2` | satisfied lexically: `<root attr1="any1" attr1="any2">` |
| v01 | 428 | `4cdae23c5fc5a3c5a21d62bfacfcbab0a8a551558ea43fd07811e419563452ca` | satisfied: four actually used b STag forms below |

[40] is `'<' Name (S Attribute)* S? '>'`. n05 separately violates
XML10-ed5 WFC **Unique Att Spec**, key/anchor `uniqattspec`, because raw
attribute name attr1 occurs twice in one start-tag. This is not a lexical
[40] failure, namespace-alias collision, or DTD uniqueness VC. Grammar and
constraint references use the pinned REC source (SHA-256
`f58a4b9e1e5b8bac13fb55c4e5c7c8c5e2c176aa45ee68e2f1ab2498511927ec`).
Catalog descriptions and element text do not override the original bytes.

v01 actually uses `<b>`, `<b >`, `<b attr1="value1">`, and
`<b attr1="value1" attr2="value2" attr3 = "value3">`. The last has **three**
attributes despite its element text `one attribute`; Eq has S on both sides
of `=`. The internal DTD declares root `(#PCDATA|b)*`, b `(#PCDATA)`, and
attr1, attr2, attr3 on b as `CDATA #IMPLIED`. All three are explicitly used;
no defaults supply them. The historical OUTPUT member
`xmlconf/ibm/valid/P40/out/ibm40v01.xml` is 198 bytes, SHA-256
`6dcfa9cc5dc7da501a6f686e06c6381780915bb15566dc3d95b8bb7d4486ad79`.
Its bytes retain all three final attributes, remove S before the second b
closing delimiter and around the final Eq, and represent line feeds as
`&#10;`. This is historical output, not an executed candidate comparison.
No companion, execution, DTD validation, runtime credit or readiness approval
is inferred. No tests, SDK or harness were run; independent review and
verification remain coordinator gates.

### Original IBM XML10 empty-element tags ([44])

Five original P44 members are pinned in `CURATED_PRODUCTIONS`, scoped to
XML10-ed5. All use catalog `xmlconf/ibm/ibm_oasis_not-wf.xml` except v01,
which uses `xmlconf/ibm/ibm_oasis_valid.xml`. Exact explicit attributes are
`URI="not-wf/P44/ibm44n01.xml" TYPE="not-wf"
ID="ibm-not-wf-P44-ibm44n01.xml" ENTITIES="none" SECTIONS="3.1"`;
n02–n04 substitute only the suffix in URI and ID. These four have **no
OUTPUT attribute**. v01 has `URI="valid/P44/ibm44v01.xml" TYPE="valid"
ID="ibm-valid-P44-ibm44v01.xml" ENTITIES="none" SECTIONS="3.1"
OUTPUT="valid/P44/out/ibm44v01.xml"`. Member paths prefix URI with
`xmlconf/ibm/`. Raw `SECTIONS="3.1"` is a section citation, not [44] or a
named-constraint citation; the following links are curated separately.

| Suffix | Original XML SHA-256 | [44] judgment |
|---|---|---|
| n01 | `61fdd24bcb5f6e6d6cc2b723eae95b0167e72fe842013fcb5867d3fb77f13e48` | violated: `< />` has no required Name |
| n02 | `d3df272e78d479d9dba38e61407f702bca86325eb0ec958550ba04abb71b1a4f` | violated: `<attr1="any" root/>` can start with Name `attr1`, but immediate `=` is illegal there |
| n03 | `47d66d04488a9f2b292f4cdf313aa5db86cb445eced6ec2ec91dc6ac765078dd` | violated: `<root attr1="any"\>` uses backslash, not `/>` |
| n04 | `ecaca90bce3f67d3548c80330bb67ebc2ca59e8430081d0ddb7fe1a9f70f3109` | satisfied lexically: `<root attr1="any1" attr1="any2"/>` |
| v01 | `cf9980cf3a4084d2ab3521b45baa17a520623a5b5bc3b3cd8e2f69184b3143d2` | satisfied: four distinct forms below |

n04 separately violates XML10-ed5 WFC **Unique Att Spec**, key/anchor
`uniqattspec`: an attribute name MUST NOT appear more than once in the same
start-tag or empty-element tag. The anchor and wording were checked against
the pinned REC source (SHA-256
`f58a4b9e1e5b8bac13fb55c4e5c7c8c5e2c176aa45ee68e2f1ab2498511927ec`)
and `rules/registry.json`. This is raw duplicate `attr1` with two values,
not namespace aliases, a DTD uniqueness VC, or a lexical [44] violation.

v01 contains `<b/>`, `<b />`, `<b attr1="value1" />`, and
`<b attr1="value1" attr2="value2" attr3 = "value3"/>`. The last uses
optional S on both sides of `=` in Eq. Its internal DTD declares root
`(#PCDATA|b)*`, b `EMPTY`, and all three actually used attributes attr1,
attr2, attr3 as `CDATA #IMPLIED`; no defaults supply these values.
The catalog-declared historical OUTPUT member
`xmlconf/ibm/valid/P44/out/ibm44v01.xml` is 172 bytes, SHA-256
`4fb8e19068e00eb41bdebd717cfc5e25fc583218c985108f12433317e7c41335`.
It expands b tags and preserves attributes, but is not a candidate runtime
or canonical-comparison result. No optional XMLTEST duplicates were added.
No SDK, tests or harness execution, validation, runtime credit or readiness
approval follows from this static curation.

### IBM P39: element syntax versus document and Element Valid

Eleven originals were read directly from the shared primary ZIP (SHA-256
`f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb`).
The reviewed P39 source mapping pins each original hash and exact
explicit catalog attributes: `URI="{category}/P39/ibm39{suffix}.xml"`,
`TYPE="{category}"`, `ID="ibm-{category}-P39-ibm39{suffix}.xml"`,
`ENTITIES="none"`, `SECTIONS="3"`. Category is not-wf for n01–06,
invalid for i01–04, valid for v01. Only i01–04/v01 explicitly have
`OUTPUT="{category}/P39/out/ibm39{suffix}.xml"`; all six n cases omit it.
These five identities are historical metadata, not runtime oracles or
companions. Members are under `xmlconf/ibm/`, catalogs are
`xmlconf/ibm/ibm_oasis_{category}.xml`; hashes and rationales live in the
mapping rather than a duplicate table here.

The supplied dated `xml.html` hashes to
`f58a4b9e1e5b8bac13fb55c4e5c7c8c5e2c176aa45ee68e2f1ab2498511927ec`.
XML10-ed5 [39] [element](https://www.w3.org/TR/2008/REC-xml-20081126/#NT-element)
is `EmptyElemTag | STag content ETag`. n01/n03 are unclosed at EOF;
n03 actually contains whitespace and `<!--* Missing end tag and no content -->`.
n02 has leading prose and an unmatched ETag; n04 has a stray ETag then
`<!--* Missing start tag and no content -->`. n05 puts ETag before the
later unclosed STag, not unequal names. n06 instead **satisfies [39]** with
`<root></root>`; trailing `content after end tag` is not Misc and violates
[1] [document](https://www.w3.org/TR/2008/REC-xml-20081126/#NT-document).
Scoped [1] links also record the missing root/illegal leading material in
n02/n04/n05; no Element Type Match violation is invented.

i01–04 satisfy lexical [39] but violate §3
[Element Valid](https://www.w3.org/TR/2008/REC-xml-20081126/#elementvalid):
i01 puts text in EMPTY a; i02 has a,b in order but illegal non-S root text;
i03 puts declared a in b's mixed model permitting only c children; i04's
c ANY allows declared f but not undeclared d. v01 satisfies the reviewed VC:
root has a,b, b has text/c, a/f are empty, c/e are ANY with declared children,
and d's `((e,e)|f)+` matches actual sequence e,e,f as `(e,e)` then `f`.
Its first e contains text and its second e contains declared empty f.
VC links retain `RequiresValidation=true`, including the positive judgment.
Raw section-only citations, old oracles and unrelated links are unchanged.
No validator, diagnostic, nonvalidating execution, SDK, tests or harness
credit is claimed; independent review and coordinator verification remain pending.

### Content originals: IBM P43

Five originals add XML10-ed5 [43]
[content](https://www.w3.org/TR/2008/REC-xml-20081126/#NT-content)
links: n01/n02/n04/n05 violated, v01 satisfied. No n03 row is added.
The shared archive was read directly at
`/home/chase/Coding/CSharp/Personal/Libraries/System.Text.Xml/corpus/w3c-20130923/original.zip`;
its SHA-256 matches `f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb`.
Members below are relative to `xmlconf/ibm/`.

| Member | Bytes | Original SHA-256 | Separately scoped lexical satisfaction |
| --- | --- | --- | --- |
| not-wf/P43/ibm43n01.xml | 204 | `db1e3853a32e44a685266b48c105a47ede8fa35aec305a3adc04abe9fc9d2687` | [82] NotationDecl: `<!NOTATION nota1 SYSTEM "bogus.not">` |
| not-wf/P43/ibm43n02.xml | 188 | `4fae79b65b4a830842f9cb88528311fba5d14294cdbb2e2bec686ac80d8b7bf2` | [45] elementdecl: `<!ELEMENT ele1 ANY>` |
| not-wf/P43/ibm43n04.xml | 213 | `9c5d0308b5d47003890e494b1d9a0b85aa62eabe0cfd62249e8e2e4eb7b48178` | [70] EntityDecl and [71] GEDecl: `<!ENTITY GE1 "This is an entity declaration">` |
| not-wf/P43/ibm43n05.xml | 202 | `d3dddae38b0adbd00ddf892c8f752c268de8b3c9b5b515aed27e23c3e269dac4` | [52] AttlistDecl: `<!ATTLIST root attr1 ID #IMPLIED>` |
| valid/P43/ibm43v01.xml | 746 | `3e1d2a88752f770395184806412614a8048bb1ab1e8439de72aefa80c2b95a05` | none added |

The four declaration-shaped snippets occur **inside root**, not in the
internal subset. Each matches the separately named lexical production, but
none is an alternative of [43]. These links neither authorize context nor
install declarations or grant validity. `bogus.not` is merely a system
literal here; no external resource or companion is required or retrieved.

Original catalogs `xmlconf/ibm/ibm_oasis_not-wf.xml` and
`xmlconf/ibm/ibm_oasis_valid.xml` hash respectively to
`86e535b523bced01e7de61d3e3c5596123173a97e94313a5a79453c0bbb2ab0e` and
`821680178f03a3e74ca5488a512c5c758e7a74086637fe85d4b58a9461f5183f`.
Every row pins exactly the explicit attributes `URI` as above,
`TYPE="not-wf"` or `"valid"`, `ID="ibm-{TYPE}-P43-ibm43{suffix}.xml"`,
`ENTITIES="none"`, and raw `SECTIONS="3.1"`. Only v01 additionally has
`OUTPUT="valid/P43/out/ibm43v01.xml"`. That historical member was read:
453 bytes, SHA-256 `32ebce986f152430039dc57ef78d0c5e37bc6f33c9737fea930ca5e1cced30b9`.
It is not a companion requirement, new oracle or output execution result.

In v01, root has a and b children; b contains CharData, a comment and c
children. Literal `%paaa;` is CharData, not a parameter entity reference in
content; no declared PE is needed (none is declared). Within c the PI and
comment are actual PI/Comment roles. `&inContent;` is an actual internal
general entity reference: its replacement contains a **b child**, not
escaped markup. `&#x41;` yields A. The apparent HTML inside CDATA is text,
not HTML-named child elements. Historical OUTPUT retains the PI and the
expanded b child, omits comments, and escapes the CDATA markup as text.

The supplied `/var/tmp/stx-rule-registry-evidence-20261126T051046Z/xml.html`
was hash-checked as `f58a4b9e1e5b8bac13fb55c4e5c7c8c5e2c176aa45ee68e2f1ab2498511927ec`;
its [43], [45], [52], [70], [71] and [82] definitions support these scoped
judgments. Raw section-only citations, observations and old oracles remain
unchanged. No WFC/VC, validity, parser, SDK, tests, harness or readiness credit
is claimed; independent review and coordinator verification remain pending.

## IBM P45/P46 original declaration curation (source only)

All 16 catalog originals are retained: P45 n01–n09, i01, v01 and P46
n01–n05. There is **no P46 valid catalog entry**; P45v01 also covers [46].
The shared ZIP at
`/home/chase/Coding/CSharp/Personal/Libraries/System.Text.Xml/corpus/w3c-20130923/original.zip`
hashes to `f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb`.
Members below are relative to `xmlconf/ibm/`.

| Member | Bytes | Original SHA-256 | Static lexical judgment |
| --- | --- | --- | --- |
| not-wf/P45/ibm45n01.xml | 163 | `f7d2c69a3bd1a8346319c382a23835525dfc5dd0787f60a74e28c49f43fe4a97` | <!ELEMENT (#PCDATA)> lacks Name before contentspec. |
| not-wf/P45/ibm45n02.xml | 170 | `8371a783bf6b889b79eabc0ac1f32ed29984ba2f3cbaaa543e34ff1dce847fa9` | <!ELEMENT aEle(#PCDATA)> lacks required S between Name and contentspec. |
| not-wf/P45/ibm45n03.xml | 162 | `a5bc9f156aff41f1f2a6e3752af4c36eada9f7f9db1eae7d71898fe54f72fd79` | <!ELEMENT root > lacks contentspec. |
| not-wf/P45/ibm45n04.xml | 177 | `d66906b382ece3b76cce074a5ba929e1ec6d5b58627c854fc84ee9dff5a88863` | <!ELEMENT root> lacks required S after Name and contentspec. |
| not-wf/P45/ibm45n05.xml | 164 | `58b658c4e1eb5c7f2af95a482e72a6104900bec8817103f1011635541571b6ff` | <!ELEMENT > lacks Name, the following required S and contentspec. |
| not-wf/P45/ibm45n06.xml | 172 | `ff83af8bf4cd784658017269789d61e81fd2cd5f3e39d27ec528d26c8d322e40` | <!ELEMENT (#PCDATA) aElement > reverses Name and contentspec; ( cannot begin Name. |
| not-wf/P45/ibm45n07.xml | 179 | `d05666aa40081389f57df86d320e239fe9d74c83e63a90b48d84c85394b8185f` | <ELEMENT aElement (#PCDATA)> lacks ! in the required <!ELEMENT opener. |
| not-wf/P45/ibm45n08.xml | 179 | `d182324afd15b59cead4ed7531a892bd41faff38fb16489e4cd9cb619e832087` | <!Element aElement (#PCDATA)> has wrong-case declaration keyword; <!ELEMENT is exact. |
| not-wf/P45/ibm45n09.xml | 179 | `af9d02185780abf796d80c29fb36943e996da5a001a2253de082c6a53ac18767` | <!element aElement (#PCDATA)> has wrong-case declaration keyword; <!ELEMENT is exact. |
| invalid/P45/ibm45i01.xml | 549 | `679578ce6925617742664959d8de849614ac4bf7a8d02f1ca6cf77aed438978e` | The three separate not_unique declarations ANY, EMPTY and (b,b) each satisfy [45] and [46]. Repeated declaration is a separate EDUnique VC violation regardless of instance use; not_unique is unused. No first-binding validator behavior is inferred. |
| valid/P45/ibm45v01.xml | 558 | `6e3939c89e31b37951dfdb77a17d851d6e992d803192b580011376a1302231e2` | All declarations satisfy [45] and [46]: root (#PCDATA\|b)*, b EMPTY (no space before > is required), and distinct unique, unique-, unique_, unique. each ANY. Attribute CDATA declarations are separate [52] syntax. |
| not-wf/P46/ibm46n01.xml | 175 | `2446aa10b7efd2f3688e4b1a1c75f54ba1113f1a3909e5529a9fc3b1c8bb658c` | The contentspec empty is not exact EMPTY; keywords are case-sensitive. |
| not-wf/P46/ibm46n02.xml | 174 | `fcad3e1c6ba3b1a824570661930877bd5fa06ea26efb2dbbca566344d39d74d5` | The contentspec Empty is not exact EMPTY; keywords are case-sensitive. |
| not-wf/P46/ibm46n03.xml | 169 | `2f891d05a995eee16722e299e5d9294b1438dc219df0fad2e4aaeb5c697ce617` | The contentspec Any is not exact ANY; keywords are case-sensitive. |
| not-wf/P46/ibm46n04.xml | 170 | `633e56e05e138f21b4bc8a846fda16908b40c5db3243961d9ac7c9dd01de8fb3` | The contentspec any is not exact ANY; keywords are case-sensitive. |
| not-wf/P46/ibm46n05.xml | 180 | `842b7906909d532deb19f6c61ebd5c4d5febbc0ba4dd8a43eb8e2112d170eb97` | The bare #CDATA is neither EMPTY nor ANY nor Mixed nor children. Mixed requires parenthesized #PCDATA, not #CDATA; children requires a parenthesized choice or sequence. This is element contentspec, not attribute CDATA. |

Every record pins all explicit catalog attributes: URI as above,
TYPE equal to the path category, ID=`ibm-{TYPE}-P{production}-ibm{production}{suffix}.xml`,
ENTITIES=`none`, and raw SECTIONS=`3.2`. Raw sections are not rewritten
as exact production citations. Catalog members are
`xmlconf/ibm/ibm_oasis_not-wf.xml` (SHA-256
`86e535b523bced01e7de61d3e3c5596123173a97e94313a5a79453c0bbb2ab0e`),
`xmlconf/ibm/ibm_oasis_invalid.xml`
(`1ea2a220ad9c1ffdb54bdc95d7857c3f0138d46a9cf1615cd91197f8b036399b`),
and `xmlconf/ibm/ibm_oasis_valid.xml`
(`821680178f03a3e74ca5488a512c5c758e7a74086637fe85d4b58a9461f5183f`).

Only i01 and v01 have explicit OUTPUT attributes:
`invalid/P45/out/ibm45i01.xml` and `valid/P45/out/ibm45v01.xml`.
Both original members were read: each 172 bytes, SHA-256
`4fb8e19068e00eb41bdebd717cfc5e25fc583218c985108f12433317e7c41335`.
They contain identical historical root/b output with expanded empty tags,
explicit attributes and escaped newlines. This is not an output comparison,
new fixture oracle, companion requirement or validator result.

The supplied dated REC snapshot
`/var/tmp/stx-rule-registry-evidence-20261126T051046Z/xml.html` hashes to
`f58a4b9e1e5b8bac13fb55c4e5c7c8c5e2c176aa45ee68e2f1ab2498511927ec`.
Its [45] elementdecl requires exact `<!ELEMENT`, S, Name, S,
contentspec, optional S and `>`. P45 negatives violate that structure;
their other legal root declaration does not repair the malformed declaration.
[46] contentspec is exact case-sensitive EMPTY or ANY or Mixed or children.
P46 negatives therefore violate [46] and consequently [45]; bare #CDATA
is not attribute CDATA and is neither Mixed nor children.

P45i01 and v01 satisfy both lexical productions. Separately,
[VC: Unique Element Type Declaration](https://www.w3.org/TR/2008/REC-xml-20081126/#EDUnique)
is violated by i01's three individually legal not_unique declarations,
regardless of whether the instance uses that type. This is not a
first-declaration-wins exception. v01 satisfies uniqueness: unique,
unique-, unique_ and unique. are distinct, as are root and b.
These are separate static VC judgments, not validator execution evidence.
No parser, SDK, tests, harness, first-binding or readiness credit is claimed.
All old records, raw citations and oracles remain unchanged; independent
review and coordinator verification are separate gates.

### IBM P47/P48 originals: children and content particles

Exactly 14 original members are curated: P47 n01–06/v01 and P48 n01–07.
The builder pins each SHA-256 and every explicit TEST attribute:
URI=`{TYPE}/P{p}/ibm{p}{suffix}.xml`,
ID=`ibm-{TYPE}-P{p}-ibm{p}{suffix}.xml`, TYPE=`not-wf` for n
and `valid` for v, ENTITIES=`none`, SECTIONS=`3.2.1`.
Catalogs are `xmlconf/ibm/ibm_oasis_{TYPE}.xml`, with the same
not-wf/valid hashes documented above. Raw section-only metadata remains raw;
the production links below are separate curated XML10-ed5 judgments.

| Original (under xmlconf/ibm) | Bytes | SHA-256 | Lexical scope |
| --- | --- | --- | --- |
| not-wf/P47/ibm47n01.xml | 165 | `65995314b5f053a275e6137a249e288775ad4940d51527bc585483fa15990791` | Bare + lacks the required choice or seq before the optional occurrence suffix. |
| not-wf/P47/ibm47n02.xml | 165 | `bb296f62a61457d53240c9d76f1fe54370e219128d5567f7003b01915921967f` | Bare * lacks the required choice or seq before the optional occurrence suffix. |
| not-wf/P47/ibm47n03.xml | 165 | `1a11b985cc1923992a2986a65f2c855df8de0aa1a0392269036535025e27a7c5` | Bare ? lacks the required choice or seq before the optional occurrence suffix. |
| not-wf/P47/ibm47n04.xml | 188 | `fcc63cf079d3875c3a78da7a535f290fbcc054e7591173c3d6dc97755a30e731` | In *(a,a), * precedes rather than follows the sequence; no initial choice or seq matches. |
| not-wf/P47/ibm47n05.xml | 202 | `c7473fe56df35b665459e204dfcc12e9146e61cb813f6e09c0dc6c8d9d3f00d8` | In +(a\|a), + precedes rather than follows the choice. This lexical failure does not require a determinism judgment about the later group. |
| not-wf/P47/ibm47n06.xml | 187 | `21a45e113990dffe1537e63d26b1fc7d599906ef1383e833a873cfbcb08d9319` | In (a,a)^, (a,a) is a legal [50] seq, with two legal Name particles; ^ is an illegal suffix, not a malformed particle inside that group. |
| not-wf/P48/ibm48n01.xml | 194 | `1ef74f473fb2a68c8458c7a6a29e0491caed12fdaa3ebc6a7dd4616782c5d6b9` | In ((a,a)\|+), the second choice branch is bare + without Name, choice or seq; the preceding (a,a) is a legal sequence particle. |
| not-wf/P48/ibm48n02.xml | 184 | `dc590d41a36f6fd5db8e6a91c9fbd63f6ea6bab8cdf7a6ff2d45bff7e3d1ed01` | In (*), the sole sequence particle is bare *, lacking Name, choice or seq. |
| not-wf/P48/ibm48n03.xml | 192 | `3ca557103473d059d50ee5880f2b012a9311bc4a14f696638434fe95215f446f` | In (?\|(a,a)\|a), the first choice branch is bare ?, lacking Name, choice or seq. |
| not-wf/P48/ibm48n04.xml | 182 | `4fc82e53e671e76420e0f568fd00fa0a08695d842b00a79c77ac77ca519ce170` | In (+(a,a)\|a), + wrongly precedes the first branch sequence instead of following it. |
| not-wf/P48/ibm48n05.xml | 200 | `a23335632c18271b6e3430c660fa5e94f2711c105a5de87dea5cffbd477b97a9` | In (*(a\|b),a), * wrongly precedes the first sequence particle choice instead of following it. |
| not-wf/P48/ibm48n06.xml | 181 | `c053783bf1226890bcbe4bd3071daae12fa13add901513f638059340922b2c65` | In (a, ?a), ? wrongly precedes the second sequence particle Name a instead of following it. |
| not-wf/P48/ibm48n07.xml | 184 | `aff055d564a25e79025b52221bf7f05eb6ea6266eda8dd2c04c991020e9f343a` | In ( a^ \| a ), a itself is a legal Name and a complete [48] cp with no suffix. The attempted a^ branch cannot be consumed as a particle: ^ is neither a Name character nor a permitted occurrence suffix, and is illegal at the surrounding [49] group boundary before \|. This does not assert that the legal prefix a violates [48]. |
| valid/P47/ibm47v01.xml | 827 | `14695cccd92e8782a0565c9ac176c9e31209ceca90609878659478eabc38d205` | The child0 through child8 declarations, including child5_1, lexically exercise [47] children, [48] cp, [49] choice and [50] seq. child0 (a) is a singleton seq, not a choice. child1 (a\|b\|c) is choice. child2 (a,b,b?,a*,c,c,a,a,b+,c) scopes ?, * and + to individual Names. child3 (a+\|b)? scopes + to a and ? to the outer choice. child4 (a,(b\|c)+,(a\|d)?,(e\|f)*)? scopes suffixes to nested choices and ? to the outer seq. child5 ((a,b)\|c?\|((d\|e),b,c))* has an outer repeated choice, optional Name c and a nested choice inside a seq. child5_1 ((a,b)*\|(c,b)?\|(d,a)+\|((e\|f),b,c))* separately scopes *, ? and + to sequence particles inside an outer * choice. child6 (a,b,c)* repeats the whole seq. child7 ((a,b)\|c*\|((d\|e),b,c))+ scopes * to c and + to the outer choice. child8 (a,(b\|c),(a\|b),b)+ repeats the outer seq with nested choices. Actual instance content is root containing a and b; b contains c and character data. None of the child declarations, nor d/e/f, is instantiated. These are lexical examples, not a claim that all declared models are deterministic or validated. |

The sole explicit OUTPUT is `valid/P47/out/ibm47v01.xml` (75 bytes,
SHA-256 `454bea2a8c2cd4202174e0ca79d123cdecb1ac8403be11f825b32f3ef544f54b`).
Its historical root/a/b/c tree expands empty tags and represents newlines as
character references; it contains no child0–8 instances. Reading this output
does not compare parser output or establish validity.

Sources: the shared absolute archive
`/home/chase/Coding/CSharp/Personal/Libraries/System.Text.Xml/corpus/w3c-20130923/original.zip`
(SHA-256 `f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb`)
and the supplied REC snapshot
`/var/tmp/stx-rule-registry-evidence-20261126T051046Z/xml.html`
(hash documented above). [47] requires choice or seq before an optional
occurrence suffix; [48] also permits Name. [49] requires at least two
pipe-separated particles; [50] permits a singleton sequence.
P47 n06's legal (a,a) group is not an invalid cp. P48 n07's legal a prefix
does not make the attempted a^ branch consumable: the caret fails at the
surrounding group boundary. No imaginary missing particles or independent
ambiguity/validity constraints are inferred from these malformed declarations.

All negative aElement declarations are unused by their root text instances;
being unused does not exempt declaration syntax. v01's child declarations
are likewise unused and support lexical production links only, not actual
instance exercises of those models, determinism or validation. No new WFC,
VC, SDK, tests, harness, execution, readiness or conformance credit is claimed.


### IBM P52/P53 originals: attribute-list and attribute-definition syntax

Exactly 15 originals: P52 n01–06/v01 and P53 n01–08; no P53-v01 is
invented. Source archive and dated XML10-ed5 REC are the same absolute inputs
listed above. Explicit catalog attributes are compactly pinned as
URI=`{TYPE}/P{p}/ibm{p}{suffix}.xml`,
ID=`ibm-{TYPE}-P{p}-ibm{p}{suffix}.xml`, TYPE=`not-wf` for n,
`valid` for v, ENTITIES=`none`, SECTIONS=`3.3`. Only P52 v01 has
OUTPUT=`valid/P52/out/ibm52v01.xml`. Catalogs are
`xmlconf/ibm/ibm_oasis_{TYPE}.xml`: not-wf SHA-256
`86e535b523bced01e7de61d3e3c5596123173a97e94313a5a79453c0bbb2ab0e`,
valid SHA-256
`821680178f03a3e74ca5488a512c5c758e7a74086637fe85d4b58a9461f5183f`.
Raw section-only metadata is unchanged.

[52] `AttlistDecl ::= '<!ATTLIST' S Name AttDef* S? '>'`;
[53] `AttDef ::= S Name S AttType S DefaultDecl`.
P52 pins link to [52]; n01/n03 additionally link to the failing [53]
attempts. P53 pins link to [53] and their enclosing failed [52].
P52 v01 satisfies both, scoped to the literal declarations and definitions.

| Original (under xmlconf/ibm) | Bytes | SHA-256 | Literal review |
| --- | --- | --- | --- |
| not-wf/P52/ibm52n01.xml | 189 | `587a550f62cdadbc12214c8394435f313d3d1fba0c8081dec89e803bdd5ac476` | attr1 is a legal element Name; CDATA can then be the attribute Name, but #IMPLIED cannot be AttType. The comment claiming a missing Name is not a literal parse. |
| not-wf/P52/ibm52n02.xml | 197 | `29bee7377f44070b6b5091d7cc007fae675c0669b35c10e70e2500493596ddc9` | <!ATTLISTa lacks the required S after the exact <!ATTLIST keyword. |
| not-wf/P52/ibm52n03.xml | 223 | `3285e5cdbd0990d22cc7d14c07f945a44278a8b90d63572b173e9494ccf41106` | attr1 is a legal element Name; CDATA can be the attribute Name, but "defaultAttValue" cannot be AttType. The later a attr2 does not repair this. |
| not-wf/P52/ibm52n04.xml | 203 | `d3e160e6ec01a67b6cbf3268b15ef4301a8d1c8be3ab11c68e14fc68e9178177` | <!Attlist uses the wrong case for the literal <!ATTLIST keyword. |
| not-wf/P52/ibm52n05.xml | 200 | `2767ca1b2863c0c9ce3b78e347905414d4eebb9458879302fa59317ae573dbbc` | After element Name a, zero AttDef occurrences are legal, but <!--* random *--> starts where the declaration needs > (or an AttDef starting with S Name). The comment terminator is not the missing declaration close. |
| not-wf/P52/ibm52n06.xml | 202 | `4568d89403f008e77e6ffb65b85ef9db582a5cb3394e742fe24b28fa5144896a` | <ATTLIST lacks ! in the required <!ATTLIST opener. |
| not-wf/P53/ibm53n01.xml | 189 | `4732413c82ae910a0f42209fe75b33476b37288e0d4cf71af3880120143c4557` | After attr1 CDATA and S, > cannot supply the required DefaultDecl. |
| not-wf/P53/ibm53n02.xml | 225 | `2606991ba7561d986dd8fbfd7ada471fd072f6ec012d2652d76e2064373250f9` | attr1 (abc\|def)"def" lacks S between the enumeration AttType and quoted DefaultDecl. |
| not-wf/P53/ibm53n03.xml | 183 | `005c26dc764104cd2c7cc692e262d2619a0b4683f370a453b67693625be78e32` | In attr1 #IMPLIED, #IMPLIED cannot supply AttType; a default keyword does not replace the missing type. |
| not-wf/P53/ibm53n04.xml | 219 | `8553f911feffc5305c008acae0a0178e8232850cd93834c585660dee812de611` | attr1(abc\|def) lacks S between attribute Name attr1 and enumeration AttType. |
| not-wf/P53/ibm53n05.xml | 182 | `88ead246c5dc26b7304f8c83c9640c256dfd8d31c85c3fbc45e009ad9dacaad1` | After element Name a and S, (abc\|def) cannot begin the required attribute Name. |
| not-wf/P53/ibm53n06.xml | 224 | `dc920555f62bc6453b430915be3a04d2c25ec158807a8a912fc628b5070d6802` | The first AttDef, attr1 CDATA "default", is valid. The second lacks its initial S before attr2; independently, lowercase #required is not a DefaultDecl keyword. No validation or diagnostic sequence is required or inferred. |
| not-wf/P53/ibm53n07.xml | 189 | `d542578d264908c89dbbbac791c720d669d7724e5ac3a223b01fa699bd59ef61` | After element Name a and S, (abc\|def) precedes attr1 but cannot begin the required attribute Name. |
| not-wf/P53/ibm53n08.xml | 190 | `04198b180863ce3c40bd398f86d682013725c41e4c4858d54836aa03b5c7bd54` | After element Name a and S, "default" cannot begin the required attribute Name; later CDATA attr1 cannot reorder the grammar. |
| valid/P52/ibm52v01.xml | 532 | `869ea43ceb9494e7ec286eeb3abbabf64fffdb2de926ea341bc9f96f126faf91` | Both <!ATTLIST a> and <!ATTLIST a > legally have zero AttDef occurrences. The two b declarations contain valid AttDef occurrences: battr1 CDATA #REQUIRED; battr2 CDATA #IMPLIED; battr3 CDATA #FIXED "fixedvalue"; battr4 (abc\|def) "abc". The instance explicitly supplies battr1="anyvalue", battr3="fixedvalue", and battr4="def" (not the omitted-attribute default abc); implied battr2 is absent. Actual historical OUTPUT has those same three attributes and no battr2 (131 bytes, SHA-256 f886dbeaa74bc99ba3dea784ceb335754f99a006a623fee8cb6bb531240d807f). |

The sole historical OUTPUT is exactly:
```xml
<root>&#10;  <a> Element type a </a>&#10;  <b battr1="anyvalue" battr3="fixedvalue" battr4="def"> test P52 and P53 </b>&#10;</root>
```
No companion is required. The negative declarations are unused by the
root text instance, but remain syntax errors. These grammar failures are
not named WFC/VC judgments. In particular, P53 n06 does not prescribe a
validator or diagnostic sequence.

Section 3.3 permits zero definitions and merges declarations for one element
type. Its interoperability advice suggests at least one definition per
declaration; that is not a syntax or validity requirement. The dated REC
permits optional user-selected warnings for multiple declarations of an
element type (as here for a and b), or repeated definitions of an attribute;
it does not explicitly authorize a warning merely for an empty declaration.
No parser, validation, output-comparison, SDK, harness, readiness or
conformance credit is claimed.

### IBM P60 originals: DefaultDecl is not a whole-declaration verdict

All 16 cataloged originals (8 not-wf, 4 invalid, 4 valid) were inspected
directly in the primary ZIP, SHA-256
`f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb`.
The supplied dated REC `xml.html` has SHA-256
`f58a4b9e1e5b8bac13fb55c4e5c7c8c5e2c176aa45ee68e2f1ab2498511927ec`.
Normative basis: XML10-ed5 §3.3 [52] AttlistDecl and §3.3.2
[[60] DefaultDecl](https://www.w3.org/TR/2008/REC-xml-20081126/#NT-DefaultDecl),
VCs RequiredAttr, FixedAttr, defattrvalid, and §3.1 WFC CleanAttrVals.

`DEFAULTDECL_FIXTURES` pins original XML identities and builds the local links.
Every original catalog TEST has URI equal to its path below, TYPE equal to
its first component, ID `ibm-{TYPE}-P60-{stem}.xml`, ENTITIES `none`,
and SECTIONS `3.3.2`. Catalog is `xmlconf/ibm/ibm_oasis_{TYPE}.xml`.
Only the eight i/v cases explicitly specify OUTPUT:
`{TYPE}/P60/out/{stem}.xml`; all eight n cases omit it.
Raw section-only citations remain non-exact. No companions are added.

Paths are relative to `xmlconf/ibm/`.

| Original XML | Bytes | SHA-256 | Scoped source judgment |
| --- | ---: | --- | --- |
| not-wf/P60/ibm60n01.xml | 258 | `2c5a5d01f30a4e80af6f28c3d9a8095a1c48fc6e0919dc89c0e58252bccb940d` | #required has wrong case; [60] requires the exact #REQUIRED keyword. |
| not-wf/P60/ibm60n02.xml | 256 | `770b5537d022da8c2b75e82f14cbd60c1180eb13eac8b8ab073439c6fa742a2f` | #Implied has wrong case; [60] requires the exact #IMPLIED keyword. |
| not-wf/P60/ibm60n03.xml | 258 | `9c9fb797b0a93ac68ad339488aabb3d3e52be5cd4324f5e5dd7ac3fa30ddec6e` | !IMPLIED is neither #IMPLIED nor a quoted AttValue. |
| not-wf/P60/ibm60n04.xml | 291 | `c5045a168d23659096cd8792fb3985479222f93d58b8f381ca2aa56f371b38ac` | #FIXED is missing its mandatory following AttValue. |
| not-wf/P60/ibm60n05.xml | 317 | `2f6d90e89cca2ba3491c9be4d50fc92a4f900a2551870610f2fe07b8c5e2a6ab` | #FIXED"Introduction" omits mandatory S between #FIXED and AttValue. |
| not-wf/P60/ibm60n06.xml | 269 | `c2beab62f435210cb6011d2402d881361579bca58aec78ad6f3d087e50373f97` | "Introduction" is a complete legal [60] default. Trailing #FIXED is outside it: [52] AttlistDecl expects a next AttDef beginning with Name or declaration close, not #FIXED. |
| not-wf/P60/ibm60n07.xml | 397 | `26c66c887f9086dbb4895f1f8e52ada1836b3c50b04a614259f75e05ddf004ab` | #REQUIRED is legal [60]. Entity avalue has replacement text <Introduction; the instance chapter="&avalue;" violates WFC CleanAttrVals. Declaration grammar and instance entity use are separate. |
| not-wf/P60/ibm60n08.xml | 294 | `d75aae29e8bed80e461a4d694d5f1320bd18db21bc765b772e20a3a23abffac9` | #REQUIRED is a complete legal [60] default. Trailing #IMPLIED is outside it: [52] AttlistDecl expects a next AttDef beginning with Name or declaration close, not another default keyword. |
| invalid/P60/ibm60i01.xml | 472 | `49ec141156e8cd5dd11374cb044d90412994bd9af3ffd1792045e60121e667fe` | Both declarations use legal #REQUIRED. one explicitly supplies Introduction; two occurs without chapter, violating Required Attribute. |
| invalid/P60/ibm60i02.xml | 443 | `b97e39541df86a9492bf34816b889dd597549f630f6d860540f6e0a19adb8cb9` | #FIXED "Introduction" is legal [60]; explicit one chapter="JavaBeans" differs. The existing primary FixedAttr violation pin is retained unchanged. |
| invalid/P60/ibm60i03.xml | 363 | `23c7e6bc1614980330c57860d676dcbf51eb4d389c801f87cdc7f234ea432cb3` | Quoted "c" is legal AttValue and [60], but is not among (a\|b), violating Attribute Default Value Syntactically Correct even though attr is never instantiated. |
| invalid/P60/ibm60i04.xml | 346 | `45438c75b91b46f1b6c5de8f36cd8859b2fc453bf3390df41664adf5d8e57fc8` | Quoted "@#$" is legal AttValue and [60], but is not an Nmtoken, violating Attribute Default Value Syntactically Correct even though nametoken is never instantiated. |
| valid/P60/ibm60v01.xml | 567 | `04fcc32af58df40f0615b50f03dceb9203d540e150c01f2746cfb508959a74de` | Declarations cover #IMPLIED (one), #REQUIRED (two), #FIXED "JavaBeans" (three), and plain single-quoted 'defualt' (four, original spelling). Only one and three occur, with explicit Introduction and JavaBeans respectively. two/four are absent elements, not missing attributes on existing elements; no required-value use or default insertion is witnessed. |
| valid/P60/ibm60v02.xml | 477 | `c8f0eaa33995ef9e52d21e71189f11541f39b9689493bdc590488a517b5357e5` | Both #REQUIRED declarations are legal. Actual one chapter="Introduction" and two chapter="JavaApplets" supply the required attributes. |
| valid/P60/ibm60v03.xml | 435 | `4b96e5cc9ef82eece1fe5728b3eb7c05aaa86901588646ea231572c393804447` | #FIXED "Introduction" is legal; one explicitly supplies matching Introduction. This is explicit-value satisfaction, not default insertion. |
| valid/P60/ibm60v04.xml | 421 | `fc2336bc8651a9fabed3fc81a815bcb439f0453dba747bb6108178b63a348bab` | Defaults "a" for (a\|b) and "hello" for NMTOKEN satisfy [60] and the default-value VC. Neither attr nor nametoken occurs: declaration-only, no inserted-default witness. |

n06/n08 satisfy local [60]; trailing keywords violate enclosing [52],
not the completed DefaultDecl. n07 satisfies declaration [60] but violates
CleanAttrVals at instance entity use. i03/i04's quoted strings satisfy
AttValue/[60], not the declared type's default-value constraint; unused
declarations still incur that VC. v04 demonstrates only declaration defaults.

i02 retains its exact existing primary FixedAttr pin and gains only the [60]
lexical link. No duplicate case pin or replacement historical validating/repair
oracle is introduced. v01–v03 explicitly supply their observed attributes;
none demonstrates default insertion. In particular v01's original `defualt`
is not corrected and its two/four elements never occur.

All eight explicit OUTPUT members were inspected directly, independently of
the source grammar judgments:

| Historical OUTPUT under `xmlconf/ibm/` | Bytes | SHA-256 |
| --- | ---: | --- |
| invalid/P60/out/ibm60i01.xml | 249 | `3a6080e937fab9fa05cec710464ae821fd9909a95ea94a60ffecbb8413e78d99` |
| invalid/P60/out/ibm60i02.xml | 269 | `6c3ac9b82efaeb2ac21c9b058e2d2bb13e34251e594b84e004355c4f0be621c8` |
| invalid/P60/out/ibm60i03.xml | 142 | `d2ccfc8c95486aa35e3ba6c7080c26581c4f1fc003a6b7f7d737c26363115231` |
| invalid/P60/out/ibm60i04.xml | 142 | `d2ccfc8c95486aa35e3ba6c7080c26581c4f1fc003a6b7f7d737c26363115231` |
| valid/P60/out/ibm60v01.xml | 184 | `2e11d134d666eeccef1bc2dd2cbf066a5f87745cb871882c5178123673c45246` |
| valid/P60/out/ibm60v02.xml | 251 | `4e292e2872f757418a2eb46b6ab956c5ef26e17bed86605273d28169e776aab1` |
| valid/P60/out/ibm60v03.xml | 258 | `3635d8340173ba8a40e3a5218e548ef9298e6c3fba5a72a2054745f1b492dbe1` |
| valid/P60/out/ibm60v04.xml | 134 | `469bfd40cb177d53912d154722f9eac4eb47d8812506298bd71e98e96a8e48df` |

i01's OUTPUT still omits two's chapter; i02 retains JavaBeans rather than
repairing it to Introduction. i03/i04/v04 contain only the test root and text,
not instances of the default-bearing elements. v01 preserves explicit one/
three values, v02 preserves Introduction/JavaApplets, and v03 Introduction.
These are historical byte identities and static content observations, not
validating outcomes or output comparisons. Prior historical validation and
repair evidence is unchanged. No tests, SDK, harness or parser were run;
source authorship is not execution/readiness approval.

### xml:space originals: lexical syntax, optional reporting and validity

Two original pins use the shared archive SHA-256
`f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb`.
The separate dated REC file `xml.html` was verified as
`f58a4b9e1e5b8bac13fb55c4e5c7c8c5e2c176aa45ee68e2f1ab2498511927ec`.
All member paths below are relative to `xmlconf/`.

| ID | Original member | Bytes | SHA-256 | Historical OUTPUT | Required companions |
| --- | --- | ---: | --- | --- | --- |
| rmt-e2e-57 | eduni/errata-2e/E57.xml | 58 | `728295f82bdc949f0ecad8d59074bdb46e47e3cdcbe40fe65fdd14db9c31d8db` | null (absent) | [] |
| inv-required01 | sun/invalid/required01.xml | 122 | `073b94bdc2475d78efa1fcf208e948c754166247ea05ffad8bc4441bf9a0f8ee` | null (absent) | [] |

Full effective TEST attributes (including `testcases.dtd` defaults):

- `eduni/errata-2e/errata2e.xml`: `RECOMMENDATION="XML1.0-errata2e"`,
  `SECTIONS="E57"`, `URI="E57.xml"`, `ID="rmt-e2e-57"`, `TYPE="error"`,
  `ENTITIES="none"`, `NAMESPACE="yes"`.
- `sun/sun-invalid.xml`: `URI="invalid/required01.xml"`, `ID="inv-required01"`,
  `SECTIONS="3.1 2.10"`, `TYPE="invalid"`, `ENTITIES="none"`,
  `RECOMMENDATION="XML1.0"`, `NAMESPACE="yes"`.

Both add satisfied XML10-ed5 lexical [41] Attribute and [10] AttValue links.
E57's `xml:space="discard-all-but-the-first-three-spaces"` is legal attribute
syntax but an erroneous value under §2.10 (`sec-white-space`). The processor
MAY report it or recover by ignoring the attribute specification or reporting
the erroneous value to the application. Neither mandatory rejection nor a
named WFC/VC is invented for that prose requirement; TYPE remains `error`.

Sun's `xml:space='preserve'` uses a recognized value. Its internal subset
declares `root EMPTY` but no attributes, so the additional validation-only
VC `ValueType` link is constraint-violated: the attribute must be declared.
This is not a bad whitespace-policy value or a missing #REQUIRED attribute.
Nonvalidating acceptance does not prove validity. Raw E57 and section-only
citations remain non-exact; no section-derived named rule is added.

Neither catalog selects OUTPUT; opt-in historical-output binding emits null,
not an invented member. Empty companion sets permit original source binding
without implying resource retrieval. Existing pins/oracles are unchanged.
Static source authorship only: no tests, SDK, harness imports, parser execution,
validation or output comparison; independent review and coordinator verification
remain separate gates.

### Errata E34/E55: prose errors, not syntax verdicts

Two original members under `xmlconf/eduni/errata-2e/` are pinned in
`CURATED_NAMED` against the shared original.zip (SHA-256
`f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb`):

| ID | Member | SHA-256 |
| --- | --- | --- |
| rmt-e2e-34 | E34.xml | `17f5638ff6b2da0c01729b41e708f7fc98fc29034ecd31afa1336751a9a77312` |
| rmt-e2e-55 | E55.xml | `39d1a22f07a8cb4557b9687edcc71347f6aa1ad482bc2e11be2cd0c1d9ceed29` |

The effective attributes from `errata2e.xml` are exactly
`RECOMMENDATION="XML1.0-errata2e" SECTIONS="E34" URI="E34.xml"
ID="rmt-e2e-34" TYPE="error" ENTITIES="none" NAMESPACE="yes"`, with 55 substituted for 34 in the second
row. The last two attributes come from catalog DTD defaults. Neither row selects OUTPUT. Both explicitly require no companions;
archive-bound historical OUTPUT is null, not an invented file. Raw E34/E55
remain non-exact erratum citations. Original TYPE=error is not reclassified.

E34 declares unused bar `(foo|foo)` while the instance is only `<foo/>`.
The duplicate alternatives are legal [49] grammar, but ambiguous under the
normative [§3.2.1 compatibility requirement](https://www.w3.org/TR/2008/REC-xml-20081126/#sec-element-content).
This is neither the adjacent Group/PE Nesting MUST nor the interoperability
guidance on PE replacement text inside groups: there are no PEs. The explanatory
[Appendix E](https://www.w3.org/TR/2008/REC-xml-20081126/#determinism)
is non-normative. Under [error](https://www.w3.org/TR/2008/REC-xml-20081126/#dt-error),
detection/reporting and recovery are MAY, not mandatory fatal rejection.

E55 declares unused e with raw `an &unparsed; entity`. The reference MUST
be [bypassed (§4.4.7)](https://www.w3.org/TR/2008/REC-xml-20081126/#bypass),
retaining its spelling. Its actual forward target is the later
`unparsed SYSTEM "xyzzy" NDATA gif`, not e or gif. This is the
[§4.4.9 EntityValue error](https://www.w3.org/TR/2008/REC-xml-20081126/#error),
not an observed content-reference
[Parsed Entity WFC](https://www.w3.org/TR/2008/REC-xml-20081126/#textent):
`<foo/>` never expands e. The gif notation's
`SYSTEM "file:///usr/X11R6/bin/xv"` identifies a notation; neither this
literal nor `xyzzy` establishes retrieval or requires a fixture companion.

Both entries use `Expectation=related-prose-error` on the related production
([49] for E34, [9] for E55), not production-satisfied/violated. Their optional
`RecommendationLinks` carry dated XML10-ed5 anchors without inventing registry
rule kinds or exact catalog citations. These are relevance links only, with
**no syntax credit**, validation, parser, output-comparison or execution verdict.
The separate supplied REC was read and its SHA-256 matched
`f58a4b9e1e5b8bac13fb55c4e5c7c8c5e2c176aa45ee68e2f1ab2498511927ec`.
Existing pins, observations and unrelated link shapes are unchanged. Runtime
and independent review remain coordinator gates; no SDK, tests or imports ran.

### Sun uri01: system-identifier fragment prose error

`CURATED_NAMED['uri01']` pins `xmlconf/sun/not-wf/uri01.xml` (115 bytes,
SHA-256 `a697f85a643977285eba15cd4d886480f6d1709c2c2edc58484262bd2c7dfa36`)
in the primary shared ZIP
`/home/chase/Coding/CSharp/Personal/Libraries/System.Text.Xml/corpus/w3c-20130923/original.zip`.
The ZIP rehashes to the archive pin above. Its catalog member
`xmlconf/sun/sun-error.xml` is 276 bytes, SHA-256
`2113e1b64ac0124c6535adf94b704b87f52e3c866ae91ac7e7283c32a37e6b5b`.
The effective TEST attributes are exactly `URI="not-wf/uri01.xml" ID="uri01"
TYPE="error" SECTIONS="4.2.2 [75]" ENTITIES="none" RECOMMENDATION="XML1.0"
NAMESPACE="yes"`. The last three are authenticated `testcases.dtd` defaults,
verified with catalog DTD processing restricted to that archive member.
OUTPUT is absent: historical OUTPUT is null, and required companions are
explicitly empty. No file is invented from the system identifier.

The declaration is `<!ENTITY foo SYSTEM "foo#bar">`. The quoted string has
[11] SystemLiteral spelling, and `SYSTEM` plus whitespace plus that literal
has [75] ExternalID spelling. The fragment is instead an
[§4.2.2 prose error](https://www.w3.org/TR/2008/REC-xml-20081126/#dt-sysid),
not a failure of either production. Under
[error](https://www.w3.org/TR/2008/REC-xml-20081126/#dt-error), detection/reporting
and recovery are MAY, not mandatory fatal rejection. The external parsed general
entity foo is unused: the instance is only `<root/>`, with no `&foo;` reference.
There is no retrieval evidence or resolver permission, syntax pass/fail credit,
validity verdict, parser result, output comparison or execution claim.
Original TYPE=error is preserved. The sole production relevance link is [75]
with `Expectation=related-prose-error`; recommendation links also identify [11]
and the prose without adding rule kinds or exact-citation claims.

The separate supplied REC
`/var/tmp/stx-rule-registry-evidence-20261126T051046Z/xml.html` was read and
rehashes to `f58a4b9e1e5b8bac13fb55c4e5c7c8c5e2c176aa45ee68e2f1ab2498511927ec`.
No SDK, tests or tool imports ran. Independent review and coordinator verification
remain separate gates; existing pins and observations are unchanged.

### Errata-4e: external parsed entity BOM originals

`BOM_ENTITY_FIXTURES` pins nine original catalog IDs `invalid-bo-1`–`invalid-bo-9`,
not filenames. Each main URI is selected from `errata4e.xml`, and its sole
required companion from its SYSTEM literal, all under `xmlconf/eduni/errata-4e/`.
Main and companion hashes, companion lengths and exact effective TEST attributes
are retained in the source pins. In suffix order, main/companion pairs are:

1. `inclbom_be.xml` / `bom_be.xml`
2. `inclbom_le.xml` / `bom_le.xml`
3. `incl8bom.xml` / `8bom.xml`
4. `inclbombom_be.xml` / `bombom_be.xml`
5. `inclbombom_le.xml` / `bombom_le.xml`
6. `incl8bombom.xml` / `8bombom.xml`
7. `inclbomboom_be.xml` / `bomboom_be.xml`
8. `inclbomboom_le.xml` / `bomboom_le.xml`
9. `incl8bomboom.xml` / `8bomboom.xml`

Effective common attributes: NAMESPACE=yes, RECOMMENDATION=XML1.0-errata4e,
ENTITIES=general, SECTIONS=4.3.3, VERSION=1.0. TYPE is invalid for 1–6 and
error for 7–9. Only 1–3 select OUTPUT=inclbom_out.xml (20 bytes, SHA-256
`0fa5fa4ac5ee9bce3c9cfb796848b091c09a3967a24d1e0db0111e1b2086b970`);
only 4–6 select OUTPUT=inclbombom_out.xml (23 bytes, SHA-256
`f6462b5d0cb4507185cbdc1ab66756415f0a8107bafddd5fc6fc45cc2ec8dedb`).
Existing opt-in `--fixture-outputs` support therefore selects six OUTPUT
identities (two actual files) and three explicit nulls. No OUTPUT is inferred.

The supplied dated REC file
`/var/tmp/stx-rule-registry-evidence-20261126T051046Z/xml.html` was read and
rehashes to `f58a4b9e1e5b8bac13fb55c4e5c7c8c5e2c176aa45ee68e2f1ab2498511927ec`;
the primary ZIP matches the archive pin above.
[§4.3.3](https://www.w3.org/TR/2008/REC-xml-20081126/#charencoding)
consumes the initial signature. Cases 1–3 leave only `<f/>`; 4–6 leave
U+FEFF (allowed by [2]) then `<f/>`; 7–9 decode to U+FFFE (excluded by [2])
then `<f/>`. This conditional external-entity judgment applies only if read:
it is not decoder failure or a main-document [2] violation.

Separately, [39] Element Valid (`elementvalid`) is violated because root is
undeclared; f is likewise undeclared if included. This is validity, not local
[39] syntax failure or an assertion that every catalog TYPE means not-wf.
[§4.4.3](https://www.w3.org/TR/2008/REC-xml-20081126/#include-if-valid)
requires validating inclusion. Nonvalidating processors MAY include the replacement text;
if they do not, they MUST inform the application that they recognized, but did not read, the entity.
These pins grant no resolver permission, expansion observation, parser pass,
output comparison, validation execution or readiness credit. Existing oracles
and fixture-output binding logic are unchanged. No SDK, tests or imports ran.

### Sun invalid DTD and element originals

`SUN_ELEMENT_FIXTURES` adds nine primary named XML10-ed5 VC pins, not
production judgments. The original catalog IDs are **inv-dtd01–03 and
el01–06** (there is no `inv-` prefix on the latter six). All XML members below
are relative to `xmlconf/sun/invalid/` in the shared primary ZIP, rehashed as
`f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb`.

| Member | Bytes | SHA-256 | Primary VC / original-source evidence |
| --- | ---: | --- | --- |
| dtd01.xml | 142 | `ec108f2ffbfed89b97356b0c298fe5db9fdaf14188a5907a2fc506783ddb2c22` | `vc-MixedChildrenUnique`: unused y repeats x in (#PCDATA\|x\|x)*. |
| dtd02.xml | 122 | `5ea743343573592a4212bcaf03eb7b00680ff4ae6359e0a17cb96ba16fbbdef3` | `not-declared`: unused unparsed Brittannica names undeclared Encyclopaedia in NDATA. |
| dtd03.xml | 310 | `69abaece237af5fe7ccb8e66da3121184300f8afe9c66d7f7a3a128bd67340c4` | `elementvalid` clause 2: a,a,b lacks the third a required by (a,a,a,b). |
| el01.xml | 70 | `196c6091c5487c901eec5543ca078f387d818a59c4a68ccbb1d3977943d37379` | `elementvalid` clause 4: ANY root has undeclared child; child itself also lacks the required matching declaration. |
| el02.xml | 63 | `487df76534f0f6f284de08a9987a20de1e191efc19e3b9940fcce2acfac0e957` | `elementvalid` clause 1: EMPTY outer root contains a recursive root child. |
| el03.xml | 142 | `72827184fcd077b837283624fbb01a01ec691a6cc3e44aa1018a07aa205110c8` | `elementvalid` clause 3: declared exception is disallowed by root's (#PCDATA\|root)*. |
| el04.xml | 110 | `af04a6278f2c0e50bdcdaa0904c39d837ad651f968e6804a75d9a56308637510` | `EDUnique`: identical declarations of unused exception still duplicate its type. |
| el05.xml | 127 | `3326bfe8c7b7d6ef217c16bd48bf5f06b86967c3658b6d10405773f2951a6a4a` | `vc-MixedChildrenUnique`: root repeats repeat-till-done despite the empty instance. |
| el06.xml | 133 | `e6a79a3d3d487c6724065dfd04f44084e809ff4b8ae6d4954390988834c91ab5` | `elementvalid` clause 1: EMPTY root contains &amp;amp;, expanding to an ampersand character. |

Catalog `xmlconf/sun/sun-invalid.xml` is 15,563 bytes, SHA-256
`4aa482d6450add2c8fc9e8dbf7dae7e479894ca02e9c148540e518f4243ef132`.
Each effective TEST has URI `invalid/{stem}.xml`, its exact ID above,
TYPE=invalid, ENTITIES=none, RECOMMENDATION=XML1.0 and NAMESPACE=yes.
SECTIONS is 3.2.2 for dtd01/el05, 4.2.2 for dtd02, 3.2 for el04,
and 3 for dtd03/el01/el02/el03/el06. The last three common attributes
are defaults from `xmlconf/testcases.dtd` (SHA-256
`744e7883f048444f77a4b2490281a022c3e50106764d2353109bdfdd8847d2fd`).
No selected TEST has OUTPUT, OUTPUT3, VERSION or EDITION. All nine pins
have empty RequiredCompanions; no filename-derived companion is selected.
The dtd02 SYSTEM URL is an unused unparsed entity identifier, not a retrieval
requirement or the NOTATION attribute VC. el03's exception has its own
(#PCDATA) declaration and text, not an undeclared-element violation.

The separately supplied dated REC `xml.html` rehashed to
`f58a4b9e1e5b8bac13fb55c4e5c7c8c5e2c176aa45ee68e2f1ab2498511927ec`.
Normative anchors are [Element Valid §3](https://www.w3.org/TR/2008/REC-xml-20081126/#elementvalid),
[Unique Element Type Declaration §3.2](https://www.w3.org/TR/2008/REC-xml-20081126/#EDUnique),
[No Duplicate Types §3.2.2](https://www.w3.org/TR/2008/REC-xml-20081126/#vc-MixedChildrenUnique)
and [Notation Declared §4.2.2](https://www.w3.org/TR/2008/REC-xml-20081126/#not-declared).
Raw section citations remain section-only. These are static original-byte
relevance judgments, not repairs, parser diagnostics, execution, retrieval or
output comparisons. The fixed validating cohort and old oracles are unchanged.
No SDK, tests, harness or imports ran; review and verification remain separate.

### Remaining Sun invalid attribute originals

Exactly attr01, attr03–11 and attr13–16 add XML10-ed5 named VC pins;
prior attr02/12 are untouched. All members are under
`xmlconf/sun/invalid/` in the same primary ZIP pinned above. Each effective
TEST in `xmlconf/sun/sun-invalid.xml` has TYPE=invalid, ID equal to its
stem, URI=`invalid/{stem}.xml`, ENTITIES=none, RECOMMENDATION=XML1.0,
NAMESPACE=yes. SECTIONS is 3.3.1 for 01/03–07 and 3.3.2 for 08–11/13–16.
The last three common fields use the original catalog-DTD defaults.
No selected TEST has OUTPUT, OUTPUT3, VERSION or EDITION; every new pin
has `RequiredCompanions=[]`. Entity and notation SYSTEM identifiers do not
require retrieval for these judgments.

| Stem | Original SHA-256 | Primary VC |
| --- | --- | --- |
| attr01 | `fffcfeb316e9b7428d5dd9d423dd0fc10b59b886febef654d92f54e268a2e5a5` | entname |
| attr03 | `c8b7a272f49d216cef26ab8d066394530508c831df3c13035b0444def70a515c` | notatn |
| attr04 | `2be09acd47bdc995b608598a31aeefa48bc35f3dfb69bf26929ae12c4d60e89c` | notatn |
| attr05 | `f1c398731f7428fdd60636b2f5f8b6993d7213500e5d6ad70725d02558c0ec02` | nmtok |
| attr06 | `40511cc1ee887788513d038475ac79a447ea7f213585c4a5300c1695cbb3b7bc` | nmtok |
| attr07 | `432ecff2114394b512045a6774571d5de2102e495e45805393599be7e9339921` | enum |
| attr08 | `269599b1916389c969381219a35f14a398699188e55bef82ae8bd57cce41b8cc` | FixedAttr |
| attr09 | `17f8eb2052972ba812b965b24eabd71b9dfcb09a05051e817174085ea8fe47ca` | defattrvalid |
| attr10 | `61f7203ea5e996130317fde24b757cd1ac2f661019fb9e3e0926e9af6af12b8c` | defattrvalid |
| attr11 | `9a83f2a4324038e34b9f39ebab423b26a515eda9dffb1523f1a2438583e1f707` | defattrvalid |
| attr13 | `0566d4694734191e5a23833442f82585eb80251581ebb0a3e2d6e53bd5f64ba9` | defattrvalid |
| attr14 | `6216cdf8ab0a57abae7d082f312b24b7c9fe4f1c830562095d3070f2cadb503b` | defattrvalid |
| attr15 | `838a4504995d86d210d9b270af75c7d1ab9ab9c6b5d7d7ed5e0ae635c6e3942c` | defattrvalid |
| attr16 | `5466d1cf5315cad2fa0d2cf4bc61a44995be69617d3309d9309a7ae2d83c1bee` | defattrvalid |

All primary links are constraint-violated. attr01's food is undeclared.
attr03's candy is declared but unlisted; attr04's listed vegetable is
undeclared. Both also independently violate NoNotationEmpty, as does
attr15: their NOTATION attributes are declared on EMPTY element types.
attr05 contains @. attr06 actually declares singular NMTOKEN despite the
catalog/comment; its spaces and punctuation fail that type. attr07's money
is unlisted. attr08 violates a DTD #FIXED CDATA value for xmlns, not a
namespace constraint.

attr09/10 omit value, causing the malformed defaults to apply, and provide
an undeclared name attribute: additional idref and ValueType violations.
The sole actual ID is i-am-not-a-number. In 10 its matching reference is
valid but 42 is neither a Name nor resolved; in 09 the sole reference is 42.
attr11's unused 2orldbook default fails Name, while explicit brittannica
satisfies entname as a declared unparsed entity. worldbook is a different,
parsed entity. attr13/14 override bad defaults alpha/beta and
alpha beta $gamma with valid explicit token values: scoped nmtok satisfaction.

The dated REC [§3.3.2 defattrvalid](https://www.w3.org/TR/2008/REC-xml-20081126/#defattrvalid)
has a lexical-only limitation, but **explicitly requires enumerated defaults
(including NOTATION) to match a listed value**. Thus attr15/16's unused
encarta defaults violate defattrvalid even though encarta matches Name/Nmtoken.
Their explicit brittannica overrides satisfy notatn/enum respectively;
attr15's listed notations are both declared. No unused-default entname or
idref semantic violation is inferred from mere declaration. These are scoped
static judgments, not overall validity or diagnostic attribution.

The primary ZIP and dated REC hashes were rechecked against the pins above;
original XML and catalog bytes were inspected directly. Raw section citations
remain section-only. No resolver, validation, execution, tests, SDK, imports,
cohort expansion or old-oracle changes are included. Independent review and
coordinator verification remain separate gates.

### Sun optionality originals: finite child counts

Exactly 21 originals are pinned in `SUN_MODEL_FIXTURES`: invalid optional01–14
and optional20–25, plus valid optional. Paths below are relative to
`xmlconf/sun/`. Source is the shared primary `original.zip`
(SHA-256 `f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb`).
Catalogs: `sun-invalid.xml` (15563 bytes, SHA-256
`4aa482d6450add2c8fc9e8dbf7dae7e479894ca02e9c148540e518f4243ef132`)
and `sun-valid.xml` (6144 bytes, SHA-256
`b6cc3e8f8d074b866118fa8ec539f125730ae5a6c577c28ae653421e1f2ca819`).
Explicit TEST attributes: URI=`{category}/{ID}.xml`, ID as below,
TYPE=category, ENTITIES=`parameter`, SECTIONS=`3` for invalid,
`3 3.2.1 [47]` for valid. Effective catalog defaults remain
RECOMMENDATION=`XML1.0`, NAMESPACE=`yes`. OUTPUT is absent for all
20 invalid cases; only optional selects `valid/out/optional.xml`.

| ID | Bytes | SHA-256 | Clause 2 source judgment |
| --- | ---: | --- | --- |
| optional01 | 79 | `644110e8868b76a5cd44f8a77eec03ced8cd422c269d4d1a0a52837709c83eb4` | Element Valid clause 2: once (e) contains 0 e children, not the required one. |
| optional02 | 88 | `4d0912e441ac7a98b5525680435b46e5807e821227781380b6f517afc61e903f` | Element Valid clause 2: once (e) contains 2 e children, not the required one. |
| optional03 | 82 | `d34ab0cb84683988e772f7abfa821c92343654ed186c81033c487a9134cce934` | Element Valid clause 2: twice (e,e) contains 0 e children, not the required two. |
| optional04 | 94 | `1aefad66d1cf912e73dd819b8c8483470ddb514f948e6d15a530eebcd22ee310` | Element Valid clause 2: twice (e,e) contains 3 e children, not the required two. |
| optional05 | 102 | `2a4d170168907b86f895143c076e1689f78e831af29d5a1f4eec63919cbd13e1` | Element Valid clause 2: once-or-twice-a requires one or two e children but contains zero e children. |
| optional06 | 103 | `fac4d2fcaadd51060083c18049073901078b104187eef6c5acd908dc9aa006a2` | Element Valid clause 2: once-or-twice-b requires one or two e children but contains zero e children. |
| optional07 | 103 | `5b14c09650280d8b28d6929e62db0453ebfce3268d442d0f08ded53784936bee` | Element Valid clause 2: once-or-twice-c requires one or two e children but contains zero e children. |
| optional08 | 103 | `119eb98f6e4d1038c89ead657bd59aa7966b0cd24f90aa548f9a755de9cb51fd` | Element Valid clause 2: once-or-twice-d requires one or two e children but contains zero e children. |
| optional09 | 103 | `e491625df87bb0504dc549f988c65af65ab8157a3d94eaf540656479a2565e33` | Element Valid clause 2: once-or-twice-e requires one or two e children but contains zero e children. |
| optional10 | 115 | `f33873b3e749a18761d655628158c57d1d8e1c6ae53f8e7460d35c92290f31bd` | Element Valid clause 2: once-or-twice-a requires one or two e children but contains three e children. |
| optional11 | 116 | `0716908b74ade2399c58c5f8c623ccee84d5507e15fb474c731e9964b7f81d3a` | Element Valid clause 2: once-or-twice-b requires one or two e children but contains three e children. |
| optional12 | 116 | `777220921709d22e9446b0a57086d982acea0ebe60293d8abc27ac67c020bc0c` | Element Valid clause 2: once-or-twice-c requires one or two e children but contains three e children. |
| optional13 | 116 | `6e7b9aa47cbacf9e511dd95ce82655c6fe240cbbccde64fe3df37302713a0edd` | Element Valid clause 2: once-or-twice-d requires one or two e children but contains three e children. |
| optional14 | 116 | `5660bd228d737cfcd7936711dbcb5aa6649e38de9c39c98c63db7f73b43f71be` | Element Valid clause 2: once-or-twice-e requires one or two e children but contains three e children. |
| optional20 | 101 | `be358aef0fc8d0003d08b94975552b1b2f9f879bbe0c4903ced69288c7c84f7c` | Element Valid clause 2: once-or-twice-a requires one or two e children but contains zero e children. The catalog says one or more (sixth through tenth constructions), but the actual instance names once-or-twice, not once-or-more. |
| optional21 | 102 | `3242bf6efd4d81b484aace203b71ec5f3658326ab8a13242468b46d69edcac96` | Element Valid clause 2: once-or-twice-b requires one or two e children but contains zero e children. The catalog says one or more (sixth through tenth constructions), but the actual instance names once-or-twice, not once-or-more. |
| optional22 | 102 | `958468f866a048711f090024f34169655f1b2da97085e58a1ba7f4afa65a1979` | Element Valid clause 2: once-or-twice-c requires one or two e children but contains zero e children. The catalog says one or more (sixth through tenth constructions), but the actual instance names once-or-twice, not once-or-more. |
| optional23 | 102 | `7c19461d7e07fa12fdf089a720f980e9e151ed1aa76b3f168fa42c469d342dab` | Element Valid clause 2: once-or-twice-d requires one or two e children but contains zero e children. The catalog says one or more (sixth through tenth constructions), but the actual instance names once-or-twice, not once-or-more. |
| optional24 | 102 | `8cef6c260e36c21c68a096850e5f3cf94e20c7dcf94b746a78cd77530d2becff` | Element Valid clause 2: once-or-twice-e requires one or two e children but contains zero e children. The catalog says one or more (sixth through tenth constructions), but the actual instance names once-or-twice, not once-or-more. |
| optional25 | 118 | `dbcd706f6c31d13f656feb03132315f92e01c4a3caeaddf264063b017332955c` | Element Valid clause 2: once-or-twice-e requires one or two e children but contains zero e children and non-S text "No text allowed!". The catalog says one or more elements; the actual model allows only one or two e children. |
| optional | 1636 | `2d2a546e64b11b53c548c0b798d90d027c38a33b1f9938155f66b5ebe2cf55c8` | Element Valid clause 2, scoped to actual instances: once has one e; twice has two e; each once-or-twice-a through -e occurs with one and two e; each once-or-more-a through -e occurs with one, two, three and four e. These finite multiplicities match their models, not a validation result. |

All invalid originals use SYSTEM `"../valid/dtdtest.dtd"`; optional uses
SYSTEM `"dtdtest.dtd"`. Relative to their own members both resolve to the
same required archive member `xmlconf/sun/valid/dtdtest.dtd` (1305 bytes,
SHA-256 `dfd10011cb7ed9945fc5942d077b6822c34ddc3b74f9305cf469660be812e487`).
This is static archive path resolution, not an external lookup or resolver run.

The external subset declares root ANY, e EMPTY, once (e), twice (e,e).
Its parameter entities supply these children models inside element declarations:

| Suffix | once-or-twice | once-or-more |
| --- | --- | --- |
| a | (e,(e)?) | (e+) |
| b | ((e),e?) | (e,e*) |
| c | ((e),(e)?) | ((e)+) |
| d | (((e)),e?) | ((e),e*) |
| e | (e,(((e)))?) | (e,(e)*) |

Embedded PE references in these external-subset declarations are permitted;
the internal-subset WFC forbids PE references within markup declarations
there (only between declarations), not here. The DTD's “disallowed”
(e?,e) and once-or-twice-X sketches occur only in comments, not active
declarations. No determinism violation is inferred from those comments.
Root ANY does not waive descendant content models or declaration requirements.

The supplied REC snapshot
`/var/tmp/stx-rule-registry-evidence-20261126T051046Z/xml.html`,
SHA-256 `f58a4b9e1e5b8bac13fb55c4e5c7c8c5e2c176aa45ee68e2f1ab2498511927ec`,
§3.1 VC elementvalid clause 2 requires the child sequence to match the
children model, allowing S/comments/PIs between children. optional25 has
zero e children **and non-S text**, not merely an insufficient count.
optional20–24 actually name once-or-twice-a–e, despite the catalog's
“one or more” sixth–tenth construction descriptions. Catalog rationale is
not substituted for source content.

Only optional's selected historical OUTPUT is pinned here:
`xmlconf/sun/valid/out/optional.xml`, 1884 bytes, SHA-256
`183831e3a17bae129476990bdb2f1f4e2317eb806054a35fe4bbf68e57071d93`.
Its bytes contain expanded e end tags and literal newline character-reference
spellings; this is a historical byte observation, not output equality,
canonical form, validation or processing evidence. The finite valid-case
multiplicities above do not prove every allowed count. No validator,
resolver, SDK, tests, harness, imports, old oracles or execution claims change.

### Eight remaining Sun invalid originals (static only)

Directly inspected `xmlconf/sun/sun-invalid.xml` (15563 bytes, SHA-256
`4aa482d6450add2c8fc9e8dbf7dae7e479894ca02e9c148540e518f4243ef132`)
and the original members in the primary shared ZIP. Rehashed the archive:
1574648 bytes, `f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb`.
Separately rehashed the dated XML10-ed5 REC at
`/var/tmp/stx-rule-registry-evidence-20261126T051046Z/xml.html`:
`f58a4b9e1e5b8bac13fb55c4e5c7c8c5e2c176aa45ee68e2f1ab2498511927ec`.
These eight `CURATED_NAMED` entries add VC relevance only.

All have TYPE=invalid, RECOMMENDATION=XML1.0 and NAMESPACE=yes. The
last two are catalog-DTD defaults; ENTITIES defaults to none except the
explicit parameter on id01/id02/id03/root. ID, URI and SECTIONS are below;
URI is `invalid/{stem}.xml`, with stem equal to ID except inv-required00
and inv-required02 use required00 and required02. These are the complete
effective attributes. VERSION, EDITION, OUTPUT and OUTPUT3 are absent:
**no selected TEST has OUTPUT**, and OUTPUT is not defaulted.

| ID | SECTIONS | Bytes | Input SHA-256 | VC key |
|---|---|---:|---|---|
| id01 | 3.3.1 | 130 | `f17a090629afee960b55d91f7225f4ceaa66b328b390c55860709d957c6c453b` | id |
| id02 | 3.3.1 | 182 | `d344a499cff884668fbc4f69dad276e32b8b50b6da2d29d601d8e6b8ef14c2be` | id |
| id03 | 3.3.1 | 172 | `4de5453feda5bd339b3b564e605e36ed9425ae8f27cf7166c9a98eb4139b5637` | one-id-per-el |
| id06 | 3.3.1 | 196 | `669e35f1920c604cff6a0c2b46d2a4923d9009dc6936bc96ba0830abab2a09b5` | idref |
| inv-required00 | 3.3.2 | 149 | `9dfb59a4d2c10abc975497788ee1a9468af22ea8158d86babea147e68683f9bc` | RequiredAttr |
| inv-required02 | 3.1 2.12 | 116 | `dcade97dc188ba603681bba433335db7464124b5584bf8da70e5e34e5c3e791b` | ValueType |
| root | 2.8 | 178 | `2bd5ac9c630983a46eaafd60a796ed5719c8e78123e797d95f34c02db76d227c` | vc-roottype |
| empty | 2.4 2.7 [18] 3 | 336 | `c3a4e38bfd2d92f73692267f94f9ea6a0248e5ef75cba47676a73e05ad48051b` | elementvalid |

Only id01/id02/id03/root require `xmlconf/sun/valid/sa.dtd`, resolved
from the literal `../valid/sa.dtd`: 1062 bytes, SHA-256
`e7e377a4d1cc47387984267490f2402fef5519f455101efb99594ef6db3e2c20`.
The other four explicitly require no companions. Notation and unparsed-entity
system identifiers in that DTD do not authorize retrieval.

In REC §3.3.1, VC ID requires both Name spelling and uniqueness: id01's
42a fails spelling; id02's repeated a42 is a legal Name but duplicated.
id03 adds internal id2 to external id on the **unused** attributes type;
One ID per Element Type applies to declarations, not just instantiated types.
Both defaults are #IMPLIED, not ID Attribute Default violations. id06's
36d fails Name and there are no ID values at all; VC IDREF's lexical and
matching-ID requirements are distinct, not an invented WFC.

Required Attribute (§3.3.2) concerns missing req in required00. Attribute
Value Type (§3.1) concerns undeclared xml:lang in required02; `en` is not
an invalid language value, nor is the reserved xml prefix a namespace error.
Root Element Type (§2.8) concerns DOCTYPE attributes versus actual root.
The DTD does declare root. Its external default is on attributes, which is
not instantiated; standalone=yes and an external subset alone do not establish
VC Standalone Document Declaration failure.

For empty, preserve the actual 336-byte CRLF document, not a normalized
replacement fixture. §2.11 normalizes physical CRLF on input. Its four a
children satisfy `(a+)`; each a is an empty-element tag with no content.
Before the first a, `&empty;` expands to the literal empty replacement; between
the first and second a, `&space;` expands to one literal space. Neither entity
has character-reference replacement text. Between the second and third a is
`<![CDATA[]]>`; between the third and fourth is `<![CDATA[ ]]>`.
Neither CDATA section matches S, even with empty/whitespace content, under
Element Valid clause 2 (§3). These sections are physically in foo, not inside
an EMPTY a element, outside the document element, or in a DTD. Both satisfy
local CDATA-section syntax [18]; the catalog's [18] is not a production
violation. Optional physical whitespace between children does not remove
the CDATA markup's validity consequence.

All links are constraint-violated VC metadata (validation required), not
isolated diagnostic predictions. No parser, validator, resolver, SDK, tests,
harness or module import was run for this addition; no retrieval, validation,
historical-output comparison or execution credit is claimed. Existing pins,
observations and old oracles remain unchanged; review and gates belong to
the coordinator.

### XMLTEST not-wf-sa-081–084: original forbidden references (static only)

Four `CURATED_NAMED` pins use the original members under
`xmlconf/xmltest/not-wf/sa/` in the primary shared ZIP (1574648 bytes,
SHA-256 `f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb`).
Directly inspected `xmlconf/xmltest/xmltest.xml`: 80073 bytes, SHA-256
`f4b3f9b7a2200f53a35cf4995da12aa851e196fcd517d90d93ff00480ce89102`.
The dated REC `/var/tmp/stx-rule-registry-evidence-20261126T051046Z/xml.html`
rehashes to `f58a4b9e1e5b8bac13fb55c4e5c7c8c5e2c176aa45ee68e2f1ab2498511927ec`.

Complete effective attributes are TYPE=not-wf, ID=not-wf-sa-{suffix},
URI=not-wf/sa/{suffix}.xml, ENTITIES and SECTIONS below, plus catalog-DTD
defaults RECOMMENDATION=XML1.0 and NAMESPACE=yes. ENTITIES is explicit:
**general for 081/082, none for 083/084**, not inferred from declarations.
VERSION, EDITION, OUTPUT and OUTPUT3 are absent. Each pin has
`RequiredCompanions=[]`; absent OUTPUT means null historical output, not
an empty output file. No SYSTEM `nul` fetch is needed or authorized.

| Suffix | ENTITIES | SECTIONS | Bytes | Input SHA-256 | WFC links |
|---|---|---|---:|---|---|
| 081 | general | 3.1 | 68 | `21c36d3b7ad30dfe6ecd1fb32af0a4b3994e6c28b3545a0633fa10ef144f4f34` | NoExternalRefs |
| 082 | general | 3.1 | 116 | `c38676feb8bbe85fc3e24cb06de77492865a89c4c44180f345336ae88e0b6a0b` | NoExternalRefs |
| 083 | none | 4.2.2 [76] | 71 | `abd478cdf9f020caa49f4231bb6a11cd654cd66a2b87bda4022416cc71712051` | textent |
| 084 | none | 4.1 | 124 | `8af4abf2c8ef8dd803eb47a6861596955d72d91a710216f1ec371174259718df` | textent; NoExternalRefs |

081 declares parsed external e and references it in explicit a="&e;";
082 references the same parsed external declaration in a CDATA default,
with a omitted on doc. Both violate REC §3.1
[No External Entity References](https://www.w3.org/TR/2008/REC-xml-20081126/#NoExternalRefs).
083/084 instead declare unparsed e with `SYSTEM "nul" NDATA n`.
083's content reference and 084's CDATA default reference violate §4.1
[Parsed Entity](https://www.w3.org/TR/2008/REC-xml-20081126/#textent).
084 simultaneously violates NoExternalRefs: an unparsed external entity is
still external, and its reference is in an attribute default. 083 has no
attribute reference and earns no NoExternalRefs link. Undeclared notation n
is separately §4.2.2 VC Notation Declared (`not-declared`), not necessary
for either Parsed Entity WFC; the catalog's 083 rationale does not replace
the actual content evidence. No isolated-error or diagnostic-order prediction
is made.

Legacy eligibility and all observations remain unchanged, including 081's
policy exclusion. Static source relevance adds no execution, retrieval,
validation, diagnostic or output-comparison credit. No SDK, tests, harness
or target-module import was run; coordinator review and gates remain separate.

### Third-edition errata E05/E06/E12: original defaults and content

Twelve additional `CURATED_NAMED` pins bind XML10-ed5 relevance to original
`xmlconf/eduni/errata-3e/E{suffix}.xml` bytes. The shared primary ZIP rehash
matches `f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb`;
`errata3e.xml` is 2,923 bytes, SHA-256
`200d2a3321cd7addc090be7a8e8fca800fd95627bf1cc7b727f8a9c539544bb4`.
The dated REC `/var/tmp/stx-rule-registry-evidence-20261126T051046Z/xml.html`
rehashes to `f58a4b9e1e5b8bac13fb55c4e5c7c8c5e2c176aa45ee68e2f1ab2498511927ec`.

The code retains each exact input SHA-256 and effective catalog attributes:
`RECOMMENDATION=XML1.0-errata3e`, `SECTIONS=E05/E06/E12`,
`URI=E{suffix}.xml`, `ID=rmt-e3e-{suffix}`, and TYPE as below;
DTD defaults add `ENTITIES=none`, `NAMESPACE=yes`. VERSION, EDITION and OUTPUT
are absent. Each original is self-contained for the mapped rule, so
`RequiredCompanions=[]`; opt-in historical OUTPUT is null, not an empty file.
SYSTEM identifiers for unparsed entities/notations need no retrieval; E12's
forbidden external reference is established by its declaration, not its bytes.

| Suffix | TYPE | Named rule and original evidence |
|---|---|---|
| 05a | valid | `elementvalid` satisfied, clause 3: foo (#PCDATA\|foo)* contains text and CDATA, no children. |
| 05b | valid | `elementvalid` satisfied, clause 4: foo ANY contains text, CDATA, comment and PI, no children. |
| 06a/c | invalid | `defattrvalid` violated: unused IDREF/IDREFS default 34 fails Name/Names; explicit a=g0034 matches id=g0034. |
| 06b/d | invalid | Same VC: unused ENTITY/ENTITIES default 34 fails Name/Names; explicit a=ent names the declared unparsed entity with notation not. |
| 06e/f | invalid | Same VC: unused NMTOKEN/NMTOKENS default 34+ fails Nmtoken/Nmtokens; explicit a=34 is legal. |
| 06g | invalid | Same VC: unused NOTATION default not2 is declared and lexical but outside (not); explicit a=not is permitted, foo ANY contains junk. |
| 06h | invalid | Same VC: unused enumeration default four is lexical but outside (one\|two\|three); explicit a=one is permitted. |
| 06i | valid | Same VC satisfied: unused ref/ent defaults undef meet Name. Actual id=g0034, ref=g0034, ent=ent resolve correctly. No NOTATION attribute is tested. |
| 12 | not-wf | `NoExternalRefs` WFC violated: default `contains &ent; reference` names external parsed ent, despite explicit a="not defaulted". |

REC §3.3.2 explicitly includes enumeration membership in `defattrvalid`, even
for unused defaults; only non-syntactic target checks wait for actual defaulting
(06i). These are curated ed5 links, not authenticated historical erratum text
or exact raw rule citations: E05/E06/E12 qualification stays unchanged.
Existing E13 and all earlier IDs/oracles remain intact. No parser, tests, SDK,
harness or target-module import was run; source identities earn no execution,
retrieval, output-comparison or conformance credit.

Productions never imply WFC, VC or NSC evidence. No rule coverage, parser
correctness, recommendation completeness, XML certification or conformance
claim follows from this report. Independent review and coordinator verification
remain separate gates. Small unit tests cover parsing, historical qualification,
input guards and engine rejection; they do not authenticate a corpus run.
