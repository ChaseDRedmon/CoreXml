#!/usr/bin/env python3
"""Build and optionally submit a GitHub Dependency Submission API v0 snapshot
from NuGet packages.lock.json files (stdlib only).

Used as the CI workaround for GitHub Dependency Graph / Dependabot blind spots
with NuGet Central Package Management (Directory.Packages.props) and transitive
dependencies.
"""

from __future__ import annotations

import argparse
import datetime as dt
import json
import pathlib
import re
import subprocess
import sys
import urllib.parse
from typing import Any

SKIP_DIRS = {".git", "bin", "obj", "artifacts", "target", ".bdn", "BenchmarkDotNet.Artifacts"}
DEV_DIR_PREFIXES = ("tests/", "benchmarks/", "tools/")
DEV_SRC_PROJECTS = {
    "corexml.analyzers",
    "corexml.codefixes",
    "corexml.internalanalyzers",
    "corexml.sourcegeneration",
}
DEV_ONLY_PACKAGES = {
    "meziantou.analyzer",
    "microsoft.codeanalysis.bannedapianalyzers",
    "microsoft.codeanalysis.publicapianalyzers",
    "microsoft.net.illink.tasks",
}
DETECTOR_NAME = "stx-nuget-lockfile-submission"
DETECTOR_VERSION = "1.0.0"
DETECTOR_URL = "https://github.com/ChaseDRedmon/CoreXml"


def make_purl(package_id: str, version: str) -> str:
    encoded_id = urllib.parse.quote(package_id, safe=".-_")
    encoded_ver = urllib.parse.quote(version, safe=".-_+")
    return f"pkg:nuget/{encoded_id}@{encoded_ver}"


def is_dev_project(rel_lock_path: str) -> bool:
    posix = rel_lock_path.replace("\\", "/")
    if any(posix.startswith(prefix) for prefix in DEV_DIR_PREFIXES):
        return True
    parts = posix.split("/")
    if len(parts) >= 2 and parts[0] == "src":
        return parts[1].lower() in DEV_SRC_PROJECTS
    return True


def iter_lock_files(root: pathlib.Path) -> list[pathlib.Path]:
    found: list[pathlib.Path] = []
    for path in root.rglob("packages.lock.json"):
        rel_parts = path.relative_to(root).parts
        if any(part in SKIP_DIRS for part in rel_parts):
            continue
        if path.is_file():
            found.append(path)
    return sorted(found, key=lambda p: p.relative_to(root).as_posix())


def _lookup_entry(entries_lower: dict[str, tuple[str, dict[str, Any]]], name: str) -> tuple[str, dict[str, Any]] | None:
    return entries_lower.get(name.lower())


def parse_lock_file(lock_path: pathlib.Path, rel_manifest_path: str) -> dict[str, Any]:
    data = json.loads(lock_path.read_text(encoding="utf-8"))
    lock_version = data.get("version") if isinstance(data, dict) else None
    if isinstance(lock_version, bool) or lock_version not in (1, 2):
        raise ValueError(f"{rel_manifest_path}: expected NuGet lock file version 1 or 2")
    deps_by_tfm = data.get("dependencies")
    if not isinstance(deps_by_tfm, dict):
        raise ValueError(f"{rel_manifest_path}: missing 'dependencies' object")

    project_is_dev = is_dev_project(rel_manifest_path)
    resolved: dict[str, dict[str, Any]] = {}
    edge_sets: dict[str, set[str]] = {}
    runtime_purls: set[str] = set()

    for tfm in sorted(deps_by_tfm.keys()):
        raw_entries = deps_by_tfm[tfm]
        if not isinstance(raw_entries, dict):
            continue

        entries_lower: dict[str, tuple[str, dict[str, Any]]] = {
            name.lower(): (name, entry)
            for name, entry in raw_entries.items()
            if isinstance(entry, dict)
        }

        # Determine which package PURLs are reachable from non-dev runtime roots in this TFM.
        tfm_runtime_names: set[str] = set()
        if not project_is_dev:
            stack: list[str] = []
            for name, entry in raw_entries.items():
                if not isinstance(entry, dict):
                    continue
                entry_type = entry.get("type")
                name_lower = name.lower()
                if entry_type == "Direct" and name_lower not in DEV_ONLY_PACKAGES:
                    stack.append(name_lower)
                elif entry_type == "Project" and name_lower not in DEV_SRC_PROJECTS:
                    stack.append(name_lower)
            visited: set[str] = set()
            while stack:
                cur_lower = stack.pop()
                if cur_lower in visited:
                    continue
                visited.add(cur_lower)
                found = entries_lower.get(cur_lower)
                if found is None:
                    continue
                cur_name, cur_entry = found
                if cur_entry.get("type") == "Project":
                    if cur_lower in DEV_SRC_PROJECTS:
                        continue
                else:
                    if cur_lower in DEV_ONLY_PACKAGES:
                        continue
                    tfm_runtime_names.add(cur_lower)
                child_deps = cur_entry.get("dependencies")
                if isinstance(child_deps, dict):
                    for child_name in child_deps:
                        child_lower = child_name.lower()
                        if child_lower not in visited:
                            stack.append(child_lower)

        for name in sorted(raw_entries.keys()):
            entry = raw_entries[name]
            if not isinstance(entry, dict):
                continue
            entry_type = entry.get("type")
            if entry_type == "Project":
                continue
            resolved_ver = entry.get("resolved")
            if not isinstance(resolved_ver, str) or not resolved_ver:
                raise ValueError(f"{rel_manifest_path} ({tfm}): package '{name}' missing 'resolved' version")

            purl = make_purl(name, resolved_ver)
            relationship = "direct" if entry_type == "Direct" else "indirect"

            if name.lower() in tfm_runtime_names:
                runtime_purls.add(purl)

            if purl not in resolved:
                resolved[purl] = {
                    "package_url": purl,
                    "relationship": relationship,
                    "scope": "development",
                    "dependencies": [],
                }
                edge_sets[purl] = set()
            elif relationship == "direct":
                resolved[purl]["relationship"] = "direct"

            child_deps = entry.get("dependencies")
            if isinstance(child_deps, dict):
                for child_name in child_deps:
                    child_found = _lookup_entry(entries_lower, child_name)
                    if child_found is None:
                        continue
                    canon_child_name, child_entry = child_found
                    if child_entry.get("type") == "Project":
                        continue
                    child_ver = child_entry.get("resolved")
                    if isinstance(child_ver, str) and child_ver:
                        edge_sets[purl].add(make_purl(canon_child_name, child_ver))

    for purl in resolved:
        resolved[purl]["dependencies"] = sorted(edge_sets[purl])
        if purl in runtime_purls:
            resolved[purl]["scope"] = "runtime"

    return {
        "name": rel_manifest_path,
        "file": {"source_location": rel_manifest_path},
        "resolved": dict(sorted(resolved.items())),
    }


