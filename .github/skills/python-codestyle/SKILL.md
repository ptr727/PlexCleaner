---
name: python-codestyle
description: >-
  Governs Python code style for ptr727/ProjectTemplate fleet repos: the build-versus-lint-only
  profile split, the uv/ruff/pyright/mypy/pytest toolchain, src layout, comment and docstring
  conventions, type hints, naming, imports, patterns to avoid, test conventions, versioning, the
  --help and unknown-argument rule, and the SIGINT/SIGTERM rule for a script. Use this whenever
  writing, reviewing, or editing a .py file, a pyproject.toml, or a uv.lock, whenever running or
  choosing a Python formatting, lint, type-check, or test command, pyright versus mypy included,
  whenever deciding whether a Python subtree is a shippable project or a lint-only scripts tree, or
  whenever writing or reviewing a Python test. Triggers even when the task looks like a small local
  fix ("just add a helper function", "add a dependency") or a verification step ("run the tests"),
  because choosing pytest before reading the profile turns an intentional unittest suite into a
  false missing-dependency diagnosis. Applies only to a repo's Python side.
---

# Python Codestyle

## Why this exists

This is the Python-specific half of the fleet's code style guide, kept in one place instead of
re-derived per repo or per session. CODESTYLE.md's General section still owns the rules every
language shares (clean-compile verification as a concept, the suppression-scope order, tooling
casing in prose). This Skill is everything specific to a Python project on top of that: the two
profiles, the toolchain, layout, and the language-level conventions.

## Two profiles

Read the repo's `OPERATIONS.md` local-verification commands before substituting a generic command.
Then read each Python directory's `pyproject.toml` shape and pick its profile before running Python
tooling or tests:

- **build** (Project): the directory declares a project to install or build, or a dependency set
  of its own, whatever its scripts import. Either a uv project (`[project]` + `[build-system]` +
  committed `uv.lock`, run with `uv run`) or a `pyproject.toml` beside a `requirements*.txt` and no
  `uv.lock`, installed with pip. Uses pytest, and pyright strict or mypy with its strict flags as
  the CI type checker. A repo enforcing pyright beside mypy runs pyright itself, per Toolchain
  below.
- **lint-only** (Scripts): no `[project]`, no `[build-system]`, no lockfile, no `requirements*.txt`
  (the hub validator runs pytest wherever one sits). Runs third-party tools through uv with no project install, unittest
  for tests, and mypy with its strict flags as the CI gate. Do not run pytest or diagnose its
  absence as an environment defect. Use the repository's exact coverage command and unittest scope from `OPERATIONS.md`.

A profile belongs to a declared directory, not to the repository. Each deliverable takes a
build-profile directory of its own. The profile decides only how the tools are installed, never
what is owed. Every Python directory owes lint, format, a type check, a `tests/` suite, and
coverage. A repo declares each in the hub validator's `python-directories` input, except that a uv
workspace is declared once, by its root. A repo declaring none has its root gated only where it
tracks a root `pyproject.toml`, as `WORKFLOW.md` D1.2 states.

`references/profiles.md` holds the full profile specification and the rule for splitting Python
across directories. It also holds the toolchain axes a directory adapts: type checker, dependency
declaration, and versioning.

## Toolchain

| Tool | Role | Config |
|---|---|---|
| [uv][uv-link] | env, deps, build, publish (build/publish only where the repo ships a package) | `pyproject.toml` `[dependency-groups]` or `[project.optional-dependencies]`, `uv.lock` |
| [hatchling][latest-link] | build backend (published packages) | `pyproject.toml` `[build-system]` |
| [ruff][ruff-link] | lint + format + import sort | `pyproject.toml` `[tool.ruff]` |
| [pyright][pyright-link] | type checker (the default, a strict baseline) | `pyproject.toml` `[tool.pyright]` |
| [mypy][mypy-link] | additional/alternate type checker (optional, the CI checker in a mypy-in-CI repo, required for Home Assistant) | `pyproject.toml` `[tool.mypy]` (or per home-assistant/core) |
| [pytest][docs-link] | test runner (build profile only, lint-only uses `unittest`) | `pyproject.toml` `[tool.pytest.ini_options]` |

