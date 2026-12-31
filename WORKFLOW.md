# WORKFLOW.md

The single guide for this repo's CI/CD **workflows** (GitHub Actions): **code style**, **architecture**, a
**behavioral contract** (expected inputs and outputs), and a **test methodology**. Source code style lives
in [`CODESTYLE.md`](./CODESTYLE.md). This file covers everything under
[`.github/workflows/`](./.github/workflows/).

It **describes required outcomes, not a required implementation.** A workflow is correct when it satisfies
the contract (section 4), whatever shape its YAML takes. Section 2 keeps workflows legible. Section 3 is
the model. Section 4 is what they must *do*. Sections 5 and 6 are how to verify it and the configuration it
assumes. Each guarantee names the **failure it prevents**, so the reason survives a reimplementation.

## 0. The model at a glance

PlexCleaner ships **two targets**: standalone **executables** (a multi-runtime `PlexCleaner.7z` attached to
a GitHub release) and a **multi-arch Docker image** (Docker Hub). Two workflows do the work:

- **CI** runs on **every pull request**, whatever its base, and on manual dispatch. It validates every
  change (unit tests + lint), and smoke-builds each target only when a path that target reads changed. On a
  pull request into `main` it also runs the image's test commands under coverage, when an integration path
  changed. A dispatch runs all of it. It publishes nothing. A pull request merges only when its required check is green.
- **The publisher** runs on a **weekly schedule and on manual dispatch** - never on a merge, and builds **one
  branch per run** (the trigger ref). The **schedule** rebuilds **`main` only** (stable release + `latest`
  image, plus a refreshed `ubuntu:rolling` Docker base for security updates). A **dispatch** publishes the
  branch it is started from: from `main` -> stable / `latest`, from `develop` -> prerelease / `develop`. Merges
  accumulate; the next scheduled run ships main's, and a develop release is cut by dispatching from `develop`.

There is no publish-on-merge, no per-push release, and no two-branch matrix - building only the trigger branch
keeps `github.ref` aligned with the branch being versioned. A maintainer dispatches to release on demand.
Dependabot pull requests merge themselves once their checks pass.

The **validate, build, publish, plan, merge-bot and Docker-Hub-overview jobs are thin callers of hub-hosted
reusable tasks** in `ptr727/ProjectTemplate`. Each is reached by a commit-SHA `uses:` pin that Dependabot
bumps, per that repo's `docs/reusable-workflows.md`. This repo holds no copy of any hub task. The hub validator
checks out `github.sha` itself, so the publisher's `validate` job validates the exact commit its `publish` job
pins (D4.6).

### Glossary

- **Entry workflow** - has `pull_request`, `pull_request_target`, `schedule`, or `workflow_dispatch`
  triggers. The orchestrator that an event or a person starts.
- **Reusable workflow (task)** - a `workflow_call` workflow invoked through a `uses:` reference, never
  triggered directly. File ends in `-task.yml`. Every task here is a hub task, reached by an owner-scoped,
  SHA-pinned `uses:`, except `test-platforms-task.yml`, which this repository holds itself.
- **Target** - one shipped output: the **executable** (the hub's `dotnet-publish` default, driven by
  `dotnet_publish_project`) or the **Docker image** (the hub's `build-docker-task.yml`, driven by
  `docker_image`). The hub's `build-release-task.yml` orchestrates both plus the GitHub release.
- **Hook** - an optional `.github/actions/<name>/action.yml` a hub task prefers over its own default. This
  repo carries none: the hub's `dotnet-publish` and `docker-prepare` defaults already produce the 7-runtime
  `PlexCleaner.7z` and the `./Docker/Dockerfile` build this repo needs.
- **Smoke build** - a CI build that compiles and packs a target to prove it still ships, publishing and
  uploading nothing. Driven by a `smoke: true` input.
- **Release-asset seam** - a target attaches files to the GitHub release by uploading a workflow artifact
  named `release-asset-<branch>-<target>`; the `github-release` job collects every `release-asset-<branch>-*`
  by pattern. The executable target uses it (the `PlexCleaner.7z`); the Docker target pushes to Docker Hub
  and attaches nothing.
- **Transfer artifact** - a workflow artifact handing a file between jobs of one run. The durable copy lives
  on the GitHub release / Docker Hub.
- **Shipped input** - a file that changes what is shipped: the app source (`PlexCleaner/**`), the Docker
  build context (`Docker/**`), the version floor (`version.json`), or the build configuration
  (`Directory.Build.props`). Dependency bumps (`Directory.Packages.props`) and Actions bumps are **not**
  shipped inputs - they ship in the next weekly publish, not on merge.
- **GitHub App token** - a short-lived installation token from `actions/create-github-app-token`, minted
  from the App credentials (`CODEGEN_APP_CLIENT_ID` / `CODEGEN_APP_PRIVATE_KEY`). The merge-bot uses it, not
  `GITHUB_TOKEN`: a `GITHUB_TOKEN` push does not trigger downstream workflows, and that token is read-only on
  Dependabot pull requests.

## 1. Purpose and how to use this document

- **Contract, not implementation.** Conform to the *outcomes* in section 4 and the *architecture* in section
  3. Job names and file layout may vary; the input/output behavior may not.
- **"Conformant" has one definition.** The repo is **conformant** when each of these holds. Anything else is
  **not conformant**.
  - Every applicable section-4 guarantee holds.
  - Every applicable section-5B scenario's observed output equals its expected output. A 5C live probe
    corroborates it where a live signal exists.
  - The section-6 configuration is in place.
- **Defect vs N/A.** An item is **N/A** only when this repo has no such concern (e.g. a codegen scenario,
  since this repo runs no codegen). A construct required by an applicable guarantee but absent is a **defect**.
- **Default branch is `main`.** Guarantees say "default branch" portably. This repo writes the literal `main`
  in the prerelease expression and the release-version backstop, and the anchored `^refs/heads/main$` in
  `version.json`'s `publicReleaseRefSpec`.

## 2. Workflow style conventions

Legibility rules. Necessary but not sufficient: a perfectly styled workflow can still violate section 4.

- **Action pinning.** Pin every action to a commit SHA with a trailing `# vX.Y.Z` comment. Use `# vX` only
  when the upstream floating major tag has no specific patch SHA. A tool an action *installs* (e.g. the
  actionlint binary behind `raven-actions/actionlint`) is not a `uses:` ref and is left unpinned to track latest.
- **Hub-task pinning.** A `uses:` naming a hub-hosted reusable workflow carries the same commit SHA plus
  `# <release-tag>` comment as any action, so a hub change never reaches this repo until Dependabot proposes
  the bump and the required checks pass on it.
- **Checkout credentials.** Every `actions/checkout` step sets `persist-credentials: false`. A persisted
  token is readable by every later step, and no step here runs an authenticated git command.
- **Filename.** Reusable workflows end in `-task.yml`; entry workflows end in what they do
  (`-pull-request.yml`, `-release.yml`). A `-task.yml` is `uses:`-d, never triggered directly.
- **Workflow `name:`.** Reusable names end in **"task"**, entry names in **"action"**.
- **Job and step `name:`.** Every job `name:` ends in **"job"**, every step `name:` in **"step"**, the
  aggregator included (`Check pull request workflow status job`). A job name also bound as a ruleset
  required-check `context:` is codified in the hub's `repo-config/` payloads and changed only **in lockstep**
  with the live ruleset.
- **Concurrency.** Every entry workflow declares a `concurrency` group. CI uses
  `group: '${{ github.workflow }}-${{ github.ref }}'`, `cancel-in-progress: true`. The publisher keeps that
  ref-scoped group with `cancel-in-progress: false`, so two publishes of one branch never overlap and none is
  cancelled mid-release (D7.1). The merge-bot overrides it: it keys on the PR number with `cancel-in-progress: false`,
  so a run in progress finishes. GitHub holds one pending run per group, and a newer run replaces it.
- **Shells.** Every multi-line bash `run:` starts with `set -Eeuo pipefail`.
- **Conditionals.** Multi-line `if:` uses the folded scalar `if: >-`, which joins the wrapped source lines back
  into one line (D9.3). A literal block (`if: |`) keeps its line breaks, the last one included. That one makes a
  condition wrapped in `${{ }}` always true.
