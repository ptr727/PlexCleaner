# The Pipeline Architecture

The section below is `WORKFLOW.md` section 3, whole. The D-guarantees it cites by number are `WORKFLOW.md` section 4, carried whole in `d-guarantees.md` beside this file.

## The Architecture

<!-- include: WORKFLOW.md > 3. Architecture -->

### Branch Model

Two workflow models, set per repo by the registry `workflowModel` field. `release` (default) is the feature-branch pipeline `WORKFLOW.md` specifies:

```mermaid
flowchart LR
  feature[feature branch] -->|squash| develop
  develop -->|merge commit| main
  main -.->|no back-merge| develop
```

`operational` repos (live-service config, `workflowModel: operational`) commit directly to `develop` and promote a known-good snapshot to `main` via an occasional PR:

```mermaid
flowchart LR
  edit[direct signed commit] -->|advisory CI| develop
  pr[pull request] -->|validation CI, reported not required| develop
  develop -->|merge commit, enforced validation CI| main
```

The direct commit is an **allowance, not a substitute for review**. The ruleset drops the pull-request *requirement*, which permits a direct push without withdrawing the pull request. So a change worth reviewing still takes one, and both paths reach `develop` legally. Which changes those are is stated as a shape rather than a line count in `GOVERNANCE.md` "Operational Repositories". That section owns the test and is the one place it is written, since nothing in a ruleset can apply it. What differs is when validation lands. On the direct-commit path the commit is already on the branch, so CI can only be advisory after the fact. That is the accepted cost of the model. On the pull-request path the change has not landed, so validation is pre-merge and actionable, the moment it is worth the most. The lint workflow's `pull_request` trigger therefore filters no base branch (`WORKFLOW.md` section 6). That is what makes **D1.2** hold here, since its input is *any* PR and the operational model is no exception. The check is reported on a `develop` PR rather than required. That is because a required status check on `develop` binds the direct push too, and would dissolve the allowance the model is built on.

Their CI is lint/validation: editorconfig/EOL plus domain linters such as Home Assistant or ESPHome config validation or a firmware build. It runs **no unit tests** unless the repo carries a .NET test project or a Python suite the validator runs. Tests that its own validate hook, or a validator job it adds beside the hub call, runs count too. A suite in a directory the validate call names in `python-directories` is one it runs. The declaration decides what the validator gates, per D1.2. With no tests for a type, the build/test D-guarantees in `WORKFLOW.md` section 4 are **N/A** for it, as for `source-only` (`WORKFLOW.md` section 6). Where it has tests, the `csharp` or `python` guarantees they bring apply as in any other repo, D1.6 included. That holds whether or not it declares `python-directories`. What binds either way is the promotion gate and the source-only release on manual dispatch (`releaseTrigger: dispatch-only`, tag + source zip). At the promotion gate, the `develop -> main` PR must pass the required `Check pull request workflow status job`. Branch-model rulesets are specified in `GOVERNANCE.md` "Branching Model" rather than in `WORKFLOW.md`.

### Two Layers: Orchestration vs Build

- **Orchestration** is generic and forms the standardization baseline **at the job level**. It is the single-branch publisher, the `get-version`, `validate-release`, and `github-release` jobs, and the `changes -> smoke-build -> aggregator` shape of the PR workflow. These job *bodies* should not need per-repo edits.
- **Build** is repo-owned in shape: the leaf a target runs. A repo owning its release task hosts its leaves itself. A repo calling the hub-hosted task shapes a leaf through a composite-action hook of its own. The task runs that hook in place of its hub default where the file exists. For the .NET, NuGet, and PyPI leaves it is `.github/actions/<job>/action.yml`, named for the build job (`dotnet-publish`, `build-nuget`, `build-pypi`). For the Docker leaf it is `.github/actions/docker-prepare/action.yml`, which a `docker_matrix` the caller passes bypasses along with the default. A `docker-build-base` hook, which has no default, builds a shared base layer where the caller sets `docker_build_base`. A file target the task ships no leaf for, such as a data zip, is the `build-release-asset` hook. That hook has no default either, and runs where the caller sets `enable_release_asset`. It writes the target's files into the directory the task names, on a smoke run too, so the pull request proves they build. The task uploads them on a non-smoke run.
- **What the repo curates** (by design, not a leak): the *list* of targets. A repo calling the hub-hosted release task reaches it by pin and carries no copy. So adding or dropping a target edits the caller's own surface. That surface is the `enable_<target>` value its publisher passes, and the publisher's `on.push.paths` entries where it carries a `push` trigger. The surface also covers `expect_release_assets` where the change adds the first file target or drops the last (D4.3). In the PR workflow the surface covers the `changes` paths-filter entry + output + the `smoke-build` enable-forward. For a package target the surface also covers the separate `publish-<target>` job. The release task's `enable_*` inputs, its per-target build jobs, and their `github-release` and `build-docker` `needs:` entries belong to the task. So a target the hub task declares no input for is a change to that task first (`WORKFLOW.md` section 6, the `library` row). The exception is a file target, which the `build-release-asset` hook carries. A repo owning its release task edits those in its own file. There "verbatim" applies to the `github-release` job and the version/publish-plan logic, except that job's own `needs:` list. It never applies to the task's job list.

