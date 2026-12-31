"""Tests for the pure parsing and classification helpers in corpus_common."""

import json
import os
import re
import subprocess
import tempfile
import unittest
from pathlib import Path
from unittest import mock

import corpus_common as cc


class HelperTests(unittest.TestCase):
    def test_stem_of(self) -> None:
        self.assertEqual(cc.stem_of("/a/b/Movie [x].mkv"), "Movie [x]")

    def test_hms(self) -> None:
        self.assertEqual(cc.hms(0), "00:00:00")
        self.assertEqual(cc.hms(59.9), "00:00:59")
        self.assertEqual(cc.hms(3661), "01:01:01")

    def test_is_filepath_quote(self) -> None:
        self.assertTrue(cc.is_filepath_quote("/x/y/file.MKV"))
        self.assertTrue(cc.is_filepath_quote("/x/y/file.tmp"))
        self.assertTrue(cc.is_filepath_quote("name.tmp12"))
        self.assertFalse(cc.is_filepath_quote("/x/y/file.txt"))
        self.assertFalse(cc.is_filepath_quote("plain error text"))


class ExtractErrorsTests(unittest.TestCase):
    def test_empty(self) -> None:
        self.assertEqual(cc.extract_errors(""), set())
        self.assertEqual(cc.extract_errors(None), set())

    def test_new_format_drops_path_and_splits(self) -> None:
        after = ': "err one | err two" : "/media/dir/file.mkv"'
        self.assertEqual(cc.extract_errors(after), {"err one", "err two"})

    def test_old_format_unquoted(self) -> None:
        self.assertEqual(cc.extract_errors("plain failure : /data/x.mkv"), {"plain failure"})

    def test_normalizes_paths_and_addresses(self) -> None:
        after = '"[h264 @ 0x7f12ab] bad in /Test/Media/a.mkv"'
        self.assertEqual(cc.extract_errors(after), {"[h264 @ 0xADDR] bad in <MEDIA>/a.mkv"})

    def test_benign_noise_dropped(self) -> None:
        self.assertEqual(cc.extract_errors('"Cannot load libcuda.so | real"'), {"real"})

    def test_progress_line_dropped(self) -> None:
        after = '"real | frame=  318 fps= 76 q=-0.0 Lsize=N/A time=00:00:10.77 speed=2.56x"'
        self.assertEqual(cc.extract_errors(after), {"real"})

    def test_rate_summary_dropped(self) -> None:
        after = '"[dec:aac @ 0x2] Decode error rate 0.71 exceeds maximum 0.67 | real"'
        self.assertEqual(cc.extract_errors(after), {"real"})

    def test_task_exit_line_dropped_and_its_error_kept(self) -> None:
        after = (
            '"[h264 @ 0x1] error while decoding MB 4 7'
            " | [vist#0:0/h264 @ 0x2] [dec:h264 @ 0x3] Task finished with error code: -1094995529"
            ' (Invalid data found when processing input)"'
        )
        self.assertEqual(cc.extract_errors(after), {"[h264 @ 0xADDR] error while decoding MB 4 7"})

    def test_error_naming_progress_fields_kept(self) -> None:
        after = '"[h264 @ 0x1] bad slice frame=12 speed=3"'
        self.assertEqual(cc.extract_errors(after), {"[h264 @ 0xADDR] bad slice frame=12 speed=3"})


class ErrorShapeTests(unittest.TestCase):
    def test_strips_context_and_numbers(self) -> None:
        raw = "[vist#0:0/h264 @ 0xADDR] error at MB 12 14, stream 3"
        self.assertEqual(cc.error_shape(raw), "[h264] error at MB N N, stream N")

    def test_collapses_corpus_subdir(self) -> None:
        self.assertEqual(cc.error_shape("<MEDIA>/full/a.mkv"), cc.error_shape("<MEDIA>/a.mkv"))

    def test_same_shape_across_sites(self) -> None:
        a = cc.error_shape("[h264 @ 0xADDR] mmco 5 at 100")
        b = cc.error_shape("[h264 @ 0xADDR] mmco 9 at 2048")
        self.assertEqual(a, b)


