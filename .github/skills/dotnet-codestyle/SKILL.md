---
name: dotnet-codestyle
description: >-
  Governs C#/.NET code style for ptr727/ProjectTemplate fleet repos: the zero-warnings build policy
  and its clean-compile task chain, central build and package props, C# language and naming
  conventions, XML documentation, analyzer suppression scope, the library-versus-application
  logging split, async and error-handling patterns, console-app interrupts, xUnit v3 and
  AwesomeAssertions testing, and AOT-compatible project configuration. Use this whenever writing,
  reviewing, or editing a .cs file, a .csproj, Directory.*.props, or global.json, whenever
  choosing where to suppress an analyzer diagnostic, whenever a NuGet library needs to log without
  depending on Serilog directly, or whenever writing or reviewing an xUnit test or a console app's
  entry point, signal handling, child-process execution, or exit status. Triggers even when the
  task looks like a small local fix ("just silence this warning", "add a quick log line"), because
  each of these rules erodes one file at a time. Applies only to a repo's .NET side.
---

# .NET Codestyle

## Why this exists

This is the .NET-specific half of the fleet's code style guide, kept in one place instead of
re-derived per repo or per session. CODESTYLE.md's General section still owns the rules every
language shares (clean-compile verification as a concept, the suppression-scope order, tooling
casing in prose). On top of that, this Skill is everything specific to a C#/.NET project. That is
the concrete `.NET Format` task chain, the analyzer configuration that makes the zero-warnings
policy real, and the language, naming, logging, and testing conventions.

## Build requirements

### Zero warnings policy

All builds must complete without warnings, enforced as follows:

- **The `.NET Format` clean-compile task.** It chains `CSharpier Format` -> `.NET Build` ->
  `dotnet format style --verify-no-changes`. A repo carries those task definitions in its
  own `.vscode/tasks.json`, matching the canonical `vscode-tasks.json` snippet at
  `github.com/ptr727/ProjectTemplate/blob/main/catalog/snippets/configs/vscode-tasks.json`. Run
  the `.NET Format` task after any code change, before commit. To run it natively instead,
  reproduce that exact task chain (`CSharpier Format`, then `.NET Build`, then
  `dotnet format style --verify-no-changes --severity=info --verbosity=detailed`), reading it from
  that same canonical snippet. Reproduce it without dropping or loosening any argument. Bare `dotnet format`
  alone, skipping CSharpier or the build, is not sufficient.
- **Analyzer configuration.** `<EnableNETAnalyzers>true</EnableNETAnalyzers>` with
  `<AnalysisLevel>latest-all</AnalysisLevel>` and `<AnalysisMode>All</AnalysisMode>` (the full
  analyzer set), plus `<TreatWarningsAsErrors>true</TreatWarningsAsErrors>`. With that, any diagnostic
  the build surfaces as a warning fails it. `EnforceCodeStyleInBuild` is left unset, so the IDE code-style
  rules do not run in the build. The `dotnet format style` step fails on their findings instead, at
  suggestion severity and above. Such a diagnostic must be fixed or deliberately suppressed at the
  narrowest scope that fits (see Analyzer suppressions below), never left to accumulate. IDE0079 is
  the exception, since neither that step nor the build reports it. Remove a suppression the IDE
  flags under IDE0079 only once the format step and every configuration and target framework CI builds pass without it.
- **CI lint backstop.** CI runs the clean-compile checks on every PR as the authoritative gate.
  Husky.Net is wired from the canonical `catalog/snippets/husky/` config in the hub, hub-local
  and not carried into every fleet repo. Its hook needs a .NET tool manifest declaring
  Husky.Net, which the snippet does not ship. A repo keeping no such manifest takes the other
  canonical shape, `catalog/snippets/pre-commit/`, and so does a repo that simply prefers the
  `pre-commit` framework. Each shape carries whichever language checks its own repo keeps.
  A repo may also wire an equivalent hook of its own at `.husky/pre-commit`, enabled with
  `core.hooksPath`. That hook sources nothing, since the husky snippet's own hook sources
  a file only `dotnet husky install` generates. That path and `.pre-commit-config.yaml` are the
  ones the audit reads.
  GOVERNANCE.md's hub-only "Running the Linters Locally (Known-Working Invocations)" section
  carries the obligation itself, what the hook must cover, its audit treatment, and the
  per-clone enablement steps.

**A new port is not a license to silence diagnostics.** Brownfield or just-ported status never
justifies relaxing analyzer severities or muting newly surfaced warnings. Fix them.

### Central build and package configuration

Shared MSBuild configuration is centralized at the repository root, never duplicated per project:

- **`Directory.Build.props`** carries the properties every project shares. Those are the analyzer set and
  `TreatWarningsAsErrors` from the zero-warnings policy above, plus `TargetFramework` where
  uniform, and any repo-wide build metadata. A `.csproj` carries only what
  is genuinely project-specific (`OutputType`, `IsPackable`, project references).