### The Seam Contract

A target contributes a file to the GitHub release by uploading a workflow artifact named `release-asset-<branch>-<target>`. The release job collects **every** matching artifact by **pattern** (`pattern: release-asset-<branch>-*` + `merge-multiple: true`), never an `artifact-ids:` naming one job's output. Canonical for **every** repo, single-target included. Switching to an `artifact-ids:` handoff forks the release download.

```mermaid
flowchart LR
  dotnet[dotnet-publish] -->|release-asset-BRANCH-dotnet-publish| store[(run artifacts)]
  nuget[build-nuget] -->|release-asset-BRANCH-nuget| store
  pypi[build-pypi] -->|release-asset-BRANCH-pypi| store
  store -->|pattern + merge-multiple| rel["github-release job (D6)"]
  nuget -->|nuget-build-BRANCH| pub["publish-TARGET job in the repo's own publisher"]
  pypi -->|pypi-build-BRANCH| pub
  pub -->|push| registries[(registries)]
  docker[build-docker] -->|push| registries
```

The diagram writes `BRANCH` and `TARGET` where the prose writes `<branch>` and `<target>`. That is because a mermaid label is sanitized as HTML at render, and an angle-bracket placeholder is dropped as an unknown tag. This reaches node labels as well as edge labels, which is why the Release Model diagram below writes `X.Y.Z-g-sha` rather than bracketing its own placeholder.

### Reusable-Task Parameter Contract

Every leaf and the release task take `ref`, `branch` (the **logical** branch that drives config/tags/prerelease), and where relevant `smoke`. Branch-derived config keys off `inputs.branch` (the logical branch the caller passes). Artifact names carry the branch.

### Versioning

NBGV versions the branch being published. Each run builds a single branch (the trigger ref), so `GITHUB_REF` already names it and NBGV classifies it directly, and no `IGNORE_GITHUB_REF` override is required. The default branch is the public-release ref, so it builds clean `X.Y.Z`. Every other branch builds a prerelease `X.Y.Z-g<sha>`. `version.json`'s `version` is the major.minor floor. NBGV appends the git height as the patch. **NBGV and `version.json` are retained even by a repo with no compiled code**. They are retained because they are the source of the release tag (`SemVer2`) and `target_commitish` (`GitCommitId`) and the prerelease classification. The .NET SDK is pulled in only as the versioning toolchain. A package build derives its registry version from the same NBGV outputs. The PyPI version is the `X.Y.Z` core of `SemVer2`, any prerelease or build segment dropped, with a PEP 440 `.dev0` appended on the `develop` branch. A wrapper repo may drive its build/image version from an external committed `name -> version` state file while NBGV still tags the release.

### Validate-at-Entry

When a workflow's inputs carry a cross-input or input-versus-derived-state invariant, assert it **once** in a dedicated entry job/step the downstream jobs `needs:`. That job/step fails fast with `::error::` before any build or publish.

### Resource Lifecycle

Workflow artifacts are an **intra-run handoff** only. Durable copies live on the release/registry. The rule is as follows. A transfer artifact handed **between jobs** is deleted by exact name/pattern **at its point of consumption**. The delete is **gated to the half of the consumption whose failure would leave it not yet redundant** (D5.2 names the two halves). And the delete is **best-effort**. **Every** `upload-artifact` sets `retention-days: 1` as the universal failure-path backstop, so no terminal blanket-delete job is needed. The run is **never** blanket-deleted (`.artifacts[].id`). See D5.