class ClassifyTests(unittest.TestCase):
    def test_classify_signature(self) -> None:
        errors = {"Non monotonically increasing DTS in stream", "Missing reference picture", "x"}
        self.assertEqual(
            cc.classify_signature(errors), {"DTS-NonMonotonic", "Decode-H264-RefPicture"}
        )

    def test_classify_signature_ac3(self) -> None:
        errors = {
            "[ac3 @ 0xADDR] expacc 125 is out-of-range",
            "[ac3 @ 0xADDR] error decoding the audio block",
            "[aist#0:1/ac3 @ 0xADDR] [dec:ac3 @ 0xADDR] corrupt decoded frame",
        }
        self.assertEqual(cc.classify_signature(errors), {"Decode-AC3"})

    def test_classify_signature_none(self) -> None:
        self.assertEqual(cc.classify_signature({"unrelated"}), set())

    def test_buckets_for(self) -> None:
        got = cc.buckets_for(
            ["ReEncoded", "Unknown"], ["Interlaced video detected", "Tags"], {"Decode-AAC"}, True
        )
        self.assertEqual(got, {"ReEncode", "Interlaced", "Tags", "Decode-AAC", "Error"})

    def test_buckets_for_empty(self) -> None:
        self.assertEqual(cc.buckets_for([], [], set(), False), set())


