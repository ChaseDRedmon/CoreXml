"""Unit tests for submit_nuget_dependencies.py."""

from __future__ import annotations

import json
import pathlib
import sys
import tempfile
import unittest

HERE = pathlib.Path(__file__).resolve().parent
REPO_ROOT = HERE.parent.parent
if str(HERE) not in sys.path:
    sys.path.insert(0, str(HERE))

import submit_nuget_dependencies as mod  # noqa: E402


class SubmitNuGetDependenciesTests(unittest.TestCase):
    def test_direct_transitive_central_project_and_multi_tfm_scopes(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = pathlib.Path(tmp)
            src_lock = root / "src" / "Sample.Lib" / "packages.lock.json"
            src_lock.parent.mkdir(parents=True)
            src_lock.write_text(
                json.dumps(
                    {
                        "version": 2,
                        "dependencies": {
                            "net10.0": {
                                "Meziantou.Analyzer": {
                                    "type": "Direct",
                                    "requested": "[3.0.346, )",
                                    "resolved": "3.0.346",
                                    "contentHash": "aaa",
                                },
                                "CoreWCF.Primitives": {
                                    "type": "Direct",
                                    "requested": "[1.9.2, )",
                                    "resolved": "1.9.2",
                                    "contentHash": "bbb",
                                    "dependencies": {
                                        "Transitive.Runtime": "2.0.0",
                                        "sample.core": "1.0.0",
                                    },
                                },
                                "Transitive.Runtime": {
                                    "type": "CentralTransitive",
                                    "requested": "[2.0.0, )",
                                    "resolved": "2.0.0",
                                    "contentHash": "ccc",
                                    "dependencies": {
                                        "Deep.Dep": "3.1.0",
                                    },
                                },
                                "Deep.Dep": {
                                    "type": "Transitive",
                                    "resolved": "3.1.0",
                                    "contentHash": "ddd",
                                },
                                "Sample.Core": {
                                    "type": "Project",
                                    "dependencies": {
                                        "ViaProject.Dep": "4.0.0",
                                    },
                                },
                                "ViaProject.Dep": {
                                    "type": "Transitive",
                                    "resolved": "4.0.0",
                                    "contentHash": "eee",
                                },
                            },
                            "net11.0": {
                                "CoreWCF.Primitives": {
                                    "type": "Transitive",
                                    "resolved": "1.9.2",
                                    "contentHash": "bbb",
                                },
                                "NewNet11.Pkg": {
                                    "type": "Direct",
                                    "requested": "[11.0.1, )",
                                    "resolved": "11.0.1",
                                    "contentHash": "fff",
                                },
                            },
                        },
                    }
                ),
                encoding="utf-8",
            )

            test_lock = root / "tests" / "Sample.Tests" / "packages.lock.json"
            test_lock.parent.mkdir(parents=True)
            test_lock.write_text(
                json.dumps(
                    {
                        "version": 2,
                        "dependencies": {
                            "net10.0": {
                                "xunit": {
                                    "type": "Direct",
                                    "requested": "[2.9.3, )",
                                    "resolved": "2.9.3",
                                    "contentHash": "ggg",
                                },
                            }
                        },
                    }
                ),
                encoding="utf-8",
            )

            snap = mod.build_snapshot(
                root=root,
                sha="a" * 40,
                ref="refs/heads/main",
                job_id="42",
                correlator="nuget-lockfiles",
                scanned="2026-12-22T00:00:00Z",
            )

            self.assertEqual(snap["version"], 0)
            self.assertEqual(snap["sha"], "a" * 40)
            self.assertEqual(
                list(snap["manifests"].keys()),
                ["src/Sample.Lib/packages.lock.json", "tests/Sample.Tests/packages.lock.json"],
            )

            src_resolved = snap["manifests"]["src/Sample.Lib/packages.lock.json"]["resolved"]
            # ProjectReference must never appear as a NuGet package or edge.
            self.assertFalse(any("Sample.Core" in k for k in src_resolved))

            corewcf = src_resolved["pkg:nuget/CoreWCF.Primitives@1.9.2"]
            self.assertEqual(corewcf["relationship"], "direct")
            self.assertEqual(corewcf["scope"], "runtime")
            self.assertEqual(corewcf["dependencies"], ["pkg:nuget/Transitive.Runtime@2.0.0"])

            trans = src_resolved["pkg:nuget/Transitive.Runtime@2.0.0"]
            self.assertEqual(trans["relationship"], "indirect")
            self.assertEqual(trans["scope"], "runtime")
            self.assertEqual(trans["dependencies"], ["pkg:nuget/Deep.Dep@3.1.0"])

            deep = src_resolved["pkg:nuget/Deep.Dep@3.1.0"]
            self.assertEqual(deep["relationship"], "indirect")
            self.assertEqual(deep["scope"], "runtime")

            via_proj = src_resolved["pkg:nuget/ViaProject.Dep@4.0.0"]
            self.assertEqual(via_proj["scope"], "runtime")

            analyzer = src_resolved["pkg:nuget/Meziantou.Analyzer@3.0.346"]
            self.assertEqual(analyzer["relationship"], "direct")
            self.assertEqual(analyzer["scope"], "development")

            test_resolved = snap["manifests"]["tests/Sample.Tests/packages.lock.json"]["resolved"]
            self.assertEqual(test_resolved["pkg:nuget/xunit@2.9.3"]["scope"], "development")

    def test_rejects_invalid_repo_slug(self) -> None:
        for bad in ("invalid-slug", "../foo", "owner/repo?x=1", "owner/repo#frag", "owner/..", "owner/repo name"):
            with self.assertRaises(ValueError):
                mod.submit_snapshot(bad, b"{}")

    def test_rejects_unsupported_lockfile_version(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = pathlib.Path(tmp)
            lock = root / "src" / "Bad" / "packages.lock.json"
            lock.parent.mkdir(parents=True)
            for bad_ver in (True, 3, "2", None):
                lock.write_text(json.dumps({"version": bad_ver, "dependencies": {}}), encoding="utf-8")
                with self.assertRaises(ValueError):
                    mod.parse_lock_file(lock, "src/Bad/packages.lock.json")

    def test_live_repository_lockfiles_produce_valid_snapshot(self) -> None:
        lock_files = mod.iter_lock_files(REPO_ROOT)
        if not lock_files:
            self.skipTest("No packages.lock.json files present in checkout")

        snap = mod.build_snapshot(
            root=REPO_ROOT,
            sha="0" * 40,
            ref="refs/heads/main",
            job_id="1",
            correlator="unit-test",
            scanned="2026-12-22T00:00:00Z",
        )
        self.assertGreater(len(snap["manifests"]), 100)

        core_manifest = snap["manifests"]["src/CoreXml/packages.lock.json"]["resolved"]
        self.assertEqual(core_manifest["pkg:nuget/Microsoft.CodeAnalysis.BannedApiAnalyzers@5.6.0"]["scope"], "development")
        self.assertFalse(any(v["scope"] == "runtime" for v in core_manifest.values()))

        corewcf_manifest = snap["manifests"]["src/CoreXml.CoreWCF/packages.lock.json"]["resolved"]
        self.assertEqual(corewcf_manifest["pkg:nuget/CoreWCF.Primitives@1.9.2"]["scope"], "runtime")
        self.assertEqual(corewcf_manifest["pkg:nuget/CoreWCF.Primitives@1.9.2"]["relationship"], "direct")
        self.assertGreater(len(corewcf_manifest["pkg:nuget/CoreWCF.Primitives@1.9.2"]["dependencies"]), 0)
        self.assertTrue(any(v["relationship"] == "indirect" and v["scope"] == "runtime" for v in corewcf_manifest.values()))

        sec_manifest = snap["manifests"]["src/CoreXml.CoreWCF.Security/packages.lock.json"]["resolved"]
        self.assertEqual(sec_manifest["pkg:nuget/Microsoft.IdentityModel.Tokens.Saml@8.25.0"]["scope"], "runtime")
        self.assertGreater(len(sec_manifest["pkg:nuget/Microsoft.IdentityModel.Tokens.Saml@8.25.0"]["dependencies"]), 0)

        for manifest_path, manifest in snap["manifests"].items():
            self.assertEqual(manifest["name"], manifest_path)
            for purl, dep in manifest["resolved"].items():
                self.assertTrue(purl.startswith("pkg:nuget/"))
                self.assertEqual(dep["package_url"], purl)
                self.assertIn(dep["relationship"], {"direct", "indirect"})
                self.assertIn(dep["scope"], {"runtime", "development"})
                for child in dep["dependencies"]:
                    self.assertIn(child, manifest["resolved"])


if __name__ == "__main__":
    unittest.main()
