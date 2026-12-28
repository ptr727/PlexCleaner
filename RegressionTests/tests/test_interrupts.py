"""Tests that each tool dies by the signal it is sent, and the atomic write leaves no stray file."""

import json
import shutil
import signal
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path
from types import FrameType
from typing import Any
from unittest import mock

from script_helpers import PIDFILE_PUBLISH, interrupt, signals, with_stubs, write_stub
from test_help import ROOT, clean_env

sys.path.insert(0, str(Path(__file__).resolve().parent.parent / "synthetic"))

import interrupts

STUB_SLEEP = "4311"


class AtomicWriteTests(unittest.TestCase):
    def test_rewrite_leaves_only_the_target(self) -> None:
        with tempfile.TemporaryDirectory() as d:
            target = Path(d) / "catalog.json"
            interrupts.atomic_write_text(target, "one")
            interrupts.atomic_write_text(target, "two")
            self.assertEqual(target.read_text(), "two")
            self.assertEqual([p.name for p in Path(d).iterdir()], ["catalog.json"])

    def test_failed_rename_keeps_the_old_content_and_leaves_no_temp(self) -> None:
        with tempfile.TemporaryDirectory() as d:
            target = Path(d) / "catalog.json"
            target.write_text("old")
            with (
                mock.patch("os.replace", side_effect=OSError("denied")),
                self.assertRaises(OSError),
            ):
                interrupts.atomic_write_text(target, "new")
            self.assertEqual(target.read_text(), "old")
            self.assertEqual([p.name for p in Path(d).iterdir()], ["catalog.json"])

    def test_interrupt_mid_write_keeps_the_old_content_and_leaves_no_temp(self) -> None:
        with tempfile.TemporaryDirectory() as d:
            target = Path(d) / "catalog.json"
            target.write_text("old")
            with (
                mock.patch("os.replace", side_effect=KeyboardInterrupt),
                self.assertRaises(KeyboardInterrupt),
            ):
                interrupts.atomic_write_text(target, "new")
            self.assertEqual(target.read_text(), "old")
            self.assertEqual([p.name for p in Path(d).iterdir()], ["catalog.json"])

    @unittest.skipIf(sys.platform == "win32", "needs POSIX symlinks")
    def test_write_through_a_symlink_keeps_the_link(self) -> None:
        with tempfile.TemporaryDirectory() as d:
            real = Path(d) / "real.json"
            real.write_text("old")
            link = Path(d) / "catalog.json"
            link.symlink_to(real)
            interrupts.atomic_write_text(link, "new")
            self.assertTrue(link.is_symlink())
            self.assertEqual(real.read_text(), "new")

    def test_reserved_sibling_is_unique_and_keeps_the_extension(self) -> None:
        with tempfile.TemporaryDirectory() as d:
            out = Path(d) / "out.mkv"
            first = interrupts.reserve_sibling(out, "partial")
            second = interrupts.reserve_sibling(out, "partial")
            self.assertNotEqual(first, second)
            self.assertEqual((first.suffix, first.parent), (".mkv", out.parent))
            if sys.platform != "win32":
                self.assertEqual(first.stat().st_mode & 0o777, interrupts._new_file_mode())

    @unittest.skipIf(sys.platform == "win32", "needs POSIX file modes")
    def test_rewrite_keeps_the_target_mode(self) -> None:
        with tempfile.TemporaryDirectory() as d:
            target = Path(d) / "catalog.json"
            target.write_text("old")
            target.chmod(0o640)
            interrupts.atomic_write_text(target, "new")
            self.assertEqual(target.stat().st_mode & 0o777, 0o640)


class ChildStartTests(unittest.TestCase):
    def setUp(self) -> None:
        for name in ("_received", "_held"):
            patch: Any = mock.patch.object(interrupts, name, [])
            patch.start()
            self.addCleanup(patch.stop)

    def test_signal_while_a_child_starts_stops_that_child(self) -> None:
        real = subprocess.Popen
        started: list[subprocess.Popen[Any]] = []

        def start(*args: Any, **kwargs: Any) -> subprocess.Popen[Any]:
            started.append(real(*args, **kwargs))
            interrupts._on_signal(signal.SIGTERM, None)
            return started[0]

        entered = False
        with (
            mock.patch.object(interrupts.subprocess, "Popen", side_effect=start),
            self.assertRaises(KeyboardInterrupt),
            interrupts.started_child([sys.executable, "-c", "import time; time.sleep(60)"]),
        ):
            entered = True
        self.addCleanup(started[0].kill)
        self.assertFalse(entered)
        self.assertIsNotNone(started[0].poll())
        self.assertEqual(interrupts._received, [signal.SIGTERM])

    def test_signal_while_a_child_fails_to_start_still_interrupts(self) -> None:
        def start(*_args: Any, **_kwargs: Any) -> None:
            interrupts._on_signal(signal.SIGTERM, None)
            raise FileNotFoundError("tool")

        with (
            mock.patch.object(interrupts.subprocess, "Popen", side_effect=start),
            self.assertRaises(KeyboardInterrupt),
        ):
            interrupts.run_child(["tool"])
        with self.assertRaises(KeyboardInterrupt):
            interrupts._received.clear()
            interrupts._on_signal(signal.SIGTERM, None)

    def test_signal_inside_the_handler_keeps_the_first_signal(self) -> None:
        def nested(frame: FrameType, event: str, _arg: object) -> None:
            if event == "call" and frame.f_code is interrupts._on_signal.__code__:
                sys.setprofile(None)
                interrupts._on_signal(signal.SIGTERM, frame)

        previous = sys.getprofile()
        self.addCleanup(sys.setprofile, previous)
        sys.setprofile(nested)
        with self.assertRaises(KeyboardInterrupt):
            interrupts._on_signal(signal.SIGINT, None)
        self.assertEqual(interrupts._received, [signal.SIGINT])