class ParseLogTests(unittest.TestCase):
    def test_missing_file(self) -> None:
        self.assertEqual(cc.parse_log("/nonexistent-dir-for-test/none.log"), {})

    def test_parse(self) -> None:
        lines = [
            '10:00:00 [INF] <1> ProcessFiles : Before : "/media/Show A.mkv"',
            "10:00:01 [INF] <1> Interlaced video detected",
            '10:00:02 [INF] <1> MkvMerge : Video : Format: "HEVC" : Interlaced: True',
            '10:00:02 [INF] <1> MkvMerge : Video : Format: "HEVC" : Interlaced: True',
            (
                "2026-01-02 10:00:03.123 -07:00 [ERR] <1> Failed execution of FfMpeg : Verify : "
                'ExitCode: 183 : "bad thing | other" : "/media/Show A.mkv"'
            ),
            '10:00:04 [INF] <2> ProcessFiles : Skipping non-MKV file : "/media/B.avi"',
            "10:00:05 [ERR] <2> Failed execution of FfMpeg : ExitCode: 1",
            "not a log line",
        ]
        with tempfile.TemporaryDirectory() as d:
            log = Path(d) / "run.log"
            log.write_text("\n".join(lines), encoding="utf-8")
            result = cc.parse_log(log)
        a = result["Show A"]
        self.assertEqual(a["detections"], {"Interlaced video"})
        self.assertEqual(a["tracks"], [{"type": "Video", "format": "HEVC", "interlaced": True}])
        self.assertEqual(a["errors"], {"bad thing", "other"})
        self.assertEqual(result["B"]["errors"], {"<silent-nonzero-exit>"})
        self.assertIsNone(a["idet"])

    def test_parse_attributes_named_lines_across_threads(self) -> None:
        lines = [
            '10:00:00 [INF] <1> ProcessFiles : Before : "/media/A.mkv"',
            '10:00:01 [INF] <2> ProcessFiles : Before : "/media/B.mkv"',
            '10:00:02 [DBG] <9> MkvMerge : Video : Format: "AVC", Interlaced: False : "/media/A.mkv"',
            (
                "10:00:03 [ERR] <9> Failed execution of FfMpeg : Verify : "
                'ExitCode: 1 : "bad thing" : "/media/A.mkv"'
            ),
        ]
        with tempfile.TemporaryDirectory() as d:
            log = Path(d) / "run.log"
            log.write_text("\n".join(lines), encoding="utf-8")
            result = cc.parse_log(log)
        a = result["A"]
        self.assertEqual(a["tracks"], [{"type": "Video", "format": "AVC", "interlaced": False}])
        self.assertEqual(a["errors"], {"bad thing"})
        self.assertNotIn("B", result)

    def test_parse_reads_rolled_segments_as_one_log(self) -> None:
        with tempfile.TemporaryDirectory() as d:
            run = Path(d)
            (run / "PlexCleaner_process.log").write_text(
                '10:00:00 [INF] <1> ProcessFiles : Before : "/media/A.mkv"\n', encoding="utf-8"
            )
            (run / "PlexCleaner_process_001.log").write_text(
                '10:00:01 [ERR] <1> Failed execution of FfMpeg : Verify : ExitCode: 183 : "bad thing"\n',
                encoding="utf-8",
            )
            result = cc.parse_log(*cc.log_segments(run))
        self.assertEqual(result["A"]["errors"], {"bad thing"})

    def test_parse_idet_counts(self) -> None:
        counts = (
            "Interlace scan counts : Interlaced: False, "
            "Multi: TFF: 47, BFF: 42, Progressive: 7, Undetermined: 0, "
            "Single: TFF: 40, BFF: 38, Progressive: 15, Undetermined: 3, "
            "Repeated: Neither: 96, Top: 0, Bottom: 0"
        )
        lines = [
            '10:00:00 [INF] <1> ProcessFiles : Before : "/media/A.mkv"',
            f'10:00:01 [INF] <2> {counts} : "/media/B.mkv"',
            f"10:00:02 [INF] <1> {counts.replace('False', 'True')}",
        ]
        with tempfile.TemporaryDirectory() as d:
            log = Path(d) / "run.log"
            log.write_text("\n".join(lines), encoding="utf-8")
            result = cc.parse_log(log)
        self.assertEqual(
            result["B"]["idet"],
            {
                "interlaced": False,
                "multi": {"tff": 47, "bff": 42, "progressive": 7, "undetermined": 0},
                "single": {"tff": 40, "bff": 38, "progressive": 15, "undetermined": 3},
                "repeated": {"neither": 96, "top": 0, "bottom": 0},
            },
        )
        idet = result["A"]["idet"]
        assert idet is not None
        self.assertTrue(idet["interlaced"])
        self.assertEqual(result["A"]["detections"], set())

    def test_parse_idet_counts_from_application_template(self) -> None:
        source = Path(__file__).resolve().parents[2] / "PlexCleaner" / "ProcessFile.cs"
        template = re.search(r'"(Interlace scan counts : [^"]*)"', source.read_text())
        assert template is not None
        expected: dict[str, dict[str, int]] = {}

        def fill(m: re.Match[str]) -> str:
            name = m.group(1)
            if name == "Interlaced":
                return "True"
            if name == "FileName":
                return '"/media/T.mkv"'
            parts = re.fullmatch(r"(Multi|Single|Repeated)(\w+)", name)
            assert parts is not None, name
            group, count = parts.groups()
            value = sum(len(v) for v in expected.values()) + 1
            expected.setdefault(group.lower(), {})[count.lower()] = value
            return str(value)

        line = re.sub(r"\{(\w+)\}", fill, template.group(1))
        with tempfile.TemporaryDirectory() as d:
            log = Path(d) / "run.log"
            log.write_text(f"10:00:00 [INF] <1> {line}", encoding="utf-8")
            result = cc.parse_log(log)
        self.assertEqual(result["T"]["idet"], {"interlaced": True, **expected})


