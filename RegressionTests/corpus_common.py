"""
corpus_common.py - shared parsing + deterministic classification for the corpus tooling.

Single source of truth so catalog_corpus.py, reduce_corpus.py, and check_results.py never drift.
Parses a PlexCleaner process log, attributing detections and errors to files by thread affinity
and line filename. Classifies a file's State, detections, and decode signatures into a curated
stable bucket set.

Robust to BOTH failure-log formats: a logging change inserted {Operation} before ExitCode and
appended {FileName} after the error, so a fixed regex tied to the old shape would silently drop
all errors on newer logs.
"""

import glob
import json
import os
import re
import subprocess
import sys
from collections import Counter
from collections.abc import Callable, Iterable, Iterator
from pathlib import Path
from typing import TypedDict

sys.path.insert(0, str(Path(__file__).resolve().parent / "synthetic"))

from interrupts import run_child


def env_path(name: str) -> Path:
    """Return the directory a required REGRESSION_* environment variable names, or exit naming it."""
    value = os.environ.get(name)
    if not value:
        sys.exit(f"ERROR: environment variable {name} is not set")
    return Path(value)


def reg_dir() -> Path:
    return env_path("REGRESSION_HOST_CONFIG")


def corpus_dir() -> Path:
    return env_path("REGRESSION_CORPUS_DIR")


def src_dir() -> Path:
    return corpus_dir() / "full"


def scratch_dir() -> Path:
    return env_path("REGRESSION_SCRATCH_DIR")


MEDIA_EXTS = {
    ".mkv",
    ".mp4",
    ".avi",
    ".wmv",
    ".mov",
    ".ts",
    ".mpg",
    ".m2ts",
    ".dv",
    ".webm",
    ".m4v",
}

# Robust to both log timestamp formats:
#   short : "10:41:46 [INF] <9> msg"
#   debug : "2026-07-15 10:41:46.977 -07:00 [INF] <9> msg"  (--loglevel Debug full timestamp)
# The old short-only pattern silently matched nothing on debug logs, dropping every detection/error
# and making the equivalence check vacuous (empty >= empty).
LINE_RE = re.compile(
    r"^(?:\d{4}-\d\d-\d\d )?\d\d:\d\d:\d\d(?:\.\d+)?(?: [+-]\d\d:\d\d)? \[\w+\] <(\d+)> (.*)$"
)
BEFORE_RE = re.compile(r'ProcessFiles.*?(?:Before|Skipping non-MKV file)\s*:\s*"([^"]+)"')
DETECT_RE = re.compile(r"([A-Z][A-Za-z0-9 /_-]+?) detected\b")
TRACK_RE = re.compile(
    r'MkvMerge\s*:\s*(Video|Audio|Subtitle)\s*:\s*Format:\s*"([^"]*)".*?Interlaced:\s*(True|False)'
)
IDET_RE = re.compile(
    r"Interlace scan counts : Interlaced: (?P<interlaced>True|False), "
    r"Multi: TFF: (?P<multi_tff>\d+), BFF: (?P<multi_bff>\d+), "
    r"Progressive: (?P<multi_progressive>\d+), Undetermined: (?P<multi_undetermined>\d+), "
    r"Single: TFF: (?P<single_tff>\d+), BFF: (?P<single_bff>\d+), "
    r"Progressive: (?P<single_progressive>\d+), Undetermined: (?P<single_undetermined>\d+), "
    r"Repeated: Neither: (?P<repeated_neither>\d+), Top: (?P<repeated_top>\d+), "
    r"Bottom: (?P<repeated_bottom>\d+)"
)
#   old : Failed execution of FfMpeg : ExitCode: 183 : "e1 | e2 | e3"
#   new : Failed execution of FfMpeg : Verify : ExitCode: 183 : "e1 | e2 | e3" : "/path/file.mkv"
FAIL_RE = re.compile(r"Failed execution of (\w+)\b.*?ExitCode:\s*-?\d+\s*(?::\s*(.*))?$")
LINE_FILE_RE = re.compile(r'"([^"]+\.[A-Za-z0-9]+)"\s*$')
QUOTED_RE = re.compile(r'"([^"]*)"')
# Stderr that names no single site in the file, so a reduced clip need not reproduce it.
# Host lines depend on the host, and FFmpeg's rate summaries depend on the whole file.
# A task's exit line repeats the error that task already logged.
BENIGN_NOISE = re.compile(
    r"Cannot load lib|libnvidia|libcuda|Using the demultiplexer|Using the muxer for|"
    r"Using the encoder|Using the decoder|Press \[q\]|configuration:|built with|"
    r"deprecated pixel format|"
    r"Decode error rate [\d.]+ exceeds maximum|Task finished with error code:|"
    r"^frame=\s*\d+\s.*\bspeed=",
    re.IGNORECASE,
)

