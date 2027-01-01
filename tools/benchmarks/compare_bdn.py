#!/usr/bin/env python3
"""Compare two BenchmarkDotNet JSON artifact directories and emit a Markdown diff report.

Exit codes:
  0: Comparison succeeded with no regressions (or --fail-on-regression not set).
  1: Regressions exceeded configured thresholds and --fail-on-regression was set.
  2: Zero matched benchmarks found between baseline and candidate (fail-closed).
"""

from __future__ import annotations

import argparse
import json
import math
import sys
from dataclasses import dataclass
from pathlib import Path


@dataclass(frozen=True)
class BenchmarkRecord:
    key: str
    display_name: str
    mean_ns: float
    std_err_ns: float | None
    alloc_bytes: float | None


@dataclass(frozen=True)
class ComparisonRow:
    key: str
    display_name: str
    base_mean_ns: float
    cand_mean_ns: float
    mean_delta_pct: float
    base_alloc_bytes: float | None
    cand_alloc_bytes: float | None
    alloc_delta_pct: float | None
    mean_regressed: bool
    alloc_regressed: bool
    mean_improved: bool
    alloc_improved: bool

    @property
    def is_regression(self) -> bool:
        return self.mean_regressed or self.alloc_regressed

    @property
    def is_improvement(self) -> bool:
        return not self.is_regression and (self.mean_improved or self.alloc_improved)


def discover_report_files(root: Path) -> list[Path]:
    """Find BenchmarkDotNet JSON report files, preferring *-report-full.json over *-report-brief.json."""
    if not root.exists():
        return []
    full_reports = sorted(root.rglob("*-report-full.json"))
    if full_reports:
        return full_reports
    return sorted(root.rglob("*-report-brief.json"))


def load_benchmarks(root: Path) -> dict[str, BenchmarkRecord]:
    records: dict[str, BenchmarkRecord] = {}
    for report_path in discover_report_files(root):
        with report_path.open("r", encoding="utf-8") as fh:
            payload = json.load(fh)
        for entry in payload.get("Benchmarks", []):
            full_name = entry.get("FullName")
            if not isinstance(full_name, str) or not full_name:
                continue
            stats = entry.get("Statistics")
            if not isinstance(stats, dict):
                continue
            mean_val = stats.get("Mean")
            if not isinstance(mean_val, (int, float)) or not math.isfinite(mean_val):
                continue
            std_err_raw = stats.get("StandardError")
            std_err = (
                float(std_err_raw)
                if isinstance(std_err_raw, (int, float)) and math.isfinite(std_err_raw)
                else None
            )
            memory = entry.get("Memory")
            alloc_bytes: float | None = None
            if isinstance(memory, dict):
                raw_alloc = memory.get("BytesAllocatedPerOperation")
                if isinstance(raw_alloc, (int, float)) and math.isfinite(raw_alloc):
                    alloc_bytes = float(raw_alloc)

            params_raw = entry.get("Parameters")
            params = params_raw.strip() if isinstance(params_raw, str) else ""
            key = f"{full_name}|{params}" if params and params not in full_name else full_name
            display = format_display_name(entry, full_name)
            records[key] = BenchmarkRecord(
                key=key,
                display_name=display,
                mean_ns=float(mean_val),
                std_err_ns=std_err,
                alloc_bytes=alloc_bytes,
            )
    return records


def format_display_name(entry: dict[str, object], full_name: str) -> str:
    type_name = entry.get("Type")
    method_name = entry.get("Method")
    params = entry.get("Parameters")
    if isinstance(type_name, str) and isinstance(method_name, str):
        base = f"{type_name}.{method_name}"
        if isinstance(params, str) and params.strip():
            return f"{base} [{params.strip()}]"
        return base
    return full_name