- **Boolean inputs.** A boolean used by both `workflow_call` and `workflow_dispatch` is declared in both
  trigger blocks. An `inputs.<name>` read keeps the boolean and is used directly. A `github.event.inputs.<name>`
  read is always a string and is compared against `'true'` (D7.3).
- **Reusable-workflow permissions.** Job-level `permissions:` are validated before `if:`, so even a skipped
  job needs valid permissions. Grant least privilege; a callee's extra scope is granted by the caller.
- **Allowlist `success` and `skipped` explicitly** across an optional dependency: use
  `(needs.X.result == 'success' || needs.X.result == 'skipped')`, not `!= 'failure'`.
- **Line endings.** Workflow YAML is **LF**, which is the repo-wide `[*]` default in
  [`.editorconfig`](./.editorconfig) and the `* text=auto eol=lf` normalization in
  [`.gitattributes`](./.gitattributes), so it needs no pin of its own. Preserve on every edit.

## 3. Architecture

### Two workflows: CI on pull request, publishing on schedule/dispatch

CI ([`test-pull-request.yml`](./.github/workflows/test-pull-request.yml)) and the publisher
([`publish-release.yml`](./.github/workflows/publish-release.yml)) are separate workflows with separate
concurrency, so they never race. CI tests every pull request and never publishes.
The publisher releases on its own cadence and never runs on push. *Prevents a merge from silently cutting a
release, and a CI run from racing a publish on the same ref.*

### Release Model

This repo runs the `scheduled` publishing model. The hub's `WORKFLOW.md` section 3 "Release Model" has a table that
compares it with the other models. A bot merge to `main` publishes nothing and ships in the next scheduled run. A dependency bump cannot
cheaply be told apart as affecting the image or not. So bot merges batch into one weekly build, which also refreshes
the base image.

### The publisher builds one branch: the trigger ref

A publish builds exactly **one** branch - the run's trigger ref. The **schedule** always runs on the default
branch, so it rebuilds `main`; a **dispatch** runs on the branch it is started from (`main` or `develop`). The
single `publish` job passes `github.sha` as `ref` and `github.ref_name` as `branch`, so the branch built,
versioned, and tagged is always the run's own ref, pinned to the exact commit the run started from - a push
landing mid-run is never released unvalidated. *No matrix and no cross-branch ref mixing - `github.ref` is the
branch being published.* The `plan` job is the one gate: a dispatch from anything but `main` or `develop`
fails loudly rather than running a silent no-op, so a mistyped release attempt is visible. To release
`develop`, dispatch the workflow from `develop`.

Every hub task the publisher calls, `validate-task.yml` included, resolves from the commit its `uses:` pin
names. The publisher also calls this repository's own `test-platforms-task.yml`, which takes no pin. The pins
come from the run's own branch, so a `develop` dispatch runs the validator and release chain `develop`
carries, and the schedule runs main's. That is the point of the pin: the chain a
branch builds with is the one its `uses:` names, not whatever the hub holds today.

### Versioning: compute once, thread everywhere

