"""Find WHERE a localized decode signature lives, so a short issue-complete clip can be cut.

Strategy (cheapest first):

1. head-clip [0, W] (mkvmerge --split for mkv; ffmpeg -t copy otherwise -- reads only the head)
2. verify-decode the clip with the PlexCleaner image ffmpeg (matches the regression) and check
   whether the file's catalog decode-signature substrings re-appear in stderr
3. if not reproduced in the head, a full-decode locate with -stats timestamp correlation reports
   the approximate time of the first hit; ``--write-rules`` records a region window around it

Fidelity: uses the image's ffmpeg, NOT host ffmpeg, because decode error messages differ by
version. The source corpus is READ-ONLY; clips live under scratch.

Limit: PlexCleaner decodes subtitle tracks with ffprobe, which reports no time. This tool finds a
subtitle defect only in the first part of the file, which ffmpeg decodes while it probes.
"""

import argparse
import json
import os
import re
import subprocess
import sys
from pathlib import Path

from corpus_common import DECODE_SIGNATURES, make_head_clip, scratch_dir, src_dir

sys.path.insert(0, str(Path(__file__).resolve().parent / "synthetic"))

from interrupts import atomic_write_text, run_child, run_main, started_child

IMAGE = "docker.io/ptr727/plexcleaner:develop"

# map a catalog subtype label -> the stderr substrings that evidence it (for grep-back)
SUBTYPE_NEEDLES: dict[str, list[str]] = {}
for _needle, _label in DECODE_SIGNATURES:
    SUBTYPE_NEEDLES.setdefault(_label, []).append(_needle)

SNIPPET_SECONDS = 30

TIME_RE = re.compile(r"time=(\d+):(\d\d):(\d\d(?:\.\d+)?)")


def sh(cmd: list[str]) -> subprocess.CompletedProcess[str]:
    return run_child(
        cmd,
        stdin=subprocess.DEVNULL,
        stdout=subprocess.PIPE,
        stderr=subprocess.STDOUT,
        text=True,
        errors="replace",
    )


def null_output(stream_map: str) -> list[str]:
    return [
        "-map",
        stream_map,
        "-max_muxing_queue_size",
        "1024",
        "-enc_time_base:v",
        "demux",
        "-f",
        "null",
        "-",
    ]


# PlexCleaner's VerifyMedia args, where -xerror aborts on the first error.
# The stats value is -nostats for a plain reproduction check, -stats for timestamped locating.
def verify_args(input_path: str, audio_tracks: int, stats: str = "-nostats") -> list[str]:
    return [
        "-nostdin",
        "-loglevel",
        "error",
        "-hide_banner",
        stats,
        "-abort_on",
        "empty_output",
        "-xerror",
        "-fflags",
        "+genpts",
        "-analyzeduration",
        "2G",
        "-probesize",
        "2G",
        "-i",
        input_path,
        *null_output("0:V?"),
        *(arg for index in range(audio_tracks) for arg in null_output(f"0:a:{index}")),
    ]


def image_command(media_dir: Path, tool: str, args: list[str]) -> list[str]:
    return [
        "docker",
        "run",
        "--rm",
        "--user",
        f"{os.getuid()}:{os.getgid()}",
        "--volume",
        f"{media_dir}:/media:ro",
        "--entrypoint",
        tool,
        IMAGE,
        *args,
    ]


def count_audio_tracks(media_dir: Path, name: str) -> int:
    args = ["-v", "error", "-select_streams", "a", "-show_entries", "stream=index"]
    r = run_child(
        image_command(media_dir, "ffprobe", [*args, "-of", "csv=p=0", f"/media/{name}"]),
        stdin=subprocess.DEVNULL,
        stdout=subprocess.PIPE,
        stderr=subprocess.DEVNULL,
        text=True,
        errors="replace",
    )
    if r.returncode != 0:
        print(f"    ffprobe exit {r.returncode}: audio tracks not checked", file=sys.stderr)
        return 0
    # An MPEG-TS track prints once more under its program
    return len(set(r.stdout.split()))


def decode_stderr(media_dir: Path, name: str) -> str:
    """Verify-decode name with the image ffmpeg and ``verify_args``; return stderr."""
    args = verify_args(f"/media/{name}", count_audio_tracks(media_dir, name))
    return sh(image_command(media_dir, "ffmpeg", args)).stdout


def reproduced(stderr: str, needles: list[str]) -> bool:
    low = stderr.lower()
    return any(n.lower() in low for n in needles)


def full_decode_locate(src: Path, needles: list[str]) -> float | None:
    """Full-decode src (image ffmpeg + -stats, no -xerror); return the approx time (s) of the first
    line matching any needle, using the nearest preceding 'time=' progress stamp. None if unseen."""
    audio_tracks = count_audio_tracks(src.parent, src.name)
    args = verify_args(f"/media/{src.name}", audio_tracks, stats="-stats")
    cmd = image_command(src.parent, "ffmpeg", [a for a in args if a != "-xerror"])
    last_t = 0.0
    hit: float | None = None
    with started_child(
        cmd,
        stdout=subprocess.DEVNULL,
        stderr=subprocess.PIPE,
        text=True,
        errors="replace",
        bufsize=1,
    ) as proc:
        assert proc.stderr is not None
        for raw in proc.stderr:
            for chunk in raw.replace("\r", "\n").split("\n"):
                tm = TIME_RE.search(chunk)
                if tm:
                    last_t = int(tm.group(1)) * 3600 + int(tm.group(2)) * 60 + float(tm.group(3))
                if hit is None and any(n.lower() in chunk.lower() for n in needles):
                    hit = last_t
        proc.wait()
    return hit


