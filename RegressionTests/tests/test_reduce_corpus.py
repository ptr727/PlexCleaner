"""Tests for the helpers in reduce_corpus."""

import io
import json
import os
import subprocess
import tempfile
import unittest
from pathlib import Path
from typing import Any
from unittest import mock

import reduce_corpus


class ReduceCorpusTests(unittest.TestCase):
    def test_human(self) -> None:
        self.assertEqual(reduce_corpus.human(512), "512B")
        self.assertEqual(reduce_corpus.human(2048), "2K")
        self.assertEqual(reduce_corpus.human(5 * 1024**3), "5G")
        self.assertEqual(reduce_corpus.human(3 * 1024**5), "3P")

    def test_load_regions(self) -> None:
        with tempfile.TemporaryDirectory() as d:
            rules = Path(d) / "rules.json"
            self.assertEqual(reduce_corpus.load_regions(rules), {})
            rules.write_text(json.dumps({"regions": {"a": {"start": "5", "end": 9}}}))
            self.assertEqual(reduce_corpus.load_regions(rules), {"a": (5, 9)})
            located = {"a": {"start": 1, "end": 2}, "b": {"start": 3, "end": 4}}
            tuned = {"a": {"start": 5, "end": 9}}
            rules.write_text(json.dumps({"regions": tuned, "located": located}))
            self.assertEqual(reduce_corpus.load_regions(rules), {"a": (5, 9), "b": (3, 4)})

    def test_load_accept_validates(self) -> None:
        raw = {
            "accept": {
                "_comment": {},
                "good": {"state_missing": ["x"]},
                "bad": {"state_missing": "x"},
                "worse": "text",
            }
        }
        with tempfile.TemporaryDirectory() as d:
            rules = Path(d) / "rules.json"
            self.assertEqual(reduce_corpus.load_accept(rules), {})
            rules.write_text(json.dumps(raw))
            self.assertEqual(reduce_corpus.load_accept(rules), {"good": {"state_missing": ["x"]}})
            rules.write_text(json.dumps({"accept": []}))
            self.assertEqual(reduce_corpus.load_accept(rules), {})

    def test_stage_settings_copies_writable(self) -> None:
        with tempfile.TemporaryDirectory() as d:
            settings_dir, workdir = Path(d) / "settings", Path(d) / "work"
            settings_dir.mkdir()
            source = settings_dir / reduce_corpus.SETTINGS_NAME
            source.write_text(json.dumps({"SchemaVersion": 4}))
            source.chmod(0o444)
            config = reduce_corpus.stage_settings(settings_dir, workdir)
            staged = config / reduce_corpus.SETTINGS_NAME
            self.assertEqual(config, workdir / "config")
            self.assertTrue(os.access(staged, os.W_OK))
            staged.write_text(json.dumps({"SchemaVersion": 5}))
            self.assertEqual(json.loads(source.read_text()), {"SchemaVersion": 4})
            reduce_corpus.stage_settings(settings_dir, workdir)
            self.assertEqual(json.loads(staged.read_text()), {"SchemaVersion": 4})

    def test_mp4_track_names(self) -> None:
        probe = {
            "streams": [
                {"index": 0, "tags": {"name": "Commentary"}},
                {"index": 1, "tags": {"handler_name": "SoundHandler"}},
                {"index": 2},
                {"index": 3, "tags": {"name": "Signs"}},
            ]
        }
        src = Path("/corpus/a b [x].mkv")
        done = subprocess.CompletedProcess([], 0, json.dumps(probe))
        with mock.patch.object(reduce_corpus, "run_child", return_value=done) as fake:
            self.assertEqual(reduce_corpus.mp4_track_names(src), {0: "Commentary", 3: "Signs"})
        args = fake.call_args.args[0]
        self.assertIn("/corpus:/source:ro", args)
        self.assertEqual(args[-1], "/source/a b [x].mkv")
        self.assertIn(reduce_corpus.IMAGE, args)

    def test_mp4_track_names_failed(self) -> None:
        done = subprocess.CompletedProcess([], 1, "")
        with (
            mock.patch.object(reduce_corpus, "run_child", return_value=done),
            mock.patch("sys.stderr"),
        ):
            self.assertEqual(reduce_corpus.mp4_track_names(Path("/corpus/a.mkv")), {})

    def test_make_artificial_container_sets_titles(self) -> None:
        with tempfile.TemporaryDirectory() as d:
            out = Path(d) / "a.mkv"

            def run(args: list[str], **_: object) -> subprocess.CompletedProcess[str]:
                out.write_bytes(b"clip")
                return subprocess.CompletedProcess(args, 0, "")

            with (
                mock.patch.object(reduce_corpus, "mp4_track_names", return_value={2: "Signs"}),
                mock.patch.object(reduce_corpus, "run_child", side_effect=run) as fake,
            ):
                self.assertTrue(reduce_corpus.make_artificial_container(Path("/a.mkv"), out, 60))
            args = fake.call_args.args[0]
            title = args.index("-metadata:s:2")
            self.assertEqual(args[title + 1], "title=Signs")
            self.assertLess(title, args.index("-f"))

    def test_process_clip_mounts_staged_settings_writable(self) -> None:
        with tempfile.TemporaryDirectory() as d:
            settings_dir, workdir = Path(d) / "settings", Path(d) / "work"
            settings_dir.mkdir()
            (settings_dir / reduce_corpus.SETTINGS_NAME).write_text("{}")
            results = {"Results": {"Results": [{"OriginalFileName": "/media/a.mkv"}]}}

            def run(args: list[str], **_: object) -> subprocess.CompletedProcess[str]:
                (workdir / "out" / "clip_results.json").write_text(json.dumps(results))
                return subprocess.CompletedProcess(args, 0, "")

            with (
                mock.patch.object(reduce_corpus.os, "getuid", return_value=1000, create=True),
                mock.patch.object(reduce_corpus.os, "getgid", return_value=100, create=True),
                mock.patch.object(reduce_corpus, "run_child", side_effect=run) as fake,
            ):
                _, states = reduce_corpus.process_clip(workdir, settings_dir)
            args = fake.call_args.args[0]
            options = args[: args.index(reduce_corpus.IMAGE)]
            volumes = [options[i + 1] for i, arg in enumerate(options) if arg == "--volume"]
            self.assertIn(f"{workdir / 'config'}:/config:rw", volumes)
            self.assertEqual(options[options.index("--user") + 1], "1000:100")
            self.assertIn(f"--settingsfile=/config/{reduce_corpus.SETTINGS_NAME}", args)
            self.assertTrue((workdir / "config" / reduce_corpus.SETTINGS_NAME).is_file())
            self.assertEqual(states, {"a": set()})

    def test_invalid_utf8_subtitles(self) -> None:
        codecs = ["subrip", "hdmv_pgs_subtitle", "ass"]
        probe = json.dumps({"streams": [{"codec_name": c} for c in codecs]}).encode()
        data = {"0:s:0": "caf\u00e9".encode(), "0:s:2": b"bad \x92 line"}

        def run(args: list[str], **_: object) -> subprocess.CompletedProcess[bytes]:
            out = probe if args[0] == "ffprobe" else data[args[args.index("-map") + 1]]
            return subprocess.CompletedProcess(args, 0, out)

        with mock.patch.object(reduce_corpus, "run_child", side_effect=run) as fake:
            self.assertEqual(reduce_corpus.invalid_utf8_subtitles(Path("/a.mkv")), {2})
        self.assertEqual(fake.call_count, 3)
        self.assertNotIn("-ss", fake.call_args.args[0])

    def test_invalid_utf8_subtitles_window(self) -> None:
        probe = json.dumps({"streams": [{"codec_name": "subrip"}]}).encode()

        def run(args: list[str], **_: object) -> subprocess.CompletedProcess[bytes]:
            return subprocess.CompletedProcess(args, 0, probe if args[0] == "ffprobe" else b"")

        for window, before, after in (
            ((0, 60), ["-ss", "0"], ["-ss", "0", "-t", "60"]),
            ((100, 170), ["-ss", "70"], ["-ss", "30", "-t", "70"]),
        ):
            with mock.patch.object(reduce_corpus, "run_child", side_effect=run) as fake:
                self.assertEqual(
                    reduce_corpus.invalid_utf8_subtitles(Path("/a.mkv"), window), set()
                )
            args = fake.call_args.args[0]
            source, mapped = args.index("-i"), args.index("-map")
            self.assertEqual(args[source - 2 : source], before)
            self.assertEqual(args[source + 2 : mapped], after)

    def test_invalid_utf8_subtitles_unreadable(self) -> None:
        probe = json.dumps({"streams": [{"codec_name": "subrip"}]}).encode()
        for failing in ("ffprobe", "ffmpeg"):

            def run(
                args: list[str], failing: str = failing, **_: object
            ) -> subprocess.CompletedProcess[bytes]:
                return subprocess.CompletedProcess(args, int(args[0] == failing), probe)

            with mock.patch.object(reduce_corpus, "run_child", side_effect=run):
                self.assertIsNone(reduce_corpus.invalid_utf8_subtitles(Path("/a.mkv")))


