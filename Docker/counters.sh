#!/bin/bash

# Run dotnet-counters against the in-container PlexCleaner process.
# The single-file tool needs a writable extract dir, and the app is PID 1 in the container.
# From the host, `docker exec -it "<container>" counters` opens a live monitor of the PlexCleaner.Process meter.
# Any arguments pass through to dotnet-counters, where `monitor` and `collect` need `-p 1` to name the process.

set -Eeuo pipefail

export DOTNET_BUNDLE_EXTRACT_BASE_DIR="${DOTNET_BUNDLE_EXTRACT_BASE_DIR:-/tmp}"

if [[ $# -eq 0 ]]; then
    # Without a terminal the monitor prints no metric, and it runs on after its client is gone.
    if [[ ! -t 0 || ! -t 1 ]]; then
        cat >&2 <<'EOF'
counters: the live monitor needs a terminal:
  docker exec -it "<container>" counters
To save a short sample without a terminal:
  docker exec "<container>" counters collect -p 1 --counters PlexCleaner.Process --duration 00:00:00:05 --format json -o /tmp/counters.json
  docker exec "<container>" cat /tmp/counters.json
EOF
        exit 1
    fi
    set -- monitor -p 1 --counters PlexCleaner.Process
fi

exec /dotnet-tools/dotnet-counters "$@"
