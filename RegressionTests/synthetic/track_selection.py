"""Media files that each test one track selection rule, and the exact tracks processing must leave.

The expected results file records state flags, which do not say which track was removed.
``--build DIR`` writes one file per case. After processing, write each file's ``mkvmerge -J`` output beside it
as ``<name>.json``, then ``--check DIR`` compares its tracks with the case and exits 1 on any difference.

A track is ``format:channels:language`` for audio and ``sub:language`` for a subtitle.
A ``+default``, ``+original``, or ``+commentary`` suffix sets that flag. The formats are the ones FFmpeg can encode.
The settings are ``Docker/PlexCleaner.coverage.json``, whose format and language lists are the defaults.
"""

import argparse
import json
import sys
import tempfile
from pathlib import Path
from typing import Any, NamedTuple

from interrupts import reserve_sibling, run_main
from synthesize import FFMPEG, MKVMERGE, build_target, gen_sdr_video, run, write_srt


class Case(NamedTuple):
    before: list[str]
    after: list[str]


CASES: dict[str, Case] = {
    "backup-beside-truehd": Case(
        ["truehd:6:en+default", "ac-3:2:en", "ac-3:6:en", "aac:2:en"],
        ["truehd:6:en+default", "ac-3:6:en"],
    ),
    "backup-listed-first": Case(["ac-3:6:en", "dts:6:en"], ["ac-3:6:en", "dts:6:en"]),
    "no-backup-needed": Case(["ac-3:6:en", "e-ac-3:6:en", "aac:2:en"], ["e-ac-3:6:en"]),
    "most-channels": Case(["ac-3:2:en+default", "ac-3:6:en"], ["ac-3:6:en"]),
    "language-before-format": Case(["truehd:6:fr+default", "ac-3:2:en"], ["ac-3:2:en"]),
    "each-language": Case(
        ["truehd:6:ja", "ac-3:6:ja", "dts:6:en", "aac:2:en", "aac:6:en"],
        ["truehd:6:ja", "ac-3:6:ja", "dts:6:en", "aac:6:en"],
    ),
    "no-wanted-language": Case(["ac-3:2:fr", "ac-3:6:da", "dts:6:da"], ["ac-3:6:da", "dts:6:da"]),
    "commentary-kept": Case(
        ["aac:2:en+commentary", "ac-3:2:en", "ac-3:6:en"],
        ["aac:2:en+commentary", "ac-3:6:en"],
    ),
    "default-moves-to-best": Case(
        ["aac:2:en+default", "ac-3:6:en", "truehd:6:en"],
        ["ac-3:6:en", "truehd:6:en+default"],
    ),
    "default-stays-on-backup": Case(
        ["ac-3:6:en+default", "truehd:6:en", "aac:2:en"],
        ["ac-3:6:en+default", "truehd:6:en"],
    ),
    "default-in-default-language": Case(
        ["dts:6:ja+default", "ac-3:6:en+default"], ["dts:6:ja", "ac-3:6:en+default"]
    ),
    "original-protects-nothing": Case(
        ["ac-3:2:en+original", "ac-3:6:en+original"], ["ac-3:6:en+original"]
    ),
    "original-moves-to-best": Case(["aac:2:en+original", "ac-3:6:en"], ["ac-3:6:en+original"]),
    "original-stays-on-backup": Case(
        ["ac-3:6:en+original", "truehd:6:en", "aac:2:en"],
        ["ac-3:6:en+original", "truehd:6:en"],
    ),
    "duplicate-subtitles": Case(
        ["ac-3:6:en", "sub:de", "sub:en", "sub:en+default"], ["ac-3:6:en", "sub:en"]
    ),
    "script-not-stated": Case(
        ["ac-3:6:en", "sub:zh", "sub:zh", "sub:zh-Hans", "sub:zh-Hans"],
        ["ac-3:6:en", "sub:zh", "sub:zh", "sub:zh-Hans"],
    ),
}

# Targets of synthesize.py whose audio must stay as it is, with the tracks it must leave
TARGET_CASES: dict[str, list[str]] = {
    "h264-concealed": ["aac:2:en"],
    "truehd-rejected": ["truehd:8:en"],
}

