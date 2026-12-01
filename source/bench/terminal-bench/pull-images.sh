#!/usr/bin/env bash
set -uo pipefail

dataset="${1:-terminal-bench@2.0}"
parallel="${2:-4}"

if [ "${1:-}" = "-h" ]; then
    echo "Downloads a dataset's tasks and pulls all their Docker images, so a run does not wait on Docker Hub."
    echo "  pull-images.sh [dataset (default terminal-bench@2.0)] [parallel pulls (default 4)]"
    exit 0
fi

harbor download "$dataset" --cache >/dev/null || { echo "error: could not download $dataset" >&2; exit 1; }
list="$(mktemp)"
find ~/.cache/harbor/tasks -name task.toml -exec grep -h '^docker_image' {} + | sed 's/.*= *"\(.*\)"/\1/' | sort -u > "$list"
echo "$(wc -l < "$list") images"

pull() {
    for attempt in 1 2 3 4; do
        if docker pull -q "$1" >/dev/null 2>&1; then
            echo "ok   $1"
            return 0
        fi
        sleep $((attempt * 10))
    done
    echo "FAIL $1"
    return 1
}
export -f pull

xargs -P "$parallel" -I{} bash -c 'pull "$@"' _ {} < "$list" | tee /tmp/pull-images.log
failed=$(grep -c '^FAIL' /tmp/pull-images.log)
rm -f "$list"
echo "done: $failed failed"
[ "$failed" = 0 ]