DECODE_SIGNATURES = [
    ("non monotonically increasing dts", "DTS-NonMonotonic"),
    ("Invalid NAL unit size", "Decode-NAL"),
    ("mmco", "Decode-H264-RefPicture"),
    ("reference picture missing", "Decode-H264-RefPicture"),
    ("Missing reference picture", "Decode-H264-RefPicture"),
    ("number of reference frames", "Decode-H264-RefFrames"),
    ("cabac decode", "Decode-H264-Cabac"),
    ("error while decoding", "Decode-Generic"),
    # NOTE: "Invalid data found when processing input" is ffmpeg's blanket wrapper accompanying any
    # hard decode failure, not a distinct issue class - classifying it forced clips to reproduce
    # the wrapper severity rather than the actual signature, so it is intentionally absent.
    ("noise_facs_q", "Decode-AAC"),
    ("env_facs_q", "Decode-AAC"),
    ("Input buffer exhausted", "Decode-AAC"),
    ("error decoding the audio block", "Decode-AC3"),
    ("Unknown subtitle segment", "Subtitle-Corrupt"),
    ("quant_step_size", "TrueHD-QuantStep"),
    ("Output file is empty", "Encode-EmptyOutput"),
    ("non-supported file type", "Container-Unsupported"),
    ("exceeds max length", "EBML-MaxLength"),
]

STATE_BUCKET = {
    "DeInterlaced": "Interlaced",
    "ClearedCaptions": "ClosedCaption",
    "BitrateExceeded": "Bitrate",
    "SetLanguage": "Language",
    "SetFlags": "Flags",
    "ClearedDefaultFlags": "Flags",
    "ClearedTags": "Tags",
    "RemovedAttachments": "Attachments",
    "RemovedCoverArt": "CoverArt",
    "ReEncoded": "ReEncode",
    "Repaired": "VerifyRepair",
    "VerifyFailed": "VerifyFailed",
    "FileReNamed": "ExtensionNormalize",
}
DETECT_BUCKET = [
    ("Interlaced", "Interlaced"),
    ("Closed Caption", "ClosedCaption"),
    ("Cover Art", "CoverArt"),
    ("Attachment", "Attachments"),
    ("language", "Language"),
    ("Default flags", "Flags"),
    ("flags to be set", "Flags"),
    ("Tags", "Tags"),
    ("Metadata", "Tags"),
    ("encode", "ReEncode"),
    ("Verify", "VerifyRepair"),
    ("Duplicate", "DuplicateTracks"),
    ("Extra video", "ExtraTracks"),
]


def stem_of(p: str | Path) -> str:
    return Path(p).stem


def state_flags(state: str | None) -> set[str]:
    """Split a results file's comma-separated State into its flag names."""
    return {s.strip() for s in (state or "").split(",") if s.strip()}


def hms(seconds: float) -> str:
    """Seconds -> HH:MM:SS (mkvmerge rejects a seconds field > 59, so never emit 00:00:60)."""
    seconds = int(seconds)
    return f"{seconds // 3600:02d}:{(seconds % 3600) // 60:02d}:{seconds % 60:02d}"


def strip_language_ietf(path: str | Path) -> bool:
    """Surgical defect RE-INJECTION: delete the LanguageIETF element from every track header, in
    place (no remux). A mkvmerge cut writes IETF tags, repairing the 'Metadata errors' defect many
    sources carry; deleting them restores the defect so the clip exercises the same repair path.
    Track languages themselves are untouched."""
    import subprocess as _sp

    path = Path(path)
    try:
        ident = json.loads(
            run_child(
                ["mkvmerge", "-J", str(path)],
                stdin=_sp.DEVNULL,
                capture_output=True,
                text=True,
            ).stdout
        )
        ntracks = len(ident.get("tracks", []))
    except (OSError, ValueError, AttributeError, TypeError):
        return False
    if not ntracks:
        return False
    cmd = ["mkvpropedit", str(path)]
    for i in range(1, ntracks + 1):
        cmd += ["--edit", f"track:@{i}", "--delete", "language-ietf"]
    r = run_child(cmd, stdin=_sp.DEVNULL, stdout=_sp.DEVNULL, stderr=_sp.DEVNULL)
    return r.returncode == 0


