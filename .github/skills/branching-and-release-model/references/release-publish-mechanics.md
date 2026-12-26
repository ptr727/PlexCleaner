# Release Build and Publish Mechanics

Full detail for the "Publishing" rules in `SKILL.md`. Load this when adding or removing a release
target, or wiring a new leaf build task. Also load it when deciding where a build output belongs
(a GitHub Release asset, a package-registry push, an image push, a deploy). Also load it when
recovering a package push that failed after the release was already cut. Also load it when
setting up a wrapper repo that tracks an upstream release. It is not for reading the release
model's shape, which the SKILL.md summary covers.

## Reusable-task parameter contract

Every `build-*-task.yml` and `build-release-task.yml` takes `ref` (git ref to check out/version)
and `branch`. The `branch` input is the logical branch driving config/tags/prerelease, where
`main` => Release/`latest`/non-prerelease, else Debug/`develop`/prerelease. Where relevant they
also take `smoke`.
**Branch-derived config keys off `inputs.branch`**: each run builds one branch. The top-level
publisher passes `branch: ${{ github.ref_name }}`, which the tasks forward and read as
`inputs.branch` (not `github.ref_name`) for config/tags/prerelease. `get-version-task.yml` takes a
`ref` so NBGV versions the right branch.

## Per-target subsetting

`build-release-task.yml` is a hub-hosted task with per-target `enable_*` inputs. So a repo drops a
target by setting its `enable_<target>: false` at the caller stub rather than deleting a job. That is because the
hub task carries the full job graph for every repo. The caller stub's `with:` block is where
the target list is expressed. A repo still curates, in `test-pull-request.yml`, its
path-filter entry, that filter's output, and the `smoke-build` enable-forward, together
per D6.4. That is because an entry nothing consumes never smoke-builds the target. A repo also curates, for a package
target, the `publish-nuget` or `publish-pypi` job in its own `publish-release.yml`, since
`id-token: write` belongs at that one entry point. CodeGen, versioning, merge-bot, and Dependabot
are target-agnostic.

## Orchestration vs. build: the override seam

The split between the generic **orchestration** layer and the repo-owned **build** layer is `WORKFLOW.md` section 3's.
The `release-asset-<branch>-<target>` pattern handoff that keeps the seam between them clean is
also section 3's. So is what a repo curates when it adds or drops a target. All of it sits under
"Two Layers: Orchestration vs Build" and "The Seam Contract", which the `workflow-ci-contract` skill
carries whole as its `references/architecture.md`. A caller of the hub-hosted
`build-release-task.yml` also sets the inputs its enabled targets need, `docker_image` and the
project-path inputs among them.

## Map your outputs to the right seam

Pick by where each artifact *goes*, not by language:

- **Files attached to the GitHub Release** (zips, binaries, packaged libraries): a dotnet-publish
  hook or a build-nuget hook per output, each uploading `release-asset-<branch>-<target>`.
  The default PyPI leaf uploads one too.
  The .NET `dotnet publish` lives in the dotnet-publish hook and `dotnet build` in the build-nuget hook, though a package push lives in neither.
  The hub default takes an explicit project path.
  A project needing different build behavior replaces the hook.
  A data-only repo's own output (e.g. a symbol library) is a file target, which the `build-release-asset` hook
  builds when the caller sets `enable_release_asset: true`. The hook has no hub default, so the caller provides
  `.github/actions/build-release-asset/action.yml` and the task fails without it.
- **Package-registry pushes** (NuGet.org, PyPI): each is split, and the push never sits in the
  hook. OIDC trusted publishing validates the token's `job_workflow_ref` claim, which names the
  workflow the job actually ran from. So a push from a hub-hosted task is rejected at the token
  exchange, NuGet.org answering `HTTP 401` and PyPI under its own code. And D7.2 has a callee
  declare `permissions:` only where every caller grants that scope at startup. So the release
  task's jobs declare none and run under the calling job's whole grant. A push anywhere inside
  that task would therefore put `id-token: write` on every job in it. The
  build-nuget hook uploads a `nuget-build-<branch>` artifact for a separate `publish-nuget` job in
  the caller's own `publish-release.yml`. That job authenticates through `NuGet/login` and therefore
  carries `id-token: write` (plus `actions: write` to delete the artifact it consumed). The hook
  *also* uploads a `release-asset-*` (.7z) for the GitHub release.
  PyPI is the same shape.
  The hub default leaf uploads the `pypi-build-<branch>` artifact and a `release-asset-<branch>-pypi` carrying the wheel and sdist.
  The separate `publish-pypi` job in the caller's own `publish-release.yml` does the OIDC Trusted-Publishing upload.
  It runs behind an `environment: pypi` gate and with `skip-existing: true`.
  The `id-token: write` permission is granted only at that one entry point.