NBGV runs once (in the hub's `get-version-task`, reached from inside `build-release-task`), classifying from
`github.ref` (see below), and its outputs (`SemVer2`,
`GitCommitId`, the assembly versions) thread to every consumer via `outputs:` / `needs:`. A build job may check
out a specific commit to compile it, but consumes the threaded version. `main` (the public ref,
`publicReleaseRefSpec = ^refs/heads/main$`) builds a clean `X.Y.<height>`; every other branch a prerelease
`X.Y.<height>-g<sha>`. *Keeps each target's built version and the release tag in agreement.*

NBGV classifies `publicReleaseRefSpec` from the `GITHUB_REF` environment variable. Because the publisher builds
the **trigger ref** (one branch per run), `GITHUB_REF` already equals the branch being versioned - a schedule or
`main` dispatch classifies as public (clean `X.Y.<height>`), a `develop` dispatch as prerelease
(`X.Y.<height>-g<sha>`) - so no `GITHUB_REF` override is needed. (`IGNORE_GITHUB_REF` is only for matrix
publishers that build a non-trigger branch.) The release-version gate (D2.2) catches any misclassification.

### Validate at entry

A run that carries a cross-input invariant asserts it once with `::error::` before any build, not after one.
The hub release task's `validate-release` job is that gate: `main` must not carry a prerelease suffix, and
every other branch must. Downstream jobs `needs:` it. The `plan` job is the entry gate one level up, deciding
`publish` and `stable` once for every job in `publish-release.yml`.

### Fast CI feedback, filtered by changed paths

CI runs on every pull request, and on manual dispatch. It has no `push` trigger. Its `pull_request` trigger
names no base branch, so a stacked pull request retargeted onto `develop` is not left waiting for its check. A
`changes` job runs `dorny/paths-filter` with one entry per target, `docker` for the image and `dotnet-publish`
for the executable. Its `integration` entry adds the paths only the integration run reads to the image's. The
`validate` job always runs, calling the hub's `validate-task.yml` by pin. The `smoke-build` job runs the hub
release task with `smoke: true` when either target changed, and builds only the changed ones. A dispatch builds
both. It uploads and pushes nothing. The `integration` job builds the image from the checked-out tree and runs its
test commands under coverage. It is main-only, so it runs on a pull request into `main` where `integration`
changed, or on dispatch. A workflow-only pull request, or a docs-only one that leaves `ARCHITECTURE.md` alone,
therefore validates without either. The `test-platforms` job runs the unit tests on Windows x64, macOS arm64, and
Linux arm64. It is main-only too, so a pull request into `develop` skips both. A failure in either first shows on
the promotion or a publish, unless someone dispatches CI on the branch. One aggregator job, the ruleset-bound
required check, gates the merge. It passes a skipped smoke build, and a main-only job skipped where its condition
leaves it out.

On a `pull_request` event the entry workflow and its hub pins come from the pull request's merge commit. A
pull request that edits CI therefore tests its own definition. The publisher calls the same hub validator
against the commit it publishes, so the CI gate and the publish gate apply one definition. A hub-pin bump
changes only workflow files, so its pull request validates at the new pin without a smoke build. A
Dependabot bump merges itself. The first build at a new release-task pin is then the next pull request
touching a target's path on the branch the bump targets. A dispatch of CI on that branch after the merge
builds it sooner. For `main` it can also be the scheduled publish.

### The two-target release seam

The hub's `build-release-task` versions once, then builds the executable and Docker targets and creates the
GitHub release. A target attaches release files only through the `release-asset-<branch>-*` artifact seam, so
the tag-the-commit + create-the-release logic names no build job and is reusable as-is. The executable target
publishes the multi-runtime `PlexCleaner.7z` through the seam, named for the project file this repo passes as
`dotnet_publish_project`. The Docker target pushes tags straight to Docker Hub (`latest` for main, `develop` for
develop, plus `:SemVer2`) and attaches no asset. Every published image is `linux/amd64` and
`linux/arm64`. The Docker Hub repository overview is a trimmed
[`Docker/README.md`](./Docker/README.md). Its own `publish-docker-readme` job reaches the hub's
`publish-docker-readme-task`, so the overview publishes once per release rather than once per image build. The
task gates itself on `main`, since Docker Hub does not read the GitHub README and the overview has no
per-branch content.

### Resource lifecycle

Workflow artifacts are an intra-run handoff; the durable copy lives on the GitHub release / Docker Hub. Every
`upload-artifact` sets `retention-days: 1` so a run reclaims its artifacts even if a later step skips. The
run's artifact set is never blanket-deleted.

### Self-sufficiency: automatic updates

Every Dependabot pull request, any ecosystem and any tier including **semver-major**, auto-merges once the
required checks pass - the checks are the gate, not the version bump. This includes the hub-task `uses:` pins,
which Dependabot tracks as GitHub Actions dependencies, so the release chain advances the same way an action
bump does. A merged bump does not itself publish - it ships in the next weekly publish. There is no codegen
and no upstream-version tracker. A person steps in only for a breaking change (a red check) or to dispatch a
release.

### Flow diagrams

Three diagrams trace the architecture above: the pull-request gate, the schedule/dispatch publisher, and
the bot automation. They depict the same outcomes that the section 4 contract specifies, drawn from the workflow YAML; if a
diagram and a guarantee disagree, one of them is a defect. Triggers are blue, gates yellow,
durable/published outputs green, and stop/skip outcomes red.

**Pull request (CI), `test-pull-request.yml`.** Every pull request runs the hub validator. A paths
filter decides which targets the non-publishing smoke build compiles. A single aggregator produces the
ruleset-bound required check (D1, D6). On a pull request into `main`, a further filter entry decides whether the
integration job runs.

```mermaid
flowchart TD
    T(["pull_request, any base<br/>(or workflow_dispatch)"]):::trig
    T --> C["Detect changed targets job<br/>dorny/paths-filter, one entry per target<br/>plus integration"]
    T --> V["Validate sources job<br/>hub validate-task.yml @pin"]
    C --> F{"a target's path changed<br/>or workflow_dispatch?"}:::gate
    F -- "no: workflow only, or docs<br/>other than ARCHITECTURE.md" --> SK(["smoke-build skipped<br/>passes the aggregator"]):::stop
    F -- "yes" --> S["Smoke build job<br/>hub build-release-task.yml @pin<br/>smoke: true, github: false, dockerhub: false<br/>changed targets only, both on dispatch"]
    C --> FI{"dispatch, or base is main<br/>and integration path changed?"}:::gate
    FI -- "no" --> ISK(["integration skipped<br/>passes the aggregator"]):::stop
    FI -- "yes" --> I["Integration coverage job<br/>image built with --load, test.sh under dotnet-coverage<br/>results checked, Codecov flag integration"]
    T --> FP{"dispatch, or base is main?"}:::gate
    FP -- "no" --> PSK(["test-platforms skipped<br/>passes the aggregator"]):::stop
    FP -- "yes" --> TPL["Test platforms job<br/>Windows x64, macOS arm64, Linux arm64"]
    subgraph VT ["hub validate-task.yml @pin (checks out github.sha)"]
        U["Unit test job (.NET 11.0)<br/>dotnet test under MTP + coverage, Codecov upload"]
        UP["Unit test job (Python X.Y)<br/>RegressionTests unittest under coverage"]
        L["Lint sources job<br/>CSharpier, dotnet format, markdownlint, cspell,<br/>actionlint, editorconfig-checker, shellcheck, shfmt,<br/>ruff, mypy, prose gate, repo gate"]
    end
    V --> VT
    subgraph BRTS ["hub build-release-task.yml (smoke: true)"]
        GVS["Get version job<br/>hub get-version-task, NBGV @master"] --> SE["Publish .NET project job<br/>linux-x64 + win-x64 only<br/>no zip, no upload"]
        GVS --> SD["Build Docker image job<br/>hub build-docker-task<br/>linux/amd64 only, no push"]
    end
    S --> BRTS
    C --> A
    VT --> A
    BRTS --> A
    SK --> A
    I --> A
    ISK --> A
    TPL --> A
    PSK --> A
    A{"Aggregator job, if: always()<br/>changes + validate succeeded,<br/>smoke-build succeeded or skipped,<br/>integration + test-platforms succeeded,<br/>or skipped where their condition leaves them out?"}:::gate
    A -- "yes" --> G(["pull_request: Check pull request workflow status job<br/>passes, merge unblocked<br/>dispatch: Check workflow status job passes,<br/>no required context posted"]):::pub
    A -- "no" --> R(["pull_request: required check fails, merge blocked<br/>dispatch: run fails"]):::stop
    classDef trig fill:#dbeafe,stroke:#2563eb,color:#1e3a8a
    classDef gate fill:#fef9c3,stroke:#ca8a04,color:#713f12
    classDef pub fill:#dcfce7,stroke:#16a34a,color:#14532d
    classDef stop fill:#fee2e2,stroke:#dc2626,color:#7f1d1d
```

**Publish, `publish-release.yml` -> `build-release-task.yml`.** A weekly schedule (rebuilds `main`) or a
dispatch on the started branch validates and runs the integration test. It then versions once with NBGV and
gates on the branch matching that version's classification. It builds the per-RID executable 7z and the
Docker image, then cuts the GitHub release and pushes to Docker Hub (D2, D3, D4). Both output sinks are shown.

```mermaid
flowchart TD
    SCH(["schedule: Mon 02:00 UTC<br/>(rebuilds main)"]):::trig --> PG
    DSP(["workflow_dispatch<br/>(branch it was started from)"]):::trig --> PG
    PG{"Plan release job<br/>hub publish-plan-task @pin<br/>publish? stable?"}:::gate
    PG -- "dispatch off main/develop" --> PSKIP(["fail ::error::<br/>dispatch a release from main or develop"]):::stop
    PG -- "publish == true" --> VAL
    PG -- "publish == true" --> INT
    INT["Integration coverage job<br/>checks out github.sha<br/>test.sh under dotnet-coverage, results checked"] --> VG
    PG -- "publish == true" --> TP
    TP["Test platforms job<br/>Windows x64, macOS arm64, Linux arm64"] --> VG
    VAL["Validate job<br/>hub validate-task.yml @pin<br/>checks out github.sha"] --> VG{"validate + integration<br/>+ test-platforms succeeded?"}:::gate
    VG -- "failed" --> VFAIL(["publish + readme skipped"]):::stop
    VG -- "ok" --> BRT
    subgraph BRT ["hub build-release-task.yml (github: true, dockerhub: true, smoke: false)"]
        GV["Get version job<br/>hub get-version-task, runs once<br/>SemVer2 + GitCommitId"]
        GV --> VR{"Validate release version job<br/>branch vs version classification<br/>(skipped on smoke)"}:::gate
        VR -- "mismatch" --> VRX(["fail ::error::<br/>refuse to publish"]):::stop
        VR -- "ok" --> BE
        BE["Publish .NET project job<br/>hub dotnet-publish default<br/>RID matrix: win-x64, linux-x64,<br/>linux-musl-x64, linux-arm, linux-arm64,<br/>osx-x64, osx-arm64 -> PlexCleaner.7z<br/>release-asset-&lt;branch&gt;-dotnet-publish"]
        BE --> BD
        BD["Build Docker image job<br/>hub build-docker-task<br/>linux/amd64 + linux/arm64<br/>tags: latest|develop + :SemVer2<br/>skipped if any earlier build failed"]
        BD --> DH[("Docker Hub push<br/>ptr727/plexcleaner<br/>latest|develop + :SemVer2")]:::pub
        BE --> GR
        BD --> GR
        GR["Publish GitHub release job"] --> EX{"tag exists<br/>and not dispatch?"}:::gate
        EX -- "exists, schedule" --> NOP(["skip release-create<br/>artifact reclaimed by backstop"]):::stop
        EX -- "create or dispatch refresh" --> REL[("GitHub release<br/>tag = SemVer2 at GitCommitId<br/>PlexCleaner.7z + README + LICENSE<br/>prerelease = branch != main")]:::pub
        REL --> CLN(["delete release-asset-* artifacts<br/>best-effort, gated to the create"])
    end
    BRT --> RM["Publish Docker Hub readme job<br/>hub publish-docker-readme-task @pin<br/>self-gated to main"]
    RM --> OVW[("Docker Hub overview<br/>from Docker/README.md")]:::pub
    classDef trig fill:#dbeafe,stroke:#2563eb,color:#1e3a8a
    classDef gate fill:#fef9c3,stroke:#ca8a04,color:#713f12
    classDef pub fill:#dcfce7,stroke:#16a34a,color:#14532d
    classDef stop fill:#fee2e2,stroke:#dc2626,color:#7f1d1d
```

**Automation (Dependabot and merge-bot).** Dependabot opens in-repo bot PRs. The merge-bot enables auto-merge
on open for every tier, squash on `develop` and merge on `main`. It disables auto-merge on a maintainer push.
When GitHub disables an armed auto-merge with every check green, the merge-bot re-arms it once. There
is no codegen here; a merged bump does not publish - it ships in the next scheduled run (D8).

```mermaid
flowchart TD
    DEP(["Dependabot opens PR<br/>(in-repo branch, daily)"]):::trig --> MB
    subgraph MBT ["hub merge-bot-task.yml @pin (pull_request_target, key = PR number)"]
        MB{"event / author / in-repo?"}:::gate
        MB -- "opened/reopened<br/>dependabot[bot]<br/>(every tier)" --> EN["enable auto-merge<br/>--squash develop / --merge main<br/>(App token)"]
        MB -- "synchronize by maintainer<br/>on a bot branch" --> DIS["disable auto-merge<br/>(App token)"]
        MB -- "auto_merge_disabled under the App<br/>on a head the bot pushed" --> RE["re-arm once on the same head<br/>(App token)"]
    end
    EN --> CK{"required check passes?"}:::gate
    RE --> CK
    CK -- "yes" --> MRG(["PR merges (App token)"]):::pub
    CK -- "no" --> BLK(["merge blocked<br/>maintainer notified"]):::stop
    MRG -. "no publish on merge" .-> NEXT(["ships in next weekly schedule"]):::stop
    classDef trig fill:#dbeafe,stroke:#2563eb,color:#1e3a8a
    classDef gate fill:#fef9c3,stroke:#ca8a04,color:#713f12
    classDef pub fill:#dcfce7,stroke:#16a34a,color:#14532d
    classDef stop fill:#fee2e2,stroke:#dc2626,color:#7f1d1d
```

## 4. Behavioral contract - expected outcomes

Each is a **MUST**, stated as input -> output plus the failure it prevents.

### D0 - Architecture

- **D0.1 CI is one run, one branch.** Input: a pull request or a dispatch. Output: `test-pull-request`
  validates the run's own `github.sha` and publishes nothing. It smoke-builds each changed target from that
  commit, and both on every dispatch. The smoke build's `branch` is
  the pull request's base, or the dispatched branch. *Prevents cross-branch ref mixing in CI.*
- **D0.2 The publisher builds one branch: the trigger ref.** Output: the `publish` job passes `github.sha` as
  `ref` and `github.ref_name` as `branch`, so it checks out, versions, and tags exactly the commit the run
  started from on the run's own branch (the schedule's default branch, or a dispatch's branch). No matrix; the
  `plan` job decides `publish` once and every other job gates on `needs.plan.outputs.publish == 'true'`.
  *Prevents cross-branch ref mixing - `github.ref` is the branch being published.*
- **D0.4 The validate, build, and publish chain is hub-hosted, reached by pin.** Output: both `validate`
  jobs, `plan`, `publish`, `publish-docker-readme`, the smoke build, and the merge-bot each call a hub reusable
  workflow. Each `uses:` names a `ptr727/ProjectTemplate` commit SHA with a release-tag comment. This repo holds no
  copy of any hub task. *Prevents the fleet's release chain drifting per repo. Also prevents a
  hub change reaching this repo without a bump pull request that the required checks gate.*
- **D0.3 One version, threaded.** Output: NBGV runs once, every consumer reads it via
  `needs:` outputs; no consumer recomputes it. *Allowed:* checking out a specific commit to compile it, and
  recording the built commit as the release `target_commitish`. *Prevents a target's version diverging from
  its tag.*

### D1 - CI fast feedback

- **D1.1 Only the changed target builds.** Input: a pull request. Output: the `changes` job's
  `dorny/paths-filter` step carries one entry per target. Each lists paths rather than negating them, and a path
  both builds read sits in both. The `dotnet-publish` entry names the app project and the shared style, build,
  package, SDK, and version configuration. The `docker` entry names those too. It adds what only the image build
  reads: the test, plugin, and sample projects, the Docker build files, and `ARCHITECTURE.md`. `smoke-build` runs
  when either is marked, through the hub's `build-release-task` with `smoke: true`. It forwards each output to that
  target's `enable_` input, so an unchanged target's build job skips. A change matching nothing marks nothing, and
  `smoke-build` skips. A `workflow_dispatch` run bypasses the filter and always smoke-builds both. A further
  `integration` entry gates the integration run per D1.7. *Prevents rebuilding on every change, and a change to a
  shipped path slipping through unbuilt.*
- **D1.2 A validation job always runs.** Input: any pull request or dispatch. Output: the `validate` job runs
  unconditionally, calling the hub's `validate-task.yml` by pin. It passes `CODECOV_TOKEN` by name and
  declares `RegressionTests` in `python-directories`. The validator checks out `github.sha` itself, so it needs
  no `ref` input. It runs `dotnet test` under coverage with a Codecov upload, CSharpier check, and
  `dotnet format style --verify-no-changes`. It runs `markdownlint-cli2`, `cspell` on the user-facing docs (README,
  HISTORY), `actionlint`, `editorconfig-checker`, and shellcheck plus shfmt. It runs `ruff` and `mypy` over
  the `RegressionTests` Python tooling, and that directory's unittest suite under coverage. The prose gate
  runs on pull requests, and the repo gate always runs. These cover the checks the editor and the Husky hook
  run. The repo adds main-only validator jobs, which every publish also runs, from `develop` as well as `main`.
  `test-platforms` runs the unit tests on Windows x64, macOS arm64, and Linux arm64. Its condition is
  `github.event_name == 'workflow_dispatch' || github.base_ref == 'main'`, so a pull request into `develop` tests on
  Linux x64 alone. `integration` runs the image's test commands (D1.7). The `integration` output narrows its
  `base_ref` term, and a pull request into `develop` leaves those commands unrun.
  *Prevents a pull request merging with no validation, and a platform-only break reaching a release.*
- **D1.3 Smoke never publishes and never uploads.** Output: a smoke build compiles/packs its targets but
  makes no GitHub release, no Docker push, no artifact upload. Every publish step is gated `!smoke`. The
  Docker Hub login is **not** gated: smoke logs in too, for higher pull/cache-read rate limits, so it does
  require the Docker Hub secrets (present in both the Actions and Dependabot stores). Fork safety rests on
  GitHub giving a fork pull request run a read-only token and no secrets (D6.2).
- **D1.4 Workflow-only and docs-only changes, `ARCHITECTURE.md` aside, are not smoke-built.** Input: a pull
  request changing only `.github/workflows/**`, or only documentation other than `ARCHITECTURE.md`. Output: the filter marks nothing, so `smoke-build` skips and
  the aggregator passes the skip. The target entries reach this by leaving workflow and doc paths out.
  The one doc listed is `ARCHITECTURE.md`, which the Docker image copies and `ArchitectureDiagramTests` reads.
  *Implication: a hub-pin bump is not smoke-built on its pull request. The validator still runs actionlint
  on it, and a `workflow_dispatch` of CI on the branch it targets, after it merges, smoke-builds the new pin.*
- **D1.5 One required aggregator gates merge.** Output: a single aggregator job runs under `if: always()`
  and `needs:` `changes`, `validate`, `smoke-build`, `integration`, and `test-platforms`. It must **succeed**, not
  merely "not fail". It requires `changes` and `validate` to succeed, passes a skipped `smoke-build`,
  and blocks on failure or cancellation. It passes a skipped `test-platforms` only on a pull request whose
  base is not `main`. On a dispatch, and on a pull request into `main`, it requires that job to succeed.
  It treats `integration` the same way, but also passes its skip on a pull request into `main` where the
  `integration` output is not `'true'`.
  Its name is ruleset-bound (D6.2) and must not be renamed. An expression `name:`
  yields that name only on a `pull_request` run, so a dispatch run cannot post the required context.
  Its workflow triggers on `pull_request`, since a gate with no such trigger never runs the validator's
  pull-request-only steps, the prose gate among them.
  *Prevents a defect merging unverified, and a filter error letting a target's change merge unbuilt.*
- **D1.6 Unit tests run under coverage.** Output: the validator's `unit-test-dotnet` job runs `dotnet test`, built
  with `TreatWarningsAsErrors` from `Directory.Build.props`, so analyzer and style warnings fail here. The step
  fails when the run writes no non-empty Cobertura report. [`global.json`](./global.json) opts the run
  into Microsoft.Testing.Platform, which the SDK it selects requires of a test project carrying
  `Microsoft.Testing.Platform.MSBuild`. `--coverage --coverage-output-format cobertura` drives
  `Microsoft.Testing.Extensions.CodeCoverage` to emit the Cobertura XML the Codecov upload reads. Two details
  of that invocation are load-bearing and neither fails the job on its own, so both are asserted in 5A.
  `--coverage-output` stays unset, because pinning one filename gives every test project in the solution the
  same path and the last to finish overwrites the rest. The `<guid>.cobertura.xml` default it writes instead is
  a name `codecov-cli`'s own file finder does not match (its patterns are `*coverage*.*` and an exact
  `cobertura.xml`), so the step prefixes each report to `coverage-<guid>.cobertura.xml`, keeping the guid that
  makes it unique. `Directory.Packages.props` pins the extension at or above the compatibility floor the
  fleet's `dotnet-codestyle` testing guidance defines
  ([`.github/skills/dotnet-codestyle/references/testing.md`](.github/skills/dotnet-codestyle/references/testing.md)),
  for two reasons rather than one. First, an older
  release is built against the Microsoft.Testing.Platform major version before the one xunit.v3 carries.
  It throws a `TypeLoadException` and runs zero tests. It still writes a well-formed Cobertura file
  reporting full coverage, so only the non-zero exit says the run reported nothing. Second, the floor is
  the first release where every test project writes into the one shared `--results-directory` the
  invocation names. The rename loop's glob depends on that, rather than on a path resolved per project.
  The validator runs one `Unit test job (.NET 11.0)` leg per declared .NET line. Each leg runs
  `--framework` and `--project` over every tracked `*Tests*.csproj` declaring that line, whatever the root
  holds. A leg where no test project declares its line fails, so a declared line never passes by running
  nothing. This repo passes no `dotnet-versions` input, so the line comes from `global.json`. The test
  project declares it by inheriting `net11.0` from `Directory.Build.props`.
