"""Exercise one warmed transfer per isolated CoreWCF host and WCF client."""
import argparse
from hashlib import sha256
from itertools import product
import json
from pathlib import Path
import selectors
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


def check(rows, n, test, direction, expected):
    client, server = rows
    source, sink = (client, server) if direction == "upload" else (server, client)
    produced = source["signals"]["Produced"]
    consumed = sink["signals"]["Consumed"]
    require(server["signals"]["ServerDone"] == 1, "Server did not finish")
    require(source["signals"]["SourceDisposed"] == 1, "Source leaked")
    require(sink["signals"]["SinkDisposed"] == 1 or test == "quota", "Sink leaked")
    if sink["StreamType"] is not None:
        require(sink["ClosedAfterRead"] is True, "Delivered stream remained open after disposal")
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


def execute(dll, output, shape, mode, direction, test, size, expected):
    name = f"{shape}-{mode}-{direction}-{test}-{size}"
    folder = output / name
    folder.mkdir()
    with tempfile.TemporaryDirectory() as tmp, (folder / "stderr.txt").open("x") as errors:
        (Path(tmp) / "control").write_bytes(bytes(4096))
        options = [tmp, shape, mode, direction, test, str(size)]
        server = subprocess.Popen(["dotnet", str(dll), "server", *options], stdout=subprocess.PIPE,
                                  stderr=errors, text=True)
        try:
            with selectors.DefaultSelector() as ready:
                ready.register(server.stdout, selectors.EVENT_READ)
                require(ready.select(timeout=30), "Host did not start")
                url = server.stdout.readline().strip()
            require(url.startswith("READY http://127.0.0.1:"), "Expected loopback host")
            client = subprocess.run(["dotnet", str(dll), "client", *options, url.split()[1]], stdout=subprocess.PIPE,
                                    stderr=errors, text=True, timeout=55, check=False)
            (folder / "client.txt").write_text(client.stdout)
            require(client.returncode == 0, "Client failed")
            stdout = server.communicate(timeout=35)[0]
            (folder / "server.txt").write_text(stdout)
            require(server.returncode == 0, "Server failed")
        finally:
            if server.poll() is None:
                server.kill()
                server.wait(timeout=10)
            server.stdout.close()
    rows = [json.loads(client.stdout), json.loads(stdout)]
    check(rows, size * 1024 * 1024, test, direction, expected)
    return dict(case=name, expected=expected, client=rows[0], server=rows[1])


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path)
    parser.add_argument("--dll", type=Path, default=Path(__file__).parent / "bin/Release/net11.0/DocumentStreaming.dll")
    parser.add_argument("--sizes", nargs="+", type=int, choices=[1, 64], default=[1])
    parser.add_argument("--shapes", nargs="+", choices=["text", "mtom"], default=["text", "mtom"])
    parser.add_argument("--modes", nargs="+", choices=["stock"], default=["stock"])
    parser.add_argument("--tests", nargs="+", choices=["flow", "prefix", "pause", "quota", "cancel"],
                        default=["flow", "prefix", "pause", "quota", "cancel"])
    args = parser.parse_args()
    args.output.mkdir()
    require(args.dll.is_file(), "Build the tool first")
    expected = {n: digest(n) for n in args.sizes}
    failures = 0
    with (args.output / "samples.ndjson").open("x") as file:
        for shape, mode, direction, test, size in product(args.shapes, args.modes, ("upload", "download"),
                                                          args.tests, args.sizes):
            try:
                row = execute(args.dll, args.output, shape, mode, direction, test, size, expected[size])
                print(row["case"], row["server"]["Formatter"], row["client"]["Failure"], flush=True)
                print(json.dumps(row), file=file, flush=True)
            except (ValueError, subprocess.TimeoutExpired) as e:
                failures += 1
                print("FAIL", shape, mode, direction, test, size, str(e), flush=True)
    require(not failures, f"{failures} failed transfers. See the retained evidence directory.")


if __name__ == "__main__":
    main()
