#!/bin/bash

set -Eeuo pipefail

usage() {
    cat <<'EOF'
Usage: integration-test.sh IMAGE WORKDIR
Runs the image's /Test/test.sh under dotnet-coverage over a synthetic corpus plus the Matroska test files.
Then runs the app as PID 1, ends it with SIGTERM, and checks for status 143 and the logged signal line.
Then processes the track selection cases of RegressionTests/synthetic/track_selection.py.
Then checks every file's process result against RegressionTests/synthetic/expected-results.json,
and the tracks each track selection case kept against the case.

IMAGE is a PlexCleaner image tag, such as a local build of this checkout.
WORKDIR must not exist, and receives the media, the results, the log, and the coverage report:
  WORKDIR/out/image.xml     Cobertura report, source paths under /Builder
  WORKDIR/out/Results.json  process results
  WORKDIR/out/PlexCleaner.log
  WORKDIR/tracks            processed track selection cases, with an mkvmerge JSON file each
  WORKDIR/tracks.log        log of processing them

Requires docker, python3, and the restored local .NET tools, from: dotnet tool restore
Exits 0 on success, 64 for a refused argument, and another non-zero status when the run fails.
EOF
}

Refused=0

Refuse() {
    echo "$1" >&2
    Refused=1
    exit 64
}

RunChild() {
    local Status=0
    "$@" <&0 &
    wait "$!" || Status=$?
    return "$Status"
}

Container=""
OnExit() {
    local Status=$?
    if [[ -n "$Container" ]]; then
        docker rm --force "$Container" >&2 || :
    fi
    if ((Status == 64 && Refused == 0)); then
        exit 1
    fi
}