- **D1.7 The image's test commands run under coverage, and their results are checked.** Input: a pull
  request into `main` whose `integration` filter entry matched, a `workflow_dispatch` of CI, or a publish run. Output: the
  `integration` job calls the repo's own `.github/actions/integration-coverage` action. It builds the image
  from the checked-out tree, single platform with `--load`, since the smoke build pushes nothing to reuse. It
  then runs [`RegressionTests/integration-test.sh`](./RegressionTests/integration-test.sh), which generates
  the synthetic corpus, adds the Matroska test files at a pinned commit, and runs `/Test/test.sh` under
  `dotnet-coverage`. The script fails the job when any file's process result differs from
  [`RegressionTests/synthetic/expected-results.json`](./RegressionTests/synthetic/expected-results.json). It
  also fails the job when a track selection case keeps other tracks than
  [`RegressionTests/synthetic/track_selection.py`](./RegressionTests/synthetic/track_selection.py) expects. The
  Cobertura report uploads to Codecov under the `integration` flag, best-effort like the validator's uploads.
  The `integration` entry lists the `docker` paths plus the coverage settings, the .NET tool manifest, and `.codecov.yml`.
  It also lists the action, the script, its result check and the module it imports, and the synthetic library. The aggregator passes a skipped run as D1.5 says, and
  `.codecov.yml` carries the flag forward across the commits that skip it. In the publisher the job runs on
  `github.sha` once `plan` resolves `publish`, and `publish` needs it to succeed. It is repo-local, since the
  hub validator's hook receives no Codecov token and the hub release task cannot load an image. *Prevents
  a change to a processing path reaching `main`, or a weekly tool refresh publishing, with a processing outcome
  nobody reviewed.*

