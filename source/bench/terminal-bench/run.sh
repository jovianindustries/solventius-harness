#!/usr/bin/env bash
set -euo pipefail

usage() {
    cat <<'EOF'
Runs Terminal-Bench through Harbor with solv (or the terminus-2 baseline). Run it inside WSL.

  run.sh -m <model> [options] [-- <more harbor run arguments>]

  -m <model>      model id as the server lists it (required)
  -d <dataset>    dataset (default: terminal-bench@2.0)
  -t <task>       one task from the registry, e.g. hello-world/hello-world (replaces -d)
  -i <name>       only tasks matching this name or glob (repeatable)
  -l <n>          at most n tasks
  -n <n>          trials at the same time (default: 1; one local GPU serves one request well)
  -k <n>          attempts per task (default: 1)
  -e <url>        model server root as a container sees it (default: http://host.docker.internal:11434/)
  -b              run the terminus-2 baseline with the same model instead of solv
  -o <dir>        jobs folder (default: ~/bench-jobs)
  -h              this help

Examples:
  run.sh -m qwen3.8-27b-living-room -t hello-world/hello-world
  run.sh -m qwen3.8-27b-living-room -l 3
  run.sh -m qwen3.8-27b-living-room -b -l 3
EOF
}

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
repo="$(cd "$here/../.." && pwd)"
model=""
dataset="terminal-bench@2.0"
task=""
includes=()
limit=""
concurrent=1
attempts=1
endpoint="http://host.docker.internal:11434/"
baseline=0
jobs="$HOME/bench-jobs"

while getopts "m:d:t:i:l:n:k:e:bo:h" opt; do
    case "$opt" in
        m) model="$OPTARG" ;;
        d) dataset="$OPTARG" ;;
        t) task="$OPTARG" ;;
        i) includes+=(-i "$OPTARG") ;;
        l) limit="$OPTARG" ;;
        n) concurrent="$OPTARG" ;;
        k) attempts="$OPTARG" ;;
        e) endpoint="$OPTARG" ;;
        b) baseline=1 ;;
        o) jobs="$OPTARG" ;;
        h) usage; exit 0 ;;
        *) usage; exit 1 ;;
    esac
done
shift $((OPTIND - 1))
[ "${1:-}" = "--" ] && shift

if [ -z "$model" ]; then
    echo "error: -m <model> is required." >&2
    usage
    exit 1
fi
if ! command -v harbor >/dev/null 2>&1; then
    echo "error: harbor not found. Install it: uv tool install harbor" >&2
    exit 1
fi
if ! docker info >/dev/null 2>&1; then
    echo "error: Docker is not reachable. Start Docker Desktop and turn on WSL integration for this distro." >&2
    exit 1
fi

source_args=(-d "$dataset")
[ -n "$task" ] && source_args=(-t "$task")
limit_args=()
[ -n "$limit" ] && limit_args=(-l "$limit")

if [ "$baseline" = 1 ]; then
    host_url="${endpoint/host.docker.internal/localhost}"
    agent_args=(-a terminus-2 -m "openai/$model" --base-url "${host_url%/}/v1")
    export OPENAI_API_KEY="${OPENAI_API_KEY:-none}"
    name="terminus2-$model-$(date +%Y%m%d-%H%M%S)"
else
    for folder in linux-x64 linux-x64-musl; do
        if [ ! -f "$repo/publish/bench/$folder/solv" ]; then
            echo "error: $repo/publish/bench/$folder/solv is missing. Run bench/terminal-bench/build.ps1 on Windows first." >&2
            exit 1
        fi
    done
    agent_args=(-a solv_agent:SolvAgent -m "$model" --ak "endpoint=$endpoint")
    export PYTHONPATH="$here${PYTHONPATH:+:$PYTHONPATH}"
    name="solv-$model-$(date +%Y%m%d-%H%M%S)"
fi
name="${name//\//_}"

mkdir -p "$jobs"
set -x
harbor run "${source_args[@]}" "${includes[@]}" "${limit_args[@]}" \
    "${agent_args[@]}" -n "$concurrent" -k "$attempts" \
    -o "$jobs" --job-name "$name" -y "$@"
