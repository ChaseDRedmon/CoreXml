"""Failure-path checks; no .NET execution and no recursive cleanup."""
import importlib.util
import json
from pathlib import Path
import subprocess
import tempfile
import unittest
from unittest.mock import patch
import xml.etree.ElementTree as ET
import zipfile

SCRIPT = Path(__file__).resolve().parents[1] / "tools/verify-packages.py"
SPEC = importlib.util.spec_from_file_location("verify_packages", SCRIPT)
VERIFY = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(VERIFY)


class PackageCheckFailures(unittest.TestCase):
    def test_consumer_inside_repository_stops_before_dotnet(self):
        output = Path(tempfile.mkdtemp(prefix="stx-package-check-unit-")) / "result"
        with patch.object(VERIFY.tempfile, "mkdtemp", return_value=str(VERIFY.ROOT)), \
             patch.object(VERIFY.subprocess, "run") as run, \
             patch("sys.argv", [str(SCRIPT), str(output)]):
            with self.assertRaisesRegex(RuntimeError, "outside the repository"):
                VERIFY.main()
        run.assert_not_called()
        self.assertEqual(str(VERIFY.ROOT), (output / "work-directory.txt").read_text().strip())
        self.assertFalse((output / "commands.json").exists())

    def test_timeout_retains_attempt_and_partial_output_without_acceptance(self):
        output = Path(tempfile.mkdtemp(prefix="stx-package-check-unit-")) / "result"
        timeout = subprocess.TimeoutExpired(["dotnet", "pack"], 180, output=b"partial stdout", stderr=b"partial stderr")
        with patch.object(VERIFY.subprocess, "run", side_effect=timeout) as run, \
             patch("sys.argv", [str(SCRIPT), str(output)]):
            with self.assertRaisesRegex(RuntimeError, "timed out"):
                VERIFY.main()
        run.assert_called_once()
        commands = json.loads((output / "commands.json").read_text())
        self.assertEqual(1, len(commands))
        self.assertTrue(commands[0]["timed_out"])
        self.assertIsNone(commands[0]["exit_code"])
        self.assertEqual("partial stdoutpartial stderr", (output / "pack-System.Text.Xml.log").read_text())
        self.assertFalse((output / "result.json").exists())

    def test_invalid_packaged_readme_stops_before_consumer(self):
        for variant, message in [
            ("missing-metadata", "Package readme metadata must name README.md"),
            ("wrong-name", "Package readme metadata must name README.md"),
            ("missing-payload", "Package must contain exactly one root README.md"),
            ("wrong-bytes", "Package readme differs from repository README.md"),
        ]:
            with self.subTest(variant=variant):
                directory = Path(tempfile.mkdtemp(prefix="stx-package-readme-unit-"))
                root = directory / "repository"
                root.mkdir()
                (root / "README.md").write_bytes(b"# Expected readme\n")
                output = directory / "result"

                def pack(command, **kwargs):
                    package = output / "feed" / f"{VERIFY.RUNTIME}.{VERIFY.VERSION}.nupkg"
                    readme = "" if variant == "missing-metadata" else (
                        "<readme>ABOUT.md</readme>" if variant == "wrong-name" else "<readme>README.md</readme>")
                    with zipfile.ZipFile(package, "w") as archive:
                        archive.writestr(f"{VERIFY.RUNTIME}.nuspec", f"<package><metadata>{readme}</metadata></package>")
                        archive.writestr(f"lib/net10.0/{VERIFY.RUNTIME}.dll", b"unused mock DLL")
                        if variant != "missing-payload":
                            archive.writestr("README.md", b"wrong" if variant == "wrong-bytes" else b"# Expected readme\n")
                    return subprocess.CompletedProcess(command, 0, "mock pack\n", "")

                with patch.object(VERIFY, "ROOT", root), \
                     patch.object(VERIFY.subprocess, "run", side_effect=pack) as run, \
                     patch("sys.argv", [str(SCRIPT), str(output)]):
                    with self.assertRaises(RuntimeError) as error:
                        VERIFY.main()
                self.assertEqual(f"{message}: {VERIFY.RUNTIME}", str(error.exception))
                run.assert_called_once()
                command = run.call_args.args[0]
                self.assertEqual(["dotnet", "pack"], command[:2])
                commands = json.loads((output / "commands.json").read_text())
                self.assertEqual(1, len(commands))
                self.assertEqual("pack-" + VERIFY.RUNTIME, commands[0]["name"])
                self.assertEqual(command[1:], commands[0]["arguments"])
                self.assertEqual(0, commands[0]["exit_code"])
                self.assertIsNone(commands[0]["expected_diagnostic"])
                work = Path((output / "work-directory.txt").read_text().strip())
                self.assertFalse((work / "consumer").exists())
                self.assertFalse((output / "result.json").exists())

    def test_invalid_package_identity_metadata_stops_before_consumer(self):
        for variant in ["missing-repository", "wrong-url", "wrong-type", "placeholder-description"]:
            with self.subTest(variant=variant):
                directory = Path(tempfile.mkdtemp(prefix="stx-package-metadata-unit-"))
                root = directory / "repository"
                root.mkdir()
                (root / "README.md").write_bytes(b"# Expected readme\n")
                output = directory / "result"

                def pack(command, **kwargs):
                    url = "https://example.invalid/" if variant == "wrong-url" else "https://github.com/ChaseDRedmon/System.Text.Xml"
                    kind = "hg" if variant == "wrong-type" else "git"
                    repository = "" if variant == "missing-repository" else f'<repository type="{kind}" url="{url}" />'
                    description = ("Package Description" if variant == "placeholder-description" else
                                   "XML-first serialization with cached and generated contracts.")
                    package = output / "feed" / f"{VERIFY.RUNTIME}.{VERIFY.VERSION}.nupkg"
                    with zipfile.ZipFile(package, "w") as archive:
                        archive.writestr(f"{VERIFY.RUNTIME}.nuspec", "<package><metadata><readme>README.md</readme>" +
                                         f"{repository}<description>{description}</description></metadata></package>")
                        archive.writestr("README.md", b"# Expected readme\n")
                        archive.writestr(f"lib/net10.0/{VERIFY.RUNTIME}.dll", b"unused mock DLL")
                    return subprocess.CompletedProcess(command, 0, "mock pack\n", "")

                with patch.object(VERIFY, "ROOT", root), \
                     patch.object(VERIFY.subprocess, "run", side_effect=pack) as run, \
                     patch("sys.argv", [str(SCRIPT), str(output)]):
                    with self.assertRaises(RuntimeError) as error:
                        VERIFY.main()
                message = "Unexpected package description" if variant == "placeholder-description" else "Unexpected package repository metadata"
                self.assertEqual(f"{message}: {VERIFY.RUNTIME}", str(error.exception))
                run.assert_called_once()
                command = run.call_args.args[0]
                self.assertEqual(["dotnet", "pack"], command[:2])
                commands = json.loads((output / "commands.json").read_text())
                self.assertEqual(1, len(commands))
                self.assertEqual(command[1:], commands[0]["arguments"])
                self.assertEqual("pack-" + VERIFY.RUNTIME, commands[0]["name"])
                self.assertEqual(0, commands[0]["exit_code"])
                self.assertIsNone(commands[0]["expected_diagnostic"])
                work = Path((output / "work-directory.txt").read_text().strip())
                self.assertFalse((work / "consumer").exists())
                self.assertFalse((output / "result.json").exists())

    def test_package_configuration_selects_matching_DLL_without_fallback(self):
        for configuration in ["Release", "Debug"]:
            with self.subTest(configuration=configuration):
                directory = Path(tempfile.mkdtemp(prefix="stx-package-configuration-unit-"))
                root = directory / "repository"
                root.mkdir()
                (root / "README.md").write_bytes(b"# Expected readme\n")
                for candidate in ["Release", "Debug"]:
                    dll = root / "src" / VERIFY.RUNTIME / "bin" / candidate / "net10.0" / (VERIFY.RUNTIME + ".dll")
                    dll.parent.mkdir(parents=True)
                    dll.write_bytes(candidate.encode())
                output = directory / "result"

                def pack(command, **kwargs):
                    if command[2].endswith(VERIFY.GENERATOR + ".csproj"):
                        raise subprocess.TimeoutExpired(command, 180, output=b"second pack timeout")
                    package = output / "feed" / f"{VERIFY.RUNTIME}.{VERIFY.VERSION}.nupkg"
                    with zipfile.ZipFile(package, "w") as archive:
                        archive.writestr(f"{VERIFY.RUNTIME}.nuspec", '<package><metadata><readme>README.md</readme>' +
                                         '<repository type="git" url="https://github.com/ChaseDRedmon/System.Text.Xml" />' +
                                         '<description>XML-first serialization with cached and generated contracts.</description></metadata></package>')
                        archive.writestr("README.md", b"# Expected readme\n")
                        archive.writestr(f"lib/net10.0/{VERIFY.RUNTIME}.dll", configuration.encode())
                    return subprocess.CompletedProcess(command, 0, "mock pack\n", "")

                arguments = [str(SCRIPT), str(output)]
                if configuration == "Debug":
                    arguments += ["--configuration", configuration]
                with patch.object(VERIFY, "ROOT", root), \
                     patch.object(VERIFY.subprocess, "run", side_effect=pack) as run, patch("sys.argv", arguments):
                    with self.assertRaisesRegex(RuntimeError, "pack-System.Text.Xml.SourceGeneration timed out"):
                        VERIFY.main()
                self.assertEqual(2, run.call_count)
                commands = json.loads((output / "commands.json").read_text())
                self.assertEqual(2, len(commands))
                for call, attempt in zip(run.call_args_list, commands):
                    command = call.args[0]
                    self.assertEqual(["dotnet", "pack"], command[:2])
                    self.assertEqual(command[1:], attempt["arguments"])
                    self.assertEqual(configuration, command[command.index("-c") + 1])
                self.assertEqual("pack-" + VERIFY.RUNTIME, commands[0]["name"])
                self.assertEqual(0, commands[0]["exit_code"])
                self.assertEqual("pack-" + VERIFY.GENERATOR, commands[1]["name"])
                self.assertTrue(commands[1]["timed_out"])
                self.assertIsNone(commands[1]["exit_code"])
                self.assertEqual("second pack timeout", (output / ("pack-" + VERIFY.GENERATOR + ".log")).read_text())
                work = Path((output / "work-directory.txt").read_text().strip())
                self.assertFalse((work / "consumer").exists())
                self.assertFalse((output / "result.json").exists())

    def test_consumer_configuration_is_independent_and_retains_build_timeout(self):
        for configuration in ["Release", "Debug"]:
            with self.subTest(configuration=configuration):
                directory = Path(tempfile.mkdtemp(prefix="stx-consumer-configuration-unit-"))
                root = directory / "repository"
                root.mkdir()
                (root / "README.md").write_bytes(b"# Expected readme\n")
                for name in [VERIFY.RUNTIME, VERIFY.GENERATOR]:
                    dll = root / "src" / name / "bin/Release/net10.0" / (name + ".dll")
                    dll.parent.mkdir(parents=True)
                    dll.write_bytes(name.encode())
                output = directory / "result"

                def command_result(command, **kwargs):
                    if command[1] == "pack":
                        name = Path(command[2]).stem
                        description = ("Source generator for System.Text.Xml contracts." if name == VERIFY.GENERATOR else
                                       "XML-first serialization with cached and generated contracts.")
                        package = output / "feed" / f"{name}.{VERIFY.VERSION}.nupkg"
                        with zipfile.ZipFile(package, "w") as archive:
                            archive.writestr(name + ".nuspec", '<package><metadata><readme>README.md</readme>' +
                                             '<repository type="git" url="https://github.com/ChaseDRedmon/System.Text.Xml" />' +
                                             f'<description>{description}</description></metadata></package>')
                            archive.writestr("README.md", b"# Expected readme\n")
                            payload = (f"analyzers/dotnet/cs/{name}.dll" if name == VERIFY.GENERATOR else
                                       f"lib/net10.0/{name}.dll")
                            archive.writestr(payload, name.encode())
                    elif command[1] == "restore":
                        assets = Path(command[2]).parent / "obj/project.assets.json"
                        assets.parent.mkdir()
                        assets.write_text(json.dumps({"libraries": {f"{name}/{VERIFY.VERSION}": {} for name in
                                                                   [VERIFY.RUNTIME, VERIFY.GENERATOR]},
                            "project": {"restore": {"sources": {str(output / "feed"): {}},
                                "frameworks": {"net10.0": {"projectReferences": {}}}}}}))
                    elif command[1] == "build":
                        raise subprocess.TimeoutExpired(command, 180, output=b"consumer build timeout")
                    else:
                        self.fail(f"Unexpected mock command: {command}")
                    return subprocess.CompletedProcess(command, 0, "mock success\n", "")

                arguments = [str(SCRIPT), str(output)]
                if configuration == "Debug":
                    arguments += ["--consumer-configuration", configuration]
                with patch.object(VERIFY, "ROOT", root), \
                     patch.object(VERIFY.subprocess, "run", side_effect=command_result) as run, patch("sys.argv", arguments):
                    with self.assertRaisesRegex(RuntimeError, "consumer-build timed out"):
                        VERIFY.main()
                self.assertEqual(4, run.call_count)
                commands = json.loads((output / "commands.json").read_text())
                self.assertEqual(["pack-" + VERIFY.RUNTIME, "pack-" + VERIFY.GENERATOR,
                                  "consumer-restore", "consumer-build"], [c["name"] for c in commands])
                for call, attempt in zip(run.call_args_list, commands):
                    command = call.args[0]
                    self.assertEqual(["dotnet"], command[:1])
                    self.assertEqual(command[1:], attempt["arguments"])
                    self.assertIsNone(attempt["expected_diagnostic"])
                for attempt in commands[:2]:
                    self.assertEqual("Release", attempt["arguments"][attempt["arguments"].index("-c") + 1])
                self.assertEqual(configuration, commands[3]["arguments"][commands[3]["arguments"].index("-c") + 1])
                self.assertEqual([0, 0, 0, None], [c["exit_code"] for c in commands])
                self.assertTrue(commands[3]["timed_out"])
                self.assertEqual("consumer build timeout", (output / "consumer-build.log").read_text())
                work = Path((output / "work-directory.txt").read_text().strip())
                self.assertFalse((work / "missing-analyzer").exists())
                self.assertFalse((output / "consumer-run.log").exists())
                self.assertFalse((output / "result.json").exists())
                project = ET.parse(work / "consumer/Consumer.csproj").getroot()
                self.assertEqual(["10.0.8"], [p.text for p in project.findall("PropertyGroup/RuntimeFrameworkVersion")])
                self.assertEqual(["Disable"], [p.text for p in project.findall("PropertyGroup/RollForward")])

    def test_emitted_runtime_policy_mismatch_stops_before_generation_or_execution(self):
        for configuration in ["Release", "Debug"]:
            for variant in ["framework", "version", "missing-policy", "minor-policy",
                            "alternate-frameworks", "null-options", "null-root", "array-root"]:
                with self.subTest(configuration=configuration, variant=variant):
                    directory = Path(tempfile.mkdtemp(prefix="stx-runtime-policy-unit-"))
                    root = directory / "repository"
                    root.mkdir()
                    (root / "README.md").write_bytes(b"# Expected readme\n")
                    for name in [VERIFY.RUNTIME, VERIFY.GENERATOR]:
                        dll = root / "src" / name / "bin/Release/net10.0" / (name + ".dll")
                        dll.parent.mkdir(parents=True)
                        dll.write_bytes(name.encode())
                    output = directory / "result"

                    def command_result(command, **kwargs):
                        if command[1] == "pack":
                            name = Path(command[2]).stem
                            description = ("Source generator for System.Text.Xml contracts." if name == VERIFY.GENERATOR else
                                           "XML-first serialization with cached and generated contracts.")
                            package = output / "feed" / f"{name}.{VERIFY.VERSION}.nupkg"
                            with zipfile.ZipFile(package, "w") as archive:
                                archive.writestr(name + ".nuspec", '<package><metadata><readme>README.md</readme>' +
                                                 '<repository type="git" url="https://github.com/ChaseDRedmon/System.Text.Xml" />' +
                                                 f'<description>{description}</description></metadata></package>')
                                archive.writestr("README.md", b"# Expected readme\n")
                                payload = (f"analyzers/dotnet/cs/{name}.dll" if name == VERIFY.GENERATOR else
                                           f"lib/net10.0/{name}.dll")
                                archive.writestr(payload, name.encode())
                        elif command[1] == "restore":
                            assets = Path(command[2]).parent / "obj/project.assets.json"
                            assets.parent.mkdir()
                            assets.write_text(json.dumps({"libraries": {f"{name}/{VERIFY.VERSION}": {} for name in
                                                                       [VERIFY.RUNTIME, VERIFY.GENERATOR]},
                                "project": {"restore": {"sources": {str(output / "feed"): {}},
                                    "frameworks": {"net10.0": {"projectReferences": {}}}}}}))
                        elif command[1] == "build":
                            self.assertEqual(configuration, command[command.index("-c") + 1])
                            binary = Path(command[2]).parent / "bin" / configuration / "net10.0"
                            binary.mkdir(parents=True)
                            options = {"framework": {"name": "Microsoft.NETCore.App", "version": "10.0.8"},
                                       "rollForward": "Disable"}
                            if variant == "framework":
                                options["framework"]["name"] = "Other.Framework"
                            elif variant == "version":
                                options["framework"]["version"] = "10.0.0"
                            elif variant == "missing-policy":
                                del options["rollForward"]
                            elif variant == "minor-policy":
                                options["rollForward"] = "Minor"
                            elif variant == "alternate-frameworks":
                                options["frameworks"] = []
                            config = {"runtimeOptions": None if variant == "null-options" else options}
                            if variant in ["null-root", "array-root"]:
                                config = None if variant == "null-root" else []
                            (binary / "Consumer.runtimeconfig.json").write_text(json.dumps(config))
                        else:
                            self.fail(f"Unexpected mock command: {command}")
                        return subprocess.CompletedProcess(command, 0, "mock success\n", "")

                    with patch.object(VERIFY, "ROOT", root), \
                         patch.object(VERIFY.subprocess, "run", side_effect=command_result) as run, \
                         patch("sys.argv", [str(SCRIPT), str(output), "--consumer-configuration", configuration]):
                        with self.assertRaises(RuntimeError) as error:
                            VERIFY.main()
                    self.assertEqual("Unexpected consumer runtime configuration", str(error.exception))
                    self.assertEqual(4, run.call_count)
                    commands = json.loads((output / "commands.json").read_text())
                    self.assertEqual(["pack-" + VERIFY.RUNTIME, "pack-" + VERIFY.GENERATOR,
                                      "consumer-restore", "consumer-build"], [c["name"] for c in commands])
                    self.assertEqual([0, 0, 0, 0], [c["exit_code"] for c in commands])
                    for call, attempt in zip(run.call_args_list, commands):
                        self.assertEqual(["dotnet"], call.args[0][:1])
                        self.assertEqual(call.args[0][1:], attempt["arguments"])
                        self.assertIsNone(attempt["expected_diagnostic"])
                    work = Path((output / "work-directory.txt").read_text().strip())
                    self.assertFalse((work / "consumer/obj/generated").exists())
                    self.assertFalse((work / "missing-analyzer").exists())
                    self.assertFalse((output / "consumer-run.log").exists())
                    self.assertFalse((output / "result.json").exists())


if __name__ == "__main__":
    unittest.main()
