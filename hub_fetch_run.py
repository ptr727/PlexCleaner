# pyright: strict
"""Fetch a ptr727/ProjectTemplate script fresh from `main` and run it through uv.

Never pinned or vendored: a pin nothing keeps current goes stale by construction.
CI (this repo's own, and the hub's) is the backstop for a change that lands broken on `main`.
A fetch failure fails the caller loudly rather than silently skipping the gate it guards.
A download retries a transient failure, such as a 503, within a limit of about a minute that every file shares.
The script runs as `uv run --no-project --script`.
The packages its PEP 723 block declares therefore resolve, beside the data files it reads, which are fetched from the same ref.
The script gets this process's whole environment, `GH_TOKEN` and `GITHUB_TOKEN` included, by design.
It is hub-authored, and it and the packages it declares run as the same user as this process.
That user can already read the stored `gh` credential, or the tokens in this process's own environment.
So stripping the tokens from the script's environment would protect nothing.
A fetched script can call GitHub, as `repo_gate.py`'s `sha-pin` check does through `gh`.
On a host that authenticates by token alone, a scrubbed environment would leave such a script no credential.
Usage: hub_fetch_run.py <hub-relative-path> [script-args...]
Example: hub_fetch_run.py .github/actions/prose-gate/prose_lint.py --diff-commit -- <paths>
On SIGINT or SIGTERM it stops its direct child, the `uv run` that runs the script. It then removes the fetched tree and re-raises the signal.
"""

import contextlib
import http.client
import os
import re
import shutil
import signal
import socket
import ssl
import subprocess
import sys
import tempfile
import time
import urllib.error
import urllib.request
from email.utils import parsedate_to_datetime
from pathlib import Path
from types import FrameType

HUB_REPO = "ptr727/ProjectTemplate"
HUB_RAW_BASE = f"https://raw.githubusercontent.com/{HUB_REPO}"
HUB_MAIN_SHA_URL = f"https://api.github.com/repos/{HUB_REPO}/commits/main"
HUB_GIT_URL = f"https://github.com/{HUB_REPO}"
PROVENANCE_VAR = "PROSE_GATE_PROVENANCE"
PROSE_GATE_PATH = ".github/actions/prose-gate/prose_lint.py"
# The files a script reads or imports from the hub tree, fetched before it runs.
COMPANIONS = {
    PROSE_GATE_PATH: (
        ".github/actions/prose-gate/prose-gate.json",
        ".github/actions/prose-gate/markdown_toc.py",
    ),
    "scripts/toc_lint.py": (".github/actions/prose-gate/markdown_toc.py",),
    "scripts/docker_lint.py": ("scripts/docker-lint-pins/Dockerfile",),
}
LOOKUP_TIMEOUT = 5
REQUEST_TIMEOUT = 30.0
LAST_TRY_TIMEOUT = 5.0
RETRY_SECONDS = 60.0
RETRY_FIRST_DELAY = 1.0
# The answers a later try can get past.
TRANSIENT_STATUS = frozenset({408, 429, 500, 502, 503, 504, 522, 524})
TRANSIENT_ERRORS = (
    TimeoutError,
    socket.gaierror,
    ConnectionError,
    http.client.IncompleteRead,
    # A server closing during the TLS handshake.
    # No other SSLError is here, so a bad certificate fails at once.
    ssl.SSLEOFError,
    ssl.SSLZeroReturnError,
)
STOP_TIMEOUT = 10


