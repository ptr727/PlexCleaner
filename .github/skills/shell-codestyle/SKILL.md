---
name: shell-codestyle
description: >-
  Governs Bash/shell script style for ptr727/ProjectTemplate fleet repos: when a bootstrap or
  host-tool script may be shell instead of Python, the mandatory set -Eeuo pipefail line, the
  pipefail-versus-early-reader pitfall, self-recursive command shims, self-locating scripts, the
  shellcheck-plus-shfmt clean-compile, the --help and unknown-argument rule, the SIGINT/SIGTERM
  rule, and the why-not-what comment rule. Use this whenever writing, reviewing, or editing a shell
  script (`.sh`, or an extensionless bash/sh shebang script), whenever deciding whether a new script
  should be Bash or Python, whenever a `curl`/`grep`/`jq`-style pipeline looks like it silently
  swallowed a failure, or whenever a script or probe writes a wrapper or shim named after a command
  it also calls. Triggers even when the task looks like a one-line tweak, because a missing
  `-e`/`pipefail` or a pipe its producer closes early stays invisible until it fails. Applies in any
  repo holding a shell script.
---

# Shell Codestyle

## Why this exists

This is the shell-specific half of the fleet's code style guide, kept in one place instead of
re-derived per repo or per session. Shell is the fleet's exception language, so its rules exist to
keep that narrow surface safe rather than to cover general scripting style.

## When shell, not Python

A bootstrap, a program that must run before the interpreter or a development toolchain exists, is
written in the platform's native shell. That is Bash on Linux and PowerShell on Windows. Logic that
needs its failure cases tested is Python, with a test under its own scripts tree's `tests/`
directory. The pattern is a platform-native entry point over shared Python logic.

## Rules

- **`shellcheck` is the linter and `shfmt` the formatter.** The clean-compile is `shellcheck`
  clean at default severity plus `shfmt -d`, both reporting nothing before a commit. CI enforces
  both, per `GOVERNANCE.md`'s hub-only "Running the Linters Locally (Known-Working Invocations)"
  section, and the hub's `scripts/docker_lint.py` runs the same pair headless. Neither is scoped
  to the `*.sh` glob alone. A tracked, extension-less script whose shebang names bash or sh joins
  the target list too. That is the shape a script meant to run as a bare command takes.
- **`set -Eeuo pipefail`, before the first command the script runs.** No header comment is
  required, so the `set` line may follow the shebang directly. A comment above it is allowed
  where it carries a specific non-obvious point. The no-summary rule in
  `comment-and-doc-style` still forbids one restating what the script contains. What matters is
  that nothing executes unguarded rather than which line number the `set` lands on.
  Without `-e` a failed command in the middle of a sequence lets the rest run against a state
  nobody checked. Without `pipefail` a pipeline reports the exit of its last stage. So a fetch that
  failed reads as an answer when a parser downstream succeeds on an empty input. `-E` carries an
  `ERR` trap into functions and command substitutions. So a script that later adds one is not
  surprised by where it does not fire. A deliberately POSIX `#!/bin/sh` script, in practice a git
  hook that must run before any toolchain exists, takes `set -eu` instead. The bash form
  aborts such a hook wherever `/bin/sh` is a dash that predates its `pipefail` option, which
  rejects `set -o pipefail`. Dash reads `-E` as its emacs editing option.
- **A reader that stops early needs its producer read first.** Under `pipefail`, a producer
  writing to a closed pipe exits non-zero. So `curl ... | grep -q` reports a successful fetch as a
  failure whenever the match is found early enough. Capture the output, then search it.
- **A shim named for a command resolves that command by absolute path.** A wrapper named `jq`,
  placed ahead of the real one on `PATH`, that calls `command jq` or a bare `jq` calls itself. That
  is because `command` skips functions and aliases but not the `PATH` search. Every call starts
  another copy of the wrapper, so the chain grows until something stops it. Run `hash -r`, then
  capture the real path with `type -P` before changing `PATH`. Stop unless it is an absolute path
  that is not the shim itself. Compare the two as files with `[ "$real" -ef "$shim" ]` rather than
  as spellings. Run that test again once the shim is written, removing the shim where it fails.
  Call the real path from inside the shim. An inherited `PATH` can already hold the shim,
  under a symlinked spelling too, and a `.` entry yields a relative path. `type -P` prints a hashed
  path without checking that the file is still there, and `-ef` is false while the shim is not yet
  written. So a shim deleted and rebuilt at an already-hashed path passes a test made only before
  the write while the hash is left in place. `command -v` is not a substitute, since it prints the
  bare name for a shell function of that name.
- **Self-locating, never dependent on the caller's directory.** A script resolves its own
  directory from `BASH_SOURCE` and references its payloads through it. That is because the working
  directory at invocation is not a property of the script.
- **`shellcheck` clean, and a deliberate exception carries its reason inline.** A
  `# shellcheck disable=SCxxxx` names why the rule does not apply here, so the next reader can
  tell a considered exception from an unread warning. The hub's own `repo-config/configure.sh` is
  the worked example. Its `SC2016` disables sit only where shellcheck flags a single-quoted `jq`
  program or GraphQL query that must stay unexpanded. Each carries its reason on the same line.
- **Comments say why, never what.** The code states what it does. A comment restating it goes
  stale silently, where a comment carrying a reason fails visibly when the reason stops being
  true.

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

## Interrupts in Shell

<!-- include: CODESTYLE.md > Interrupts in Shell -->

