# Remaining IHE and TEFCA interoperability work

[Issue #621](https://github.com/ChaseDRedmon/System.Text.Xml/issues/621)
distinguishes the [selected Directory and SOAP evidence](README.md) from
network coverage. This is an investigation list. Check the target network,
actor, revision and transactions with the deployment owner before claiming
support for a profile. Several dependencies use trial implementations.
The [RCE resource page](https://rce.sequoiaproject.org/tefca-and-rce-resources/)
links the [QTF 2.1 document](https://rce.sequoiaproject.org/wp-content/uploads/2025/12/QTF-2.1-Draft-12.04.25-clean1.pdf)
and [Facilitated FHIR 2.0 document](https://rce.sequoiaproject.org/wp-content/uploads/2026/02/SOP-Facilitated-FHIR-Implementation-2.0-Draft-508.pdf).
The linked filenames contain “Draft”. Confirm the governing publication and
effective dates before applying these requirements to a deployment.

## Reuse the existing exchanges

- **Audit events.** QTF Table 1 specifies ATNA content. Start with synthetic
  success, failure and no-match ITI-55 and ITI-38 exchanges. Map the event,
  active participants, source and participant objects to
  [ITI-20](https://profiles.ihe.net/ITI/TF/Volume2/ITI-20.html). Verify the
  selected audit schema, code systems, identity handling and timestamps with
  a separate receiver. Test missing participants, malformed codes and
  oversized messages. Keep patient data and tokens out of logs. Decide on
  transport, authentication and audit repository behavior separately.
- **Addressing and faults.** [The application replies](../metadata/README.md)
  carry registry errors. [Request quotas](https://github.com/ChaseDRedmon/System.Text.Xml/pull/641)
  and [typed faults](https://github.com/ChaseDRedmon/System.Text.Xml/pull/642)
  cover different layers. For each chosen WSDL, capture malformed bodies,
  unsupported actions and valid application failures. Verify the status,
  [SOAP 1.2 Code, Subcode, Reason and Detail](https://www.w3.org/TR/soap12-part1/#soapfault),
  [addressing fault action and relationships](https://www.w3.org/TR/ws-addr-soap/),
  and required headers under [Appendix V](https://profiles.ihe.net/ITI/TF/Volume2/ch-V.html).
  Distinguish addressing faults from application replies and contract faults.
  Test both stock and generated dispatch against an independent client.
- **XDS.b actors.** [Registry Stored Query](https://profiles.ihe.net/ITI/TF/Volume2/ITI-18.html)
  shares query semantics with [ITI-38](https://github.com/ChaseDRedmon/System.Text.Xml/pull/602).
  [ITI-41](https://profiles.ihe.net/ITI/TF/Volume2/ITI-41.html) and
  [ITI-43](https://profiles.ihe.net/ITI/TF/Volume2/ITI-43.html) have
  [MTOM](https://github.com/ChaseDRedmon/System.Text.Xml/pull/610),
  [streaming](https://github.com/ChaseDRedmon/System.Text.Xml/pull/623)
  and [binary binding](https://github.com/ChaseDRedmon/System.Text.Xml/pull/630)
  evidence. Reconcile each actor's request and reply action against its own
  WSDL before sharing constants. Round-trip a submission, stored query and
  retrieval with independent ID, size, hash and MIME checks. Reject a bad
  reference and verify a partial failure. XCA/XCDR actions cannot stand in
  for XDS.b actions.

## Choose the next actor and oracle

- **Patient location.** [ITI-56](https://profiles.ihe.net/ITI/TF/Volume2/ITI-56.html)
  is a trial implementation under the XCPD Health Data Location and Revoke
  supplement. Confirm the option and version. Reuse the
  [ITI-55 synchronous](https://github.com/ChaseDRedmon/System.Text.Xml/pull/632)
  and [deferred](https://github.com/ChaseDRedmon/System.Text.Xml/pull/633)
  transport harness. Validate both directions against the selected WSDL and
  HL7 schemas, including no location, multiple communities and unknown IDs.
- **Patient identity.** [ITI-47](https://profiles.ihe.net/ITI/TF/Volume2/ITI-47.html)
  is PDQv3. PIXv3 uses [ITI-44](https://profiles.ihe.net/ITI/TF/Volume2/ITI-44.html),
  [ITI-45](https://profiles.ihe.net/ITI/TF/Volume2/ITI-45.html) and
  [ITI-46](https://profiles.ihe.net/ITI/TF/Volume2/ITI-46.html). Choose query,
  feed and notification actors independently. Exercise assigning authorities,
  multiple identifiers, no-match and error acknowledgements against the
  correct V3 wrappers. Require the result identifiers and action URIs from an
  independent oracle.
- **Cross Gateway Fetch.** [ITI-63](https://profiles.ihe.net/ITI/TF/Volume2/ITI-63.html)
  refers to the XCF trial implementation. Pin the supplement and selected
  WSDL before choosing message and attachment types. Check community
  routing, request-to-document correlation, missing data and failure cases.
  Remeasure buffering and first-byte latency with a real streaming receiver.
- **Facilitated FHIR.** Test a synthetic chain from Directory endpoint
  discovery through discovery metadata, authorization and retrieval with
  an independent sandbox. Decide the supported actor and applicable SOP
  versions first. Exercise a denied scope, expired credential and wrong
  audience without persisting tokens. The [MHD retrieval fixtures](https://github.com/ChaseDRedmon/System.Text.Xml/pull/626)
  and [XML/JSON conversion](https://github.com/ChaseDRedmon/System.Text.Xml/pull/629)
  can validate content and streaming separately. Neither proves network
  identity or authorization.

For every workload keep synthetic source messages and raw captures, hashes,
positive and negative outcomes, both configuration and runtime identities,
requests per second, allocated bytes, collection counts, actual message sizes
and first-byte latency when observable. Run profile validation outside timed
regions.
