"""Failure-path checks; no .NET execution and no recursive cleanup."""
import importlib.util
import json
from pathlib import Path
import subprocess
import tempfile
import unittest
from unittest.mock import patch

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


if __name__ == "__main__":
    unittest.main()