- **`Directory.Packages.props`** owns central package management. It sets
  `ManagePackageVersionsCentrally` to `true` (in this file, not `Directory.Build.props`) and
  declares every dependency version once as a `PackageVersion` item. As a result, a `.csproj`'s
  `PackageReference` items are versionless. One file to review on a bump, one Dependabot surface,
  no version skew between projects.
- **`global.json`** is required in every .NET repo, carried from the hub's
  `catalog/snippets/configs/global.json`. It selects the SDK line with an `sdk` block.
  The example also carries the `test` runner key, which only a repo with an MTP-based test project
  adds (see Testing conventions below). A repo still on VSTest leaves the `test` key out, since it
  switches `dotnet test` to the MTP driver:

  ```json
  {
      "sdk": {
          "version": "10.0.100",
          "rollForward": "latestFeature",
          "allowPrerelease": false
      },
      "test": {
          "runner": "Microsoft.Testing.Platform"
      }
  }
  ```

  With `latestFeature`, `10.0.100` means the newest installed 10.0.x SDK. It is a floor on the
  line rather than a pin to one release, so it never goes stale and is not Dependabot-managed.
  `allowPrerelease` is `false` because it defaults to `true` outside Visual Studio, which would let
  a 10.0 preview band win. Without the block, the `dotnet` host picks the newest installed SDK. A
  host carrying a newer major than CI then runs `dotnet format`, `dotnet build`, and `dotnet test`
  on a different SDK than CI does.

  The major tracks the repo's .NET TFM (`net10.0`), never a `netstandard` target an analyzer or
  source-generator project carries beside it. It moves only with that TFM (`11.0.100` alongside
  `net11.0`), and such a project's fixed `LangVersion` moves with them. The line is the
  repository's own choice, per `CODESTYLE.md` "Toolchain Versions", so a repository may lead or
  lag the hub's baseline. Its move edits `global.json`, the TFM, its devcontainer image tag, and
  any analyzer project's fixed `LangVersion` together, in that repository alone. A move that drops
  a multi-targeted project's lowest .NET target framework also moves its `netstandard`-conditioned
  `LangVersion` to the new lowest's C# version. It re-checks the suppressions the dropped framework
  needed, per the paragraph on them below.
  Every line move also edits the repository's local .NET tool manifest where a tool lags the line.
  An entry with `"rollForward": false` runs its tool only on a runtime the tool was built for. So
  a tool whose newest release ships no build for the repository's line fails on a host holding
  only that line's runtime. Husky.Net and dotnet-outdated-tool have each lagged a .NET line this
  way. Such an entry sets `"rollForward": true`, and every other entry keeps its value. A resync
  carries the `global.json` baseline's `sdk` `rollForward` and `allowPrerelease` and never changes
  the repository's `sdk.version`. The hub's workflows install the line the calling repo's own `global.json`
  selects, through `setup-dotnet`'s `global-json-file`, so CI follows each repo's file. A repo
  carrying no `sdk.version` fails the validate workflow's lint job, since every repo states its
  line. The other jobs install `10.x`, the baseline's major, which the hub's tests hold to the
  baseline. The hub's host installers install the line the `catalog/snippets/configs/global.json`
  baseline selects, named in each installer and held equal to the baseline by the hub's tests.
  The Linux one adds the newest line the feed carries, and every other line under `--optional`
  with `dotnet` named. The Windows one adds the major above it and the two below it under
  `-Optional` with `dotnet` named, skipping one winget does not carry. A fleet-wide move is a hub
  change to that baseline, the installers, that fallback, and the devcontainer snippet's image tag.
  A repository not yet moved keeps building on its own line.

  A multi-targeted project (`<TargetFrameworks>net10.0;net11.0</TargetFrameworks>`) still has one
  selector. Its `global.json` names the highest target framework's line, since that SDK builds
  every target framework, so the release and the pack run on it. Where `Directory.Build.props`
  sets a singular `TargetFramework`, the multi-targeted `.csproj` clears it, since a singular value
  wins and builds one framework only. Its test projects run each framework under that framework's
  own runtime. So the repository passes the hub's `validate-task.yml` a `dotnet-versions` input
  naming every line, the `global.json` line first, such as `'["11.0", "10.0"]'`. Each line then
  runs as its own unit-test leg, with every line installed beside the selected one. An entry
  leading with another line fails the run. The project leaves `LangVersion` unset, outside a
  `netstandard` target's own group. On its higher target frameworks alone, it suppresses what the
  lowest cannot compile, per the multi-targeted `LangVersion` paragraph below.

  A restore-time target that installs the hooks also runs once per target framework in such a
  project, since `CollectPackageReferences` does. A target running `dotnet husky install` before
  `Restore` and `CollectPackageReferences` is one. Two installs then write `core.hooksPath` at once
  and can collide on git's config lock. So its condition adds
  `And ('$(TargetFrameworks)' == '' Or '$(TargetFramework)' == '')`. That runs it in the outer
  build only, as often as a single-targeted project runs it. The condition holds in both shapes, so
  it stays correct when a project drops to one target framework. `'$(TargetFramework)' == ''` alone is never true in a
  single-targeted project, so there the install would silently stop running.

  A developer host now needs a release SDK on the repository's line, 10.0.x for the fleet default
  today. A host holding only another major, or only a 10.0 preview, fails with a clear error. It
  reads "A compatible .NET SDK was not found" rather than silently drifting. The hub's host
  installers install the fleet default line's SDK by default. A host building a repository on
  another line adds that line's SDK. The Linux `--optional` set, the Windows `-Optional` set for
  a major it covers, each with `dotnet` named, or a direct install provides it. On Linux, a package feed carrying no package for the default line is named in a
  warning and in the report.