### Fast PR Feedback

PRs validate fast and never publish: a paths-filter smoke-builds only changed targets. A validation job always runs. A slow check added beside it may run only on the way to `main` (D1.2). Smoke builds compile/lint/test but upload nothing and push nothing. One aggregator gates the merge wherever a ruleset requires it. See D1.

```mermaid
flowchart TD
  pr[pull request] --> ch[changes paths-filter]
  ch -->|target changed| sb["smoke-build changed targets, a Docker image linux/amd64 only"]
  ch -->|workflow-only, or docs in no target entry| skip[smoke-build skipped]
  val[validation job] --> agg["Check pull request workflow status job (D1)"]
  sb --> agg
  skip --> agg
  agg -->|success| ok[merge allowed]
```

### Release Model

Each publish builds a **single branch**, the trigger ref (`main` a release, `develop` a prerelease). So there is no branch matrix, and `github.ref` always names the built branch. The following invariants hold under every publishing model. A **human merge never auto-publishes**. A **manual dispatch** of `main` or `develop` publishes. Each run builds one branch. An unchanged version cuts no second release on a schedule or push trigger, while a dispatch refreshes it (D4.4). A `plan` job (`publish-plan-task.yml`) decides once, and a job downstream of it either gates on its outputs or inherits the skip through `needs:`. The App merges every Dependabot/codegen PR, so `github.actor` gates a `push`, and a push by anyone else publishes nothing. The `push` is main-only, so a develop bot merge publishes nothing (its prerelease comes via dispatch). **Every repository whose registry `status` is `cataloged` releases**, whatever its types. Every release is a tag on the built commit plus a source archive, README, and LICENSE. Targets amend it with `release-asset-*` files. A registry push contributes none, and is made by the Docker leaf for an image and by the separate `publish-<target>` job for a package. Docker re-pushes by design.

Each repository runs one publishing model. Its registry `releaseTrigger` declares the model, and the first comment line of its `publish-release.yml` names it as `# Publishing model: <token>.`, followed by a line giving the reason. The audit reads both against the publisher's `on:` keys.

| Model (`releaseTrigger`) | Triggers | A bot merge to `main` | The weekly `main` schedule | Why |
| --- | --- | --- | --- | --- |
| `dispatch-only` | `workflow_dispatch`, optionally a weekly `schedule` | Publishes nothing | Retests the shipped `main` and publishes nothing, since each job calling `build-release-task.yml` gates on a dispatch (D4.1) | Nothing downstream pulls automatically, or the consumer pulls on its own schedule, so the maintainer ships on demand. |
| `scheduled` | `workflow_dispatch` and a weekly `schedule` | Publishes nothing, and ships in the next scheduled run | Publishes | A dependency bump cannot cheaply be told apart as affecting the image or not. So bot merges batch into one weekly build, which also refreshes the base image. |
| `scheduled-upstream-pin` | The `scheduled` set, plus a `push` to `main` whose `paths` name only the upstream pin file | Publishes when it moves the pin, and otherwise ships in the next scheduled run | Publishes | A new upstream version ships at once, while every other change still batches. A bot merge moves the pin, from the D8.3 tracker or from codegen (D8.2). A pin a human merges, as a tracker with `auto-merge: false` needs, ships on the next publish (D4.1). |
| `bot-push` | `workflow_dispatch` and a `push` to `main` whose `paths` name the shipped inputs | Publishes when it touches a shipped input | None | A registry version cannot be re-pushed, and a dependency bump republishes to keep the package's declared dependencies current. |

Choose a model by asking these questions in order, and take the first that answers yes. Where none does, choose `dispatch-only`:

1. Does it wrap an upstream product whose new version should ship at once? Choose `scheduled-upstream-pin`.
2. Is it an image whose dependency bumps can wait for a weekly rebuild? Choose `scheduled`.
3. Does every code or dependency change to its shipped inputs have to ship, as for a package or a library asset consumers take by version? Choose `bot-push`.

`dispatch-only` is then the model of a project that ships only on demand. A source-only repository declaring no build-target type, a Home Assistant integration, and every operational repository take it.

A `bot-push` publisher decides what publishes through its `on.push.paths` list. The list is inclusion-only, and a path joins it when it ships in a target or starts affecting the shipped output (D1.1). So an Actions bump matches no path and publishes nothing. One imprecision is an open question rather than a requirement. `Directory.Packages.props` and `uv.lock` also pin test-only dependencies, so a test-only bump republishes.

