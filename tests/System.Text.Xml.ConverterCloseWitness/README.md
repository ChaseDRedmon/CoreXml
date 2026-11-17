# Converter Close regression witness (#17)

This executable tests a **selected, already built** `System.Text.Xml.dll`; it deliberately has no
project reference or analyzer dependency. It is not a package, trim/AOT or parser-adoption test.
It uses .NET runtime **10.0.8**, with roll-forward disabled, and records the loaded DLL hash,
MVID and informational version, plus the native XML assembly's hash/version. The required argument
checks the selected bytes, not their publisher
or authenticated source-to-binary provenance. Use trusted, stable local DLLs and source checkouts.

After building the desired runtime from its recorded commit, run from the repository root. Supply
absolute paths, a fresh object directory and a fresh binary directory **for each selected DLL**:

```sh
rtk dotnet build tests/System.Text.Xml.ConverterCloseWitness -c Release \
  -p:StxCoreDll=/absolute/selected/System.Text.Xml.dll \
  -p:BaseIntermediateOutputPath=/absolute/fresh/witness-obj/ \
  -p:OutputPath=/absolute/fresh/witness-bin/
rtk dotnet /absolute/fresh/witness-bin/System.Text.Xml.ConverterCloseWitness.dll \
  <selected-System.Text.Xml.dll-SHA256>
```

Use `stx-workflow capture` with fresh labels and bounded timeouts to retain stdout, stderr and exit
status. No program result file is overwritten: JSON goes to stdout. Exit **0** means all secure
expectations and controls passed; **3** means an observed contract failure; **2** means a missing or
mismatched required DLL hash. A vulnerable historical build remains a **failed security check**, not
an intended-negative pass. Do not automatically retry or reinterpret its nonzero receipt.

The exact case registers `XmlConverter<int>.Read` calling `reader.Close()` then returning42, and
calls `Deserialize<int>("<Int32>", options)`. Cases also exercise byte-span/borrowed-stream roots,
valid close-and-drain, full consumption, underread, a caught original parser exception, a primary
callback exception and the built-in scalar path. Callback counts and borrowed stream ownership
are required, not just exception type. A separate parent-reader probe records public Error/EOF on
the closed subtree versus Error/None on the guarded parent and checks terminal reads perform no more
I/O. Native Close sets an internal Closed state, but public ReadState still forwards parent Error.
Unexpected parent-probe exceptions are failed results with diagnostics, not silent passes or lost JSON.

The current unit suite's `ConverterTerminalFailureTests` supplies the broader context/manual
metadata, sibling/collection, malformed-tail, quota/external-denial and error-identity matrix.
Its internal loop vectors are **one xUnit test identity**. Neither witness nor suite prevalidates
arbitrary converter code, promises rollback, or certifies all XML parsing behavior.
