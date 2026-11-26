# Bounded managed controls (#151)

Standalone .NET 10 CLI; references Core directly, not the solution, COM, or a
Windows runtime. No inline/XDR/native activation route. Five input names and
SHA-256 pins are fixed in `Program.cs`. Authentication of all five precedes XML
processing. Fixtures are the literal XML blocks in `docs/MSXML-INTEROP.md`,
UTF-8 without BOM, LF including the terminal newline.

From the repository root, after coordinator authorization of the SDK gate:

```sh
dotnet run --project tools/MsxmlInterop/managed/MsxmlManagedControls.csproj -c Release -- tools/MsxmlInterop/fixtures /tmp/msxml-managed-unique.json bdbf284bf2b1bca6fa09472111e849d53724ce42
```

Use a new report pathname each time. Exit 0 means the fixed managed expectations
matched and required metadata was available, 1 means a control/authentication or
metadata failure, 2 means invalid arguments or
report failure. Reports use create-new semantics and a 128 KiB serialized cap.
Diagnostics have a 32-event cap and 512-character message cap; reports may contain
local runtime diagnostic information and should be retained privately.
Unexpected control failures append a row with fixture, route, stage, UTC start/end,
and separate exception type/bounded message before aborting further controls.
Metadata components have explicit availability wrappers; read failures append
metadata error rows, force `passed=false` and exit 1, and still attempt the report.
No missing assembly identity, version, location or unreadable file is a pass.

The executable itself is the finite runnable check: three grammar/order/text
controls; good XSD compilation; three actual EOF-consuming schema validations;
bad-schema add/compile stage, diagnostics and cache snapshots; a fresh good set
and revalidation; and three actual reflection typed deserializations. Both normal
and reversed instances bind A1/2; the zero instance binds A1/0. These are binding
expectations, not XSD validity. Unexpected outcomes fail closed. No existing
serializer tests or policies are changed. The failed schema set is never reused
for instance validation and atomicity is not assumed.

Managed readers prohibit DTDs and have null resolvers, finite character/entity
caps and an explicit harness depth check. Schema locations/inline discovery are
not enabled; the schema-set resolver is null. Typed deserialization uses Core's
finite secure options. Inputs are capped before parsing and pinned before use.
This is not a hostile-resource benchmark: no five-second deadline or 128 MiB
process cap is enforced here. An authorized outer harness must enforce and record
those separately before making such claims.

Reports identify runtime, OS/process architecture, loaded assemblies and their
file hashes. The supplied revision is an assertion, not an independently verified
Git/source-to-binary link. Compile-symbol configuration is not SDK/MSBuild
attestation. Hashes establish file consistency, not provenance. No Windows/MSXML,
source-generated, trimmed/AOT, compatibility or certification result is implied.
Source authorship does not establish execution readiness or successful execution.

Failure checks for the coordinator-authorized SDK gate: run with an empty fixture
directory and a fresh report path; require exit 1, `passed=false`, and an
`authentication` error row naming `order.xsd` with stage, UTC start/end, type and
message (at most 512 characters). Run the unchanged pinned fixtures separately
and require all grammar, XSD and binding controls, including the expected
bad-schema rejection. Metadata-failure execution requires an isolated authorized
fault-injection harness for runtime/assembly reads; require availability false,
a metadata error row, exit 1 and `passed=false`. These checks have not been run
as part of source authorship.