@unittest.skipIf(sys.platform == "win32", "Windows cannot deliver SIGINT or SIGTERM to a script")
class ToolSignalTests(unittest.TestCase):
    def setUp(self) -> None:
        self._dir = tempfile.TemporaryDirectory()
        self.dir = Path(self._dir.name)
        self.stubs = self.dir / "bin"
        self.stubs.mkdir()
        self.tmp = self.dir / "tmp"
        self.tmp.mkdir()
        self.addCleanup(self._dir.cleanup)

    def write_stub(self, name: str, create_last_argument: bool = False) -> None:
        create = 'touch "${@: -1}"\n' if create_last_argument else ""
        write_stub(
            self.stubs,
            name,
            create
            + f"sleep {STUB_SLEEP} </dev/null >/dev/null 2>&1 &\n"
            + "Sleeper=$!\n"
            + 'trap \'echo TERM > "$STUB_MARKER"; kill "$Sleeper"; exit 0\' TERM\n'
            + PIDFILE_PUBLISH
            + 'wait "$Sleeper"\n',
        )

    def env(self) -> dict[str, str]:
        return with_stubs(clean_env(), self.stubs) | {"TMPDIR": str(self.tmp)}

    def check(
        self, args: list[str], env: dict[str, str], tool: str, expect_term: bool = False
    ) -> None:
        for sig in signals():
            with self.subTest(tool=tool, signal=sig.name):
                pidfile = self.dir / f"{tool}.{sig.name}.pid"
                marker = self.dir / f"{tool}.{sig.name}.marker"
                case_env = env | {"STUB_PIDFILE": str(pidfile), "STUB_MARKER": str(marker)}
                err = interrupt(self, [sys.executable, *args], case_env, pidfile, sig, grace=5)
                self.assertNotIn("Traceback", err)
                self.assertEqual(err.count(f"{tool}: interrupted by {sig.name}"), 1, err)
                self.assertEqual(list(self.tmp.iterdir()), [])
                if expect_term:
                    self.assertTrue(marker.exists(), "the child was not sent SIGTERM")

    def test_locate_issue(self) -> None:
        corpus, rules = self.dir / "corpus", self.dir / "rules.json"
        (corpus / "full").mkdir(parents=True)
        (corpus / "full" / "a.mkv").write_bytes(b"")
        catalog = self.dir / "catalog.json"
        entry = {"file": "a.mkv", "decode_subtypes": ["x"], "state": []}
        catalog.write_text(json.dumps({"files": [entry]}))
        self.write_stub("docker")
        env = self.env() | {"REGRESSION_CORPUS_DIR": str(corpus)}
        args = [str(ROOT / "locate_issue.py"), "--catalog", str(catalog), "--full"]
        self.check([*args, "--write-rules", str(rules)], env, "locate_issue.py", expect_term=True)
        self.assertFalse(rules.exists())
        self.assertEqual(sorted(p.name for p in self.dir.iterdir() if p.suffix == ".tmp"), [])

    def test_reduce_corpus(self) -> None:
        corpus, scratch = self.dir / "corpus", self.dir / "scratch"
        (corpus / "full").mkdir(parents=True)
        (corpus / "full" / "a.mp4").write_bytes(b"")
        scratch.mkdir()
        catalog = self.dir / "catalog.json"
        entry = {"file": "a.mp4", "decode_subtypes": [], "detections": [], "state": []}
        catalog.write_text(json.dumps({"files": [entry]}))
        self.write_stub("ffmpeg")
        write_stub(self.stubs, "ffprobe", "echo '{}'\n")
        env = self.env() | {
            "REGRESSION_CORPUS_DIR": str(corpus),
            "REGRESSION_SCRATCH_DIR": str(scratch),
        }
        args = [
            str(ROOT / "reduce_corpus.py"),
            "--catalog",
            str(catalog),
            "--settings",
            str(self.dir),
        ]
        self.check(args, env, "reduce_corpus.py", expect_term=True)
        self.assertEqual(list(scratch.glob("catalog.json*")), [])

    def test_synthesize(self) -> None:
        out = self.dir / "out.mp4"
        # The stub creates the partial file the build writes, so the signal lands with it on disk.
        self.write_stub("ffmpeg", create_last_argument=True)
        args = [str(ROOT / "synthetic" / "synthesize.py"), "container-mp4", "--out", str(out)]
        self.check(args, self.env(), "synthesize.py", expect_term=True)
        self.assertEqual(sorted(p.name for p in self.dir.iterdir() if "out" in p.name), [])


class SyntheticDirectoryTests(unittest.TestCase):
    def test_synthetic_scripts_run_from_a_copy_of_that_directory_alone(self) -> None:
        with tempfile.TemporaryDirectory() as d:
            copy = Path(d) / "synthetic"
            shutil.copytree(ROOT / "synthetic", copy, ignore=shutil.ignore_patterns("__pycache__"))
            for script in ("synthesize.py", "inject_cc_sei.py"):
                with self.subTest(script=script):
                    proc = subprocess.run(
                        [sys.executable, "-B", script, "--help"],
                        cwd=copy,
                        env=clean_env(),
                        capture_output=True,
                        text=True,
                        check=False,
                        timeout=60,
                    )
                    self.assertEqual(proc.returncode, 0, proc.stderr)
                    self.assertIn("usage:", proc.stdout)


if __name__ == "__main__":
    unittest.main()