### D2 - Validation at entry

- **D2.1 Validate before publishing.** Output: a dedicated job/step asserts each cross-input invariant and
  fails fast with `::error::` before a publish; downstream jobs `needs:` it.
- **D2.2 Branch matches version classification.** Input: a real (non-smoke) publish run. Output: the dedicated
  `validate-release` entry job fails loudly if `main` carries a prerelease suffix **or** a non-`main` branch
  carries none. It strips `+buildmetadata` before testing for the prerelease `-` (only a core/prerelease `-`
  counts), and it is skipped on smoke (a detached PR head always versions as prerelease). *Prevents a develop
  build published as the stable `latest`, a develop leg classified public, and a build-metadata false positive.*

### D3 - Versioning and classification

- **D3.1 NBGV runs once, threaded.** Output: NBGV runs once, classifying from the checked-out branch; no
  consumer re-invokes it. The run builds the trigger ref, so `GITHUB_REF` already matches the branch being
  versioned and NBGV classifies it correctly (no override needed).
- **D3.2 `main` = stable, others = prerelease.** Output: `main` -> `X.Y.Z`, any other branch ->
  `X.Y.Z-g<sha>`. The release-version backstop and the GitHub-release `prerelease` expression name `main`;
  `publicReleaseRefSpec` is `^refs/heads/main$`.
- **D3.3 Version floor + git height.** Output: `version.json` sets the major.minor floor, NBGV appends the
  git height as the patch, never bumped on a cadence. *(Who raises the floor and when is a human-process rule
  in `GOVERNANCE.md` "Release Model".)*

### D4 - Release / publish

- **D4.1 Publish only on schedule or dispatch - never on push.** Output: `publish-release` triggers are
  `schedule` (weekly) and `workflow_dispatch` only. There is **no `push` trigger** and no `PUBLISH_ON_MERGE`
  variable. A merge does not publish. The hub `plan` task refuses a dispatch from anything but `main` or
  `develop` with an `::error::`, so a stray dispatch fails visibly rather than passing as a silent no-op.
  *Prevents per-merge release churn, a blind publish-on-merge, and a mistyped release attempt reading as
  success.*
- **D4.2 A publish builds the one trigger branch in full.** Output: the run builds the executable + Docker
  targets and creates the GitHub release for `github.ref_name` - the schedule rebuilds `main` (stable /
  `latest`); a dispatch publishes its own branch (`main` stable / `latest`, `develop` prerelease / `develop`).
  *Prevents a half-published release set and cross-branch ref mixing.*
- **D4.3 Tag the built commit.** Output: the release `target_commitish` is the run's `GitCommitId` - the commit
  NBGV versioned - never a branch name or a separately re-resolved ref. *Prevents the tag landing on the wrong
  commit.*
- **D4.4 Release contents and flag.** Output: each release is a tag on the built commit plus the auto source
  zip, README, and LICENSE, with the multi-runtime `PlexCleaner.7z` attached via the `release-asset-*` seam.
  The GitHub-release `prerelease` boolean is `inputs.branch != 'main'`. The Docker target attaches no asset;
  it pushes `latest`/`develop` + `:SemVer2` tags to Docker Hub, multi-arch from
  either branch.
- **D4.5 No-op republish.** Input: a weekly re-run whose version is unchanged (no new commits). Output: the
  release-create step is skipped when the tag already exists (refreshed only on `workflow_dispatch`), while
  the Docker push still runs - re-pushing the same tags refreshes the base image. The paired transfer-artifact
  delete is gated to the consumer, so the `retention-days: 1` backstop reclaims it. *Prevents duplicate
  releases while still refreshing the image.*
- **D4.6 Publish is tested as built.** Output: `publish-release.yml`'s own `validate` job calls the same hub
  `validate-task.yml` CI calls, before the `publish` job it `needs:`, so a failing test or lint blocks the
  release. It passes `CODECOV_TOKEN` by name. The validator checks out `github.sha`, the commit the `publish`
  job pins, so it validates exactly the tree that ships. Its pin comes from the published branch's own
  workflow file. *Prevents publishing a tree that would
  fail the CI gate.*
- **D4.7 Docker publishing authenticates with Docker Hub credentials.** Output: the Docker target logs in via
  `docker/login-action` with `DOCKER_HUB_USERNAME` + `DOCKER_HUB_ACCESS_TOKEN` and pushes with
  `docker/build-push-action`; the `publish-docker-readme` job pushes the overview with the same credentials.
  There is no NuGet/OIDC publishing in this repo, so `enable_nuget` and `enable_pypi` are both `false`.
  *Prevents a missing-credential publish failure.*