def lookup_via_git() -> tuple[str | None, str]:
    """`main`'s commit from `git ls-remote`, which spends no API quota, else None and the cause.

    Stderr is discarded rather than captured, so a remote helper git leaves behind on a timeout
    holds no pipe this process waits on.
    """
    try:
        probe = subprocess.run(
            ["git", "ls-remote", HUB_GIT_URL, "refs/heads/main"],
            stdout=subprocess.PIPE,
            stderr=subprocess.DEVNULL,
            check=False,
            encoding="utf-8",
            errors="replace",
            env={**os.environ, "GIT_TERMINAL_PROMPT": "0"},
            timeout=LOOKUP_TIMEOUT,
        )
    except subprocess.TimeoutExpired:
        return None, "timed out"
    except OSError as exc:
        return None, type(exc).__name__
    if probe.returncode != 0:
        return None, f"exit {probe.returncode}"
    if m := re.fullmatch(r"([0-9a-f]{40})\trefs/heads/main\n?", probe.stdout):
        return m.group(1), ""
    return None, "unexpected output"


def resolve_main_commit() -> str | None:
    """Return the full commit hash `main` points at now, from the API or else `git ls-remote`.

    Every file a run fetches comes from that one commit, so a script and its data always pair.
    Where neither resolves, one line names both causes and the gate runs against `main` instead.
    That run fetches twice and refuses to run, if the two reads differ, a push having landed mid-run.
    A hook with no network cannot fetch the gate at all, and the CI gate is the enforcement.
    """
    token = (os.environ.get("GH_TOKEN") or os.environ.get("GITHUB_TOKEN") or "").strip()
    request = urllib.request.Request(
        HUB_MAIN_SHA_URL, headers={"Accept": "application/vnd.github.sha"}
    )
    if token:
        request.add_unredirected_header("Authorization", f"Bearer {token}")
    try:
        with urllib.request.urlopen(request, timeout=LOOKUP_TIMEOUT) as response:
            body: bytes = response.read()
        sha = body.decode(errors="replace").strip()
    except urllib.error.HTTPError as exc:
        reason = f"HTTP {exc.code}"
    except Exception as exc:  # noqa: BLE001  # any lookup failure falls back to git ls-remote
        reason = type(exc).__name__
    else:
        if re.fullmatch(r"[0-9a-f]{40}", sha):
            return sha
        reason = "unexpected response body"
    git_sha, git_reason = lookup_via_git()
    if git_sha:
        return git_sha
    print(
        f"hub_fetch_run: could not resolve the main commit (API {reason}, git ls-remote "
        f"{git_reason}), using main.",
        file=sys.stderr,
    )
    return None


class FetchError(Exception):
    def __init__(self, url: str, cause: Exception) -> None:
        super().__init__(url)
        self.url = url
        self.cause = cause


class Budget:
    """The time a run may still spend on refused attempts and the waits between them."""

    def __init__(self) -> None:
        self.left = RETRY_SECONDS


def is_transient(exc: Exception) -> bool:
    """Whether another try can succeed.

    True for a status in `TRANSIENT_STATUS` and for each of `TRANSIENT_ERRORS`.
    Those are a timeout, a failed name lookup, and any `ConnectionError`, such as a reset.
    So are a connection closed during the TLS handshake and a transfer cut off part way.
    A cut transfer counts since the whole file is fetched again.
    """
    if isinstance(exc, urllib.error.HTTPError):
        return exc.code in TRANSIENT_STATUS
    cause = exc.reason if isinstance(exc, urllib.error.URLError) else exc
    return isinstance(cause, TRANSIENT_ERRORS)


def retry_after(exc: Exception) -> float:
    """The seconds a refusal's `Retry-After` asks for, as a count or a date, else 0."""
    if not isinstance(exc, urllib.error.HTTPError) or not exc.headers:
        return 0.0
    value = str(exc.headers.get("Retry-After", "")).strip()
    if re.fullmatch(r"[0-9]+", value):
        return float(value)
    try:
        return max(0.0, parsedate_to_datetime(value).timestamp() - time.time())
    except (TypeError, ValueError, OverflowError):
        return 0.0


