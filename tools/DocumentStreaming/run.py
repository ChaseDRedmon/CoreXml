"""Exercise one warmed transfer per isolated CoreWCF host and WCF client."""
import argparse
from base64 import b64decode
from email.message import Message
from email.parser import BytesHeaderParser
from urllib.parse import unquote
import xml.etree.ElementTree as ET
from hashlib import sha256
from itertools import product
import json
from pathlib import Path
import os
import signal
import time
import subprocess
import tempfile


def require(condition, message):
    if not condition:
        raise ValueError(message)


def digest(mib):
    # The low eight bits repeat every 2**17 bytes, even after Int32 overflow.
    period = bytes(((i * 31) ^ (i >> 9)) & 255 for i in range(1 << 17))
    h = sha256()
    for _ in range(mib * 8):
        h.update(period)
    return h.hexdigest()


def wire(path, folder, shape, direction, size, expected):
    # Parse the synthetic entity independently of both WCF encoders. Split
    # on CRLF-delimited boundaries without normalizing binary line endings.
    raw = (path / "entity.bin").read_bytes()
    media = (path / "media.txt").read_text()
    (folder / "content-type.txt").write_text(media)
    (folder / "prefix.bin").write_bytes(raw[:8192])
    soap = "{http://www.w3.org/2003/05/soap-envelope}" if shape == "document" else \
        "{http://schemas.xmlsoap.org/soap/envelope/}"
    kind = "application/soap+xml" if shape == "document" else "text/xml"
    header = Message()
    header["Content-Type"] = media
    parts = {}
    if shape == "text":
        require(header.get_content_type() == kind, "Unexpected SOAP type")
        xml = raw
    else:
        require(header.get_content_type() == "multipart/related" and
                header.get_param("type") == "application/xop+xml" and
                header.get_param("start-info") == kind, "Wrong multipart type")
        boundary = header.get_boundary()
        require(boundary, "Missing boundary")
        segments = (b"\r\n" + raw).split(b"\r\n--" + boundary.encode("ascii"))
        require(len(segments) >= 3 and segments[-1] in (b"--", b"--\r\n"), "Unterminated package")
        for segment in segments[1:-1]:
            require(segment.startswith(b"\r\n"), "Invalid boundary delimiter")
            headers, separator, payload = segment[2:].partition(b"\r\n\r\n")
            part = BytesHeaderParser().parsebytes(headers + b"\r\n\r\n")
            cid = part["Content-ID"]
            require(separator and cid and cid.startswith("<") and cid.endswith(">") and cid not in parts,
                    "Invalid MIME identity")
            parts[cid] = (part, payload)
        start = header.get_param("start", next(iter(parts)))
        require(start in parts, "No start part")
        root, xml = parts.pop(start)
        require(root.get_content_type() == "application/xop+xml" and root.get_param("type") == kind and
                root["Content-Transfer-Encoding"] in ("8bit", "binary"), "Invalid root part")

    env = ET.fromstring(xml)
    bodies = env.findall(soap + "Body")
    require(env.tag == soap + "Envelope" and len(bodies) == 1 and len(bodies[0]) == 1, "Wrong envelope")
    operation = bodies[0][0]
    if shape == "document":
        xds = "{urn:ihe:iti:xds-b:2007}"
        submit = direction == "upload"
        require(operation.tag == xds + ("ProvideAndRegisterDocumentSetRequest" if submit else
                                        "RetrieveDocumentSetResponse"), "Wrong XDS operation")
        documents = operation.findall(xds + "Document" if submit else xds + "DocumentResponse/" + xds + "Document")
    else:
        ns = "{urn:example:document-stream}"
        require(operation.tag == ns + ("Upload" if direction == "upload" else "DownloadResponse"),
                "Wrong stream operation")
        documents = operation.findall(ns + ("content" if direction == "upload" else "DownloadResult"))
        require(len(operation) == 1, "Unexpected sibling stream part")
    require(len(documents) == 1, "Missing or duplicate document")
    document = documents[0]
    if len(document):
        include = document[0]
        href = include.get("href", "")
        require(len(document) == 1 and include.tag == "{http://www.w3.org/2004/08/xop/include}Include" and
                not len(include) and not include.text and href.startswith("cid:") and
                not (document.text or "").strip() and not (include.tail or "").strip(),
                "Invalid inclusion")
        reference = "<" + unquote(href[4:]) + ">"
        require(reference in parts, "Unresolved content ID")
        binary, content = parts.pop(reference)
        require(binary.get_content_type() == "application/octet-stream" and
                binary["Content-Transfer-Encoding"] == "binary", "Invalid binary part")
        (folder / "root.xml").write_bytes(xml)
        representation = "xop"
    else:
        content = b64decode("".join((document.text or "").split()), validate=True)
        representation = "inline"
    require(not parts and len(content) == size and sha256(content).hexdigest() == expected, "Wire mismatch")
    return dict(media=media, representation=representation, entityBytes=len(raw), entityHash=sha256(raw).hexdigest(),
                envelopeBytes=len(xml), contentBytes=len(content), contentHash=sha256(content).hexdigest())