OnSignal() {
    trap '' INT TERM
    local pids=() left=() i
    mapfile -t pids < <(jobs -pr)
    if ((${#pids[@]})); then
        kill -s TERM "${pids[@]}" 2>/dev/null || :
        for ((i = 0; i < 100; i++)); do
            kill -0 "${pids[@]}" 2>/dev/null || break
            sleep 0.1 || :
        done
        mapfile -t left < <(jobs -pr)
        if ((${#left[@]})); then
            kill -s KILL "${left[@]}" 2>/dev/null || :
        fi
        wait "${pids[@]}" || :
    fi
    echo "integration-test.sh: interrupted by SIG$1" >&2
    trap - "$1"
    kill -s "$1" "$$" || :
    exit "$2"
}

trap OnExit EXIT
trap 'OnSignal INT 130' INT
trap 'OnSignal TERM 143' TERM

case "${1-}" in
-h | --help)
    if [[ $# -ne 1 ]]; then
        Refuse "integration-test.sh: unknown argument: $2, see --help"
    fi
    usage
    exit 0
    ;;
esac
for arg in "$@"; do
    if [[ "$arg" == -* ]]; then
        Refuse "integration-test.sh: unknown option: $arg, see --help"
    fi
done
if [[ $# -gt 2 ]]; then
    Refuse "integration-test.sh: unknown argument: $3, see --help"
fi
if [[ $# -ne 2 ]]; then
    Refuse "integration-test.sh: expected IMAGE and WORKDIR, see --help"
fi
image="$1"
work="$2"
if [[ -e "$work" ]]; then
    Refuse "integration-test.sh: $work exists, give a new directory"
fi

repo="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
# Pinned, so the expected results do not move with the upstream repository.
matroska_commit=e6965e5ca666322ed93e2748a10a4f132309e005

version="$(python3 -c 'import json, sys; print(json.load(open(sys.argv[1]))["tools"]["dotnet-coverage"]["version"])' "$repo/.config/dotnet-tools.json")"
tool_dir="${NUGET_PACKAGES:-$HOME/.nuget/packages}/dotnet-coverage/$version"
tool_dll=""
if [[ -d "$tool_dir" ]]; then
    tool_dll="$(find "$tool_dir" -name dotnet-coverage.dll -print -quit)"
fi
if [[ -z "$tool_dll" ]]; then
    echo "integration-test.sh: dotnet-coverage $version is not restored, run: dotnet tool restore" >&2
    exit 1
fi

mkdir -p "$work/media" "$work/out" "$work/tracks"
work="$(cd "$work" && pwd)"

name="plexcleaner-integration-$$"
if docker container inspect "$name" >/dev/null 2>&1; then
    echo "integration-test.sh: the container $name already exists" >&2
    exit 1
fi
Container="$name"

# The image has no python3, so a root throwaway container adds it, then returns the media to the caller.
# shellcheck disable=SC2016 # The container's shell expands the variables, not this one.
RunChild docker run --init --rm --name "$Container" --env OWNER="$(id -u):$(id -g)" --env MATROSKA_COMMIT="$matroska_commit" \
    --volume "$repo/RegressionTests/synthetic:/synthetic:ro" --volume "$work/media:/media" \
    --volume "$work/tracks:/tracks" --entrypoint /bin/bash "$image" -c '
set -Eeuo pipefail
trap "chown -R \"\$OWNER\" /media /tracks" EXIT
apt-get update -qq
apt-get install -y -qq --no-install-recommends python3 >/dev/null
python3 -B /synthetic/synthesize.py --corpus /media
python3 -B /synthetic/track_selection.py --build /tracks
wget -q -O /tmp/matroska.zip "https://github.com/ietf-wg-cellar/matroska-test-files/archive/$MATROSKA_COMMIT.zip"
7z e -bd -aoa -o/media /tmp/matroska.zip "*.mkv" -r >/dev/null
'

# RegisterInvalidFiles writes to the settings file, so the run gets a copy.
cp "$repo/Docker/PlexCleaner.coverage.json" "$work/out/PlexCleaner.json"
RunChild docker run --rm --name "$Container" --user "$(id -u):$(id -g)" --env HOME=/tmp --env DOTNET_COVERAGE_TELEMETRY_OPTOUT=1 \
    --volume "$(dirname "$tool_dll"):/dotnet-coverage:ro" --volume "$work/media:/Test/Media" \
    --volume "$work/out:/tmp/PlexCleaner-Test" --volume "$work/out/PlexCleaner.json:/Test/PlexCleaner.json" \
    --entrypoint dotnet "$image" /dotnet-coverage/dotnet-coverage.dll \
    collect --output-format cobertura --output /tmp/PlexCleaner-Test/image.xml /Test/test.sh
if [[ ! -s "$work/out/image.xml" ]]; then
    echo "integration-test.sh: dotnet-coverage wrote no coverage report" >&2
    exit 1
fi

mkdir -p "$work/signal/media"
cp "$repo/Docker/PlexCleaner.coverage.json" "$work/signal/PlexCleaner.json"
RunChild docker run --detach --name "$Container" --user "$(id -u):$(id -g)" --env HOME=/tmp \
    --volume "$work/signal/media:/Test/Media" --volume "$work/signal/PlexCleaner.json:/Test/PlexCleaner.json" \
    --entrypoint /PlexCleaner/PlexCleaner "$image" monitor --settingsfile /Test/PlexCleaner.json --mediafiles /Test/Media
started=0
for ((attempt = 0; attempt < 120; attempt++)); do
    logs="$(docker logs "$Container" 2>&1)"
    if [[ "$logs" == *"Monitoring folders"* ]]; then
        started=1
        break
    fi
    sleep 1
done
if ((started == 0)); then
    echo "integration-test.sh: the PID 1 run did not start monitoring within 120 seconds" >&2
    echo "$logs" >&2
    exit 1
fi
RunChild docker kill --signal TERM "$Container"
if ! RunChild timeout 60 docker wait "$Container" >"$work/signal/status"; then
    echo "integration-test.sh: the PID 1 run did not exit within 60 seconds of SIGTERM" >&2
    docker logs "$Container" >&2
    exit 1
fi
signal_status="$(<"$work/signal/status")"
signal_logs="$(docker logs "$Container" 2>&1)"
if [[ "$signal_status" != "143" || "$signal_logs" != *"Operation interrupted : SIGTERM"* ]]; then
    echo "integration-test.sh: the PID 1 run exited with $signal_status, expected 143 and a logged SIGTERM line" >&2
    echo "$signal_logs" >&2
    exit 1
fi
RunChild docker rm "$Container"

failed=0
cp "$repo/Docker/PlexCleaner.coverage.json" "$work/tracks.json"
# shellcheck disable=SC2016 # The container's shell expands the variables, not this one.
RunChild docker run --init --rm --name "$Container" --user "$(id -u):$(id -g)" --env HOME=/tmp \
    --volume "$work/tracks:/Test/Media" --volume "$work/tracks.json:/Test/PlexCleaner.json" \
    --entrypoint /bin/bash "$image" -c '
set -Eeuo pipefail
/PlexCleaner/PlexCleaner process --settingsfile /Test/PlexCleaner.json --mediafiles /Test/Media
for file in /Test/Media/*.mkv; do
    mkvmerge -J "$file" >"${file%.mkv}.json"
done
' >"$work/tracks.log" || {
        echo "integration-test.sh: processing the track selection cases failed" >&2
        cat "$work/tracks.log" >&2
        failed=1
    }
Container=""

python3 "$repo/RegressionTests/synthetic/track_selection.py" --check "$work/tracks" || failed=1
python3 "$repo/RegressionTests/check_results.py" \
    --expected "$repo/RegressionTests/synthetic/expected-results.json" --results "$work/out/Results.json" || failed=1
if ((failed)); then
    exit 1
fi
