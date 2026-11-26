# Source author receipt

Status: complete (source staging only; compilation/runtime gate remains unrun).
Task: bounded same-fixture/four-operation immutable pre-move baseline.
Worktree: `/var/tmp/stx-p3-baselinebench01`
Head: `bf945fb697925383e4333b5a63094ded10736882`
UTC start: `2026-11-26T02:12:27Z`; checks ended: `2026-11-26T02:14:35Z`.
Self-model/effort: unknown/unobserved.

Owned additions only: `benchmarks/token-baseline/{stage.py,check.py,README.md,.gitignore,RECEIPT.md}`.
No candidate benchmark or production files changed. No commits, SDK invocations,
fetching, cleanup, delegation or timings.

Observed checks:
- `python3 -B benchmarks/token-baseline/check.py`: exit 0, exact historical tree/seven
  blobs verified; complete benchmark class body unchanged; missing binding rejected.
- `stage.py stage-sourcecheck-20261126T021415Z --fixture-sha256
  0b93143f1d25e50281b99be3aaf33bb0d5e40ebebb2e198b47433aab8ad6bf4f`: exit 0.
- Retained stage: `benchmarks/token-baseline/stage-sourcecheck-20261126T021415Z/`.
  Identity, original fixture, binding diff, historical bytes and isolated project retained,
  ignored as generated evidence rather than checked-in production copies.
- Python manifest/project inspection: exit 0; all **14** file hashes matched,
  seven explicit C# compile inputs; no project/package references. Initial display said
  13 files (a hardcoded label error); a separate count corrected it to 14.
- `git diff --check`: exit 0; status showed only the owned new directory.

All shell checks used RTK prefixes. Source checks do not establish compiler success,
actual historical target execution or calibrated performance readiness. Parent owns
fresh independent review, SDK authorization and same-mode runtime verification.