- **D4.8 Branch-scoped Docker buildcache.** Output: the Docker build reads both branches' registry caches
  (`buildcache-main`, `buildcache-develop`) and writes only its own branch's cache, only when pushing, so a
  `main` and a `develop` publish never overwrite each other's cache. *Prevents one branch's publish destroying
  the other's cache hit-rate.*
- **D4.9 A build failure blocks every publish target.** Input: a real publish where one build fails. Output:
  nothing publishes. `github-release` needs both builds, so a failed build skips it (no tag, no release). The
  Docker push is the terminal registry push, so `build-docker` needs the publish jobs before it. It guards with
  `!failure() && !cancelled()`, so a failed build skips it (no image, no push). A target skipped by its own
  `enable_*: false` does not skip it. `publish` needs `validate`, `integration`, and `test-platforms` to
  succeed, so a failed integration run or platform test publishes nothing (D1.2, D1.7). `publish-docker-readme` needs `publish`, so a failed release never
  refreshes the overview. *Prevents a half-published release set. That is an image without the executable, a
  tag without the image, or an overview advertising a release that never shipped.*

### D5 - Resource cleanup

- **D5.1 Retention backstop.** Every `upload-artifact` sets `retention-days: 1`.
- **D5.2 Transfer artifacts consumed by pattern.** The `github-release` job collects `release-asset-<branch>-*`
  by glob, so adding/removing a file-producing target needs no release-job edit.
