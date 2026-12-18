# ITI-67 search followed by ITI-68 retrieval

A synthetic consumer uses the public [HTTP XML reader](Metadata.cs) with generated and reflection contracts. It sends a [Find Document References](https://profiles.ihe.net/ITI/MHD/ITI-67.html) search and selects the [Minimal DocumentReference](https://profiles.ihe.net/ITI/MHD/StructureDefinition-IHE.MHD.Minimal.DocumentReference.html) by master identifier and attachment media type. An ordinary [Retrieve Document](https://profiles.ihe.net/ITI/MHD/ITI-68.html) GET returns the selected bytes. These are pinned examples of MHD 4.2.5 (FHIR R4 4.0.1). No routing, URL trust policy or metadata selection was added to the serializer.

The single-page searchset follows [ITI Appendix Z.1](https://profiles.ihe.net/ITI/TF/Volume2/ch-Z.html#z.1). Check the search query, media type, self link, total, FHIR namespace and both entries, including full URLs, profile identifiers and attachment metadata, independently of binding. The [literal Bundle](metadata.xml) lists the CCD first. The emitted Bundle lists the PDF first. Tests require a specific loopback origin and route, with redirects and the proxy disabled. The selected representation is fixed here, although other ITI-68 peers may negotiate it. No document bytes travel inside the metadata.

## Evidence

The [manifest](manifest.json) pins paths, identifiers, sizes and SHA-256 **before** either GET. These test hashes are independent of FHIR Attachment.hash. [fixtures.py](fixtures.py) generates a binary-comment PDF checked with pdfinfo (606 bytes) and a byte-preservation variant of the [synthetic CCD](../CcdaValidation/ccd.xml) with non-ASCII title and CRLF (6,477 bytes). The modified CCD is used as an opaque document. The separate profile evidence for the original CCD does not validate this alteration.

Across Release/Debug and .NET 10.0.8/11.0.1, the [retained evidence](../../docs/evidence/p14/mhd/) covers **128** exchanges at `dabcd29`. Each NDJSON row records the search and retrieval addresses, Accept, status, representation and framing observations. The server withholds the body until the client sees headers. A 127-byte consumer block feeds an incremental SHA-256 hash. The 37-byte writes may coalesce.

* 64 complete responses with exact length, type and digest, half with Content-Length and half chunked.
* 32 interruptions after 41 bytes with an outstanding read, observed cancellation, disposal and peer disconnect.
* Eight empty Bundles with no retrieval. Eight unknown routes (404), eight unavailable documents (410) and eight unacceptable media requests (406) delivered zero bytes to the success sink.

### Profile validation

[Validator 7.0.10](https://github.com/hapifhir/org.hl7.fhir.core/releases/tag/7.0.10), Java 21, offline network namespace and local IHE package. The validator examined the original Bundle, both standalone resources and the exact 128 HTTP metadata documents. [131 outcomes](../../docs/evidence/p14/mhd/validation.json) had zero errors, 488 warnings, 488 informational findings and eight clean empty Bundles. Per DocumentReference the validator warns about the profile's `uniqueId` code against the base HL7 IdentifierType binding and the missing recommended narrative (dom-6). It reports the unavailable online MIME terminology lookup and draft status code system as information. [validate.py](validate.py) checks severity, code, message ID, location and multiplicity. Changes or errors fail the run. Offline package metadata lookups can log unreachable servers before using the pinned local versions. This is scoped evidence with unresolved warnings and no external terminology check.

### Loopback cost

The separate Release runs used a single sequential client and Kestrel in one process, workstation GC, four logical CPUs (2–5), on Linux x64 Ryzen 9 5900X. Each operation reads the literal two-result metadata, selects one document, performs a second GET with Content-Length and verifies the body hash. For timing only, the responder sends the preloaded representation immediately. The following medians use three trials with 512 warmups and 4,096 operations each (98,304 total). GC totals cover each group of three trials. Process-wide allocation includes both HTTP stacks. The measured costs are very close across binding modes. Small throughput differences in this loopback setup are inconclusive.

| Runtime | Document | Reflection B/op | Generated B/op | Reflection op/s | Generated op/s | Gen0/1/2 per mode |
|---|---|---:|---:|---:|---:|---:|
| 10.0.8 | CCD | 71,185 | 71,186 | 7,831 | 7,941 | 51/0/0 |
| 10.0.8 | PDF | 71,161 | 71,161 | 9,429 | 9,802 | 51/0/0 |
| 11.0.1 | CCD | 71,353 | 71,354 | 7,558 | 7,816 | 51/0/0 |
| 11.0.1 | PDF | 71,329 | 71,329 | 8,111 | 8,512 | 51/0/0 |

## Repeat

From this directory use Bash on Linux with Python 3, the repository SDK (`11.0.101` per `global.json`, building `net10.0` and `net11.0`), Java 21, iproute2, util-linux with user and network namespaces enabled, and Poppler. Keep the isolated package cache between runs. The initial online setup uses the published synthetic IHE example only. The archive and JAR digests below guard against a newer release replacing either file. [packages.sha256](packages.sha256) pins the exact dependency versions and their package manifest bytes.

```bash
set -euo pipefail
cache=$(mktemp -d)
jar="$cache/validator_cli.jar"
ig="$cache/ihe.iti.mhd.4.2.5.tgz"
home="$cache/java-home"
mkdir "$home"
curl -fLsS https://github.com/hapifhir/org.hl7.fhir.core/releases/download/7.0.10/validator_cli.jar -o "$jar"
curl -fLsS https://profiles.ihe.net/ITI/MHD/package.tgz -o "$ig"
echo "ffbde7e60e6a949a0bc6f73461732f06f47fad96e2df13bd95094c83e5143e37  $jar" | sha256sum --check
echo "3002a2593c8592567ba8971890ab23cff1547c5a6e7b106c3f47a115e1077e98  $ig" | sha256sum --check
tar -xOzf "$ig" package/examples/DocumentReference-ex-DocumentReferenceMinimal.json > "$cache/example.json"
java -Duser.home="$home" -XX:ActiveProcessorCount=2 -Xmx2g -jar "$jar" "$cache/example.json" \
    -version 4.0.1 -tx n/a -ig "$ig" -output "$cache/example-out.json"
```

Replay the retained inputs without a server or timing files. The script checks the archived rows, substitutes only the recorded origin into three templates and verifies the resulting document digests. Start each run in a new directory.

```bash
out=$(mktemp -d)
python3 -I -B replay.py "$out/replay"
unshare --user --map-current-user --net python3 -I -B validate.py "$jar" "$ig" "$home" \
    "$out/validation" "$out/replay"/{Release,Debug}-net{10,11}.0
cmp "$out/validation/inputs.json" ../../docs/evidence/p14/mhd/inputs.json
cmp "$out/validation/validation.json" ../../docs/evidence/p14/mhd/validation.json
```

For fresh measurements run the following after the integration regressions. The optional `--timings` argument reads the two local CSVs independently of the recorded exchange checks. Each fresh listener chooses a new port, so its metadata digests will differ.

```bash
out=$(mktemp -d)
python3 -I -B fixtures.py "$out/fixtures"
export DOTNET_TieredCompilation=1 DOTNET_TieredPGO=1 DOTNET_TC_QuickJit=1 DOTNET_TC_QuickJitForLoops=0 DOTNET_ReadyToRun=1
for cfg in Release Debug; do
    dotnet build -c "$cfg"
    for tfm in net10.0 net11.0; do
        unshare --user --map-root-user --net bash -ec 'ip link set lo up; exec "$@"' bash \
            dotnet "bin/$cfg/$tfm/MhdRetrieval.dll" "$out/fixtures" "$out/$cfg-$tfm"
    done
done
unshare --user --map-current-user --net python3 -I -B validate.py "$jar" "$ig" "$home" \
    "$out/validation" "$out"/{Release,Debug}-net{10,11}.0
export DOTNET_PROCESSOR_COUNT=4 DOTNET_gcServer=0
for tfm in net10.0 net11.0; do
    unshare --user --map-root-user --net bash -ec 'ip link set lo up; exec "$@"' bash \
        taskset -c 2-5 dotnet "bin/Release/$tfm/MhdRetrieval.dll" --measure "$out/fixtures" "$out/$tfm.csv"
done
python3 -I -B replay.py "$out/replay" --timings "$out"
```
