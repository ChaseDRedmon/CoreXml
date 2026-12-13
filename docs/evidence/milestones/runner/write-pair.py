"""Compare HTTP writes on the original Directory graph, with the serializer from each checkout."""
import csv
import hashlib
from pathlib import Path
import re
import shutil
import subprocess
import sys

PRIOR = "b070f45b3cf88cceec92ad87d080202a980e2ce5"
NAME = "System.Text.Xml.Healthcare.Contracts"
PROJECT = f"benchmarks/{NAME}"
FIELDS = "runtime operation mode size charset wire_bytes".split()


def git(root, *args):
    return subprocess.check_output(["git", "-C", root, *args])


def replace(file, original, revised, count=1):
    text = file.read_text()
    assert text.count(original) == count, (file, original)
    file.write_text(text.replace(original, revised))


def prepare(base, work, target):
    source = work / "docs/evidence/p15/encoding"
    subprocess.run(["sha256sum", "--check", "--quiet", "probe.sha256"], cwd=source, check=True)
    assert git(base, "rev-parse", "HEAD").decode().strip() == PRIOR
    assert git(base, "rev-parse", PRIOR + ":" + PROJECT).decode().strip() == "f748340e2d7f87e55a2253464abf93b882f48ca8"
    target.mkdir()
    contracts = target / NAME
    files = git(base, "ls-tree", "-r", "--name-only", PRIOR + ":" + PROJECT).decode().splitlines()
    for name in files:
        if name.endswith((".cs", ".csproj")):
            file = contracts / name
            file.parent.mkdir(parents=True, exist_ok=True)
            file.write_bytes(git(base, "cat-file", "blob", f"{PRIOR}:{PROJECT}/{name}"))
    replace(contracts / f"{NAME}.csproj", "..\\..\\src\\", "$(Source)/src/", 2)
    probe = target / "Probe"
    probe.mkdir()
    for name in ("pair.sh", "Probe/Program.cs", "Probe/EncodingProbe.csproj"):
        shutil.copyfile(source / name, target / name)
    # The original pair.sh copies Probe into the new study directory before building.
    replace(probe / "EncodingProbe.csproj", "$(Source)/benchmarks/",
            "$(MSBuildThisFileDirectory)../../write-fixture/")
    # Hash the actual final sink contents after all five measurements and the second byte check.
    replace(probe / "Program.cs", "    Check(true);\n}", r'''    Check(true);
    var outputHash = SHA256.HashData(sink.GetBuffer().AsSpan(0, checked((int)sink.Length)));
    File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "wires.csv"),
        $"{Environment.Version},{operation},{mode},{size},{charset},{sink.Length},{Convert.ToHexString(outputHash)}\n");
}''')
    with (target / "probe.sha256").open("x") as output:
        for file in sorted(f for f in target.rglob("*") if f.is_file() and f.name != "probe.sha256"):
            print(hashlib.sha256(file.read_bytes()).hexdigest(), file.relative_to(target), sep="  ", file=output)


def collect(phase):
    rows = []
    for tfm in ("net10.0", "net11.0"):
        path = phase / "build/bin/EncodingProbe" / ("release_" + tfm)
        with (path / "wires.csv").open() as stream:
            rows.extend(csv.reader(stream))
    with (phase / "runs.csv").open() as stream:
        expected = [[r[k] for k in FIELDS] for r in csv.DictReader(stream) if r["sample"] == "0"]
    assert len(rows) == len({tuple(r[:5]) for r in rows}) == 224
    assert [r[:-1] for r in rows] == expected and all(re.fullmatch("[0-9A-F]{64}", r[-1]) for r in rows)
    with (phase / "wires.csv").open("x", newline="") as stream:
        writer = csv.writer(stream, lineterminator="\n")
        writer.writerow(FIELDS + ["sha256"])
        writer.writerows(rows)
    return rows


def main():
    if not __debug__:
        raise SystemExit("Assertions required")
    base, work, study = (Path(x).resolve() for x in sys.argv[1:4])
    target = study.parent / "write-fixture"
    prepare(base, work, target)
    subprocess.run(["bash", target / "pair.sh", "write", base, work, study, sys.argv[4]], check=True)
    subprocess.run(["sha256sum", "--check", "--quiet", "probe.sha256"], cwd=target, check=True)
    assert collect(study / "base") == collect(study / "candidate"), "Wire digests differ"
    print("Matched all 224 pairs by runtime, operation, mode, size, charset, byte count and SHA-256.")


if __name__ == "__main__":
    main()