```mermaid
flowchart TD
  disp["dispatch of main or develop: every model"] --> one["build the one trigger branch"]
  sched["weekly main schedule: scheduled, scheduled-upstream-pin"] --> one
  push["paths-filtered push to main: bot-push, scheduled-upstream-pin"] --> actor{"plan: pushed by the App or Dependabot?"}
  actor -->|yes| one
  actor -->|"no, a human merge"| none["no publish"]
  retest["weekly main schedule: dispatch-only"] -->|"retest, publish jobs gate on dispatch (D4.1)"| none
  one -->|main| vmain["version X.Y.Z stable (D3)"]
  one -->|develop| vdev["version X.Y.Z-g-sha prerelease (D3)"]
  vmain --> relm["github-release + registries: latest (D4)"]
  vdev --> reld["github-release + registries: prerelease (D4)"]
```

### Output Seam by Destination

Pick each output's path by **where the artifact goes**:

- **File on the GitHub release** (zip, binary, packaged library): one leaf per output uploading `release-asset-<branch>-<name>`. For a repo calling the hub-hosted task, the path is instead the files its `build-release-asset` hook writes, which the task uploads as one such artifact. The repo keeps `expect_release_assets: true` (its default).
- **Package-registry push** (NuGet, PyPI): the leaf builds and uploads a build artifact (`nuget-build-<branch>` / `pypi-build-<branch>`). A separate `publish-<target>` job in the **publishing repository's own** publisher consumes it and pushes. Each registry publishes through OIDC Trusted Publishing, never a stored API key, and that push sits outside the leaf for the reasons that follow. Trusted publishing validates the OIDC token's `job_workflow_ref` claim, which names the workflow the job actually ran from. So a push made from a reusable workflow a *different* repository hosts is rejected at the token exchange. There NuGet.org answers `HTTP 401` with `does not start with <owner>/<repo>/.github/workflows/`. That alone rules out a leaf another repository hosts. A leaf this repository hosts clears the claim, and the split still applies to it. That is because a called job declaring no `permissions:` runs under the calling job's whole grant. So a push anywhere inside the release task would put `id-token: write` on every job in it, rather than at the one entry point D7.2 requires. The registered trusted-publishing policy therefore names the publisher, `publish-release.yml`. PyPI additionally gates its publish job behind an environment. NuGet.org binds its policy to the workflow file rather than to an environment and needs none. NuGet's and PyPI's default leaves also upload a `release-asset-*` carrying the package files.
- **Image-registry push** (Docker): the leaf pushes every publish multi-arch (amd64+arm64), from either branch, and contributes no `release-asset-*`. A smoke build is `amd64`-only, so the arm64 emulation is reserved for a publish.
- **Filesystem on a host the project owns** (a static site, a config tree): the leaf builds the tree and ships it to the host. It contributes no `release-asset-*`. The transport is the repo's own. The contract fixes the rest. The deploy is a **separate `workflow_dispatch`** from the release, so a redeploy of an unchanged commit mints no tag. A host rebuild, a rollback, or proving a branch on a non-production environment then costs nothing. Its credentials come from a **per-environment GitHub Environment** rather than the repository secret store. The deploy also ends by asserting **what the host serves** rather than the transport's exit status (D4.6). Retention at the destination is bounded by a declared count, with one side recorded as owning the prune. That side is the deploy where its credential can observe the destination, and the host where that credential is deliberately write-only (D5.6).
- **No file target** (Docker-only, source-only without build targets, or PyPI-only with a no-asset hook): the release is tag + source zip + README + LICENSE. The caller **MUST pass `expect_release_assets: false`** to the release task. A publisher with file targets retains the default `true`. This setting is caller-specific. The default `true` fails on `fail_on_unmatched_files` when no assets exist. A **source-only** repo declaring no build-target type beside it also passes every `enable_*` input as false, having no build leaf (see `WORKFLOW.md` section 6).

`WORKFLOW.md` section 3 keeps the architecture. The `workflow-ci-contract` Skill carries this section whole as a generated include, at `.agents/skills/workflow-ci-contract/references/architecture.md` in the hub. That path is not a repo-relative link, since it is hub-local and not carried into every fleet repo.

<!-- /include -->
