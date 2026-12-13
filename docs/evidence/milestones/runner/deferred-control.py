"""Run the original two-discovery loop with independent gateway and client settings."""
import argparse
from datetime import datetime, timezone
from hashlib import sha256
import json
import os
import shutil
from pathlib import Path
import subprocess

HERE = Path(__file__).resolve().parent
HEAD = "13b60908790f805892ec8c17535f8789a0ae1038"
TREE = "b7f0321532fe20c019c55959a89908e9a79f2fb6"
MODES = ("stock", "reflection", "generated")
RUNTIMES = ("10.0.8", "11.0.1")


def change(src, before, after):
    assert src.count(before) == 1, before
    return src.replace(before, after)


def count(wire):
    for decl, key in (("XElement Write<T>(T value, string mode)", "WriteCall"),
                      ("T Read<T>(XElement xml, string mode)", "ReadCall")):
        tag = decl + "\n    {"
        wire = change(wire, tag, tag + f"\n        using var cost = new ClientCosts.Counter(ClientCosts.{key});")
    wire = change(wire, "        byte[] bytes = Encoding.UTF8.GetBytes(xml.ToString(SaveOptions.DisableFormatting));",
                  """        byte[] bytes;
        using (new ClientCosts.Counter(ClientCosts.ReadStaging))
            bytes = Encoding.UTF8.GetBytes(xml.ToString(SaveOptions.DisableFormatting));""")
    wire = change(wire, """            buffer.Write(mode is "reflection" ? XmlSerializer.SerializeToUtf8Bytes(value, Reflection)
                : XmlSerializer.SerializeToUtf8Bytes(value, Healthcare.Contracts.Tefca.TefcaXmlContext.Default));""",
                  """            byte[] data;
            using (new ClientCosts.Counter(ClientCosts.WriteArray))
                data = mode is "reflection" ? XmlSerializer.SerializeToUtf8Bytes(value, Reflection)
                    : XmlSerializer.SerializeToUtf8Bytes(value, Healthcare.Contracts.Tefca.TefcaXmlContext.Default);
            using (new ClientCosts.Counter(ClientCosts.WriteCopy))
                buffer.Write(data);""")
    wire = change(wire, "        return XElement.Load(buffer, LoadOptions.PreserveWhitespace);",
                  """        using var load = new ClientCosts.Counter(ClientCosts.TreeLoad);
        return XElement.Load(buffer, LoadOptions.PreserveWhitespace);""")
    for part, var in (("request", "bytes"), ("reply", "result")):
        line = f'        Capture(capture, "{part}", {var});'
        wire = change(wire, line, line + f"\n        ClientCosts.Record(ClientCosts.{part.title()}, {var}.Length);")
    return wire


def prepare(repo, out, detail):
    orig = repo / "docs/evidence/p14/deferred/Sequence"
    tests = repo / "tests/System.Text.Xml.CoreWCF.Tests"
    out.mkdir()
    project = (orig / "Sequence.csproj").read_text()
    project = change(project, '    <Compile Include="$(Tests)/DeferredDiscoveryTests.cs" />\n', "")
    gateways = (tests / "DeferredDiscoveryTests.cs").read_text()
    gateways = change(gateways, "bool supported, Func<Pair, Task> run)",
                      "bool supported, Func<Pair, Task> run, string clientMode = null)")
    gateways = change(gateways, "await run(new(mode, supported,", "await run(new(clientMode ?? mode, supported,")
    program = change((orig / "Program.cs").read_text(), "string mode = args.Single();",
                     "string mode = args[0];\nstring clientMode = args[1];")
    program = change(program, "runtime,mode,warm_pairs", "runtime,mode,client,warm_pairs")
    program = change(program, "{Environment.Version},{mode},{warm},",
                     "{Environment.Version},{mode},{gateways.Mode},{warm},")
    assert program.rstrip().endswith("});")
    program = program.rstrip()[:-3] + "}, clientMode);\n"
    if detail:
        project = change(project, '    <Compile Include="$(Tests)/XcpdWire.cs" />\n', "")
        (out / "XcpdWire.cs").write_text(count((tests / "XcpdWire.cs").read_text()))
        (out / "ClientCosts.cs").write_bytes((HERE / "ClientCosts.cs").read_bytes())
        program = change(program, "    long bytes = GC.", "    ClientCosts.Reset();\n    long bytes = GC.")
        program += "ClientCosts.Print();\n"
    (out / "Program.cs").write_text(program)
    (out / "Sequence.csproj").write_text(project)
    (out / "DeferredDiscoveryTests.cs").write_text(gateways)


def plan():
    # Each combination occurs once in each third of a round over the three rounds.
    for phase in ("ordinary", "components"):
        for trial in range(3 if phase == "ordinary" else 1):
            for i in range(3):
                for j in range(3):
                    endpoint = MODES[(i + j + trial) % 3]
                    client = MODES[(2 * i + j + 2 * trial) % 3]
                    for version in RUNTIMES[::(-1 if (i + j + trial) % 2 else 1)]:
                        yield phase, trial + 1, version, endpoint, client


def identity(repo):
    assert not subprocess.check_output(["git", "status", "--porcelain"], cwd=repo)
    ids = subprocess.check_output(["git", "rev-parse", "HEAD", "HEAD^{tree}"], cwd=repo, text=True)
    assert ids == HEAD + "\n" + TREE + "\n"
    assert subprocess.check_output(["dotnet", "--version"], text=True).strip() == "11.0.101"
    subprocess.run(["sha256sum", "--check", "--quiet", "probe.sha256"], check=True,
                   cwd=repo / "docs/evidence/p14/deferred")


