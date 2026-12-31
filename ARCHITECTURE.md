# PlexCleaner Architecture

This document describes the architecture, processing pipeline, and design patterns of PlexCleaner for contributors and agents working on the codebase. Cross-cutting agent and workflow governance lives in [AGENTS.md][agents] and [GOVERNANCE.md][governance], and the CI/CD workflow contract in [WORKFLOW.md][workflow]. C# code style lives in [CODESTYLE.md][codestyle], and GitHub Copilot review mechanics in [.github/copilot-instructions.md][copilot-instructions].

## Project Overview

PlexCleaner is a .NET 11.0 CLI utility that optimizes media files for Direct Play in Plex/Emby/Jellyfin by:

- Converting containers to MKV format
- Re-encoding incompatible video/audio codecs
- Managing tracks (language tags, duplicates, subtitles)
- Verifying and repairing media integrity
- Removing closed captions and unwanted content
- Monitoring folders for changes and automatically processing new/modified files

The tool orchestrates external media processing tools (FFmpeg, HandBrake, MkvToolNix, MediaInfo, 7-Zip) via CLI wrappers.

## Documentation

User-facing documentation is organized as follows:

- **[README.md][readme]**: Main project documentation, quick start, installation, usage, and FAQ.
- **[Docs/LanguageMatching.md][language-matching]**: Technical details on IETF/RFC 5646 language tag matching and configuration.
- **[Docs/CustomOptions.md][custom-options]**: FFmpeg and HandBrake custom encoding parameters, hardware acceleration setup, and encoder options.
- **[Docs/ClosedCaptions.md][closed-captions]**: Detailed technical analysis of EIA-608/CTA-708 closed caption detection methods and tools.
- **[HISTORY.md][history]**: Release notes and version history.

## Architecture

### Command Structure

PlexCleaner provides multiple commands:

- **process**: Batch process media files in specified folders, see [Process Command Logic][process-command-logic]
- **monitor**: Watch folders for changes and automatically process modified files
- **verify**: Verify media files using FFmpeg and FFprobe
- **remux**: Re-multiplex media files to MKV
- **reencode**: Re-encode media tracks using HandBrake or FFmpeg
- **deinterlace**: De-interlace media files
- **createsidecar**: Create sidecar files for existing media
- **gettoolinfo**: Display tool version information
- **gettagmap**: Analyze language tags across media files
- **getmediainfo**: Extract and display media properties
- **checkfornewtools**: Check for and download tool updates (Windows only)
- **defaultsettings**: Create default configuration file
- **createschema**: Generate JSON schema for configuration validation
- **removesubtitles**: Remove all subtitle tracks
- **removeclosedcaptions**: Remove embedded EIA-608/CTA-708 closed captions from video streams
- **updatesidecar**: Create or update sidecar files to current schema/tool info
- **getsidecarinfo**: Display sidecar file information
- **testmediainfo**: Test parsing media tool information for non-Matroska containers
- **getversioninfo**: Print application and media tool version information

### Fluent Builder Pattern for Media Tools

All media tool command-line construction uses fluent builders (`*Builder.cs`). Never concatenate strings:

```csharp
// Correct - fluent builder pattern
FfMpeg.GlobalOptions command = new FfMpeg.GlobalOptions(args)
    .Default()
    .Add(customOption);

// Wrong - string concatenation
string rawArguments = "-hide_banner " + option;
```

### Process Execution with CliWrap

All external process execution uses [CliWrap][cliwrap-link] (v3.x):

- Builders create `ArgumentsBuilder` instances
- Execute via `Cli.Wrap(toolPath).WithArguments(builder)`
- Use `BufferedCommandResult` for output capture
- See `MediaTool.cs` for base execution patterns
- `MediaTool.RunTool()` starts every child tool, with the kill token and the stop token passed as parameters

### Runtime Metrics

`Metrics.cs` owns a single `System.Diagnostics.Metrics.Meter` (`PlexCleaner.Process`) published for the whole process and read externally with `dotnet-counters` (no config flag, and instruments are inert until observed).

- Hooks: `ProcessDriver.ProcessFilesAsync` (the choke point every command and monitor cycle funnels through) drives the file/byte/in-flight instruments. The media tool classes call `Metrics.StartOperation()` around each heavy full-file operation, which drives the work gauges, `progress.ratio`, and `eta.seconds`. `Process.ProcessFilesAsync` records the per-`SidecarFile.StatesType` outcomes. `MediaTool` execution paths record `tool.duration`.
- `progress.ratio` weights each heavy full-file operation by time, not by file count or size. The estimate for an operation is its file size over the rate of its kind. The rate is a default until this run has measured that kind, then the measured bytes over the measured seconds. A finished operation counts its real time. A running one counts its elapsed time, and its estimate grows so that this stays at or below 95% of it.
- A running operation past 95% of its estimate suggests that its kind runs slower than the rate says, for example because the host load rose. Every running operation of the kind then uses the slowest such rate. One unusually slow file can therefore raise the ETA until it ends. Starting at 95% rather than 100% keeps the ETA from jumping. An operation of unknown size has no rate and is left out.
- Progress is not read from the tools. The total grows as operations are discovered rather than being summed up front, so the ratio can move back.
- `eta.seconds` is the longest time left of the running operations. They run side by side, so the longest one ends the known work. An extrapolation of the ratio over the run time reads far too low when a parallel run ends with one long operation. Files that wait and later steps of a file are not in the estimate.
- `eta.seconds` publishes nothing while the operation that would set it is overdue. Overdue means past 95% of the estimate at the rate of the finished operations, or at the default rate. The age and the size of such an operation say nothing about the time it has left. This happens when the host load rises while operations that started together run. An operation of unknown size has no estimate, so it counts as overdue.
- Only a run that exits with 0 and does the usual work of its kind measures a rate. A container or subtitle check, a single-track verify, and an audio-only re-encode do a different amount of work. Their time counts, but once they finish they leave the rate alone. So does a file of unknown size, and a kind needs one second of measured time in total. With `--quickscan` or `--testsnippets` a scan or an encode of any file size takes about the same time, so the rate says little there. A small file is then soon past that point and raises the ETA of the large ones.
- `StartOperation()` returns a handle. `Complete()` ends it, and disposing it without that aborts it and removes its work.
- `work.total` and `work.completed` count bytes, and nothing is derived from them.
- Run-scoped gauges (totals, in-flight, progress, ETA) reset per `ProcessFilesAsync` call, while the counters stay cumulative for the process. The file counts use `Interlocked`. The heavy operations of a run sit in one `RunWork` object behind a short lock, which the gauge callbacks take too. `BeginRun()` replaces that object, so an operation that ends late changes only its own run. Tags are bounded (`state`, `tool`, `operation`), with no filename tags.
- A gauge with no meaningful value publishes no measurement, since a placeholder such as 0 reads as a real value. `progress.ratio` publishes nothing until an operation starts. `eta.seconds` publishes nothing before that either, nor while a file is in flight and no operation runs. It also publishes nothing while the operation that would set it is overdue. `monitor.folders.pending` is published only while `Monitor` runs.

### Sidecar File System

Critical performance feature - DO NOT break compatibility:

- With `UseSidecarFiles` on, each `.mkv` gets a `.PlexCleaner` sidecar JSON file
- Contains: processing state, tool versions, media properties, file hash
- Hash: First 64KB + last 64KB of file (not timestamp-based)
- Schema versioned (`SchemaVersion: 5` in `SidecarFileJsonSchema5`, global alias in `GlobalUsings.cs`)
- A `Verified`, `VerifyFailed` or scanned state skips only the checks that read it, see [Sidecar Refresh][sidecar-refresh]
- State flags are bitwise: `StatesType` enum with `[Flags]` attribute
- Sidecar operations: `OpenAsync()`, `CreateAsync()`, `Read()`, `UpdateAsync()`, see [Sidecar Refresh][sidecar-refresh]

### Media Tool Abstraction

- `MediaTool` base class defines tool lifecycle
- Each tool family has: Tool class, Builder class, Info schema
- Tool version info retrieved from CLI output, cached in `Tools.json`
- Windows supports auto-download via `GitHubRelease.cs`; Linux uses system tools
- Tool paths: `ToolsOptions.UseSystem` or `RootPath + ToolFamily/SubFolder/ToolName`
- Tool execution: Base `ExecuteAsync()` method with cancellation, logging, and error handling, started through `RunTool()`
- Version checking: `GetInstalledVersionAsync()`, `GetLatestVersionAsync()` (Windows only)
- Minimum version: `MediaTool.MinimumVersion` sets one minimum per tool family, and `Tools.VerifyToolsAsync()` fails startup before processing when an installed tool is older
- Version-dependent tool behavior raises its family's minimum rather than branching per version at a call site

### Media Properties and Track Management

**MediaProps hierarchy:**

- `MediaProps`: Container for all media information (video, audio, subtitle tracks)
- `TrackProps`: Base class for all track types
  - `VideoProps`: Video track properties (format, resolution, codec, HDR, interlacing)
  - `AudioProps`: Audio track properties (format, channels, sample rate, codec)
  - `SubtitleProps`: Subtitle track properties (format, codec, closed captions)

**Track properties:**

- Language tags: ISO 639-2B (`Language`) and RFC 5646/BCP 47 (`LanguageIetf`)
- Flags: Default, Forced, HearingImpaired, VisualImpaired, Descriptions, Original, Commentary
- State: one of None, Keep, Remove, Unsupported, what happens to the track as a whole
- Actions: any combination of SetLanguage, SetFlags, ReMux, ReEncode, DeInterlace, what the track needs done, see [Track State and Actions][track-state-and-actions]
- Title, Format, Codec, Id, Number, Uid

**Track selection (`SelectMediaProps.cs`):**

- Separates tracks into Selected/NotSelected categories
- Used for language filtering, duplicate removal, codec selection
- Move operations: `Move(track, toSelected)`, `Move(trackList, toSelected)`
- State assignment: `SetState(selectedState, notSelectedState)`
- Action assignment: `SetActions(actions)` adds the actions to the selected tracks and clears them from the not selected tracks

### Language Tag Management

**IETF/RFC 5646 Support:**

- Uses external package `ptr727.LanguageTags` for language tag parsing and matching
- Tag format: `language-extlang-script-region-variant-extension-privateuse`
- Matching: Left-to-right prefix matching via `LanguageLookup.IsMatch()`
- Conversion: ISO 639-2B <-> RFC 5646 via `GetIsoFromIetf()`, `GetIetfFromIso()`
- Special tags: `und` (undefined), `zxx` (no linguistic content), `en` (English)

**Language processing:**

- Only MkvMerge reports IETF tags, and a missing one is derived from the ISO 639-2B tag
- MkvMerge normalizes to IETF tags when `SetIetfLanguageTags` enabled
- FfMpeg and HandBrake drop the IETF tags when they write a file, and both change the track flags. HandBrake drops the flags and marks tracks default on its own. FfMpeg marks the first audio track and the first subtitle track default when several tracks of that type exist and none is default.
- Each of their rewrites restores the tags and the flags with MkvPropEdit before the output replaces the original, from the original input's track list. `Convert.RestoreTagsAndFlagsAsync()` first checks that the output keeps each track's number, type, and ISO 639-2B tag. Otherwise the rewrite fails, and the original stays. A video track the rewrite writes as `und` passes, since HandBrake writes it that way and the restore sets it. A HandBrake output holds the video, then the audio, then the subtitle tracks, so `GetHandBrakeTrackOrder()` numbers copies of the tags and flags that way.
- `MkvPropEditTool.RestoreTrackFlagsAsync()` sets the original flags on every track, and clears a default flag the original did not set. It leaves out a flag that only the title implies.
- Flags are restored only from a Matroska input, since MkvMerge reports no default flag for another container. The FfMpeg remux fallback also restores the tags only for a Matroska input, since another container carries no IETF tags.
- FFprobe uses tag metadata which may differ from track metadata
- Track validation: Checks ISO/IETF consistency, sets error states for mismatches

### Monitor Mode

**File system watching:**

- Uses `FileSystemWatcher` to monitor specified folders
- Monitors: Size, CreationTime, LastWrite, FileName, DirectoryName
- Handles: Changed, Created, Deleted, Renamed events
- Queue-based: Changes added to watch queue with timestamps

**Processing logic:**

- Files must "settle" (no changes for `SettleTime`, 60 seconds by default) before processing
- A settled folder is listed with its subfolders. A subfolder that is still queued is left alone until it settles
- Files must not be held open by a writer, and a folder holding one waits another settle time. A file that denies access does not hold its folder back, and it fails on its own when processed
- Cleanup: deletes empty folders when `DeleteEmptyFolders` is on, see [Run Flow][run-flow]
- Pre-process: Optional initial scan of all monitored folders on startup

**Concurrency:**

- Lock-based queue management (`_watchLock`)
- Periodic processing (awaited 1-second interval)
- Supports parallel processing when `--parallel` enabled

### XML and JSON Parsing

AOT-safe parser in `MediaInfoXmlParser.cs`, avoiding `XmlSerializer` (not AOT-compatible):

- **GenericXmlToJson()**: Converts any XML file to JSON format
  - Used by the sidecar v4 to v5 upgrade, which converts the stored MediaInfo XML to JSON
  - Preserves every element below the root with its attributes, except namespace and `xsi` attributes
  - Does not write the root element's own attributes
  - Handles attributes: prefix with `@` for elements with children, no prefix for leaf elements
  - Detects arrays: elements appearing multiple times become JSON arrays
  - Two-pass algorithm: collect children to detect arrays, then write JSON
  - Reads with `XmlReader` into an in-memory `ElementData` tree, then writes it with `Utf8JsonWriter`
  - Special handling for MediaInfo's mixed attribute/text content format (creatingLibrary)

Parser design patterns:

- Forward-only `XmlReader` with depth tracking
- Recursive `ElementData` tree for generic XML-to-JSON conversion
- Namespace filtering (skip `xmlns`, `xsi` attributes)
- Special handling for MediaInfo's mixed attribute/text content format

### Extensions Pattern

**Modern C# 13 extension syntax:**

- Uses implicit class extensions: `extension(ILogger logger)`
- Provides context-aware helper methods
- Examples:
  - `LogAndPropagate()`: Log exception and return false (propagates error)
  - `LogAndHandle()`: Log exception and return true (handles error for catch clauses)
  - `LogOverrideContext()`: Create scoped logger with LogOverride context

## Process Command Logic

The diagrams below trace the `process` command from the command line to the result of each file. They describe what the code does today, including branches that look wrong, so a reader can compare code and docs branch by branch.

Conventions used in every diagram:

- A label that starts with `Name()` or `Type.Name()` names the method that runs that node. `ArchitectureDiagramTests` checks that each named method exists, so a rename breaks the test until the diagram follows. An unqualified name resolves against the core process classes the test lists. A name more than one of them defines must carry its `Type.` prefix. Pipeline `P` nodes name `ProcessFile` steps, which the step order check holds to `Process.cs` instead.
- Any other label is prose, and an option name in it refers to the settings file or a command-line flag.
- A rounded node is an exit.
- "State has" names the sidecar `StatesType` flags. A track's own state and actions are always named as the track state or a track action.
- A tool step drawn without a fail edge still fails the file when its tool fails.
- A node styled with a dashed red border is a suspect branch. Its `S` number points into [Suspect Branches][suspect-branches].
- Change a diagram in the same change that moves a branch it draws.

### Run Flow

`Program.ProcessCommandAsync()` drives one run, and `Monitor.ProcessChangesAsync()` joins the same flow for each batch of settled folders. `CreateAsync()` sets the thread count to 1 without `--parallel`. With `--parallel`, a `--threadcount` of 0 becomes half the cores, clamped to 1 through 4. Any other value is clamped to 1 through the core count.

```mermaid
flowchart TD
  A0["Main(): create the lifetime owner, hooked for SIGINT, SIGTERM and SIGHUP"] --> A["Main(): parse the command line"]
  A --> A1{"Help, version, or parse error?"}
  A1 -->|yes| AX["Invoke the parser result"]
  A1 -->|no| B["ProcessCommandAsync()"]
  B --> C["Program.CreateAsync(): LoadSettings(), log versions, set thread count"]
  C --> C1{"ToolsOptions.AutoUpdate on?"}
  C1 -->|yes| C2["Tools.CheckForNewToolsAsync(): a failure is logged and ignored, a stop returns 1"]
  C1 -->|no| C3
  C2 --> C3["Tools.VerifyToolsAsync()"]
  C --> |settings fail or stop requested| R1
  C3 -->|fail| R1["Return 1"]
  C3 --> D["ProcessDriver.GetFiles(): a folder adds all of its files recursively"]
  MON["Monitor.ProcessChangesAsync(): one batch of settled folders"] --> D
  D -->|"cancel, or an error in the process command"| R1
  D --> F["Process.ProcessFilesAsync(): see Dispatch and Results"]
  F -->|cancel| R1
  F --> G["Process.DeleteEmptyFolders(): DeleteEmptyFolders option, input folders only"]
  G -->|"cancel, or an error in the process command"| R1
  G -->|"monitor batch done"| MON2(["Back to the monitor loop"])
  G -->|"process command"| W{"A settings or results file write failed?"}
  W -->|yes| R1
  W -->|no| R0["Return 0, also when single files failed"]
  R0 --> S{"Fault or signal recorded?"}
  R1 --> S
  AX --> S
  S -->|fault| EF(["Exit 1"])
  S -->|signal| ES(["Exit by the signal, or 128 plus its number as PID 1 or on Windows"])
  S -->|neither| EN(["Exit with the returned code"])
```

`Process.ProcessFilesAsync()` logs a failed write of the settings file or the results file as an error and carries on. The `process` command still runs `DeleteEmptyFolders()`, then returns 1.

`Monitor.ProcessChangesAsync()` runs the same `GetFiles()`, `ProcessFilesAsync()` and `DeleteEmptyFolders()` sequence for each batch of folders that have been quiet for the settle time. A successful batch returns to the monitor loop, also after a failed settings or results write. A folder that cannot be listed is logged and queued again, and a failed empty folder delete is logged. Neither ends the loop. The delete also removes a settled folder that held a file before the batch, and each parent that leaves empty, but never a monitored folder. A settled folder that held no file stays, since a copy can be about to fill it. It is deleted when a folder above it settled in the same batch. A file processing failure outside the per-file handling ends the loop, and the monitor command then exits with 1. A watcher error or an exception in a watcher callback is a fault and exits with 1. A signal ends the loop and the command exits by the signal.

### Dispatch and Results

`ProcessDriver.GetFiles()` neither sorts nor removes duplicates, so the processing order is not defined. Grouping by the path without its extension runs a media file and its sidecar in sequence.

```mermaid
flowchart TD
  A["ProcessDriver.ProcessFilesAsync()"] --> B["Group the files by path without extension, ignoring case"]
  B --> C["Parallel.ForEachAsync over the groups, ThreadCount wide, serial when ThreadCount is 1"]
  C --> D["Take the next file of the group, files in a group run in sorted order, ignoring case"]
  D --> E["Process.ProcessFileAsync(): see Per-File Pipeline"]
  E --> L1{"Cancelled?"}
  L1 -->|yes| L2["Return false, no result row"]
  L1 -->|no| L3{"Ignored?"}
  L3 -->|yes| L4["Return the result, no state metrics and no result row"]
  L3 -->|no| L5["Record metrics and a result row"]
  L2 --> K{"Cancel requested?"}
  L4 --> K
  L5 --> K
  K -->|yes| X1["OperationCanceledException leaves ForEachAsync"]
  K -->|no| K1{"Result false?"}
  K1 -->|yes| K2["Log the error and count it"]
  K1 -->|no| N
  K2 --> N{"More files in the group?"}
  N -->|yes| D
  N -->|no| C
  E -->|"exception escaping ProcessFileAsync() while no cancel is requested"| E1["Log it and fail the file, no result row"]
  E1 --> K
  E -->|"exception after a cancel request"| X3["Record the first exception, the cancel handler logs it once"]
  X1 --> RF["Run result false"]
  X3 --> RF
  C -->|all groups done| RT["Run result true, whatever the error count"]
  RF --> P["FinishProcessing(): log the error, modified and VerifyFailed files"]
  RT --> P
  P --> Q{"RegisterInvalidFiles option on?"}
  Q -->|yes| Q1["RegisterInvalidFiles(): add each path the run judged invalid to FileIgnoreList, unless the file changed after the verdict"]
  Q -->|no| W
  Q1 --> Q2["IsMissingFile(): prune the entries whose file is gone from a folder that exists"]
  Q2 --> Q3{"FileIgnoreList changed, or an earlier settings write failed?"}
  Q3 -->|yes| Q4["Lock, read, and write the settings file, a failure is logged and retried by the next monitor batch"]
  Q3 -->|no| W
  Q4 --> W{"--resultsfile set?"}
  W -->|yes| W1["Write the results JSON, a failure is logged"]
  W -->|no| Z(["Return the run result, and whether a write failed"])
  W1 --> Z
```

`IsMissingFile()` keeps an entry whose folder is missing, so the entries of an unmounted share stay. It lists the folder and compares names ignoring case, and it keeps the entry when the listing fails.

### Per-File Pipeline

`Process.ProcessFileAsync()` runs one file through the steps below, in this order. The node ids `P01` onward follow the order of the step calls in `Process.ProcessFileAsync()`, and `ArchitectureDiagramTests` fails when they differ.

A step that returns false leaves the chain at the abort node, except `DeleteMismatchedSidecarFile()` and `DeleteNonMkvFile()`, whose false return ends the file as a success. From `RemuxByExtensionAsync()` on, a cancel seen after a step does the same. `DeleteNonMkvFile()`, `IsSidecarWriteable()`, `MakeExtensionLowercaseAsync()` and `VerifyMediaInfo()` have no cancel check after them. A step that throws while no cancel is requested also leaves the chain at the abort node.

```mermaid
flowchart TD
  G1{"In FileIgnoreList or matched by FileIgnoreMasks?"} -->|yes| IGN(["Ignored, result true"])
  G1 -->|no| G2{"File exists?"}
  G2 -->|no| NOF(["Result false, no state and no delete"])
  G2 -->|yes| G3["Create the ProcessFile state holder and save the write time"]
  G3 --> P01["IsWriteable()"]
  P01 -->|"read-only, skipped"| AB
  P01 --> P02["DeleteMismatchedSidecarFile()"]
  P02 -->|"orphan sidecar deleted"| SKP
  P02 --> G4{"SidecarFile.IsSidecarFile()"}
  G4 -->|yes| IGN
  G4 -->|no| P03["RemuxByExtension(): ReMux, ReMuxExtensions, Verify"]
  P03 --> P04["DeleteNonMkvFile(): DeleteUnwantedExtensions"]
  P04 -->|"not MKV, deleted or skipped"| SKP(["Result true, not ignored"])
  P04 --> P05["IsSidecarWriteable()"]
  P05 -->|"sidecar exists and is read-only, skipped"| AB
  P05 --> P06["MakeExtensionLowercase()"]
  P06 --> P07["GetMediaProps(): see Sidecar Refresh"]
  P07 --> MAIN
  subgraph MAIN["Media steps"]
    P08["VerifyContainer(): Verify"] --> P09["VerifySubtitleEncoding(): Verify"]
    P09 --> P10["RemuxNonMkvContainer(): ReMux"]
    P10 --> P11["RemuxRemoveExtraVideoTracks(): ReMux"]
    P11 --> P12["VerifyTrackCounts()"]
    P12 --> P13["RemuxDuplicateTrackUids(): ReMux"]
    P13 --> P14["RemoveCoverArt(): ReMux"]
    P14 --> P15["RemoveTags(): RemoveTags"]
    P15 --> P16["VerifyMediaInfo()"]
    P16 --> P17["RepairMetadataErrors(): AutoRepair"]
    P17 --> P18["RepairMatroskaStructure(): Verify"]
    P18 --> P19["RemoveClosedCaptions(): RemoveClosedCaptions"]
    P19 --> P20["DeInterlace(): DeInterlace"]
    P20 --> P21["SetUnknownLanguageTracks(): SetUnknownLanguage"]
    P21 --> P22["RemoveUnwantedLanguageTracks(): RemoveUnwantedLanguageTracks"]
    P22 --> P23["RemoveDuplicateTracks(): RemoveDuplicateTracks"]
    P23 --> P24["RepairDefaultFlags(): SetTrackFlags"]
    P24 --> P25["ReEncode(): ReEncode"]
    P25 --> P26["VerifyAndRepair(): Verify, AutoRepair"]
  end
  P26 --> G6{"Any step from RemoveCoverArtAsync() onward has modified the file?"}
  G6 -->|yes| CLEAN
  G6 -->|no| P37
  subgraph CLEAN["Cleanup re-run"]
    P27["DeInterlaceAfterRepair(): DeInterlace"] --> P28["RemoveCoverArt(): ReMux"]
    P28 --> P29["RemoveTags(): RemoveTags"]
    P29 --> P30["RepairMetadataErrors(): AutoRepair"]
    P30 --> P31["RepairMatroskaStructure(): Verify"]
    P31 --> P32["RemoveClosedCaptions(): RemoveClosedCaptions"]
    P32 --> P33["SetUnknownLanguageTracks(): SetUnknownLanguage"]
    P33 --> P34["RemoveUnwantedLanguageTracks(): RemoveUnwantedLanguageTracks"]
    P34 --> P35["RemoveDuplicateTracks(): RemoveDuplicateTracks"]
    P35 --> P36["RepairDefaultFlags(): SetTrackFlags"]
  end
  P36 --> P37["SetLastWriteTimeUtc(): RestoreFileTimestamp"]
  P37 --> P38["VerifyMediaInfo()"]
  P38 --> OK(["Result true"])
  P03 -.->|"false or cancel"| AB
  P06 -.->|false| AB
  P07 -.->|"false or cancel"| AB
  MAIN -.->|"any step false or cancel"| AB
  CLEAN -.->|"any step false or cancel"| AB
  P37 -.->|"false or cancel"| AB
  P38 -.->|false| AB
  THR["Any step throws while no cancel is requested"] -.-> AB
  AB["Abort the file, failedOperation names the step"] --> G5{"Skipped as read-only, or a step threw?"}
  G5 -->|yes| RET(["Result false, return the state and final path"])
  G5 -->|no| HF{"HandleFailedFileAsync(): state already ProcessFailed, cancelled, a rename target held another file, or a tool run for the file failed to launch, threw, reported a full disk, or was killed by a signal outside Windows, a file that could not be read in full, a sidecar save that failed, or another program replaced the media?"}
  HF -->|"yes, keep the file as it is"| RET
  HF -->|no| HI{"Judged invalid in this run?"}
  HI -->|"yes, RegisterInvalidFiles on"| RET
  HI -->|"yes, DeleteInvalidFiles on"| DF["DeleteFailedFile(): delete the media file, then the sidecar of an MKV file"]
  DF -->|deleted| RET
  DF -->|"delete failed"| PF
  HI -->|"no, or neither option on"| PF["SetProcessFailedAsync(): save ProcessFailed in the sidecar of an MKV file that can be read in full"]
  PF --> RET
```