def fetch(url: str, budget: Budget) -> bytes:
    """Fetch `url`, retrying a transient failure while `budget` lasts, else raising the last one.

    A `Retry-After` past what is left raises at once. A signal during a wait ends it at once.
    Each try's socket timeout is what is left of `budget`, between `LAST_TRY_TIMEOUT` and `REQUEST_TIMEOUT`.
    """
    delay = RETRY_FIRST_DELAY
    while True:
        timeout = min(REQUEST_TIMEOUT, max(budget.left, LAST_TRY_TIMEOUT))
        started = time.monotonic()
        try:
            with urllib.request.urlopen(url, timeout=timeout) as response:
                body: bytes = response.read()
                return body
        except (http.client.HTTPException, OSError) as exc:
            budget.left -= time.monotonic() - started
            asked = retry_after(exc)
            if not is_transient(exc) or budget.left <= 0 or asked > budget.left:
                raise
            wait = min(max(delay, asked), budget.left)
        # A wait that uses up the budget still earns one more try, or the wait is wasted.
        time.sleep(wait)
        budget.left -= wait
        delay *= 2


def fetch_all(ref: str, paths: tuple[str, ...], budget: Budget) -> dict[str, bytes]:
    """Fetch each hub path at `ref` in order, raising FetchError naming the first that fails."""
    fetched: dict[str, bytes] = {}
    for path in paths:
        url = f"{HUB_RAW_BASE}/{ref}/{path}"
        try:
            fetched[path] = fetch(url, budget)
        except (http.client.HTTPException, OSError) as exc:
            raise FetchError(url, exc) from exc
    return fetched


def stop(child: subprocess.Popen[bytes]) -> None:
    """Stop `child`, killing it if it outlasts SIGTERM, so a stop always ends.

    The handler passes over a second Ctrl-C.
    So a child ignoring SIGTERM would otherwise hold this process and its fetched tree forever.
    The kill reaches `child` alone, which is `uv run` rather than the script it started.
    That launcher-only bound is chosen, per CODESTYLE.md's rule for stopping a child.
    On POSIX, a script this runs is hub content held to the fleet signal rule, so SIGTERM starts its exit.
    On Windows, `terminate()` ends `uv run` alone, so the script runs on unless a Ctrl-C reached it too.
    On POSIX, one still cleaning up when the kill lands keeps running unattended after the fetched tree is removed.
    A process group of the child's own would leave it outside the group a terminal's Ctrl-C reaches.
    On Windows, `os.killpg` is POSIX-only, so a group kill there would need a different mechanism.
    """
    # The launcher-only stop is a chosen bound, and the docstring says what each platform leaves.
    child.terminate()
    try:
        child.wait(timeout=STOP_TIMEOUT)
    except subprocess.TimeoutExpired:
        child.kill()
        child.wait()


USAGE = "usage: hub_fetch_run.py <hub-relative-path> [script-args...]"


