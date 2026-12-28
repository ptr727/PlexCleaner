"""Tests for the track selection cases and the check of the processed files."""

import contextlib
import io
import json
import sys
import tempfile
import unittest
from pathlib import Path
from typing import Any

sys.path.insert(0, str(Path(__file__).resolve().parent.parent / "synthetic"))

import track_selection

CODECS = {"truehd": "TrueHD", "dts": "DTS", "e-ac-3": "E-AC-3", "ac-3": "AC-3", "aac": "AAC"}


def identified(track: str) -> dict[str, Any]:
    """Return a case's track in the form ``mkvmerge -J`` reports it."""
    spec, _, flag = track.partition("+")
    parts = spec.split(":")
    properties: dict[str, Any] = {
        "language": "und",
        "language_ietf": parts[-1],
        "default_track": flag == "default",
    }
    if flag in ("original", "commentary"):
        properties[f"flag_{flag}"] = True
    if parts[0] == "sub":
        return {"type": "subtitles", "codec": "SubRip/SRT", "properties": properties}
    properties["audio_channels"] = int(parts[1])
    return {"type": "audio", "codec": CODECS[parts[0]], "properties": properties}


class CheckTests(unittest.TestCase):
    def setUp(self) -> None:
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.dir = Path(temp.name)
        for name, case in track_selection.CASES.items():
            self.write(name, case.after)
        for name, after in track_selection.TARGET_CASES.items():
            self.write(name, after)

    def write(self, name: str, tracks: list[str]) -> None:
        video = {"type": "video", "codec": "AVC/H.264/MPEG-4p10", "properties": {}}
        document = {"tracks": [video, *map(identified, tracks)]}
        (self.dir / f"{name}.json").write_text(json.dumps(document), encoding="utf-8")

    def check(self) -> tuple[int, str]:
        out = io.StringIO()
        with contextlib.redirect_stdout(out), contextlib.redirect_stderr(out):
            status = track_selection.check(self.dir)
        return status, out.getvalue()

    def test_expected_tracks_pass(self) -> None:
        status, output = self.check()
        self.assertEqual(status, 0, output)
        self.assertNotIn("::error::", output)

    def test_unprocessed_files_fail(self) -> None:
        for name, case in track_selection.CASES.items():
            self.write(name, case.before)
        status, output = self.check()
        self.assertEqual(status, 1)
        for name, case in track_selection.CASES.items():
            with self.subTest(case=name):
                self.assertEqual(case.before != case.after, f"::error::{name}: " in output)

    def test_each_wrong_property_fails(self) -> None:
        name = "original-moves-to-best"
        self.assertEqual(track_selection.CASES[name].after, ["ac-3:6:en+original"])
        for tracks in (
            [],
            ["ac-3:6:en"],
            ["ac-3:6:en+default"],
            ["ac-3:2:en+original"],
            ["e-ac-3:6:en+original"],
            ["ac-3:6:fr+original"],
            ["ac-3:6:en+original", "sub:en"],
        ):
            with self.subTest(tracks=tracks):
                self.write(name, tracks)
                status, output = self.check()
                self.assertEqual(status, 1)
                self.assertEqual(output.count("::error::"), 1)
                self.assertIn(f"::error::{name}: tracks expected", output)

    def test_reencoded_target_audio_fails(self) -> None:
        self.write("h264-concealed", ["ac-3:2:en"])
        status, output = self.check()
        self.assertEqual(status, 1)
        self.assertIn("::error::h264-concealed: tracks expected", output)

    def test_missing_file_fails(self) -> None:
        (self.dir / "most-channels.json").unlink()
        status, output = self.check()
        self.assertEqual(status, 1)
        self.assertIn("::error::most-channels: no most-channels.json", output)


if __name__ == "__main__":
    unittest.main()