def region_window(t: float, pad: int, repair_failed: bool) -> tuple[int, int]:
    """Return the [start, end] window around a defect located at ``t`` seconds.

    Reduce processes a clip with ``--testsnippets``, so its repair re-encodes only the first
    ``SNIPPET_SECONDS``, which matches PlexCleaner's ``Program.SnippetTimeSpan``.
    The time for a damaged subtitle track is always 0, so its window needs a hand-set entry.
    A source that ends ``RepairFailed`` needs the defect inside that snippet to fail again.
    Its lead is at most half the snippet, since a keyframe snap or a late stats time shifts it.
    Any other source leads by more than the snippet, so the snippet stays clear and repairs clean.
    A defect nearer the file start than the lead starts the window at 0.
    The window ends at least one second past the defect's whole second, so it is never empty.
    """
    lead = min(pad, SNIPPET_SECONDS // 2) if repair_failed else max(pad, SNIPPET_SECONDS + 1)
    return max(0, int(t) - lead), int(t) + max(pad, 1)


def write_region(rules_path: Path, name: str, start: int, end: int, note: str) -> None:
    """Merge a located window for name into the external rules file (create if absent).

    It writes only the ``located`` map, so a hand-tuned ``regions`` entry is never overwritten.
    """
    data = json.loads(rules_path.read_text()) if rules_path.exists() else {}
    data.setdefault("schema", 1)  # keep the file self-describing, matching the shipped example
    data.setdefault("located", {})[name] = {"start": start, "end": end, "note": note}
    atomic_write_text(rules_path, json.dumps(data, indent=2, ensure_ascii=False))


def main() -> None:
    ap = argparse.ArgumentParser(description=__doc__, allow_abbrev=False)
    ap.add_argument("--catalog", required=True, help="source catalog.json (from catalog_corpus.py)")
    ap.add_argument("-w", "--window", type=int, default=60, help="head-clip seconds")
    ap.add_argument("files", nargs="*", help="basenames (default: all decode-signature files)")
    ap.add_argument(
        "--full",
        action="store_true",
        help="full-decode locate: report the approx time of the first signature hit",
    )
    ap.add_argument("--write-rules", help="with --full: write located region windows to this file")
    ap.add_argument(
        "--pad",
        type=int,
        default=40,
        help="seconds of padding around a located time when writing a region",
    )
    args = ap.parse_args()

    cat = json.loads(Path(args.catalog).read_text())
    source_dir = src_dir()

    if args.files:
        targets = [e for e in cat["files"] if e["file"] in args.files]
    else:
        targets = [e for e in cat["files"] if e["decode_subtypes"]]

    if args.full:
        rules_path = Path(args.write_rules) if args.write_rules else None
        print(f"{'FILE':52} {'SUBTYPES':28} ERROR@")
        for e in targets:
            name = e["file"]
            src = source_dir / name
            subs = e["decode_subtypes"]
            needles = [n for s in subs for n in SUBTYPE_NEEDLES.get(s, [])]
            if not src.exists():
                print(f"{name[:52]:52} {','.join(subs)[:28]:28} MISSING SOURCE")
                continue
            t = full_decode_locate(src, needles)
            loc = f"~{t:.0f}s ({t / 60:.1f}m)" if t is not None else "NOT FOUND in full decode"
            print(f"{name[:52]:52} {','.join(subs)[:28]:28} {loc}")
            if rules_path is not None and t is not None:
                start, end = region_window(t, args.pad, "RepairFailed" in e["state"])
                write_region(rules_path, name, start, end, f"decode signature at ~{int(t)}s")
        return

    work = scratch_dir() / "locate"
    work.mkdir(parents=True, exist_ok=True)
    print(f"{'FILE':52} {'SUBTYPES':30} {'HEAD':>6}  RESULT")
    for e in targets:
        name = e["file"]
        src = source_dir / name
        subs = e["decode_subtypes"]
        needles = [n for s in subs for n in SUBTYPE_NEEDLES.get(s, [])]
        if not src.exists():
            print(f"{name[:52]:52} {','.join(subs)[:30]:30} {'-':>6}  MISSING SOURCE")
            continue
        wd = work / Path(name).stem
        if wd.exists():
            for p in wd.iterdir():
                p.unlink()
        wd.mkdir(parents=True, exist_ok=True)
        if not make_head_clip(src, wd / name, args.window):
            print(f"{name[:52]:52} {','.join(subs)[:30]:30} {'-':>6}  CLIP FAILED")
            continue
        ok = reproduced(decode_stderr(wd, name), needles)
        verdict = f"head[{args.window}s] reproduces" if ok else f"not in first {args.window}s"
        print(f"{name[:52]:52} {','.join(subs)[:30]:30} {'yes' if ok else 'no':>6}  {verdict}")


if __name__ == "__main__":
    run_main(main)
