#!/bin/bash

# The corpus lives in the snapshotted dataset REGRESSION_CORPUS_DATASET, with full/ and reduced/ subsets.
# Each run provisions REGRESSION_TEST_DATASET as a zero-copy ZFS clone of the newest corpus snapshot.
# Rollbacks inside the run use the clone's @backup snapshot.
#
# Results go into a directory named after the image's "version" label, such as 3.20.7-g3235a8a055, so they stay comparable across versions.
# A reduced-corpus run appends -reduced to that directory name.
# Re-running the same build overwrites the files in that build's directory.
#
# The flow is:
#   1. Pull the image, unless the tag names a local image.
#   2. Read the build version from the image "version" label.
#   3. Create the version-named directory under this folder.
#   4. Copy the live PlexCleaner.json settings into the directory as a durable record.
#   5. Build the requested plugins from the matching source tag into the directory, except for a local image.
#   6. Write buildinfo.json with the image, the run timestamp, and every input a run comparison checks.
#   7. Run defaultsettings, provision the test dataset, run process, then run each plugin on the processed results.
#
# Settings file PlexCleaner.json is expected to use:
#   "UseSystem": true, "AutoUpdate": false, "RemoveUnwantedLanguageTracks": true,
#   "RemoveDuplicateTracks": true, "DeInterlace": true
#
# The image ships no plugin assembly, so the script builds each plugin from the matching source tag.
# That keeps the plugin API equal to the running image's.
# The build needs git and the .NET SDK on the host, and buildinfo.json needs jq.
# A local image, a missing tool, or an unresolvable tag skips the plugin run with a warning.

set -Eeuo pipefail

Usage() {
    cat <<'EOF'
Usage: regression-test.sh [quick|full] [tag] [full|reduced] [plugin...]
  quick    full-file scan as in production, remux and re-encode to short testsnippets (default)
  full     also remux and re-encode the complete media (slowest)
  tag      Docker image tag to test (default develop),
           or a local image reference holding a colon, such as plexcleaner:local, run without a pull
  corpus   full or reduced corpus subdirectory of the test clone to process (default full)
  plugin   registry plugin names to run after processing (default MatroskaHeaderCleanup)
Runs as root, since it clones and rolls back ZFS datasets.
sudo resets the environment, so pass the variables through, as in: sudo env REGRESSION_...=... TZ=... regression-test.sh

Required environment:
  REGRESSION_HOST_CONFIG       absolute host directory holding PlexCleaner.json and the per-version results
  REGRESSION_TEST_MEDIA        absolute host mountpoint of REGRESSION_TEST_DATASET
  REGRESSION_PLUGIN_BUILD_DIR  absolute host directory the plugins are cloned and built in
  REGRESSION_CORPUS_DATASET    snapshotted ZFS dataset holding the corpus
  REGRESSION_TEST_DATASET      ZFS dataset each run provisions as a clone of the newest corpus snapshot
  REGRESSION_THREAD_COUNT      parallel file-processing thread count
Optional environment:
  TZ                        time zone handed to the container
  REGRESSION_COVERAGE_TOOL  absolute host directory holding dotnet-coverage.dll, which runs
                            the process and plugin runs under coverage collection,
                            each writing a Cobertura coverage_<run>.xml beside its log
  REGRESSION_CRASH_DUMP     1 to write a .NET crash dump and crash report into the
                            version directory when a run ends on a fatal runtime error
The corpus tools in this directory also read REGRESSION_CORPUS_DIR and REGRESSION_SCRATCH_DIR, see README.md.
Exits 0 on success, and 64 when it refuses an argument or an unset or malformed variable before any change.
Any other non-zero status is a run that failed.
EOF
}

UnknownArgument() {
    echo "regression-test.sh: unknown argument: '$1'" >&2
    Usage >&2
    Refuse
}

Refused=0
Provisioned=0
PluginFailures=()

