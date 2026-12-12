"""Measure generated 1 MiB reads and whole-process CPU and page faults on Linux."""
import csv
from hashlib import sha256
from itertools import product
import json
from math import isfinite
import os
from pathlib import Path
import resource
import runpy
import shutil
from statistics import median
import subprocess
import sys

HERE = Path(__file__).resolve().parent
QUOTAS = runpy.run_path(str(HERE / "quota.py"))
MODULES = QUOTAS["MODULES"]
ROLES = ("bulk", "tail", "quota")
LIMITS = (64, 128, 256)
USAGE = ("ru_utime", "ru_stime", "ru_minflt", "ru_majflt", "ru_nvcsw", "ru_nivcsw")
EXPECTED = dict(
    bulk=["2700259e03b7e5249808c1904925bc8e0b1df56d", "ff9c641ba9387dce73ae5c1cdb8df4e5612e208c"],
    tail=["69831fa4d89858d38921e52ac1b9b2a01139c6e0", "b4b55f9c174143b8051d62e49776272d8200d8ae"],
    quota=["4cf4f0e854fe0129d6e81044c73dbf70884cd0db", "84fb6618a485fe51f3c73aeb3ba6c580991175c5"])
INPUTS = {
    "segments/Control/Control.csproj": "e17ca488702c8cddada0f61cec125cae9b8fe756373b1a3d2e68669a6bcc263a",
    "segments/Control/Program.cs": "8076e97cf066e66d52b7acb3d7fbe5eb25549a677f72955b089eba569438b2a4",
    "mvc/Probe/Program.cs": "95b76dedbc4131470468c220d4af229a055b7abd7e3a078a6ee4df47f42bbf88",
    "mvc/Probe/WebProbe.csproj": "832afd1e9369e73881f67a1edac2b7a59defb08fe42c6acc271b90d2aab943ad",
}


def schedule():
    # All orders of three stages, with each stage seeing each heap size first twice.
    for trial, order in enumerate(QUOTAS["ORDERS"]):
        for module in order:
            role = ROLES[ord(module) - ord("A")]
            for j in range(3):
                limit = LIMITS[(trial + j) % 3]
                for shape in ("plain", "kestrel"):
                    first = (ROLES.index(role) + trial + LIMITS.index(limit)) % 2
                    for gc in (("off", "on") if first else ("on", "off")):
                        yield trial + 1, role, limit, shape, gc


def source(parent):
    for name, digest in INPUTS.items():
        assert sha256((parent / name).read_bytes()).hexdigest() == digest
    # Only the arguments and limit guard change. Leave both measured loops intact.
    original = (parent / "segments/Control/Program.cs").read_text()
    code = original.replace('or "partial")])', 'or "partial"), ("64" or "128" or "256")])')
    code = code.replace("limit != 67108864", "limit != long.Parse(args[2], CultureInfo.InvariantCulture) * 1048576")
    code = code.replace("and 64 MiB", "and {args[2]} MiB")
    assert sum(a != b for a, b in zip(original.splitlines(), code.splitlines(), strict=True)) == 3
    return code


def digest(path):
    return sha256(path.read_bytes()).hexdigest()


def identity(work, role):
    def git(*cmd):
        return subprocess.check_output(["git", "-C", work, *cmd], text=True).splitlines()

    assert not git("status", "--porcelain")
    assert git("rev-parse", "HEAD", "HEAD^{tree}") == EXPECTED[role]


def collect(parent, bulk, tail, quota, out):
    out.mkdir()
    code = source(parent)
    cpu = "2"
    assert Path(f"/sys/devices/system/cpu/cpu{cpu}/cpufreq/scaling_governor").read_text().strip() == "performance"
    sdk = subprocess.check_output(["dotnet", "--version"], text=True).strip()
    assert sdk == "11.0.101"
    data = dict(sdk=sdk, cpu=cpu, program=sha256(code.encode()).hexdigest(),
                identities=EXPECTED, binaries={}, originals={}, configs={}, runs=[])
    folders = {}
    for role, work in zip(ROLES, (bulk, tail, quota), strict=True):
        identity(work, role)
        target = out / role
        target.mkdir()
        for name in INPUTS:
            destination = target.joinpath(*Path(name).parts[1:])
            destination.parent.mkdir(exist_ok=True)
            shutil.copyfile(parent / name, destination)
        (target / "Control/Program.cs").write_text(code)
        with (target / "build.log").open("x") as log:
            subprocess.run(["dotnet", "build", "Control", "-c", "Release", "--artifacts-path", target / "build",
                            f"-p:Source={work}", "-m:3"], cwd=target, stdout=log, stderr=subprocess.STDOUT,
                           check=True, timeout=600)
        identity(work, role)
        folder = target / QUOTAS["directory"]("11")
        folders[role] = folder
        hashes = data["binaries"][role] = {}
        for module in MODULES:
            file = module + ".dll"
            hashes[module] = digest(folder / file)
            assert hashes[module] == digest(folder.parents[1] / module / "release_net11.0" / file)
        original = data["originals"][role] = (folder / "Control.runtimeconfig.json").read_text()
        data["configs"][role] = {}
        for setting in ("on", "off"):
            config = QUOTAS["options"](original, "11", setting)
            data["configs"][role][setting] = config
            (target / (setting + ".json")).write_text(config)
    env = dict(os.environ, DOTNET_PROCESSOR_COUNT="1", DOTNET_gcServer="0", DOTNET_TieredCompilation="1",
               DOTNET_TieredPGO="1", DOTNET_TC_QuickJit="1", DOTNET_TC_QuickJitForLoops="0", DOTNET_ReadyToRun="1")
    for pos, (trial, role, limit, shape, gc) in enumerate(schedule()):
        config = out / role / (gc + ".json")
        assert config.read_text() == data["configs"][role][gc]
        tag = f"{pos:03}-{trial}-{role}-{limit}-{shape}-{gc}"
        env["DOTNET_GCHeapHardLimit"] = f"{limit * 1048576:x}"
        with (out / (tag + ".csv")).open("x") as stream, (out / (tag + ".log")).open("x") as logs:
            before = resource.getrusage(resource.RUSAGE_CHILDREN)
            subprocess.run(["taskset", "-c", cpu, "dotnet", "exec", "--runtimeconfig", config,
                            folders[role] / "Control.dll", "generated", shape, str(limit)],
                           env=env, stdout=stream, stderr=logs, check=True, timeout=180)
            after = resource.getrusage(resource.RUSAGE_CHILDREN)
        usage = {k: getattr(after, k) - getattr(before, k) for k in USAGE}
        data["runs"].append(dict(tag=tag, csv=(out / (tag + ".csv")).read_text(),
                                 log=(out / (tag + ".log")).read_text(), usage=usage))
        if (pos + 1) % 36 == 0:
            print("Completed", pos + 1, "processes", file=sys.stderr, flush=True)
    for role in ROLES:
        for name, checksum in data["binaries"][role].items():
            assert digest(folders[role] / (name + ".dll")) == checksum
    with (out / "heap.json").open("x") as f:
        json.dump(data, f, indent=2)
        f.write("\n")