**Type checking targets strongly typed, deterministic code.** Each checker CI runs is strict over
all live first-party code, tests included, in both profiles. pyright does that with
`typeCheckingMode = "strict"`, and mypy with `strict = true`. The tests are in pyright's
`include`, where it is set, and in mypy's `files`, `packages`, or `modules`.
pyright is the default in a build-profile directory, and mypy is the
checker in a lint-only one. A build-profile repo may instead run mypy in CI and keep pyright
editor-only via Pylance, per the mypy paragraph below. Existing code that fails is drift or a
defect by the existing grading until its tracked issue is done, which may take several pull
requests. pyright is the anchor because Pylance embeds it, so where CI runs pyright, the editor
and the CLI/CI run the same engine. A pyright the requirements pin can lag the one Pylance
bundles, though. The CLI/CI form is `uv run pyright` in the uv form. In the pip form a declared
directory runs the environment's own pyright, or `uvx pyright@latest` pointed at the environment
where it installs none.
The standalone `ms-pyright.pyright` extension stays in
`unwantedRecommendations` because Pylance covers it.

**Live first-party code is fixed, never excepted.** A third-party library with missing or partial types
is handled in this order. Use its own types or a maintained stub package first. Next, write a thin
typed wrapper that binds the untyped symbol to a declared type and calls it through that name. For
a one-off, use a per-line ignore naming the rule and the reason. Never exclude a file or folder to
get past a type error, and never switch a rule off project-wide. A stale ignore fails the check.
mypy's strict flags do that, and the config of a pyright that CI runs sets
`reportUnnecessaryTypeIgnoreComment` to `"error"`. `references/code-style.md` "Type hints" holds the
full rule, with the wrapper, local stub file, retired code and both-checkers cases.

**mypy is allowed, and required where the ecosystem demands it, it is not banned.** Running more
than one checker is normal when each serves a purpose (the .NET side pairs CSharpier and
`dotnet format` the same way). pyright's inference and mypy's plugin ecosystem (e.g.
`pydantic.mypy`) catch different classes of error. A Home Assistant integration runs
`mypy --strict` because the platinum `strict-typing` quality-scale tier requires it, and a
pydantic-heavy library may opt in for the plugin. The home-assistant/core conventions decide where
that integration's config lives, never its mode, so a pyright its CI also runs is strict
too. When a repo uses mypy it runs in CI and the
editor (the `ms-python.mypy-type-checker` extension) so the two stay consistent. That repo's mypy
command joins the clean-compile. The hub validator runs at most one checker in each Python
directory, mypy where both are configured. A repo enforcing pyright beside mypy runs pyright from
its own `.github/actions/validate/action.yml` hook. That hook starts from a bare checkout, so it
sets up its own Python environment. mypy may also be a build directory's only CI checker, run with
its strict flags. Pylance's pyright diagnostics are then advisory, since CI never runs them. A
pyright-only repo is the lightest and is inherently consistent, since the editor and CI run one
engine.

**The Python line comes from the root `.python-version`.** It names `X.Y`, and uv, setup-python,
and pyenv each read it, so uv fetches that interpreter on a developer host. The line is the
repository's own choice, per `CODESTYLE.md` "Toolchain Versions", so a repository may lead or lag
the fleet default line. The hub's validator runs its legs and its lint job on that line, unless the
caller's `python-versions` input names others. That input then names this line first, or the lint
job refuses it. The hub's default PyPI build leaf always runs on the line too, since it requires a selector. A caller
carrying no `.python-version` fails the validator's lint job where the job detects a Python directory, since every repo states its line. A file naming no `X.Y`
line fails the validator rather than fall back. A directory whose `pyproject.toml` has a `[project]` table sets its `requires-python` floor to
that line. It leaves ruff `target-version`, mypy `python_version`, and pyright `pythonVersion`
unset. Then ruff reads its target from `requires-python`, and each checker reads its target from
the interpreter it runs under. A directory with no `[project]` table has nothing to read, so it
sets each of the three it configures to that line. A move edits `.python-version`, those settings, the devcontainer image tag, and any
explicit `python-versions` entry together.

A project deployed whole to a host that runs it on the system interpreter, outside uv, is the
exception `CODESTYLE.md` "Toolchain Versions" states in full. Its `requires-python` floor names the
older of the host interpreter's line and the root's. Each type checker that runs on it sets its
target version to that line explicitly, mypy `python_version` or pyright `pythonVersion`. So does a
ruff `target-version` it sets. That is because CI runs each of them under the root's line. A comment
beside those settings records the exception, per that section.