- **Image-registry pushes** (Docker Hub): `build-docker-task.yml`, hub-hosted like
  `build-release-task.yml`, pushes every publish multi-arch (amd64+arm64), from either
  branch, and contributes **no** `release-asset-*`. A smoke build is `amd64`-only. The image set comes from a docker-prepare hook (the hub default emits the
  single vanilla entry an `image` input implies). A multi-image or upstream-pinned repo carries its
  own hook, and a shared base layer comes from a required docker-build-base hook with no hub
  default. To publish the Docker Hub repository overview, the hub-hosted `publish-docker-readme-task.yml`
  pushes a readme via `peter-evans/dockerhub-description` (single-repo by default, matrix per
  image for multi-image repos). It is wired into `publish-release.yml` and gated to `main` both by the
  caller's `branch` input and inside the task itself. A `docker-readme-transform` hook sets a
  `readme-filepath` step output naming which file to push, defaulting to `Docker/README.md` if
  present else `README.md` as-is. So a repo needs a hook only to render the file first or to
  override that default.
- **Filesystem on a host the project owns** (a static site, a config tree): a deploy leaf builds
  the tree. It ships the tree over the repo's own transport, contributing **no** `release-asset-*`. It
  is a **separate `workflow_dispatch`** from the release, so a redeploy of an unchanged commit
  mints no tag. Its credentials come from a **per-environment GitHub Environment** rather than
  the repository secret store. Its last step asserts what the host actually serves, the release id
  and the environment, never that the transport exited zero. Retention at the destination is
  bounded by a declared count. One side is recorded as owning the prune: the deploy where its
  credential can observe the destination, the host where that credential is deliberately
  write-only.
- **Source-only / no build** (validate + tag + release): the repo has no leaf build tasks.
  Its dispatch-only `publish-release.yml` calls the hub-hosted `build-release-task.yml` after the repo's reusable validation task succeeds.
  The caller sets `github: true`, every `enable_*` input to false, and `expect_release_assets: false`.
  The reusable task runs NBGV and creates the release with the tag, automatic source archive, README, and LICENSE.

`get-version-task.yml` installs the .NET SDK only because NBGV needs the runtime to compute the
version/tag. That runtime is heavyweight but expected even for a non-.NET repo, and acceptable as-is.

## No-op republish guarantee

A scheduled or push publish with NBGV `SemVer2` **unchanged** (no new commit since the last
publish) re-pushes **nothing** to GitHub Releases, NuGet, or PyPI. That is because each keys on the
version string. For GitHub Releases, the `github-release` job's `release-exists` check skips the
create step, and a dispatch refreshes the release instead of skipping. For NuGet it is
`dotnet nuget push --skip-duplicate`, and for PyPI it is `gh-action-pypi-publish`
`skip-existing: true`.
**Docker always re-pushes** by design: it picks up upstream base-image refreshes (e.g.
`ubuntu:rolling`) that aren't visible in the repo. Boundary: `version.json` has **no
`pathFilters`**, so *any* commit, including a CI/workflow-only or docs-only change, advances the
NBGV git height and therefore `SemVer2`. The next publish *does* create a fresh release for it
even when the shipped binary is byte-identical. This is accepted NBGV behavior, and `pathFilters`
are intentionally not added.

## Recovering a failed registry push

A package publish job is gated like everything else, `needs:` the release-task call, so a failed build skips it. The **push inside it** is what no gate can reach, because it runs after the whole release task and therefore after `github-release`. `WORKFLOW.md` D4.5 names the recovery routes and leaves their mechanics here. A rejected token exchange, a registry outage, or a trusted-publishing policy naming the wrong workflow file leaves a published release and tag. That release and tag name a version that never reached the registry. The recovery is a re-dispatch or a full re-run rather than a cleanup. **A full re-run is always available inside its window, and a re-dispatch only while the branch tip has not moved.** So the tip decides whether there is a choice at all rather than which route to take. What re-dispatch buys, where it is available, is that it outlives the re-run window.

**Re-dispatch, available only while the tip has not moved.** A `workflow_dispatch` takes a ref rather than a commit, and D2.3 admits only `main` or `develop`. So what it builds is that branch's tip at dispatch time. While the tip is still the commit whose push failed, a re-dispatch rebuilds the same version and runs its push again. It refreshes the release the way any dispatch does.