**`LangVersion` is left unset** in every `.props` or `.targets` file the repo holds and every
project targeting a .NET TFM. A `netstandard` target's own group in a multi-targeted project is
an exception, stated below. The SDK's own targets derive it, which is the point. The C# version then follows the TFM (`net10.0` gives C# 14 under any SDK). Never set it
anywhere to `latest`, `latestMajor`, or `preview`, and never set `EnablePreviewFeatures`, which
reaches `preview` through the SDK. Those float with the installed SDK's compiler. A newer
SDK then has IDE0028 suggest a syntax the older SDK cannot compile (CS8652), so no single source
text passes `dotnet format style --verify-no-changes --severity=info` on both. A `netstandard`
analyzer or source-generator project is one exception to leaving it unset. Unset, it compiles
at C# 7.3, which `Nullable` `enable` refuses (CS8630). So it sets a fixed number in its own
`.csproj`, the TFM's C# version (`14` beside `net10.0`), which does not float.

A multi-targeted project leaves `LangVersion` unset too. Each target framework then compiles at its
own default C# version, C# 14 for `net10.0` and C# 15 for `net11.0`. A `netstandard` target in
such a project is the exception. Its default C# version, 7.3 or 8.0, cannot compile source
written for the lowest .NET target framework's C# version. It sets
`LangVersion` in a `PropertyGroup` conditioned on that framework alone, in the project's own
`.csproj` like the suppressions below. The number is the C# version
of the project's lowest .NET target framework (`14` for `netstandard2.0` beside `net10.0`). Shared
source is written for the project's lowest target framework, a `netstandard` one included, since
that build compiles all of it. An analyzer can then ask a higher build for a fix the lowest cannot compile. That is newer
syntax, or an API the lowest framework lacks. IDE0028 asks the `net11.0` build for C# 15's
collection form, such as `[with(StringComparer.OrdinalIgnoreCase)]`, which C# 14 cannot parse.
Such a rule is suppressed on each higher target framework alone. A `NoWarn` in a `PropertyGroup`
conditioned on that framework does it, with a comment saying why. The group sits in each
multi-targeted project's own `.csproj`, never in a `Directory.Build.props`, which also reaches
single-targeted projects:

```xml
<!-- IDE0028's C# 15 collection form does not compile on net10.0. net10.0 enforces the rule on shared source; code only net11.0 compiles goes unchecked. -->
<PropertyGroup Condition="'$(TargetFramework)' == 'net11.0'">
  <NoWarn>$(NoWarn);IDE0028</NoWarn>
</PropertyGroup>
```

It is suppressed nowhere else: not with `[SuppressMessage]`, not in an `.editorconfig`, not on the
lowest target framework, and never with `#pragma`. Each of those either silences the lowest build
too or hides the suppression from the drift rule below. The
lowest build keeps enforcing a syntax rule over the source it compiles. Code only a higher target
compiles, such as an `#if NET11_0_OR_GREATER` block, goes unchecked by the rule. So does a rule about
an API the lowest framework lacks, which the lowest build never reports. The comment states that
cost. When the lowest
target framework is dropped, each conditioned suppression is re-checked against the new lowest.
One whose fix the new lowest compiles is removed, and the same change applies that fix, such as
IDE0028's newer form. So the code is written for the line it now builds on. A condition naming one
framework, such as `== 'net11.0'`, would otherwise keep suppressing after `net10.0` is dropped. The
drift rule below catches a leftover on the new lowest target framework, or in a project left with
one. A suppression still on a higher framework is re-checked by hand.

`AnalysisLevel` stays `latest-all` with `AnalysisMode` `All`, since it is not what floats the syntax. The `sdk` block
and an unset `LangVersion` together guarantee the same SDK major and C# version locally and in CI.
Analyzer output can still differ between feature bands on one line, such as a distro-packaged
1xx SDK against CI's latest band.