def check(rows, n, test, direction, expected):
    client, server = rows
    source, sink = (client, server) if direction == "upload" else (server, client)
    typed = server["Shape"] == "document"
    require(server["TransferMode"] == ("Buffered" if typed else "Streamed") and
            client["TransferMode"] == ("HttpClient.ResponseHeadersRead" if typed else "Streamed") and
            client["Encoder"] == server["Encoder"] == ("Text" if server["Shape"] == "text" else "Mtom"),
            "Unexpected binding")
    if test != "quota":
        formatter = "CoreWCF.Dispatcher.XmlSerializerOperationFormatter" if server["Mode"] == "stock" else \
            "System.Text.Xml.CoreWCF.StxOperationFormatter"
        require(server["Formatter"] == formatter, "Unexpected formatter")
        if not typed:
            stream = "CoreWCF.Dispatcher.MessageBodyStream" if direction == "upload" else \
                "System.ServiceModel.Dispatcher.StreamFormatter+MessageBodyStream"
            require(sink["StreamType"] == stream, "Unexpected stream")
    produced = source["signals"]["Produced"]
    consumed = sink["signals"]["Consumed"]
    require(server["signals"]["ServerDone"] == 1, "Server did not finish")
    if not typed:
        require(source["signals"]["SourceDisposed"] == 1, "Source leaked")
        require(sink["signals"]["SinkDisposed"] == 1 or test == "quota", "Sink leaked")
        if sink["StreamType"] is not None:
            require(sink["ClosedAfterRead"] is True, "Delivered stream remained open after disposal")
    elif direction == "upload":
        require(sink["StreamType"] == "System.Byte[]" and sink["signals"]["First"] == n, "Expected entire DTO")
    else:
        require(sink["signals"]["SinkDisposed"] == 1, "MIME section leaked")
    if test == "cancel":
        require(client["signals"]["Cancel"] == 1 and sink["signals"]["Paused"] == 1, "Missing cancel")
        require(consumed < n and client["Failure"], "Cancellation ineffective")
    elif test == "quota":
        types = f'{server["Failure"]}/{client["Failure"]}'
        require(client["Failure"] and consumed < n, "Missing quota failure")
        require(server["StatusCode"] == 413 or "QuotaExceeded" in types, "Unclassified rejection")
    else:
        require(client["Failure"] is None and server["Failure"] is None, "Unexpected failure")
        require(server["StatusCode"] == 200 and server["ServiceCalls"] == 1, "Wrong operation count")
        require(produced == n == consumed and sink["Digest"] == expected, "Document mismatch")
        if test == "prefix":
            require(source["signals"]["Acknowledged"] in (-1, 1), "No handshake")
        if test == "pause":
            require(sink["signals"]["Paused"] == 1 and sink["signals"]["After"] >= sink["signals"]["Before"],
                    "Invalid pause")


def process(dll, role, options, folder, errors, trace):
    command = ["dotnet", str(dll), role, *options]
    if trace:
        command = ["dotnet-trace", "collect", "--profile", "gc-verbose", "--show-child-io",
                   "--output", str(folder / (role + ".nettrace")), "--", *command]
    return subprocess.Popen(command, stdout=subprocess.PIPE, stderr=errors, text=True, start_new_session=True)


