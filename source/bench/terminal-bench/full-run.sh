#!/usr/bin/env bash
set -uo pipefail

model="${1:-qwen3.8-27b-gwint}"
context="${2:-65536}"
parallel="${3:-4}"

if [ "$model" = "-h" ]; then
    echo "Full TB 2.0 comparison: pull images, solv, terminus-2 baseline, compare. Run inside WSL."
    echo "  full-run.sh [model (default qwen3.8-27b-gwint)] [context size (default 65536)] [parallel trials (default 4)]"
    echo "Log: ~/bench-jobs/full-run.log   Result: ~/bench-jobs/compare.txt"
    exit 0
fi

export PATH="$HOME/.local/bin:$PATH"
here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
jobs=~/bench-jobs
log="$jobs/full-run.log"
mkdir -p "$jobs"
: > "$log"
say() { echo "[$(date '+%F %T')] $*" | tee -a "$log"; }
clean() { sed 's/\x1b\[[0-9;]*m//g' | grep -vE "━" | tail -40 | tee -a "$log"; }

if ! docker info >/dev/null 2>&1; then
    say "starting Docker Desktop"
    "/mnt/c/Program Files/Docker/Docker/Docker Desktop.exe" >/dev/null 2>&1 &
    for _ in $(seq 1 60); do docker info >/dev/null 2>&1 && break; sleep 5; done
    docker info >/dev/null 2>&1 || { say "error: Docker did not start"; exit 1; }
fi

say "pull images"
bash "$here/pull-images.sh" terminal-bench@2.0 4 2>&1 | grep -E "images|FAIL|done:" | tee -a "$log"

say "solv full run ($model, $parallel at a time)"
bash "$here/run.sh" -m "$model" -n "$parallel" -k 1 -o "$jobs" -- --ak "context_size=$context" -r 2 --retry-include RuntimeError -q 2>&1 | clean

say "terminus-2 baseline ($model, $parallel at a time)"
bash "$here/run.sh" -m "$model" -b -n "$parallel" -k 1 -o "$jobs" -- -r 2 --retry-include RuntimeError -q 2>&1 | clean

say "compare"
safe="${model//\//_}"
a=$(ls -dt "$jobs"/solv-"$safe"-*/ 2>/dev/null | head -1)
b=$(ls -dt "$jobs"/terminus2-"$safe"-*/ 2>/dev/null | head -1)
if [ -n "$a" ] && [ -n "$b" ]; then
    python3 "$here/compare.py" "$a" "$b" 2>&1 | tee "$jobs/compare.txt" | tee -a "$log"
else
    say "error: a job folder is missing (solv: ${a:-none}, terminus-2: ${b:-none})"
fi
say "finished"