**A tree that runs on one OS names that platform in each type checker's config.** A type checker
takes its target platform from the host it runs on unless its config names one. So a POSIX-only call
such as `os.killpg` passes on Linux and in CI, and fails the type check on a Windows host. The
pre-commit hook then refuses the commit there. Such a tree sets mypy `platform`, such as `"linux"`,
and pyright `pythonPlatform`, such as `"Linux"`, in the config file each checker it runs reads. A
tree that runs on several OSes either pins the platform CI checks it on, as the hub's root
`pyproject.toml` does, or leaves it unset. Pinned, a hook gives the same result on any host, and a
Windows-only defect is left to runtime. Left unset, its pre-commit hook checks each platform the
tree runs on, such as pyright once per `--pythonplatform` value. Every host then gets the same
result. The hub's validate action runs that per-platform check on
`catalog/snippets/hub_fetch_run.py`. Pinned or not, a call that a checked platform does not provide
sits under an inline `sys.platform` comparison, which each checker narrows. A skip decorator or a
flag holding that comparison is not narrowed.

## Local development loop

From inside a **build**-profile Python project directory in its uv form. A pip-form directory runs
neither `uv sync` nor `uv run`, since either writes a `uv.lock` that, once committed, makes the
directory the uv form. A pip-form directory builds its environment as the pip-form block below
shows. A
**lint-only** Scripts profile has no `uv.lock` to sync and no pytest to run. For it, substitute
the per-tool forms below and `unittest`, per the Two profiles section above:

```sh
uv sync                          # creates .venv, installs deps + dev group
uv run ruff format --extend-exclude ./hub_fetch_run.py --force-exclude          # auto-format
uv run ruff check --fix --extend-exclude ./hub_fetch_run.py --force-exclude     # auto-fix lint
uv run ruff check --extend-exclude ./hub_fetch_run.py --force-exclude           # verify lint clean
uv run ruff format --check --extend-exclude ./hub_fetch_run.py --force-exclude  # verify format clean
uv run pyright                   # verify types
uv run pytest                    # run tests
uv build                         # produce wheel + sdist in ./dist (published packages only)
```

A downstream repo keeps the carried `hub_fetch_run.py` at its root. So each ruff command this skill and its references name carries
`--extend-exclude ./hub_fetch_run.py --force-exclude`, whatever form runs it. The repo's own ruff config may be stricter than the hub's.
The flags keep ruff from reporting or rewriting the helper, which stays byte-identical to the hub's copy.

The **build**-profile Python clean-compile, in its uv form, is `uv run ruff format` +
`uv run ruff check` + the repo's type checker. That checker is `uv run pyright`, or `uv run mypy`
where mypy is the CI checker, or both where the repo enforces pyright beside mypy (see Toolchain
above). Where the config sits in the project directory, CI passes the checker no path, so the config's own target
settings decide what is checked. mypy left with no target that way exits with an error. A declared
subdirectory with no config of its own uses the repository root's instead. CI then runs the checker
from the root with the directory as its path, `uv run --project "<dir>" "<checker>" "<dir>"`, so run it
the same way. Run the clean-compile, plus `uv run pytest`, before committing.

A **build**-profile directory in its pip form builds its environment the way CI does, through uv's
pip interface, which writes no `uv.lock`. It installs every `requirements*.txt` in one command, since
separate installs let one file's pins downgrade what another resolved. Where its `pyproject.toml`
carries a `[project]` table it then installs the directory itself as editable. Without that, a
`src`-layout package is not importable and pytest fails locally where CI passes. Both installs pass
`--python .venv/bin/python`, since `uv pip install` targets an active `VIRTUAL_ENV` ahead of
`./.venv`:

```sh
uv venv --clear                           # creates .venv, replacing an existing one
uv pip install --python .venv/bin/python -r requirements.txt -r requirements-dev.txt   # one -r per requirements*.txt
uv pip install --python .venv/bin/python -e .   # only where pyproject.toml has a [project] table
# in a declared directory whose .venv installs ruff, .venv/bin/python -m ruff replaces uvx ruff@latest
uvx ruff@latest format --extend-exclude ./hub_fetch_run.py --force-exclude          # auto-format
uvx ruff@latest check --fix --extend-exclude ./hub_fetch_run.py --force-exclude     # auto-fix lint
uvx ruff@latest check --extend-exclude ./hub_fetch_run.py --force-exclude           # verify lint clean
uvx ruff@latest format --check --extend-exclude ./hub_fetch_run.py --force-exclude  # verify format clean
.venv/bin/python -m pytest                # run tests
```