This is a time-of-check-to-time-of-use race rather than a guarded operation, because nothing compares the tip against the failed run. So a push landing between the two mints a new version instead of erroring. The operator then sees a green publish that left the failed version unpublished. Confirm the failed run's own head commit still equals the branch tip immediately before dispatching. Make that comparison with `gh run view "<id>" --json headSha` against `gh api "repos/{owner}/{repo}/branches/<branch>"` for the branch that run built rather than whichever branch is to hand. Where the two differ, or where the check is not worth making, prefer the re-run route, which is bound to that commit by construction. In those cases, fall back to re-dispatch only once the re-run window below has closed.

**Re-run all jobs, available inside the window whatever the tip has done.** `gh run rerun "<id>"` replays the run under the original event's `GITHUB_SHA` and `GITHUB_REF` and re-executes every job rather than only the failed ones. The publisher pins the release task to that commit with `ref: ${{ github.sha }}`. So `get-version` recomputes the same version from the same commit and history, and each build leaf checks out the `GitCommitId` that job emits. So the package artifact D5.2 deleted is rebuilt and re-uploaded rather than missing when `publish-<target>` downloads it. That job then retries the push it failed. The release itself needs nothing from the re-run, the failed run having already cut it. However, on a dispatch-triggered run the re-run re-enters `github-release`. That job refreshes the release per D4.4's dispatch leg and runs the `release-asset-*` delete with it per D5.2. A re-dispatch here would build the new tip instead. NBGV derives the version from git height, so that is a further version and the one whose push failed never reaches the registry.

The qualifications below come with the re-run route.

- D4.4 and `WORKFLOW.md` 5B's S9 describe a re-run whose predecessor push **succeeded**, where the registry dedupes the second one. This is the case they do not cover, and its retried push is the first the registry ever receives for that version.
- GitHub offers a re-run only within **30 days** of the initial run. A repository's own **log** retention setting can be shorter, so the usable window is the shorter of the two. This is the run's own retention and is unrelated to D5.4's `retention-days: 1`, which bounds an uploaded artifact rather than the run.
- **Re-run failed jobs** (`--failed`) does not serve here. D5.2's delete runs on the path that reaches this case, its gate being `!cancelled()` and the download having succeeded. So it has already removed the package artifact a `--failed` re-run would download, and only the full re-run rebuilds it.

Past the window, a moved tip leaves that version with no route to the registry. The release and tag already name it, and removing them is not the answer. Leave them, and let the next publish carry a later version. Record the gap in `HISTORY.md`, since the release body is regenerated on any later dispatch refresh and cannot hold the record.

What no route settles in advance is whether the registry accepts the retried push.

## Wrapper repos that track an upstream release

A repo wrapping an upstream release uses the hub-hosted `check-upstream-version-task.yml`. A
required `resolve-upstream` hook sets a `versions` step output, a **JSON object of
`name -> version`**. That output is written to a committed state file at the **repo root beside
`version.json`** (default `upstream-version.json`). It sits at the repo root, not under
`.github/`, since it is a build-input version source rather than GitHub-platform config. The task
also opens a rolling App-signed bump PR per branch that the merge-bot auto-merges
(`merge-upstream-version`). The object carries one key for the common single-version case
(`{"version": "X"}`). It carries N keys for a wrapper that pins several upstream components (e.g.
an image plus a companion tool). The build reads each component by key, and the bump PR's
title/body name only the keys that actually moved. Call it from a scheduled
entry-point workflow and matrix only the branches that ship the version (a CI-only version uses
`["develop"]`). A merged bump ships on the **next publish**. Where the publisher's `on.push.paths` name the
state file, as the `scheduled-upstream-pin` publishing model requires, a merge-bot merge of a `main` pin bump
is that publish. Otherwise it waits for the next scheduled or dispatched publish. A tracker whose bump needs a human decision instead of auto-merge sets
`auto-merge: false`. That prefixes the head so no merge-bot rule matches it. An example is a
tracker that snapshots a package list to review rather than a version to adopt outright. A second
tracker in a repository already running one passes its own `state-file` and `bump-branch-prefix`.
It also passes a `hook-input` value the shared `resolve-upstream` hook branches on. One that
auto-merges also needs a merge-bot rule matching its prefix. `docs/reusable-workflows.md`
"Adopting the Type-Specific Tasks" in the hub gives the full shape.