`ProcessDriver.ProcessFilesAsync()` counts the tool runs of each file that fail to launch, are cancelled, or throw, since such a run leaves the media unjudged. A failing disk or a lost network share makes healthy media look damaged. So a verify that finds damage counts as a failed run when `CanReadMediaAsync()` cannot read the whole file. `SetInvalidAsync()` makes sure of the same read before it judges a file invalid. The steps that save `VerifyFailed`, `RepairFailed`, or `ProcessFailed` do so only after it. A file that cannot be read is not judged, so the next run tries it again. Outside Windows, `ProcessFilesAsync()` counts a tool run a signal terminates the same way, since that run ended before a result. A tool run that fails and reports a full disk counts too. So does an FfProbe verify run that exits non-zero and names no damage. So does a sidecar save that fails, or one refused because the media was replaced. So does a failed read of the media hash, since the file then looks replaced. `ProcessFilesAsync()` counts a verify run a signal terminates apart, since an external kill and a crash on corrupt media exit alike. `HandleFailedFileAsync()` keeps a file that had any such tool run as it is, so the next run tries it again. It does the same for a cancel, and for media another program replaced or removed since it was last read. It also keeps a file whose remux or rename target already held another file, since the sidecar there names that file.

Only a verdict judged in this run counts as invalid media, held in memory as `InvalidReason` rather than as a sidecar flag. A container check, a verify, or a repair that fails judges the media. So do the media tools rejecting the file in `GetMediaPropsAsync()`, and both MkvMerge and FfMpeg failing to remux its container. So does MkvMerge naming an MP4 chunk it could not read. A read error that clears can fail any of those once. So `CanTryAgainAsync()` reads the whole file, the step runs again, and only a second failure judges the media. A repair that fails with post-decode only timestamps is not such a verdict. Nor is a `VerifyFailed` carried in from an earlier run's sidecar. With `RegisterInvalidFiles` on, an invalid file is kept and added to `FileIgnoreList` after the run. The entry is by name, so a file whose length or hash changed after the verdict is not added. With `DeleteInvalidFiles` on, it is deleted. Setting both fails configuration validation. A media delete that throws is logged, and the file counts as not deleted. When the sidecar delete that follows throws, it is logged, and the file still counts as deleted with `FileDeleted` set.

Every other failed file is kept and takes the single terminal state `ProcessFailed`. That covers a processing failure, a policy failure such as an audio-only file, and an invalid file with neither option on. In the `process` command, `GetMediaPropsAsync()` fails a file whose sidecar holds `ProcessFailed` before any other step runs. So no later run processes it again until the media changes, or the FfProbe, MkvMerge, or MediaInfo version the sidecar records changes with `SidecarUpdateOnToolChange` on. An explicit command such as `verify`, and a plugin, still reach the file. Without a sidecar, for a file that is not MKV, or for one the media tools reject, nothing keeps the state. So the next run processes the file again. A plugin's `RepairTimestampsAsync()` that verifies clean or repairs clears `ProcessFailed`, and so does a `VerifyAndRepairAsync()` that newly sets `Verified` or repairs. A `Verified` already saved skips the verify and leaves the flag. So does the `verify` command, which saves no state.

After `VerifyAndRepairAsync()`, when any step from `RemoveCoverArtAsync()` onward has modified the file, `DeInterlaceAfterRepairAsync()` runs first. It scans again only a file whose interlace scan was skipped and that a repair or a video re-encode replaced, per "Deinterlace" below. Then the steps from `RemoveCoverArtAsync()` through `RepairDefaultFlagsAsync()` run again, except `VerifyMediaInfo()` and `DeInterlaceAsync()`. A rewrite by FfMpeg or HandBrake can undo their work. Otherwise the first pass already ran on the final media, so running the steps again would change nothing.

`VerifyTrackCounts()` fails a file with no video track or more than one, and only warns when there is no audio track. `VerifyMediaInfo()` fails a file when FfProbe, MkvMerge and MediaInfo disagree on the track count of any type. A rename from a remux or the lowercase step reaches the result as the new path. `RemuxByExtensionAsync()` and `MakeExtensionLowercaseAsync()` fail the file before they write anything when another file holds the target name.

### Sidecar Refresh

Every step that changes the file calls `RefreshAsync()`. The exception is a subtitle conversion before a remux by extension, since that remux makes the call. `RefreshAsync(newName)` adds `FileReNamed` when the path changed, then reloads the media info. `GetMediaPropsAsync()` calls `RefreshAsync(false)`, and once more with `true` when the media tools reject the file. It then fails a file that any tool reports as unsupported, and in the `process` command a file whose state holds `ProcessFailed`. A step that only changes the state calls `SaveStateAsync()`, which calls `RefreshAsync(false)` only with `UseSidecarFiles` on.

```mermaid
flowchart TD
  R0["RefreshAsync(): modified true forces a sidecar update"] --> R1{"UseSidecarFiles option on?"}
  R1 -->|no| R2["MediaProps.GetMediaPropsAsync(): run all tools, state is not persisted"]
  R1 -->|yes| O0["SidecarFile.OpenAsync()"]
  O0 --> O1{"Sidecar already loaded in this run?"}
  O1 -->|yes| U0
  O1 -->|no| O2{"Sidecar file exists?"}
  O2 -->|no| CR["SidecarFile.CreateAsync(): run tools, write the JSON"]
  CR --> CRX(["Sidecar created"])
  O2 -->|yes| RD["Read(): load the JSON, its state replaces the in-memory state"]
  RD -->|read fails| CR
  RD --> M1{"IsMediaCurrent(): size and hash match?"}
  M1 -->|no| M2["State becomes FileModified, all other flags reset"]
  M1 -->|yes| T1
  M2 --> T1{"SidecarUpdateOnToolChange on and IsToolsCurrent() false?"}
  T1 -->|yes| T2["On a failed file, clear VerifyFailed, RepairFailed, PostDecodeTimestamps, ProcessFailed and the scan flags"]
  T1 -->|no| SD
  T2 --> SD["SidecarFile.OpenAsync(): add back the flags the state held before the read"]
  SD --> T3{"Media changed, or the tool change above applied?"}
  T3 -->|yes| T4["Treat as modified"]
  T3 -->|no| U0
  T4 --> U0{"Modified, or state differs from the JSON?"}
  U0 -->|no| UX(["Sidecar up to date"])
  U0 -->|yes| U1{"UpdateAsync(): not modified, media changed, and no ProcessFailed from a failed in-place edit?"}
  U1 -->|yes| UX3(["State becomes FileModified, all other flags reset, tool error, nothing written"])
  U1 -->|no| UP["Rerun the tools and record their versions when modified, the media changed, or AreToolsCurrent() is false"]
  UP --> UX2(["Sidecar written"])
```

`AreToolsCurrent()` is false when a tool changed with `SidecarUpdateOnToolChange` on. With the option off, a tool upgrade alone never reruns the tools, and the sidecar keeps the tool versions it recorded until they rerun. A rename onto a name that has a sidecar keeps `FileReNamed` and the flags the renaming step set. `SidecarFile.OpenAsync()` adds them to the stored state. When the media differs from that sidecar, `OpenAsync()` drops the verify results, `SidecarFile.VerifyStates`, from the flags it adds.

`IsMediaCurrent()` logs a changed write time and ignores it, because the write time is unreliable over SMB. When only the state is saved and the size or hash changed, another program replaced the file. The save then fails and writes nothing, and the next run starts over on the new file. A failed in-place edit also changes the file, so `EditInPlaceAsync()` records it in `SidecarFile.EditFailed`, and the save of its `ProcessFailed` still goes through. `SidecarFile.RecordMediaRead()` holds the size and hash of the media in memory before the tools read it. A sidecar loaded from disk supplies its own. So `SidecarFile.IsMediaReplaced()` works with `UseSidecarFiles` off too. The sidecar stores that same size and hash. So a file replaced while the tools read the old one is out of sync on the next run.

`IsMediaReplaced()` guards every step that changes the file after a read. `EditInPlaceAsync()` does not edit a file that was already replaced, since the edit names tracks of the old one. `ReplaceMedia()` drops a rewrite of the old file rather than overwrite the new one. The remux and re-encode steps in `Convert` take the same check as a parameter. They call it before they move their output or delete the input. `RemuxByExtensionAsync()` runs before the first media read, so it records the file itself. `SetLastWriteTimeUtcAsync()` does not write the old timestamp to a new file. A replacement between the check and the move is not detected.

The sidecar holds media info and state flags. Only `ProcessFailed` skips a whole file, and only in the `process` command. A `Verified` or `VerifyFailed` flag skips only the checks that read it, such as verify and the scans for interlacing and closed captions. A clean scan of the whole file sets `ScannedInterlace` or `ScannedCaptions`, which skips only that scan. A later step that rewrites the file keeps both flags, because no step adds captions or interlacing to the media it writes. An idet scan past FFmpeg's decode error rate sets no flag, because its counts cover only the frames that decoded. `ReEncodeAsync()` and `DeInterlaceAsync()` clear `SidecarFile.VerifyStates` when they replace the file, so the new media is verified again. `RemoveClosedCaptionsAsync()` keeps them, because removing the caption NAL units leaves the decoded frames unchanged.

### Remux and Container Steps

The remux steps rewrite the container and set `ReMuxed`. `RemoveTagsAsync()` and `RemoveAttachmentsAsync()` edit the file in place with MkvPropEdit.

Every step that rewrites the file writes its output through MkvMerge. That MkvMerge pass uses `MkvMergeBuilder.InputOptions.Default()`, which drops global tags, track tags, attachments, and buttons. That covers remux, track removal, re-encode, deinterlace, and closed caption removal. It also covers the lossless timestamp repair, repair by re-encode, and the cover art remux, the FfMpeg remux fallback included. The pass drops them whatever `RemoveTags` says, so an FfMpeg or HandBrake rewrite does not add tags to the output. `RemoveTags` is the explicit removal, and it clears tags and attachments in place with MkvPropEdit. With it off, a file keeps its tags only while no MkvMerge pass rewrites it. The FfProbe and MediaInfo cover art paths clear attachments in place whatever `RemoveTags` says. The FfProbe path also forces `RemoveTagsAsync()`, as the cover art flow below shows.

`Convert.ReMuxToMkvAsync()` remuxes the whole file to the `.mkv` name, and a node that names it without a track selection runs this flow. With a track selection, it remuxes once with MkvMerge to `.tmp3`, with no FfMpeg fallback. It then checks the input and moves the output the same way. `Convert.ReMuxToMkvRejectedAsync()` runs the same flow and also reports when FfMpeg rejected the file after MkvMerge failed. When MkvMerge names an MP4 chunk it could not read, the file is cut off. The flow then rejects it with no FfMpeg fallback, since FfMpeg writes the shorter file with no error. When MkvMerge warns that it replaced subtitle text, the flow fails with no FfMpeg fallback too, and rejects nothing.

```mermaid
flowchart TD
  X0["Convert.ReMuxToMkvAsync()"] --> X1["MkvMerge remux to .tmp2"]
  X1 -->|fail| X2{"Cancelled?"}
  X2 -->|yes| XF(["Fail"])
  X2 -->|"no, but an MP4 input is cut off, or subtitle text was replaced"| XF
  X2 -->|no| X3["FfMpeg remux to .tmp2"]
  X3 -->|fail| XF
  X3 --> X4["ReMuxAsync(): MkvMerge pass over the FfMpeg output"]
  X4 -->|fail| XF
  X4 --> X10["The input's MkvMerge track list, read here when the caller passed none"]
  X10 -->|"read cancelled"| XF
  X10 --> X9["RestoreTagsAndFlagsAsync() when the input is Matroska"]
  X9 -->|fail| XF
  X1 --> X11{"Input replaced since it was read?"}
  X9 --> X11
  X11 -->|"yes, delete the temp file"| XF
  X11 -->|no| X5{"The .mkv name is the input file itself?"}
  X5 -->|yes| X6["Move over the input"]
  X5 -->|no| X7["Move to the .mkv name"]
  X6 -->|"move fails"| XT(["Throw after deleting the temp file, the input stays"])
  X7 -->|"move fails, another file there included"| XT
  X7 -->|moved| X8["Delete the input, a failed delete is logged"]
  X6 -->|moved| XOK(["Done"])
  X8 --> XOK
```

`RemuxByExtensionAsync()` remuxes a file whose extension is in `ReMuxExtensions`, and the result continues under the `.mkv` name.

```mermaid
flowchart TD
  A0["RemuxByExtensionAsync()"] --> A1{"ReMux option on or the remux command, and the extension is in ReMuxExtensions?"}
  A1 -->|no| AOK(["Continue"])
  A1 -->|yes| A2{"IsRenameCollision(): another file holds the .mkv name?"}
  A2 -->|yes| AF(["Fail, the file is not deleted"])
  A2 -->|no| A3{"process command, and VerifyContainerAsync() or VerifySubtitleEncodingAsync() fails?"}
  A3 -->|yes| AV(["Fail"])
  A3 -->|no| AR(["Convert.ReMuxToMkvRejectedAsync()"])
```

`RemuxNonMkvContainerAsync()` remuxes an `.mkv` file whose container is not Matroska, in place under the same name.

```mermaid
flowchart TD
  B0["RemuxNonMkvContainerAsync()"] --> B1{"Container is Matroska?"}
  B1 -->|yes| BOK(["Continue"])
  B1 -->|no| B2{"ReMux option on?"}
  B2 -->|no| BF(["Fail, an MKV name must hold a Matroska container"])
  B2 -->|yes| BR(["Convert.ReMuxToMkvRejectedAsync()"])
```

`RemuxRemoveExtraVideoTracksAsync()` keeps only the first video track that is not cover art. When all are, it keeps the first that is not PNG, since a Motion JPEG track can be the video.

```mermaid
flowchart TD
  C0["RemuxRemoveExtraVideoTracksAsync()"] --> C1{"More than one video track?"}
  C1 -->|no| COK(["Continue"])
  C1 -->|yes| C2{"ReMux option on?"}
  C2 -->|no| CF(["Fail"])
  C2 -->|yes| C3["MkvMerge remux keeping the first video track that is not cover art, sets ReMuxed"]
  C3 --> COK
```