def tfm(version):
    return "release_net" + version[:2] + ".0"


def hashes(path, pattern):
    return {p.name: sha256(p.read_bytes()).hexdigest() for p in sorted(path.glob(pattern)) if p.is_file()}


def binaries(build):
    manifests = {}
    for version in RUNTIMES:
        runtime = tfm(version)
        assemblies = hashes(build / "Sequence" / runtime, "*.dll")
        for name in ("System.Text.Xml", "System.Text.Xml.CoreWCF", "System.Text.Xml.Healthcare.Contracts"):
            target = "release" if name.endswith(".Contracts") else runtime
            paths = list((build / name).glob(target + "*/" + name + ".dll"))
            assert len(paths) == 1
            assert assemblies[name + ".dll"] == sha256(paths[0].read_bytes()).hexdigest()
        manifests[version] = assemblies
    return manifests


def stage(dest, manifests):
    # Keep each compiler output untouched. Launch the two drivers against one
    # dependency set, with identical host and assembly resolution settings.
    for phase in manifests:
        manifests[phase]["assemblies"] = {}
    for version in RUNTIMES:
        runtime = tfm(version)
        relative = Path("build/bin/Sequence") / runtime
        ordinary = dest / "ordinary" / relative
        diagnostic = dest / "components" / relative
        for name in ("Sequence.deps.json", "Sequence.runtimeconfig.json"):
            assert (ordinary / name).read_bytes() == (diagnostic / name).read_bytes()
        for phase, folder in (("ordinary", ordinary), ("components", diagnostic)):
            run = dest / phase / "run" / runtime
            run.mkdir(parents=True)
            for path in ordinary.iterdir():
                if path.suffix == ".dll" and path.name != "Sequence.dll":
                    shutil.copyfile(path, run / path.name)
            for name in ("Sequence.dll", "Sequence.deps.json", "Sequence.runtimeconfig.json"):
                shutil.copyfile(folder / name, run / name)
            files = hashes(run, "*")
            assert files["Sequence.dll"] == manifests[phase]["built"][version]["Sequence.dll"]
            manifests[phase]["assemblies"][version] = files
        expected = manifests["ordinary"]["built"][version]
        files = manifests["ordinary"]["assemblies"][version]
        assert {n: h for n, h in files.items() if n.endswith(".dll")} == expected


def main():
    if not __debug__:
        raise SystemExit("Assertions required")
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("checkout", type=Path)
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    repo, dest = args.checkout.resolve(), args.output.resolve()
    dest.mkdir()
    os.environ["DOTNET_PROCESSOR_COUNT"] = "4"
    for key, value in {"gcServer": 0, "TieredCompilation": 1, "TieredPGO": 1, "TC_QuickJit": 1,
                       "TC_QuickJitForLoops": 0, "ReadyToRun": 1, "CLI_TELEMETRY_OPTOUT": 1, "NOLOGO": 1}.items():
        os.environ["DOTNET_" + key] = str(value)
    for key in ("STX_XCPD_WIRE_DIR", "UseRuntimeAsync", "EnableNet11Benchmarks", "CustomBeforeMicrosoftCommonProps"):
        os.unsetenv(key)
    identity(repo)
    assert Path("/sys/devices/system/cpu/cpu4/cpufreq/scaling_governor").read_text().strip() == "performance"
    manifests = {}
    for phase in ("ordinary", "components"):
        folder = dest / phase
        folder.mkdir()
        source = folder / "Sequence"
        prepare(repo, source, phase == "components")
        with (folder / "build.txt").open("xb") as log:
            subprocess.run(["dotnet", "build", source / "Sequence.csproj", "-c", "Release",
                            "-p:Source=" + str(repo), "--artifacts-path", folder / "build", "-m:3"],
                           cwd=repo, stdout=log, check=True)
        manifests[phase] = dict(inputs=hashes(source, "*"), built=binaries(folder / "build/bin"))
    stage(dest, manifests)
    for version in RUNTIMES:
        a, b = (dict(manifests[stage]["assemblies"][version]) for stage in ("ordinary", "components"))
        assert a.pop("Sequence.dll") != b.pop("Sequence.dll") and a == b
    with (dest / "files.json").open("x") as f:
        json.dump(dict(head=HEAD, tree=TREE, phases=manifests), f, indent=2)
        f.write("\n")
    with (dest / "observations.jsonl").open("x") as f:
        for index, (phase, trial, version, endpoint, client) in enumerate(plan(), 1):
            exe = dest / phase / "run" / tfm(version) / "Sequence.dll"
            command = ["taskset", "-c", "4-7", "dotnet", exe, endpoint, client]
            start = datetime.now(timezone.utc).isoformat()
            output = subprocess.check_output(command, cwd=dest, text=True, timeout=180)
            assert output.splitlines()[1].startswith(f"{version},{endpoint},{client},256,512,1024,2048,")
            f.write(json.dumps(dict(stage=phase, trial=trial, runtime=version, endpoint=endpoint, client=client,
                                    start=start, finish=datetime.now(timezone.utc).isoformat(), stdout=output)) + "\n")
            f.flush()
            if index % 6 == 0:
                print(index, "of 72 processes complete", flush=True)
    for phase, files in manifests.items():
        assert hashes(dest / phase / "Sequence", "*") == files["inputs"]
        assert binaries(dest / phase / "build/bin") == files["built"]
        for version in RUNTIMES:
            assert hashes(dest / phase / "run" / tfm(version), "*") == files["assemblies"][version]
    identity(repo)


if __name__ == "__main__":
    main()
