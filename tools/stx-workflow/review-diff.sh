#!/usr/bin/env bash
# Read-only receipt for a quiescent candidate; does not lock out concurrent edits.
set -euo pipefail

fail() { printf 'review-diff: %s\n' "$*" >&2; exit 1; }
if (( $# < 2 || $# > 3 )); then
    printf 'Usage: review-diff.sh WORKTREE FULL_BASE_COMMIT [EXPECTED_SHA256]\n' >&2
    exit 2
fi

worktree=$1
base=$2
expected=${3-}
[[ $base =~ ^([[:xdigit:]]{40}|[[:xdigit:]]{64})$ ]] || fail 'base must be a full literal 40/64 hex commit ID'
if (( $# == 3 )); then
    [[ $expected =~ ^[[:xdigit:]]{64}$ ]] || fail 'expected SHA-256 must be 64 hex digits'
fi
base=$(printf '%s' "$base" | tr 'A-F' 'a-f')
expected=$(printf '%s' "$expected" | tr 'A-F' 'a-f')

# Avoid optional index writes and filesystem-monitor hooks during inspection.
export GIT_OPTIONAL_LOCKS=0
repo_git() { git --no-pager -C "$worktree" -c core.fsmonitor=false -c core.hooksPath=/dev/null "$@"; }
[[ $(repo_git rev-parse --is-inside-work-tree) == true ]] || fail 'not a worktree'
worktree=$(repo_git rev-parse --show-toplevel)
[[ $(repo_git rev-parse --verify "$base^{commit}") == "$base" ]] || fail 'base is not a commit'
head=$(repo_git rev-parse --verify HEAD)
repo_git merge-base --is-ancestor "$base" "$head" || fail 'base is not an ancestor of HEAD'
untracked=$(repo_git ls-files --others --exclude-standard)
[[ -z $untracked ]] || fail 'untracked nonignored files exist; stage intended new files first'
[[ -z $(repo_git ls-files --unmerged) ]] || fail 'unresolved index entries'
repo_git diff --no-ext-diff --no-textconv --check "$base"
if repo_git diff --no-ext-diff --no-textconv --quiet "$base"; then
    fail 'tracked diff from base is empty'
else
    result=$?
    (( result == 1 )) || fail 'cannot inspect tracked diff'
fi

# Hash the raw stream: no path arguments, text capture or newline conversion.
if command -v sha256sum >/dev/null 2>&1; then
    digest=$(repo_git diff --no-ext-diff --no-textconv --binary "$base" | sha256sum)
elif command -v shasum >/dev/null 2>&1; then
    digest=$(repo_git diff --no-ext-diff --no-textconv --binary "$base" | shasum -a 256)
else
    fail 'sha256sum or shasum is required'
fi
digest=${digest%% *}
[[ -z $expected || $digest == "$expected" ]] || fail "SHA-256 mismatch: expected $expected, actual $digest"

state=$(repo_git status --porcelain --untracked-files=no)
if [[ -n $state ]]; then
    state='dirty worktree (tracked staged/unstaged candidate, not just HEAD)'
else
    state='clean worktree (committed HEAD candidate)'
fi
printf 'base: %s\nhead: %s\nsha256: %s\nstate: %s\n' "$base" "$head" "$digest" "$state"