def compare_records(
    baseline: dict[str, BenchmarkRecord],
    candidate: dict[str, BenchmarkRecord],
    mean_threshold_pct: float,
    alloc_threshold_pct: float,
    min_abs_ns: float,
) -> tuple[list[ComparisonRow], list[str], list[str]]:
    matched_keys = sorted(set(baseline.keys()) & set(candidate.keys()))
    only_baseline = sorted(set(baseline.keys()) - set(candidate.keys()))
    only_candidate = sorted(set(candidate.keys()) - set(baseline.keys()))

    rows: list[ComparisonRow] = []
    for key in matched_keys:
        b = baseline[key]
        c = candidate[key]
        mean_abs_delta = c.mean_ns - b.mean_ns
        if b.mean_ns > 0.0:
            mean_delta_pct = (mean_abs_delta / b.mean_ns) * 100.0
        elif c.mean_ns == 0.0:
            mean_delta_pct = 0.0
        else:
            mean_delta_pct = float("inf")

        mean_regressed = mean_delta_pct > mean_threshold_pct and mean_abs_delta >= min_abs_ns
        mean_improved = mean_delta_pct < -mean_threshold_pct and (-mean_abs_delta) >= min_abs_ns

        alloc_delta_pct: float | None = None
        alloc_regressed = False
        alloc_improved = False
        if b.alloc_bytes is not None and c.alloc_bytes is not None:
            if b.alloc_bytes == 0.0:
                if c.alloc_bytes > 0.0:
                    alloc_delta_pct = float("inf")
                    alloc_regressed = True
                else:
                    alloc_delta_pct = 0.0
            else:
                alloc_delta_pct = ((c.alloc_bytes - b.alloc_bytes) / b.alloc_bytes) * 100.0
                alloc_regressed = alloc_delta_pct > alloc_threshold_pct
                alloc_improved = alloc_delta_pct < -alloc_threshold_pct

        rows.append(
            ComparisonRow(
                key=key,
                display_name=c.display_name,
                base_mean_ns=b.mean_ns,
                cand_mean_ns=c.mean_ns,
                mean_delta_pct=mean_delta_pct,
                base_alloc_bytes=b.alloc_bytes,
                cand_alloc_bytes=c.alloc_bytes,
                alloc_delta_pct=alloc_delta_pct,
                mean_regressed=mean_regressed,
                alloc_regressed=alloc_regressed,
                mean_improved=mean_improved,
                alloc_improved=alloc_improved,
            )
        )

    return rows, only_baseline, only_candidate


def format_duration(ns: float) -> str:
    if ns >= 1_000_000.0:
        return f"{ns / 1_000_000.0:,.2f} ms"
    if ns >= 1_000.0:
        return f"{ns / 1_000.0:,.2f} us"
    return f"{ns:,.1f} ns"


def format_bytes(val: float | None) -> str:
    if val is None:
        return "n/a"
    if val >= 1024.0 * 1024.0:
        return f"{val / (1024.0 * 1024.0):,.2f} MB"
    if val >= 1024.0:
        return f"{val / 1024.0:,.2f} KB"
    return f"{int(round(val)):,} B"


def format_pct(delta_pct: float | None) -> str:
    if delta_pct is None:
        return "n/a"
    if math.isinf(delta_pct):
        return "+inf%" if delta_pct > 0 else "-inf%"
    return f"{delta_pct:+.1f}%"


