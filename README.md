# PlexCleaner <!-- omit from toc -->

Utility to optimize media files for Direct Play in Plex, Emby, Jellyfin, etc.

## Build and Distribution <!-- omit from toc -->

- **Source Code**: [GitHub][github-link] - Full source code, issues, and CI/CD pipelines.
- **Binary Releases**: [GitHub Releases][releases-link] - Pre-compiled executables for Windows, Linux, and macOS.
- **Docker Images**: [Docker Hub][docker-hub-link] - Container images with all tools pre-installed.

### Build Status <!-- omit from toc -->

[![Release Status][release-status-shield]][actions-link]\
[![Docker Status][docker-status-shield]][actions-link]\
[![Last Commit][last-commit-shield]][commits-link]\
[![Coverage][coverage-shield]][coverage-link]

### Releases <!-- omit from toc -->

The `main` branch is rebuilt and published weekly on Monday, and either branch publishes on demand.

[![GitHub Release][release-version-shield]][releases-link]\
[![GitHub Pre-Release][pre-release-version-shield]][releases-link]\
[![Docker Latest][docker-latest-version-shield]][docker-hub-link]\
[![Docker Develop][docker-develop-version-shield]][docker-hub-link]

### Release Notes <!-- omit from toc -->

**Version: 3.24**:

**Summary:**

- Moved to .NET 11. The release executables need the .NET 11 runtime installed.
- `PreferredAudioFormats` is best quality first by default, and `RemoveDuplicateTracks` keeps one audio track per language by that order.
  - The new `BackupAudioFormats` setting keeps a second one, such as AC-3 beside TrueHD, for players that cannot play the best track. It is on by default.
  - **Existing settings files keep their old order.** If `ac-3` is first, TrueHD and DTS-HD tracks are removed for good when the same language has AC-3.
- `DeleteInvalidFiles` and `RegisterInvalidFiles` act only on media judged invalid in the current run, and setting both fails configuration validation.
- With `UseSidecarFiles` on, a failed MKV file that is not deleted or registered is marked `ProcessFailed` and skipped until it changes. A file that a cancel or a tool error left unmarked is tried again. With `SidecarUpdateOnToolChange` on, a new FFprobe, MkvMerge, or MediaInfo version retries it.
- With `Verify` on and without `--quickscan`, the `process` command checks a Matroska or MP4 container for damage before any step rewrites the file. A file already marked `Verified` is not checked again. A file found damaged is kept, unless `DeleteInvalidFiles` is on.
- Verify checks every audio and subtitle track, and finds H.264 damage that FFmpeg reports only in its log.
- A repair that needs a re-encode does so only for the damaged tracks where it can, instead of for every track. An audio repair also re-encodes video that is not H.264, H.265, or AV1.
- Western text subtitles that are not UTF-8 are converted to UTF-8, instead of losing characters in a remux.
- Weak combing in progressive video no longer gets a file deinterlaced.
- The plugin contract moved to version 2, so a custom plugin must be ported and rebuilt.
- The `threads.active` metric is now `threads.configured`.

See [Release History](./HISTORY.md) for complete release notes and older versions.

## Getting Started <!-- omit from toc -->

Get started with PlexCleaner in three easy steps using Docker (recommended):