`RemuxDuplicateTrackUidsAsync()` gives each track a UID of its own before the first in-place edit. MkvPropEdit finds a track by its UID. When one command edits two tracks that share a UID, it puts both edits on the first track and exits 1. The first value wins when both set the same property. Tracks with no UID all read as UID 0, so they fail the same way. Every later rewrite goes through MkvMerge, which keeps the UIDs apart, so the cleanup re-run does not repeat the step.

```mermaid
flowchart TD
  U0["RemuxDuplicateTrackUidsAsync()"] --> U1{"Do tracks share a UID, or does more than one have none?"}
  U1 -->|no| UOK(["Continue"])
  U1 -->|yes| U2{"ReMux option on?"}
  U2 -->|no| UF(["Fail"])
  U2 -->|yes| U4["Convert.ReMuxToMkvAsync(), sets ReMuxed"]
  U4 --> UOK
```

`RemoveCoverArtAsync()` removes the cover art each tool reports, and it does not repeat a removal that could not complete.

```mermaid
flowchart TD
  D0["RemoveCoverArtAsync()"] --> D1{"Any tool reports cover art?"}
  D1 -->|no| DOK(["Continue"])
  D1 -->|yes| D14{"MkvMerge video track reads as cover art?"}
  D14 -->|yes| D15{"FfProbe or MediaInfo reports more video tracks?"}
  D15 -->|no| DOK
  D15 -->|yes| D17{"ReMux option on?"}
  D17 -->|no| DF
  D17 -->|yes| D16["RemoveAttachmentsAsync()"]
  D16 --> DOK
  D14 -->|no| D2{"Cover art remained after an earlier removal?"}
  D2 -->|yes| DOK
  D2 -->|no| D3{"ReMux option on?"}
  D3 -->|no| DF(["Fail"])
  D3 -->|yes| D6{"FfProbe reports cover art?"}
  D6 -->|yes| D7["RemoveCoverArtFfProbeAsync(): RemoveAttachmentsAsync(), then RemoveTagsAsync() ignoring the option when FfProbe still reports it"]
  D6 -->|no| D8
  D7 --> D8{"MediaInfo reports cover art?"}
  D8 -->|yes| D9["RemoveCoverArtMediaInfoAsync(): RemoveAttachmentsAsync()"]
  D8 -->|no| D12
  D9 --> D10{"MediaInfo still reports cover art?"}
  D10 -->|yes| D11["Convert.ReMuxAsync(), sets ReMuxed and RemovedCoverArt"]
  D10 -->|no| D12
  D11 -->|"remux or refresh failed, or media replaced"| DF
  D11 --> D12{"Any tool still reports cover art?"}
  D12 -->|no| DOK
  D12 -->|yes| D13["Warn once, set RemovedCoverArt and save state"]
  D13 --> DOK
```

A Motion JPEG video, such as a camera recording, reads as cover art. A file whose one video track reads that way keeps it, since removing it would leave no video. FfProbe and MediaInfo can count an attached image as a second video track, so the attachments are then removed. With `ReMux` off the file fails instead.

A file that keeps cover art after a removal carries `RemovedCoverArt`. The cleanup re-run of the same run then skips the removal while only FfProbe or MediaInfo reports cover art. With `UseSidecarFiles` on, a later run skips it too.

`RemoveTagsAsync()` clears the attachments and the tags in place.

```mermaid
flowchart TD
  E0["RemoveTagsAsync(): RemoveTags option, or forced by cover art removal"] --> E1["RemoveAttachmentsAsync()"]
  E1 --> E4{"MkvMerge reports attachments?"}
  E4 -->|yes| E5["MkvPropEdit clears attachments, sets RemovedAttachments"]
  E4 -->|no| E2
  E5 --> E2{"Any tool reports tags?"}
  E2 -->|no| EOK(["Continue"])
  E2 -->|yes| E3["MkvPropEdit clears tags, sets ClearedTags, warns when it was already set"]
```

`MakeExtensionLowercaseAsync()` renames through a `.rename.mkv` step name. It fails the file without a rename when another file holds the lowercase name or the step name. On a case-insensitive Linux mount such as SMB, a single case-only move does nothing or fails, so it renames in two moves. When the second move throws, it moves the file back, and the result names the step name when that move fails too. The step name is an MKV name, so a later run processes a stranded file as media rather than deleting it as a non-MKV file.

### Metadata and Structure Repair

`RepairMetadataErrorsAsync()` repairs the errors the media tools flagged while parsing. `SetVerifyFailedAsync()` fails the file. Where the file can be read in full, it also sets `VerifyFailed` and clears `Verified` and `Repaired`. That stops later runs from retrying the repair until its media changes. An FfProbe, MkvMerge, or MediaInfo version change with `SidecarUpdateOnToolChange` on clears `VerifyFailed` and `ProcessFailed`. A later run then retries the repair of a file not deleted or registered.

```mermaid
flowchart TD
  A0["RepairMetadataErrorsAsync()"] --> A1{"AutoRepair option on?"}
  A1 -->|no| AC["ClearMetadataErrors(), continue"]
  A1 -->|yes| A2{"State has VerifyFailed?"}
  A2 -->|yes| AC
  A2 -->|no| A3{"HasMetadataErrors()"}
  A3 -->|no| AOK(["Continue"])
  A3 -->|yes| L0["RepairLanguageTagsAsync(): MkvMerge tracks whose ISO or IETF tag does not map"]
  L0 -->|none| L4
  L0 -->|found| L1["MkvPropEdit sets the valid IETF tag, the IETF tag mapped from ISO, or und"]
  L1 --> L2["Sets SetLanguage, RefreshAsync()"]
  L2 --> L3{"Tags still invalid?"}
  L3 -->|yes| VF["SetVerifyFailedAsync(), fail"]
  L3 -->|no| L4{"Errors left?"}
  L4 -->|no| AOK
  L4 -->|yes| M0["RepairMetadataRemuxAsync()"]
  M0 --> M1{"ReMux option on?"}
  M1 -->|no| M6
  M1 -->|yes| M2{"A track in the Remove state, with the ReMux action, or with the SetLanguage action and SetIetfLanguageTags on?"}
  M2 -->|no| M6
  M2 -->|yes| M7{"A track in the Remove state?"}
  M7 -->|no| M3
  M7 -->|yes| M8["Convert.ReMuxToMkvAsync() keeping every track, sets ReMuxed, RefreshAsync()"]
  M8 -->|remux failed| M3
  M8 -->|"cancelled, media replaced, or refresh failed"| RXF
  M8 --> M9{"A track still in the Remove state?"}
  M9 -->|yes| M3
  M9 -->|no| M5
  M3["Convert.ReMuxToMkvAsync(): drop tracks MediaInfo put in the Remove state, else a full remux"]
  M3 -->|fail| RXF(["Fail, no VerifyFailed"])
  M3 --> M4["Sets ReMuxed, RefreshAsync()"]
  M4 --> M5{"Targeted errors still present?"}
  M5 -->|yes| VF
  M5 -->|no| M6{"Errors left?"}
  M6 -->|no| AOK
  M6 -->|yes| F0["RepairMetadataFlagsAsync()"]
  F0 --> F1{"SetTrackFlags option on and a track with the SetFlags action?"}
  F1 -->|no| RP
  F1 -->|yes| F2{"An earlier set of the flags, in this run or a previous one, left them missing?"}
  F2 -->|yes| RP
  F2 -->|no| F3["MkvPropEdit sets the flags, sets SetFlags, RefreshAsync()"]
  F3 --> F4{"Flags still missing?"}
  F4 -->|yes| F5["Warn once that the flags did not stick"]
  F4 -->|no| RP
  F5 --> RP["ReportUnrepairedMetadataErrors(): log the errors a disabled option left, continue"]
  RP --> AOK
  S0["RepairMatroskaStructureAsync()"] --> S1{"Verify option on, a video track, and no VerifyFailed?"}
  S1 -->|no| AOK
  S1 -->|yes| S2{"GetSeekIndexIssueAsync(): seek index usable? One that does not parse is parsed again after the whole file reads"}
  S2 -->|"file cannot be read"| RXF
  S2 -->|yes| AOK
  S2 -->|no| S3{"AutoRepair and ReMux options on?"}
  S3 -->|no| VF
  S3 -->|yes| S4["Convert.ReMuxToMkvAsync(), sets ReMuxed, RefreshAsync()"]
  S4 -->|fail| RXF
  S4 --> S5{"GetSeekIndexIssueAsync()"}
  S5 -->|"file cannot be read"| RXF
  S5 -->|no| VF
  S5 -->|yes| AOK
```

`ReportUnrepairedMetadataErrors()` warns about errors left because `ReMux` or `SetTrackFlags` is off, naming the errors and the option, and the file passes. A track needing more than one repair is reported for each, since its actions combine. It logs IETF tags left unset because `SetIetfLanguageTags` is off at Information, since that opt-out is deliberate. A run that finds the sidecar `SetFlags` flag with the track flags still missing does not set them again. With `UseSidecarFiles` on, a file whose flags do not stick is edited once.

### Closed Captions

```mermaid
flowchart TD
  A0["RemoveClosedCaptionsAsync()"] --> A1{"RemoveClosedCaptions option on, or the removeclosedcaptions command?"}
  A1 -->|no| AOK(["Continue"])
  A1 -->|yes| F0["FindClosedCaptionTracksAsync()"]
  F0 --> F1{"Any tool flags captions on a video track?"}
  F1 -->|yes| FOUND
  F1 -->|no| F2{"Process command, and the state has ScannedCaptions, Verified, VerifyFailed or ClearedCaptions?"}
  F2 -->|yes| AOK
  F2 -->|no| F3["FfProbe caption scan"]
  F3 -->|scan fails| FAIL(["Fail"])
  F3 -->|none| F4["Without --quickscan, sets ScannedCaptions and saves state"]
  F4 --> AOK
  F3 -->|found| FOUND["Captions found on the first video track"]
  FOUND --> C1{"FfMpeg has a NAL unit for this video format?"}
  C1 -->|no| FAIL
  C1 -->|yes| C2{"MediaInfo HDR format names SMPTE ST 2086 or ST 2094?"}
  C2 -->|yes| FAIL
  C2 -->|no| C3["FfMpeg removes the NAL units to .tmp10"]
  C3 -->|fail| FAIL
  C3 --> C4["Convert.ReMuxAndRestoreAsync()"]
  C4 -->|fail| FAIL
  C4 --> C5["ReplaceMedia(): move over the original"]
  C5 -->|"media replaced"| FAIL
  C5 --> C6["Sets ClearedCaptions and ReMuxed, RefreshAsync()"]
```

The HDR refusal is deliberate, so captions fail the file rather than pass unremoved. It matches HDR10 and HDR10+, and also Dolby Vision with an HDR10 base layer.

### Deinterlace

```mermaid
flowchart TD
  A0["DeInterlaceAsync()"] --> A1{"DeInterlace option on, or the deinterlace command?"}
  A1 -->|no| AOK(["Continue"])
  A1 -->|yes| F0["FindInterlacedTracksAsync()"]
  F0 --> F1{"Any tool flags a video track as interlaced?"}
  F1 -->|yes| FOUND
  F1 -->|no| F2{"--quickscan set?"}
  F2 -->|yes| AOK
  F2 -->|no| F3{"Process command, no rescan pending, and the state has ScannedInterlace, Verified, VerifyFailed or DeInterlaced?"}
  F3 -->|yes| AOK
  F3 -->|no| F4["FfMpeg idet scan"]
  F4 -->|"scan or parse fails"| FAIL(["Fail"])
  F4 -->|"decode error rate exceeded"| FSKIP["Warn, skip detection, no state set"]
  FSKIP --> AOK
  F4 -->|progressive| F5["Sets ScannedInterlace and saves state"]
  F5 --> AOK
  F4 -->|interlaced| FOUND{"State has DeInterlaced?"}
  FOUND -->|"yes, process command"| SKIP["Warn naming the track, skip"]
  SKIP --> AOK
  FOUND -->|"yes, deinterlace command"| AGAIN["Warn, deinterlace again"]
  AGAIN --> D0
  FOUND -->|no| D0["Adds the DeInterlace action to the video track"]
  D0 --> DC["ConvertUsingHandBrakeAsync(): ReportClosedCaptionsDroppedAsync() warns when the video carries closed captions"]
  DC -->|cancelled| FAIL
  DC --> D1["HandBrake deinterlaces to .tmp8, subtitles excluded"]
  D1 -->|fail| FAIL
  D1 --> D2{"Original has subtitles?"}
  D2 -->|no| D3["MkvMerge remux to .tmp9"]
  D2 -->|yes| D4["MkvMerge merges the original subtitles back to .tmp9"]
  D3 -->|fail| FAIL
  D4 -->|fail| FAIL
  D3 --> D5["RestoreTagsAndFlagsAsync(): tracks match, MkvPropEdit restores the track languages and flags in .tmp9"]
  D4 --> D5
  D5 -->|fail| FAIL
  D5 --> D6["ReplaceMedia(): move .tmp9 over the original"]
  D6 -->|"media replaced"| FAIL
  D6 --> D7["Sets DeInterlaced and ReMuxed, clears SidecarFile.VerifyStates, RefreshAsync()"]
  D7 --> AOK
```

A metadata interlace flag can survive deinterlacing, so the `process` command does not deinterlace a file already `DeInterlaced` again.

A scan skipped past the decode error rate leaves interlacing unknown. When a repair verifies clean, or a re-encode of the video track replaces the file, `DeInterlaceAfterRepairAsync()` scans the rewritten file once, past the `Verified` skip. Neither rewrite deinterlaces, and `Verified` would otherwise keep the file from ever being scanned. The state is saved without `Verified` while the rescan is pending. A cancel then leaves the file for the next run to scan. A rescan that does not deinterlace sets `Verified`. A rescan that fails, or is skipped past the decode error rate again, fails the file, which takes `ProcessFailed` rather than `Verified`. The `process` command runs it first in the post-repair cleanup, so the cleanup steps also cover a HandBrake deinterlace. A deinterlace there clears the verify states, so the next run verifies the new media.

