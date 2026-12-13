"""Rebuild the reader-facing tables from the scenario-specific measurements."""
import argparse
import csv
from pathlib import Path
from statistics import median

HERE = Path(__file__).resolve().parent
RUNTIMES = ("11.0.1", "10.0.8")
MODES = ("stock", "reflection", "generated")


def read(name, count):
    with (HERE / (name + ".csv")).open(newline="", encoding="utf-8-sig") as stream:
        rows = list(csv.DictReader(stream))
    assert len(rows) == count
    return rows


def select(rows, count, **keys):
    found = [r for r in rows if all(r[k] == str(value) for k, value in keys.items())]
    assert len(found) == count, keys
    return found


def number(rows, key, places=0):
    return f"{median(float(r[key]) for r in rows):,.{places}f}"


def pair(left, right, key, places=0):
    return f"{number(left, key, places)} → {number(right, key, places)}"


def table(lines, headers, rows):
    titles = headers.split("|")
    lines.append("| " + " | ".join(titles) + " |")
    lines.append("| --- |" + " ---: |" * (len(titles) - 1))
    for row in rows:
        assert len(row) == len(titles)
        lines.append("| " + " | ".join(str(x) for x in row) + " |")
    lines.append("")


def healthcare(lines):
    lines += [
        "## Healthcare SOAP services", "",
        "The two HTTP exchanges in a deferred ITI-55 discovery include a callback. "
        "The driver sends two discoveries per pair. The p95 below is for the **pair**. "
        "Bytes and rate are per discovery. All figures are medians of three trials, "
        "each in a fresh process with 256 warmup pairs and 512 measured pairs. "
        "Each revision completed 18,432 discoveries and 36,864 HTTP exchanges. "
        "The three modes rotate between trials. We ran the two revisions separately, "
        "so the timing differences also reflect changes in host conditions.", "",
        "Arrows run from [combined](health/deferred.csv) to [latest](health-current/deferred.csv). "
        "Stock is the built-in formatter. A deferred discovery includes extra work compared with "
        "a single synchronous request. Compare modes within a row group, keeping the "
        "message sequence fixed.", ""]
    rows = []
    for runtime in RUNTIMES:
        for mode in MODES:
            a, b = (select(read(s + "/deferred", 6), 1, runtime=runtime, mode=mode)
                    for s in ("health", "health-current"))
            rows.append([f"{runtime} {mode}", pair(a, b, "B_per_discovery"),
                         pair(a, b, "discoveries_per_s", 1), pair(a, b, "p95_pair_ms", 2)])
    table(lines, "Runtime and formatter|B/discovery|Discoveries/s|p95 pair ms", rows)
    lines += [
        "The synchronous studies use 1,024 requests per case in each of three trials. "
        "For each runtime the table summarizes the generated service. The bytes column "
        "is the median across scenario medians. Counts compare the latest generated "
        "result against the latest stock result for the same scenario. Each scenario "
        "has equal weight. Follow the links for each mode, latency and collection counts.", ""]
    rows = []
    for name, title, count in (("xcpd", "ITI-55", 4), ("xua", "XUA", 3), ("metadata", "Metadata", 8)):
        original, current = (read(s + "/" + name, count * 6) for s in ("health", "health-current"))
        scenario = list(original[0])[1]
        for runtime in RUNTIMES:
            start, end = (select(s, count, runtime=runtime, mode="generated") for s in (original, current))
            stock = select(current, count, runtime=runtime, mode="stock")
            assert len({r[scenario] for r in stock}) == count
            assert {r[scenario] for r in start} == {r[scenario] for r in end} == {r[scenario] for r in stock}
            comparisons = [(r, select(stock, 1, **{scenario: r[scenario]})[0]) for r in end]
            less = sum(float(a["B/op"]) < float(b["B/op"]) for a, b in comparisons)
            faster = sum(float(a["requests/s"]) > float(b["requests/s"]) for a, b in comparisons)
            rows.append([f"{runtime} {title} [combined](health/{name}.csv) · [latest](health-current/{name}.csv)",
                         pair(start, end, "B/op"), f"{less}/{count}", f"{faster}/{count}"])
    table(lines, "Workload|Managed B/request|Fewer bytes than stock|Faster than stock", rows)
    lines += [
        "The [MHD consumer](results/mhd.csv) makes a different pair of requests. "
        "It searches two document references, retrieves a synthetic C-CDA or PDF and "
        "checks the returned bytes. The counter includes client and server in the "
        "same process. For each trial we divide total bytes and elapsed time by the "
        "4,096 operations, excluding 512 warmups. The table gives medians across "
        "three trials. See the [fixture and validation steps](../../../../tools/MhdRetrieval/README.md).", ""]
    rows = []
    mhd = read("results/mhd", 24)
    for doc in ("ccd", "pdf"):
        for runtime in RUNTIMES:
            row = [f"{runtime} {doc.upper()}"]
            for mode in ("reflection", "generated"):
                group = select(mhd, 3, runtime=runtime, mode=mode, document=doc)
                assert all(r["operations"] == "4096" and r["warmups"] == "512" for r in group)
                per_op = median(float(r["allocated_bytes"]) / 4096 for r in group)
                time = median(float(r["elapsed_ms"]) * 1000 / 4096 for r in group)
                row.extend([f"{per_op:,.0f}", f"{time:,.1f}"])
            rows.append(row)
    table(lines, "Search and retrieve|Reflection B/op|µs/op|Generated B/op|µs/op", rows)


