# CoreWCF text encoders over Kestrel

The [test host](../../../../tests/System.Text.Xml.CoreWCF.Tests/SoapLayoutHost.cs) exchanges one
bare, non-ASCII document over loopback HTTP. It exposes the same service via the stock XML
formatter, reflection and a generated context. The [test](../../../../tests/System.Text.Xml.CoreWCF.Tests/SoapLayoutTests.cs)
also covers the supported layout boundaries. The four Release and Debug test runs on .NET 10.0.8
and 11.0.1 passed 183 cases each, including all 54 exchanges per run. Each configuration
also built separately. The [package guide](../../../../src/System.Text.Xml.CoreWCF/README.md)
lists the supported combinations.

## Measurements

Each column pair below gives process-wide managed bytes per request and microseconds per
round trip, rounded from the median of three intervals. These rows use SOAP 1.2 with
WS-Addressing 1.0. [All 108 cases](summary.csv) include the range, request and reply
body sizes and the sum of collection counts during measured intervals.

| Runtime | Formatter | UTF-8 B / µs | UTF-16LE B / µs | UTF-16BE B / µs |
| --- | --- | ---: | ---: | ---: |
| 10.0.8 | Stock | 20,556 / 160.3 | 25,752 / 163.0 | 25,750 / 158.3 |
| 10.0.8 | Reflection | 18,334 / 166.3 | 23,306 / 174.8 | 23,381 / 171.2 |
| 10.0.8 | Generated | 18,255 / 161.8 | 23,321 / 177.3 | 23,339 / 163.2 |
| 11.0.1 | Stock | 20,662 / 209.5 | 25,814 / 201.7 | 25,783 / 223.4 |
| 11.0.1 | Reflection | 18,343 / 203.7 | 23,372 / 223.4 | 23,373 / 233.5 |
| 11.0.1 | Generated | 18,373 / 202.2 | 23,520 / 203.9 | 23,445 / 250.7 |

Both adapter modes had lower median managed bytes than stock in all 18 configurations on
each runtime. Timings varied in both directions. The modes use different endpoint paths
in addressing headers and produce semantically equivalent replies of different sizes.
There is no before/after speed claim for the startup checks. These are small-message
measurements with a single outstanding request. They do not predict load or concurrency.

## Reproduction and checks

Use a clean worktree at `cd392ff92798e2dd2977c0fad60cd9cde61aaf66` with SDK 11.0.101,
both runtimes and four available logical CPUs. Run from this directory on Linux. The
runner creates the output directory, builds into it, compares the project artifacts
against the copies in the probe and hashes the assemblies. The processes print hashes
of the loaded binaries. The last command verifies the recorded samples offline.

```sh
bash run.sh /path/to/checkout /path/to/new-run 2-5
python3 -I -B summary.py /path/to/new-run
python3 -I -B summary.py measured | cmp - summary.csv
```

The [runner](run.sh) pins CPU affinity, workstation GC, tiering and PGO. A fresh Kestrel
host runs each combination of SOAP version, addressing (0, 10 or 2004) and code page
(65001, 1200 or 1201). Each formatter runs a semantic check and 64 warmups. The
[probe](Probe/Program.cs) rotates the order across three intervals of 128 exchanges,
then repeats semantic checks. These include byte order, envelope and body names,
values and addressed reply correlation. Each timed call checks success and body lengths.
The 41,472 measured requests include request construction, HTTP, dispatch and reading
response bytes. `GC.GetTotalAllocatedBytes(true)` includes both client and server and
any background work. Collection counts can cross interval boundaries. No forced GC.
The samples are supplemental to the full README pipeline workloads.