Its type checker runs against that environment. mypy runs as `.venv/bin/python -m mypy` where the
environment installs it, and otherwise as `uvx mypy@latest --python-executable .venv/bin/python`,
adding `--python-version` with the environment's version unless the mypy config pins one. pyright
runs as `.venv/bin/python -m pyright --pythonpath .venv/bin/python` where the environment installs
it, and otherwise as `uvx pyright@latest --pythonpath .venv/bin/python`. ruff follows the same
precedence, as `.venv/bin/python -m ruff` where the environment installs it, in place of the
`uvx ruff@latest` above. In a directory the validator's `python-directories` input declares, a tool
the requirements pin is then the version CI runs. Where the config
sits in the project directory, CI runs the checker there with no path, as in the uv form. A
declared subdirectory with no config of its own uses the repository root's instead. CI then runs
the checker from the root with the directory as its path and the interpreter as `<dir>/.venv/bin/python`. Run it the same
way, as in `<dir>/.venv/bin/python -m mypy <dir>`. On Windows each interpreter path ends in
`.venv\Scripts\python.exe` instead. Those ruff commands and that type checker are the pip form's
clean-compile, run with pytest before committing.

A **lint-only** profile's clean-compile substitutes its no-install and `unittest` equivalents, per Two
profiles above, and it runs only those before committing:

```sh
uvx ruff@latest format --extend-exclude ./hub_fetch_run.py --force-exclude          # auto-format
uvx ruff@latest check --extend-exclude ./hub_fetch_run.py --force-exclude           # verify lint clean
uv run --no-project --isolated --with mypy mypy                                 # verify types
uv run --no-project --isolated --with coverage coverage run -m unittest discover -s tests   # run tests
```

Where the directory carries a `tests/requirements.txt`, the test command also takes
`--with-requirements tests/requirements.txt`, as CI does.

`uvx` ignores `.python-version` and takes the host's default Python, so a tool that depends on the
Python line runs as `uv run` here. ruff takes its target version from its config. These are documented
commands. The hub's `vscode-tasks-python.json` snippet carries the VS Code tasks mirror of the uv
form that the fleet baseline expects. Its header names the pip-form and lint-only adaptations. Every command-executing task in it is `type: process`, and every aggregator is
`dependsOn`-only. Neither chains with `&&`, so the mirror runs the same on any task shell.

CI runs these same commands as the authoritative backstop in every directory the hub validator's
`python-directories` input declares. It runs one type checker there, mypy where both are configured.
A repo enforcing pyright beside mypy backstops pyright from its own validate hook, per Toolchain above.
CI's `uvx` ruff runs at the version the hub's `python-tool-pins` action pins rather than at `@latest`. So a ruff release can make a local run and CI disagree until
the caller's hub pin moves to a release carrying the new version. A repo declaring none has its root gated only where it tracks
a root `pyproject.toml`, per `WORKFLOW.md` D1.2. That undeclared root is gated more loosely. CI
reads its type-checker configuration only from the `[tool.mypy]` or `[tool.pyright]` section of its
`pyproject.toml`. It skips the type check where neither is there,
whatever the form. In its pip form CI installs nothing for that check and runs a bare
`uvx "<checker>@latest"`. So the local check against the environment is the stricter one. And CI runs
its tests only where a pytest suite in `tests/` sits beside a `uv.lock` or `requirements*.txt`.

A repo that keeps no .NET tool manifest declaring Husky.Net wires its local hook from the canonical
`catalog/snippets/pre-commit/` directory. So does one that prefers the `pre-commit` framework. That
directory is hub-local and not carried into every fleet repo. Any repo may instead wire an equivalent
hook of its own at `.husky/pre-commit`, enabled with `core.hooksPath` and sourcing nothing. That
path and `.pre-commit-config.yaml` are the ones the audit reads. The runner is bounded by the
toolchain the repo already keeps rather than by the languages the hook checks. So a repo keeping a
Husky.Net manifest may run these same Python checks from the `catalog/snippets/husky/` shape
instead. Each shape carries whichever language checks its own repo keeps. The `pre-commit`
directory's own README names the second file to copy alongside the config. GOVERNANCE.md's hub-only
"Running the Linters Locally (Known-Working Invocations)" section carries the obligation itself,
what the hook must cover, its audit treatment, and the per-clone enablement steps.

A restricted executor gives each task a cache directory under a writable temporary root. Point
`UV_CACHE_DIR`, `RUFF_CACHE_DIR`, `MYPY_CACHE_DIR`, and `COVERAGE_FILE` into that directory before
running the applicable tools. The exception is `UV_CACHE_DIR`, a download cache uv locks for
concurrent use, which a session's tasks and subagents share. This keeps their generated state outside both the home directory
and the checkout. Do not change `HOME` or an agent configuration directory. A denied network
request means the tool did not run, so preserve the denial and rerun through the executor's scoped
approval mechanism.

## Layout