def documents(lines):
    lines += [
        "## SOAP documents and backpressure", "",
        "For these buffered calls, ITI-41 sends document data in the request. "
        "ITI-43 returns it in the response. Each arrow compares **text → MTOM** for the "
        "same generated contract. Entity size includes the XML or multipart envelope "
        "in the document direction. Process-wide allocation includes both endpoints. "
        "The [144 observations](results/documents.csv) include stock and reflection, "
        "with three trials for each combination and 9,216 requests in total.", ""]
    raw = read("results/documents", 144)
    assert sum(int(r["operations"]) for r in raw) == 9216
    rows = []
    for runtime in RUNTIMES:
        for size in (65536, 1048576):
            for tx, label, wire in (("iti41", "ITI-41", "request_bytes"), ("iti43", "ITI-43", "response_bytes")):
                a, b = (select(raw, 3, runtime=runtime, mode="generated", transaction=tx,
                               bytes=size, encoding=codec) for codec in ("text", "mtom"))
                rows.append([f"{runtime} {label}, {size // 1024:,} KiB", pair(a, b, wire),
                             pair(a, b, "allocated_B_op"), pair(a, b, "requests_sec", 1)])
    table(lines, "Generated service|Entity B|Managed B/op|Requests/s", rows)
    lines += [
        "The [slow-consumer study](results/stream.csv) separates the client and server. "
        "All 24 single-stream cases delivered a prefix before the source finished. "
        "All 12 large streamed cases passed the [memory and producer lead limits](../../p13/streaming/README.md). "
        "CoreWCF dispatches these SOAP 1.1 operations through its stream formatter. "
        "The outer formatter setting does not identify a binary serializer for these calls.", "",
        "The buffered SOAP 1.2 controls contained a byte array. They used XOP too, "
        "and still required the full document. The table shows the 64 MiB cases with "
        "the generated formatter selected. The server columns distinguish cumulative "
        "allocation from the change in live managed memory during a pause.", ""]
    stream = read("results/stream", 36)
    raw = [r for r in stream if r["shape"] != "document"]
    assert len(raw) == 24 and all(r["prefix_ack"] == "1" for r in raw)
    large = select(raw, 12, MiB=64)
    assert all(r["budget"] == "pass" and int(r["produced_after"]) < 64 * 1048576 for r in large)
    rows = []
    for shape, label in (("text", "Stream, text"), ("mtom", "Stream, XOP"), ("document", "Array, XOP")):
        for direction in ("upload", "download"):
            r = select(stream, 1, shape=shape, mode="generated", MiB=64, direction=direction)
            rows.append([label + " " + direction, number(r, "produced_after"),
                         number(r, "server_allocated"), number(r, "server_pause_live_delta")])
    table(lines, "Operation|Body B produced by end of pause|Server B allocated|Server live Δ B", rows)
    lines += ["The [64 formatter comparisons](results/interop.csv) also cover SOAP 1.1 "
              "and 1.2 in both launch orders. See the [original contract checks](../../p15/interop/README.md).", ""]

