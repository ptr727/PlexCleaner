# Python Code Style: Full Reference

## Formatting and linting

- **`ruff format` is authoritative.** Don't argue with the formatter, and if it reformats your
  code, that's the final form. Configure (line length, target version) in `pyproject.toml`
  `[tool.ruff]`, not via inline `# fmt:` directives.
- **Run `ruff check --fix` before committing.** Most ruff lint rules have safe autofixes, let the
  tool handle them. The configured rule families are listed under `[tool.ruff.lint]` `select`. Add
  new rule families project-wide rather than scattering inline `# noqa` markers.
- **`# noqa` is a last resort.** When you must use one, scope it narrowly (`# noqa: E501`, not
  bare `# noqa`) and add a short comment on the same line explaining why. False-positive patterns
  that recur across the codebase belong in `[tool.ruff.lint]` `ignore` or per-file
  `[tool.ruff.lint.per-file-ignores]`, with a comment. Porting an existing codebase is not a
  license to add `ignore` / `per-file-ignores` blocks to mute newly surfaced lint. Fix it. The `D1`
  exemption for tests and scripts, per "Docstrings" below, is not such a block.

## Comments

- **Inline `#` comments**: keep tight and local. One line is preferred. However, multi-line is fine
  when you need to document a non-obvious implementation constraint, a local trade-off, or
  coupling that future edits could easily break. Keep that rationale next to the affected block so
  the reviewer/maintainer sees it at edit-time.
- **Don't explain what the code does.** Well-named identifiers handle that. Don't reference the
  current task ("added for X", "used by Y"), which belongs in the PR description.

## Docstrings

- Follow [PEP 257][pep-0257-link]. Focus docstrings primarily on the behavior contract (what
  callers and tests can rely on), public semantics, and edge-case expectations.
  Implementation-local rationale belongs in inline `#` comments, not docstrings.
- A short one-liner is fine for trivial functions and tests with self-documenting names.
- For non-trivial behavior, write a one-line summary, blank line, then a details paragraph.
  Non-trivial behavior covers non-obvious test scenarios, contracts a test pins, edge
  cases callers must know about, and design trade-offs that are load-bearing for future
  maintainers. Multi-paragraph docstrings are fine when
  the contract earns it.
- Design notes belong in the code (docstrings or inline comments). They do NOT belong in
  `HISTORY.md`, which is end-user release notes, not a design log.

Whether a public API must have a docstring depends on whether the project is published to PyPI:

- **A project published to PyPI documents its public API**, since callers outside the repository
  read it. Its `[tool.ruff.lint]` `select` includes `D1`, the rules that report a public module,
  package, class, method, or function with no docstring. `D1` is never turned off for the package
  under `src/`.
- **Select `D1`, not the whole `D` family.** The other `D` rules check docstring format, which
  following PEP 257 already covers.
- **Tests and scripts in that repository are exempt**, through `per-file-ignores` entries that name
  their directories, such as `"tests/**" = ["D1"]`.
- **In any other Python project, docstrings are encouraged and `D1` is optional.** A missing
  docstring there is not a review finding.

## Type hints

- **Types are explicit, the counterpart of the .NET rule against `var`.** Every first-party
  function annotates its parameters and its return, a private function and a test helper included.
  Each type checker CI runs is strict over the code and its tests alike, per `SKILL.md`
  "Toolchain".
- **A generic names its element types**, `dict[str, int]` and never a bare `dict` or `list`.
- **A value whose inferred type is `Any` or unknown is annotated where it enters our code**, as in
  `data: dict[str, Any] = json.loads(text)`. `Any` is for a value that really is mixed, such as
  parsed JSON. Neither checker's strict mode reports an unannotated `json.loads` result, so the
  author owes this one. A local whose type the checker already infers in full needs no annotation.
- **Use modern syntax**: `list[int]` not `List[int]`, `dict[str, X]` not `Dict[str, X]`,
  `X | None` not `Optional[X]`, `from __future__ import annotations` only when needed for forward
  references.
- **Don't hedge that syntax for an older interpreter.** In the hub, the lint-only `pyproject.toml` pins
  `target-version` / `python_version` to 3.13, the line its root `.python-version` selects. `spec/host-tools.json`
  carries that as the host floor `scripts/host_gate.py` enforces. As a result of both, 3.10+-only syntax
  (`X | None`, `match`, etc.) needs no quoting and no `typing.Union` fallback on that account alone. It also needs no
  `from __future__ import annotations` guard on that account alone. Add that import only when a real forward reference
  needs it, per the bullet above. Named exceptions carry a lower floor on purpose and say so
  themselves. They are `scripts/skills_install.sh`, the `install-skills.*` bootstrap scripts, and
  `spec/resolve_description.py`. `scripts/skills_install.sh` and the `install-skills.*` bootstrap
  scripts must run on whatever interpreter a host already has before this floor's toolchain exists
  to install one. `repo-config/configure.sh`'s own bootstrap probe accepts
  `spec/resolve_description.py` down to 3.7 for the same reason. `spec/resolve_description.py`
  also carries `from __future__ import annotations` for exactly that purpose rather than out of
  habit. No other `spec/` code has a reason to hedge. Therefore that import or a quoted annotation
  appearing anywhere else in `spec/` is a sign this one exception got copied. It is not a pattern
  to follow.
