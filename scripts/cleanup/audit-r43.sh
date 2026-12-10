#!/usr/bin/env bash
# Cleanup after audit round 43 (ccc fix lanes, two review-fix branches), 2026-12-10.
# Dry run by default. --execute removes the leftover worktree (git refuses a dirty one) and deletes
# merged branches (git branch -d refuses unmerged ones). --delete-scratch also deletes the
# untracked round-43 scratch under tmp/ (the batch scripts in tmp/ci-audit are reused per round).
set -euo pipefail

execute=0 del_scratch=0
for a in "$@"; do
  case "$a" in
    -e|--execute) execute=1 ;;
    --delete-scratch) del_scratch=1 ;;
    *) echo "unknown flag: $a" >&2; exit 2 ;;
  esac
done

repo="$(git rev-parse --show-toplevel)"
cd "$repo"
failed=0

if [ "$(git branch --show-current)" != "dev" ]; then
  echo "refuse: run from the dev checkout"; [ "$execute" = 1 ] && exit 1 || exit 0
fi

run() { if [ "$execute" = 1 ]; then "$@" || { echo "  refused: left alone"; failed=1; }; else echo "would: $*"; fi; }

echo "== 1. worktrees"
for w in; do
  if git worktree list --porcelain | grep -qF "worktree $repo/$w"; then run git worktree remove "$w"; else echo "skip: $w not a worktree"; fi
done

echo "== 2. branches"
for b in fix/audit-r43 fix/audit-r43-core1 fix/audit-r43-core1-a fix/audit-r43-ext fix/audit-r43-fluent \
         fix/audit-r42-f29-placeholders fix/review-2026-12-10-1 fix/review-2026-12-10-2 chore/release-rc6; do
  if git rev-parse --verify --quiet "refs/heads/$b" >/dev/null; then run git branch -d "$b"; else echo "skip: $b gone"; fi
done

echo "== 3. untracked scratch (needs --delete-scratch)"
for p in tmp/ci-audit/r43-build.log tmp/ci-audit/r43-test.log; do
  [ -e "$p" ] || { echo "skip: $p absent"; continue; }
  if git ls-files --error-unmatch -- "$p" >/dev/null 2>&1; then
    echo "refuse: $p is tracked by git. Propose it as a commit instead. Left alone."; failed=1; continue
  fi
  if [ "$del_scratch" = 1 ] && [ "$execute" = 1 ]; then rm -rf "$p"; else echo "kept: $p (pass -e --delete-scratch)"; fi
done

echo "== state"
git worktree list
git branch --list
[ "$execute" = 1 ] && [ "$failed" = 1 ] && exit 1
exit 0
# Mirror branches pushed by ccc-offload (boomerang remote), listed only; delete them by hand on GitHub:
#   fix/audit-r42-f29-placeholders fix/audit-r43-core1 fix/audit-r43-ext fix/audit-r43-fluent