def deferred_controls(lines):
    data = read("deferred/summary", 18)
    costs = read("deferred/components", 18)
    lines += [
        "## What changed when the deferred client and gateway varied independently?", "",
        "The original driver changes **both ends**. In [the test client](../../../../tests/System.Text.Xml.CoreWCF.Tests/XcpdWire.cs), "
        "the stock serializer writes directly to a stream and reads acknowledgements through an XML reader. "
        "The two library modes first create an encoded array and copy it to a stream. "
        "To check each acknowledgement they call `XElement.ToString` and encode the result "
        "as a new UTF-8 byte array. Those conversions are choices made by the test client.", "",
        "We varied the gateway formatter and test client independently on `13b6090`, after [fixing the empty-name handoff](name/README.md). "
        "Each cell is the median process-wide B/discovery in three fresh launches. "
        "Read across a row to change only the service setting. Read down a column to "
        "change only the client setting. The two directions can change wire sizes "
        "and the work at the other end of the exchange. The [raw results](deferred/observations.jsonl) "
        "also include rate, p95 and GC counts.", ""]
    rows = []
    for runtime in RUNTIMES:
        for client in MODES:
            row = [f"{runtime} {client}"]
            for endpoint in MODES:
                group = select(data, 1, runtime=runtime, endpoint=endpoint, client=client)
                row.append(number(group, "B_per_discovery"))
            rows.append(row)
    table(lines, "Runtime and client|Stock service|Reflection service|Generated service", rows)

    def value(source, runtime, endpoint, client, field="B_per_discovery"):
        row, = select(source, 1, runtime=runtime, endpoint=endpoint, client=client)
        return float(row[field])

    rows = []
    for version in RUNTIMES:
        base = value(data, version, "stock", "stock")
        gateway = value(data, version, "generated", "stock")
        both = value(data, version, "generated", "generated")
        stock_service = value(data, version, "stock", "generated")
        rows.append([version, f"{gateway - base:+,.0f}", f"{both - gateway:+,.0f}", f"{both - base:+,.0f}",
                     f"{stock_service - base:+,.0f}", f"{both - stock_service:+,.0f}"])
    lines += [
        "**The allocation difference followed the client.** Both paths through the table below "
        "begin with stock at both ends and finish with source generation at both ends. "
        "The first two changes switch the service first. The last two switch the client first. "
        "Each change is the difference of the two cell medians in B/discovery, rounded after subtraction.", ""]
    table(lines, "Runtime|Service first|Then client|Total change|Client first|Then service", rows)
    lines += [
        "The gateway still affected throughput. With a stock client on .NET 11, the stock and "
        f"generated gateways handled {value(data, '11.0.1', 'stock', 'stock', 'discoveries_per_s'):,.1f} and "
        f"{value(data, '11.0.1', 'generated', 'stock', 'discoveries_per_s'):,.1f} discoveries/s respectively. "
        "These results describe the synthetic callback pair, including the in-process client. "
        "They cannot isolate server CPU time.", ""]

    lines += [
        "Separate [client measurements](deferred/components.csv) on the same workload "
        "count bytes allocated on the calling thread during the two synchronous body "
        "writes and two acknowledgement reads per discovery. The table below holds the "
        "gateway at generated. **Staging** includes the memory stream copy during writes "
        "and the string and UTF-8 conversions during reads. The array column includes "
        "all allocations inside both `SerializeToUtf8Bytes` calls. These costs are "
        "**already included** in the write and read totals. A zero means the test "
        "client did not use the measured step. Other work includes loading the XML tree, "
        "processing SOAP envelopes, running assertions and servicing two HTTP calls.", ""]
    rows = []
    for runtime in RUNTIMES:
        for client in MODES:
            group = select(costs, 1, runtime=runtime, endpoint="generated", client=client)
            row = [f"{runtime} {client}"] + [number(group, key) for key in
                   ("write", "read", "write_array", "write_copy", "read_staging", "request_bytes", "reply_bytes")]
            rows.append(row)
    table(lines, "Runtime and client|Writes B|Reads B|Array calls B|Write staging B|Read staging B|Request B|Reply B", rows)
    def client_cost(client, field):
        return value(costs, "11.0.1", "generated", client, field)

    write_extra = client_cost("generated", "write") - client_cost("stock", "write")
    read_extra = client_cost("generated", "read") - client_cost("stock", "read")
    lines += [
        "Against the same generated gateway on .NET 11, changing the test client from stock "
        f"to generated added {write_extra:,.0f} B in writes and {read_extra:,.0f} B in reads. "
        f"Creating a string and UTF-8 array for each acknowledgement accounted for {client_cost('generated', 'read_staging'):,.0f} B "
        f"across both reads. The two copies into a stream allocated {client_cost('generated', 'write_copy'):,.0f} B. "
        "These gross costs exceed the net difference because the stock client also allocates. "
        "The separate thread counters exclude other threads, so their deltas need not equal the process-wide change.", ""]

    lines += [
        "The [54 uninstrumented processes](deferred/summary.csv) and 18 diagnostic "
        "processes used the same assertion and correlation checks. The request and reply columns "
        "show total entity bytes per discovery. The process-wide allocation comparison and rates "
        "exclude the diagnostic probes. See the [method](../method.md#separating-the-deferred-client-and-service) "
        "for the independent settings and process order.", ""]