class FindRunTests(unittest.TestCase):
    def test_explicit_absolute_and_relative(self) -> None:
        with tempfile.TemporaryDirectory() as d:
            root = Path(d)
            self._run(root, "1.0.0-ga", 1000, {"Channel": "develop"})
            self.assertEqual(cc.find_run(str(root / "1.0.0-ga")), root / "1.0.0-ga")
            with mock.patch.dict(os.environ, {"REGRESSION_HOST_CONFIG": str(root)}):
                self.assertEqual(cc.find_run("1.0.0-ga"), root / "1.0.0-ga")

    def test_explicit_missing_dir_exits(self) -> None:
        with tempfile.TemporaryDirectory() as d:
            root = Path(d)
            with (
                mock.patch.dict(os.environ, {"REGRESSION_HOST_CONFIG": str(root)}),
                self.assertRaises(SystemExit) as cm,
            ):
                cc.find_run("0.0.0-gmissing")
        self.assertIn(
            str(root / "0.0.0-gmissing" / "PlexCleaner_process.log"), str(cm.exception.code)
        )

    def test_explicit_dir_without_log_exits(self) -> None:
        with tempfile.TemporaryDirectory() as d:
            run = Path(d) / "1.0.0-ga"
            run.mkdir()
            with self.assertRaises(SystemExit) as cm:
                cc.find_run(str(run))
        self.assertIn("no process log", str(cm.exception.code))

    @staticmethod
    def _run(root: Path, name: str, mtime: int, info: dict[str, str]) -> None:
        d = root / name
        d.mkdir()
        (d / "buildinfo.json").write_text(json.dumps(info))
        log = d / "PlexCleaner_process.log"
        log.write_text("")
        os.utime(log, (mtime, mtime))

    def test_newer_reduced_run_is_not_the_full_default(self) -> None:
        with tempfile.TemporaryDirectory() as d:
            root = Path(d)
            self._run(root, "0.9.0-gz", 500, {"Channel": "develop", "Corpus": "full"})
            self._run(root, "1.0.0-ga", 1000, {"Channel": "develop", "Corpus": "full"})
            self._run(root, "1.0.1-gb-reduced", 2000, {"Channel": "develop", "Corpus": "reduced"})
            with mock.patch.dict(os.environ, {"REGRESSION_HOST_CONFIG": str(root)}):
                self.assertEqual(cc.find_run(None), root / "1.0.0-ga")
                self.assertEqual(cc.find_run(None, corpus="reduced"), root / "1.0.1-gb-reduced")

    def test_newer_run_on_another_channel_is_skipped(self) -> None:
        with tempfile.TemporaryDirectory() as d:
            root = Path(d)
            self._run(root, "1.0.0-ga", 1000, {"Channel": "develop", "Corpus": "full"})
            self._run(root, "1.0.1-gb", 2000, {"Channel": "latest", "Corpus": "full"})
            with mock.patch.dict(os.environ, {"REGRESSION_HOST_CONFIG": str(root)}):
                self.assertEqual(cc.find_run(None), root / "1.0.0-ga")
                self.assertEqual(cc.find_run(None, channel="latest"), root / "1.0.1-gb")

    def test_run_without_corpus_field_is_full(self) -> None:
        with tempfile.TemporaryDirectory() as d:
            root = Path(d)
            self._run(root, "1.0.0-ga", 1000, {"Channel": "develop"})
            self._run(root, "1.0.1-gb-reduced", 2000, {"Channel": "develop", "Corpus": "reduced"})
            with mock.patch.dict(os.environ, {"REGRESSION_HOST_CONFIG": str(root)}):
                self.assertEqual(cc.find_run(None), root / "1.0.0-ga")

    def test_no_matching_run_exits(self) -> None:
        with tempfile.TemporaryDirectory() as d:
            root = Path(d)
            self._run(root, "1.0.1-gb-reduced", 2000, {"Channel": "develop", "Corpus": "reduced"})
            with (
                mock.patch.dict(os.environ, {"REGRESSION_HOST_CONFIG": str(root)}),
                self.assertRaises(SystemExit) as cm,
            ):
                cc.find_run(None)
        self.assertIn("no develop full-corpus run", str(cm.exception.code))


class EnvPathTests(unittest.TestCase):
    def test_set_variable_is_the_path(self) -> None:
        with mock.patch.dict(os.environ, {"REGRESSION_CORPUS_DIR": "/corpus"}):
            self.assertEqual(cc.src_dir(), Path("/corpus/full"))

    def test_unset_variable_exits_naming_it(self) -> None:
        for name, getter in (
            ("REGRESSION_HOST_CONFIG", cc.reg_dir),
            ("REGRESSION_CORPUS_DIR", cc.corpus_dir),
            ("REGRESSION_SCRATCH_DIR", cc.scratch_dir),
        ):
            env = {k: v for k, v in os.environ.items() if k != name}
            with mock.patch.dict(os.environ, env, clear=True), self.assertRaises(SystemExit) as cm:
                getter()
            self.assertIn(name, str(cm.exception.code))

    def test_empty_variable_exits(self) -> None:
        with (
            mock.patch.dict(os.environ, {"REGRESSION_HOST_CONFIG": ""}),
            self.assertRaises(SystemExit),
        ):
            cc.reg_dir()