> **⚠️ Important**: PlexCleaner modifies media files in place. Always maintain backups of your media library before processing. Consider testing on sample files first.
>
> **ℹ️ Note**: Replace `/data/media` with your actual host media directory path. All examples map the host directory to `/media` inside the container.
>
> **ℹ️ Note**: The examples run as the `nonroot` user and `users` group that own your media. Files PlexCleaner writes then stay readable by the rest of your stack. Set `USER_NONROOT_ID` and `USERS_GROUP_ID` to your own numeric IDs, and see [Docker Run Examples](#docker-run-examples) to prepare the media directory.

```shell
# Replace with your own IDs, from `id -u nonroot` and `getent group users | cut -d: -f3`
USER_NONROOT_ID=1001
USERS_GROUP_ID=100

# 1. Create a default settings file
docker run --rm --user "${USER_NONROOT_ID:?}:${USERS_GROUP_ID:?}" --volume /data/media:/media:rw docker.io/ptr727/plexcleaner \
  /PlexCleaner/PlexCleaner defaultsettings --settingsfile /media/PlexCleaner/PlexCleaner.json

# 2. Edit /data/media/PlexCleaner/PlexCleaner.json to suit your needs

# 3. Process your media files
docker run --rm --user "${USER_NONROOT_ID:?}:${USERS_GROUP_ID:?}" --volume /data/media:/media:rw docker.io/ptr727/plexcleaner \
  /PlexCleaner/PlexCleaner --logfile /media/PlexCleaner/PlexCleaner.log \
  process --settingsfile /media/PlexCleaner/PlexCleaner.json \
  --mediafiles /media/Movies --mediafiles /media/Series
```

See [Installation](#installation) for detailed setup instructions and other platforms.

## Table of Contents <!-- omit from toc -->

- [Overview](#overview)
- [Performance Considerations](#performance-considerations)
- [Installation](#installation)
  - [Docker](#docker)
  - [Windows](#windows)
  - [Linux](#linux)
  - [macOS](#macos)
  - [AOT](#aot)
- [Configuration](#configuration)
  - [Default Settings](#default-settings)
  - [Common Configuration Examples](#common-configuration-examples)
  - [IETF Language Matching](#ietf-language-matching)
  - [EIA-608 and CTA-708 Closed Captions](#eia-608-and-cta-708-closed-captions)
  - [Custom FFmpeg and Handbrake Encoding Settings](#custom-ffmpeg-and-handbrake-encoding-settings)
- [Usage](#usage)
  - [Common Commands Quick Reference](#common-commands-quick-reference)
  - [Global Options](#global-options)
  - [Process Command](#process-command)
  - [Monitor Command](#monitor-command)
  - [Other Commands](#other-commands)
- [Runtime Metrics](#runtime-metrics)
- [Custom Plugins](#custom-plugins)
- [Questions or Issues](#questions-or-issues)
- [Testing](#testing)
  - [Unit Testing](#unit-testing)
  - [Docker Testing](#docker-testing)
  - [Regression Testing](#regression-testing)
- [Development Tooling](#development-tooling)
- [Feature Ideas](#feature-ideas)
- [3rd Party Tools](#3rd-party-tools)
- [Sample Media Files](#sample-media-files)
- [License](#license)

## Overview

> **ℹ️ TL;DR**: *Direct Play* means your media server (Plex/Emby/Jellyfin) sends the file directly to your player without transcoding on the server or the client. This saves server CPU, reduces power consumption, preserves quality, and enables playback on low-power devices. The **objective of PlexCleaner** is to *modify media content* such that it will always Direct Play in [Plex][plex-directplay-link], [Emby][emby-directplay-link], [Jellyfin][jellyfin-playmethod-link], etc.

Common examples of issues resolved by the `process` command:

**Container & Codec Issues:**

- Non-MKV containers -> Re-multiplex to MKV (player compatibility).
- MPEG-2 video -> Re-encode to H.264 (licensing prevents hardware decoding).
- MPEG-4 or VC-1 video -> Re-encode to H.264 (playback issues).
- H.264 `Constrained Baseline@30` -> Re-encode to H.264 `High@40` (playback issues).
- Vorbis or WMAPro audio -> Re-encode to AC3 (platform compatibility).

**Track Management:**

- Missing language tags -> Set language for unknown tracks (enables automatic selection).
- Invalid or unmappable IETF/BCP-47 language tags -> Set to a valid tag in place.
- Duplicate audio/subtitle tracks -> Remove duplicates, keep the preferred audio format.
- VOBsub subtitles without `MuxingMode` -> Re-multiplex to set correct attribute (prevents hangs).
- Western text subtitles that are not UTF-8 -> Convert to UTF-8 (keeps accented letters and symbols).

**Video Quality:**

- Interlaced video -> Deinterlace using HandBrake `--comb-detect --decomb`.
- Embedded closed captions (EIA-608/CTA-708) -> Remove from video streams (can't be managed by player).
- Dolby Vision profile 5 -> Warn when not profile 7 (DV/HDR10 compatibility).

**Performance & Integrity:**

- Corrupt media streams -> Verify integrity and attempt automatic repair, re-encoding only the damaged tracks where possible.
- Non-monotonic DTS timestamps -> Losslessly rewrite the packet timestamps using `setts`.
- Matroska files that fail player Direct Play despite passing tool checks -> Detect an unusable seek index (SeekHead/Cues) and re-multiplex.
- High bitrate content -> Warn when exceeding network capacity (WiFi/100Mbps Ethernet).

See the [`process` command](#process-command) for detailed workflow and the [Common Configuration Examples](#common-configuration-examples) for quick setup examples.

## Performance Considerations

PlexCleaner is optimized for processing large media libraries efficiently. Key performance features and tips:

> **⚡ Performance Tips:**
>
> - **Large libraries**: Use `--parallel` to process multiple files concurrently.
> - **Testing**: Combine `--testsnippets` and `--quickscan` for faster test iterations.
> - **Network storage**: Process files locally when possible to avoid network bottlenecks.
> - **Docker logging**: Configure [log rotation][docker-logging-link] to prevent large log files.
> - **Thread count**: Default is half of CPU cores (max 4); adjust with `--threadcount` if needed.

**Sidecar Files:**

- To improve processing performance of large media collections, the media file attributes and processing state is cached in sidecar files. (`filename.mkv` -> `filename.PlexCleaner`)
- Sidecar files allow re-processing of the same files to be very fast as the state will be read from the sidecar vs. re-computed from the media file.
- The sidecar maintains a hash of small parts of the media file (timestamps are unreliable), and the media file will be reprocessed when a change in the media file is detected.
- A failed MKV file that is not deleted or registered is marked `ProcessFailed` in its sidecar. Later runs skip it until the media file changes or `createsidecar` recreates its sidecar. With `SidecarUpdateOnToolChange` on, a new FFprobe, MkvMerge, or MediaInfo version also releases it.
- The next run retries a file instead when a cancel or a tool failure left the run unproven. It also retries a file that cannot be read in full, or whose rename target holds another file. The same goes for one the media tools cannot read, since its sidecar needs their output.

**Processing Operations:**

- Re-multiplexing is an IO intensive operation and re-encoding is a CPU intensive operation.
- Parallel processing, using the `--parallel` option, is useful when a single instance of FFmpeg or HandBrake does not saturate all the available CPU resources.
- Processing can be interrupted using `Ctrl-C` (SIGINT), SIGTERM, or SIGHUP, each a request to stop. A SIGHUP ignored at start, as under `nohup`, stays ignored and does not stop the run. If using sidecar files restarting will skip previously verified files.
- A first stop signals each running tool once, and ends any tool still running 5 seconds later. On Windows a console close or shutdown ends running tools at once. A second `Ctrl-C` or SIGTERM ends running tools at once, and a third ends the process at once without flushing the log. Outside Windows a SIGHUP is not counted among them, so it never ends running tools at once. SIGQUIT is not handled and ends the process at once.
- An interrupted run logs the summary and ends by the signal. A calling shell sees 130 for SIGINT, 143 for SIGTERM, or 129 for SIGHUP.
- As PID 1, such as in a container, and on Windows, the exit status is 128 plus the signal number.

**Temporary Files:**

- Processing writes tool output beside the media file, under a `.tmp` extension numbered per step. (`filename.mkv` -> `filename.tmp4`)
- The `.tmp*` extensions are reserved for PlexCleaner, so do not keep your own files under them in a media folder.
- A file found under a temporary name, such as one left behind by an interrupted run, is overwritten.
- A temporary file is deleted when its tool fails or the step no longer needs it, or moved to its target name on success.
- A temporary file only ever holds tool output, never the media itself, so a leftover temporary file is safe to delete.
- With `DeleteUnwantedExtensions` enabled, the `process` command deletes a leftover temporary file like any other non-MKV file.
- The `monitor` command ignores changes to temporary files.

**Docker Considerations:**

- Processing very large media collections on docker may result in a very large docker log file, set appropriate [docker logging][docker-logging-link] options.

## Installation

Choose an installation method based on your platform and requirements:

- **[Docker](#docker)** (Recommended): Easiest and most up-to-date option.
  - ✅ All tools pre-installed and automatically updated.
  - ✅ Consistent experience across platforms.
  - ✅ Supports `linux/amd64` and `linux/arm64` architectures.
  - Best for: Linux, NAS devices, servers, cross-platform deployments.

- **[Windows](#windows)**: Native installation with automatic tool updates.
  - ✅ Automatic tool downloads and updates via `checkfornewtools` command.
  - ✅ Or use `winget` for system-wide tool installation.
  - Best for: Windows desktops and servers.

- **[Linux](#linux)**: Manual installation.
  - ⚠️ Requires manual tool installation via package manager.
  - ⚠️ No automatic tool updates.
  - Best for: Users who prefer native binaries over Docker.

- **[macOS](#macos)**: Limited support.
  - ⚠️ CI runs only the unit tests, and only on Arm64.
  - ⚠️ Manual tool installation required.

PlexCleaner exits with an error at startup when an installed tool is older than its minimum version. The minimum versions are:

| Tool | Minimum version |
| --- | --- |
| FFmpeg and FFprobe | 8.0 |
| HandBrake | 1.10.0 |
| MediaInfo | 25.07 |
| MKVToolNix | 94.0 |
| 7-Zip | 25.01 |

A version with a release prefix, a HandBrake nightly (by branch or build date), or an FFmpeg build named by date is compared by that. A version string that cannot be compared is accepted with a warning. The Docker image and the Windows automatic download provide current tools. A winget, manual, Linux, or macOS install must provide versions that meet the minimums.

### Docker

- Builds are published on [Docker Hub][docker-hub-link].
- `ptr727/plexcleaner:latest` is based on [Ubuntu][ubuntu-hub-link] (`ubuntu:rolling`) built from the `main` branch.
- `ptr727/plexcleaner:develop` is based on [Ubuntu][ubuntu-hub-link] (`ubuntu:rolling`) built from the `develop` branch.
- The `main` Docker image is rebuilt weekly on the latest `ubuntu:rolling` base image, and each new `main` version also publishes a GitHub Release. Either branch publishes on demand, and `develop` publishes only then. Pull requests are smoke-tested only and do not publish.
- The container has all the prerequisite 3rd party tools pre-installed.

**Path Mapping Convention**: All examples use `/data/media` as the host path mapped to `/media` inside the container. Replace `/data/media` with your actual host media location.

#### Docker Compose (Recommended for Monitor Mode)

For continuous monitoring of media folders, use Docker Compose.

```yaml
services:

  plexcleaner:
    image: docker.io/ptr727/plexcleaner:latest  # Use :develop for pre-release builds
    container_name: PlexCleaner
    restart: unless-stopped
    stop_grace_period: 30s  # Allow time to finish the current file and log the summary on stop
    user: ${USER_NONROOT_ID:?}:${USERS_GROUP_ID:?}  # Set in .env to your own IDs, e.g. USER_NONROOT_ID=1001 and USERS_GROUP_ID=100
    command:
      - /PlexCleaner/PlexCleaner
      - monitor  # Monitor command
      - --settingsfile=/media/PlexCleaner/PlexCleaner.json  # Path inside container
      - --logfile=/media/PlexCleaner/PlexCleaner.log        # Path inside container
      - --preprocess  # Process all existing files on startup
      - --mediafiles=/media/Series  # Add multiple --mediafiles for each folder to monitor
      - --mediafiles=/media/Movies  # Paths inside container (mapped from host volumes)
    environment:
      - TZ=Etc/UTC  # Set your timezone
    volumes:
      - /data/media:/media  # Map host path /data/media to container /media (read/write)
```

On stop (`docker stop`, or Compose shutdown), PlexCleaner handles the termination signal and stops processing gracefully. It logs the run summary and exit code, then exits with 128 plus the signal number as PID 1. The first stop arms a 5 second kill bound, which sits under the default 10 second container stop grace. A tool still running when the bound passes is ended, so a long re-encode is stopped within seconds. The default grace is enough for this. Without enough grace the container is force-killed (`SIGKILL`) and the summary is lost.

#### Docker Run Examples

For a simple one-time process operation, see the [Getting Started](#getting-started-) example.

**Setup Permissions:**

PlexCleaner runs as a non-root user, so the media directory must be owned by and writable for that user and group. Prepare it once:

```shell
# Create the nonroot system user in the users group, with the Debian or Ubuntu adduser
sudo adduser --no-create-home --disabled-password --system --ingroup users nonroot

# Give nonroot:users ownership, with group read and write
sudo chown -R nonroot:users /data/media
sudo chmod -R ug=rwX,o=rX /data/media

# New files keep the users group
sudo find /data/media -type d -exec chmod g+s {} +

# New files stay group writable, which needs the acl package and a filesystem with ACL support
sudo find /data/media -type d -exec setfacl -m d:g:users:rwx {} +

# The numeric IDs the examples use as USER_NONROOT_ID and USERS_GROUP_ID
id -u nonroot
getent group users | cut -d: -f3
```

**Interactive Shell Access:**

```shell
# Replace with your own IDs, from `id -u nonroot` and `getent group users | cut -d: -f3`
USER_NONROOT_ID=1001
USERS_GROUP_ID=100

# Replace /data/media with your actual media directory
docker run \
  -it --rm --pull always \
  --name PlexCleaner \
  --user "${USER_NONROOT_ID:?}:${USERS_GROUP_ID:?}" \
  --volume /data/media:/media:rw \
  docker.io/ptr727/plexcleaner \
  /bin/bash

# Inside the container, run PlexCleaner commands (see Quick Start)
exit
```

**Monitor Command in Screen Session:**

```shell
# Start or attach to screen session
screen
# Or: screen -rd

# Replace with your own IDs, from `id -u nonroot` and `getent group users | cut -d: -f3`
USER_NONROOT_ID=1001
USERS_GROUP_ID=100

# Run monitor (adjust paths as needed)
docker run -it --rm --pull always \
  --log-driver json-file --log-opt max-size=10m \
  --name PlexCleaner --env TZ=Etc/UTC \
  --user "${USER_NONROOT_ID:?}:${USERS_GROUP_ID:?}" \
  --volume /data/media:/media:rw \
  docker.io/ptr727/plexcleaner \
  /PlexCleaner/PlexCleaner --logfile /media/PlexCleaner/PlexCleaner.log --loglevel Warning --logelevate \
  monitor --settingsfile /media/PlexCleaner/PlexCleaner.json --parallel \
  --mediafiles /media/Movies --mediafiles /media/Series
```

**Process Command:**

For one-time processing, see the [Getting Started](#getting-started-) example or use similar syntax as above, replacing `monitor` with `process`.

### Windows

**Prerequisites:**

- For pre-compiled binaries: Install the [.NET 11 Runtime][dotnet-install-windows-link] (smaller, runtime only).
- For compiling from source: Install the [.NET 11 SDK][dotnet-download-link] (includes build tools).

**Installation Steps:**

1. Download [PlexCleaner][releases-latest-link] and extract the pre-compiled binaries.
   - Or compile from [code][clone-link] using [Visual Studio][visualstudio-link] or [VSCode][vscode-link] with the .NET 11 SDK.

2. Create a default JSON settings file using the `defaultsettings` command:
   - `PlexCleaner defaultsettings --settingsfile PlexCleaner.json`
   - Modify the settings to suit your needs.

3. Install the required 3rd party tools (choose one method):

   **Option A: Automatic download (Recommended)**
   - `PlexCleaner checkfornewtools --settingsfile PlexCleaner.json`
   - The default `Tools` folder will be created in the same folder as the `PlexCleaner` binary file.
   - The tool version information will be stored in `Tools\Tools.json`.
   - Keep the 3rd party tools updated by periodically running the `checkfornewtools` command, or update tools on every run by setting `ToolsOptions:AutoUpdate` to `true`.

   **Option B: System-wide installation via winget**
   - Run from an elevated shell e.g. using [`gsudo`][gsudo-link], else [symlinks will not be created][winget-cli-issue-link].
   - `winget install --id=Gyan.FFmpeg --exact`
   - `winget install --id=MediaArea.MediaInfo --exact`
   - `winget install --id=HandBrake.HandBrake.CLI --exact`
   - `winget install --id=MoritzBunkus.MKVToolNix --exact --installer-type portable`
   - Set `ToolsOptions:UseSystem` to `true` and `ToolsOptions:AutoUpdate` to `false`.

   **Option C: Manual download**
   - [FfMpeg Full][codexffmpeg-releases-link], e.g. `ffmpeg-9.0.2-full_build.7z`: `\Tools\FfMpeg`
   - [HandBrake CLI x64][handbrake-releases-link], e.g. `HandBrakeCLI-1.6.1-win-x86_64.zip`: `\Tools\HandBrake`
   - [MediaInfo CLI x64][mediainfo-download-link], e.g. `MediaInfo_CLI_23.07_Windows_x64.zip`: `\Tools\MediaInfo`
   - [MkvToolNix Portable x64][mkvtoolnix-download-link], e.g. `mkvtoolnix-64-bit-79.0.7z`: `\Tools\MkvToolNix`
   - [7-Zip Extra][sevenzip-download-link], e.g. `7z2301-extra.7z`: `\Tools\SevenZip`
   - Set `ToolsOptions:UseSystem` to `false` and `ToolsOptions:AutoUpdate` to `false`.

### Linux

- Automatic downloading of Linux 3rd party tools are not supported, consider using the [Docker](#docker) build instead.
- Manually install the 3rd party tools, e.g. following steps similar to the [Docker](./Docker) file commands.
- For pre-compiled binaries: Install the [.NET 11 Runtime][dotnet-install-linux-link].
- Download [PlexCleaner][releases-latest-link] and extract the pre-compiled binaries matching your platform.
- Or compile from [code][clone-link] using the [.NET 11 SDK][dotnet-install-linux-link].
- Create a default JSON settings file using the `defaultsettings` command:
  - `./PlexCleaner defaultsettings --settingsfile PlexCleaner.json`
  - Modify the settings to suit your needs.

### macOS

- macOS x64 and Arm64 binaries are built as part of [Releases][releases-latest-link]. CI runs the unit tests on macOS Arm64 only, and never processes media on macOS.
- For pre-compiled binaries: Install the [.NET 11 Runtime][dotnet-download-link].

### AOT

Ahead-of-time compiled self-contained binaries do not require any .NET runtime components to be installed.\
AOT builds are [platform specific][native-aot-link], require a platform native compiler, and are created using [`dotnet publish`][dotnet-publish-link].

> **ℹ️ Note**: AOT binaries are not published in CI/CD due to being platform specific, and cross compilation of AOT binaries are not supported.

```shell
# Install .NET SDK and native code compiler
apt install dotnet-sdk-11.0 clang zlib1g-dev

# Clone repository (main or develop branch)
git clone -b develop https://github.com/ptr727/PlexCleaner.git ./PlexCleanerAOT
cd ./PlexCleanerAOT

# Publish standalone release build executable
dotnet publish ./PlexCleaner/PlexCleaner.csproj \
    --output ./PublishAOT \
    --configuration release \
    -property:PublishAot=true
```

> **ℹ️ Note**: The [`custom` plugin command](#custom-plugins) loads assemblies at runtime and is not available in AOT builds; use a standard (JIT) build, which is what the published binaries and Docker images use.

## Configuration

### Default Settings

Create a default JSON configuration file by running:

```shell
PlexCleaner defaultsettings --settingsfile PlexCleaner.json
```

> **⚠️ Important**: The default settings file must be edited to match your requirements before processing media files.
> **Required Changes**:
>
> - Verify language settings:
>   - `ProcessOptions.DefaultLanguage`
>   - `ProcessOptions:KeepLanguages`
>   - `ProcessOptions.SetUnknownLanguage`
>   - `ProcessOptions.RemoveUnwantedLanguageTracks`
> - Verify codec settings:
>   - `ProcessOptions.ReEncodeVideo`
>   - `ProcessOptions.ReEncodeAudioFormats`
>   - `ProcessOptions.PreferredAudioFormats`
>   - `ProcessOptions.BackupAudioFormats`
> - Verify encoding settings:
>   - `ConvertOptions.FfMpegOptions`
>   - `ConvertOptions.HandBrakeOptions`
> - Verify processing settings:
>   - `ProcessOptions.Verify`
>   - `ProcessOptions.ReMux`
>   - `ProcessOptions.ReEncode`
>   - `ProcessOptions.DeInterlace`
>   - `ProcessOptions.DeleteUnwantedExtensions`
>   - `ProcessOptions.RemoveTags`
>   - `ProcessOptions.RemoveDuplicateTracks`
>   - `ProcessOptions.RemoveClosedCaptions`
> - Verify verification settings:
>   - `VerifyOptions.AutoRepair`
>   - `VerifyOptions.DeleteInvalidFiles`
>   - `VerifyOptions.RegisterInvalidFiles`

Refer to the commented default JSON [settings file](./PlexCleaner.defaults.json) for detailed configuration options and explanations.

### Common Configuration Examples

Quick configuration examples for common use cases. Edit your `PlexCleaner.json` file:

**Keep Only English and Spanish Audio and Subtitles:**

```json
"ProcessOptions": {
  "KeepLanguages": ["en", "es"],
  "RemoveUnwantedLanguageTracks": true
}
```

**Re-encode MPEG-2 and VC1 Video to H.264:**

```json
"ProcessOptions": {
  "ReEncode": true,
  "ReEncodeVideo": [
    {
      "Format": "mpeg2video"
    },
    {
      "Format": "vc1"
    }
  ]
},
"ConvertOptions": {
  "FfMpegOptions": {
    "Video": "libx264 -crf 22 -preset medium"
  }
}
```

**Re-encode Vorbis and WMAPro Audio to AC3:**

```json
"ProcessOptions": {
  "ReEncode": true,
  "ReEncodeAudioFormats": ["vorbis", "wmapro"]
},
"ConvertOptions": {
  "FfMpegOptions": {
    "Audio": "ac3"
  }
}
```

**Remove Duplicate Audio Tracks and Keep the Best Quality:**

```json
"ProcessOptions": {
  "RemoveDuplicateTracks": true,
  "PreferredAudioFormats": [
    "truehd atmos",
    "truehd",
    "dts:x",
    "dts-hd master audio",
    "dts-hd high resolution audio",
    "dts",
    "e-ac-3",
    "ac-3"
  ],
  "BackupAudioFormats": ["ac-3", "e-ac-3", "aac"]
}
```

> **⚠️ Important**: List only formats that your playback equipment supports, best first. For example, remove both `truehd` entries when your equipment does not support TrueHD.

One audio track is kept per language, with a backup when needed. Tracks flagged as commentary, forced, or similar are always kept. The default and original language flags do not protect a track.

- An entry matches every format name that starts with it, and the longest matching entry applies. `dts` also matches `DTS-ES`, and `DTS-HD Master Audio` uses its own entry when listed.
- `dts` therefore also accepts `DTS-HD` and `DTS:X` tracks when you remove their entries. If your equipment cannot play those tracks, remove `dts` too.
- A track in a format that is not listed is kept only when its language has no listed format, or when it is the backup.
- Between tracks of equal preference, the one with the most channels is kept, then the first in the file.
- A backup is kept when the best track's format is not in `BackupAudioFormats`. Many players cannot play TrueHD or DTS, so they use the AC-3 track, and the server does not have to convert the audio.
- The backup is the first match by the order of `BackupAudioFormats`, then most channels. PlexCleaner does not create one. An empty list keeps no backup.
- Blank entries in either list are ignored with a warning. A `BackupAudioFormats` list of only blank entries uses the default list.
- Add `dts` to `BackupAudioFormats` when all your players can play DTS. DTS-HD holds a DTS version inside the same track, so it then needs no backup.
- A removed track cannot be recovered, so check the order before you turn on `RemoveDuplicateTracks`.

**Verify Media Integrity and Auto-Repair:**

```json
"ProcessOptions": {
  "Verify": true
},
"VerifyOptions": {
  "AutoRepair": true,
  "DeleteInvalidFiles": false,
  "RegisterInvalidFiles": true
}
```

### IETF Language Matching

> **ℹ️ TL;DR**: Language tag matching supports [IETF / RFC 5646 / BCP 47][ietf-language-tag-link] tag formats as implemented by [MkvMerge][mkvtoolnix-languages-link].

**Common Use Cases:**

- **Keep only English**: Set `ProcessOptions:KeepLanguages` to `["en"]`.
- **Keep English and Spanish**: Set `ProcessOptions:KeepLanguages` to `["en", "es"]`.
- **Keep only Afrikaans**: Set `ProcessOptions:KeepLanguages` to `["af"]`, and `ProcessOptions:DefaultLanguage` to `"af"`. `DefaultLanguage` is always kept, and it is English unless you change it.
- **Keep all Portuguese variants**: Use `"pt"` to match `pt`, `pt-BR` (Brazilian), `pt-PT` (European), etc.
- **Keep only Brazilian Portuguese**: Use `"pt-BR"` to match specifically Brazilian Portuguese.
- **Set IETF Language Tags if not present**: Set `ProcessOptions.SetIetfLanguageTags` to `true`.

Refer to [Docs/LanguageMatching.md](./Docs/LanguageMatching.md) for technical details on language tag matching, including examples, normalization, and configuration options.

### EIA-608 and CTA-708 Closed Captions

> **ℹ️ TL;DR**: Closed captions (CC) are subtitles embedded in the video stream (not separate tracks). They can cause issues with some players that always display them or cannot disable them. PlexCleaner can detect and remove them using the `RemoveClosedCaptions` option. Removal is supported for H.264, H.265/HEVC, and MPEG-2 video (HDR10 and HDR10+ HEVC content is skipped to avoid stripping HDR metadata).

Refer to [Docs/ClosedCaptions.md](./Docs/ClosedCaptions.md) for technical details on detection and removal methods.

### Custom FFmpeg and Handbrake Encoding Settings

> **ℹ️ Note**: The default encoding settings work well for most users and provide good compatibility with Plex/Emby/Jellyfin. Only customize these settings if you have specific requirements (e.g., hardware encoding, different quality targets, or specific codec preferences).

Refer to [Docs/CustomOptions.md](./Docs/CustomOptions.md) for hardware acceleration setup, encoder options, and real-world examples.

## Usage

### Common Commands Quick Reference

| Command | Purpose | When to Use |
| ------- | ------- | ----------- |
| `defaultsettings` | Create default configuration file | First time setup |
| `process` | Batch process media files | One-time processing of media library |
| `monitor` | Watch folders and auto-process changes | Continuous monitoring of active media folders |
| `verify` | Verify media integrity without processing | Test media files or check for corruption |
| `remux` | Re-multiplex to MKV without re-encoding | Fix container issues, faster than full processing |
| `reencode` | Re-encode video/audio tracks | Fix codec compatibility issues |
| `deinterlace` | Remove interlacing artifacts | Fix interlaced video playback issues |
| `removeclosedcaptions` | Remove embedded closed captions | Remove unwanted CC from video streams |
| `checkfornewtools` | Download/update media tools (Windows only) | Keep tools up-to-date |

See detailed command documentation below for all options and usage examples.

---

Use the `PlexCleaner --help` commandline option to get a list of commands and options.\
To get help for a specific command run `PlexCleaner "<command>" --help`.

```text
> PlexCleaner --help
Description:
  Utility to optimize media files for Direct Play in Plex, Emby, Jellyfin, etc.

Usage:
  PlexCleaner [command] [options]

Options:
  --loglevel <level>      Log level: Verbose, Debug, Information, Warning, Error, Fatal [default: Information]
  --logfile <filepath>    Path to log file
  --logclear <boolean>    Clear the log file before writing (default appends)
  --logelevate <boolean>  Raise a file's log level to Information after a warning or error
  --logappend <boolean>   (Deprecated) Appending is now the default, use --logclear to clear
  --logwarning <boolean>  (Deprecated) Use --loglevel Warning (add --logelevate for per-file elevation)
  --debug <boolean>       Wait for debugger to attach
  -?, -h, --help          Show help and usage information
  --version               Show version information

Commands:
  defaultsettings       Create default JSON settings file
  checkfornewtools      Check for and download new tool versions
  process               Process media files
  monitor               Monitor file changes and process changed files
  verify                Verify media container and stream integrity
  remux                 Conditionally re-multiplex media files
  reencode              Conditionally re-encode media files
  deinterlace           Conditionally de-interlace media files
  removesubtitles       Remove all subtitle tracks
  removeclosedcaptions  Remove all closed caption tracks
  createsidecar         Create new sidecar files
  updatesidecar         Create or update sidecar files
  getsidecarinfo        Print media sidecar information
  getmediainfo          Print media file information
  gettoolinfo           Print media tool information
  gettagmap             Print media tool attribute mappings
  testmediainfo         Test parsing media tool information
  getversioninfo        Print application and media tool version information
  createschema          Create JSON settings schema file
  custom                Process media files using a custom plugin assembly
```

### Global Options

Global options apply to all commands:

- `--loglevel`:
  - Minimum log level: `Verbose`, `Debug`, `Information` (default), `Warning`, `Error`, or `Fatal`.
- `--logfile`:
  - Path to the log file. The file appends by default and rolls to a numbered file (`<name>_001.<ext>`) when it reaches 1 GiB, retaining the most recent 31 files and deleting older ones.
- `--logclear`:
  - Clear the log file and its rolled `<name>_NNN.<ext>` files before writing, default appends to the existing log file.
- `--logelevate`:
  - Raise a file's log level back to `Information` after it logs a warning or error, so the full context of a problem file is shown even at a higher `--loglevel`.
- `--logwarning`:
  - *(Deprecated, will be removed.)* Equivalent to `--loglevel Warning`; add `--logelevate` to restore the previous per-file elevation behavior.
- `--logappend`:
  - *(Deprecated, will be removed.)* Appending is now the default; use `--logclear` to clear the log file.
- `--debug`:
  - Launch and wait for a debugger to attach.

### Process Command

```text
> PlexCleaner process --help
Description:
  Process media files

Usage:
  PlexCleaner process [options]

Options:
  --settingsfile <filepath> (REQUIRED)  Path to settings file
  --mediafiles <filepath> (REQUIRED)    Path to media file or folder
  --parallel <boolean>                  Enable parallel file processing
  --threadcount <integer>               Number of threads for parallel file processing
  --quickscan <boolean>                 Scan only part of the file
  --resultsfile <filepath>              Path to results file
  --testsnippets <boolean>              Create short media file clips
  -?, -h, --help                        Show help and usage information
  --loglevel <level>                    Log level: Verbose, Debug, Information, Warning, Error, Fatal [default: Information]
  --logfile <filepath>                  Path to log file
  --logclear <boolean>                  Clear the log file before writing (default appends)
  --logelevate <boolean>                Raise a file's log level to Information after a warning or error
  --logappend <boolean>                 (Deprecated) Appending is now the default, use --logclear to clear
  --logwarning <boolean>                (Deprecated) Use --loglevel Warning (add --logelevate for per-file elevation)
  --debug <boolean>                     Wait for debugger to attach
```

The `process` command will process the media content using options as defined in the settings file and the optional commandline arguments.

Refer to [PlexCleaner.defaults.json](PlexCleaner.defaults.json) for complete configuration details, or see [Common Configuration Examples](#common-configuration-examples) for quick setup examples.

**Processing Workflow (in order):**

**1. File Management:**

- Delete unwanted files based on patterns.
  - `FileIgnoreMasks`, `ReMuxExtensions`, `DeleteUnwantedExtensions`

**2. Container Operations:**

- Re-multiplex non-MKV containers to MKV format.
  - `ReMuxExtensions`, `ReMux`
- Re-multiplex Matroska files whose tracks share a track UID, or have none, so that each track can be edited.
  - `ReMux`
- Remove all tags, titles, thumbnails, cover art, and attachments. A remux or re-encode drops tags and attachments whatever this setting says.
  - `RemoveTags`

**3. Track Language and Metadata:**

- Set IETF language tags and Matroska special track flags if missing.
  - `SetIetfLanguageTags`
- Set Matroska special track flags based on track titles, and clear redundant `Default` flags. When several audio tracks have the flag, one keeps it, in `DefaultLanguage` where one of them is.
  - `SetTrackFlags`
- Set the default language for any track with an undefined language.
  - `SetUnknownLanguage`, `DefaultLanguage`

**4. Track Selection:**

- Remove tracks with unwanted languages first, whatever their format.
  - `KeepLanguages`, `DefaultLanguage`, `KeepOriginalLanguage`, `RemoveUnwantedLanguageTracks`
- Then remove duplicate tracks within each language, keeping the preferred audio format.
  - `RemoveDuplicateTracks`, `PreferredAudioFormats`, `BackupAudioFormats`
  - Subtitles are all kept when the tag states no script and the language has no default one, such as a plain `zh` for Chinese. Exactly one text and one image subtitle are still duplicates.

**5. Video Processing:**

- De-interlace the video stream if interlaced.
  - `DeInterlace`
- Remove EIA-608 and CTA-708 closed captions from video stream.
  - `RemoveClosedCaptions`
- Re-encode video based on specified codecs and formats.
  - `ReEncodeVideo`, `ReEncodeVideoFormats`, `ConvertOptions`

**6. Audio Processing:**

- Re-encode audio based on specified formats.
  - `ReEncode`, `ReEncodeAudioFormats`, `ConvertOptions`

**7. Integrity and Verification:**

- Re-multiplex the media file if required to fix inconsistencies.
  - `ReMux`
- Verify the media container and stream integrity.
  - A file whose Matroska or MP4 container is damaged or cut off fails before any step rewrites it. The original is kept, unless `DeleteInvalidFiles` is on. The check finds only damage that FFprobe reports, and a broken Matroska tag counts as damage too. It does not run with `--quickscan` or with `Verify` off. A remux to MKV also fails when MkvMerge finds an MP4 file cut off, whatever those settings are. Neither finds a fragmented MP4 file cut off between two fragments.
  - Every audio and subtitle track that remains is checked. A file with a damaged subtitle track fails without a repair.
  - Text subtitles that are not UTF-8 are converted to UTF-8 when:
    - The track is SRT, ASS, or SSA in a Matroska file.
    - The language uses Windows-1252, such as English or French.
    - `Verify`, `AutoRepair`, and `ReMux` are on.
  - In a Matroska file, a bad track in a language that is removed does not fail the file.
  - With `Verify` on, any other bad track that MkvMerge lists fails the file, and its text is kept, unless `DeleteInvalidFiles` is on.
  - With `--quickscan`, the check reads only the start of the file. A remux that would replace a later bad character fails instead, whatever the settings are, and the subtitle text is kept.
  - A file already marked `Verified` is not checked again. An `S_TEXT/WEBVTT` subtitle track passes unchecked, since FFprobe cannot decode it.
  - `MaximumBitrate`, `Verify`
- If verification fails, attempt automatic repair.
  - `AutoRepair`
- If verify or repair judges the media invalid, delete the file or add it to the ignore list, but not both.
  - `DeleteInvalidFiles`, `RegisterInvalidFiles`
- Mark other failed MKV files `ProcessFailed` in their sidecar, so later runs skip them until the media changes. With `SidecarUpdateOnToolChange` on, an FFprobe, MkvMerge, or MediaInfo update also retries them.
  - `SidecarUpdateOnToolChange`

**8. Finalization:**

- Restore modified timestamp of modified files to original timestamp.
  - `RestoreFileTimestamp`
- Delete empty folders after processing.
  - `DeleteEmptyFolders`

Options:

- `--settingsfile`: (required)
  - Path to the JSON settings file.
- `--mediafiles`: (required)
  - Path to file or folder containing files to process.
  - Paths with spaces should be double quoted.
  - Repeat the option to include multiple files or directories, e.g. `--mediafiles path1 --mediafiles "path with space" --mediafiles file1 --mediafiles file2`.
- `--testsnippets`:
  - Create shortened output snippets (30s) for any files created during processing.
  - Useful when testing to speed up processing times.
  - Can be combined with `--quickscan` to limit file scanning operations.
  - Use this option only when testing and on test files.
- `--parallel`:
  - Process multiple files concurrently.
  - Useful when the system has more processing power than being utilized with serial file processing.
- `--threadcount`:
  - Concurrent file processing thread count when the `--parallel` option is enabled.
  - The default thread count is the largest of 1/2 number of logical processors or 4.
  - Media tools internally use multiple threads.
- `--quickscan`:
  - Limits the time duration (3min) when scanning media files, applies to:
    - Stream verification.
    - Interlaced frame detection.
    - Closed caption detection.
    - Bitrate calculation.
  - A repair still decodes each whole track to find the damaged ones.
  - Improves processing times, but there is some risk of missing information present in later parts of the stream.
- `--resultsfile`:
  - Write processing results to a JSON file.
  - Useful when comparing results with previous processing runs.

Example:

```text
./PlexCleaner \
  --logfile PlexCleaner.log \
  process \
  --settingsfile PlexCleaner.json \
  --mediafiles "C:\Foo With Space\Test.mkv" \
  --mediafiles D:\Media
```

### Monitor Command

```text
> PlexCleaner monitor --help
Description:
  Monitor file changes and process changed files

Usage:
  PlexCleaner monitor [options]

Options:
  --settingsfile <filepath> (REQUIRED)  Path to settings file
  --mediafiles <filepath> (REQUIRED)    Path to media file or folder
  --parallel <boolean>                  Enable parallel file processing
  --threadcount <integer>               Number of threads for parallel file processing
  --quickscan <boolean>                 Scan only part of the file
  --preprocess <boolean>                Pre-process all monitored folders
  -?, -h, --help                        Show help and usage information
  --loglevel <level>                    Log level: Verbose, Debug, Information, Warning, Error, Fatal [default: Information]
  --logfile <filepath>                  Path to log file
  --logclear <boolean>                  Clear the log file before writing (default appends)
  --logelevate <boolean>                Raise a file's log level to Information after a warning or error
  --logappend <boolean>                 (Deprecated) Appending is now the default, use --logclear to clear
  --logwarning <boolean>                (Deprecated) Use --loglevel Warning (add --logelevate for per-file elevation)
  --debug <boolean>                     Wait for debugger to attach
```

The `monitor` command will watch the specified folders for file changes, and periodically run the `process` command on the changed folders:

- All the referenced directories will be watched for changes, and any changes will be added to a queue to be periodically processed.
- The [FileSystemWatcher][filesystemwatcher-link] used to monitor for changes may not always work as expected when changes are made via virtual or network filesystem, e.g. NFS or SMB backed volumes may not detect changes made directly to the underlying ZFS filesystem, while running directly on ZFS will work fine.

Options:

- Most of the `process` command options apply.
- `--preprocess`:
  - On startup process all existing media files while watching for new changes.

### Other Commands

Additional commands for specific tasks, organized by category:

**Configuration:**

- `defaultsettings`:
  - Create JSON configuration file using default settings.
- `createschema`:
  - Write JSON settings schema to file for validation.

**Tool Management:**

- `checkfornewtools`:
  - Check for new tool versions and download if newer.
  - Only supported on Windows.
- `gettoolinfo`:
  - Print media tool information and versions.

**File Operations:**

- `remux`:
  - Conditionally re-multiplex media files.
  - Re-multiplex non-MKV containers in the `ReMuxExtensions` list to MKV container format.
  - Same logic as used in the `process` command.
- `reencode`:
  - Conditionally re-encode media files.
  - Re-encode video and audio if format matches `ReEncodeVideo` or `ReEncodeAudioFormats` to formats set in `ConvertOptions`.
  - Same logic as used in the `process` command.
- `deinterlace`:
  - De-interlace the video stream if interlaced.
  - Same logic as used in the `process` command.
- `removesubtitles`:
  - Remove all subtitle tracks.
  - Useful when media players cannot disable subtitle output, or content is undesirable.
- `removeclosedcaptions`:
  - Remove closed captions from video stream.
  - Useful when media players cannot disable EIA-608 and CTA-708 embedded in the video stream, or content is undesirable.
  - Same logic as used in the `process` command.

**Information and Debugging:**

- `verify`:
  - Verify media container and stream integrity.
  - Reads MKV files only, and skips every other file.
  - Same logic as used in the `process` command.
- `createsidecar`:
  - Create new sidecar files.
  - Useful to start fresh and update tool info and remove old processing state.
- `updatesidecar`:
  - Create or update sidecar files.
- `getversioninfo`:
  - Print application and tools version information.
- `getsidecarinfo`:
  - Print sidecar file information.
- `gettagmap`:
  - Print media file attribute mappings.
  - Useful to show how different media tools interprets the same attributes.
- `getmediainfo`:
  - Print media file information and track details.

## Runtime Metrics

PlexCleaner publishes always-on runtime metrics via `System.Diagnostics.Metrics` under the `PlexCleaner.Process` meter. A long-running `process` or `monitor` pass can be watched live with no extra setup. The meter publishes `progress.ratio` and `eta.seconds`, the `work.total` and `work.completed` byte gauges, `bytes.total` (input size), `files.total`, `files.inflight`, and `files.completed`, and per-tool timing histograms.

`progress.ratio` is the time spent on heavy operations divided by their estimated total time. A heavy operation reads the whole file: a closed-caption or interlace scan, a bitrate analysis, a re-encode, a deinterlace, or a verify. The estimate is the file size divided by a speed for that kind of operation. The speed starts at a default and is then measured from the operations that finish in the same run. An operation past 95% of its estimate counts as at most 95% done. It also lowers the speed used for the others of its kind while it runs. With `--quickscan` or `--testsnippets` the tools read only a part of a file, so the estimates are far less accurate.

The ratio covers only the operations that have started, so it can move back when a new one starts. It can also move back when one takes longer than expected. It is not shown until the first one starts, so a pass that needs none shows no progress.

`eta.seconds` is a rough estimate of the time left for the heavy operations that run now. It does not cover files that wait or a later step of the same file. So in a large library the whole run takes far longer than this value. The value is not shown while a file is processed and no heavy operation runs, such as during a remux. It is also not shown while the operation with the most time left takes longer than expected, since its end cannot be estimated then. It is 0 when no file is being processed and the known work is done.

`work.total` is the file size added for each heavy operation that started, and `work.completed` is the same for each one that finished.

`threads.configured` is the configured thread count. `files.inflight` is the number of files being processed.

`operations.inflight` counts the heavy operations running now, by kind, such as `CaptionScan` or `Verify`. In `monitor` mode, `monitor.folders.pending` counts the changed folders that wait to settle or wait for the current pass to end.

Read the meter with [`dotnet-counters`][dotnet-counters-link]:

- Local: `dotnet-counters monitor -p <pid> --counters PlexCleaner.Process`
- Docker: `docker exec -it "<container>" counters` (a bundled wrapper that runs the same command against the in-container process)

Press `q` to quit. The live view needs a terminal, so a script or a scheduled job saves a short sample to a file and reads it:

```sh
docker exec "<container>" counters collect -p 1 --counters PlexCleaner.Process --duration 00:00:00:05 --format json -o /tmp/counters.json
docker exec "<container>" cat /tmp/counters.json
```

Only one session can read the metrics at a time.

The meter is also OpenTelemetry and [`dotnet-monitor`][dotnet-monitor-link] compatible if you want an HTTP or Prometheus surface.

## Custom Plugins

The `custom` command runs a user-provided plugin assembly over the media files, reusing PlexCleaner's file iteration and processing. This is useful for bespoke, targeted re-processing that the built-in commands do not cover, for example re-running a newly added or fixed verification check on a library where files are already marked as verified, without paying for a full re-verification.

A plugin is a .NET class library that references `PlexCleaner.dll` and implements the `IProcessPlugin` interface:

```csharp
public interface IProcessPlugin
{
    string Name { get; }
    bool Initialize(IPluginHost host); // return false when incompatible, see host.PluginApiVersion
    Task<bool> ProcessFileAsync(string fileName, CancellationToken killToken, CancellationToken stopToken); // called once per file, return false on failure
}
```

`Initialize` receives an `IPluginHost` with the deterministic `PluginApiVersion`, the application and OS versions, and a `Serilog.ILogger` to log through. `ProcessFileAsync` reuses the public members of `ProcessFile` and `SidecarFile`, for example `new ProcessFile(fileName)` then `RepairMatroskaStructureAsync(...)`, and passes the two tokens to each call. The app's other types are internal, so a plugin cannot use them. The stop token asks the plugin to stop, and the kill token ends running tools at once. The plugin contract is version 2. A plugin built against version 1 fails to load, so port it to `ProcessFileAsync` and rebuild it against this release. Two examples are included:

- [`MatroskaHeaderCleanup`](./Plugins/MatroskaHeaderCleanup/) re-checks and repairs the Matroska seek-index structure on already-verified files.
- [`DtsTimestampRepair`](./Plugins/DtsTimestampRepair/) revisits files that an older version marked `RepairFailed`, re-verifies them, and losslessly repairs the timestamps (`setts`) when the non-monotonic DTS is demux-visible, clearing the flag on success; a detected DTS it cannot repair stays reported.

Notes:

- A plugin runs arbitrary code with the same privileges as PlexCleaner. Only run plugins you trust.
- The plugin type is created via reflection, so it must be a concrete class with a public parameterless constructor, and the assembly must contain exactly one `IProcessPlugin` implementation.
- Many processing helpers are gated by the settings file, for example verification only runs when `ProcessOptions.Verify` is enabled, so enable the relevant settings for the operation the plugin performs.
- Plugin loading uses runtime assembly loading and is not available in [AOT builds](#aot); use a standard build (the published binaries and Docker images are standard builds).
- A plugin binds to a specific `PlexCleaner.dll` and may need rebuilding across releases. `PluginApiVersion` only guards the plugin contract, but the public API a plugin calls can change in any release, so `Initialize` should also check `host.ApplicationVersion` against the PlexCleaner version the plugin was tested against (see the example).
- The `custom` command exits 1 when any file fails. This is stricter than `process` and the other per-file commands, which log failed files under `Error files` and still exit 0. A scheduled run over a library with a few corrupt files then does not fail every time. A plugin fails a file by returning `false` or throwing. A later `custom` run with `DtsTimestampRepair` exits 1 while a file it cannot repair stays `RepairFailed`.
- File processing is serial by default; if you enable `--parallel`, plugin code must be thread-safe.
- `ProcessFileAsync` is called for every file under `--mediafiles`, not only Matroska files. A plugin should filter by type (e.g. `SidecarFile.IsMkvFile(fileName)`) and return `true` to skip files it does not handle.
- A plugin that modifies a file must keep the sidecar in sync or the next normal run will invalidate the saved state. Follow the example flow. Confirm the file is Matroska and call `await processFile.GetMediaPropsAsync(killToken, stopToken)` to initialize the sidecar. Then modify through a `ProcessFile` helper such as `RepairMatroskaStructureAsync(...)` that refreshes the sidecar to match the changed file.

CLI example:

```shell
dotnet PlexCleaner.dll custom \
    --settingsfile /config/PlexCleaner.json \
    --pluginassembly /config/plugins/MatroskaHeaderCleanup.dll \
    --mediafiles /media/Movies \
    --mediafiles /media/Series
```

Docker Compose example (one-shot):

```yaml
services:

  plexcleaner-custom:
    image: docker.io/ptr727/plexcleaner:latest
    container_name: PlexCleaner-Custom
    user: ${USER_NONROOT_ID:?}:${USERS_GROUP_ID:?}  # Set in .env to your own IDs, e.g. USER_NONROOT_ID=1001 and USERS_GROUP_ID=100
    command:
      - /PlexCleaner/PlexCleaner
      - custom
      - --settingsfile=/media/PlexCleaner/PlexCleaner.json
      - --pluginassembly=/media/PlexCleaner/plugins/MatroskaHeaderCleanup.dll
      - --mediafiles=/media/Series
      - --mediafiles=/media/Movies
    environment:
      - TZ=Etc/UTC
    volumes:
      - /data/media:/media  # Media, config, and the plugin DLL are mounted here
```

## Questions or Issues

**For General Questions:**

- Use the [Discussions][discussions-link] forum for general questions, feature requests, and sharing working configurations.

**For Bug Reports:**

- Ask in the [Discussions][discussions-link] forum if you are not sure if it is a bug.
- Check the [Issues][issues-link] tracker for known problems first.
- When reporting a new bug, please include:
  - PlexCleaner version (`PlexCleaner --version`).
  - Operating system and architecture (Windows/Linux/Docker, x64/arm64).
  - Media tool versions (`PlexCleaner getversioninfo --settingsfile "<file>"`).
  - Complete command line and relevant configuration settings.
  - The full log, written by adding `--loglevel Debug --logfile "<file>"` to the command. Attach the file to the form's first field, since its Logs field takes only pasted text.
  - Sample media file information (`PlexCleaner getmediainfo --settingsfile "<file>" --mediafiles "<file>"`).
  - Steps to reproduce the issue.

See [`CONTRIBUTING.md`][contributing] for what never to post, who writes the changes, and how AI is used here.

## Testing

PlexCleaner includes multiple testing approaches for different scenarios:

- **Unit Tests**: Fast automated tests for code logic (no media files required).
- **Docker Tests**: Validate container functionality with sample media files.
- **Regression Tests**: Compare processing results across versions using real media files.

The majority of development and debugging time is spent figuring out how to deal with media file and media processing tool specifics affecting playback.

For repetitive test tasks pre-configured on-demand tests are included in VSCode [`tasks.json`](./.vscode/tasks.json) and [`launch.json`](./.vscode/launch.json), and VisualStudio [`launchSettings.json`](./PlexCleaner/Properties/launchSettings.json).\
Several of the tests reference system local paths containing media files, so you may need to make path changes to match your environment.

### Unit Testing

Unit tests validate core functionality without requiring media files. Run locally or in CI/CD pipelines.

```console
dotnet test
```

### Docker Testing

The [`test.sh`](./Docker/test.sh) script validates basic container functionality. It downloads sample files if no external media path is provided.

The [`test.sh`](./Docker/test.sh) test script is included in the docker build and can be used to test basic functionality from inside the container. It writes its output under `/tmp/PlexCleaner-Test`, so it runs as the same non-root user as the rest of the stack.

If an external media path is not specified the test will download and use the [Matroska test files][matroska-test-files-zip-link].

```shell
# Replace with your own IDs, from `id -u nonroot` and `getent group users | cut -d: -f3`
USER_NONROOT_ID=1001
USERS_GROUP_ID=100

docker run \
  -it --rm \
  --user "${USER_NONROOT_ID:?}:${USERS_GROUP_ID:?}" \
  --name PlexCleaner-Test \
  docker.io/ptr727/plexcleaner:latest \
  /Test/test.sh
```

### Regression Testing

Regression testing ensures consistent behavior across versions by comparing processing results on the same media files, down to the per-file processing decision.

The behavior of the tool is very dependent on the media files being tested. A reproducible process and its tooling live under [`RegressionTests/`](./RegressionTests/): a ZFS-clone harness that processes a curated collection of troublesome media through a given image tag, plus utilities that derive a machine-readable issue catalog, build a proven-equivalent reduced collection, and audit physical-error coverage. See [`RegressionTests/README.md`](./RegressionTests/README.md) for details.

## Development Tooling

Install development tools using winget (Windows):

```shell
winget install Microsoft.DotNet.SDK.11           # .NET 11 SDK
winget install Microsoft.VisualStudioCode        # Visual Studio Code
winget install Microsoft.VisualStudio.Community  # Visual Studio
```

Update .NET development tools:

```shell
dotnet tool restore               # Restore tools from manifest
dotnet tool update --all          # Update all .NET tools
dotnet husky install              # Reinstall git hooks
dotnet outdated --upgrade:prompt  # Interactive dependency updates
```

## Feature Ideas

Have a feature request or idea? Please check [GitHub Discussions][discussions-link] and [Issues][issues-link] first to see if it's already been proposed. If not, feel free to start a new discussion!

Some ideas being considered:

- Cleanup chapters (e.g. chapter markers that exceed media play time).
- Cleanup NFO files (e.g. verify schema, verify image URLs).
- Cleanup text-based subtitle files (e.g. convert file encoding to UTF8).
- Process external subtitle files (e.g. merge or extract).

## 3rd Party Tools

The third-party tools, libraries, and actions this project depends on.

- [7-Zip][sevenzip-link]: File archiver.
- [actionlint][actionlint-link]: GitHub Actions workflow linter.
- [AwesomeAssertions][awesomeassertions-link]: Assertion library for .NET tests.
- [CliWrap][cliwrap-link]: Process execution library for .NET.
- [Codecov][codecov-link]: Coverage reporting service.
- [CodeRabbit][coderabbit-link]: AI code review service.
- [coverage.py][coveragepy-link]: Code coverage tool for Python.
- [CSharpier][csharpier-link]: C# code formatter.
- [cspell][cspell-link]: Spell checker.
- [Docker][docker-link]: Container build and runtime platform.
- [dotnet-counters][dotnet-counters-link]: Performance counter monitor for .NET.
- [dotnet-coverage][dotnet-coverage-link]: Code coverage collection tool for .NET.
- [dotnet-dump][dotnet-dump-link]: Process dump collector and analyzer for .NET.
- [dotnet-outdated][dotnet-outdated-link]: Outdated NuGet dependency reporter.
- [editorconfig-checker][editorconfig-checker-link]: Line-ending and whitespace linter.
- [FFmpeg][ffmpeg-link]: Media transcoder.
- [GitHub Actions][github-actions-link]: CI and automation runner.
- [GitHub Copilot][github-copilot-link]: AI coding assistant and code reviewer.
- [GitHub Dependabot][dependabot-link]: Dependency update bot.
- [HandBrake][handbrake-link]: Video transcoder.
- [Husky.Net][husky-link]: Git hook manager for .NET.
- [ISO 639-2 language tags][iso639-2-link]: Language code standard.
- [ISO 639-3 language tags][iso639-3-link]: Language code standard.
- [jq][jq-link]: JSON processor.
- [markdownlint-cli2][markdownlint-cli2-link]: Markdown linter.
- [MediaInfo][mediainfo-link]: Media file inspector.
- [Microsoft.Testing.Platform][microsoft-testing-platform-link]: Test runner and extension host for .NET.
- [MKVToolNix][mkvtoolnix-link]: Matroska container toolset.
- [mypy][mypy-link]: Static type checker for Python.
- [NEbml][nebml-link]: EBML reader and writer for .NET.
- [Nerdbank.GitVersioning][nerdbank-gitversioning-action-link]: Version computation from git height.
- [OpenZFS][openzfs-link]: File system and volume manager.
- [Paths Filter][paths-filter-link]: GitHub action that filters jobs by changed paths.
- [Qodo][qodo-link]: AI code review service.
- [ReportGenerator][reportgenerator-link]: Coverage report generator.
- [RFC 5646 language tags][rfc5646-link]: Language tag standard.
- [ruff][ruff-link]: Python linter and formatter.
- [Serilog][serilog-link]: Structured logging library for .NET.
- [ShellCheck][shellcheck-link]: Shell script linter.
- [shfmt][shfmt-link]: Shell script formatter.
- [System.CommandLine][system-commandline-link]: Command-line parsing library for .NET.
- [Ubuntu][ubuntu-link]: Linux distribution.
- [uv][uv-link]: Python package and project manager.
- [vsdbg][vsdbg-link]: Command-line debugger for .NET.
- [xUnit.Net][xunit-link]: Test framework for .NET.

## Sample Media Files

- [DemoWorld][demo-world-link]
- [JellyFish][jellyfish-link]
- [Kodi][kodi-samples-link]
- [Matroska][matroska-test-files-link]
- [MPlayer][mplayer-samples-link]

## License

Licensed under the [MIT License][license]\
![GitHub License][license-shield]

<!-- Shields -->
[coverage-shield]: https://img.shields.io/codecov/c/github/ptr727/PlexCleaner/main?logo=codecov&label=Coverage
[docker-develop-version-shield]: https://img.shields.io/docker/v/ptr727/plexcleaner/develop?label=Docker%20Develop&logo=docker&color=orange
[docker-latest-version-shield]: https://img.shields.io/docker/v/ptr727/plexcleaner/latest?label=Docker%20Latest&logo=docker
[docker-status-shield]: https://img.shields.io/github/actions/workflow/status/ptr727/PlexCleaner/publish-release.yml?event=schedule&logo=github&label=Docker%20Build
[last-commit-shield]: https://img.shields.io/github/last-commit/ptr727/PlexCleaner?logo=github&label=Last%20Commit
[license-shield]: https://img.shields.io/github/license/ptr727/PlexCleaner?label=License
[pre-release-version-shield]: https://img.shields.io/github/v/release/ptr727/PlexCleaner?include_prereleases&filter=*-g*&label=GitHub%20Pre-Release&logo=github
[release-status-shield]: https://img.shields.io/github/actions/workflow/status/ptr727/PlexCleaner/publish-release.yml?event=schedule&logo=github&label=Releases%20Build
[release-version-shield]: https://img.shields.io/github/v/release/ptr727/PlexCleaner?logo=github&label=GitHub%20Release

<!-- Distribution -->
[actions-link]: https://github.com/ptr727/PlexCleaner/actions
[clone-link]: https://github.com/ptr727/PlexCleaner.git
[commits-link]: https://github.com/ptr727/PlexCleaner/commits/main
[discussions-link]: https://github.com/ptr727/PlexCleaner/discussions
[docker-hub-link]: https://hub.docker.com/r/ptr727/plexcleaner
[github-link]: https://github.com/ptr727/PlexCleaner
[issues-link]: https://github.com/ptr727/PlexCleaner/issues
[releases-latest-link]: https://github.com/ptr727/PlexCleaner/releases/latest
[releases-link]: https://github.com/ptr727/PlexCleaner/releases

<!-- Repo -->
[contributing]: ./CONTRIBUTING.md
[license]: ./LICENSE

<!-- External -->
[actionlint-link]: https://github.com/rhysd/actionlint
[awesomeassertions-link]: https://awesomeassertions.org/
[cliwrap-link]: https://github.com/Tyrrrz/CliWrap
[codecov-link]: https://about.codecov.io/
[coderabbit-link]: https://www.coderabbit.ai/
[codexffmpeg-releases-link]: https://github.com/GyanD/codexffmpeg/releases
[coverage-link]: https://app.codecov.io/gh/ptr727/PlexCleaner/tree/main
[coveragepy-link]: https://coverage.readthedocs.io/
[csharpier-link]: https://csharpier.com/
[cspell-link]: https://cspell.org
[demo-world-link]: https://www.demo-world.eu/2d-demo-trailers-hd/
[dependabot-link]: https://github.com/dependabot
[docker-link]: https://www.docker.com/
[docker-logging-link]: https://docs.docker.com/config/containers/logging/configure/
[dotnet-counters-link]: https://learn.microsoft.com/dotnet/core/diagnostics/dotnet-counters
[dotnet-coverage-link]: https://github.com/microsoft/codecoverage
[dotnet-download-link]: https://dotnet.microsoft.com/download
[dotnet-dump-link]: https://learn.microsoft.com/dotnet/core/diagnostics/dotnet-dump
[dotnet-install-linux-link]: https://docs.microsoft.com/en-us/dotnet/core/install/linux
[dotnet-install-windows-link]: https://docs.microsoft.com/en-us/dotnet/core/install/windows
[dotnet-monitor-link]: https://learn.microsoft.com/dotnet/core/diagnostics/dotnet-monitor
[dotnet-outdated-link]: https://github.com/dotnet-outdated/dotnet-outdated
[dotnet-publish-link]: https://learn.microsoft.com/en-us/dotnet/core/tools/dotnet-publish
[editorconfig-checker-link]: https://github.com/editorconfig-checker/editorconfig-checker
[emby-directplay-link]: https://support.emby.media/support/solutions/articles/44001920144-direct-play-vs-direct-streaming-vs-transcoding
[ffmpeg-link]: https://www.ffmpeg.org/
[filesystemwatcher-link]: https://docs.microsoft.com/en-us/dotnet/api/system.io.filesystemwatcher
[github-actions-link]: https://github.com/actions
[github-copilot-link]: https://github.com/features/copilot
[gsudo-link]: https://github.com/gerardog/gsudo
[handbrake-link]: https://handbrake.fr/
[handbrake-releases-link]: https://github.com/HandBrake/HandBrake/releases
[husky-link]: https://alirezanet.github.io/Husky.Net/
[ietf-language-tag-link]: https://en.wikipedia.org/wiki/IETF_language_tag
[iso639-2-link]: https://www.loc.gov/standards/iso639-2/langhome.html
[iso639-3-link]: https://iso639-3.sil.org/
[jellyfin-playmethod-link]: https://jellyfin.org/docs/plugin-api/MediaBrowser.Model.Session.PlayMethod.html
[jellyfish-link]: http://jell.yfish.us/
[jq-link]: https://jqlang.org/
[kodi-samples-link]: https://kodi.wiki/view/Samples
[markdownlint-cli2-link]: https://github.com/DavidAnson/markdownlint-cli2
[matroska-test-files-link]: https://github.com/ietf-wg-cellar/matroska-test-files
[matroska-test-files-zip-link]: https://github.com/ietf-wg-cellar/matroska-test-files/archive/refs/heads/master.zip
[mediainfo-download-link]: https://mediaarea.net/en/MediaInfo/Download/Windows
[mediainfo-link]: https://mediaarea.net/en-us/MediaInfo/
[microsoft-testing-platform-link]: https://learn.microsoft.com/dotnet/core/testing/microsoft-testing-platform-intro
[mkvtoolnix-download-link]: https://mkvtoolnix.download/downloads.html#windows
[mkvtoolnix-languages-link]: https://codeberg.org/mbunkus/mkvtoolnix/wiki/Languages-in-Matroska-and-MKVToolNix
[mkvtoolnix-link]: https://mkvtoolnix.download/
[mplayer-samples-link]: https://samples.mplayerhq.hu/
[mypy-link]: https://mypy-lang.org/
[native-aot-link]: https://learn.microsoft.com/en-us/dotnet/core/deploying/native-aot
[nebml-link]: https://github.com/OlegZee/NEbml
[nerdbank-gitversioning-action-link]: https://github.com/dotnet/Nerdbank.GitVersioning
[openzfs-link]: https://openzfs.org/
[paths-filter-link]: https://github.com/dorny/paths-filter
[plex-directplay-link]: https://support.plex.tv/articles/200250387-streaming-media-direct-play-and-direct-stream/
[qodo-link]: https://www.qodo.ai/
[reportgenerator-link]: https://github.com/danielpalme/ReportGenerator
[rfc5646-link]: https://www.rfc-editor.org/rfc/rfc5646.html
[ruff-link]: https://docs.astral.sh/ruff/
[serilog-link]: https://serilog.net/
[sevenzip-download-link]: https://www.7-zip.org/download.html
[sevenzip-link]: https://www.7-zip.org/
[shellcheck-link]: https://www.shellcheck.net/
[shfmt-link]: https://github.com/mvdan/sh
[system-commandline-link]: https://github.com/dotnet/command-line-api
[ubuntu-hub-link]: https://hub.docker.com/_/ubuntu
[ubuntu-link]: https://ubuntu.com/
[uv-link]: https://docs.astral.sh/uv/
[visualstudio-link]: https://visualstudio.microsoft.com/downloads/
[vscode-link]: https://code.visualstudio.com/download
[vsdbg-link]: https://learn.microsoft.com/visualstudio/debugger/remote-debugging-dotnet-core-linux-with-ssh
[winget-cli-issue-link]: https://github.com/microsoft/winget-cli/issues/3437
[xunit-link]: https://xunit.net/