A repo whose projects still carry per-project analyzer settings or versioned `PackageReference`
items is drifted. Move the shared property or version up to the root file rather than editing it
in place. A repo with no `global.json`, a `global.json` with no `sdk` block, or a `LangVersion`
the rule above does not allow is drifted too. So is an `sdk` block whose `version` is not exactly
the TFM major's `.0.100` (`10.0.100`). So is one whose `rollForward` is not `latestFeature` or whose
`allowPrerelease` is not `false`. Any later version is a higher floor, such as the `10.0.404` that
`dotnet new globaljson` writes on a newer host. It refuses a host whose newest SDK on the line is
older, such as a lagging distro-packaged one. A `TargetFramework`-conditioned `NoWarn` is drifted
in a project targeting one framework, and wherever its condition names the project's lowest target
framework.

### Build tasks

Run these from VS Code's task runner (Terminal -> Run Task) or an agent's task-running tool. The
clean-compile tasks are carried unchanged, and a repo adds its own convenience tasks (tool
updates, dependency upgrades, benchmarks) on top:

- `.NET Build`: build with diagnostic verbosity *(clean-compile)*
- `CSharpier Format`: auto-format code with CSharpier *(clean-compile)*
- `.NET Format`: run CSharpier and build, then verify formatting and style with
  `--verify-no-changes` *(clean-compile, the task to run after edits)*

## Tooling and editor

- **CSharpier** is the primary code formatter, invoked by the `CSharpier Format` task or
  `dotnet csharpier format --log-level=debug .`.
- **`dotnet format`** verifies style:
  `dotnet format style --verify-no-changes --severity=info --verbosity=detailed`.
- **`dotnet-outdated-tool`** checks for dependency updates, and Nerdbank.GitVersioning owns
  version management.
- CI is the authoritative lint backstop. A repo already keeping a .NET tool manifest declaring
  Husky.Net wires its local pre-commit hook from `catalog/snippets/husky/` in the hub. That snippet is hub-local
  and not carried into every fleet repo. A repo keeping none, or one preferring the `pre-commit`
  framework, takes `catalog/snippets/pre-commit/` instead. Either shape covers the shared doc
  gates alongside the language checks. Each snippet's own README names the per-clone steps and
  the second file to copy alongside it.
- **Required VS Code extensions**: CSharpier, markdownlint, CSpell. Use the workspace settings
  without overrides.

## Coding standards and conventions

Key rules: no `var` (always explicit types), file-scoped namespaces, Allman braces, Nullable
enabled, modern C# features (primary constructors, pattern matching, collection expressions). XML
documentation is on by default, and only a project that is not a library may opt out, per
`references/conventions.md` "Comments and documentation". Private fields use `_camelCase`,
static fields `s_camelCase`, constants PascalCase. Member ordering follows StyleCop SA1201 by kind
first, then SA1202 by access within one kind. SA1202 applies to every file of a library and to a new
file in any project. In an existing file of any other project, a new member goes beside the
members it works with, within the other ordering rules.

For the documentation and SA1202 rules, a library is a project published as a NuGet package that
other code references, as in "Error handling and logging" item 2. An application and a test project
are not libraries.

For language features, naming, code structure, and XML documentation examples, see
`references/conventions.md`.

## Analyzer suppressions (.NET)

CODESTYLE.md's General section sets the suppression-scope order fleet-wide: narrowest scope first,
symbol-scoped before project-scoped before repo-wide. That section allows suppression only for a genuine false-positive or a
deliberate, documented exception, never a blanket relaxation to get a brownfield port to build.
The .NET mechanics, narrowest first:

- **Never use `#pragma warning disable`** to silence an analyzer.
- **Symbol-scoped**: a `[System.Diagnostics.CodeAnalysis.SuppressMessage(...)]` attribute with a
  `Justification`, on the specific member or type:

  ```csharp
  [System.Diagnostics.CodeAnalysis.SuppressMessage(
      "Design",
      "CA1034:Nested types should not be visible",
      Justification = "https://github.com/dotnet/sdk/issues/51681"
  )]
  ```

- **Framework-scoped**, in a multi-targeted project only: a `NoWarn` in a `PropertyGroup`
  conditioned on a target framework other than the project's lowest. It is for an analyzer whose
  fix the lowest target framework cannot compile, and "Central build and package configuration"
  states the rule. It is the only rung for such a rule. Every other rung either silences the lowest
  build too, which must keep enforcing it, or hides the suppression from the drift rule.
- **Project-scoped** (e.g. a test project): a `dotnet_diagnostic.<RULE>.severity` entry in that
  project's own `.editorconfig`, with a comment explaining why. CS1591 is turned off for a project
  only on this rung, and never for a library. Outside a library, a `NoWarn` for CS1591 in the
  project's own `.csproj`, with the same comment, may stand in its place. The per-project settings
  drift in "Central build and package configuration" does not cover it.