`src` layout, which keeps the package out of the repo root and prevents accidental imports of
unbuilt code:

```text
<python-project>/
    pyproject.toml
    README.md
    uv.lock                # uv form, committed for reproducible CI
    requirements*.txt      # pip form, in place of uv.lock
    src/
        <package_name>/
            __init__.py
            _version.py        # published packages; a source-only repo uses a static version instead
            <modules>.py
    tests/
        __init__.py
        test_<module>.py
```

## Code style

Key rules for every Python task:

- **`ruff format` is authoritative.** Don't argue with the formatter. Configure in `pyproject.toml`
  `[tool.ruff]`, not via inline `# fmt:` directives.
- **Run `ruff check --fix` before committing.** The configured rule families are in
  `[tool.ruff.lint]` `select`. Add new rule families project-wide, not scattered inline `# noqa`.
- **`# noqa` is a last resort.** Scope it narrowly (`# noqa: E501`) with a comment. Recurring
  false positives belong in `[tool.ruff.lint]` `ignore` or `per-file-ignores`.
- **Types are explicit.** Every first-party function annotates its parameters and its return, private
  ones and test helpers included. A generic names its element types. Use modern syntax
  (`list[int]`, `X | None`). An ignore names its rule and its reason.
- **A package published to PyPI documents its public API.** Its project selects ruff's `D1` rules
  and never turns them off for the package under `src/`. In any other Python project a missing
  docstring is not a review finding. `references/code-style.md` "Docstrings" holds the full rule.
- **Don't add backward-compat shims.** Just delete unused code. Git history is the audit trail.
- **Don't add error handling for impossible cases.** Trust internal code. Validate only at boundaries.

For comments, docstrings, full type-hint rules, naming, imports, and all patterns to avoid, see
`references/code-style.md`.

## Tests

`uv run pytest` for a build profile (`.venv/bin/python -m pytest` in its pip form, from the
environment the Local development loop builds). `unittest` for a lint-only Scripts profile (see Two
Profiles above). One test file per module (`test_<module>.py`). A build profile prefers fixtures
over `unittest`'s `setUp`/`tearDown` lifecycle hooks. A lint-only profile uses those hooks directly,
since `unittest` has no fixture-injection mechanism of its own. Fakes over mocks either way. Test
the docstring's contract, not implementation details. See `references/testing.md` for the full
build-profile conventions, and `references/profiles.md` for the lint-only `unittest` conventions.

## Tests and Script Dependencies

<!-- include: CODESTYLE.md > Tests and Script Dependencies -->

- **A test lives in a `tests/` directory, never inside the production file it tests.** A deployed script may keep a `--selftest` that runs a small smoke check in seconds, and the case matrix lives in `tests/`. A self-test shipped inside the file it tests grows the file every reviewer reads, and its cases can come to outweigh the code they test.
- **A hub-hosted standalone script that needs a third-party library declares it in PEP 723 inline script metadata, and runs as `uv run --no-project --script "<path>"`.** The block opens on `# /// script`, closes on `# ///`, and carries `dependencies` and `requires-python`. The fleet already installs uv on hosts and in CI. `--no-project` keeps uv from syncing the project around a script that has no block yet, where it would write a lockfile and a virtual environment. A script with no such block runs under `python3` and uv alike. A hook an agent harness runs on every tool call stays standard-library only, since it runs before any toolchain is guaranteed.

<!-- /include -->

## Versioning

Published packages use `_version.py` with `__version__ = "0.0.0"` as a placeholder. Wire
`hatch-vcs` or equivalent to increment, publish with `skip-existing: true`. Source-only repos use
a static `version` in `[project]` with no `_version.py`, and NBGV plus `version.json` own their
release tag. See `references/profiles.md` for details.

## Linter cleanliness

Before pushing or opening a PR:

- VS Code's Problems pane should be quiet for the files you touched. The relevant linters are ruff
  (via the `charliermarsh.ruff` extension) and pyright (via the `ms-python.python` extension's
  bundled Pylance).
- The **build**-profile CI gate, in its uv form, runs the local loop's commands above, each from
  where that loop runs it. Those are `uv run ruff check`, `uv run ruff format --check`, the repo's
  type checker, and `uv run pytest`. CI invokes them as separate steps, not `&&`-chained, so the
  runner shell is irrelevant. Per `references/profiles.md`, the pip form's CI gate is its commands
  in the local loop above. Per the same file, a **lint-only** profile's is its no-install equivalents
  plus its `unittest` suite. The local loop names
  what CI relaxes for an undeclared root.
