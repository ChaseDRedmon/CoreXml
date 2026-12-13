# XCA and XCDR metadata over SOAP 1.2

[Issue #620](https://github.com/ChaseDRedmon/System.Text.Xml/issues/620) exercises synthetic
cross-community query, retrieval and delivery. [The contract fixtures](../../../../benchmarks/System.Text.Xml.Healthcare.Contracts/Tefca/XdsMetadataFixtures.cs)
describe fictional documents. The historical `CreateBenchmarkIti80Request`
workload keeps its original placeholder metadata and byte counts for performance
comparisons. `CreateIti80Request` computes metadata from its documents.
`Provide` accepts distinct byte arrays, keeps references to them and takes a
metadata snapshot. Callers must keep those bytes unchanged.

## Independent checks

The [captured HTTP entities](captures.json.gz) contain 96 request/reply pairs,
with content types and exact body bytes. Eight cases run on three CoreWCF
formatters, two runtimes and two configurations. [The offline verifier](verify.py)
uses a separate MIME parser, follows each `cid:` reference and reconstructs the
XML infoset before validating all 192 SOAP body children with libxml2.
It also checks WS-Addressing 1.0 actions, unique message IDs and reply
correlation. The verifier prints the size and digest of each exchange.
These are HTTP entity bytes. HTTP headers and transport framing are excluded.

- [ITI-38](https://profiles.ihe.net/ITI/TF/Volume2/ITI-38.html) uses
  [FindDocuments](https://profiles.ihe.net/ITI/TF/Volume2/ITI-18.html)
  with and without optional UTC DTM bounds. Both request Stable and On-Demand
  entries, approved status and LeafClass. Check service dates, patient and
  assigning authority, home, repository, pagination, returned classification
  and external identifier types, namespaced language attributes and document IDs.
- [ITI-39](https://profiles.ihe.net/ITI/TF/Volume2/ITI-39.html) retrieves an
  On-Demand document with persistence. Both directions use MTOM. Verify the
  8,001-byte attachment, both original identifiers, new repository and document
  identifiers and home community. A separate serializer test omits home in
  the generic [ITI-43](https://profiles.ihe.net/ITI/TF/Volume2/ITI-43.html)
  shape. The cross-community request always includes it.
- [ITI-80](https://www.ihe.net/uploadedFiles/Documents/ITI/IHE_ITI_Suppl_XCDR.pdf)
  follows the XCDR Rev. 1.6 trial implementation. The XDR header and request
  slot carry the same destination. The 4,137-byte and 8,001-byte XOP parts
  arrive in reverse order. Check [TF-3 metadata](https://profiles.ihe.net/ITI/TF/Volume3/ch-4.2.html)
  including submission identity, patient, author, recipient, coded properties,
  references, sizes and SHA-1 over original octets. SHA-1 serves only the
  prescribed metadata checksum. Synthetic OIDs encode an application-defined
  [UUIDv8](https://www.rfc-editor.org/rfc/rfc9562.html#section-5.8)
  as an [X.667 integer](https://www.itu.int/en/ITU-T/asn1/pages/uuid/uuids.aspx).
  They depend on the byte sequence and position, and on the ordered document
  IDs for the submission. The input arrays stay outside the serializer's remit.
- In addition to successful delivery, exercise a queued warning and
  `XDSUnavailableCommunity`. The remaining two cases change only the second
  document's size or hash in metadata. Each schema-valid request must produce
  `XDSRepositoryMetadataError`. IHE TF-3 section 4.2.4.1 requires
  empty error bodies. Validate this separately from the more permissive ebRS
  schema. Check code context, location, severity and response status. The
  generic serializer test separately preserves nonempty ebRS text. These checks cover selected
  [QTF 2.1](https://rce.sequoiaproject.org/wp-content/uploads/2025/12/QTF-2.1-Draft-12.04.25-clean1.pdf)
  requirements in QTF-814–821 and QTF-912.

[The IHE input revision](https://github.com/IHE/ITI-Info/tree/adeba8ef11df9b59cd1def7aece4538b6b17eadc)
supplies the XDS.b and ebRS 3.0 schemas and both XCA WSDL files. The verifier
reads actions and element names directly from the XCA WSDLs. The
[example XCDR WSDL](https://github.com/IHE/ITI-Info/blob/adeba8ef11df9b59cd1def7aece4538b6b17eadc/wsdl/XCDR.wsdl#L46-L60)
has a stray closing tag, duplicate message names and unresolved message
references. The ITI-80 oracle therefore takes its two body names and actions
from XCDR section 3.80.5 and Table 3.80.5-1. No third-party schema was patched.

### Limits

The typed DTOs preserve order within each collection. Serializing after
reading groups different registry object types by property. Arbitrary
interleaving, extension preservation and byte-for-byte forwarding are outside
this model. The page attributes preserve XML integer lexemes as strings and
are checked in the schema gate. The serializer alone does not validate
transaction rules. The service is a single-client loopback fixture. There
is no registry persistence, clinical CDA validation, consent evaluation,
authentication, network exchange or certification claim.

## Reproduce

Use Python 3 with lxml (tested with 6.2.1), Git and the stated runtimes. Run
from this directory. Schema download is a one-time setup. The verifier resolves
imports from the eight files in [the hash manifest](schemas.sha256) offline.

```bash
set -eu
run=$(mktemp -d)
src=$(git rev-parse --show-toplevel)
git clone --filter=blob:none --no-checkout https://github.com/IHE/ITI-Info.git "$run/ihe"
git -C "$run/ihe" sparse-checkout set --no-cone '/schema/IHE/XDS.b_DocumentRepository.xsd' '/schema/ebRS/' '/wsdl/XCARespondingGateway*.wsdl'
git -C "$run/ihe" checkout --detach adeba8ef11df9b59cd1def7aece4538b6b17eadc
curl -fsSL https://www.w3.org/2001/xml.xsd -o "$run/ihe/schema/ebRS/xml.xsd"
python3 -I -B verify.py "$run/ihe" > "$run/wire.csv"
echo "21ae091c877bea36366b132b2bc0a4b9d2edc1f7ebda9f7c4e2cc1e14e7f5b4a  $run/wire.csv" | sha256sum --check
for cfg in Release Debug; do
    STX_XDS_WIRE_DIR="$run/wire" dotnet test "$src/tests/System.Text.Xml.CoreWCF.Tests" \
        -c "$cfg" --filter 'FullyQualifiedName~XdsMetadataTests'
done
python3 -I -B verify.py "$run/ihe" "$run/wire" > "$run/fresh.csv"
```

Fresh captures have different ephemeral ports and correlation IDs. The
digest above applies only to the retained synthetic exchanges.