Every HandBrake run goes through `ConvertUsingHandBrakeAsync()`, which runs nodes DC to D5 for its caller. The repair by re-encode uses it for its HandBrake fallback. HandBrake drops some subtitle formats, such as WebVTT, so it encodes without subtitles, and MkvMerge merges the original subtitle tracks back unchanged. The output keeps the chapters HandBrake wrote, and the merge leaves out the original's. MkvMerge merges back only tracks, so closed captions embedded in the video stream are lost. `ReportClosedCaptionsDroppedAsync()` logs a warning first when the video carries them, as [Docs/ClosedCaptions.md][closed-captions] describes.

### Track Selection

All of these steps read the MkvMerge track list, since only MkvMerge reports IETF language tags. The language steps run before the duplicate step, so the format decides only between tracks in a kept language. The one exception is a file with no audio in a kept language, where the preferred track of all audio is kept.

`FindPreferredAudio()` picks one of several audio tracks. The `Default` flag plays no part. Each choice between tracks logs the kept track, the other candidates, and the rule that decided it. An audio track is logged with its channel count and its place in `PreferredAudioFormats`.

```mermaid
flowchart TD
  P0["FindPreferredAudio(): candidate audio tracks"] --> P1["Main tracks before commentary, descriptions, and impaired tracks"]
  P1 --> P2["Rank each format by the longest PreferredAudioFormats entry it starts with, unlisted formats last"]
  P2 --> P3["Of the best ranked, the most channels"]
  P3 --> P4["Of those, the first in the file"]
```

`FindBackupAudio()` picks a second track for players that cannot play the first.

```mermaid
flowchart TD
  B0["FindBackupAudio(): selected track, and the others in its language"] --> B1{"Selected format in BackupAudioFormats?"}
  B1 -->|yes| B2["No backup"]
  B1 -->|no| B3{"Another main track in a BackupAudioFormats format?"}
  B3 -->|no| B2
  B3 -->|yes| B4["Keep the first by BackupAudioFormats order, then most channels, then file order"]
```

`SetUnknownLanguageTracksAsync()` tags the tracks that carry no language.

```mermaid
flowchart TD
  U0["SetUnknownLanguageTracksAsync(): SetUnknownLanguage option"] --> U1{"FindUnknownLanguageTracks(): any undefined IETF tag?"}
  U1 -->|no| OK(["Continue"])
  U1 -->|yes| U2["MkvPropEdit sets DefaultLanguage, sets SetLanguage, RefreshAsync()"]
```

`RemoveUnwantedLanguageTracksAsync()` removes the tracks in languages the settings do not keep.

```mermaid
flowchart TD
  L0["RemoveUnwantedLanguageTracksAsync(): RemoveUnwantedLanguageTracks option"] --> L1["FindUnwantedLanguageTracks(): keep KeepLanguages matches, and Original tracks with KeepOriginalLanguage"]
  L1 --> L2{"No video kept?"}
  L2 -->|yes| L3["Keep the first video track"]
  L2 -->|no| L4
  L3 --> L4{"No audio kept?"}
  L4 -->|yes| L5["Keep FindPreferredAudio() of all audio tracks, and FindBackupAudio() in its language"]
  L4 -->|no| L6
  L5 --> L6{"No subtitle kept?"}
  L6 -->|yes| L7["Warn, all subtitles go"]
  L6 -->|no| RM
  L7 --> RM{"Anything to remove?"}
  RM -->|no| OK(["Continue"])
  RM -->|yes| RX["Convert.ReMuxToMkvAsync() with the kept tracks, sets ReMuxed, RefreshAsync()"]
```

`RemoveDuplicateTracksAsync()` removes the duplicate tracks within each language.

```mermaid
flowchart TD
  D0["RemoveDuplicateTracksAsync(): RemoveDuplicateTracks option"] --> D1["FindDuplicateTracks(): for each IETF language"]
  D1 --> D2["Keep every track with a flag other than Default and Original"]
  D2 --> D3["Of the other tracks, keep the first video, FindPreferredAudio() with FindBackupAudio(), and FindKeptSubtitles()"]
  D3 --> D4["The first kept track takes over the Default flag of a removed one, unless another kept track has it or it is the only track of its type. It takes over the Original flag unless another kept track has it"]
  D4 --> RM{"Anything to remove?"}
  RM -->|no| OK(["Continue"])
  RM -->|yes| RX["Convert.ReMuxToMkvAsync() with the kept tracks, sets ReMuxed, RefreshAsync()"]
```

`RepairDefaultFlagsAsync()` clears the redundant `Default` flags.

```mermaid
flowchart TD
  F0["RepairDefaultFlagsAsync(): SetTrackFlags option"] --> F1["FindRedundantDefaultTracks(): per track type"]
  F1 --> F2{"Lone track with Default, or more than one Default?"}
  F2 -->|neither| OK(["Continue"])
  F2 -->|lone| F3["Clear its Default flag"]
  F2 -->|several video or subtitle| F4["Video keeps the first, subtitles keep none"]
  F2 -->|several audio| F6{"Any in DefaultLanguage?"}
  F6 -->|yes| F7["Keep FindPreferredAudio() of those"]
  F6 -->|no| F8["Keep FindPreferredAudio() of those in the first one's language"]
  F3 --> F5["MkvPropEdit clears the flags, sets ClearedDefaultFlags, RefreshAsync()"]
  F4 --> F5
  F7 --> F5
  F8 --> F5
```

`KeepLanguages` always includes `zxx`, `und` and `DefaultLanguage`.

### Re-Encode

```mermaid
flowchart TD
  A0["ReEncodeAsync()"] --> A1{"ReEncode option on, or the reencode command?"}
  A1 -->|no| AOK(["Continue"])
  A1 -->|yes| S0["FindNeedReEncode(): FfProbe tracks"]
  S0 --> S1["Select video matching ReEncodeVideo, and audio whose format is in ReEncodeAudioFormats"]
  S1 --> S2{"Audio selected and no video selected?"}
  S2 -->|yes| S3["Also select video that is not h264, hevc or av1"]
  S2 -->|no| SA
  S3 --> SA["Every track is set to Keep, and SelectMediaProps.SetActions() gives the selected tracks the ReEncode action"]
  SA --> S4{"Anything selected?"}
  S4 -->|no| AOK
  S4 -->|yes| S5{"State has ReEncoded?"}
  S5 -->|"yes, process command"| SKIP["Warn naming the tracks that still match, skip"]
  SKIP --> AOK
  S5 -->|"yes, reencode command"| AGAIN["Warn, reencode again"]
  AGAIN --> C1
  S5 -->|no| C1["Convert.ConvertToMkvAsync(): FfMpeg to .tmp1"]
  C1 -->|fail| FAIL(["Fail"])
  C1 --> C2["ConvertToMkvAsync(): ReMuxAndRestoreAsync() of .tmp1, tracks match, MkvPropEdit restores the track languages and flags"]
  C2 -->|fail| FAIL
  C2 --> C6["ConvertToMkvAsync(): move .tmp1 over the original"]
  C6 -->|"media replaced"| FAIL
  C6 --> C4["Sets ReEncoded and ReMuxed, clears SidecarFile.VerifyStates, RefreshAsync()"]
  C4 --> AOK
```

The encoder output can still match the selection, so the `process` command does not re-encode a file already `ReEncoded` again. The `ConvertOptions` settings shape the FfMpeg and HandBrake command lines, and they decide no branch.

### Verify and Repair

`VerifyContainerAsync()` checks the container before the first step that rewrites the file, with the `Verify` option on. A remux or a re-encode drops a damaged part, and the shorter file then verifies clean. MkvMerge is no detector for a Matroska file, since it drops the end of a file that is cut off with a clean exit. FfProbe reads the whole file with `-count_packets` and decodes nothing. It exits clean on damage too, so a line of the Matroska or MP4 demuxer that means lost packets yields `ContainerError`. The run logs warnings too, since an MP4 sample that is cut short is only a warning. A line known to name only metadata does not count, and neither does one about stray bytes in the first 100 bytes of the file. FfProbe reports a broken Matroska element without its kind, so a broken tag counts too. `ConfirmDamageAsync()` has to confirm the damage, as described below. The file then fails with `VerifyFailed`, and the original stays. A non-zero exit with no such line, and a run a signal terminates outside Windows, leave the state unchanged and keep the file. A file FfProbe finds no known container in passes, and the remux then judges it. `RemuxByExtensionAsync()` runs the same check before its own remux in the `process` command, and a clean file is read once. A file already `Verified` is not checked, nor is any file with `--quickscan`. Damage in a container of another type is not detected. FfProbe logs nothing for an MP4 file cut off exactly between two samples, so the check passes it. The MkvMerge remux then names a chunk it could not read, as `Convert.ReMuxToMkvRejectedAsync()` handles. A fragmented MP4 file cut off between two fragments names no missing sample, so neither tool finds it.

`VerifyAndRepairAsync()` verifies every track of the file and repairs what fails. It runs after `RemoveUnwantedLanguageTracksAsync()` and `RemoveDuplicateTracksAsync()`, so in the `process` command it reads only the tracks that stay.

`ConfirmDamageAsync()` wraps the container, subtitle, and media stream checks of a file, since a read error looks like damage to the tools. When a check finds damage, it reads the whole file and runs the check again. When that run finds damage too, it reads the file once more. A read that fails yields `ToolError`, which leaves the state unchanged and keeps the file. The result of the second run stands, so a read error that clears does not fail the file. Outside Windows, no check is confirmed once a signal has ended a verify run of the file.

`VerifySubtitleEncodingAsync()` checks the text subtitles before the first step that rewrites the file, with the `Verify` option on. MkvMerge writes U+FFFD over text that is not UTF-8, and the rewritten file then verifies clean. A file already `Verified` is not checked. It runs the `VerifySubtitlesAsync()` check described below, and `RemuxByExtensionAsync()` runs it before its own remux too. Outside Matroska a text track can have no codec id, so only a known image subtitle is skipped. A file FfProbe cannot open passes only before a remux by extension, which judges it. A single track is picked by its position, so the FfProbe and MkvMerge track counts must match. When they differ, the damage counts as in a kept track. With `--quickscan`, the check reads only the start of the file.

When that check fails, the text tracks that the unwanted language step keeps decide the result. In a Matroska file, a damaged track that step removes does not fail the file. The duplicate step is not predicted, so a damaged duplicate counts as kept. A kept track that is not UTF-8 is converted from Windows-1252 only when every condition below holds. Otherwise the file fails with `VerifyFailed`, and the original stays.

- The file is Matroska, whatever its extension, and the track is SRT, ASS, or SSA. Only a file named `.mkv` gets a sidecar here.
- The language uses Windows-1252, as `SubtitleText.IsWindows1252Language()` lists. Each usable tag, ISO 639 and IETF, must name such a language. A track with no usable tag counts as `DefaultLanguage`.
- No byte is undefined in Windows-1252, and no multi-byte UTF-8 sequence is present.
- The `AutoRepair` and `ReMux` options are on, and the file does not already hold `VerifyFailed`.

FfMpeg reads the stored bytes, since MkvExtract rewrites invalid bytes. It writes an SRT track with its `srt` muxer, which puts a timing line between packets. Without one, two packets can join into a valid UTF-8 sequence. ASS and SSA packets start with a digit, so they use the `data` muxer. FfMpeg exits 0 after it reads a damaged file in part, so `VerifyClassifier` judges its demuxer lines as the container check does. A read with such a line runs once more, and a second one refuses the track. A refusal reads the whole file before it saves `VerifyFailed`. MkvMerge converts with `--sub-charset`, and its warnings are accepted as for any other remux. Each converted track must then read as UTF-8 with no U+FFFD before the output replaces the original. An output that fails this check is converted once more, and then the file fails.

The same remux leaves out each damaged track that the unwanted language step removes, and sets the default and original flags as that step does. It runs even with nothing to convert, since an earlier remux of every track refuses such text. Healthy tracks stay for their own step. It needs `ReMux` on, and `AutoRepair` only where a track is converted. It does not run when a kept track is refused, or on a file that already holds `VerifyFailed`.

MkvMerge can also meet such text in any other remux, such as with `Verify` off or in a single command. It then exits 1 with an `invalid 8-bit characters` warning. `MkvMerge.Tool.IsOutputWritten()` refuses that output, so the remux fails and the subtitle text is kept. An earlier step can still have edited an MKV file in place, such as to clear its tags. No FfMpeg fallback runs, and the failure does not judge the media as invalid. `ToolErrorScope` records the refusal, so a repair stops at the first one. The file then fails as any refused remux does, with no `RepairFailed`.

`VerifySubtitlesAsync()` runs first in `VerifyAsync()`, and reuses a clean result when no step rewrote the file since. FfProbe decodes every subtitle track with `-count_frames`, and an error line from a subtitle decoder yields `SubtitleError`. The messages for a font color that FfProbe does not know are the exception, since the text still decodes in full. No repair step fixes a subtitle, so the file fails with `VerifyFailed` and no repair runs. The check covers only whether a track decodes, never what its text says, and it sees only a failure the decoder logs. FfProbe exits clean on damaged media, so a non-zero exit with no such line yields `ToolError`. That leaves the state unchanged and keeps the file. A run a signal terminates outside Windows leaves the state unchanged too. FfMpeg is not used here, since its null muxer reports false timestamp errors for PGS tracks. A track whose codec FfProbe does not know, such as `S_TEXT/WEBVTT`, is not decoded and passes.