def character_sets(lines):
    raw = read("results/write", 224)
    other = [r for r in raw if r["charset"] != "utf-8"]
    utf8 = select(raw, 32, charset="utf-8")
    assert len(other) == 192
    saved = sum(float(r["saved_B_op"]) > 0 for r in other)
    flat = sum(float(r["saved_B_op"]) >= 0 for r in utf8)
    slower = sum(float(r["before_us_op"]) < float(r["after_us_op"]) for r in other)
    lines += [
        "## Character encoding and container pressure", "",
        "In the [HTTP write comparison](results/write.csv), "
        f"**{saved}/192** non-UTF-8 cases allocated less and **{slower}/192** took longer. "
        f"For UTF-8, **{flat}/32** cases allocated the same or less. "
        "The [tables for seven encodings](encodings.md) include UTF-8, UTF-16 with "
        "and without byte order marks, Windows-1252, Latin-1 and US-ASCII. "
        "The writer uses the 50- and 500-entry Directory from `b070f45` on both sides. "
        "All [before](results/write-base.csv) and [after](results/write-candidate.csv) "
        "byte counts and SHA-256 hashes match. The expanded Directory in the FHIR "
        "service measurements is a different message.", "",
        "The [HTTP reader](results/read.csv) includes the cost of the returned "
        "objects. The decoder-only rows let you separate staging from that cost. "
        "The [stream and pipe reads](results/core.csv) use core XML APIs, while "
        "[MVC](results/mvc.csv) goes through Kestrel, formatter selection and a response. "
        "These counters cover different work.", "",
        "For [one processor and a 64 MiB managed heap limit](results/pressure.csv), "
        "the following rows compare `00b42f1` to `fc8ac49` on .NET 11 with source "
        "generation and 1 MiB of input. Each side covers 5,120 warm operations. "
        "Even when warm allocation falls, the number of Gen 2 collections can rise. "
        "See the [memory study](../../p15/segments/README.md) for the first large read, "
        "GC pause accounting and limitations of the heap snapshots.", ""]
    pressure = read("results/pressure", 32)
    rows = []
    for case in ("plain", "escaped", "partial", "kestrel"):
        a, b = (select(pressure, 1, runtime="11.0.1", mode="generated", workload=case, phase=phase)
                for phase in ("base", "candidate"))
        assert a[0]["warm_ops"] == b[0]["warm_ops"] == "5120"
        rows.append([case, pair(a, b, "first_large_B"), pair(a, b, "managed_B_op"),
                     pair(a, b, "us_op", 1), pair(a, b, "gen2"), pair(a, b, "pause_us_op", 1)])
    table(lines, "Path|First large B|Warm B/op|µs/op|Gen 2|GC pause µs/op", rows)