Refuse() {
    if (($#)); then
        echo "$1" >&2
    fi
    Refused=1
    exit 64
}

Container=""
RunChild() {
    local Status=0
    "$@" <&0 &
    wait "$!" || Status=$?
    return "$Status"
}

OnExit() {
    local Status=$?
    if ((Provisioned)); then
        RestoreDataset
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
        # A docker CLI holding a TTY passes no SIGTERM on, so stop its container by name.
        if [[ -z "$Container" ]] || ! docker kill --signal TERM "$Container" >/dev/null 2>&1; then
            kill -s TERM "${pids[@]}" 2>/dev/null || :
        fi
        for ((i = 0; i < 150; i++)); do
            kill -0 "${pids[@]}" 2>/dev/null || break
            sleep 0.1 || :
        done
        mapfile -t left < <(jobs -pr)
        if ((${#left[@]})); then
            if [[ -n "$Container" ]]; then
                docker kill --signal KILL "$Container" >&2 || :
            fi
            kill -s KILL "${left[@]}" 2>/dev/null || :
        fi
        wait "${pids[@]}" || :
    fi
    echo "regression-test.sh: interrupted by SIG$1" >&2
    trap - "$1"
    kill -s "$1" "$$" || :
    exit "$2"
}

trap OnExit EXIT
trap 'OnSignal INT 130' INT
trap 'OnSignal TERM 143' TERM

case "${1-}" in
-h | --help)
    [[ $# -eq 1 ]] || UnknownArgument "$2"
    Usage
    exit 0
    ;;
esac
for Arg in "$@"; do
    [[ "$Arg" == -* ]] && UnknownArgument "$Arg"
done

Mode="${1-quick}"
case "$Mode" in
quick | full) ;;
*) UnknownArgument "$Mode" ;;
esac

for Name in REGRESSION_HOST_CONFIG REGRESSION_TEST_MEDIA REGRESSION_PLUGIN_BUILD_DIR \
    REGRESSION_CORPUS_DATASET REGRESSION_TEST_DATASET REGRESSION_THREAD_COUNT; do
    if [[ -z "${!Name-}" ]]; then
        Refuse "regression-test.sh: required environment variable $Name is not set"
    fi
done
for Name in REGRESSION_HOST_CONFIG REGRESSION_TEST_MEDIA REGRESSION_PLUGIN_BUILD_DIR; do
    if [[ "${!Name}" != /* ]]; then
        Refuse "regression-test.sh: $Name is not an absolute path: '${!Name}'"
    fi
done
if [[ ! "$REGRESSION_THREAD_COUNT" =~ ^[1-9][0-9]*$ ]]; then
    Refuse "regression-test.sh: REGRESSION_THREAD_COUNT is not a positive integer: '$REGRESSION_THREAD_COUNT'"
fi
HostConfig="$REGRESSION_HOST_CONFIG"
HostMedia="$REGRESSION_TEST_MEDIA"
PluginBuildDir="$REGRESSION_PLUGIN_BUILD_DIR"
CorpusDataset="$REGRESSION_CORPUS_DATASET"
TestDataset="$REGRESSION_TEST_DATASET"
Snapshot="$TestDataset@backup"
ThreadCount="$REGRESSION_THREAD_COUNT"

# Quick mode keeps full-file scanning, and writes short test snippets to shorten remux and re-encode.
ProcessOptions=(--parallel --threadcount "$ThreadCount")
if [[ "$Mode" == "quick" ]]; then
    ProcessOptions+=(--testsnippets)
fi

# Paths
PlexCleanerApp="/PlexCleaner/Debug/PlexCleaner"
MediaPath="/Test/Media"
ConfigPath="/Test/Config"
Image="docker.io/ptr727/plexcleaner"
# Live master settings copied into each build's version directory
Settings="PlexCleaner.json"
# Example plugins runnable after the process test, name -> "project dll".
# A post-process plugin run only confirms the plugin loads and runs against the processed dataset.
declare -A PluginRegistry=(
    [MatroskaHeaderCleanup]="Plugins/MatroskaHeaderCleanup/MatroskaHeaderCleanup.csproj MatroskaHeaderCleanup.dll"
    [DtsTimestampRepair]="Plugins/DtsTimestampRepair/DtsTimestampRepair.csproj DtsTimestampRepair.dll"
)
DefaultPlugin="MatroskaHeaderCleanup"
PluginRepo="https://github.com/ptr727/PlexCleaner.git"

Tag="${2-develop}"
[[ -n "$Tag" ]] || UnknownArgument "$Tag"
# A Docker tag cannot hold a colon, so one marks a local image, unless it names the published repository.
Tag="${Tag#docker.io/}"
Tag="${Tag#"${Image#docker.io/}:"}"
if [[ "$Tag" == "${Image#docker.io/}@"* ]]; then
    ImageRef="docker.io/$Tag"
    Channel="${Tag#*@}"
elif [[ "$Tag" == *:* ]]; then
    ImageRef="$Tag"
    Channel="local"
else
    ImageRef="$Image:$Tag"
    Channel="$Tag"
fi
Corpus="${3-full}"
case "$Corpus" in
full | reduced) ;;
*) UnknownArgument "$Corpus" ;;
esac
Plugins=("${@:4}")
[[ ${#Plugins[@]} -eq 0 ]] && Plugins=("$DefaultPlugin")
for Plugin in "${Plugins[@]}"; do
    if [[ -z "$Plugin" || -z "${PluginRegistry[$Plugin]+set}" ]]; then
        echo "Known plugins: ${!PluginRegistry[*]}" >&2
        UnknownArgument "$Plugin"
    fi
done

CoverageTool="${REGRESSION_COVERAGE_TOOL-}"
if [[ -n "$CoverageTool" && ("$CoverageTool" != /* || ! -f "$CoverageTool/dotnet-coverage.dll") ]]; then
    Refuse "regression-test.sh: REGRESSION_COVERAGE_TOOL is not an absolute directory holding dotnet-coverage.dll: '$CoverageTool'"
fi
CrashDump=0
case "${REGRESSION_CRASH_DUMP-}" in
"") ;;
1) CrashDump=1 ;;
*) Refuse "regression-test.sh: REGRESSION_CRASH_DUMP is not 1: '$REGRESSION_CRASH_DUMP'" ;;
esac

# Run as this host's nonroot user and users group, and abort when either does not exist rather than run as root.
USER_NONROOT_ID=$(id -u nonroot)
USERS_GROUP_ID=$(getent group users | cut -d: -f3)

# Common docker run arguments
# Allocate a TTY only when attached to one, so the script also runs non-interactively (CI, background)
TtyArg=()
[[ -t 0 ]] && TtyArg=(-it)
ContainerName="PlexCleaner-RegressionTest"
DockerCommon=(
    "${TtyArg[@]}"
    --rm
    --name "$ContainerName"
    --user "$USER_NONROOT_ID:$USERS_GROUP_ID"
    --env TZ
)

# RunContainer DockerRunArgument...
RunContainer() {
    local Status=0
    Container="$ContainerName"
    RunChild docker run "${DockerCommon[@]}" "$@" || Status=$?
    Container=""
    return "$Status"
}

# SetLaunch Report
# Set Launch to the image and the PlexCleaner command, under dotnet-coverage writing Report when coverage is on.
SetLaunch() {
    local Report="$1"
    Launch=("$ImageRef" "$PlexCleanerApp")
    if [[ -n "$CoverageTool" ]]; then
        Launch=(
            --volume "$CoverageTool:/dotnet-coverage:ro"
            --env HOME=/tmp
            --env DOTNET_COVERAGE_TELEMETRY_OPTOUT=1
            --entrypoint dotnet
            "$ImageRef"
            /dotnet-coverage/dotnet-coverage.dll collect --output-format cobertura --output "$Report"
            "$PlexCleanerApp"
        )
    fi
}

# Refuse a REGRESSION_TEST_MEDIA that is not where the test dataset mounts, since the runs mount it read-write.
CheckMountpoint() {
    if [[ "$(zfs get -H -o value mountpoint "$TestDataset")" != "$HostMedia" ]]; then
        echo "regression-test.sh: REGRESSION_TEST_MEDIA $HostMedia is not the mountpoint of $TestDataset" >&2
        exit 1
    fi
}

# Provision the test dataset as a zero-copy clone of the newest corpus snapshot.
# Where the clone already originates from the newest snapshot, the run rolls it back to its @backup.
# A rollback works while media containers or SMB clients hold the mount, where a destroy fails.
# Where the corpus changed, the run renames the stale clone aside, since a rename succeeds where a destroy fails.
# It then clones fresh and destroys any retired clones whose holders are gone.
ProvisionDataset() {
    local Origin
    Origin="$(zfs get -H -o value origin "$TestDataset" 2>/dev/null || true)"
    if [[ -n "$Origin" ]]; then
        CheckMountpoint
    fi
    if [[ "$Origin" == "$CorpusSnap" ]] && zfs list -H -t snapshot "$Snapshot" >/dev/null 2>&1; then
        echo "Test clone current ($CorpusSnap) - rolling back"
        zfs rollback "$Snapshot"
        return
    fi

    echo "Provisioning $TestDataset as a clone of $CorpusSnap"
    if zfs list "$TestDataset" >/dev/null 2>&1; then
        if [[ "$Origin" != "$CorpusDataset@"* ]]; then
            echo "regression-test.sh: REGRESSION_TEST_DATASET $TestDataset is not a clone of $CorpusDataset, refusing to retire it" >&2
            exit 1
        fi
        zfs rename "$TestDataset" "$TestDataset-retired-$(date +%s)"
    fi
    zfs clone "$CorpusSnap" "$TestDataset"
    zfs snapshot "$Snapshot"
    CheckMountpoint

    # Clean up retired clones on a best-effort basis, which succeeds once the holders have restarted or closed.
    local Retired RetiredOrigin
    for Retired in $(zfs list -H -o name 2>/dev/null || true); do
        [[ "$Retired" == "$TestDataset-retired-"* ]] || continue
        RetiredOrigin="$(zfs get -H -o value origin "$Retired" 2>/dev/null || true)"
        if [[ "$RetiredOrigin" != "$CorpusDataset@"* ]]; then
            echo "Skipping $Retired, origin '$RetiredOrigin' is not a snapshot of $CorpusDataset, so remove it by hand if it is stale" >&2
            continue
        fi
        zfs destroy -r "$Retired" 2>/dev/null &&
            echo "Destroyed retired clone $Retired" ||
            echo "Retired clone $Retired still held; will retry next run" >&2
    done
}

# Restore the test dataset (clone) to its pristine post-provision state
RestoreDataset() {
    echo "Restoring test dataset"
    zfs rollback "$Snapshot"
}

# GetImageVersion -> prints the build version from the image "version" label
GetImageVersion() {
    docker image inspect "$ImageRef" --format '{{ index .Config.Labels "version" }}' | tr -d '\r'
}

# NewestCorpusSnapshot -> prints the corpus snapshot ProvisionDataset clones
NewestCorpusSnapshot() {
    zfs list -H -t snapshot -o name -s creation "$CorpusDataset" | tail -1
}

# WriteBuildInfo Version VersionDir Plugin...
# Record the channel and run metadata, so results can be ordered later, such as the last develop build.
WriteBuildInfo() {
    local Version="$1"
    local VersionDir="$2"
    shift 2

    local ImageId Digest Created Now SettingsHash Coverage OptionsJson PluginsJson
    ImageId="$(docker image inspect "$ImageRef" --format '{{ .Id }}' | tr -d '\r')"
    Digest="$(docker image inspect "$ImageRef" --format '{{ if .RepoDigests }}{{ index .RepoDigests 0 }}{{ end }}' | tr -d '\r')"
    Created="$(docker image inspect "$ImageRef" --format '{{ .Created }}' | tr -d '\r')"
    Now="$(date -u +%Y-%m-%dT%H:%M:%SZ)"
    SettingsHash="$(sha256sum "$VersionDir/$Settings" | cut -d' ' -f1)"
    Coverage=false
    [[ -n "$CoverageTool" ]] && Coverage=true
    OptionsJson="$(jq -n '$ARGS.positional' --args -- "${ProcessOptions[@]}")"
    PluginsJson="$(jq -n '$ARGS.positional' --args -- "$@")"

    jq -n \
        --arg Channel "$Channel" \
        --arg Version "$Version" \
        --arg Image "$ImageRef" \
        --arg ImageId "$ImageId" \
        --arg RepoDigest "$Digest" \
        --arg ImageCreated "$Created" \
        --arg RunTimestamp "$Now" \
        --arg Mode "$Mode" \
        --arg Corpus "$Corpus" \
        --arg CorpusSnapshot "$CorpusSnap" \
        --argjson ProcessOptions "$OptionsJson" \
        --arg SettingsSha256 "$SettingsHash" \
        --argjson Coverage "$Coverage" \
        --argjson Plugins "$PluginsJson" \
        '$ARGS.named' >"$VersionDir/buildinfo.json"
}

# RunProcess Version
# Process the dataset in place.
# The caller restores before and after, so the processed results survive for the post-process plugin runs.
RunProcess() {
    local Version="$1"
    local ConfigDir="$ConfigPath/$Version"
    [[ "$Corpus" == "reduced" ]] && ConfigDir="$ConfigPath/$Version-reduced"

    echo "Running PlexCleaner process on $ImageRef ($Mode)"
    local -a Launch
    SetLaunch "$ConfigDir/coverage_process.xml"
    RunContainer \
        --volume "$HostMedia:$MediaPath:rw" \
        --volume "$HostConfig:$ConfigPath:rw" \
        "${Launch[@]}" process \
        --settingsfile="$ConfigDir/$Settings" \
        --logfile="$ConfigDir/PlexCleaner_process.log" \
        "${LogOptions[@]}" \
        --mediafiles="$MediaPath/$Corpus" \
        --resultsfile="$ConfigDir/Results_process.json" \
        "${ProcessOptions[@]}"
}

# BuildPlugin Version VersionDir Project Dll
# Build the example plugin into the version directory from the git tag matching the image version label.
# Return non-zero on any failure, which skips the plugin run.
BuildPlugin() {
    local Version="$1"
    local VersionDir="$2"
    local Project="$3"
    local Dll="$4"

    if ! command -v git >/dev/null || ! command -v dotnet >/dev/null; then
        echo "Skipping plugin build: git and the .NET SDK are required on the host" >&2
        return 1
    fi

    echo "Building $Dll from $ImageRef at tag $Version"

    # Clone once, then fetch tags and check out the release tag matching the image version
    if [[ ! -d "$PluginBuildDir/.git" ]]; then
        RunChild git clone "$PluginRepo" "$PluginBuildDir" || return 1
    fi
    RunChild git -C "$PluginBuildDir" fetch --force --tags origin || return 1
    RunChild git -C "$PluginBuildDir" checkout --force "$Version" || return 1

    # Build the plugin (Debug matches the image binary under /PlexCleaner/Debug)
    # The path map gives its PDB the image build's /Builder source root, so a coverage report names one tree.
    RunChild dotnet build "$PluginBuildDir/$Project" --configuration Debug "-p:PathMap=$PluginBuildDir=/Builder" || return 1

    # Copy the built assembly into the version directory for the custom run
    local Built
    Built="$(find "$PluginBuildDir/.artifacts/bin" -name "$Dll" -print -quit)"
    if [[ -z "$Built" ]]; then
        echo "Skipping plugin build: built assembly $Dll not found" >&2
        return 1
    fi
    cp "$Built" "$VersionDir/$Dll"
    # Coverage reads the plugin's lines from its PDB.
    cp "${Built%.dll}.pdb" "$VersionDir/${Dll%.dll}.pdb" || return 1
}

# RunPlugin Version Dll
# Run the custom command with one plugin against the already processed dataset, with no rollback.
# Each plugin writes its own log, so plugin runs do not overwrite each other.
RunPlugin() {
    local Version="$1"
    local Dll="$2"
    local ConfigDir="$ConfigPath/$Version"
    [[ "$Corpus" == "reduced" ]] && ConfigDir="$ConfigPath/$Version-reduced"

    echo "Running PlexCleaner custom plugin $Dll on $ImageRef"
    local -a Launch
    SetLaunch "$ConfigDir/coverage_custom_${Dll%.dll}.xml"
    local Status=0
    RunContainer \
        --volume "$HostMedia:$MediaPath:rw" \
        --volume "$HostConfig:$ConfigPath:rw" \
        "${Launch[@]}" custom \
        --settingsfile="$ConfigDir/$Settings" \
        --logfile="$ConfigDir/PlexCleaner_custom_${Dll%.dll}.log" \
        "${LogOptions[@]}" \
        --mediafiles="$MediaPath/$Corpus" \
        --pluginassembly="$ConfigDir/$Dll" \
        --parallel --threadcount "$ThreadCount" || Status=$?
    # Exit 1 is any failure the application reports, a failed file included, so a failed file is not told apart.
    # Any other status is a docker or signal failure and stays fatal.
    if [[ "$Status" -eq 1 ]]; then
        echo "Plugin $Dll exited 1, check PlexCleaner_custom_${Dll%.dll}.log, continuing" >&2
        PluginFailures+=("$Dll")
        return 0
    fi
    return "$Status"
}

# RunDefaultSettings Version
RunDefaultSettings() {
    local Version="$1"
    local ConfigDir="$ConfigPath/$Version"
    [[ "$Corpus" == "reduced" ]] && ConfigDir="$ConfigPath/$Version-reduced"

    echo "Running PlexCleaner defaultsettings on $ImageRef"
    RunContainer \
        --volume "$HostConfig:$ConfigPath:rw" \
        "$ImageRef" \
        "$PlexCleanerApp" defaultsettings \
        --settingsfile="$ConfigDir/PlexCleaner.defaults.json"
}

# RunCreateSchema Version
RunCreateSchema() {
    local Version="$1"
    local ConfigDir="$ConfigPath/$Version"
    [[ "$Corpus" == "reduced" ]] && ConfigDir="$ConfigPath/$Version-reduced"

    echo "Running PlexCleaner createschema on $ImageRef"
    RunContainer \
        --volume "$HostConfig:$ConfigPath:rw" \
        "$ImageRef" \
        "$PlexCleanerApp" createschema \
        --schemafile="$ConfigDir/PlexCleaner.schema.json"
}

# RunRegressionTests
RunRegressionTests() {
    if [[ "$Channel" != "local" ]]; then
        RunChild docker pull "$ImageRef"
    fi

    # Name the results directory after the image build version (used for source sync too)
    local Version
    Version="$(GetImageVersion)"
    if [[ -z "$Version" ]]; then
        echo "Could not read the version label from $ImageRef" >&2
        exit 1
    fi
    if [[ ! "$Version" =~ ^[0-9A-Za-z][0-9A-Za-z._+-]*$ ]]; then
        echo "Version label '$Version' from $ImageRef is not a plain directory name" >&2
        exit 1
    fi
    if [[ "$Channel" == "local" && ! "$Version" =~ ^[0-9a-f]{7,40}$ ]]; then
        echo "Local image $ImageRef label '$Version' is not a commit hash, rebuild it with --build-arg LABEL_VERSION=<commit>" >&2
        exit 1
    fi
    echo "Build version for $ImageRef is $Version"

    # Create the version directory, overwriting existing files on a re-run of the same build.
    # A reduced-corpus run gets its own results directory, so it never clobbers the full baseline.
    local VersionDir="$HostConfig/$Version"
    [[ "$Corpus" == "reduced" ]] && VersionDir="$HostConfig/$Version-reduced"
    mkdir -p "$VersionDir"
    # A report from an earlier run of this build would otherwise pass for this run's.
    rm -f -- "$VersionDir"/coverage_*.xml "$VersionDir/Results_process.json" "$VersionDir"/*.dmp "$VersionDir"/*.dmp.crashreport.json
    if ((CrashDump)); then
        DockerCommon+=(
            --env DOTNET_DbgEnableMiniDump=1
            --env DOTNET_DbgMiniDumpType=2
            --env "DOTNET_DbgMiniDumpName=$ConfigPath/${VersionDir##*/}/%e.%p.%t.dmp"
            --env DOTNET_EnableCrashReport=1
        )
    fi

    # Copy the live settings into the version directory for a durable record of what was run
    cp "$HostConfig/$Settings" "$VersionDir/$Settings"

    # Version 3.20 and later append to the log file by default and support --logclear to clear on re-run.
    # Debug level logs each tool invocation with its command line, so a failure can be reproduced directly
    local LogOptions=(--logclear --loglevel Debug)

    # Build each requested plugin from the source tag matching the image, and skip any that fail to build.
    local Plugin Entry Project Dll
    local -a BuiltPlugins=() BuiltNames=()
    for Plugin in "${Plugins[@]}"; do
        Entry="${PluginRegistry[$Plugin]}"
        read -r Project Dll <<<"$Entry"
        if [[ "$Channel" == "local" ]]; then
            echo "Skipping plugin run, a local image has no release tag to build from: $Plugin" >&2
        elif BuildPlugin "$Version" "$VersionDir" "$Project" "$Dll"; then
            BuiltPlugins+=("$Dll")
            BuiltNames+=("$Plugin")
        else
            echo "Skipping plugin run, build failed: $Plugin" >&2
        fi
    done

    # Resolve the snapshot once, so buildinfo.json names the one ProvisionDataset clones.
    CorpusSnap="$(NewestCorpusSnapshot)"
    if [[ -z "$CorpusSnap" ]]; then
        echo "No snapshot found on $CorpusDataset - snapshot the corpus first" >&2
        exit 1
    fi
    WriteBuildInfo "$Version" "$VersionDir" "${BuiltNames[@]}"

    # Root populates the version directory, but the containers run as nonroot:users and write into it.
    # Hand it to that user so the writes succeed regardless of the parent directory's ownership or ACLs.
    chown -R nonroot:users "$VersionDir"

    RunDefaultSettings "$Version"
    # RunCreateSchema "$Version"

    # Provision a pristine clone of the corpus, process it, then run each built plugin on the results.
    # This only confirms each plugin loads and runs, since per-plugin behavior is verified in isolation.
    ProvisionDataset
    # Roll the clone back to its pristine @backup even if processing or a plugin aborts under set -e.
    # A failed run then never leaves the shared test dataset mutated, and the clean restore disarms the trap.
    Provisioned=1
    RunProcess "$Version"
    for Dll in "${BuiltPlugins[@]}"; do
        RunPlugin "$Version" "$Dll"
    done
    RestoreDataset
    Provisioned=0
    local Failed
    for Failed in "${PluginFailures[@]}"; do
        echo "Plugin $Failed exited 1, see its PlexCleaner_custom log" >&2
    done
}

if [[ "$(id -u)" -ne 0 ]]; then
    echo "This script must be run as root" >&2
    exit 1
fi

set -x
echo "Starting tests in $Mode mode"
RunRegressionTests

echo "Done with tests"
