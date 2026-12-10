#!/usr/bin/env bash
# Cleanup after audit round 41 (58 findings, CI fixes, sqlite3 CLI tree kill, ccc offload), 2026-12-10.
# Dry run by default. --execute removes the leftover worktree (git refuses a dirty one) and deletes
# merged branches (git branch -d refuses unmerged ones). --delete-scratch also deletes the
# untracked round-41 scratch under tmp/. fix/ci-green-2026-12 is left alone: PR #69 uses it.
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
for w in .worktrees/chore-boomerang-mirror; do
  if git worktree list --porcelain | grep -qF "worktree $repo/$w"; then run git worktree remove "$w"; else echo "skip: $w not a worktree"; fi
done

echo "== 2. branches"
for b in chore/worker-r41-core-a chore/worker-r41-ext chore/worker-r41-fluent \
         fix/audit-r41 fix/audit-r41-core-b fix/audit-r41-f54-followup fix/sqlite-cli-kill-tree \
         fix/sqlite-cli-bom fix/sqlite-cli-stdin-close fix/deps-same-major chore/deps-2026-12 \
         chore/boomerang-mirror fix/review-2026-12-10-1 fix/aot-sqlclient-8; do
  if git rev-parse --verify --quiet "refs/heads/$b" >/dev/null; then run git branch -d "$b"; else echo "skip: $b gone"; fi
done

echo "== 3. untracked scratch (needs --delete-scratch)"
for p in tmp/ci-audit tmp/ccc tmp/review-r41; do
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
