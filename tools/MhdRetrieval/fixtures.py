"""Construct two synthetic byte sequences before any HTTP exchange."""
from hashlib import sha256
import json
from pathlib import Path
import subprocess
import sys


def pdf():
    # One-page, uncompressed PDF with binary-comment octets, a text stream,
    # explicit offsets and a complete cross-reference table.
    text = b"BT /F1 14 Tf 72 700 Td (Synthetic MHD test report) Tj ET\n"
    objects = [
        b"<< /Type /Catalog /Pages 2 0 R >>",
        b"<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
        b"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R "
        b"/Resources << /Font << /F1 5 0 R >> >> >>",
        b"<< /Length %d >>\nstream\n" % len(text) + text + b"endstream",
        b"<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
    ]
    document = bytearray(b"%PDF-1.4\n%\xe2\xe3\xcf\xd3\n")
    positions = []
    for i, obj in enumerate(objects, start=1):
        positions.append(len(document))
        document.extend(b"%d 0 obj\n" % i + obj + b"\nendobj\n")
    start = len(document)
    document.extend(b"xref\n0 6\n0000000000 65535 f \n")
    for offset in positions:
        document.extend(b"%010d 00000 n \n" % offset)
    document.extend(b"trailer\n<< /Size 6 /Root 1 0 R >>\nstartxref\n%d\n%%%%EOF\n" % start)
    return bytes(document)


def ccd():
    original = (Path(__file__).resolve().parent.parent / "CcdaValidation/ccd.xml").read_text(encoding="utf-8")
    if original.count("Synthetic continuity of care") != 1:
        raise ValueError("Unexpected CCD source")
    value = original.replace("Synthetic continuity of care", "Synthetic continuity of care – Résumé 李")
    return value.replace("\n", "\r\n").encode("utf-8")


def main():
    folder = Path(sys.argv[1])
    folder.mkdir()
    expected = json.loads(Path(__file__).with_name("manifest.json").read_text())
    for key, data in (("pdf", pdf()), ("ccd", ccd())):
        entry = next(row for row in expected if row["Id"] == key)
        if (len(data), sha256(data).hexdigest()) != (entry["Size"], entry["Sha256"]):
            raise ValueError(f"Unexpected bytes for {key}")
        (folder / key).write_bytes(data)
    subprocess.run(["pdfinfo", str(folder / "pdf")], check=True)


if __name__ == "__main__":
    main()