- Markdown in this directory follows CODESTYLE.md's repo-wide Markdown and Spelling rules,
  packaged as the `comment-and-doc-style` Skill.

## Parsing Structured Formats

<!-- include: CODESTYLE.md > Parsing Structured Formats -->

- **A program reading a structured format uses a maintained parser rather than a hand-written one, where a field-tested parser exists for the runtime in use.** That covers YAML, Markdown, TOML, JSON, a programming language's comments or strings, and a shell command line. The standard library's own parsers count, such as Python's `json`, `tomllib`, `ast`, `tokenize`, and `html.parser`. A hand-written reader converges on the format's full grammar one review finding at a time, and every script that grows one pays that cost again.

<!-- /include -->

## Command-Line Arguments

<!-- include: CODESTYLE.md > Command-Line Arguments -->

A command-line script is one a person or an agent runs by name. A hook its host runs, taking its input from that host rather than from a command line, is not one.

- **Every command-line script answers `--help` and `-h`** with the same text on stdout, then exits 0, changing nothing. That text opens on a usage line naming the script. An agent learns a script's interface by asking it, so a script that reads `--help` as an input acts in a way nobody predicted. A PowerShell script declaring its own parameters answers `-Help` and `-h` instead, from a `-Help` switch carrying an `h` alias. That form follows PowerShell's own parameter convention, so such a script owes no answer to a literal `--help`. A wrapper that forwards its arguments to another script answers whatever that script answers.
- **An argument the script does not recognize is refused**, with a non-zero exit before any read or write. The refusal names it as an unknown or unrecognized option, argument, flag, or parameter, and PowerShell's own refusal of a parameter it cannot bind counts. That refusal comes from the binder only in an advanced script, one carrying `[CmdletBinding()]` or a `[Parameter()]` attribute. Without either, a plain `param()` block binds an unknown parameter into `$args` and runs on. Such a script refuses a non-empty `$args` itself, before any work. So a PowerShell script declaring its own parameters refuses a literal `--help` like any other unrecognized argument. A script with a parameter taking the remaining arguments refuses a dash-prefixed leftover itself. An unrecognized first argument is never taken as a default mode or as a target.
- **A shell script that gives a refused argument an exit status of its own uses 64, `EX_USAGE` from `sysexits.h`, and reserves it.** A caller can then tell a refusal, which changed nothing, from a run that started and failed, without reading the message. Every refusal exits through one function that exits 64. Under `set -e` a failed command's own status becomes the script's, so an `EXIT` trap turns any other exit carrying 64 into 1. A program the script `exec`s replaces that trap. So the script `exec`s only a program whose own 64, if it exits 64 at all, means a refused argument. An argument the script passes on, which that program refuses, keeps the program's status. The script's `--help` names the status, so a caller reads it as a contract.

<!-- /include -->

## Temporary Files

<!-- include: CODESTYLE.md > Temporary Files -->

- **Code removes each temporary file and directory it makes once it is done with it, on success and on failure.** It never leaves that to background cleanup, a reboot, or the operating system.
- **The removal runs on every way out.** The usual form is a `with tempfile.TemporaryDirectory()` block in Python, the `EXIT` trap in a shell script, and `try`/`finally` in .NET and PowerShell. `CODESTYLE.md` "Interrupts" covers a stop by signal.
- **A killed process and output kept on purpose are the exceptions.** A killed process cannot clean up. Output kept on purpose is, for example, a failed test's files or a path the program reports to its user.

<!-- /include -->

## Interrupts

<!-- include: CODESTYLE.md > Interrupts -->

This applies to every shell and Python script and to every .NET console app, which the bullets below also call a script. `CODESTYLE.md` "Interrupts in Python", "Interrupts in Shell", and "Interrupts in .NET" state each language's mechanics.