- **Live first-party code is fixed, never excepted.** A type error in it is corrected in the code,
  and a new port doesn't change that.
- **A third-party library with missing or partial types is handled in this order:**
  1. Use the library's own types, or a maintained stub package such as `types-PyYAML`.
  2. Write a thin typed wrapper, so the untyped call sits in one place. The wrapper binds the
     untyped symbol to a name with a declared type, and calls it through that name. The declared
     type is a `Callable`, or a small `Protocol` where a call passes keywords. A class binds to a
     `Callable` returning a small `Protocol`. The import line carries the ignore step 3 describes
     only where the checker still reports it, once per library. The binding line does so on the
     same terms, once per wrapped symbol. For example:

     ```python
     _scale: Callable[[float, float], float] = untyped.scale


     def scale(value: float, factor: float) -> float:
         return _scale(value, factor)
     ```

  3. For a one-off, ignore the one line, naming the rule and the reason. The form is
     `# pyright: ignore[<rule>]  # <reason>` for pyright and `# type: ignore[<code>]  # <reason>` for
     mypy.
- **A local stub file is only for a small, stable, heavily used library that ships no types.** A
  checker reads a local stub ahead of the installed package. So a stub for a library that ships its
  own types, such as Home Assistant, replaces those types and hides later improvements to them.
- **Never exclude a file or folder to get past a type error, and never switch a rule off
  project-wide.** `CODESTYLE.md` "Analyzer Diagnostics and Suppressions" allows a config-level
  suppression in general, and a type checker's rules do not take it. The one config entry allowed
  is mypy's `ignore_missing_imports`, since it only stops the import error. It is always per named
  module and never global. It is for an untyped module. In a lint-only directory it is also for a
  third-party module the check does not install. CI runs mypy there with no library or stub
  present. A value from such a module is annotated where it enters our code. A directory that
  declares its requirements is a build-profile one, and installs its types.
- **Retired Python, neither run nor maintained any more, is the one exception to these rules.** It
  stays outside the declared Python directories and owes no annotation or type check, where a
  registry `driftNote` naming `(python.directories.coverage)` records it with its reason. Where the
  root is the checked directory, the root ruff config excludes the retired folder instead, and the
  same note names it. The maintainer decides that note, never an agent.
- **A stale ignore fails the check.** mypy's strict flags include `warn_unused_ignores`, which
  does it. pyright's strict mode leaves the equivalent off. So the config of a pyright that CI runs
  sets `reportUnnecessaryTypeIgnoreComment` to `"error"`. Where CI runs mypy too, that config also
  sets `enableTypeIgnoreComments` to `false`. pyright then reads only its own `# pyright: ignore`
  comments and never judges mypy's. A line both checkers report carries both comments, mypy's
  first.

## Naming

- `snake_case` for functions, methods, variables, modules, package directories. A module's file
  name follows CODESTYLE.md's "Script and Utility File Names".
- `PascalCase` for classes, type aliases, type vars, enum members.
- `UPPER_SNAKE_CASE` for module-level constants.
- Single leading underscore for module-private, double leading underscore for name-mangled (rare,
  and usually means rethink the design).

## Imports

- **Let ruff sort imports.** `[tool.ruff.lint]` `select` includes the `I` rule family
  (isort-equivalent). Don't hand-sort.
- Standard library first, then third-party, then first-party (the project itself), each block
  separated by a blank line, which ruff enforces automatically.
- Avoid wildcard imports (`from x import *`) outside `__init__.py` re-exports.

## Patterns to avoid

- **Don't add backward-compat shims, `# removed` markers, or rename-to-`_` for unused vars**, just
  delete. Git history is the audit trail.
- **Don't add error handling for impossible cases.** Trust internal code, and validate only at
  boundaries (user input, parsed config, external APIs).
- **Don't use exceptions for expected control flow.** Exceptions are for unexpected states.
- **Don't suppress errors silently** (`except Exception: pass`). Either handle the specific
  exception and document why it's safe, or let it propagate.
- **Don't leave a text-mode `subprocess` call to the locale's encoding.** Every call that reads
  or writes a pipe as text (`text=True`, `universal_newlines=True`, or an `errors` argument) names
  the encoding its child uses on that pipe. Below Python 3.15, a call that names none encodes and
  decodes with the locale encoding unless UTF-8 Mode is on. That encoding follows the host's
  locale, usually UTF-8 on Linux and the ANSI code page on Windows. The omission therefore looks
  correct on a UTF-8 host. On any other, a Windows host being the common case, it misreads or
  rejects non-ASCII output from a child writing UTF-8. No static check in the ruff, pyright, or
  mypy toolchain looks for the omission in a subprocess call. Naming the encoding settles how the
  bytes are translated, not what a byte or character outside that encoding is worth. Each call
  decides that with its own `errors` argument, and the strict default decides it by raising. A
  call whose child is a Python interpreter also owes that child the matching encoder. Below
  Python 3.15 the child's own streams take the locale encoding too. Pass `PYTHONIOENCODING=utf-8`
  in the child's environment. A child run with `-I` or `-E` ignores that variable, so give it
  `-X utf8` on its command line instead.

<!-- External -->

[pep-0257-link]: https://peps.python.org/pep-0257/