def close(child):
    if child.poll() is None:
        # The collector and the process it started share this private group.
        os.killpg(child.pid, signal.SIGKILL)
        child.wait(timeout=10)
    child.stdout.close()


def result(child, dest, timeout):
    output = child.communicate(timeout=timeout)[0]
    dest.write_text(output)
    require(child.returncode == 0, f"{dest.stem} failed")
    records = [line for line in output.splitlines() if line.startswith('{"role"')]
    require(len(records) == 1, f"Missing {dest.stem} result")
    return json.loads(records[0])


def execute(dll, output, shape, mode, direction, test, size, expected, trace):
    name = f"{shape}-{mode}-{direction}-{test}-{size}"
    folder = output / name
    folder.mkdir()
    with tempfile.TemporaryDirectory() as tmp, (folder / "stderr.txt").open("x") as errors:
        path = Path(tmp)
        (path / "control").write_bytes(bytes(4096))
        options = [tmp, shape, mode, direction, test, str(size)]
        server = process(dll, "server", options, folder, errors, trace)
        try:
            deadline = time.monotonic() + 30
            while not (path / "ready").exists():
                require(time.monotonic() < deadline and server.poll() is None, "Host did not start")
                time.sleep(0.01)
            url = (path / "ready").read_text()
            require(url.startswith("http://127.0.0.1:"), "Expected loopback host")
            client = process(dll, "client", [*options, url], folder, errors, trace)
            try:
                client_row = result(client, folder / "client.txt", 55)
            finally:
                close(client)
            server_row = result(server, folder / "server.txt", 35)
        finally:
            close(server)
        capture = wire(path, folder, shape, direction, size * 1024 * 1024, expected) if test == "wire" else None
    check([client_row, server_row], size * 1024 * 1024, test, direction, expected)
    return dict(case=name, expected=expected, client=client_row, server=server_row, wire=capture, traced=trace)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path)
    parser.add_argument("--dll", type=Path, default=Path(__file__).parent / "bin/Release/net11.0/DocumentStreaming.dll")
    parser.add_argument("--sizes", nargs="+", type=int, choices=[1, 64], default=[1])
    parser.add_argument("--shapes", nargs="+", choices=["text", "mtom", "document"], default=["text", "mtom"])
    parser.add_argument("--modes", nargs="+", choices=["stock", "reflection", "generated"], default=["stock"])
    parser.add_argument("--tests", nargs="+", choices=["wire", "flow", "prefix", "pause", "quota", "cancel"],
                        default=["wire", "flow", "prefix", "pause", "quota", "cancel"])
    parser.add_argument("--trace", action="store_true", help="Record separate allocation stacks from a flow transfer")
    args = parser.parse_args()
    if args.trace and args.tests != ["flow"]:
        parser.error("Use --trace only with --tests flow")
    if args.shapes == ["document"] and set(args.tests).isdisjoint({"flow", "pause", "wire"}):
        parser.error("Buffered controls support wire, flow and pause")
    args.output.mkdir()
    require(args.dll.is_file(), "Build the tool first")
    expected = {n: digest(n) for n in args.sizes}
    failures = 0
    with (args.output / "samples.ndjson").open("x") as file:
        for shape, mode, direction, test, size in product(args.shapes, args.modes, ("upload", "download"),
                                                          args.tests, args.sizes):
            if shape == "document" and test not in ("wire", "flow", "pause"):
                continue
            try:
                row = execute(args.dll, args.output, shape, mode, direction, test, size, expected[size], args.trace)
                print(row["case"], row["server"]["Formatter"], row["client"]["Failure"], flush=True)
                print(json.dumps(row), file=file, flush=True)
            except (ValueError, subprocess.TimeoutExpired) as e:
                failures += 1
                print("FAIL", shape, mode, direction, test, size, str(e), flush=True)
    require(not failures, f"{failures} failed transfers. See the retained evidence directory.")


if __name__ == "__main__":
    main()