`VerifyMediaStreamsAsync()` then decodes the video track and every audio track with FfMpeg. Each track goes to a null output of its own. Tracks that share an output wait for each other, so FfMpeg holds decoded media in memory until the last one starts. FfMpeg runs with `-loglevel level+info`, which tags each line with its level. `VerifyClassifier` judges the lines tagged error, fatal, or panic. It also judges a decoder's `concealing N DC, N AC, N MV errors` line at any level, since a decoder can hide damage and exit zero. It ignores the subtitle decoder lines, which FfMpeg logs while it probes the file. The TrueHD line `quant_step_size larger than huff_lsbs` counts only when the same decoder logs a `Lossless check failed` warning after it. FfMpeg logs that line for valid audio in a layer it does not play. A non-monotonic DTS line alone yields `TimestampOnly`, any other judged line or a non-zero exit yields `DecodeError`, and no judged line yields `Clean`. A run a signal terminates also yields `DecodeError`, so the repair ladder still runs. Outside Windows, the file is never deleted on it. Outside Windows, a failed or skipped repair after such a run also leaves the state unchanged, so the next run verifies the file again. An FfMpeg run that fails to launch, is cancelled, or whose execution throws yields `ToolError`, which leaves the media unchecked. On the first verify the file then fails with its state unchanged. A repair also leaves the state unchanged when it fails while any of its tool runs did not run to a result. Such a run fails to launch, is cancelled, throws, or is terminated by a signal outside Windows. The next run then repairs again, so a repair tool that crashes on the same input repeats the repair on every run.

```mermaid
flowchart TD
  V0["VerifyAndRepairAsync()"] --> V1{"Verify option on?"}
  V1 -->|"no, state unchanged"| OK
  V1 -->|yes| V2{"VerifyAsync(): state has Verified?"}
  V2 -->|yes| PASS["Verify passes"]
  V2 -->|no| V3{"State has VerifyFailed?"}
  V3 -->|yes| NOREP["Verify fails, canRepair false"]
  V3 -->|no| V4["VerifyTrackCounts()"]
  V4 -->|fail| NOREP
  V4 --> V5["VerifyHdrProfile(): warns only"]
  V5 --> V6["VerifyBitrateAsync(): MaximumBitrate, skipped with --quickscan, sets or clears BitrateExceeded"]
  V6 --> VS["VerifySubtitlesAsync(): FfProbe decode, skipped with no subtitle track or an earlier clean result"]
  VS -->|"SubtitleError, confirmed by a second run"| NOREP
  VS -->|"ToolError, the damaged file cannot be read in full, or FfProbe did not launch, was cancelled, threw, or exited non-zero with no subtitle decoder line"| TE
  VS -->|Clean| V7["VerifyMediaStreamsAsync(): FfMpeg decode of the video and every audio track"]
  V7 -->|Clean| PASS
  V7 -->|"TimestampOnly, or DecodeError confirmed by a second run, including any non-zero exit"| REP["Verify fails, repair possible"]
  V7 -->|"ToolError, the damaged file cannot be read in full, or FfMpeg did not launch, was cancelled, or threw"| TE["Verify fails, the media unchecked"]
  PASS --> P1{"Verified already set, an interlace rescan pending, or a tool error ended the bitrate analysis?"}
  P1 -->|yes| OK(["Continue"])
  P1 -->|no| P2["Set Verified, clear VerifyFailed, PostDecodeTimestamps and ProcessFailed, save state"]
  P2 --> OK
  REP --> C0{"Cancelled?"}
  C0 -->|yes| FAIL(["Fail, state unchanged"])
  C0 -->|no| C1{"canRepair, AutoRepair option on, and no RepairFailed?"}
  NOREP --> C0
  TE --> FAIL
  C1 -->|no| NS{"A signal ended a verify?"}
  NS -->|yes| FAIL
  NS -->|"no, but the file cannot be read in full"| FAIL
  NS -->|no| NF["Set VerifyFailed, clear Verified and Repaired, save state, fail"]
  C1 -->|yes| C2{"Result was TimestampOnly?"}
  C2 -->|yes| T0["RepairTimestampsAndSetStateAsync(): GetPacketAnalysisAsync()"]
  T0 -->|"fails on a cancel, a tool error, or a signal"| FAIL
  T0 -->|"fails otherwise, warns, full ladder"| TR
  T0 --> T1["TryLosslessTimestampRepairAsync(): only when audio but no video is non-monotonic"]
  T1 --> T2["FfMpeg rewrites timestamps to .tmp14, then Convert.ReMuxAsync()"]
  T2 --> T3["TimestampRepairRegressionGateAsync(): stream hashes equal, every packet time within 40 ms"]
  T3 --> T4{"Re-verify Clean?"}
  T4 -->|yes| T5["RestoreTagsAndFlagsAsync(), then ReplaceMedia(): move over the original"]
  T5 --> RS
  T5 -->|"media replaced"| FAIL
  T1 -->|"video is, audio is not, or any step fails"| T6["Remux only when the original or the rewritten file shows a DTS issue only after decode"]
  T4 -->|no| T6
  T6 --> TR{"Media replaced, or a remux refused for replaced subtitle text?"}
  TR -->|yes| FAIL
  TR -->|no| R0
  C2 -->|"no, DecodeError"| R0["RepairAndReVerifyAsync()"]
  R0 --> R1["TryRemuxRepairAsync(): MkvMerge to .tmp11, re-verify Clean"]
  R1 -->|pass| R6["ReplaceMedia(): move over the original"]
  R6 -->|"media replaced"| RF
  R1 -->|fail| R2{"Cancelled, media replaced, a remux refused, or remux only?"}
  R2 -->|yes| RF
  R2 -->|no| K0["FindDamagedTracksAsync(): FfMpeg decodes each whole video and audio track by itself, also with --quickscan. A line from a decoder that only another track uses does not count. A track the whole-file verify named is damaged even when it passes alone. Damaged audio also selects video other than H.264, H.265, or AV1"]
  K0 -->|"cancelled, or a tool error"| RF
  K0 --> K1{"A selected track, and another video or audio track to copy?"}
  K1 -->|yes| K2["TryTrackRepairAsync(): FfMpeg encodes the selected tracks and copies the rest to .tmp15, Convert.ReMuxAndRestoreAsync()"]
  K2 --> K3{"Re-verify Clean, and every track starts and ends within 40 ms of the original, relative to the start of the file? --testsnippets skips the time check"}
  K3 -->|yes| R6
  K3 -->|"no, or a step fails"| K4{"Cancelled, media replaced, or a remux refused?"}
  K4 -->|yes| RF
  K4 -->|no| R3
  K1 -->|no| R3["FfMpeg re-encode of every track to .tmp12"]
  R3 -->|"fail, not cancelled"| R4["ConvertUsingHandBrakeAsync(): closed caption warning, HandBrake re-encode to .tmp8 without subtitles, MkvMerge merges the original subtitles back to .tmp12, RestoreTagsAndFlagsAsync()"]
  R3 -->|"fail, cancelled"| RF
  R4 -->|fail| RF
  R3 --> R5["Convert.ReMuxAndRestoreAsync()"]
  R5 -->|fail| RF
  R5 --> R7{"Re-verify Clean?"}
  R4 --> R7
  R7 -->|no| RF
  R7 -->|yes| R6
  R6 -->|"TimestampOnly path"| RS
  R6 -->|"DecodeError path"| RC{"Cancelled?"}
  RC -->|"yes, the next run verifies the replaced media again"| FAIL
  RC -->|no| RS["SetRepairedStateAsync(): set Repaired, and Verified unless the interlace scan was skipped, clear VerifyFailed, RepairFailed, PostDecodeTimestamps and ProcessFailed, RefreshAsync()"]
  RS --> RB["VerifyBitrateAsync() again after a re-encode, clear Verified when a tool error ended the bitrate analysis, save state"]
  RB --> OK
  RF{"Cancelled, a tool run during the repair failed to launch, threw, or was ended by a signal, a signal ended a verify, a remux was refused, or the file cannot be read in full?"} -->|yes| FAIL
  RF -->|no| RFF["Set VerifyFailed and RepairFailed, clear Verified and Repaired, set PostDecodeTimestamps after a remux-only ladder, save state, fail"]
```

`VerifyBitrateAsync()` sets `BitrateExceeded` when a measured bitrate exceeds `MaximumBitrate`, and clears it when a measurement is within the limit. Where no measurement runs, the flag stays. That covers no limit, `--quickscan`, and every path the chart draws that skips `VerifyBitrateAsync()`. A failed bitrate analysis warns and keeps the last measured state. When a tool error ended it, a file that passes or is repaired is not marked `Verified`, so the next run measures it again. A repair that re-encodes measures the repaired media again.

A repair failure that records state sets `RepairFailed` and `VerifyFailed` together, and `VerifyFailed` fails the verify before any repair. So the `RepairFailed` check before a repair matters only for a sidecar an earlier version wrote, which can hold `RepairFailed` without `VerifyFailed`. With the `Verify` option off, `VerifyAndRepairAsync()` leaves the state unchanged, so `Verified` is set only by a verification that ran. With the `Verify` option on, a file with `VerifyFailed` carried in from an earlier run fails the verify and takes `ProcessFailed`. Later runs skip it until its media changes and the sidecar resets to `FileModified`. An FfProbe, MkvMerge, or MediaInfo version change with `SidecarUpdateOnToolChange` on also clears its failure states, so it is retried.

### Track State and Actions

Each track carries a state and a set of actions. Both live only in memory and are never stored in the sidecar. Parsing the tool output sets the states and actions the table below names for it. Processing steps set the rest. A `RefreshAsync()` that reads the tool output again, as one after a step changes the media does, discards every value a step set. The state is what happens to the track as a whole, so it holds one value. The actions are what the track needs done, so any combination holds, and finding one never erases another.

```mermaid
flowchart TD
  T["Track"] --> ST["State, one of: None, Keep, Remove, Unsupported"]
  T --> AC["Actions, any combination"]
  AC --> AA["AttributeActions change the track metadata: SetLanguage, SetFlags"]
  AC --> SA["StreamActions rewrite the file: ReMux, ReEncode, DeInterlace"]
```

A remux copies the streams into a new file, and a re-encode or deinterlace encodes them again. An attribute action is applied in place by MkvPropEdit, or by the metadata remux, as `RepairMetadataErrorsAsync()` shows. Every action belongs to exactly one group, and `TrackActionsTests` checks that.

| Value | Kind | Set by |
| --- | --- | --- |
| `Keep`, `Remove` | State | `SelectMediaProps.SetState()` and the remux steps that drop tracks, and MediaInfo parsing sets `Remove` for a VobSub subtitle with no muxing mode. That subtitle is removed only when a remux does not fix it |
| `Unsupported` | State | Parsing a track that has no format or codec |
| `SetLanguage` | Attribute action | Parsing, in `TrackProps.SetLanguage()`, when the IETF tag is missing and maps from the ISO tag |
| `SetFlags` | Attribute action | Parsing, in `TrackProps.SetFlagsFromTitle()`, when the title names a flag that is not set, as a whole word |
| `ReMux` | Stream action | Parsing a language tag that conflicts with its IETF tag, cannot be mapped, or is invalid. Also a missing language tag beside an IETF tag, or a tag language that differs from the language tag |
| `ReEncode` | Stream action | `FindNeedReEncode()` and `FindDamagedTracksAsync()` through `SelectMediaProps.SetActions()` |
| `DeInterlace` | Stream action | `DeInterlaceAsync()` before HandBrake runs |

`ClearMetadataErrors()` resets both the state and the actions of every track.

### State Flags by Step

The table lists the `StatesType` flags each step sets, and the flags it clears. A rename adds `FileReNamed` and keeps the flags set so far. When a sidecar already exists under the new name, its stored flags join them, or only `FileModified` when the media differs from it. In that case the kept flags lose `SidecarFile.VerifyStates`.

| Step | Sets | Clears |
| --- | --- | --- |
| `DeleteMismatchedSidecarFile()`, `DeleteNonMkvFile()`, `DeleteFailedFile()` | `FileDeleted` | |
| `HandleFailedFile()` | `ProcessFailed` | |
| `MakeExtensionLowercase()` | `FileReNamed` | |
| `RemuxByExtension()`, `RemuxNonMkvContainer()`, `RemuxRemoveExtraVideoTracks()`, `RemuxDuplicateTrackUids()` | `ReMuxed` | |
| `VerifyContainer()` | `VerifyFailed` | `Verified`, `Repaired` |
| `VerifySubtitleEncoding()` | `ReMuxed`, `VerifyFailed` | `Verified`, `Repaired` |
| `RemoveCoverArt()` | `ReMuxed`, `RemovedCoverArt`, `RemovedAttachments`, `ClearedTags` | |
| `RemoveTags()` | `RemovedAttachments`, `ClearedTags` | |
| `RepairMetadataErrors()` | `SetLanguage`, `ReMuxed`, `SetFlags`, `VerifyFailed` | `Verified`, `Repaired` |
| `RepairMatroskaStructure()` | `ReMuxed`, `VerifyFailed` | `Verified`, `Repaired` |
| `RemoveClosedCaptions()` | `ScannedCaptions`, `ClearedCaptions`, `ReMuxed` | |
| `DeInterlace()` | `ScannedInterlace`, `DeInterlaced`, `ReMuxed` | `SidecarFile.VerifyStates` when it rewrites the file |
| `DeInterlaceAfterRepair()` | `ScannedInterlace`, `DeInterlaced`, `ReMuxed`, and `Verified` when a clean verify waited for it and it does not deinterlace | `SidecarFile.VerifyStates` when it rewrites the file |
| `SetUnknownLanguageTracks()` | `SetLanguage` | |
| `RemoveUnwantedLanguageTracks()`, `RemoveDuplicateTracks()` | `ReMuxed` | |
| `RepairDefaultFlags()` | `ClearedDefaultFlags` | |
| `ReEncode()` | `ReEncoded`, `ReMuxed` | `SidecarFile.VerifyStates` |
| `VerifyAndRepair()` | `Verified`, `VerifyFailed`, `Repaired`, `RepairFailed`, `PostDecodeTimestamps`, `BitrateExceeded` | `Verified`, `VerifyFailed`, `Repaired`, `RepairFailed`, `PostDecodeTimestamps`, `BitrateExceeded`, `ProcessFailed` |
| `SidecarFile.UpdateAsync()` | `FileModified` when it refuses to save the state of replaced media | every other flag when it refuses |
| `SidecarFile.Read()` | `FileModified` when the media changed | every other flag when the media changed. On a tool change with `SidecarUpdateOnToolChange` on, a failed file's failure and scan flags |

