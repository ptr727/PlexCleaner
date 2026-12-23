"""Tests the exit statuses, the --help text, and the interrupt handling of the shell scripts."""

import json
import tempfile
import unittest
from pathlib import Path

from script_helpers import (
    NEEDS_BASH,
    PIDFILE_STUB,
    STUBBORN_STUB,
    interrupt,
    quicken_sleep,
    run_script,
    signals,
    stubbed_env,
    with_stubs,
    write_stub,
)
from test_help import ROOT, clean_env

REPO = ROOT.parent
SCRIPTS = [
    REPO / "Docker" / "build.sh",
    REPO / "Docker" / "install-debug-tools.sh",
    REPO / "Docker" / "test.sh",
    REPO / "Docker" / "version.sh",
    ROOT / "integration-test.sh",
    ROOT / "regression-test.sh",
]


@NEEDS_BASH
class RefusalTests(unittest.TestCase):
    def test_unknown_argument_exits_64_naming_it(self) -> None:
        for script in SCRIPTS:
            with self.subTest(script=script.name):
                proc = run_script(script, "--bogus", env=clean_env())
                self.assertEqual(proc.returncode, 64, proc.stderr)
                self.assertEqual(proc.stdout, "")
                self.assertIn("--bogus", proc.stderr)

    def test_help_exits_0_and_names_the_statuses(self) -> None:
        for script in SCRIPTS:
            with self.subTest(script=script.name):
                proc = run_script(script, "--help", env=clean_env())
                self.assertEqual(proc.returncode, 0, proc.stderr)
                self.assertIn("64", proc.stdout)

    def test_help_with_an_extra_argument_exits_64(self) -> None:
        for script in SCRIPTS:
            with self.subTest(script=script.name):
                proc = run_script(script, "-h", "extra", env=clean_env())
                self.assertEqual(proc.returncode, 64, proc.stderr)
                self.assertEqual(proc.stdout, "")
                self.assertIn("extra", proc.stderr)

    def test_extra_integration_argument_exits_64_naming_it(self) -> None:
        proc = run_script(
            ROOT / "integration-test.sh", "image:tag", "/some/new/path", "extra", env=clean_env()
        )
        self.assertEqual(proc.returncode, 64, proc.stderr)
        self.assertIn("extra", proc.stderr)

    def test_dash_prefixed_integration_workdir_exits_64_naming_it(self) -> None:
        proc = run_script(ROOT / "integration-test.sh", "image:tag", "-x", env=clean_env())
        self.assertEqual(proc.returncode, 64, proc.stderr)
        self.assertIn("unknown option: -x", proc.stderr)

    def test_existing_integration_workdir_exits_64_before_the_tool_lookup(self) -> None:
        with tempfile.TemporaryDirectory() as d:
            env = clean_env() | {"NUGET_PACKAGES": str(Path(d) / "none")}
            proc = run_script(ROOT / "integration-test.sh", "image:tag", d, env=env)
        self.assertEqual(proc.returncode, 64, proc.stderr)
        self.assertIn("exists", proc.stderr)

    def test_counters_without_a_terminal_names_the_commands_to_use(self) -> None:
        proc = run_script(REPO / "Docker" / "counters.sh", env=clean_env())
        self.assertEqual(proc.returncode, 1, proc.stderr)
        self.assertEqual(proc.stdout, "")
        self.assertIn('docker exec -it "<container>" counters\n', proc.stderr)
        self.assertIn("counters collect -p 1 ", proc.stderr)

    @unittest.skipUnless(Path("/etc/os-release").is_file(), "needs /etc/os-release")
    def test_failing_command_with_status_64_exits_1(self) -> None:
        with tempfile.TemporaryDirectory() as d:
            stubs = Path(d)
            write_stub(stubs, "dotnet", "exit 64\n")
            env = with_stubs(clean_env(), stubs)
            proc = run_script(REPO / "Docker" / "version.sh", env=env)
        self.assertEqual(proc.returncode, 1, proc.stderr)
        self.assertNotIn("unknown argument", proc.stderr)