- **On SIGINT or SIGTERM, a script releases what it holds before it exits.** It removes the temporary paths it created, releases the locks it took, and stops the child processes it started. A path, lock, or child left behind can stop the next run from starting, or feed it a half-written input. A script started with SIGINT ignored keeps it ignored, so a stop meant to reach it sends SIGTERM. A non-interactive shell starts a background child that way.
- **A write to persistent state goes to a temporary path beside the target, then is renamed over it.** An interrupt then leaves the old content or the new, never a mix of both. A store with transactions of its own, such as an SQLite database, is written through those instead. A rename over an open database can corrupt it.
- **An interrupted script prints one line naming the signal, with no traceback, and ends by re-raising the signal.** The signal then ends the process, so a shell reports 130 for SIGINT or 143 for SIGTERM, 128 plus the signal number. At Ctrl-C, a calling shell's loop then stops rather than starting its next iteration. A script calling `exit 130` has not died by the signal, so that loop reads an ordinary non-zero exit and runs on. A launcher between them, such as `uv run`, exits with the status rather than dying by the signal, so that loop runs on there too.
- **A script takes this rule when it is created or next edited.** An existing script is not edited for this rule alone.
- **A script that holds a lock, temporary state, or a child process owes a test that signals it mid-run.** The test sends SIGINT or SIGTERM, then asserts that the script died by that signal and that nothing it held remains. It starts the script with its interpreter directly, since a launcher such as `uv run` hides the signal death. It is skipped on Windows, where a test has no way to send SIGINT or SIGTERM to the process it started. A script holding none of these owes no such test.
- **A script that ends by `exec`-ing its long-running process owes no interrupt handling for that process.** The `exec` replaces the script, so a signal reaches the process directly. A background child the script starts to outlive the `exec` is handed across it, and the script neither stops it nor waits for it. Such a child is handed across only where something else stops it, such as a container's teardown of its whole process tree. Anything else the script holds is released before the `exec`. A script that holds nothing else at any point before the `exec` owes no trap and no signal test. As PID 1, such as a container's entrypoint, it ignores a SIGTERM that arrives before the `exec`, so a stop waits for its timeout.

<!-- /include -->

## Interrupts in Python

<!-- include: CODESTYLE.md > Interrupts in Python -->