def convert(lines):
    lines += [
        "## FHIR R4 and XML to JSON conversion", "",
        "The [HTTP conversion](../../p11/fhir/README.md) uses a supported Directory "
        "profile. The same server receives either a 50- or 500-entry document. "
        "The arrows compare **object conversion → inline conversion** on identical "
        "inputs, with each metric taken at the median of three trials. "
        "The [preflight](../../../../benchmarks/System.Text.Xml.IntegrationBenchmarks/FhirTranscodeBenchmarks.cs) "
        "requires identical JSON bytes. For XML it compares expanded names, values "
        "and structure after dropping namespace declarations and sorting attributes. "
        "The 500-entry input uses 1,342,205 bytes of XML or 1,075,089 of JSON. "
        "The inline XML response uses 1,322,898 bytes compared with 1,342,205 via objects. "
        "The [.NET 10](results/bridge-10.csv) and [.NET 11](results/bridge-11.csv) "
        "trials also report the first read and tail latency.", ""]
    rows = []
    for n, version in ((11, "11.0.1"), (10, "10.0.8")):
        data = read(f"results/bridge-{n}", 24)
        for size in (50, 500):
            for operation in ("xml-to-json", "json-to-xml"):
                a, b = (select(data, 3, runtime=".NET " + version, operation=operation, mode=mode,
                               workload=f"bundle-{size}") for mode in ("poco", "inline"))
                xml, direct, json, nreq = ((134380, 132443, 107609, 3000) if size == 50
                                           else (1342205, 1322898, 1075089, 512))
                for group, reply in ((a, xml), (b, direct)):
                    incoming, outgoing = (xml, json) if operation == "xml-to-json" else (json, reply)
                    assert all((int(r["request_bytes"]), int(r["response_bytes"]), int(r["requests"]))
                               == (incoming, outgoing, nreq) for r in group)
                rows.append([f"{version} {size} {operation}", pair(a, b, "managed_b_per_req"),
                             pair(a, b, "requests_per_second", 1), pair(a, b, "p95_ms", 2)])
    table(lines, "Runtime, entries and direction|Managed B/request|Requests/s|p95 ms", rows)
    lines += [
        "A separate [in-memory benchmark](json-summary.csv) exercises the XML/JSON "
        "token converter. It reports bytes per operation for each direction. "
        "The object round trip is cheaper for one record in this sample. "
        "Direct conversion avoids the growing object graph on larger inputs.", ""]
    raw = read("json-summary", 16)
    rows = []
    for size in (1, 50, 500, 5000):
        rows.append([f"{size:,}"] + [pair(select(raw, 1, records=size, method="Hop" + kind),
                                          select(raw, 1, records=size, method=kind), "allocated_B_op")
                                    for kind in ("ToJson", "ToXml")])
    table(lines, "Records|XML to JSON B/op|JSON to XML B/op", rows)