@NEEDS_BASH
class InterruptTests(unittest.TestCase):
    @unittest.skipIf(Path("/Test/Media").exists(), "the host has /Test/Media")
    def test_test_script_stops_its_download_and_removes_it(self) -> None:
        wget = (
            'while [[ $# -gt 0 ]]; do\n    if [[ "$1" == -O ]]; then out="$2"; break; fi\n'
            "    shift\ndone\n"
            'printf data > "$out"\n' + PIDFILE_STUB
        )
        for sig in signals():
            with self.subTest(signal=sig.name), tempfile.TemporaryDirectory() as d:
                stubs = Path(d) / "bin"
                stubs.mkdir()
                write_stub(stubs, "wget", wget)
                tmp = Path(d) / "tmp"
                tmp.mkdir()
                pidfile = Path(d) / "child.pid"
                env = stubbed_env(clean_env() | {"TMPDIR": str(tmp)}, stubs, pidfile)
                interrupt(self, ["bash", str(REPO / "Docker" / "test.sh")], env, pidfile, sig)
                zip_file = tmp / "PlexCleaner-Test" / "matroska-test-files.zip"
                self.assertFalse(zip_file.exists())

    def test_debug_tools_script_stops_its_download(self) -> None:
        for sig in signals():
            with self.subTest(signal=sig.name), tempfile.TemporaryDirectory() as d:
                stubs = Path(d) / "bin"
                stubs.mkdir()
                write_stub(stubs, "wget", PIDFILE_STUB)
                tmp = Path(d) / "tmp"
                tmp.mkdir()
                pidfile = Path(d) / "child.pid"
                env = stubbed_env(clean_env() | {"TMPDIR": str(tmp)}, stubs, pidfile)
                script = REPO / "Docker" / "install-debug-tools.sh"
                interrupt(self, ["bash", str(script)], env, pidfile, sig)
                self.assertEqual(list(tmp.iterdir()), [])

    @unittest.skipIf(Path("/Test/Media").exists(), "the host has /Test/Media")
    def test_child_ignoring_the_stop_is_killed_at_the_bound(self) -> None:
        for name in ("test.sh", "install-debug-tools.sh"):
            with self.subTest(script=name), tempfile.TemporaryDirectory() as d:
                stubs = Path(d) / "bin"
                stubs.mkdir()
                write_stub(stubs, "wget", STUBBORN_STUB)
                quicken_sleep(stubs)
                pidfile = Path(d) / "child.pid"
                env = stubbed_env(clean_env() | {"TMPDIR": d}, stubs, pidfile)
                argv = ["bash", str(REPO / "Docker" / name)]
                interrupt(self, argv, env, pidfile, signals()[0])

    def test_integration_script_stops_its_container(self) -> None:
        tools = json.loads((REPO / ".config" / "dotnet-tools.json").read_text())
        version = tools["tools"]["dotnet-coverage"]["version"]
        cases = [(sig, PIDFILE_STUB) for sig in signals()] + [(signals()[0], STUBBORN_STUB)]
        for sig, docker in cases:
            with (
                self.subTest(signal=sig.name, stubborn=docker is STUBBORN_STUB),
                tempfile.TemporaryDirectory() as d,
            ):
                stubs = Path(d) / "bin"
                stubs.mkdir()
                log = Path(d) / "docker.log"
                write_stub(
                    stubs,
                    "docker",
                    'echo "$*" >> "$STUB_LOG"\n'
                    'case "$1" in container) exit 1 ;; rm) exit 0 ;; esac\n' + docker,
                )
                if docker is STUBBORN_STUB:
                    quicken_sleep(stubs)
                dll = Path(d) / "nuget" / "dotnet-coverage" / version / "x" / "dotnet-coverage.dll"
                dll.parent.mkdir(parents=True)
                dll.write_bytes(b"")
                pidfile = Path(d) / "child.pid"
                env = stubbed_env(
                    clean_env() | {"NUGET_PACKAGES": str(Path(d) / "nuget"), "STUB_LOG": str(log)},
                    stubs,
                    pidfile,
                )
                argv = [
                    "bash",
                    str(ROOT / "integration-test.sh"),
                    "image:tag",
                    str(Path(d) / "work"),
                ]
                interrupt(self, argv, env, pidfile, sig)
                calls = log.read_text().splitlines()
                run = next(call for call in calls if call.startswith("run "))
                name = run.split("--name ")[1].split()[0]
                self.assertEqual(calls[-1], f"rm --force {name}")


if __name__ == "__main__":
    unittest.main()