- **SIGINT and SIGTERM take one path.** The entry point installs one handler with `signal.signal` for both signals. The handler records the first signal and raises `KeyboardInterrupt`, and returns at once on any later one. While a `subprocess.Popen` child starts, it records the first signal without raising it, per the bullet on stopping that child. A later signal would cut the cleanup short, such as the SIGTERM that `uv run` forwards to a process group a Ctrl-C already reached. Python can run the later signal's handler at the first instruction of the first one's, before it records anything. So the handler also returns at once when the frame it interrupted is its own: `if received or (frame is not None and frame.f_code is on_signal.__code__): return`. A test of the handler calls it from a `sys.setprofile` hook inside its own first call, and expects the first signal recorded. The handler takes SIGINT only where `signal.getsignal(signal.SIGINT)` is still `signal.default_int_handler`, so a SIGINT inherited as ignored stays ignored. Asyncio's own handler raises on a second Ctrl-C, so code running an asyncio event loop installs this handler before `asyncio.run`. Then `asyncio.run` adds none of its own. While the loop runs an unfinished main task, the handler cancels that task through `loop.call_soon_threadsafe` in place of raising. Once `asyncio.run` returns or raises, the code raises `KeyboardInterrupt` whenever a signal was recorded. A cancel scheduled as the main task finishes does nothing, and no `CancelledError` comes out.
- **The entry point catches `KeyboardInterrupt` once, and any handler below it that catches the exception re-raises it.** It flushes standard output, then prints the line `CODESTYLE.md` "Interrupts" requires, then flushes standard error. A merged log then shows that line after the script's last output. Each write sits inside a `contextlib.suppress(OSError)` of its own, since each can write to a pipe whose reader the same Ctrl-C ended. One failing then does not skip the next. It then restores the default handler with `signal.signal(signum, signal.SIG_DFL)`, and re-sends the signal the handler recorded with `os.kill(os.getpid(), signum)`. The default action ends the process without Python's own exit handling. So the flush comes first, and no cleanup on this path relies on an `atexit` handler or a finalizer. The re-raise runs outside every `with` block and `finally` clause, such as at the `__main__` call site, since none of them runs after it. A process the re-sent signal does not end, such as PID 1 in a container, then calls `os._exit` with 128 plus the signal number. On Windows, `os.kill` ends the process with the signal number as its status, so there the entry point skips it and calls `os._exit(130)`. `os._exit` skips Python's shutdown flush, which would retry a write the suppression gave up on and exit 120.
- **What the script holds is released by `with` blocks and `finally` clauses as the exception unwinds.** A `subprocess.Popen` child is stopped in a `finally` clause, since leaving its `with` block does not stop it. The child is bound inside the `try` that clause closes, and the clause stops it only once it is bound. While `Popen` starts it, the handler records a signal without raising it. The code raises `KeyboardInterrupt` once `Popen` returns or raises, so a startup error never replaces the signal. A raise inside `Popen` would otherwise unwind past a child already started, which nothing then stops. The stop holds both signals, as the bullet on a module whose callers own the handler holds them around `Popen`. Inside that hold it calls `terminate()`, then `wait(timeout=...)`, such as 10 seconds, inside `contextlib.suppress(subprocess.TimeoutExpired)`. A `finally` inside the hold then calls `kill()`, then `wait()`, while `returncode` is still `None`. The handler passes over a second Ctrl-C, so a child that ignores SIGTERM would otherwise hold the script. Held, a first signal skips neither the kill nor the last `wait()`. The hold hands it to the saved handler once the child is reaped. That handler's `KeyboardInterrupt` then replaces any exception the stop ran under. The stop leaves a reaped child as it is, so the clause calls it from a `try` whose `finally` calls it again. A first signal can raise as the first call starts, before its hold, and the second call then stops the child whole. That relies on the handler passing over every later signal. That child runs without `shell=True`, so `terminate()` reaches the command rather than a shell around it. Where that child is a launcher, such as `uv run`, `kill()` reaches the launcher alone, so a script it started that outlasts SIGTERM keeps running.
- **Blocking work on a thread gets a stop the cleanup can reach, since the handler passes over every later signal.** The first signal raises in the main thread or cancels the main task. Neither stops a thread blocked in a call, such as a socket read. Leaving a `concurrent.futures` pool's `with` block waits for its threads, and runs every queued call first. `asyncio.run` waits for the default executor's threads before it returns, and those run `asyncio.to_thread` and `run_in_executor(None, ...)`. So code that runs blocking work on a thread gives each such call a stop. The cleanup first shuts a pool it owns down with `shutdown(wait=False, cancel_futures=True)`, so no queued call starts on a freed thread. It then stops each running call. It calls `shutdown(socket.SHUT_RDWR)` on the socket the thread reads, for example, since `close()` alone leaves the read blocked on Linux. That call sits inside a `contextlib.suppress(OSError)` of its own, since it raises on a socket already closed or reset. One failing then does not skip the next stop. Or it sets a flag the thread checks between timed calls. In a coroutine, a blocking call such as `time.sleep` holds the loop thread, so the cancel the handler schedules waits until that call returns. A coroutine runs such a call on a thread instead, under the stop above. A coroutine that catches `asyncio.CancelledError`, or a base class of it, re-raises every cancel it catches, so the cancelled main task ends. Before Python 3.12, `asyncio.wait_for` can swallow that cancel, so code that runs there does not call it. To wait for a sub-task it cancelled, a coroutine awaits `asyncio.wait({sub_task})`, which raises neither that sub-task's cancel nor its failure. Where `sub_task.cancelled()` is false, the coroutine then reads `sub_task.exception()`. It handles a failure there without replacing a cancel it re-raises. A plain `await` of the sub-task can raise the sub-task's cancel. Re-raised, that cancel can skip the rest of the coroutine's cleanup.
- **A module whose callers own the handler, such as a library, holds both signals around `Popen` and around a child's stop itself.** It saves each signal's Python handler and installs one that records the first signal. That one returns at once on any later signal, or when the frame it interrupted is its own. It starts or stops the child, then calls the saved handler with the recorded signal before it puts every saved handler back. A later signal then finds the hold, or a handler that has already recorded the first. That holds where the saved handlers share one record-first state, as the entry point's one handler does. That order leaves two windows, as the module swaps the hold in and as it puts the saved handlers back. In each, one signal can have the hold while the other has its saved handler. So there the hold calls the saved handler at once, with a first signal and the frame it interrupted. The saved handler's raise can then land in a put-back or between two. So can one from a pending signal, which `signal.signal` runs before its swap. So the module runs the put-backs a second time from a `finally`, which a record-first handler's single raise cannot cut short. A handler is put back only where the hold still stands. A put-back whose swap replaced something other than the hold, set by a handler `signal.signal` ran first, puts that back. So a change the saved handler made, such as ignoring a later SIGINT, stands. The saved handler's raise reaches a bound child, and replaces any error already unwinding, such as a startup error where `Popen` raised. A signal ignored or left to its default action has no Python handler, so the module does not hold it. Only the main thread runs a Python handler, so a call from any other thread holds nothing. A script that owns its handler may take this route around `Popen` instead of having that handler record the signal.
- **The rename over persistent state uses `os.replace`.** `os.rename` and `Path.rename` fail on Windows when the target exists.

<!-- /include -->

<!-- External -->

[docs-link]: https://docs.pytest.org/
[latest-link]: https://hatch.pypa.io/latest/
[mypy-link]: https://mypy-lang.org/
[pyright-link]: https://microsoft.github.io/pyright/
[ruff-link]: https://docs.astral.sh/ruff/
[uv-link]: https://docs.astral.sh/uv/