- **D5.3 Never blanket-delete.** Cleanup MUST NOT enumerate and delete the run's whole artifact set.
- **D5.4 Delete at the point of consumption, gated to the consumer, best-effort.** The `github-release` job
  deletes the `release-asset-<branch>-*` artifacts by exact pattern once they are attached to the release,
  under the **same** condition as the release-create step - so a no-op re-run that skips the create also skips
  the delete, and the `retention-days: 1` backstop reclaims those artifacts instead. The step is
  `continue-on-error`, tolerates a failed listing, and deletes every matching id. It needs `actions: write`,
  granted by the caller, since the hub task declares no job-level `permissions:` of its own
  (`publish-release.yml`'s `publish` job grants `contents: write` and `actions: write`). *Prevents transfer artifacts accumulating
  against the storage quota, freshly built assets being deleted on a no-op re-run, and a cleanup hiccup
  reddening a job whose publish succeeded.*

### D6 - Self-testing workflows

- **D6.1 A change is testable on its own branch.** Output: CI runs on the pull request that introduces a
  change, from that pull request's merge commit, with no dependency on reaching `main` first. A build change
  smoke-builds there. A workflow-only change, a hub-pin bump included, runs the validator at its own pin. A
  `workflow_dispatch` of CI on its branch smoke-builds it too. A hub-pin bump merges itself, so its first smoke
  build is on the target branch after the merge (D1.4).
- **D6.2 Single producer, fork runs.** Output: only `test-pull-request.yml` defines the aggregator, so its
  ruleset-bound `context:` has one producing workflow. Dependabot PRs are in-repo branches, validated the same
  way. A fork pull request gets a run with a read-only token and no secrets. A fork change that skips the
  smoke build validates normally, with the Codecov upload best-effort. A fork change to a path the image reads cannot be
  validated there. Its smoke build logs in to Docker Hub with no credentials. See `GOVERNANCE.md`
  "PR Review Etiquette" for who opens a pull request.
  *Prevents a dual-producer context race and a false self-test claim for forks.*

### D7 - Concurrency, permissions, safety

- **D7.1 The publisher serializes per ref and does not cancel mid-flight.** Output: the publisher group is
  `${{ github.workflow }}-${{ github.ref }}` with `cancel-in-progress: false`. A schedule run always runs on
  `main`, so it shares a group with a `main` dispatch. A `develop` dispatch has its own group, and D4.8 keeps
  its buildcache apart. The publisher has no `push` trigger and its schedule publishes, so no run appends a
  `github.run_id` suffix. CI uses the same ref-scoped group with `cancel-in-progress: true`. The merge-bot keys
  on PR number (D8.1). *Prevents a schedule and a dispatch double-pushing one branch, and a cancelled publish
  leaving a partial release.*
- **D7.2 Skipped jobs still need valid permissions.** Output: every reusable job runs under valid least-privilege
  `permissions:`; a callee's extra scope is granted by the caller.
- **D7.3 A `github.event.inputs` boolean is compared as a string.** Output: a boolean input is declared in each
  trigger block the workflow carries. A `github.event.inputs.<name>` read is compared against `'true'`, since that
  context delivers every input as a string. An `inputs.<name>` read keeps the boolean and is used directly. A job or
  step output is always a string too, and takes the same `== 'true'`. *Prevents a string read as truthy, and a
  comparison against the boolean `true` that can never match.*

### D8 - Bots and automation

- **D8.1 Merge-bot.** Output: `merge-bot-pull-request.yml` is a thin caller of the hub's `merge-bot-task`,
  running on `pull_request_target`. The caller grants `permissions: {}`, since every write in the task uses
  the App token. The task merges the PR by URL without checking out its code. It enables auto-merge on
  `opened`/`reopened` where required checks gate the base, squashing on `develop` and merge-committing on
  `main` by the PR's base ref. A base whose rules require no status check is handled differently. The task
  waits for every other check run and commit status on the pinned head to pass. It then merges directly. A
  failed check or a moved head fails the job. So does a head whose checks have not passed and held for a
  minute by the first poll at or after twenty minutes. A head on which nothing but the
  merge-bot has posted never counts as passing. The merge-bot never repeats a failed wait by itself, and the
  `branching-and-release-model` Skill states the recovery. Both rulesets here require the aggregator, so that path is
  not reached. It disables
  auto-merge when a maintainer pushes to a bot branch. The caller also triggers on `auto_merge_disabled`.
  The task re-arms a disable GitHub records under the App on a pull request the merge-bot armed. It re-arms
  once, pinned to the head it read, after the base branch settles. It re-arms only a head the bot itself
  pushed, so the maintainer-push disable stays in place. A second disable on that head, or a refused merge, fails the
  job visibly. A disable a person made stays in place. Concurrency keyed on PR number. This repo passes no
  `rules` or `delete-branch` input: it has no tracker branch outside the task's built-in codegen and
  upstream-version pairs, and auto-delete-on-merge stays off.
- **D8.2 Dependabot auto-merges on green, every tier.** Output: every Dependabot PR, any ecosystem and any
  tier including semver-major, auto-merges once the required checks pass - the checks are the gate, not the
  version bump. A failing check blocks the merge. A merged bump does **not** itself publish (dependencies are
  not shipped inputs); it ships in the next weekly publish.
- **D8.3 No codegen / upstream-version automation.** This repo opens no App pull requests of its own, so the
  hub task's `merge-app` job is inert here. Only its `merge-dependabot`,
  `disable-auto-merge-on-maintainer-push`, and `rearm-auto-merge` jobs ever act.

### D9 - Style, static, and dropped workflows (see section 2)

- **D9.1** Every action and every hub-task `uses:` SHA-pinned with a version comment (sole exception:
  `dotnet/nbgv@master`, inside the hub's own task); an installed-tool version (e.g. the actionlint binary) is
  left unpinned to track latest.
- **D9.2** File/workflow/job/step names follow the suffix rules; a ruleset-bound `context:` name moves only in
  lockstep with the hub's `repo-config/` payloads.
- **D9.3** Multi-line bash `run:` blocks start `set -Eeuo pipefail`. Multi-line `if:` uses `>-`.
- **D9.4** Line endings follow `.editorconfig`.
- **D9.5 No decorative / dropped workflows, and no local copy of a hub task.** No date-badge
  (`build-datebadge-*`), no tool-versions task, no `PUBLISH_ON_MERGE` variable. A local `validate-task.yml`,
  `build-release-task.yml`, `build-docker-task.yml`, `build-executable-task.yml` or `get-version-task.yml` is
  likewise a defect: those are hub-hosted and reached by pin. Their presence is a defect to remove.
- **D9.6** Style is enforced in CI by the hub validator's `lint` job (D1.2), from the same config files the
  editor and Husky hook use.
- **D9.7** Every `actions/checkout` step sets `persist-credentials: false`.

### D10 - Repository configuration

- **D10.1 Required configuration is present.** Output: the secrets, branch rulesets, and repository settings
  section 6 lists are all in place. The detail and validation are in section 6; the audit is 5D.

## 5. Test methodology

### 5A. Static audit (no execution)

Read the workflow files plus `version.json` and assert the fact behind each applicable guarantee with a
`file:line` citation:

- **D0:** CI has no branch matrix; the publisher's single `publish` job passes `github.sha` as `ref` and
  `github.ref_name` as `branch` and gates on `needs.plan.outputs.publish == 'true'`; NBGV invoked once, every
  other consumer reads it via `needs:`; the run builds the trigger ref so `GITHUB_REF` matches the versioned
  branch; every hub-task `uses:` is an owner-scoped `ptr727/ProjectTemplate/...@<sha> # <tag>` and no
  `validate-task.yml`, `build-release-task.yml`, `build-docker-task.yml`, `build-executable-task.yml` or
  `get-version-task.yml` exists under `.github/workflows/`.
- **D1:** CI triggers on every `pull_request`, with no base filter, and on `workflow_dispatch`, with no `push`
  trigger. The `changes` job's `docker` and `dotnet-publish` entries each list the paths that target's build reads,
  no workflow path, and no doc path other than `ARCHITECTURE.md`. `validate` calls the hub validator by pin, passes `CODECOV_TOKEN` by name, and declares
  `RegressionTests`. `smoke-build` `needs:` `changes` and runs with `smoke: true` only on a change to
  either target or a dispatch. It forwards each output to `enable_docker` or `enable_dotnet_publish`, and both are
  true on a dispatch. Every build `upload-artifact` is gated `!smoke`. `global.json` declares
  `test.runner = Microsoft.Testing.Platform`. The unit-test step passes
  `--coverage --coverage-output-format cobertura` with no `--coverage-output`. It prefixes each report to
  `coverage-<guid>.cobertura.xml` before the upload reads the directory.
  `Directory.Packages.props` pins `Microsoft.Testing.Extensions.CodeCoverage` at or above the compatibility
  floor the `dotnet-codestyle` testing guidance defines. The validator's `lint` job runs CSharpier,
  `dotnet format style`, markdownlint, cspell on README/HISTORY, actionlint, editorconfig-checker,
  shellcheck, shfmt, ruff, and mypy. The aggregator runs under `if: always()` and `needs:` `changes`, `validate`,
  `smoke-build`, `integration`, and `test-platforms`. It passes a skipped `smoke-build` and blocks on
  failure or cancellation. It passes a skipped `test-platforms` only where `github.base_ref` is not `main` and the
  event is not a dispatch. It passes a skipped `integration` there too, and on a pull request into `main` whose
  `integration` output is not `'true'`. The `changes` job's `integration` entry lists every `docker` path. The
  `integration` job `needs:` `changes`. It runs only on a dispatch, or on a pull request into `main` with an
  `integration` change. It calls
  `./.github/actions/integration-coverage` with `CODECOV_TOKEN`. That action uploads with `flags: integration`
  and `disable_search: true`, and `.codecov.yml` declares `integration` with `carryforward: true`.
- **D2:** the hub task's `validate-release` job runs before the build jobs and they `needs:` it; it checks
  both arms (main without a prerelease `-`, every other branch with one), strips `+buildmetadata`, self-skips
  on smoke; `publish-release.yml`'s own `plan` job resolves `publish`/`stable` once and every later job gates
  on it.
- **D3:** `main` appears in the release-version gate and the `prerelease` expression; `publicReleaseRefSpec` is
  `^refs/heads/main$`.
- **D4:** `publish-release` triggers are `schedule` + `workflow_dispatch` only (no `push`, no
  `PUBLISH_ON_MERGE`); the single `publish` job gates on `needs.plan.outputs.publish == 'true'` and passes
  `github.sha` as `ref` and `github.ref_name` as `branch`, with `dotnet_publish_project` naming
  `./PlexCleaner/PlexCleaner.csproj` and `docker_image` naming `ptr727/plexcleaner`, `enable_nuget` and
  `enable_pypi` both `false`; `target_commitish` is `GitCommitId`; the `prerelease` boolean
  `== (inputs.branch != 'main')`; the executable attaches `PlexCleaner.7z` via `release-asset-*`; the Docker
  job logs in with `DOCKER_HUB_*` and pushes `latest`/`develop` + `:SemVer2`; release-create gated
  `exists == false || workflow_dispatch`; Docker buildcache is branch-scoped and write-gated on push; the
  `publish-docker-readme` job passes `repositories: '["ptr727/plexcleaner"]'` and the task self-gates to
  `main`.
  The `integration` job gates on `needs.plan.outputs.publish == 'true'` and checks out `github.sha`. The
  `publish` job also needs `validate`, `integration`, and `test-platforms` to succeed.
- **D5:** every upload sets `retention-days: 1`; the release job collects `release-asset-<branch>-*` by
  pattern and deletes those same artifacts by pattern under the release-create condition, `continue-on-error`;
  the caller grants `actions: write`; no blanket artifact delete.
- **D6:** only `test-pull-request.yml` defines the aggregator, so its context has exactly one producing
  workflow. Every hub-task `uses:` resolves from the pin the pull request's own tree carries.
- **D7:** the publisher group is `${{ github.workflow }}-${{ github.ref }}` with `cancel-in-progress: false`.
  The merge-bot keys on PR number. CI uses the standard group. Reusable jobs declare permissions.
- **D8/D9:** the merge-bot is a thin caller of the hub task, runs on `pull_request_target` with
  `permissions: {}`, and keys on PR number. It also triggers on `auto_merge_disabled`. Dependabot auto-merge
  covers every tier. There is no date-badge, tool-versions, or `PUBLISH_ON_MERGE`. Every action and hub-task
  `uses:` is SHA-pinned, and every `actions/checkout` step sets `persist-credentials: false`. Names, shells,
  and conditionals follow section 2.

### 5B. End-to-end trace scenarios (deterministic from the YAML)

| # | Input | Expected output | Exercises |
| --- | --- | --- | --- |
| S1 | PR into `develop` touching `PlexCleaner/**` | `changes` marks `docker`, `dotnet-publish`, and `integration`, so `validate` and `smoke-build` run. Both targets compile/pack, with **no push, no artifact uploads, no release**. `validate-release` self-skips (smoke). `integration` skips, since the base is not `main`. The aggregator succeeds and no artifacts dangle | D0.1, D1.1, D1.2, D1.3, D1.5, D2.2 |
| S2 | PR changing only docs other than `ARCHITECTURE.md` | `changes` marks nothing, so `smoke-build` and `integration` skip. `validate` runs markdownlint, cspell on README.md and HISTORY.md, and the prose gate. The aggregator passes the skips and nothing publishes | D1.4, D1.5 |
| S3 | PR changing only `.github/workflows/**` | `changes` marks nothing, so `smoke-build` and `integration` skip. `validate` runs at the PR's own pin and its `lint` job runs actionlint. The aggregator succeeds | D1.4, D6.1 |
| S4 | weekly `schedule` | builds + publishes `main` only: stable release + refreshed `latest` (multi-arch) + `PlexCleaner.7z`; `target_commitish` = main's SHA; develop is not touched; no dangling artifacts | D4.1, D4.2, D4.4 |
| S5 | `workflow_dispatch` from `develop` | builds + publishes `develop`: prerelease `X.Y.<height>-g<sha>` + `develop` image + `PlexCleaner.7z`; `github.ref` is develop, so NBGV classifies it non-public | D4.1, D4.2, D3.2 |
| S6 | `workflow_dispatch` re-run, no new commits | release-create refreshed on dispatch (or skipped if the tag exists on schedule); the `release-asset-*` delete is gated to the create, so a skipped create leaves them to the retention backstop; Docker re-pushed (base refresh); no duplicate release | D4.5, D5.4 |
| S7 | `workflow_dispatch` from a feature branch | the `plan` job fails with `::error::Dispatch a release from main or develop`; every later job skips -> no publish, and the run is red rather than a silent success | D4.1 |
| S8 | merged dependency bump (any) | `Directory.Packages.props` is not a shipped input and merges don't publish -> **no release**; ships in the next weekly run | D4.1, D8.2 |
| S9 | merged GitHub-Actions bump | not a shipped input, merges don't publish -> **no release** | D4.1 |
| S10 | PR with a CSharpier / format / markdown / workflow-YAML violation, or a spelling violation in README.md or HISTORY.md | the validator's `lint` job fails, so the aggregator blocks the merge | D1.2, D1.5 |
| S11 | `version.json` floor bump merged | merges don't publish -> no immediate release; the new floor ships in the next weekly publish | D3.3, D4.1 |
| S12 | Dependabot semver-major bump (any ecosystem) | auto-merges on green like every other tier; the required checks are the gate | D8.2 |
| S15 | Dependabot bumps a `ptr727/ProjectTemplate` hub-task pin | the PR changes only workflow files, so `smoke-build` skips and `validate` runs at the new pin. A validator regression fails the required check. A dispatch of CI on the target branch after the merge smoke-builds the new release-task pin | D0.4, D1.4, D6.1 |
| S13 | `develop` -> `main` promotion (merge commit) | the merge itself does not publish; `main`'s accumulated changes ship in the next weekly run | D4.1, D8.1 |
| S14 | branch and version classification disagree (NBGV mis-classifies) | `validate-release` **fails loud** with `::error::`; the build and publish jobs skip, so nothing is built or pushed | D2.2 |
| S16 | `workflow_dispatch` of `test-pull-request` on a branch | the filter is bypassed, so `validate`, `smoke-build` with `smoke: true`, and `integration` run at the branch's own pins. `test-platforms` runs too, and the aggregator requires it to succeed. The aggregator runs as `Check workflow status job`, so it posts no required context. Nothing publishes | D1.1, D1.2, D1.5, D1.7, D6.1 |
| S17 | PR into `main` changing only `RegressionTests/synthetic/**` | `changes` marks `integration` but neither target, so `integration` runs and `smoke-build` skips. A builder whose result differs from the expected file fails `integration`, and the aggregator blocks the merge. Into `develop` the same change skips both, and the aggregator passes the skips | D1.2, D1.5, D1.7 |
| S18 | `schedule` or `workflow_dispatch` where the integration run fails, such as a refreshed tool changing a result | `integration` fails, so `publish` and `publish-docker-readme` skip and nothing publishes | D1.7, D4.9 |
| S19 | a PR into `develop`, and a PR into `main` | Into `develop`, `test-platforms` skips and the aggregator passes it. Into `main` it runs, and the aggregator fails unless it succeeds | D1.2, D1.5 |
| S20 | PR into `develop` changing only `Docker/*.sh` or `Docker/Dockerfile` | `changes` marks `docker` and `integration` but not `dotnet-publish`. `smoke-build` runs with `enable_dotnet_publish: false`, so the image builds and the executable's job skips. `integration` skips, and the aggregator succeeds | D1.1, D1.2, D1.5 |
| S21 | PR into `main` touching `PlexCleaner/**` | both targets smoke-build as in S1, and `test-platforms` runs. `integration` runs too, checks every file's result, and uploads its coverage. The aggregator fails unless each succeeds | D1.1, D1.2, D1.5, D1.7 |
| S22 | PR into `main` changing only workflow files | `changes` marks nothing, so `smoke-build` and `integration` skip and the aggregator passes both. `test-platforms` runs, and the aggregator requires it to succeed | D1.2, D1.4, D1.5 |

### 5C. Live probe (where warranted, never publishing)

- Open a trivial-change PR into `develop` touching `PlexCleaner/**` and confirm S1 (both targets smoke-build, nothing pushed,
  aggregator green, 0 artifacts left). Open a docs-only PR that leaves `ARCHITECTURE.md` alone and confirm S2 (smoke
  build skipped, aggregator green).
- After a `main` publish (schedule or dispatch) confirm a stable release (`isPrerelease == false`) with the
  `PlexCleaner.7z` attaching the runtime subfolders. Confirm a multi-arch `latest` + `:SemVer2` too, where
  `docker buildx imagetools inspect` shows amd64 + arm64. After a `develop` dispatch confirm a prerelease
  `X.Y.<height>-g<sha>` + a multi-arch `develop` image. A re-run adds no duplicate release. Absent publish rights, record
  indeterminate and rely on 5A/5B.

### 5D. Configuration audit

Run the hub-hosted `repo-config/configure.sh check ptr727/PlexCleaner release` from a hub checkout, per the
self-audit in [`AUDIT.md`](./AUDIT.md).
It confirms the listed secrets exist, the `main`/`develop` rulesets enforce the required merge method + status
check + signed commits + strict-off, and the repository settings are in place, exiting non-zero on drift.
Secret *values* cannot be read back, so it asserts the names exist (failing if it cannot query them). The GitHub App installation is a best-effort
check (a precise check needs app-level auth, so it notes rather than fails). The Docker Hub token's validity and push scope are a
manual checklist item.

### Assessment

The repo is conformant when every applicable 5A item passes, every applicable 5B scenario matches, and the 5D
configuration is in place. 5C corroborates a scenario where a live signal exists. Procedure: **Audit** (5A + 5D) -> **Trace**
(5B) -> **Probe** (5C, without publishing) -> **Verdict** with the failing guarantee(s) and the triggering
input for each.

## 6. Repository configuration

The workflows depend on configuration outside the YAML. A misconfiguration surfaces only as a failed run, so
the configuration is part of "conformant" (D10 and audit 5D).

**Secrets.**

- `DOCKER_HUB_USERNAME` / `DOCKER_HUB_ACCESS_TOKEN` - Docker Hub credentials the Docker target logs in with to
  push the image, and that the `publish-docker-readme` job pushes the repository overview with. Required in
  **both** the Actions and Dependabot secret stores. A Dependabot pull request runs CI whose Docker smoke
  build logs in too, and that run gets the Dependabot store. The access token needs push scope on `docker.io/ptr727/plexcleaner`. There is no NuGet/OIDC publishing.
- `CODEGEN_APP_CLIENT_ID` / `CODEGEN_APP_PRIVATE_KEY` - the GitHub App credentials the merge-bot mints the App
  token from. Required in **both** the Actions and Dependabot secret stores (a Dependabot-triggered run gets
  the Dependabot store, not Actions secrets). The App must be installed on the repo with `contents: write` and
  `pull_requests: write`.
- `CODECOV_TOKEN` authenticates the coverage uploads to Codecov from the `validate` job's unit-test legs
  and from the `integration` job.
  Report-only and non-gating (the upload sets `fail_ci_if_error: false`, so a Codecov outage or an absent token
  never fails CI). Required in **both** the Actions and Dependabot secret stores. A Dependabot pull
  request runs CI whose `validate` job uploads coverage, and that run gets the Dependabot store.
- The built-in `GITHUB_TOKEN` needs no setup. **No `PUBLISH_ON_MERGE` variable is used.**

**Branch rulesets.**

- `main` - merge-commit merges only; requires the aggregator status check (`Check pull request workflow status
  job`); requires signed commits; "require branches up to date before merging" is **off** (a forward-only
  `develop` makes every post-release `main` tip unreachable from `develop`, so the strict check would fail
  every release).
- `develop` - squash merges only (keeps history linear); requires the same status check; requires signed
  commits; "up to date" is **off** (so same-batch bot PRs auto-merge in parallel).
- The required check's `context:` matches the aggregator job name verbatim (D6.2, D9.2).

**Repository settings.** Auto-merge enabled; squash and merge-commit both allowed (each ruleset narrows its
branch to one); rebase off; auto-delete-on-merge **off** (so `main`/`develop` survive a promotion). Dependabot
version **and** security updates enabled. The GitHub App installed with the scopes above.

**Validation.** This configuration is codified in the hub's own `repo-config/` payloads, and applied and
audited by the hub-hosted `configure.sh`, whose `check` mode is the 5D audit. No copy of those payloads is
carried here. Secret values cannot be read back, so the audit asserts the names exist (failing if they cannot
be queried), and the App installation is a best-effort check.
