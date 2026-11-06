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
                    return subprocess.CompletedProcess(command, 0, b"mock pack\n", b"")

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
                    return subprocess.CompletedProcess(command, 0, b"mock pack\n", b"")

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
                    return subprocess.CompletedProcess(command, 0, b"mock pack\n", b"")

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
                    return subprocess.CompletedProcess(command, 0, b"mock success\n", b"")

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
                            "alternate-frameworks", "null-options", "null-root", "array-root",
                            "null-frameworks", "false-frameworks", "false-options", "array-options",
                            "string-options", "numeric-options", "null-framework", "false-framework",
                            "array-framework", "string-framework", "numeric-framework"]:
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
                            elif variant in ["alternate-frameworks", "null-frameworks", "false-frameworks"]:
                                options["frameworks"] = {"alternate-frameworks": [], "null-frameworks": None,
                                                         "false-frameworks": False}[variant]
                            elif variant in ["null-framework", "false-framework", "array-framework",
                                             "string-framework", "numeric-framework"]:
                                options["framework"] = {"null-framework": None, "false-framework": False,
                                                        "array-framework": [], "string-framework": "invalid",
                                                        "numeric-framework": 1}[variant]
                            config = {"runtimeOptions": None if variant == "null-options" else options}
                            if variant in ["false-options", "array-options", "string-options", "numeric-options"]:
                                config["runtimeOptions"] = {"false-options": False, "array-options": [],
                                                            "string-options": "invalid", "numeric-options": 1}[variant]
                            if variant in ["null-root", "array-root"]:
                                config = None if variant == "null-root" else []
                            (binary / "Consumer.runtimeconfig.json").write_text(json.dumps(config))
                        else:
                            self.fail(f"Unexpected mock command: {command}")
                        return subprocess.CompletedProcess(command, 0, b"mock success\n", b"")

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

    def test_capture_failures_retain_exact_binary_receipts_without_retry(self):
        cases = [
            ("completed", 0, b"stdout\r\n", b"stderr\r\n", FileNotFoundError),
            ("nonzero", 1, b"failed\r\n", b"error\n", RuntimeError),
            ("invalid-stdout", 0, b"\xff\r\n", b"stderr\n", UnicodeDecodeError),
            ("invalid-stderr", 0, b"stdout\r\n", b"\xfe\n", UnicodeDecodeError),
            ("nonbinary", 0, "synthetic text", b"stderr", TypeError),
            ("log-write-failure", 0, b"stdout", b"stderr", OSError),
            ("launch-failure", None, None, None, FileNotFoundError),
            ("timeout-invalid", None, b"\xff\r\n", b"\xfe\n", RuntimeError),
            ("timeout-none-empty", None, None, b"", RuntimeError),
            ("timeout-empty-none", None, b"", None, RuntimeError),
            ("timeout-none-none", None, None, None, RuntimeError),
        ]
        write_text = Path.write_text
        for name, code, stdout, stderr, error_type in cases:
            with self.subTest(name=name):
                output = Path(tempfile.mkdtemp(prefix="stx-binary-capture-unit-")) / "result"
                prefix = "pack-" + VERIFY.RUNTIME
                timed_out = name.startswith("timeout-")
                failure = (subprocess.TimeoutExpired(["dotnet", "pack"], 180, output=stdout, stderr=stderr)
                           if timed_out else FileNotFoundError("dotnet unavailable") if name == "launch-failure" else None)

                def command_result(command, **kwargs):
                    self.assertFalse(kwargs.get("text", False))
                    self.assertNotIn("encoding", kwargs)
                    self.assertTrue(kwargs["capture_output"])
                    self.assertEqual(180, kwargs["timeout"])
                    self.assertEqual(VERIFY.ROOT, kwargs["cwd"])
                    attempt = json.loads((output / (prefix + "-attempt.json")).read_text())
                    self.assertEqual(command, attempt["command"])
                    self.assertEqual(str(VERIFY.ROOT), attempt["cwd"])
                    self.assertEqual(180, attempt["timeout_seconds"])
                    self.assertIsNone(attempt["exit_code"])
                    self.assertFalse((output / (prefix + "-exit.json")).exists())
                    if failure is not None:
                        raise failure
                    return subprocess.CompletedProcess(command, code, stdout, stderr)

                def persist(path, data, *args, **kwargs):
                    if name == "log-write-failure" and path == output / (prefix + ".log"):
                        raise OSError("derived log unavailable")
                    return write_text(path, data, *args, **kwargs)

                with patch.object(VERIFY.subprocess, "run", side_effect=command_result) as run, \
                     patch.object(Path, "write_text", persist), \
                     patch.object(VERIFY.time, "monotonic", side_effect=[100.0, 100.25]), \
                     patch("sys.argv", [str(SCRIPT), str(output)]):
                    with self.assertRaises(error_type) as error:
                        VERIFY.main()
                run.assert_called_once()
                terminal = json.loads((output / (prefix + "-exit.json")).read_text())
                self.assertEqual(code, terminal["exit_code"])
                self.assertEqual(timed_out, terminal["timed_out"])
                self.assertEqual(0.25, terminal["duration_seconds"])
                commands = json.loads((output / "commands.json").read_text())
                self.assertEqual(1, len(commands))
                for key, value in terminal.items():
                    self.assertEqual(value, commands[0][key])
                for stream, value in [("stdout", stdout), ("stderr", stderr)]:
                    self.assertEqual(type(value).__name__, terminal[stream + "_kind"])
                    path = output / (prefix + "-" + stream + ".bin")
                    if isinstance(value, str):
                        self.assertFalse(path.exists())
                    else:
                        self.assertEqual(value or b"", path.read_bytes())
                if failure is not None:
                    self.assertEqual(type(failure).__name__, terminal["exception"]["type"])
                    self.assertEqual(str(failure), terminal["exception"]["message"])
                    if timed_out:
                        self.assertIs(failure, error.exception.__cause__)
                    else:
                        self.assertIs(failure, error.exception)
                log = output / (prefix + ".log")
                if timed_out or name in ["completed", "nonzero"]:
                    expected = (stdout or b"") + (stderr or b"")
                    self.assertEqual(expected.decode("utf-8", errors="replace").replace("\r\n", "\n"), log.read_text(encoding="utf-8"))
                else:
                    self.assertFalse(log.exists())
                self.assertFalse((output / "result.json").exists())
                self.assertFalse((output / ("pack-" + VERIFY.GENERATOR + "-attempt.json")).exists())

    def test_strict_decode_starts_after_completed_receipts(self):
        output = Path(tempfile.mkdtemp(prefix="stx-decode-order-unit-")) / "result"
        prefix = "pack-" + VERIFY.RUNTIME
        checked = []

        class CheckedBytes(bytes):
            def decode(value, *args, **kwargs):
                self.assertEqual(b"stdout\r\n", (output / (prefix + "-stdout.bin")).read_bytes())
                self.assertEqual(b"stderr\n", (output / (prefix + "-stderr.bin")).read_bytes())
                self.assertEqual(0, json.loads((output / (prefix + "-exit.json")).read_text())["exit_code"])
                self.assertEqual(0, json.loads((output / "commands.json").read_text())[0]["exit_code"])
                self.assertEqual(("utf-8",), args)
                self.assertEqual({"errors": "strict"}, kwargs)
                checked.append(True)
                return super().decode(*args, **kwargs)

        result = subprocess.CompletedProcess(["dotnet", "pack"], 0, CheckedBytes(b"stdout\r\n"), CheckedBytes(b"stderr\n"))
        with patch.object(VERIFY.subprocess, "run", return_value=result) as run, \
             patch("sys.argv", [str(SCRIPT), str(output)]):
            with self.assertRaises(FileNotFoundError):
                VERIFY.main()
        run.assert_called_once()
        self.assertEqual([True, True], checked)
        self.assertEqual("stdout\nstderr\n", (output / (prefix + ".log")).read_text(encoding="utf-8"))
        self.assertFalse((output / "result.json").exists())

    def test_negative_build_rejects_selected_configuration_DLL(self):
        cases = [
            (name, configuration, present)
            for name in ["missing-analyzer", "invalid-setting"]
            for configuration in ["Release", "Debug"]
            for present in [False, True]
        ]
        for name, configuration, present in cases:
            with self.subTest(name=name, configuration=configuration, dll_present=present):
                directory = Path(tempfile.mkdtemp(prefix="stx-negative-artifact-unit-"))
                root = directory / "repository"
                root.mkdir()
                (root / "README.md").write_bytes(b"# Expected readme\n")
                for package_name in [VERIFY.RUNTIME, VERIFY.GENERATOR]:
                    dll = root / "src" / package_name / "bin/Release/net10.0" / (package_name + ".dll")
                    dll.parent.mkdir(parents=True)
                    dll.write_bytes(package_name.encode())
                output = directory / "result"
                arguments = [str(SCRIPT), str(output)]
                if configuration == "Debug":
                    arguments += ["--consumer-configuration", configuration]

                def command_result(command, **kwargs):
                    self.assertEqual(root, kwargs["cwd"])
                    if command[1] == "pack":
                        package_name = Path(command[2]).stem
                        description = ("Source generator for System.Text.Xml contracts." if package_name == VERIFY.GENERATOR else
                                       "XML-first serialization with cached and generated contracts.")
                        package = output / "feed" / f"{package_name}.{VERIFY.VERSION}.nupkg"
                        with zipfile.ZipFile(package, "w") as archive:
                            archive.writestr(package_name + ".nuspec", '<package><metadata><readme>README.md</readme>' +
                                             '<repository type="git" url="https://github.com/ChaseDRedmon/System.Text.Xml" />' +
                                             f'<description>{description}</description></metadata></package>')
                            archive.writestr("README.md", b"# Expected readme\n")
                            payload = (f"analyzers/dotnet/cs/{package_name}.dll" if package_name == VERIFY.GENERATOR else
                                       f"lib/net10.0/{package_name}.dll")
                            archive.writestr(payload, package_name.encode())
                    elif command[1] == "restore":
                        project = Path(command[2]).parent
                        restored = [VERIFY.RUNTIME] + ([] if project.name == "missing-analyzer" else [VERIFY.GENERATOR])
                        assets = project / "obj/project.assets.json"
                        assets.parent.mkdir()
                        assets.write_text(json.dumps({"libraries": {f"{item}/{VERIFY.VERSION}": {} for item in restored},
                            "project": {"restore": {"sources": {str(output / "feed"): {}},
                                "frameworks": {"net10.0": {"projectReferences": {}}}}}}))
                    elif command[1] == "build":
                        project = Path(command[2]).parent
                        self.assertEqual(configuration, command[command.index("-c") + 1])
                        binary = project / "bin" / configuration / "net10.0"
                        if project.name == "consumer":
                            binary.mkdir(parents=True)
                            (binary / "Consumer.dll").write_bytes(b"positive mock consumer")
                            (binary / "Consumer.runtimeconfig.json").write_text(json.dumps({"runtimeOptions": {
                                "framework": {"name": "Microsoft.NETCore.App", "version": "10.0.8"},
                                "rollForward": "Disable"}}))
                            generated = project / "obj/generated/mock/PackageContext.XmlSerializer.g.cs"
                            generated.parent.mkdir(parents=True)
                            generated.write_text("RecordInfo")
                        else:
                            opposite = project / "bin" / ("Debug" if configuration == "Release" else "Release") / "net10.0"
                            opposite.mkdir(parents=True)
                            (opposite / "Consumer.dll").write_bytes(b"other configuration is not selected")
                            if present and project.name == name:
                                binary.mkdir(parents=True)
                                (binary / "Consumer.dll").write_bytes(b"injected rejected artifact")
                            log = (b"error CS0534: expected\n" if project.name == "missing-analyzer" else
                                   b"error STXG005: expected\nerror CS0534: cascade\n")
                            return subprocess.CompletedProcess(command, 1, log, b"")
                        return subprocess.CompletedProcess(command, 0, b"mock success\n", b"")
                    elif command[1].endswith("Consumer.dll"):
                        return subprocess.CompletedProcess(command, 0, b"PACKAGE_CONSUMER_OK\n", b"")
                    else:
                        self.fail(f"Unexpected mock command: {command}")
                    return subprocess.CompletedProcess(command, 0, b"mock success\n", b"")

                with patch.object(VERIFY, "ROOT", root), \
                     patch.object(VERIFY.subprocess, "run", side_effect=command_result) as run, \
                     patch("sys.argv", arguments):
                    if present:
                        with self.assertRaisesRegex(RuntimeError, f"^Rejected consumer produced a DLL: {name}$"):
                            VERIFY.main()
                    else:
                        VERIFY.main()

                expected_count = (7 if name == "missing-analyzer" else 9) if present else 9
                self.assertEqual(expected_count, run.call_count)
                commands = json.loads((output / "commands.json").read_text())
                self.assertEqual(expected_count, len(commands))
                names = ["pack-" + VERIFY.RUNTIME, "pack-" + VERIFY.GENERATOR,
                         "consumer-restore", "consumer-build", "consumer-run",
                         "missing-analyzer-restore", "missing-analyzer-build"]
                if name == "invalid-setting" or not present:
                    names += ["invalid-setting-restore", "invalid-setting-build"]
                self.assertEqual(names, [item["name"] for item in commands])
                self.assertEqual(expected_count, len(list(output.glob("*-attempt.json"))))
                self.assertEqual(not present, (output / "result.json").exists())
                work = Path((output / "work-directory.txt").read_text().strip())
                self.assertFalse(work.is_relative_to(root))
                self.assertEqual(["10.0.8"], [p.text for p in ET.parse(work / "consumer/Consumer.csproj").getroot().findall(
                    "PropertyGroup/RuntimeFrameworkVersion")])
                for call, attempt in zip(run.call_args_list, commands):
                    command = call.args[0]
                    self.assertEqual(["dotnet"], command[:1])
                    self.assertEqual(command[1:], attempt["arguments"])
                    self.assertEqual(command, attempt["command"])
                    self.assertEqual(str(root), attempt["cwd"])
                    self.assertEqual(180, attempt["timeout_seconds"])
                    self.assertFalse(attempt["timed_out"])
                    terminal = json.loads((output / (attempt["name"] + "-exit.json")).read_text())
                    self.assertEqual(attempt["exit_code"], terminal["exit_code"])
                    expected_log = (b"error CS0534: expected\n" if attempt["expected_diagnostic"] == "CS0534" else
                                    b"error STXG005: expected\nerror CS0534: cascade\n" if attempt["expected_diagnostic"] else
                                    b"PACKAGE_CONSUMER_OK\n" if attempt["name"] == "consumer-run" else b"mock success\n")
                    self.assertEqual(1 if attempt["expected_diagnostic"] else 0, terminal["exit_code"])
                    for stream, data in [("stdout", expected_log), ("stderr", b"")]:
                        self.assertEqual("bytes", terminal[stream + "_kind"])
                        self.assertEqual(terminal[stream + "_kind"], attempt[stream + "_kind"])
                        self.assertEqual(data, (output / (attempt["name"] + "-" + stream + ".bin")).read_bytes())
                negative = next(item for item in commands if item["name"] == name + "-build")
                self.assertEqual(configuration, negative["arguments"][negative["arguments"].index("-c") + 1])
                self.assertEqual("CS0534" if name == "missing-analyzer" else "STXG005", negative["expected_diagnostic"])
                self.assertEqual(1, negative["exit_code"])
                selected = work / name / "bin" / configuration / "net10.0/Consumer.dll"
                self.assertEqual(present, selected.exists())
                self.assertTrue((work / name / "bin" / ("Debug" if configuration == "Release" else "Release") /
                                 "net10.0/Consumer.dll").exists())
                if present:
                    self.assertFalse((output / "result.json").exists())
                    self.assertFalse((work / "invalid-setting").exists() if name == "missing-analyzer" else False)
                    self.assertEqual(0, commands[4]["exit_code"])
                else:
                    result = json.loads((output / "result.json").read_text())
                    self.assertEqual("passed", result["consumer"])
                    self.assertEqual(["CS0534", "STXG005"], result["negative_controls"])


if __name__ == "__main__":
    unittest.main()
