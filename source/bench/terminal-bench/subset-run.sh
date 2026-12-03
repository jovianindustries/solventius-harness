#!/usr/bin/env bash
set -uo pipefail

model="${1:-qwen3.8-27b-gwint}"
attempts="${2:-2}"

if [ "$model" = "-h" ]; then
    echo "TB 2.0 subset run (tasks in subset.txt) with solv on a local model, one trial at a time. Run inside WSL."
    echo "  subset-run.sh [model (default qwen3.8-27b-gwint)] [attempts per task (default 2)]"
    echo "Log: ~/bench-jobs/subset-run.log   Result: ~/bench-jobs/subset-compare.txt"
    exit 0
fi

export PATH="$HOME/.local/bin:$PATH"
here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
jobs=~/bench-jobs
log="$jobs/subset-run.log"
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

includes=()
while read -r task; do
    [ -n "$task" ] && includes+=(-i "$task")
done < "$here/subset.txt"

safe="${model//\//_}"
previous=$(ls -dt "$jobs"/solv-"$safe"-*/ 2>/dev/null | head -1)

say "solv subset run ($model, $((${#includes[@]} / 2)) tasks, $attempts attempts, 1 at a time)"
bash "$here/run.sh" -m "$model" "${includes[@]}" -n 1 -k "$attempts" -o "$jobs" -- -r 2 --retry-include RuntimeError -q 2>&1 | clean

latest=$(ls -dt "$jobs"/solv-"$safe"-*/ 2>/dev/null | head -1)
say "compare (A = this run, B = ${previous:-none})"
if [ -n "$previous" ] && [ "$previous" != "$latest" ]; then
    python3 "$here/compare.py" "$latest" "$previous" 2>&1 | tee "$jobs/subset-compare.txt" | tee -a "$log"
else
    python3 "$here/compare.py" "$latest" 2>&1 | tee "$jobs/subset-compare.txt" | tee -a "$log"
fi
say "finished"