- **Cleanup of temporary paths and locks runs in the script's `EXIT` trap, set before the `INT` and `TERM` traps.** Bash runs that trap when SIGINT or SIGTERM ends the script, as well as on a normal exit. Set after the `TERM` trap, it does not run when that trap's re-sent SIGTERM ends the script.
- **Every script sets an `INT` trap and a `TERM` trap, which stop its children and re-raise the signal.** Each one first ignores SIGINT and SIGTERM with `trap '' INT TERM`. Bash can run a trap between any two commands of a trap already running. So a signal arriving during the cleanup would otherwise restart the bound below, or end the script by another signal. It then sends SIGTERM with `kill` to the children the script started, and waits for them for at most a bound, such as 10 seconds. A child that ignores SIGTERM would otherwise hold the trap, so at Ctrl-C the script would hang. It polls them with `kill -0`, which succeeds while any of them still runs, and runs `sleep 0.1` between polls. Where one still runs at the bound, it reads `jobs -pr` again into a second array and sends SIGKILL to those with `kill -s KILL`. Then `wait "${pids[@]}"` reaps them. A bare `wait` would also wait on every process substitution, which the bound never reaches. It then prints the line `CODESTYLE.md` "Interrupts" requires. Last, it clears its own trap with `trap - INT` or `trap - TERM` and re-sends the signal to the script with `kill -s INT "$$"` or `kill -s TERM "$$"`. It ends with `exit 130` or `exit 143`, which runs only where the re-sent signal does not end the script, such as PID 1 in a container. The trap reads the children's process IDs into an array with `mapfile -t pids < <(jobs -pr)`, which lists the background children still running. Bash lists a child from the moment `&` starts it, so one the signal interrupts before the script stores `$!` is stopped too. Bash reaps a child as it exits rather than at the script's own `wait`, and drops it from the list then. So a child that exited before the trap ran, whose process ID the system may have reused, is not signaled. A trap skips stopping the children while `${#pids[@]}` is 0, a test `set -u` allows on an empty array in every Bash version. Each `kill` sent to the children takes `2>/dev/null`, since a child that already exited makes it print an error. Each `kill` but the polling one takes `|| :`, and so do the `sleep` and the `wait`. Under `set -e`, a non-zero status from any of them would end the trap before the line prints. The polling `kill -0` is the loop's condition, which `set -e` does not read. SIGTERM is the signal sent because a background child ignores SIGINT. The trap sends it once. Bash before 5.2 drops a SIGTERM that a child takes before it resets the traps it inherited, so the bound ends that child. Other cleanup stays in the `EXIT` trap. A script that the `exec` case in `CODESTYLE.md` "Interrupts" frees from owing a trap sets neither trap.
- **A long-running external command runs in the background, and the script waits for it with `wait "$pid"`, so its exit status reaches `set -e`.** Bash runs a trap only after a foreground command returns, while a trapped signal ends a `wait` at once. Only the script's own shell starts such a child. One that a subshell or a pipeline element starts never reaches the script's `jobs -pr` or its `wait`. A background child that reads standard input takes `<&0`, since bash otherwise gives it `/dev/null`. The trap's `kill` reaches only the one process `jobs -pr` lists for each job. So a function, a group, a subshell, a pipeline, or `sh -c` runs in the foreground instead. There the trap runs once the command it interrupted returns, so nothing the script started is orphaned. A launcher, such as `uvx`, `uv run`, `uv pip install`, `dotnet`, or `xargs`, may run in the foreground too. One that does not stop the tool it starts on SIGTERM must run in the foreground. `uv pip install` is one when it builds an editable install or an sdist through a build backend that outlives uv on SIGTERM. A background child starts with SIGINT ignored, and the tool a launcher starts inherits that. So at Ctrl-C the tool runs on until the trap's SIGTERM reaches it through the launcher. In the foreground, Ctrl-C reaches the whole process group, the tool included. A SIGTERM sent to the script alone runs its `TERM` trap only once that foreground command returns. So a stop that must be prompt signals the process group. That group holds only the script and its command where the script leads it, as `setsid` starts one. The `exec` case in `CODESTYLE.md` "Interrupts" is the exception. The process a script `exec`s into replaces it, and a child handed across that `exec` is not waited for.
- **A deliberately POSIX `#!/bin/sh` script, such as a git hook, adapts the bullets above to what dash lacks.** Dash runs no `EXIT` trap when the re-sent signal ends the script. So the `INT` and `TERM` traps release the temporary paths and locks themselves, and the `EXIT` trap still covers an ordinary exit. A `/bin/sh` that is bash runs the `EXIT` trap after the signal trap too. So a release that cannot run twice, such as a lock's, sets its variable back to `""`. POSIX sh has no arrays, so the script runs one background child at a time. The trap takes that child's process ID from `${!:-}`, the special parameter `!` with a default, which is valid POSIX and safe under `set -u`. `$!` holds the ID from the moment `&` starts the child. Right after its `wait "$!"`, the script stores `$!` in a scalar, such as `reaped`. Right after `&` starts the next child, it sets `reaped` back to `""`, since the system may give that child the reaped one's process ID. Every variable the script sets for a trap to read, `reaped` and each temporary path included, is set to `""` before the traps are set. Under `set -u`, an unset one would end the trap before the signal is re-sent. A trap skips the child's `kill` and `wait` while `${!:-}` equals `reaped`. Both are empty until the script starts a child. They match again once the script has waited for it, when the system may have reused its process ID. Dash drops a SIGTERM that the child takes before it resets the traps it inherited. A trap running right after `&` can send it that early. So the trap sends SIGTERM once more at its second poll. A child that escalates on a second SIGTERM, as a .NET console app does, runs in the foreground. This trap stops only a background child. A trap also skips the removal of a path still empty.

<!-- /include -->