- **Repo-wide**: a `dotnet_diagnostic.<RULE>.severity` entry in the root `.editorconfig`, only
  when the rule is genuinely not applicable to any project. Relaxing a batch of `CA*` rules (or
  `dotnet_analyzer_diagnostic.severity`) to push a brownfield port through the build is exactly
  what this forbids.

A code-style option in the root `.editorconfig` takes a `dotnet_diagnostic.<RULE>.severity = warning`
entry for each rule it configures. An option alone does not make its rule a warning. A formatting
option is the exception, since CSharpier owns formatting and IDE0055 stays `none`.

The hub `.editorconfig` sets `dotnet_analyzer_diagnostic.category-Style.severity = suggestion`, so
the format gate also fails on the style rules .NET hides by default. It is not the bulk relaxation
banned above, since it raises hidden rules. A specific `dotnet_diagnostic` line still wins over it.

## Error handling and logging

1. **Structured logging**: use structured message templates. Serilog is the application's concrete
   backend, and a library never references it directly (see item 2):

   ```csharp
   logger.LogError(exception, "{Function}", function);
   ```

2. **Libraries log through abstractions, never a concrete backend.** A NuGet library depends only
   on `Microsoft.Extensions.Logging.Abstractions` and exposes an `ILoggerFactory` seam. That seam is a settable
   global factory defaulting to `NullLoggerFactory.Instance` (fallback `NullLogger.Instance`) with
   `SetFactory`/`TrySetFactory`, and/or an `ILoggerFactory`/`ILogger` parameter in its API. It
   must not reference Serilog or any sink, which would force a logging framework on every consumer
   and drag in AOT-incompatible dependencies. The consuming application owns the concrete logger
   (Serilog is fine there), bridges it to `ILoggerFactory` (e.g. `SerilogLoggerFactory` from
   `Serilog.Extensions.Logging`), and injects it. Reference pattern: a `LogOptions` seam in the
   library, against which the consuming CLI builds the Serilog-backed factory and injects it via
   `LogOptions.SetFactory`.
3. **CallerMemberName**: use for automatic function name tracking:

   ```csharp
   public bool LogAndPropagate(
       Exception exception,
       [CallerMemberName] string function = "unknown"
   )
   ```

4. **Logger extensions**: use `Extensions.cs` for logger and other extension methods:

   ```csharp
   extension(ILogger logger)
   {
       public bool LogAndPropagate(Exception exception, ...) { }
   }
   ```

5. **Exceptions**: do not swallow exceptions. Either log and rethrow them or translate them.
   Translate a failure into a domain-specific exception. A library lets a cancellation of its
   caller's token propagate as `OperationCanceledException` and never translates it. Application
   code lets it propagate too, except at a boundary that returns an outcome, such as the child-tool
   runner. That boundary catches it only `when` a stop or kill token from the lifetime owner is
   cancelled. It returns a domain result such as a cancelled outcome. A cancellation the filter does
   not match still propagates. A caller of such a boundary stops on a cancelled outcome or checks
   the stop and kill tokens before its next call. A stop then starts no further work. A catch at the last
   frame an exception can reach logs or reports a failure and does not rethrow. Each such frame has
   its own reason. The entry point's catches turn an exception into the error exit status. A signal
   handler's catch-all keeps an exception from ending the process. The unhandled-exception
   handler's guard keeps a failed kill from skipping the log flush. A callback off the main flow
   reports a fault, since an exception escaping it aborts the process before cleanup. A stop's
   cancellation is not a failure, so the callback catches an `OperationCanceledException` `when` the
   stop token is cancelled and returns quietly. See "Interrupts in .NET", "Unhandled Exceptions in .NET", and the skeleton in
   `references/console-lifetime.md`, which shows or describes each frame.

## Code patterns

1. **Guard clauses**: prefer early returns for validation and error handling. A guard that CA1510
   to CA1513 match calls the throw helper its rule names, such as `ArgumentNullException.ThrowIfNull`.
   That holds even where IDE0046 offers a conditional `return` for it. A `netstandard` project
   lacks those helpers, so a guard there that IDE0016, IDE0046, or IDE0270 matches takes the throw
   expression instead. A local assigned and then
   null-checked takes `?? throw` on the assignment, per IDE0270. IDE0046 makes any other such
   shape a single conditional `return`, a throw expression included. That shape is an `if` and
   the `return`, `throw`, or `else` right after it, each branch only returning a value or throwing. Both
   branches throwing is not that shape. Write that shape as the conditional `return` from the start.
2. **Async all the way**: avoid blocking calls (`.Result`, `.Wait()`), use `async`/`await`.
3. **Cancellation tokens**: accept `CancellationToken` as the last parameter and pass it through.
4. **ConfigureAwait**: a library uses `ConfigureAwait(false)` unless context is required. An
   application or test does not need it, and an xUnit test method does not call it (see xUnit1030).
   The hub `.editorconfig` limits CA2007 to libraries, and a project never sets CA2007 to `none`.
