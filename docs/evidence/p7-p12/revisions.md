# Benchmark source revisions

The measured candidate is a local integration of nine independent PRs. Its Git tree is `93d1f06bb8628384b75532f3dae9df3101fbf0a0`. The local commit abbreviation `87a34ba` in the CSVs identifies this measurement. It is not a release tag.

| Stage | Product revision | Benchmark source |
|---|---|---|
| P4-R3 | [0fb3f61](https://github.com/ChaseDRedmon/System.Text.Xml/commit/0fb3f61) | Published .NET 10 DefaultJob |
| P9 | [3813ef9](https://github.com/ChaseDRedmon/System.Text.Xml/commit/3813ef9) | Published .NET 10 E2E |
| Prior | [f41d716](https://github.com/ChaseDRedmon/System.Text.Xml/commit/f41d7166c19e35ef300406a17dccbfe63131ecbe) | `f11b2b4` pipeline harness with product code from before #584, #548, #586, #585 and #587 (merge order) |
| Before P7/P12 | [f11b2b4](https://github.com/ChaseDRedmon/System.Text.Xml/commit/f11b2b47c57c547773fb96b993651ffe81dc36b8) | Same revision, after #587 merged |
| After P7/P12 | `87a34ba37800f73133cc7ad9381ab2d7c552c697` | Same combined tree, including the token callback correction |

The direct diagnostics also pair [c5c7766](https://github.com/ChaseDRedmon/System.Text.Xml/commit/c5c77666d7fac23a333483bc753743124b485144) with `f11b2b4` to isolate the group of changes between #585 and #587. They rerun the `f11b2b4` control when measuring the next pair.

## Reconstruct the combined tree

The [component receipts](components.csv) record the exact commits in application order and the SHA-256 of each binary Git patch relative to `f11b2b4`. Each component owns disjoint files. We checked each patch again at those same paths in the final tree. This allows a comparison even if PR head branches change. Fetch the listed commits first, for example via each PR's head ref. Use Python 3.11 or later for the [original patch format](../milestones/verification/README.md#why-a-fresh-clone-may-print-different-patch-hashes). From a clone with the commits available, give `candidate` a new path.

```bash
set -euo pipefail
source_root=$(git rev-parse --show-toplevel)
git worktree add --detach "$candidate" f11b2b47c57c547773fb96b993651ffe81dc36b8
(
  cd "$candidate"
  while IFS=, read -r pr rev sha; do
    if [[ "$pr" == pull_request ]]; then continue; fi
    patch=$(python3 -I -B "$source_root/docs/evidence/milestones/verification/patch.py" "$PWD" \
      f11b2b47c57c547773fb96b993651ffe81dc36b8 "$rev" | sha256sum | cut -d ' ' -f 1)
    test "$patch" = "$sha"
    git cherry-pick "$rev"
  done < "$source_root/docs/evidence/p7-p12/components.csv"
  test "$(git rev-parse 'HEAD^{tree}')" = 93d1f06bb8628384b75532f3dae9df3101fbf0a0
)
```

The [integration hashes](host-shas.csv) identify the measured Release assemblies. A different checkout path or commit can change binaries. Each comparison checks the producing project's bytes against its own host copy and original measurement receipt. Analyzer rows identify the generator build output. The CoreWCF solution configuration fix in [#600](https://github.com/ChaseDRedmon/System.Text.Xml/pull/600) also has [copy checks](solution-hashes.csv) for Debug and Release. The earlier pipeline harnesses were built directly.
