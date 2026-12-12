# Offline check for a synthetic US Realm CCD

This opt-in test tool checks one C-CDA R2.1 Continuity of Care Document, template
`2.16.840.1.113883.10.20.22.1.2` with extension `2015-08-01`. Its XML, typed model
and expectations were authored for this repository from the pinned HL7 schema and rules.
All identities, dates, measurements and narrative are fictional. No patient record or
third-party example was copied. The original fixture and tool follow the repository
license. The benchmark contracts, payloads and historical measurements are separate.

The six required sections cover allergies, medications, problems, results, social
history and vital signs. The first five explicitly say information is unavailable
(`NI`). Only the vital signs section contains entries. The R2.1-only organizer contains height
and weight observations with decimal physical quantities. Its author uses a
template ID without an extension. The patient has a day-precision birth date, a
missing marital status, an unknown ethnicity and a race recorded as asked but unknown.
Document and observation times retain seconds and a UTC offset. Scope is limited to
this profile, plain narrative and synchronous UTF-8 I/O. The checks provide no
clinical certification or evidence about other document types.

## Prepare the external cache

Use the SHA-256 pins and commands in [validator.json](validator.json). The cache is
local, read-only during verification and outside the checkout. Keep these upstream
materials and derived reports private.

1. Save the [HL7 2025SEP release ZIP](https://github.com/HL7/CDA-ccda-2.1/releases/tag/2025SEP)
   under its original name and check the archive hash before extraction. Extract only
   the top-level `.sch` and `voc.xml` into the cache root. The [tagged source](https://github.com/HL7/CDA-ccda-2.1/tree/2362c8ebd977d49cefbf78e9409900355782eb82/validation)
   lacks the attribute marker in the release predicate for `a-1098-28042`.
2. The ZIP omits the schema. This profile selects the [20250108_SDTC CDA R2 extension schema](https://github.com/HL7/CDA-core-2.0/releases/tag/20250108_SDTC),
   the SDTC release preceding 2025SEP. Copy the seven pinned `schema/` paths
   from the recorded commit of `HL7/CDA-core-2.0`. Copy both `trunk/` paths from
   the [ISO Schematron XSLT 1.0 skeleton](https://github.com/Schematron/schematron/releases/tag/2020-10-01)
   commit in `Schematron/schematron`. Preserve relative paths.
3. Use Python 3.11+ and the pinned Linux [xmllint](https://gnome.pages.gitlab.gnome.org/libxml2/xmllint.html)
   and [xsltproc](https://gnome.pages.gitlab.gnome.org/libxslt/xsltproc.html) builds.
   The script checks executable hashes, linked versions, asset hashes and both
   compiled stylesheet hashes. For a different host, review and qualify the new pins
   before changing them. The Schematron uses only `document('voc.xml')` externally.
   The script temporarily links that file beside the compiled stylesheets in a fresh
   evidence directory and removes the temporary directory on exit.

Preserve the HL7 schema and MIT transform notices. The ZIP provides no blanket
redistribution permission. Review applicable terminology terms, including
[SNOMED CT](https://www.nlm.nih.gov/healthit/snomedct/snomed_licensing.html),
[UB-04](https://www.nubc.org/license), [CPT](https://www.ama-assn.org/practice-management/cpt/cpt-licensing-frequently-asked-questions-faqs)
and [LOINC](https://loinc.org/kb/license). The fixture uses LOINC identifiers.
LOINC is copyright © Regenstrief Institute, Inc. and the Logical Observation
Identifiers Names and Codes Committee. LOINC® is a registered United States trademark
of Regenstrief Institute, Inc.

## Run from the repository root

Use a host with networking disabled or an isolated network namespace. The tool
does no downloading. The `--nonet` option alone cannot establish network isolation
on libxml2 2.15. Set `CACHE` to the prepared cache and `EVIDENCE` to an existing
parent directory. Each run creates a new child and refuses reuse. On Linux with
unprivileged user namespaces, prefix both Python commands with
`unshare --user --map-current-user --net` for network isolation.

```sh
tool=tools/CcdaValidation
python3 -I -B "$tool/validate.py" --cache "$CACHE" --out "$EVIDENCE/input" --input-only

dotnet build "$tool/CcdaValidation.csproj" -c Release
for framework in net10.0 net11.0
do
  python3 -I -B "$tool/validate.py" --cache "$CACHE" --out "$EVIDENCE/$framework" \
    --serializer "$tool/bin/Release/$framework/CcdaValidation.dll"
done
```

The input-only run checks the independently authored file and controls. Each full
run repeats those checks **before** calling the serializer. The C# program reads a
fresh model per mode, verifies selected CLR values, and writes the original and
title-edited forms. Reflection and source-generated metadata use the same null and
unmapped-member policy. The generated route passes the typed root metadata and the
context's resolver for nested contracts. The namespaced `xsi:type` attribute
excludes this model from the generated fast writer.

## Acceptance

- Validate with CDA XSD first. Compile the release Schematron separately for
  `errors` and `warnings`. Require 217 and 215 active patterns, the expected fired
  rules, no failed required assertions and the exact [warning list](warnings.json)
  by ID, location and multiplicity. The header and CCD templates share rules, so
  repeated warnings are significant. Of the 34 warnings, nine describe missing
  use, state and country on the three addresses marked unknown. Others reflect
  omitted provider details, authentication, some patient demographics, recommended
  sections and observation authors. The five unavailable sections also trigger
  entry recommendations.
  Preserve each raw SVRL report and diagnostic.
- [fields.json](fields.json) uses CDA paths relative to ClinicalDocument. Each object
  gives the complete expected attribute set. A null entry requires the element to
  be absent. Resolve QName values against in-scope namespaces. Compare the full
  ordered tree to the pinned input, ignoring namespace prefix choices, attribute
  order and inter-element indentation. Only the root title may change for the edit.
- Removing typeId must fail XSD. Changing the document code must pass XSD and fail
  exactly `a-1198-17181`. Changing only the document offset must pass both external
  checks and fail the field comparison. Additional in-memory controls cover units,
  quantity precision, code systems, absence, nullFlavor, template extensions, date
  precision and QName resolution. The prefix-alias control exercises the semantic
  comparison separately because the release rule tests the literal `PQ`.
- Inspect `status`, `commands.jsonl`, per-document diagnostics, unchanged inputs,
  emitted XML and `sha256.json`. A failed run retains partial evidence and the first
  failing check. The schema, transformations and validation scripts stay outside
  the runtime packages.

## Observed results

Both .NET 10.0.8 and 11.0.1 passed in Debug and Release under an isolated network
namespace, with libxml2 2.15.4 and libxslt 1.1.45. All four serialized documents
per run passed the schema, required rules and field comparison. Each retained
the 34 warnings from the input. Reflection and generated output matched byte
for byte before the edit and again after changing the title. The schema rejected
the missing type ID. Changing the CCD code triggered exactly `a-1198-17181`.
The changed offset remained schema and rule valid and failed the field check.

[Receipts](../../docs/evidence/p14/ccd/receipts.json) include hashes and
diagnostics. Each document lists zero-based indices into the shared diagnostic
array in occurrence order. Repeated indices preserve repeated warnings.
The [Release command log](../../docs/evidence/p14/ccd/commands.json) shows
the .NET 11 run. `$PROJECT`, `$CACHE`, `$OUT` and `$COMPILED` replace local
checkout, input cache, evidence and temporary stylesheet directories.
The script reproduces full local reports including the licensed rule text.