def set_language_ietf(path: str | Path) -> bool:
    """Inverse surgery of strip_language_ietf: SET language-ietf on every track (from the track's
    existing language), in place. An ffmpeg cut strips IETF tags, which triggers PlexCleaner's
    metadata remux BEFORE verify - and that remux repairs timestamp defects the clip was built to
    carry. Fixing IETF up front lets the clip enter verify metadata-clean, so the defect drives
    the same verify->repair chain as the source did."""
    import subprocess as _sp

    path = Path(path)
    try:
        ident = json.loads(
            run_child(
                ["mkvmerge", "-J", str(path)],
                stdin=_sp.DEVNULL,
                capture_output=True,
                text=True,
            ).stdout
        )
        tracks = ident.get("tracks", [])
    except (OSError, ValueError, AttributeError, TypeError):
        return False
    if not tracks:
        return False
    cmd = ["mkvpropedit", str(path)]
    for i, t in enumerate(tracks, start=1):
        lang = t.get("properties", {}).get("language", "und") or "und"
        cmd += ["--edit", f"track:@{i}", "--set", f"language-ietf={lang}"]
    r = run_child(cmd, stdin=_sp.DEVNULL, stdout=_sp.DEVNULL, stderr=_sp.DEVNULL)
    return r.returncode == 0


def _track_uids(path: Path) -> dict[tuple[str, int], int]:
    """The UID of each track in file order, 0 for none, keyed by type and position in that type."""
    result = run_child(
        ["mkvmerge", "-J", str(path)], stdin=subprocess.DEVNULL, capture_output=True, text=True
    )
    uids: dict[tuple[str, int], int] = {}
    seen: Counter[str] = Counter()
    for track in json.loads(result.stdout).get("tracks", []):
        kind = track.get("type", "")
        uids[kind, seen[kind]] = track.get("properties", {}).get("uid", 0)
        seen[kind] += 1
    return uids


def restore_shared_uids(src: Path, clip: Path) -> bool:
    """Give the clip the track UIDs of a source whose tracks share one, in place.

    Both cutters give every track a UID of its own, which repairs that defect. An mkvmerge cut also
    orders the tracks by type, so a track is matched by its position in its type. A source whose
    tracks share no UID leaves the clip as it is. Tracks with no UID stay repaired, since
    MkvPropEdit cannot remove the element, so the equivalence gate keeps such a source whole."""
    try:
        source, cut = _track_uids(src), _track_uids(clip)
    except (OSError, ValueError):
        return False
    present = [uid for uid in source.values() if uid]
    if len(present) == len(set(present)):
        return True
    if source.keys() != cut.keys():
        return False
    cmd = ["mkvpropedit", str(clip)]
    for number, key in enumerate(cut, start=1):
        if source[key]:
            cmd += ["--edit", f"track:{number}", "--set", f"track-uid={source[key]}"]
    result = run_child(
        cmd, stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL
    )
    return result.returncode == 0


def make_head_clip(
    src: str | Path,
    out: str | Path,
    seconds: float,
    run: Callable[[list[str]], object] | None = None,
    cutter: str = "mkvmerge",
) -> bool:
    """Cut [0, seconds] from src into out (stream copy). Returns True on a non-empty output.

    The cutters have complementary side effects, so callers try each and validate:
    - mkvmerge: preserves timestamp defects and und-language, but normalizes missing IETF language
      tags (repairs the "Metadata errors" defect the large samples carry).
    - ffmpeg (-bitexact): preserves the missing-IETF defect, but STRIPS IETF tags from clean files
      (introducing a spurious SetLanguage) and can break DTS-repair clips.
    - ffmpeg-tags (no -bitexact): strips IETF tags the same way, and writes Lavf writing-app tags.
    All add their own track tags (ffmpeg: DURATION even with -bitexact; mkvmerge: statistics) -
    the caller strips them with mkvpropedit when the source had none. Non-mkv sources always use
    ffmpeg (mkvmerge cannot write their containers)."""
    import subprocess as _sp

    src, out = Path(src), Path(out)
    # escape the stem: corpus filenames contain glob metacharacters (e.g. brackets), which a raw
    # glob would read as character classes and mis-match, leaving stale outputs or matching others
    for p in out.parent.glob(glob.escape(out.stem) + ".*"):
        p.unlink()

    def _run(cmd: list[str]) -> object:
        if run:
            return run(cmd)
        return run_child(cmd, stdin=_sp.DEVNULL, stdout=_sp.DEVNULL, stderr=_sp.DEVNULL)

    if cutter == "mkvmerge" and src.suffix.lower() == ".mkv":
        _run(["mkvmerge", "-o", str(out), "--split", f"parts:00:00:00-{hms(seconds)}", str(src)])
        if not out.exists():
            numbered = out.with_name(out.stem + "-001" + out.suffix)
            if numbered.exists():
                numbered.rename(out)
    else:
        cmd = [
            "ffmpeg",
            "-hide_banner",
            "-loglevel",
            "error",
            "-i",
            str(src),
            "-t",
            str(int(seconds)),
            "-map",
            "0",
            "-c",
            "copy",
            "-avoid_negative_ts",
            "make_zero",
        ]
        if cutter != "ffmpeg-tags":
            cmd.append("-bitexact")
        _run(cmd + [str(out)])
    return out.exists() and out.stat().st_size > 0


