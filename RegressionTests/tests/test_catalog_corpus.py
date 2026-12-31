"""Tests for the catalog that catalog_corpus derives from a results run."""

import json
import tempfile
import unittest
from pathlib import Path

import catalog_corpus


def build_catalog(tools: list[dict[str, str]]) -> catalog_corpus.Catalog:
    empty: dict[str, list[str]] = {"Files": []}
    results = {
        "Versions": {"Tools": tools},
        "Results": {"Results": [], "Errors": empty, "VerifyFailed": empty},
    }
    with tempfile.TemporaryDirectory() as temp:
        run = Path(temp)
        (run / "Results_process.json").write_text(json.dumps(results))
        (run / "PlexCleaner_process.log").write_text("")
        return catalog_corpus.build(run)


class ToolVersionTests(unittest.TestCase):
    def test_each_tool_keeps_its_own_version(self) -> None:
        catalog = build_catalog(
            [{"Tool": "FfMpeg", "Version": "8.0"}, {"Tool": "HandBrake", "Version": "1.9"}]
        )

        self.assertEqual(catalog["tools"], {"FfMpeg": "8.0", "HandBrake": "1.9"})

    def test_a_tool_listed_twice_is_refused(self) -> None:
        tools = [{"Tool": "FfMpeg", "Version": "8.0"}, {"Tool": "FfMpeg", "Version": "7.1"}]

        with self.assertRaisesRegex(SystemExit, "FfMpeg more than once"):
            build_catalog(tools)


if __name__ == "__main__":
    unittest.main()
