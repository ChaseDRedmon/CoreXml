# Matrix engine identity (#147)

Coordinator integration (not wired by this change): add
`EngineIdentity = MatrixEngineIdentity.Capture(engine)` to the EditionMatrix
report object. The result is JSON-serializable. Null means inventory only;
unknown engine names throw rather than acquiring a production identity.

`BuildAssertion` reads SDK-generated AssemblyMetadata for SourceRevisionId and
NETCoreSdkVersion from the tool assembly. The MSBuild target runs after SDK
source-control initialization. Empty/missing values become `unavailable`.
InformationalVersion is recorded verbatim, never parsed into an authenticated
commit. Properties can be overridden; neither metadata nor a commit-shaped
value proves a clean tree or matching source/binary. No runtime git, SDK command,
environment discovery, directory search or network request is performed.

Components follow the actual EditionMatrix branches:

- production: System.Text.Xml secure wrapper assembly plus System.Xml parser;
- experimental: public Utf8XmlReader assembly (not the decoded candidate);
- decoded: CandidateXmlReader assembly plus System.Xml support assembly (not a
  claim that the production parser evaluated the document).

Each component and the tool report loaded assembly name, assembly/file/
informational versions and SHA-256 of its assembly-location file where available.
No paths are emitted. Hashing reads at most 128 MiB + one overflow-detection byte
per file with a 64 KiB buffer; oversized, inaccessible and bundled/no-location
files have explicit unavailable statuses and null hashes. There is no hard
wall-clock guarantee for filesystem reads. Hashes observe disk files, not a
verified mapping to the loaded image; replacement races and source custody need
external verification. `VerifiedSourceBinaryProvenance` is always false.
Runtime framework/version are runtime observations, not the build SDK version.

## Coordinator gate checks (not executed here)

After authorized compilation, serialize Capture(null), Capture("production"),
Capture("experimental") and Capture("decoded"); assert zero/two/one/two component
roles respectively and the false verification flag. Assert an unknown engine
throws. Compare available hashes with independently captured binaries and inspect
the generated AssemblyInfo for both metadata keys. Exercise missing metadata,
bundled/no-location, unreadable and oversized-file scenarios before making any
stronger availability claim. Preserve old report oracles. Build metadata alone
must never satisfy exact-source/binary provenance acceptance.