### Suspect Branches

Each entry describes a branch the diagrams mark, as the code behaves today, and links the issue that tracks its fix. Update the diagram and remove the entry when the fix lands. The diagrams mark no branch.

## Code Conventions

For formatter, EditorConfig, pre-commit hooks, line endings, and charset details, see [CODESTYLE.md][codestyle].

### Code Style

- Target: .NET 11.0 (`<TargetFramework>net11.0</TargetFramework>`)
- AOT compilation is opt-in: `<PublishAot>false</PublishAot>` by default (matching the shipped builds, which load plugins via reflection); publish with `-p:PublishAot=true` to build an AOT binary, which excludes the plugin loader
- Use C# modern features (records, pattern matching, collection expressions, implicit class extensions)
- Prefer `Debug.Assert()` for internal invariants
- Logging: Serilog with thread IDs (`Log.Information/Warning/Error`)
- Exception handling: uses broad `catch(Exception)` blocks at boundary points
- Global usings: `GlobalUsings.cs` defines project-wide type aliases (`ConfigFileJsonSchema`, `SidecarFileJsonSchema`)
- `Directory.Build.props`: Common MSBuild properties (`TargetFramework`, `Nullable`, `ImplicitUsings`, `AnalysisLevel`, etc.) shared across all projects live here at the solution root. Do not duplicate these in individual `.csproj` files -- only add a property to a `.csproj` when it is project-specific or overrides the shared default.
- `Directory.Packages.props`: All NuGet package versions are centralised here via `PackageVersion` items. `PackageReference` elements in `.csproj` files must not include a `Version` attribute. Asset metadata (`PrivateAssets`, `IncludeAssets`) stays in the `.csproj` `PackageReference` element.

### Naming and Structure

- JSON schemas: Generated via `JsonSchema.Net`, suffixed with version (e.g., `SidecarFileJsonSchema5`)
- Builder methods: Return `this` for chaining
- Media props: `*Props.cs` classes (VideoProps, AudioProps, SubtitleProps, TrackProps)
- Options classes: `*Options.cs` for command categories (ProcessOptions, VerifyOptions, ConvertOptions, ToolsOptions)
- Partial classes: Tool families use partial class structure (`*Tool.cs`, `*Builder.cs`)

### Async and Concurrency

- Main loop: `MonitorFoldersAsync` awaits a one-second delay between processing cycles, and the delay ends when the stop token is cancelled. Processing itself observes the stop token it is passed.
- Tool execution: the tool layer awaits CliWrap in `...Async` methods. Tool execution is awaited end to end, from the command handler through the driver loop to the startup tool checks
- Parallel processing: `Parallel.ForEachAsync` with `MaxDegreeOfParallelism`, one group at a time, files in a group in sorted order
- Lock-based synchronization: `Lock` instances for collection access
- Cancellation: the stop token and the kill token are parameters, from the actions down to the tool run

## Logging Conventions

Serilog log levels describe the **nature** of an event, applied uniformly across the whole app - never "which command am I in". When adding or reviewing a log call, pick the level from what the event *is*, and keep the pipeline reading as a coherent story: *inspect -> decide to act -> do the work -> call the tool -> succeed or fail*.

- **Error** - an operation failed and could not complete (tool returned non-zero, IO/parse/verify failure, a step that aborts the file). Every early-exit failure path, except one a stop caused. The tool run logs that cancel at Warning, so `LogErrorUnlessStopped()` drops the error of the step around it.
- **Warning** - the **trigger**: the orchestration layer inspected the file, interpreted the result, and has **decided to modify the media** (or detected a noteworthy non-fatal condition - unknown codec, cover art, language fallback, non-convergent repair, an interruption). Emitted **once**, at the decision point, *before* the modification. This is the event that elevates the per-file log from Warning to Information (see `PerFileLogLevel`), so `--loglevel Warning` shows every file that gets changed and why.
  - A "modification" is a write to the **media file**, including in-place metadata edits (MkvPropEdit flags/language/title) and container remuxes/renames. Sidecar cache writes and the results file are bookkeeping, not media modifications - they are Debug/Information, not Warnings.
  - **The media-manipulation code itself does not emit Warning.** Doing a remux or re-encode is that code's job, not a warning. Only the decision to run it is the Warning. Do not sprinkle Warnings through `Convert`, the media-tool wrappers, or the worker methods. The exception is a warning that the tool itself reports about its output, such as MkvMerge leaving out a damaged part of the file. Its wrapper logs that at Warning, since no later step can see it.
- **Information** - the high-level narrative of what the app is doing, readable end to end at the default level with no low-level mechanics. It covers the following:
  - startup (banner, settings, tool versions), discovery (`Discovered N files`), and the per-file entry.
  - batch lifecycle (`Starting {Command}, processing N files`, progress, `Completed`, the run summary).
  - read-only outcomes of note, such as skips, and each interlace scan's verdict and idet counts.
  - a worker **doing its job**, such as `Convert.ReMuxAsync` logging `Remux using MkvMerge`.
  - the intended output of read-only commands (`getmediainfo` / `getsidecarinfo` / `gettagmap` dumps).
- **Debug** - troubleshooting detail, *how* the work is done. It covers the following:
  - raw tool invocations and command lines, such as `Executing MkvMerge : GetMediaPropsJson : args`.
    - Each carries its operation, so a per-method "doing X" line is not needed.
  - read and probe mechanics (`Reading media info from sidecar`, temp files, packet probes).
  - per-track structural dumps during normal processing.
  - inspection sub-steps (verify, bitrate, the idet tool run), and sidecar cache bookkeeping.
- **Verbose** - very granular: filesystem-watcher events, per-packet/byte-level progress.

The elevation trigger (Warning) must be preserved: keep exactly one decision-Warning per media modification, with the action at Information and the underlying tool at Debug.

A step that logs its choices between tracks before its Warning wraps the inspection in `PerFileLogLevel.Hold()`. It calls `Write()` on the result right after the Warning. The per-file filter drops those Information lines otherwise, since the file is not elevated yet.

### Delete and keep logging

- Every delete of user content goes through `FileDelete`, which logs one line before it acts, shaped `Deleting {What} : {Reason} : {FileName}`.
- Deleting a media file is a Warning, since it is the decision to modify the media.
- Deleting a sidecar, an empty folder, or the input a conversion replaced is Information.
- A failed delete logs Error `Failed to delete {What} : {FileName}`, and a failed delete of a non-MKV or orphan sidecar file then fails the file.
- `HandleFailedFileAsync` logs Information `Keeping failed file : {Reason} : {FileName}` for a failed file it keeps as it is, and Information `Registering invalid file : {Reason}, {Operation} : {FileName}` for one it registers.
- It logs Warning `Keeping failed file, marking as ProcessFailed : {Operation} : {FileName}` for a file that takes the terminal state.
- A read-only file or an exception never reaches `HandleFailedFileAsync`, and its own Error line says why the file is kept.

### Tool execution and failure logging

- **Always consume a tool's output.** A subprocess whose stdout/stderr is not read can deadlock once it fills the pipe buffer. So never run a tool without consuming its pipes. `MediaTool.ExecuteAsync` buffers them, summarized when the output is huge. `ExecuteStreamStdErrAsync` streams stderr line by line, for the unbounded `-f null` verify and idet passes, the FfProbe verify runs, and the subtitle read. It discards stdout unless the caller passes a target, as the subtitle read does to keep the track bytes. `ExecuteAsync`, its cancellation path, and `LogFailedResult` record the **operation**, rendered with `:l`. That is the calling method, captured via `[CallerMemberName]` and logged without its `Async` suffix. A command line then ties to its purpose in a parallel log without correlating separate lines.
- **Tools write errors to different streams.** ffmpeg, ffprobe, HandBrake, and 7-Zip use **stderr**; the MkvToolNix tools (mkvmerge, mkvpropedit) write everything including errors to **stdout** (confirmed from the MkvToolNix source - all output goes through the one stdout object) and override `GetErrorOutput` to it. MediaInfo also emits to stdout but keeps the stderr default; its errors are caught by the `LogFailedResult` fallback, which reads the other captured stream when the tool's declared stream is empty, so an error is never lost.
- **Do not add a per-method debug line that just restates the command about to run** (e.g. `Getting media info`). The `Executing {Tool} : {operation} : args` line from `ExecuteAsync` already covers it.

### Failure-handling philosophy

An **expected, recoverable** failure escalates through the standard repair tiers (detect -> surgical -> remux -> re-encode damaged tracks -> re-encode all -> fail). A non-monotonic DTS that is only visible after decode stops after the remux, since a re-encode passes it only by dropping frames. A timestamp failure that remains once the surgical tier clears every demux-visible DTS also stops after the remux. An **unexpected or logic** failure (e.g. tool output that will not parse) aborts the file and stays a hard error. The bug then surfaces and gets fixed, rather than being masked by a fallback that silently mis-processes at scale.

## Common Patterns

### Command-Line Parsing

Uses `System.CommandLine` (v3.x):

- Options defined in `CommandLineOptions.cs`
- Binding via `CommandLineParser.Bind()`
- No `System.CommandLine.NamingConventionBinder` (deprecated)
- Recursive options: Available to all subcommands (`--logfile`, `--logwarning`, `--debug`)
- Command routing: Each command maps to static method in `Program.cs`

### Parallel Processing

- `--parallel` flag enables concurrent file processing
- Uses `ProcessDriver.cs` with `Parallel.ForEachAsync` and `MaxDegreeOfParallelism`
- Thread count: 1 without `--parallel`, else `--threadcount` clamped to 1 through the core count, where 0 means half the cores clamped to 1 through 4
- Lock-based collection updates in parallel contexts
- File grouping: Groups by path (excluding extension) to prevent concurrent access to same file

### File Processing States

```csharp
[Flags]
enum StatesType {
    None, SetLanguage, ReMuxed, ReEncoded, DeInterlaced,
    Repaired, RepairFailed, Verified, VerifyFailed,
    BitrateExceeded, ClearedTags, FileReNamed, FileDeleted,
    FileModified, ClearedCaptions, RemovedAttachments,
    SetFlags, RemovedCoverArt, ClearedDefaultFlags,
    PostDecodeTimestamps, ScannedInterlace, ScannedCaptions,
    ProcessFailed
}
```

Check states with `HasFlag()`, combine with `|=`. [State Flags by Step][state-flags-by-step] lists which step sets each flag.

### Configuration Schema

- Settings: `PlexCleaner.defaults.json` with inline JSONC comments
- Schema: `PlexCleaner.schema.json` (auto-generated via JsonSchema.Net)
- Validation: JSON Schema.Net with source-generated context
- URL schema reference: `https://raw.githubusercontent.com/ptr727/PlexCleaner/main/PlexCleaner.schema.json`
- Versioned: ConfigFile schemas numbered (ConfigFileJsonSchema4, etc.)
- Defaults: `SetDefaults()` method in each options class
- Verification: `VerifyValues()` method validates configuration

### Keep-Awake Pattern

- Prevents system sleep during long operations
- Uses `KeepAwake.cs` with Windows API calls
- Timer-based: Refreshes every 30 seconds
- Cross-platform: No-op on non-Windows systems

### Cancellation Handling

- Lifetime owner: `Lifetime` is created first in `Main()`, before parsing and logger creation, so the help and version path is covered. It holds the stop token, the kill token, and the recorded reason, and its token sources are never disposed.
- Stop requests: SIGINT, SIGTERM and SIGHUP each stop the run, and SIGQUIT is unhandled so it remains the immediate exit. A SIGHUP ignored at start, as under `nohup`, stays ignored and does not stop the run.
- Escalation: the first stop sets `context.Cancel`, cancels the stop token, and arms the 5 second kill bound once. The second cancels the kill token. The third cancels the kill token and leaves `context.Cancel` unset, so the default action ends the process.
- SIGHUP: outside Windows it stops as a first stop does and is not counted, so it never escalates. A closing terminal or an ending login session can send it with another signal, and the two handlers can run in either order.
- Windows: the SIGHUP and SIGTERM handlers cancel both tokens and wait for up to 4 seconds until `Main()` signals that cleanup finished.
- Faults: a watcher error, a watcher callback exception, and a keep-awake timer exception report a fault to the owner. The fault stops the run with exit code 1. A cancellation caught while the stop token is cancelled ends the callback quietly.
- Unhandled exceptions: the owner records the abort, writes the exception to standard error, and cancels the stop token and then the kill token. It waits up to 3 seconds for the kill callbacks, then up to 3 seconds for the cancel task. It then flushes the log for up to 3 seconds. The runtime then aborts. The cancelled stop token makes the run treat its ended tools as stopped, so it starts no further file. A faulted unobserved task is logged as an error.
- Exit decision: `Lifetime.Decide()` records the exit status once. A fault comes first, then a signal, then the command result. The fault is read after the signal exchange, so a fault recorded before that read counts. `Main()` logs that status in the `Exit Code` line. `Lifetime.Exit()` then ends the app with the same status. When `Lifetime.Decide()` or `Lifetime.Exit()` observes a recorded abort, it waits forever instead, and the abort ends the process. `Main()` logs no `Exit Code` line when `Decide()` observes the abort. An abort recorded after that check can still follow a logged line. A fault reported after the decision does not change it. After the log is flushed, a signal stop restores the default action and re-sends the signal. As PID 1 and on Windows `Main()` returns 128 plus the signal number.
- Command line: `System.CommandLine` signal and exception handling is off, every PlexCleaner action is asynchronous, and `InvokeAsync` receives the stop token.
- Token access: no static accessor exposes a token. Each action receives the kill token from the owner and the stop token from `InvokeAsync`, and passes both down as parameters.
- Token parameters: code that only checks for a stop takes `stopToken`. Code that runs a child tool takes `killToken, stopToken`, as does every caller on the path to it.
- Tool runs: `MediaTool.RunTool()` is the one function that starts a child tool. It passes the kill token to CliWrap as the forceful token and the stop token as the graceful one.
- Tool stop: a stop sends the tool one signal. The kill token ends a tool still running 5 seconds after the first stop, or at once on the second counted stop. On Windows a console close or shutdown cancels both tokens together.
- Tool sessions: outside Windows the child starts in a session of its own (`StartDetached`). A terminal's signal then reaches only PlexCleaner, which stops the tool once.
- Tool lifetime: `KillOnParentExit` is set on Linux and Windows, so a tool does not outlive a killed PlexCleaner.
- Tool outcome: when a stop was requested the tool run is cancelled. Any other signal death or non-zero exit is a tool failure that the tool class classifies.
- Graceful cleanup: Logs cancellation messages, disables file watchers