class SubtitleGateTests(unittest.TestCase):
    def reduce(
        self,
        source: set[int] | None,
        keeps: tuple[str, ...],
        region: bool = False,
        fails: tuple[str, ...] = (),
    ) -> tuple[list[str], dict]:
        """Reduce one fake source, and return the cutters tried and its catalog entry."""
        tried: list[str] = []

        def cut(out: Path, cutter: str) -> bool:
            tried.append(cutter)
            out.write_bytes(cutter.encode())
            return cutter not in fails

        def read(path: Path, window: object = None) -> set[int] | None:
            if window:
                return source
            return set(source or ()) if path.read_text() in keeps else set()

        with tempfile.TemporaryDirectory() as d:
            root = Path(d)
            (root / "a.mkv").write_bytes(b"x" * 1000)
            entry = {"file": "a.mkv", "state": [], "detections": [], "decode_subtypes": []}
            catalog = root / "catalog.json"
            catalog.write_text(json.dumps({"files": [entry]}))
            if region:
                rules = {"regions": {"a.mkv": {"start": 100, "end": 160}}}
                (root / "reduction-rules.json").write_text(json.dumps(rules))
            out = root / "out"
            argv = ["reduce", "--catalog", str(catalog), "--mode", "generate", "--out", str(out)]
            fakes: dict[str, Any] = {
                "src_dir": lambda: root,
                "scratch_dir": lambda: root / "scratch",
                "reg_dir": lambda: root,
                "make_head_clip": lambda _s, o, _n, cutter: cut(o, cutter),
                "make_clip": lambda _s, o, _n, _r, cutter: cut(o, f"region-{cutter}"),
                "strip_language_ietf": lambda _p: True,
                "set_language_ietf": lambda _p: True,
                "restore_shared_uids": lambda _s, _p: True,
                "make_artificial_container": lambda _s, o, _n: cut(o, "artificial-container"),
                "run_child": lambda *_a, **_k: None,
                "process_clip": lambda _w, _s: ({}, {"a": set()}),
                "invalid_utf8_subtitles": read,
            }
            with (
                mock.patch.multiple(reduce_corpus, **fakes),
                mock.patch.object(reduce_corpus.sys, "argv", argv),
                mock.patch("sys.stdout", new_callable=io.StringIO) as self.output,
                mock.patch("sys.stderr"),
            ):
                reduce_corpus.main()
            return tried, json.loads((out / "catalog.json").read_text())["files"][0]

    def test_valid_subtitles_keep_the_cutter_order(self) -> None:
        tried, entry = self.reduce(set(), ())
        self.assertEqual((tried, entry["method"]), (["mkvmerge"], "mkvmerge"))
        tried, entry = self.reduce(set(), (), region=True)
        self.assertEqual(tried, ["region-mkvmerge"])

    def test_invalid_subtitles_try_ffmpeg_first(self) -> None:
        tried, entry = self.reduce({0}, ("ffmpeg",))
        self.assertEqual((tried, entry["method"]), (["ffmpeg"], "ffmpeg"))
        tried, entry = self.reduce({0}, ("region-ffmpeg",), region=True)
        self.assertEqual((tried, entry["method"]), (["region-ffmpeg"], "region-ffmpeg"))

    def test_clip_that_lost_invalid_bytes_is_rejected(self) -> None:
        for fails in ((), ("artificial-container",)):
            with self.subTest(fails=fails):
                tried, entry = self.reduce({0}, (), fails=fails)
                self.assertIn("mkvmerge", tried)
                self.assertEqual(tried[-1], "artificial-container")
                self.assertEqual(entry["decision"], "kept-full")
                self.assertEqual(entry["lost_invalid_subtitles"], [0])
                self.assertEqual("CLIP FAILED" in self.output.getvalue(), bool(fails))

    def test_unreadable_source_is_kept_whole(self) -> None:
        tried, entry = self.reduce(None, ())
        self.assertEqual((tried, entry["decision"]), ([], "kept-full"))
        self.assertIn("SUBTITLES UNREADABLE", self.output.getvalue())


if __name__ == "__main__":
    unittest.main()