def render_markdown(
    rows: list[ComparisonRow],
    only_baseline: list[str],
    only_candidate: list[str],
    baseline_label: str,
    candidate_label: str,
    mean_threshold_pct: float,
    alloc_threshold_pct: float,
    min_abs_ns: float,
) -> str:
    regressions = [r for r in rows if r.is_regression]
    improvements = [r for r in rows if r.is_improvement]

    lines: list[str] = [
        f"## BenchmarkDotNet Regression Report (`{baseline_label}` -> `{candidate_label}`)",
        "",
        (
            f"- **Matched benchmarks:** `{len(rows)}` | "
            f"**Regressions:** `{len(regressions)}` | "
            f"**Improvements:** `{len(improvements)}`"
        ),
        (
            f"- **Thresholds:** latency `> +{mean_threshold_pct:.1f}%` "
            f"(and `>= +{min_abs_ns:.0f} ns`), "
            f"allocations `> +{alloc_threshold_pct:.1f}%` (or any `0 B -> >0 B` transition)"
        ),
        "",
        f"| Benchmark | `{baseline_label}` Mean | `{candidate_label}` Mean | Mean Delta | `{baseline_label}` Alloc | `{candidate_label}` Alloc | Alloc Delta | Status |",
        "| --- | ---: | ---: | ---: | ---: | ---: | ---: | --- |",
    ]

    for row in rows:
        if row.is_regression:
            reasons: list[str] = []
            if row.mean_regressed:
                reasons.append("latency")
            if row.alloc_regressed:
                reasons.append("alloc")
            status = f"REGRESSION ({', '.join(reasons)})"
        elif row.is_improvement:
            status = "IMPROVED"
        else:
            status = "OK"

        escaped_name = row.display_name.replace("|", "\\|")
        lines.append(
            f"| `{escaped_name}` | {format_duration(row.base_mean_ns)} | "
            f"{format_duration(row.cand_mean_ns)} | {format_pct(row.mean_delta_pct)} | "
            f"{format_bytes(row.base_alloc_bytes)} | {format_bytes(row.cand_alloc_bytes)} | "
            f"{format_pct(row.alloc_delta_pct)} | {status} |"
        )

    if only_baseline or only_candidate:
        lines.extend(["", "### Unmatched Benchmarks", ""])
        if only_baseline:
            lines.append(f"- **Only in `{baseline_label}` ({len(only_baseline)}):**")
            for name in only_baseline[:20]:
                lines.append(f"  - `{name}`")
        if only_candidate:
            lines.append(f"- **Only in `{candidate_label}` ({len(only_candidate)}):**")
            for name in only_candidate[:20]:
                lines.append(f"  - `{name}`")

    lines.append("")
    return "\n".join(lines)


def build_arg_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(
        description="Compare two BenchmarkDotNet JSON artifact directories."
    )
    parser.add_argument("--baseline-dir", required=True, type=Path)
    parser.add_argument("--candidate-dir", required=True, type=Path)
    parser.add_argument("--baseline-label", default="baseline")
    parser.add_argument("--candidate-label", default="candidate")
    parser.add_argument("--mean-threshold-pct", type=float, default=15.0)
    parser.add_argument("--alloc-threshold-pct", type=float, default=5.0)
    parser.add_argument("--min-abs-ns", type=float, default=50.0)
    parser.add_argument("--fail-on-regression", action="store_true")
    parser.add_argument("--output", type=Path, default=None)
    return parser


def main(argv: list[str] | None = None) -> int:
    args = build_arg_parser().parse_args(argv)
    baseline = load_benchmarks(args.baseline_dir)
    candidate = load_benchmarks(args.candidate_dir)

    rows, only_baseline, only_candidate = compare_records(
        baseline,
        candidate,
        mean_threshold_pct=args.mean_threshold_pct,
        alloc_threshold_pct=args.alloc_threshold_pct,
        min_abs_ns=args.min_abs_ns,
    )

    if not rows:
        msg = (
            f"ERROR: Zero matched benchmarks between baseline ({len(baseline)} found in {args.baseline_dir}) "
            f"and candidate ({len(candidate)} found in {args.candidate_dir})."
        )
        print(msg, file=sys.stderr)
        return 2

    markdown = render_markdown(
        rows=rows,
        only_baseline=only_baseline,
        only_candidate=only_candidate,
        baseline_label=args.baseline_label,
        candidate_label=args.candidate_label,
        mean_threshold_pct=args.mean_threshold_pct,
        alloc_threshold_pct=args.alloc_threshold_pct,
        min_abs_ns=args.min_abs_ns,
    )

    if args.output is not None:
        args.output.parent.mkdir(parents=True, exist_ok=True)
        args.output.write_text(markdown, encoding="utf-8")
    print(markdown)

    has_regressions = any(r.is_regression for r in rows)
    if has_regressions and args.fail_on_regression:
        return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