### Persistent State Writes

- `PersistentFile.WriteAllText()` writes a temporary file beside the target, flushes it to disk with `Flush(true)`, then replaces the target with `File.Move()` and overwrite. An interrupt leaves the old content or the new, never a mix, except in the in-place case below.
- Every persistent state file goes through it, namely the sidecar, settings, settings schema, results, and tool information files. The append-only log, media files, and tool output are exempt.
- The temporary file takes the target's Unix mode, and a link is written through to its target.
- A target that cannot be replaced, such as a bind mounted file or a file in a read-only folder, is written in place instead. An interrupt then can leave a partial file.
- `RegisterInvalidFiles()` holds `PersistentFile.Lock()` while it reads, changes, and writes the settings file, which several instances can share. The lock is an exclusive open of a `.lock` file beside the target. It waits up to 2 seconds, and the file stays in place. Without a lock file the user can create or read, the update runs without the lock. Containers that each mount the settings as a single file do not share a lock. Outside Windows the lock is an `flock()`, so a network mount that does not support it gives no protection.

## Testing

### Test Framework

- xUnit v3.x with `AwesomeAssertions`
- Test project: `PlexCleanerTests/`
- Fixture: `PlexCleanerFixture` (assembly-level, sets up defaults and logging)
- Sample media: `Samples/PlexCleaner/` (relative path `../../../../Samples/PlexCleaner`)

### Test Coverage

- Command-line parsing: `CommandLineTests.cs`
- Configuration validation: `ConfigFileTests.cs`
- FFmpeg parsing: `FfMpegIdetParsingTests.cs`
- Sidecar functionality: `SidecarFileTests.cs`
- Version parsing: `VersionParsingTests.cs`
- Wildcards: `WildcardTests.cs`
- File name escaping in tool arguments: `ToolFileNameTests.cs`
- Signals: `SignalTests.cs` signals the built app mid-run, with a shell script as the child tool, run on Linux only. A hung script holds the run at the first tool check, before any media file is opened, or in the middle of a remux. Other tests send SIGHUP with other stops to a tool that waits to finish its stop, and check whether the tool was ended. The unhandled exception tests load `StartupHook.cs` into the app to throw at either point, and during a slow kill. `RegressionTests/integration-test.sh` ends the app as PID 1 with SIGTERM in the image.
- Persistent state writes: `PersistentFileTests.cs`
- Exit decision: `LifetimeExitDecisionTests.cs`

### Test Execution

- Task: `.NET Build` (VS Code task) for builds
- Unit tests: `dotnet test` or VS Code test explorer
- Docker tests: Download Matroska test files from GitHub
- CI: Separate workflows for build tests and Docker tests

### Regression Testing

- Cross-version processing-consistency checks against a curated media collection, with a ZFS-clone harness and Python catalog / reduce / locate / audit tooling under `RegressionTests/`. See [`RegressionTests/README.md`][regression-tests-readme].

## Build and Release

The authoritative release governance is [GOVERNANCE.md][governance] "Release Model" and the workflow contract is [WORKFLOW.md][workflow]. This section is a short architectural summary.

### Local Development

```bash
# Build
dotnet build

# Format code (canonical CSharpier Format task invocation)
dotnet csharpier format --log-level=debug .

# Verify formatting
dotnet format style --verify-no-changes --severity=info --verbosity=detailed

# Run tests
dotnet test

# Pre-commit validation (automatic via Husky)
dotnet husky run
```

### GitHub Actions

Two entry-point workflows, whose build and publish jobs are thin callers of the fleet's hub-hosted reusable tasks in `ptr727/ProjectTemplate`, pinned by commit SHA and bumped by Dependabot:

- **test-pull-request.yml**: CI on every pull request, and on `workflow_dispatch`. `validate` (the hub's `validate-task.yml`, unit tests plus the full lint set) runs always. `changes` paths-filters each target, the Docker image and the executable, and `smoke-build` builds each one that changed, or both on a dispatch. It is the hub's `build-release-task.yml` with `smoke: true`, which hard-disables every publish path. `integration` runs the image's test commands under coverage on a pull request into `main` when its paths changed, or on a dispatch. `test-platforms` runs the unit tests on Windows x64, macOS arm64, and Linux arm64, through this repository's own `test-platforms-task.yml`. It runs on a pull request into `main` or on a dispatch. All of them feed the `Check pull request workflow status job` aggregator, whose name on a `pull_request` run is the ruleset-bound required check.
- **publish-release.yml**: the sole publisher (weekly `schedule` plus `workflow_dispatch`). `plan` (the hub's `publish-plan-task.yml`) makes the release-gate decision once, and `validate` re-runs the gate on the branch tip. `integration` and `test-platforms` run there too, from either branch. `publish` (the hub's `build-release-task.yml`) versions once and builds the executable 7z and the Docker image before cutting the GitHub release. `publish-docker-readme` (the hub's `publish-docker-readme-task.yml`) pushes the Docker Hub overview on `main`.
- The executable and Docker builds run the hub's default hooks rather than repo-specific ones. `dotnet_publish_project` names `./PlexCleaner/PlexCleaner.csproj`, which the default publishes across the 7-runtime matrix and archives as `PlexCleaner.7z`. `docker_image` names `ptr727/plexcleaner`, which the default builds from `./Docker/Dockerfile`. Every publish builds it for `linux/amd64,linux/arm64`.
- Version info: `version.json` with Nerdbank.GitVersioning format. The hub's `get-version-task.yml`, reached from inside `build-release-task.yml`, surfaces `SemVer2`, the assembly versions, and `GitCommitId` (used to pin the release `target_commitish`).
- Branches: `main` (stable releases, `latest`), `develop` (pre-releases, `develop`).
- Release notes: `README.md` carries a short summary of the current version only, and `HISTORY.md` carries the full release history. [OPERATIONS.md][operations] "Ship a change" says when each is updated.

### Docker

- Multi-stage builds in `Docker/Dockerfile`
- Base image: `ubuntu:rolling` only (no longer publishing Alpine or Debian variants)
- Supported architectures: `linux/amd64` and `linux/arm64` (no longer supporting `linux/arm/v7`)
- Tool installation: Ubuntu package manager (apt)
- Media tool versions match Windows versions for consistent behavior
- Test script: `Docker/test.sh` validates all commands
- Version check: `Docker/version.sh` prints the OS, .NET, PlexCleaner, and media tool versions during the image build
- User: The image has no `USER` directive and defaults to root, so `--user` passes the host's `nonroot` user and `users` group IDs
- Volumes: `/media` for media files and configuration

## Critical Details

### DO NOT

- Break sidecar file compatibility (versioned schema migrations only)
- Use string concatenation for command-line arguments (use builders)
- Modify file timestamps unless `RestoreFileTimestamp` enabled
- Execute media tools without CliWrap abstractions
- Add synchronous operations in parallel processing paths
- Use `XmlSerializer` for AOT compilation (not compatible)
- Break language tag matching logic (IETF/ISO conversion)

### DO

- Add tests for media tool parsing changes (see `FfMpegIdetParsingTests.cs`)
- Update `HISTORY.md` for notable changes
- Pass the stop token and the kill token as parameters, never through a static
- Log with context: filenames, state transitions, tool versions
- Handle cross-platform paths (`Path.Combine`, forward slashes in Docker)
- Use modern C# features (collection expressions, pattern matching, extensions)
- Version schemas when making breaking changes
- Update global using aliases in `GlobalUsings.cs` when changing schema versions

### Performance Considerations

- Sidecar files enable fast re-processing (cached media info, and a `Verified` or scanned state skips verification and the scans)
- `--parallel` most effective with I/O-bound operations (re-mux)
- `--quickscan` limits scan to 3 minutes (trades accuracy for speed)
- `--testsnippets` creates 30s clips for testing
- Docker logging can grow large - configure rotation externally
- Monitor mode: Settle time prevents excessive re-processing

### Special Cases

**Closed Captions:**

- EIA-608/EIA-708 tracks handled specially in `SubtitleProps.HandleClosedCaptions()`
- Parsed as subtitle tracks but removed during processing
- Track IDs formatted as `{VideoId}-CC{Number}` (e.g., `256-CC1`)

**VOBSUB Subtitles:**

- Require `MuxingMode` to be set for Plex compatibility
- Missing `MuxingMode` triggers an error and a remux, which writes the mode, and the track is removed only when it is still missing after that

**Duplicate Tracks:**

- Language-based grouping with flag preservation
- Preferred audio codec selection via `FindPreferredAudio()`
- Keeps every track with a flag other than `Default` and `Original`, plus one other track of each type, per language
- Keeps every subtitle when the tag states no script and the language has no default one. A plain `zh` is such a tag
  - Exactly one text and one image subtitle are still duplicates
- `Language.IsScriptUnknown()` reads the script and its default from the LanguageTags library
- Keeps a backup audio track when the kept format is not in `BackupAudioFormats`
- `Default` does not count, since it marks a choice between tracks and not a different kind of track
- `Original` does not count, since it describes the language, which duplicates share
- The kept track takes over the `Default` flag of a removed duplicate, unless it is the only track of its type
- The kept track takes over the `Original` flag of a removed duplicate, even as the only track of its type, since `KeepOriginalLanguage` reads it
- A backup audio track that has either flag keeps it, and the best track does not take it over

**Language Mismatches:**

- ISO 639-2B vs IETF tag validation in `TrackProps.SetLanguage()`
- Tag metadata vs track metadata differences (FFprobe specific)
- Automatic fallback: At least one track kept even if language doesn't match

**Temporary File Names:**

- A tool step writes its output to a fixed `.tmpN` name beside the media file
- Each `N` belongs to one call site, so nested steps never collide
- The `.tmp*` extensions are reserved, `ProcessFile.IsTempFile()` matches them, and the README documents the reservation for users
- Each tool wrapper deletes an existing file at its output name before it writes, rather than probing for a free name
- A temporary name only ever holds tool output, never the media itself, so deleting a leftover temporary file loses no media

## Key Files Reference

- **Program.cs**: Entry point, command routing, global state
- **ProcessDriver.cs**: File enumeration, parallel processing orchestration
- **ProcessFile.cs**: Single-file processing logic, track selection algorithms
- **Process.cs**: High-level processing workflow, empty folder deletion
- **SidecarFile.cs**: Sidecar creation, validation, state management, hashing
- **MediaTool.cs**: Base class for tool abstractions, execution patterns
- **MediaProps.cs**: Media container, track aggregation
- **TrackProps.cs**: Base track properties, language handling, flag management
- **VideoProps.cs / AudioProps.cs / SubtitleProps.cs**: Track-specific properties
- **MediaInfoXmlParser.cs**: AOT-safe XML/JSON parsing (MediaInfo output)
- **Monitor.cs**: File system watching, change queue management
- **Convert.cs**: Re-encoding and re-muxing orchestration
- **MkvProcess.cs**: MKV-specific operations (attachment removal, flag setting)
- **Tools.cs**: Tool instances, version verification, update checking
- **Language.cs**: IETF tag matching, language list extraction
- **SelectMediaProps.cs**: Track filtering and selection logic
- **CommandLineOptions.cs**: CLI parsing, option definitions
- **Extensions.cs**: Logger extensions, implicit class extensions
- **GlobalUsings.cs**: Global type aliases for schema versions
- **KeepAwake.cs**: System sleep prevention
- **PlexCleaner.defaults.json**: Canonical configuration reference
- **.editorconfig** / **.csharpier.json**: Code style definitions

<!-- Repo -->

[agents]: ./AGENTS.md
[closed-captions]: ./Docs/ClosedCaptions.md
[codestyle]: ./CODESTYLE.md
[copilot-instructions]: ./.github/copilot-instructions.md
[custom-options]: ./Docs/CustomOptions.md
[governance]: ./GOVERNANCE.md
[history]: ./HISTORY.md
[language-matching]: ./Docs/LanguageMatching.md
[operations]: ./OPERATIONS.md
[process-command-logic]: #process-command-logic
[readme]: ./README.md
[regression-tests-readme]: ./RegressionTests/README.md
[run-flow]: #run-flow
[sidecar-refresh]: #sidecar-refresh
[state-flags-by-step]: #state-flags-by-step
[suspect-branches]: #suspect-branches
[track-state-and-actions]: #track-state-and-actions
[workflow]: ./WORKFLOW.md

<!-- External -->

[cliwrap-link]: https://github.com/Tyrrrz/CliWrap