def report(data, parent):
    assert data["program"] == sha256(source(parent).encode()).hexdigest()
    assert data["sdk"] == "11.0.101" and data["cpu"] == "2" and data["identities"] == EXPECTED
    assert len({data["binaries"][r]["System.Text.Xml"] for r in ROLES}) == 3
    assert len(set(data["originals"].values())) == 1
    for role, setting in product(ROLES, ("on", "off")):
        assert data["configs"][role][setting] == QUOTAS["options"](data["originals"][role], "11", setting)
    assert len(data["runs"]) == 216
    groups = {}
    for pos, (trial, role, limit, shape, gc) in enumerate(schedule()):
        record = data["runs"][pos]
        assert record["tag"] == f"{pos:03}-{trial}-{role}-{limit}-{shape}-{gc}"
        files = [line.split() for line in record["log"].splitlines()]
        assert len(files) == 4 and set(data["binaries"][role]) == MODULES
        assert {name: key.lower() for name, key in files} == data["binaries"][role]
        stats = record["usage"]
        assert set(stats) == set(USAGE) and all(isfinite(v) and v >= 0 for v in stats.values())
        assert stats["ru_minflt"] > 0 and stats["ru_utime"] > 0
        rows = list(csv.DictReader(record["csv"].splitlines()))
        assert len(rows) == 6
        for i, row in enumerate(rows, -1):
            assert [row[k] for k in ("runtime", "mode", "workload")] == ["11.0.1", "generated", shape]
            assert int(row["interval"]) == i and int(row["ops"]) == (1 if i < 0 else 256)
            assert all(isfinite(float(row[k])) and float(row[k]) >= 0 for k in
                       ("managed_B_op", "us_op", "gen0", "gen1", "gen2", "pause_ms", "heap_B", "fragmented_B", "committed_B"))
            assert float(row["managed_B_op"]) > 0 and float(row["us_op"]) > 0
            assert int(row["fragmented_B"]) <= int(row["heap_B"])
        groups.setdefault((shape, limit, gc, role), []).append((rows, stats))
    assert len(groups) == 36
    table = csv.writer(sys.stdout, lineterminator="\n")
    table.writerow(["workload", "limit_MiB", "concurrent", "stage", "warm_calls", "first_large_B", "median_B_op",
                    "median_us_op", "gen2", "pause_us_op", "median_committed_B",
                    "process_user_ms", "process_system_ms", "process_minor_faults", "process_major_faults",
                    "voluntary_switches", "involuntary_switches", "faster_vs_bulk", "faster_vs_tail"])

    def intervals(runs, key):
        return [median(float(r[key]) for r in rows[1:]) for rows, _ in runs]

    for (shape, limit, gc, role), runs in sorted(groups.items()):
        assert len(runs) == 6
        time = intervals(runs, "us_op")
        wins = [sum(a < b for a, b in zip(time, intervals(groups[shape, limit, gc, other], "us_op"), strict=True))
                if other != role else "" for other in ROLES[:2]]
        warm = [r for rows, _ in runs for r in rows[1:]]
        cpu = [round(median(stats[k] for _, stats in runs) * (1000 if k.endswith("time") else 1), 3) for k in USAGE]
        table.writerow([shape, limit, gc, role, 7680, median(float(rows[0]["managed_B_op"]) for rows, _ in runs),
                        round(median(intervals(runs, "managed_B_op")), 3), round(median(time), 3),
                        sum(int(r["gen2"]) for r in warm), round(sum(float(r["pause_ms"]) for r in warm) * 1000 / 7680, 3),
                        median(intervals(runs, "committed_B")), *cpu, *wins])


if __name__ == "__main__":
    if not __debug__ or len(sys.argv) not in (2, 6):
        raise SystemExit("Supply heap.json or the p15 proof folder, three worktrees and a new output path")
    if len(sys.argv) == 6:
        paths = [Path(s).resolve() for s in sys.argv[1:]]
        collect(*paths)
        parent, results = paths[0], paths[-1] / "heap.json"
    else:
        parent, results = HERE.parent, Path(sys.argv[1])
    report(json.loads(results.read_text()), parent)