def main(argv: list[str]) -> int:
    if argv[:1] in (["-h"], ["--help"]):
        print(USAGE)
        return 0
    if not argv or argv[0].startswith("-"):
        problem = f"unknown option {argv[0]!r}, " if argv else ""
        print(f"hub_fetch_run: {problem}{USAGE}", file=sys.stderr)
        return 2
    hub_path, script_args = argv[0], argv[1:]
    is_prose_gate = hub_path == PROSE_GATE_PATH
    commit = resolve_main_commit() if hub_path in COMPANIONS else None
    ref = commit or "main"
    if hub_path in COMPANIONS and not is_prose_gate:
        print(
            f"hub_fetch_run: running {hub_path} from {HUB_REPO}@{ref}.",
            file=sys.stderr,
        )
    uv = shutil.which("uv")
    if uv is None:
        print(
            "hub_fetch_run: uv is not on PATH, so the gate did not run.",
            file=sys.stderr,
        )
        return 1
    env = dict(os.environ)
    if is_prose_gate and not env.get(PROVENANCE_VAR, "").strip():
        if commit:
            provenance = f"{commit} (hub_fetch_run.py main)"
        else:
            provenance = "main (hub_fetch_run.py, commit unresolved)"
        env[PROVENANCE_VAR] = f"{HUB_REPO}@{provenance}"
    with tempfile.TemporaryDirectory() as scratch:
        paths = (*COMPANIONS.get(hub_path, ()), hub_path)
        budget = Budget()
        try:
            fetched = fetch_all(ref, paths, budget)
            paired = commit is None and len(paths) > 1
            if paired and fetch_all(ref, paths, budget) != fetched:
                print(
                    "hub_fetch_run: main moved while the files were fetched, "
                    "so a mixed pair was refused, re-run to fetch a consistent pair.",
                    file=sys.stderr,
                )
                print("hub_fetch_run: the gate did not run.", file=sys.stderr)
                return 1
        except FetchError as exc:
            print(
                f"hub_fetch_run: could not fetch {exc.url}: {exc.cause}",
                file=sys.stderr,
            )
            print("hub_fetch_run: the gate did not run.", file=sys.stderr)
            return 1
        # A file keeps its hub-relative path, so a sys.path entry derived from it stays in here.
        for path, content in fetched.items():
            target = Path(scratch) / path
            target.parent.mkdir(parents=True, exist_ok=True)
            target.write_bytes(content)
        script = Path(scratch) / hub_path
        cmd = [uv, "run", "--no-project", "--script", str(script), *script_args]
        child: subprocess.Popen[bytes] | None = None
        try:
            held.append(True)
            try:
                child = subprocess.Popen(cmd, env=env)
            finally:
                held.clear()
                if received:
                    raise KeyboardInterrupt
            return child.wait()
        finally:
            if child is not None:
                stop(child)


held: list[bool] = []
# The first signal the handler took, where one interrupted the run.
received: list[int] = []


def on_signal(signum: int, frame: FrameType | None) -> None:
    """Record the signal and raise KeyboardInterrupt, so both signals unwind one path.

    A later signal is passed over, since it would cut the unwinding short. One is the SIGTERM that
    `uv run` forwards to a process group the terminal's SIGINT already reached.
    A later signal can start inside this handler, so a call from this frame returns too.
    While `held` is set the signal is only recorded, and `main` raises it once `Popen` returns or raises.
    A raise before `child` is set would lose a child already started, and nothing would stop it.
    """
    if received or (frame is not None and frame.f_code is on_signal.__code__):
        return
    received.append(signum)
    if not held:
        raise KeyboardInterrupt


def run(argv: list[str]) -> int | signal.Signals:
    """Run main, returning its status, or the signal that interrupted it once its cleanup ran.

    Each interrupt write can reach a pipe whose reader the same signal ended.
    So each has a suppression of its own, and one failing skips no other.
    """
    signal.signal(signal.SIGTERM, on_signal)
    # A SIGINT inherited as ignored, as a background child's is, stays ignored.
    if signal.getsignal(signal.SIGINT) is signal.default_int_handler:
        signal.signal(signal.SIGINT, on_signal)
    try:
        return main(argv)
    except KeyboardInterrupt:
        signum = signal.Signals(received[-1] if received else signal.SIGINT)
        with contextlib.suppress(OSError):
            sys.stdout.flush()
        with contextlib.suppress(OSError):
            print(f"hub_fetch_run: interrupted by {signum.name}.", file=sys.stderr)
        with contextlib.suppress(OSError):
            sys.stderr.flush()
        return signum


def reraise(signum: signal.Signals) -> None:
    """End this process by `signum`, so a caller sees the signal rather than an exit status.

    Where the signal does not end it, as on Windows or as PID 1, it leaves through `os._exit`.
    A normal exit's shutdown flush would retry a write `run` gave up on, and exit 120.
    """
    if sys.platform == "win32":
        os._exit(130)
    signal.signal(signum, signal.SIG_DFL)
    os.kill(os.getpid(), signum)
    os._exit(128 + signum)


if __name__ == "__main__":
    status = run(sys.argv[1:])
    if isinstance(status, signal.Signals):
        reraise(status)
    sys.exit(status)