5. **Disposables**: use `await using` for async disposables. A `using` declaration is required
   wherever IDE0063 matches.
6. **LINQ vs loops**: use LINQ for clarity, loops for hot paths or allocations.
7. **HTTP**: reuse `HttpClient` via factory, never per-request instantiation.
8. **Collections**: prefer `IReadOnlyList<T>`/`IReadOnlyCollection<T>` for public APIs.
9. **Immutability**: prefer immutable records, use init-only setters when records are not
   suitable, and prefer immutable or frozen collections for read-only data.
10. **Exceptions as control flow**: avoid using exceptions for expected flow.
11. **Sealing classes**: seal classes that are not designed for inheritance.
12. **Lazy initialization**: use `Lazy<T>` for static, thread-safe instantiation (e.g. a logger
    factory, an HTTP factory).

## Console app lifetime

A console app's entry point follows the sections below, carried from `CODESTYLE.md`.
`references/console-lifetime.md` holds a reference skeleton of the lifetime owner, the `Main`
shape, and the tool runner. It also holds the stop matrix measured with a prototype of this design.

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

## Interrupts in .NET

<!-- include: CODESTYLE.md > Interrupts in .NET -->

- **One lifetime owner handles every stop, and an asynchronous `Main` creates it before it parses arguments or creates the logger.** The owner registers `PosixSignalRegistration` for SIGINT, SIGTERM, and SIGHUP. A SIGHUP ignored at start, as `nohup` leaves it, stays ignored with no check in the app. The .NET runtime installs no handler over an ignored SIGHUP. A signal that lands before the owner exists takes the disposition the app inherited, and no summary is logged. A signal that lands between creating the owner and creating the logger is still handled, so the stop and the re-raise run. Only the line naming that signal is lost. SIGQUIT stays unhandled, so it remains the immediate exit. The owner holds a graceful stop token, a forceful kill token, and the recorded stop reason. Its token sources are never disposed, since a handler can still run after its registration is disposed.
- **Stop requests escalate.** The first records the signal and sets `context.Cancel`. It cancels the stop token with `CancelAsync()` and arms the kill token with `CancelAfter` at the kill bound. The second cancels the kill token and sets `context.Cancel` too, so cleanup and the log flush still run. The third cancels the kill token and waits for the kill callbacks under a bound, such as 500 milliseconds. It leaves `context.Cancel` unset, so the signal's default action ends the process. Each cancel is a `CancelAsync()`. The first and second each log one line too. The handler does nothing else, and its body sits inside a catch-all. `Cancel()` runs a token's callbacks on the calling thread, which here is the signal thread. An exception that escapes a signal handler ends the process.
- **On Unix, a SIGHUP requests the stop and never escalates one.** It cancels the stop token and arms the kill bound as a first stop does, but it is not counted. A closed terminal or an ending login session can send a SIGHUP together with another signal, and .NET can run their handlers in either order. So after a SIGHUP, the first SIGINT or SIGTERM does not escalate and the next one does. The kill bound still ends the tools. An app that finishes its cleanup ends by the signal its handlers recorded first, which is the one it logs.
- **A stalled output does not keep a stop from the tools.** When a reader stops reading the app's output, a write to the log blocks. The app itself can stay blocked there until the third stop. So the handler logs its line on another thread. It waits for that line under a bound, such as 500 milliseconds, before it cancels a token or arms the kill bound. It does not cancel first, since the run can then flush the log and exit before the line is written. A handler for a later signal waits for the first signal's line under the same bound. On Unix it logs a line of its own only where it escalates. A fault report logs the same way. The third stop logs nothing.
- **The kill bound sits below the container stop grace, at a value such as 5 seconds.** That grace is 10 seconds by default. A bound below it leaves time for cleanup and the log flush before the container is killed.
- **On Windows, the console close and shutdown handlers wait for cleanup, since the process ends when each handler returns.** A console close reaches the app as SIGHUP, and a system shutdown reaches it as SIGTERM. The SIGHUP handler and the SIGTERM handler there each cancel the stop token and the kill token. Each then waits until `Main` signals that cleanup finished. The bounds on its log lines and this wait together stay below 5 seconds.
- **System.CommandLine handles neither signals nor exceptions.** The app sets `ProcessTerminationTimeout` to null and `EnableDefaultExceptionHandler` to false. Each action takes `(ParseResult, CancellationToken)`, and `InvokeAsync` receives the stop token. `Main` holds one `try`, and its `finally` flushes the log. The library's own handler exists only for an asynchronous action. It returns after its timeout while the action still runs, and it reports a cooperative cancel as exit 1.
- **Cancellation is a parameter end to end.** Every call that can wait takes the token it honors as a parameter. No static accessor reads a token, and no call blocks on a task. The waits that end the run are exempt, since a stop must not cut them short. Examples are the final log flush, the removal of what a child left behind, and the Windows close handler's wait. The unhandled-exception handler's bounded waits and the exit decision's wait once an abort is recorded are others. A static accessor hides which token a call honors, and a blocked thread cannot see the stop.
- **A fault is its own stop reason.** A callback off the main flow, such as a file watcher or a timer, catches its exception and reports a fault to the owner. It ends quietly instead on a cancellation caught `when` the owner's stop token is cancelled. Reported as a fault, that cancellation would end a signal stop with the error status rather than the signal. An exception that escapes such a callback is unhandled, so the process aborts instead of cleaning up. Any stop, a fault included, arms the kill bound once, and a later stop does not move it. The exit follows the recorded reason: a fault first, then a signal, then the result. A fault exits with the app's error status, never 0 and never a signal status.
- **One function runs every child tool.** On Unix it starts the child in a session of its own with `ProcessStartInfo.StartDetached`, and every standard stream is redirected. A terminal's signal then reaches only the app, which stops the child once. A child left in the app's process group receives the signal twice, the terminal's and the app's. `KillOnParentExit` is set where the platform supports it, so a child does not outlive an app that is killed. The stop token is the graceful stop, and the kill token is the forceful one. Where a stop was requested, the tool run is cancelled, and any other signal death is a tool failure. These start options need the .NET 11 line, so an app that runs child tools selects that line or a later one. On Windows `StartDetached` stays unset, since the graceful stop attaches to the child's console.
- **What a child starts and leaves behind, such as a container, is named and removed in the stop path.** Stopping the child does not stop what it started outside its own process tree. The removal runs under a short bound of its own and takes neither token. It runs after the tools stop, so its bound and the kill bound together fit inside the container stop grace. With a 10-second grace and a 5-second kill bound, a removal bound such as 3 seconds fits. A stop can cancel the stop token and the kill token before the removal starts. A third stop or a kill of the app abandons the removal.
- **A child inherits an ignored SIGINT, so the kill bound is what ends it there.** A non-interactive shell starts a background job with SIGINT ignored, and the app's children inherit that. The app's SIGINT registration then never fires, and a SIGTERM still stops the app.
- **One exit decision ends the app, and a signal stop ends it by re-sending the signal.** This is the .NET form of the re-raise in `CODESTYLE.md` "Interrupts". After the log is flushed, the app disposes its registrations and restores the signal's default action with libc `signal`. It then re-sends the signal to itself with libc `kill`, so a calling shell loop stops. Where that cannot end the process, as PID 1 in a container or on Windows, `Main` returns 128 plus the signal number. Nothing relies on `ProcessExit` or a finalizer, since the default action ends the process without running either. Once the exit decision finds no fault and no signal recorded, a later signal is not cancelled, so it takes its default action.
- **The rename over persistent state uses `File.Move` with overwrite.** The temporary file sits beside the target and is flushed to disk with `Flush(true)` before the move replaces the target. A rename of content that was never flushed can survive a power loss as an empty file.
- **For an app that holds a lock or temporary state or runs children, the signal test in `CODESTYLE.md` "Interrupts" signals the built app mid-run.** It starts the app with default signal dispositions, as `env --default-signal=INT,QUIT` does. A test that sends SIGHUP adds `HUP` to that list. It signals the app alone and asserts death by the signal and that nothing the app held remains. An app that runs children is also signaled on its process group, and its test asserts that no child remains. A calling shell loop that stops after SIGINT to its process group proves death by SIGINT, since an exit status alone cannot. An app that ships a container image runs the PID 1 path in that image. The test asserts the logged line naming the signal, which `CODESTYLE.md` "Interrupts" requires. It is skipped on Windows.

