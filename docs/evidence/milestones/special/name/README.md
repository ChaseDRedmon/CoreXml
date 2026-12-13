# Empty HL7 name parts in a deferred callback

[Issue #668](https://github.com/ChaseDRedmon/System.Text.Xml/issues/668) surfaced
when we varied the test client's serializer separately from the CoreWCF
gateway. A stock reader accepted the request, and both System.Text.Xml
writers failed while sending back the echoed query. This happens before
the callback reaches the other gateway. The [deferred exchange](../../../p14/deferred/README.md)
uses the two HTTP exchanges described in
[ITI-55 section 3.55.6.2](https://profiles.ihe.net/ITI/TF/Volume2/ITI-55.html).

## Reproduction and cause

The [standalone program](CheckName.cs) serializes and reads a synthetic
`XcpdRequest` with the stock serializer. It then echoes that request in
a response and passes it to the reflection and generated writers. This
isolates the contract and writers from the SOAP hosts.

| Runtime | Stock reader at `42e0f4a` | Reflection and generated writers | After `13b6090` |
| --- | --- | --- | --- |
| 10.0.8 | [Null parts](before/10/output.txt) | [Reflection](errors/10-reflection.txt) and [generated](errors/10-generated.txt) failed | [Both passed](after/10/output.txt) |
| 11.0.1 | [Null parts](before/11/output.txt) | [Reflection](errors/11-reflection.txt) and [generated](errors/11-generated.txt) failed | [Both passed](after/11/output.txt) |

The supplied name has an attribute, `nullFlavor="UNK"`, and no child
nodes. Stock deserialization can set the mixed-content array to null,
overwriting the initial empty array. The converter iterates it.
The [property](../../../../../benchmarks/System.Text.Xml.Healthcare.Contracts/Tefca/XcpdValues.cs)
now accepts null in its setter and exposes the shared empty array on read.
The [nullable annotation](https://learn.microsoft.com/en-us/dotnet/csharp/language-reference/attributes/nullable-analysis#preconditions-allownull-and-disallownull)
documents that asymmetry. This affects the synthetic model only.
The serializer, CoreWCF adapter and all other files under `src` have the
same Git tree as `42e0f4a`.

The [old setter](before/storage.txt) stored its argument directly.
The [new one](after/storage.txt) branches straight to the same field
store for a non-null input. With a null input it calls
`Array.Empty<object>()`. The constructor already used that shared empty
array. Neither method creates an array for each empty name. Both runtime
directories carried the same contracts DLL in each comparison.

The [tests](../../../../../tests/System.Text.Xml.CoreWCF.Tests/XcpdContractTests.cs)
check the echoed request, the unknown name, a name with only `use`,
the order and qualifiers of populated names, and rejection of an unsupported
component. They run on both target frameworks and both writer modes.

## Checking the result

The [controlled comparison](../README.md#what-changed-when-the-deferred-client-and-gateway-varied-independently)
repeats all nine client and gateway combinations on both runtimes.
Its driver requires two different replies in reverse order and validates
the correlation of both acknowledgements. All 54 ordinary and 18 diagnostic
processes completed. We excluded the partial measurements from the
attempt that exposed the failure.

To replay the standalone program on Linux, first follow the
[service instructions](../../method.md#separating-the-deferred-client-and-service).
In the same scratch directory run the following commands. They invoke
the pinned SDK compiler against the two runtime installations and the
already-built libraries. The script checks for exit status 1 on the
original run and 0 with the corrected model.

```bash
bash "$proof/special/name/check-name.sh" before-name healthcare-current/deferred/data/build/bin/Sequence 1
bash "$proof/special/name/check-name.sh" after-name deferred-control/ordinary/run 0
```

The [original receipt](before/receipt) uses the [earlier control driver’s assemblies](before/assemblies.json). Rebuilding into another path can change file hashes. Compare
the two program outputs and the checked XML attributes. The archive
keeps assembly digests and [the four original traces](errors/proof).
The two runtime versions produced identical exception text within each mode.

To inspect the same two method bodies using ILSpy command line 9.1.0.7988,
run the [storage check](storage.sh) on each of the directories just created.

```bash
bash "$proof/special/name/storage.sh" before-name
bash "$proof/special/name/storage.sh" after-name
```

## Verification of the correction

The first run was interrupted by a termination signal during the main
Debug test command. We kept the partial reports separate. We verified
the original revision, SDK, corpus, completed Release reports and wire
samples before reusing the two restores and both Release test results.
We repeated the interrupted Debug command in a fresh results directory.
The totals below count each completed command once.

* [34 test reports](gates/tests.csv) cover both solutions in Release and
  Debug. All 41,002 executions passed. We compared test names and
  multiplicities against #666 locally. The [16 added executions](gates/added.csv)
  are the only changes across those reports.
* [Commands and log hashes](gates/checks.csv) include the four solution
  builds, two .NET 11 driver builds, 14 serializer checks, HTTP checks,
  and validation of 660 captured files. These comprise 504 XCPD and XUA
  SOAP XML files including the deferred ITI-55 tests, 96 JSON records holding
  the requests and replies for metadata exchanges, and 60 directory XML files.
  The builds reported zero warnings and errors. All [56 output checks](gates/copies.csv)
  matched the corresponding dependency. The directory validation
  produced the same [HL7 findings](../../../p15/directory/issues.csv)
  as before, with 3,804 warnings, 2,748 informational messages and no errors.
* The [verification script](verify.py) checks the source and patch
  identity, failure and success records, per-project test counts,
  commands and [local manifests](gates/manifests.csv). Refer to the
  [integration checks](../../verification/README.md) for the scope of
  external validation. These checks cover selected messages only.
