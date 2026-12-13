"""Compare each ITI-38/39/80 HTTP entity to the original capture with fresh transport IDs."""
import argparse
from base64 import b64decode
import csv
import gzip
from hashlib import sha256
import io
import json
from pathlib import Path
import re
from uuid import UUID

HERE = Path(__file__).resolve().parent
ORIGINAL = "c3f5cf7f69a25fbf8a58dd9d5cd8ded6e7c02b183834c24bb1f744a0f26c1cbc"
FIELDS = ["port", "message", "boundary_uuid", "attachment_suffix"]
PORT = re.compile(rb'(?<=<a:To s:mustUnderstand="1">http://127\.0\.0\.1:)\d{5}(?=/)')
MESSAGE = re.compile(rb'(?<=<a:MessageID>urn:uuid:)[0-9a-f-]{36}(?=</a:MessageID>)')
BOUNDARY = re.compile(rb'(?<=boundary="uuid:)[0-9a-f-]{36}(?=\+id=\d+")')
ATTACHMENT = re.compile(rb'(?<=href="cid:http://tempuri\.org/1/)\d{18}(?=")')


def sha(data):
    return sha256(data).hexdigest()


def parts(exchange):
    assert set(exchange) == {"Request", "Reply"}
    request, reply = exchange["Request"], exchange["Reply"]
    return (request["ContentType"].encode(), b64decode(request["Bytes"], validate=True),
            reply["ContentType"].encode(), b64decode(reply["Bytes"], validate=True))


def identifiers(values):
    _, request, mime, reply = values
    port, = PORT.findall(request)
    message, = MESSAGE.findall(request)
    boundary = BOUNDARY.findall(mime)
    suffix = ATTACHMENT.findall(reply)
    assert len(boundary) <= 1 and len(suffix) <= 1
    return [value.decode() for value in (port, message, *boundary, *suffix)]


def substitute(raw, old, new, n=1):
    assert len(old) == len(new) and raw.count(old) == n
    return raw.replace(old, new)


def replay(original, tokens, number):
    content, request, mime, reply = original
    old = identifiers(original)
    assert len(old) == len(tokens) == {38: 2, 39: 4, 80: 3}[number]
    port, message = tokens[:2]
    assert re.fullmatch(r"\d{5}", port) and int(port) <= 65535
    assert str(UUID(message)) == message
    request = substitute(request, b"http://127.0.0.1:" + old[0].encode(), b"http://127.0.0.1:" + port.encode())
    request = substitute(request, old[1].encode(), message.encode())
    reply = substitute(reply, b"<a:RelatesTo>urn:uuid:" + old[1].encode(),
                       b"<a:RelatesTo>urn:uuid:" + message.encode())
    if number != 38:
        assert str(UUID(tokens[2])) == tokens[2]
        original_id = b"uuid:" + old[2].encode() + b"+id="
        fresh_id = b"uuid:" + tokens[2].encode() + b"+id="
        mime = substitute(mime, original_id, fresh_id)
        reply = substitute(reply, b"--" + original_id, b"--" + fresh_id, 3 if number == 39 else 2)
    if number == 39:
        assert re.fullmatch(r"\d{18}", tokens[3])
        for prefix in (b'href="cid:http://tempuri.org/1/', b'Content-ID: <http://tempuri.org/1/'):
            reply = substitute(reply, prefix + old[3].encode(), prefix + tokens[3].encode())
    result = content, request, mime, reply
    assert identifiers(result) == tokens
    return result


def verify(history, captures=None, inventory=None, saved=None):
    archive = (history / "captures.json.gz").read_bytes()
    assert sha(archive) == ORIGINAL
    packets = json.loads(gzip.decompress(archive))
    with (history / "wire.csv").open() as raw:
        rows = list(csv.DictReader(raw))
    proof = list(csv.DictReader(io.StringIO(saved))) if saved else []
    if inventory:
        current = list(csv.DictReader(inventory.read_text().splitlines()))
    else:
        current = [{key: row[key] for key in rows[0]} for row in proof]
    assert len(packets) == len(rows) == len(current) == 96
    output = io.StringIO()
    writer = csv.DictWriter(output, [*rows[0], *FIELDS], lineterminator="\n")
    writer.writeheader()
    messages = set()
    for i, (before, after) in enumerate(zip(rows, current, strict=True)):
        assert before.keys() == after.keys()
        assert all(after[k] == v for k, v in before.items() if k not in ("request_sha256", "reply_sha256"))
        key = "{config}/{runtime}/{server}-{scenario}.json".format(**before)
        old = parts(packets.pop(key))
        if captures:
            actual = parts(json.loads((captures / key).read_bytes()))
            tokens = identifiers(actual)
        else:
            tokens = [proof[i][k] for k in FIELDS if proof[i][k]]
        reconstructed = replay(old, tokens, int(before["iti"]))
        if captures:
            assert reconstructed == actual, key
        messages.add(tokens[1])
        for group, entity in ((before, old), (after, reconstructed)):
            for name, body in (("request", entity[1]), ("reply", entity[3])):
                assert group[name + "_sha256"] == sha(body) and int(group[name + "_B"]) == len(body)
        writer.writerow({**after, **dict(zip(FIELDS, tokens))})
    assert len(messages) == 96 and not packets
    return output.getvalue()


if __name__ == "__main__":
    if not __debug__:
        raise SystemExit("Assertions required")
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--history", type=Path, default=HERE.parents[1] / "p15/metadata")
    parser.add_argument("--capture", type=Path, nargs=2, metavar=("RAW", "INVENTORY"))
    args = parser.parse_args()
    dest = HERE / "metadata.csv"
    if args.capture:
        data = verify(args.history, *args.capture)
        with dest.open("xb") as file:
            file.write(data.encode())
    assert verify(args.history, saved=dest.read_text()).encode() == dest.read_bytes()
    print("PASS 96 metadata exchanges, 192 HTTP entities")