<!-- /include -->

## Unhandled Exceptions in .NET

<!-- include: CODESTYLE.md > Unhandled Exceptions in .NET -->

- **The lifetime owner subscribes `AppDomain.CurrentDomain.UnhandledException` first in `Main`, and its handler logs the exception without surviving it.** The handler first records that the app is aborting, and the exit decision waits forever once that is recorded. Otherwise the main path can finish while the handler still runs, and its exit code hides the abort. The handler cancels the kill token with `CancelAsync()`, so the tools end even where standard error is stalled. It then writes the exception to standard error. It waits for the kill callbacks to finish under a bound, such as 3 seconds. It waits on an event that the token's first registered callback sets, since the task `CancelAsync()` returns is not enough. A stop may have cancelled the token already, and that task is then complete while the callbacks still run. Callbacks run last-registered first, so the owner registers this one before it hands the token out. The event covers only the callbacks registered before the cancel. One registered later runs at once on the thread that registers it. Once the event is set, the handler waits on the task too, so a callback that threw in a kill the handler started is reported. It flushes the log on another thread under a bound, such as 3 seconds, and then returns. The runtime then aborts, so the abort status and any crash dump remain. The handler does not call `Environment.Exit`, and the app does not use `ExceptionHandling.SetUnhandledExceptionHandler` to continue. Continuing would run on with whatever state the exception left broken.
- **`TaskScheduler.UnobservedTaskException` is logged as an error.** A faulted task that nothing awaited raises it only when the task is collected, so the log is the one place its exception shows.
- **A fatal runtime error is not a managed exception and reaches no handler, so a crash dump is its only capture.** The `DOTNET_DbgEnableMiniDump` setting enables that dump.
- **As PID 1 the abort surfaces as another status, so after a logged unhandled exception a caller reads any status above 128 as the abort.** Outside PID 1 on Linux the process dies by SIGABRT. The kernel drops the abort signal's default action for PID 1, and the status measured there on x86-64 is 139.