def is_filepath_quote(q: str) -> bool:
    return (q.startswith("/") and Path(q).suffix.lower() in (MEDIA_EXTS | {".tmp"})) or bool(
        re.search(r"\.tmp\d+", q)
    )


def extract_errors(after: str | None) -> set[str]:
    """From the text after 'ExitCode: N', return error strings (excluding the appended filename)."""
    if not after:
        return set()
    quoted = QUOTED_RE.findall(after)
    if quoted:
        payload = [q for q in quoted if not is_filepath_quote(q)]
    else:
        payload = [re.sub(r"\s*:\s*/\S+$", "", after).strip()]
    errs = set()
    for p in payload:
        for e in p.split(" | "):
            e = e.strip()
            if e and not BENIGN_NOISE.search(e):
                # normalize run-varying content so identical errors compare equal across runs:
                # media-root paths (/Test/Media vs /media) and ASLR pointer addresses (0x...)
                e = re.sub(r"(/Test/Media|/media)/", "<MEDIA>/", e)
                e = re.sub(r"0x[0-9a-fA-F]+", "0xADDR", e)
                errs.add(e)
    return errs


def line_target(msg: str, stem: str | None) -> str | None:
    """The stem a log line names as its trailing quoted file, else the thread's current file."""
    fn = LINE_FILE_RE.search(msg)
    return stem_of(fn.group(1)) if fn else stem


IdetCounts = dict[str, bool | dict[str, int]]


class Track(TypedDict):
    type: str
    format: str
    interlaced: bool


class LogRecord(TypedDict):
    detections: set[str]
    errors: set[str]
    tracks: list[Track]
    idet: IdetCounts | None


def idet_counts(m: re.Match[str]) -> IdetCounts:
    """The interlace scan's verdict and counts, informational only, never part of the reduce gate."""
    n = {k: int(v) for k, v in m.groupdict().items() if k != "interlaced"}
    return {
        "interlaced": m.group("interlaced") == "True",
        **{
            group: {k.split("_", 1)[1]: v for k, v in n.items() if k.startswith(group + "_")}
            for group in ("multi", "single", "repeated")
        },
    }


PROCESS_LOG = "PlexCleaner_process.log"


def numbered_segments(run_dir: Path) -> dict[int, Path]:
    """Return a run's rolled log segments by sequence number, PlexCleaner_process_001.log and on."""
    base = Path(PROCESS_LOG)
    found: dict[int, Path] = {}
    for path in run_dir.glob(f"{base.stem}_*{base.suffix}"):
        number = path.name[len(base.stem) + 1 : len(path.name) - len(base.suffix)]
        if re.fullmatch(r"[0-9]{3,}", number) and path.is_file():
            found[int(number)] = path
    return found


def log_segments(run_dir: Path) -> list[Path]:
    """Return a run's process log files in write order, or an empty list when it wrote no base log.

    The Serilog file sink rolls the base log to numbered segments, and it resumes the highest
    existing segment on startup. So a run's log is the base followed by the contiguous segments from 001.
    """
    base = run_dir / PROCESS_LOG
    if not base.is_file():
        return []
    segments = numbered_segments(run_dir)
    chain = [base]
    while len(chain) in segments:
        chain.append(segments[len(chain)])
    return chain


def read_lines(paths: Iterable[str | Path]) -> Iterator[str]:
    """Yield the lines of the paths that exist, one at a time, since a log segment can reach 1 GiB."""
    for path in map(Path, paths):
        if path.exists():
            with path.open(errors="replace") as log:
                for line in log:
                    yield line.rstrip("\n")


