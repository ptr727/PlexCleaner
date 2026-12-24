"""Tests for the pure helpers in locate_issue."""

import json
import tempfile
import unittest
from pathlib import Path

import locate_issue


class LocateIssueTests(unittest.TestCase):
    def test_reproduced(self) -> None:
        self.assertTrue(locate_issue.reproduced("Error: MMCO bad", ["mmco"]))
        self.assertFalse(locate_issue.reproduced("fine", ["mmco"]))
        self.assertFalse(locate_issue.reproduced("anything", []))

    def test_verify_args(self) -> None:
        args = locate_issue.verify_args("/in.mkv", 2, stats="-stats")
        self.assertIn("-stats", args)
        self.assertEqual(args[args.index("-i") + 1], "/in.mkv")
        self.assertEqual(args[-2:], ["null", "-"])
        maps = [args[i + 1] for i, arg in enumerate(args) if arg == "-map"]
        self.assertEqual(maps, ["0:V?", "0:a:0", "0:a:1"])

    def test_region_window(self) -> None:
        self.assertEqual(locate_issue.region_window(205.7, 40, False), (165, 245))
        self.assertEqual(locate_issue.region_window(205.7, 40, True), (190, 245))
        self.assertEqual(locate_issue.region_window(205.7, 10, True), (195, 215))
        self.assertEqual(locate_issue.region_window(5, 40, True), (0, 45))
        self.assertEqual(locate_issue.region_window(205, 10, False), (174, 215))
        self.assertEqual(locate_issue.region_window(205.7, 0, True), (205, 206))
        self.assertEqual(locate_issue.region_window(0, 0, False), (0, 1))
        start, _ = locate_issue.region_window(205, 40, True)
        self.assertLess(205 - start, locate_issue.SNIPPET_SECONDS)

    def test_write_region_merges(self) -> None:
        with tempfile.TemporaryDirectory() as d:
            rules = Path(d) / "rules.json"
            tuned = {"a": {"start": 7, "end": 8, "note": "hand"}}
            rules.write_text(json.dumps({"regions": tuned}))
            locate_issue.write_region(rules, "a", 1, 2, "n1")
            locate_issue.write_region(rules, "b", 3, 4, "n2")
            data = json.loads(rules.read_text())
        self.assertEqual(data["schema"], 1)
        self.assertEqual(data["regions"], tuned)
        self.assertEqual(data["located"]["a"], {"start": 1, "end": 2, "note": "n1"})
        self.assertEqual(data["located"]["b"]["end"], 4)


if __name__ == "__main__":
    unittest.main()