<!-- /include -->

## Per-Item State and Parallel Work in .NET

<!-- include: CODESTYLE.md > Per-Item State and Parallel Work in .NET -->

This applies to an app that runs the same steps over many items, such as files.

- **A per-item state object has one owner.** One logical flow touches it at a time, and nothing shares it between concurrent items. An `await` keeps that flow sequential, so the object needs no lock.
- **State is only what a later step reads.** A value its caller uses at once is a return value, as a tuple or a small record. It is never a field and never an `out` parameter. A field that only one call needs can be read before that call sets it.
- **The per-item driver returns one immutable result record.** The driver is the method that runs one item through its steps. The run summary and the exit status come from those records, not from flags read off the state afterward.
- **An ambient value that follows one flow, such as a per-item log level, lives in an `AsyncLocal`, never in thread-local storage.** A continuation can resume on another thread, where a thread-local reads another item's value with no error.
- **The group of related items is the unit of parallel work.** Items are related when they share a group key, such as a file's path without its extension. Keys compare ordinal and case-insensitive, with `StringComparer.OrdinalIgnoreCase`. Keys differing only in case would otherwise form two groups whose outputs name one file on a case-insensitive volume. The parallel loop receives the group, and its members run in sequence. The order inside a group is stated and sorted, not left to enumeration order.
- **Rework is single-pass or run to a fixed point.** In a single pass, the same flow continues on the changed item. In a fixed-point run, a step that changes what the item is ends the pass. The item then runs again from the top with a fresh state object, until a pass changes nothing. The fixed-point run keeps each pass simple.
- **A fixed-point loop is bounded.** Each item carries a pass count outside its state object, and reaching the bound is reported as a failure.
- **An output name outside the group's key is reserved for the run just before the finished output moves to it.** A file the run creates, or copies from another volume, is first written under a unique temporary name in the destination folder. It is then flushed to disk. An existing file it renames or moves within one volume is already finished. Two mounts count as two volumes, even on one disk. `File.Move` reports no error there, since it copies the file where the system refuses the rename. Only then does the run claim the final name with a `FileMode.CreateNew` open, which is the final arbiter between processes as well as threads. An `IOException` from that open while the name exists means another writer holds it, and any other is a failure. Once its open succeeds, the run closes the placeholder, since a Windows move can fail to replace a file still open. The next step moves the finished file over that placeholder, as the rename over persistent state in `CODESTYLE.md` "Interrupts in .NET" does. A run whose move does not happen, through a failure or a stop, deletes its placeholder. A program watching the folder can still briefly see an empty file under the final name, followed by the rename. An app whose output folder is watched documents that.
- **An empty file under such a name that the run did not create is never deleted or replaced.** A killed or aborted run can leave its empty placeholder, and the file's age does not prove that its writer is gone. A later run treats the name as taken and handles it as it does any taken name. It also logs a warning naming the empty file, so the user can delete it after confirming that no run is active.

<!-- /include -->

## Testing conventions

xUnit v3 (`xunit.v3`, not the legacy `xunit`) + AwesomeAssertions (`.Should()` API, never native
asserts). Arrange-Act-Assert pattern, descriptive underscore names, `[Theory]`/`[InlineData]` for
parameterized tests. A test project on `xunit.v3` 4.0.0 or later is MTP-based, and also carries a `global.json` runner declaration, a `Microsoft.Testing.Extensions.CodeCoverage` floor, and no `xunit.runner.visualstudio`. See `references/testing.md` for the framework setup template and that configuration.

## Project configuration

Target the repository's own .NET line, .NET 10.0 for the fleet default. AOT-compatible (`IsAotCompatible=true`, with `VerifyReferenceAotCompatibility=true` only under the `PublishAot` condition),
SourceLink, embedded untracked sources, `InternalsVisibleTo` for test/benchmark access. See
`references/project-config.md` for the full property list.

## Best practices

All changes go through pull requests.