class HeadClipTests(unittest.TestCase):
    def test_mkvmerge_command_and_numbered_rename(self) -> None:
        calls: list[list[str]] = []
        with tempfile.TemporaryDirectory() as d:
            src = Path(d) / "in.mkv"
            out = Path(d) / "out.mkv"

            def fake_run(cmd: list[str]) -> None:
                calls.append(cmd)
                out.with_name("out-001.mkv").write_bytes(b"data")

            self.assertTrue(cc.make_head_clip(src, out, 90, run=fake_run))
            self.assertTrue(out.exists())
        self.assertEqual(calls[0][0], "mkvmerge")
        self.assertIn("parts:00:00:00-00:01:30", calls[0])

    def test_ffmpeg_flags_and_stale_cleanup(self) -> None:
        calls: list[list[str]] = []
        with tempfile.TemporaryDirectory() as d:
            src = Path(d) / "in.mp4"
            out = Path(d) / "clip [1].mkv"
            stale = Path(d) / "clip [1].old"
            stale.write_bytes(b"x")

            def fake_run(cmd: list[str]) -> None:
                calls.append(cmd)

            self.assertFalse(cc.make_head_clip(src, out, 5, run=fake_run))
            self.assertFalse(stale.exists())
            cc.make_head_clip(src, out, 5, run=fake_run, cutter="ffmpeg-tags")
        self.assertIn("-bitexact", calls[0])
        self.assertNotIn("-bitexact", calls[1])


class RestoreSharedUidsTests(unittest.TestCase):
    def restore(self, source: str, clip: str, code: int = 0) -> tuple[bool, list[list[str]]]:
        """Each track is its type and UID, as in "video:7", with no UID where the number is 0."""
        edits: list[list[str]] = []
        files = {"src.mkv": source, "clip.mkv": clip}

        def fake_run(cmd: list[str], **_: object) -> subprocess.CompletedProcess[str]:
            if cmd[0] == "mkvpropedit":
                edits.append(cmd[2:])
                return subprocess.CompletedProcess(cmd, code, "")
            tracks = []
            for track in files[Path(cmd[-1]).name].split():
                kind, uid = track.split(":")
                properties = {"uid": int(uid)} if int(uid) else {}
                tracks.append({"type": kind, "properties": properties})
            return subprocess.CompletedProcess(cmd, 0, json.dumps({"tracks": tracks}))

        with mock.patch.object(cc, "run_child", fake_run):
            return cc.restore_shared_uids(Path("src.mkv"), Path("clip.mkv")), edits

    def edits(self, *uids: int) -> list[str]:
        """The edit of each track in order, skipping a track whose UID is 0."""
        edits: list[str] = []
        for number, uid in enumerate(uids, start=1):
            if uid:
                edits += ["--edit", f"track:{number}", "--set", f"track-uid={uid}"]
        return edits

    def test_sets_every_uid_of_a_source_that_shares_one(self) -> None:
        result = self.restore("video:9 audio:1 audio:1", "video:1 audio:2 audio:3")
        self.assertEqual(result, (True, [self.edits(9, 1, 1)]))
        result = self.restore("video:7 audio:0 audio:7", "video:1 audio:2 audio:3")
        self.assertEqual(result, (True, [self.edits(7, 0, 7)]))

    def test_matches_tracks_a_cut_has_reordered(self) -> None:
        result = self.restore("audio:7 video:8 audio:7", "video:1 audio:2 audio:3")
        self.assertEqual(result, (True, [self.edits(8, 7, 7)]))

    def test_leaves_unique_and_missing_uids(self) -> None:
        self.assertEqual(self.restore("video:7 audio:8", "video:1 audio:2"), (True, []))
        self.assertEqual(self.restore("video:0 audio:0", "video:1 audio:2"), (True, []))

    def test_fails_when_the_tracks_differ_or_the_edit_fails(self) -> None:
        self.assertEqual(self.restore("video:7 audio:7", "video:1"), (False, []))
        self.assertFalse(self.restore("video:7 audio:7", "video:1 audio:2", code=2)[0])


if __name__ == "__main__":
    unittest.main()