def build_snapshot(
    root: pathlib.Path,
    sha: str,
    ref: str,
    job_id: str,
    correlator: str,
    scanned: str | None = None,
) -> dict[str, Any]:
    if not sha or not ref or not job_id or not correlator:
        raise ValueError("sha, ref, job_id, and correlator must be non-empty")
    lock_files = iter_lock_files(root)
    if not lock_files:
        raise ValueError(f"No packages.lock.json files found under {root}")

    manifests: dict[str, dict[str, Any]] = {}
    for lock_path in lock_files:
        rel_path = lock_path.relative_to(root).as_posix()
        manifests[rel_path] = parse_lock_file(lock_path, rel_path)

    if scanned is None:
        scanned = dt.datetime.now(dt.timezone.utc).replace(microsecond=0).isoformat().replace("+00:00", "Z")

    return {
        "version": 0,
        "sha": sha,
        "ref": ref,
        "job": {
            "id": str(job_id),
            "correlator": correlator,
        },
        "detector": {
            "name": DETECTOR_NAME,
            "version": DETECTOR_VERSION,
            "url": DETECTOR_URL,
        },
        "scanned": scanned,
        "manifests": manifests,
    }


_REPO_SLUG_RE = re.compile(r"^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$")


def submit_snapshot(repo: str, payload: bytes) -> None:
    if not _REPO_SLUG_RE.fullmatch(repo):
        raise ValueError(f"Invalid repo slug: {repo!r}")
    owner, name = repo.split("/", 1)
    if owner in (".", "..") or name in (".", ".."):
        raise ValueError(f"Invalid repo slug: {repo!r}")
    subprocess.run(
        ["gh", "api", "--method", "POST", f"repos/{repo}/dependency-graph/snapshots", "--input", "-"],
        input=payload,
        check=True,
    )


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="Build/submit GitHub Dependency Submission snapshot from NuGet lock files.")
    parser.add_argument("--root", type=pathlib.Path, default=pathlib.Path("."), help="Repository root directory.")
    parser.add_argument("--sha", required=True, help="Full git commit SHA.")
    parser.add_argument("--ref", required=True, help="Git ref (e.g. refs/heads/main).")
    parser.add_argument("--job-id", required=True, help="CI job or run identifier.")
    parser.add_argument("--correlator", required=True, help="Snapshot correlator.")
    parser.add_argument("--output", type=pathlib.Path, help="Optional path to write snapshot JSON.")
    parser.add_argument("--submit", action="store_true", help="Submit snapshot via gh api.")
    parser.add_argument("--repo", help="Target owner/repo slug (required with --submit).")
    args = parser.parse_args(argv)

    if args.submit and not args.repo:
        parser.error("--repo is required when --submit is specified")

    snapshot = build_snapshot(
        root=args.root.resolve(),
        sha=args.sha,
        ref=args.ref,
        job_id=args.job_id,
        correlator=args.correlator,
    )
    payload = (json.dumps(snapshot, indent=2) + "\n").encode("utf-8")

    if args.output:
        args.output.parent.mkdir(parents=True, exist_ok=True)
        args.output.write_bytes(payload)

    if args.submit:
        submit_snapshot(args.repo, payload)
        print(f"Submitted {len(snapshot['manifests'])} manifests to {args.repo}.")
    elif not args.output:
        sys.stdout.buffer.write(payload)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