def parse_log(*paths: str | Path) -> dict[str, LogRecord]:
    """{stem: {detections, errors, tracks, idet}} by thread affinity + line filename.

    Several paths are one log in write order, such as the segments of a rolled log.
    """
    result: dict[str, LogRecord] = {}
    thread_file: dict[str, str] = {}

    def bucket(stem: str) -> LogRecord:
        return result.setdefault(
            stem, {"detections": set(), "errors": set(), "tracks": [], "idet": None}
        )

    for raw in read_lines(paths):
        m = LINE_RE.match(raw)
        if not m:
            continue
        tid, msg = m.group(1), m.group(2)
        b = BEFORE_RE.search(msg)
        if b:
            thread_file[tid] = stem_of(b.group(1))
            continue
        stem = thread_file.get(tid)
        i = IDET_RE.search(msg)
        if i:
            target = line_target(msg, stem)
            if target:
                bucket(target)["idet"] = idet_counts(i)
            continue
        d = DETECT_RE.search(msg)
        if d:
            target = line_target(msg, stem)
            if target:
                bucket(target)["detections"].add(d.group(1).strip())
            continue
        t = TRACK_RE.search(msg)
        if t:
            target = line_target(msg, stem)
            if not target:
                continue
            entry: Track = {
                "type": t.group(1),
                "format": t.group(2),
                "interlaced": t.group(3) == "True",
            }
            trk = bucket(target)["tracks"]
            if entry not in trk:
                trk.append(entry)
            continue
        f = FAIL_RE.search(msg)
        target = line_target(msg, stem) if f else None
        if f and target:
            errs = extract_errors(f.group(2))
            bucket(target)["errors"] |= errs if errs else {"<silent-nonzero-exit>"}
    return result


def error_shape(e: str) -> str:
    """Reduce an (already ADDR/path-normalized) error line to its PHYSICAL SHAPE: the exact
    ffmpeg message template with site-varying content (stream indexes, MB coordinates, picture
    numbers, sizes) normalized out. Distinct shapes are distinct physical error identities -
    far finer than the broad signature classes, and stable across corruption sites and future
    PlexCleaner logic refinements."""
    s = e
    # decoder/stream context brackets -> keep only the codec identity
    s = re.sub(r"\[[a-z]+#\d+:\d+/(\w+) @ 0xADDR\]\s*", r"[\1] ", s)  # [vist#0:0/h264 @ ..]
    s = re.sub(r"\[dec:(\w+) @ 0xADDR\]\s*", r"[\1] ", s)  # [dec:h264 @ ..]
    s = re.sub(r"\[(\w+) @ 0xADDR\]", r"[\1]", s)  # [h264 @ ..]
    s = re.sub(r"\[SWR @ 0xADDR\]", "[SWR]", s)
    # collapse the known collection subdir in an embedded source path: the ground run processes
    # files under full/ while a clip is processed at the media root, so a path-bearing message
    # (e.g. the unsupported-container error) would otherwise never match between ground and clip.
    # Restricted to the corpus dirs so a real top-level path component is never stripped.
    s = re.sub(r"<MEDIA>/(?:full|reduced)/", "<MEDIA>/", s)
    s = re.sub(r"stream \d+", "stream N", s)
    s = re.sub(r"-?\b\d+(\.\d+)?\b", "N", s)  # coordinates/ids/sizes
    return re.sub(r"\s+", " ", s).strip()


def classify_signature(errors: Iterable[str]) -> set[str]:
    subs = set()
    for e in errors:
        low = e.lower()
        for needle, label in DECODE_SIGNATURES:
            if needle.lower() in low:
                subs.add(label)
                break
    return subs


def buckets_for(
    state: Iterable[str], detections: Iterable[str], sig_subtypes: set[str], in_errors: bool
) -> set[str]:
    b = set()
    for flag in state:
        if flag in STATE_BUCKET:
            b.add(STATE_BUCKET[flag])
    for det in detections:
        for needle, label in DETECT_BUCKET:
            if needle.lower() in det.lower():
                b.add(label)
    b |= sig_subtypes
    if in_errors:
        b.add("Error")
    return b


def find_run(explicit: str | None, channel: str = "develop", corpus: str = "full") -> Path:
    if explicit:
        p = Path(explicit)
        p = p if p.is_absolute() else reg_dir() / p
        log = p / "PlexCleaner_process.log"
        if not log.is_file():
            sys.exit(f"ERROR: --run {explicit} has no process log at {log}")
        return p
    root = reg_dir()
    best, best_mt = None, 0.0
    for d in root.glob("*/"):
        log, bi = d / "PlexCleaner_process.log", d / "buildinfo.json"
        if not (log.exists() and bi.exists()):
            continue
        try:
            info = json.loads(bi.read_text())
            if info.get("Channel") != channel or info.get("Corpus", "full") != corpus:
                continue
        except (OSError, ValueError, AttributeError):
            continue
        if log.stat().st_mtime > best_mt:
            best, best_mt = d, log.stat().st_mtime
    if not best:
        sys.exit(f"ERROR: no {channel} {corpus}-corpus run under {root}")
    return best