ENCODERS = {
    "truehd": ("truehd", "thd"),
    "dts": ("dca", "dts"),
    "e-ac-3": ("eac3", "eac3"),
    "ac-3": ("ac3", "ac3"),
    "aac": ("aac", "m4a"),
}


def _source(work: Path, track: str) -> Path:
    """Generate a track's source file, once per format and channel count."""
    kind, channels = track.partition("+")[0].split(":")[:2]
    if kind == "sub":
        source = work / "sub.srt"
        write_srt(source, "Hello World")
        return source
    encoder, extension = ENCODERS[kind]
    source = work / f"{encoder}-{channels}.{extension}"
    if not source.exists():
        run(
            [FFMPEG, "-y", "-f", "lavfi", "-i", "sine=duration=4:sample_rate=48000",
             "-ac", channels, "-c:a", encoder, "-strict", "-2", str(source)]
        )  # fmt: skip
    return source


def build(out_dir: Path) -> None:
    """Write one file per case into ``out_dir``."""
    out_dir.mkdir(parents=True, exist_ok=True)
    for name in TARGET_CASES:
        build_target(name, out_dir / f"{name}.mkv")
        print(f"built {out_dir / name}.mkv")
    with tempfile.TemporaryDirectory() as td:
        work = Path(td)
        video = work / "video.mkv"
        gen_sdr_video(video, seconds=4)
        for name, case in CASES.items():
            out = out_dir / f"{name}.mkv"
            args = ["--language", "0:en", str(video)]
            for track in case.before:
                spec, _, flag = track.partition("+")
                args += [
                    "--language", f"0:{spec.split(':')[-1]}",
                    "--default-track-flag", f"0:{int(flag == 'default')}",
                    "--original-flag", f"0:{int(flag == 'original')}",
                    "--commentary-flag", f"0:{int(flag == 'commentary')}",
                    str(_source(work, track)),
                ]  # fmt: skip
            partial = reserve_sibling(out, "partial")
            try:
                run([MKVMERGE, "-o", str(partial), *args])
                partial.replace(out)
            finally:
                partial.unlink(missing_ok=True)
            print(f"built {out}")


def describe(track: dict[str, Any]) -> str:
    """Return an identified track in the form the cases use."""
    properties = track["properties"]
    language = properties.get("language_ietf", properties.get("language"))
    text = (
        f"sub:{language}"
        if track["type"] == "subtitles"
        else f"{track['codec'].lower()}:{properties['audio_channels']}:{language}"
    )
    for flag, name in (
        ("default_track", "default"),
        ("flag_original", "original"),
        ("flag_commentary", "commentary"),
    ):
        if properties.get(flag):
            text += f"+{name}"
    return text


def check(out_dir: Path) -> int:
    """Compare every case's identified tracks with the expected ones, and return the exit status."""
    failed = 0
    expected = {name: case.after for name, case in CASES.items()} | TARGET_CASES
    for name, after in expected.items():
        path = out_dir / f"{name}.json"
        if not path.is_file():
            print(f"::error::{name}: no {path.name}, the file was not identified")
            failed += 1
            continue
        tracks = json.loads(path.read_text(encoding="utf-8"))["tracks"]
        found = [describe(track) for track in tracks if track["type"] != "video"]
        if found != after:
            print(f"::error::{name}: tracks expected {after}, found {found}")
            failed += 1
    if failed:
        print(f"{failed} of {len(expected)} track selection cases failed", file=sys.stderr)
        return 1
    print(f"all {len(expected)} track selection cases match")
    return 0


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__, allow_abbrev=False)
    group = ap.add_mutually_exclusive_group(required=True)
    group.add_argument("--build", type=Path, metavar="DIR", help="write one file per case")
    group.add_argument("--check", type=Path, metavar="DIR", help="compare the processed files")
    args = ap.parse_args()
    if args.build is not None:
        build(args.build)
        return 0
    return check(args.check)


if __name__ == "__main__":
    run_main(main)
