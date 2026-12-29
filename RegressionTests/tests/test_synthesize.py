"""Tests for the check of FFmpeg's TrueHD messages in the media builder."""

import sys
import unittest
from pathlib import Path
from unittest import mock

sys.path.insert(0, str(Path(__file__).resolve().parent.parent / "synthetic"))

import synthesize

REJECTED = "[truehd @ 0xa] [error] quant_step_size larger than huff_lsbs"
LOSSLESS = "[truehd @ 0xa] [warning] Lossless check failed - expected 58, calculated 7d."


class TrueHdMessageTests(unittest.TestCase):
    def check(self, lossless: bool, *lines: str) -> None:
        with mock.patch.object(synthesize, "run", return_value="\n".join(lines)):
            synthesize.require_truehd_messages(Path("media.mkv"), lossless)

    def test_expected_messages_pass(self) -> None:
        self.check(False, "[info] Stream mapping:", REJECTED)
        self.check(True, REJECTED, LOSSLESS)

    def test_changed_messages_fail(self) -> None:
        cases = {
            "no message": (False, []),
            "wording": (False, [REJECTED.replace("larger than", "above")]),
            "another error": (False, [REJECTED, "[truehd @ 0xa] [error] Invalid channel"]),
            "warning in an unplayed layer": (False, [REJECTED, LOSSLESS]),
            "no warning": (True, [REJECTED]),
            "warning first": (True, [LOSSLESS, REJECTED]),
            "another decoder": (True, [REJECTED, LOSSLESS.replace("0xa", "0xb")]),
        }
        for name, (lossless, lines) in cases.items():
            with self.subTest(name), self.assertRaises(RuntimeError):
                self.check(lossless, *lines)


if __name__ == "__main__":
    unittest.main()