def compressed(lines):
    lines += [
        "## Zstandard directory responses", "",
        "All six routes serve the same XML at each size. The [wire checks](results/zstd.txt) "
        "validate the decoded payloads. Each row below is the median of three .NET 11 "
        "trials with 50,000 entries. Wire bytes count the response body. Slab and "
        "dictionary sizes are storage costs paid outside the request counter. "
        "The [54 trials](results/zstd.csv) include 500 and 5,000 entries, CPU, working "
        "set and GC counts.", ""]
    data = read("results/zstd", 54)
    rows = []
    assert len({r["xml_sha256"] for r in data if r["entries"] == "50000"}) == 1
    for mode in ("live", "identity", "stream", "frames", "trained", "dcz"):
        group = select(data, 3, entries=50000, mode=mode)
        rows.append([mode, number(group, "wire_bytes"), number(group, "slab_bytes"),
                     number(group, "dictionary_bytes"), number(group, "allocated_B_req"),
                     number(group, "ms_cpu_req", 2), number(group, "req_s", 2)])
    table(lines, "Route|Wire B|Slab B|Dictionary B|Managed B/request|CPU ms/request|Requests/s", rows)
    frames = read("results/frames", 24)
    assert all(float(r["B_req"]) == 0 and int(r["total_B"]) == 0 for r in frames)
    lines += [
        "The [frame-copy and decode controls](results/frames.csv) reported zero managed "
        "allocation in all 24 cases with a reusable destination. See the [isolated "
        "experiment](../../p10/FrameCost/README.md) for what this leaves out. "
        "The [60 pipe trials](results/pipes.csv) measure end-to-end compression and "
        "decompression under backpressure. The stream and materialized graph take "
        "different paths. See the [package comparison](../../p10/pipes/README.md).", ""]


def controls(lines):
    rows = []
    for runtime in RUNTIMES:
        for kind, count in (("direct", 66), ("text", 60)):
            cases = select(read(f"direct/tables/{kind}", count), count // 2, runtime=runtime)
            delta = [float(r["B_change"]) for r in cases]
            best = min(cases, key=lambda r: float(r["B_change"]))
            rows.append([f"{runtime} [{kind}](direct/tables/{kind}.csv)", sum(x < 0 for x in delta),
                         sum(x == 0 for x in delta), sum(x > 0 for x in delta),
                         f'{best["case"]} ({min(delta):+,.0f})'])
    lines += [
        "## Direct comparisons with the P7/P12 build", "",
        "The [same four probes](direct/README.md) run against `df6ece1` and `fc8ac49`. "
        "For the text and direct rows, counts below classify the change in "
        "allocated bytes per operation. The separate [MVC POST](direct/tables/mvc.csv) "
        "includes Kestrel. The [.NET 11 SOAP body](direct/tables/soap.csv) uses a "
        "reusable stream and a 64 KiB payload.", ""]
    table(lines, "Runtime and probe|Lower|Equal|Higher|Largest saving (Δ B/op)", rows)


def render():
    lines = [
        "# Encoding, healthcare and streaming measurements", "",
        "Read these tables by workload. Keep rates and allocation "
        "counts separate across drivers. The focused runs use `fc8ac49` (combined). We also "
        "repeated the four healthcare services on `42e0f4a` (latest), after the "
        "SOAP, Task and streaming changes. The independent client comparison adds an XCPD sample fix. Every message is synthetic.", "",
        "[Project results](../README.md) · [Character sets](encodings.md) · "
        "[Full HTTP tables](../stream/http/latency.md) · [Reproduction](../method.md) · "
        "[Focused run receipts](results/receipts.json)", ""]
    for section in (character_sets, healthcare, deferred_controls, documents, convert, compressed, controls):
        section(lines)
    return "\n".join(lines).encode()


if __name__ == "__main__":
    if not __debug__:
        raise SystemExit("Assertions required")
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--create", action="store_true")
    args = parser.parse_args()
    content = render()
    dest = HERE / "README.md"
    if args.create:
        with dest.open("xb") as file:
            file.write(content)
    assert dest.read_bytes() == content
    print("PASS focused comparisons")
