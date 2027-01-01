#!/usr/bin/env python3
"""Unit tests for tools/benchmarks/compare_bdn.py."""

from __future__ import annotations

import json
import sys
import tempfile
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import compare_bdn  # noqa: E402


def write_bdn_report(directory: Path, filename: str, benchmarks: list[dict[str, object]]) -> None:
    directory.mkdir(parents=True, exist_ok=True)
    report = {"Title": filename, "Benchmarks": benchmarks}
    (directory / filename).write_text(json.dumps(report), encoding="utf-8")


def make_entry(
    full_name: str,
    type_name: str,
    method: str,
    mean_ns: float,
    alloc_bytes: float | None = 100.0,
    params: str = "",
) -> dict[str, object]:
    entry: dict[str, object] = {
        "FullName": full_name,
        "Type": type_name,
        "Method": method,
        "Parameters": params,
        "Statistics": {"Mean": mean_ns, "StandardError": 1.0},
    }
    if alloc_bytes is not None:
        entry["Memory"] = {"BytesAllocatedPerOperation": alloc_bytes}
    return entry


class CompareBdnTests(unittest.TestCase):
    def test_clean_comparison_and_improvements(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            base_dir = root / "base"
            cand_dir = root / "cand"
            out_md = root / "report.md"

            write_bdn_report(
                base_dir,
                "FlatBench-report-full.json",
                [
                    make_entry("P4.FlatBench.Write", "FlatBench", "Write", 1000.0, 200.0),
                    make_entry("P4.FlatBench.Read", "FlatBench", "Read", 1000.0, 400.0),
                ],
            )
            write_bdn_report(
                cand_dir,
                "FlatBench-report-full.json",
                [
                    make_entry("P4.FlatBench.Write", "FlatBench", "Write", 1050.0, 200.0),
                    make_entry("P4.FlatBench.Read", "FlatBench", "Read", 750.0, 320.0),
                ],
            )

            rc = compare_bdn.main(
                [
                    "--baseline-dir",
                    str(base_dir),
                    "--candidate-dir",
                    str(cand_dir),
                    "--baseline-label",
                    "v0.4.0",
                    "--candidate-label",
                    "0.5.0",
                    "--fail-on-regression",
                    "--output",
                    str(out_md),
                ]
            )
            self.assertEqual(rc, 0)
            content = out_md.read_text(encoding="utf-8")
            self.assertIn("**Regressions:** `0`", content)
            self.assertIn("**Improvements:** `1`", content)
            self.assertIn("IMPROVED", content)
            self.assertIn("OK", content)

    def test_latency_regression_respects_min_abs_ns_floor(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            base_dir = root / "base"
            cand_dir = root / "cand"

            # +50% on a 20ns micro-op is only +10ns (< 50ns floor) -> should NOT flag
            # +25% on a 1000ns op is +250ns (>= 50ns floor) -> MUST flag
            write_bdn_report(
                base_dir,
                "Suite-report-full.json",
                [
                    make_entry("P4.Tiny.Op", "Tiny", "Op", 20.0, 0.0),
                    make_entry("P4.Big.Op", "Big", "Op", 1000.0, 100.0),
                ],
            )
            write_bdn_report(
                cand_dir,
                "Suite-report-full.json",
                [
                    make_entry("P4.Tiny.Op", "Tiny", "Op", 30.0, 0.0),
                    make_entry("P4.Big.Op", "Big", "Op", 1250.0, 100.0),
                ],
            )

            base = compare_bdn.load_benchmarks(base_dir)
            cand = compare_bdn.load_benchmarks(cand_dir)
            rows, _, _ = compare_bdn.compare_records(base, cand, 15.0, 5.0, 50.0)
            by_key = {r.key: r for r in rows}

            self.assertFalse(by_key["P4.Tiny.Op"].is_regression)
            self.assertTrue(by_key["P4.Big.Op"].mean_regressed)
            self.assertFalse(by_key["P4.Big.Op"].alloc_regressed)

            # Fail flag returns 1; without fail flag returns 0
            self.assertEqual(
                compare_bdn.main(
                    ["--baseline-dir", str(base_dir), "--candidate-dir", str(cand_dir), "--fail-on-regression"]
                ),
                1,
            )
            self.assertEqual(
                compare_bdn.main(["--baseline-dir", str(base_dir), "--candidate-dir", str(cand_dir)]),
                0,
            )

    def test_zero_to_nonzero_allocation_transition_always_regresses(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            base_dir = root / "base"
            cand_dir = root / "cand"

            write_bdn_report(
                base_dir,
                "Alloc-report-full.json",
                [make_entry("P4.ZeroAlloc.Op", "ZeroAlloc", "Op", 500.0, 0.0)],
            )
            write_bdn_report(
                cand_dir,
                "Alloc-report-full.json",
                [make_entry("P4.ZeroAlloc.Op", "ZeroAlloc", "Op", 500.0, 24.0)],
            )

            rc = compare_bdn.main(
                ["--baseline-dir", str(base_dir), "--candidate-dir", str(cand_dir), "--fail-on-regression"]
            )
            self.assertEqual(rc, 1)

    def test_alloc_threshold_regression_and_unmatched_reporting(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            base_dir = root / "base"
            cand_dir = root / "cand"
            out_md = root / "out.md"

            write_bdn_report(
                base_dir,
                "Suite-report-brief.json",
                [
                    make_entry("P4.A.Run", "A", "Run", 500.0, 100.0),
                    make_entry("P4.OnlyBase.Run", "OnlyBase", "Run", 500.0, 100.0),
                ],
            )
            write_bdn_report(
                cand_dir,
                "Suite-report-brief.json",
                [
                    make_entry("P4.A.Run", "A", "Run", 500.0, 110.0),
                    make_entry("P4.OnlyCand.Run", "OnlyCand", "Run", 500.0, 100.0),
                ],
            )

            rc = compare_bdn.main(
                [
                    "--baseline-dir",
                    str(base_dir),
                    "--candidate-dir",
                    str(cand_dir),
                    "--alloc-threshold-pct",
                    "5.0",
                    "--fail-on-regression",
                    "--output",
                    str(out_md),
                ]
            )
            self.assertEqual(rc, 1)
            md = out_md.read_text(encoding="utf-8")
            self.assertIn("REGRESSION (alloc)", md)
            self.assertIn("OnlyBase", md)
            self.assertIn("OnlyCand", md)

    def test_zero_matched_benchmarks_exits_2(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            base_dir = root / "base"
            cand_dir = root / "cand"

            write_bdn_report(
                base_dir,
                "A-report-full.json",
                [make_entry("P4.A.Op", "A", "Op", 100.0, 0.0)],
            )
            write_bdn_report(
                cand_dir,
                "B-report-full.json",
                [make_entry("P4.B.Op", "B", "Op", 100.0, 0.0)],
            )

            rc = compare_bdn.main(["--baseline-dir", str(base_dir), "--candidate-dir", str(cand_dir)])
            self.assertEqual(rc, 2)

    def test_multi_param_entries_do_not_collide_when_fullname_omits_params(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            base_dir = root / "base"
            cand_dir = root / "cand"

            write_bdn_report(
                base_dir,
                "XmlDomBench-report-full.json",
                [
                    make_entry("P4.XmlDomBench.DocumentRead", "XmlDomBench", "DocumentRead", 1000.0, 200.0, params="Items=1"),
                    make_entry("P4.XmlDomBench.DocumentRead", "XmlDomBench", "DocumentRead", 50000.0, 8000.0, params="Items=128"),
                ],
            )
            write_bdn_report(
                cand_dir,
                "XmlDomBench-report-full.json",
                [
                    make_entry("P4.XmlDomBench.DocumentRead", "XmlDomBench", "DocumentRead", 1000.0, 200.0, params="Items=1"),
                    make_entry("P4.XmlDomBench.DocumentRead", "XmlDomBench", "DocumentRead", 45000.0, 7500.0, params="Items=128"),
                ],
            )

            base = compare_bdn.load_benchmarks(base_dir)
            cand = compare_bdn.load_benchmarks(cand_dir)
            rows, _, _ = compare_bdn.compare_records(base, cand, 15.0, 5.0, 50.0)
            self.assertEqual(len(rows), 2)
            self.assertEqual([r.display_name for r in rows], [
                "XmlDomBench.DocumentRead [Items=1]",
                "XmlDomBench.DocumentRead [Items=128]",
            ])


if __name__ == "__main__":
    unittest.main()
