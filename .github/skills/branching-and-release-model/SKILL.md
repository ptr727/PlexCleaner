---
name: branching-and-release-model
description: >-
  Governs how a ptr727/ProjectTemplate fleet repo branches, promotes, and publishes: the feature ->
  develop -> main flow, squash-only vs. merge-commit-only branch protection, the promotion traps,
  the fleet's publishing models, NBGV versioning, and the operational-repo delta. Use this whenever
  choosing a target branch, promoting develop to main, resolving a promotion conflict, deciding
  whether a config change needs a PR or can commit straight to develop, bumping version.json, adding
  or dropping a release target, or reasoning about why a merge did or didn't publish. Triggers even
  when the request sounds like ordinary git housekeeping ("just push this config fix", "merge
  develop into main"), because a step correct in one workflow model is a rule violation in the
  other. This is the git policy: `workflow-ci-contract` keeps the YAML half, and performing a
  promotion merge or a release dispatch is `merge-and-release`, which wins where both fire.
---

# Branching and Release Model

## Why this exists

Two workflow models exist because the underlying repos are two different things. Most fleet repos
ship versioned units of delivery, so they earn a feature -> `develop` -> `main` flow with real
release gates. A handful of repos instead track a live service's running state (Home Assistant,
ESPHome, Vantage, home automation configs). There the "release" is the config already committed,
not something built and shipped later. Applying the release model's ceremony to an operational
repo is wrong there and correct in a release repo. Skipping the release model's gates on a repo
that actually ships versioned artifacts is wrong there and correct in an operational repo. That is
why this is one skill keyed on which repo you're in rather than two skills that never talk to each
other.

## Which model this repo uses

Read the registry `workflowModel` field for this repo (`release`, the default, or `operational`).
The rest of this skill's "Branching" and "Publishing" sections describe the `release` model. The
"Operational repositories" section below is the complete delta for `operational` repos. Anything
not mentioned there is unchanged. When in doubt which one applies, check `registry/repos.json`
rather than guessing from the repo's contents.

## Branching (release model)

- **GitHub's repository setting for "default branch" reads `main`, but `develop` is where work starts and where in-flight content lives.** A worktree or clone that defaults to "the default branch" lands on `main`. It can silently miss content that has merged to `develop` but not yet been promoted. Before branching off a change, or asserting something absent from this repo, check `develop`, not just whichever branch a tool defaulted to. See GOVERNANCE.md "Verification Discipline" on naming the branch a "does not exist" claim was checked against. See also the `repo-worktree` skill, which owns the worktree-creation moment this base-branch choice is made at.
- `develop` is the integration branch. Feature branches -> `develop` is **squash-only**, which
  keeps `develop` linear.
- `develop -> main` is **merge-commit only** (no squash, no rebase). Merge commits preserve
  `develop`'s commit list as a real second-parent reference on `main`. That lets the release
  model attribute releases to the develop commits that produced them. Branch protection enforces
  this: the `develop` ruleset allows only `squash`, the `main` ruleset allows only `merge`.
- All commits on both branches must be cryptographically signed (SSH or GPG), see
  `git-commit-conventions`. Squash and merge commits created via the GitHub UI are signed by
  GitHub's web-flow key.
- **`develop` is forward-only, with no `main -> develop` back-merges.** The `develop` ruleset's
  squash-only setting physically blocks merge commits on `develop`. Any historical back-merge
  commits in `git log` predate this rule and must not be repeated. A change such as a hotfix can land on `main`
  outside the feature -> `develop` -> `main` flow. Such a change reaches `develop` by a feature
  pull request of its own. To catch one before starting work, run
  `git diff origin/develop origin/main` after `git fetch origin`. Its `+` lines are candidates,
  and which ones to mirror is judgment.
  `git log origin/develop..origin/main` is no substitute, because every promotion merge and every
  `main`-direct bot commit lists there too.
- **Never delete `develop`, and take the EOL-only conflict by taking develop's side.** A
  promotion PR's head *is* `develop`, so `--delete-branch` deletes it. An EOL-only conflict on a
  workflow YAML file resolves on a throwaway branch off `main`, not on `develop`. Full recovery and
  conflict-resolution commands: `references/branch-protection-and-promotion.md`.
- **A merge or release ends with worktree cleanup and the base clone on current `develop`.** Run the `repo-worktree` post-merge procedure after a feature squash merge. Run it again after a promotion or release completes, unless the user explicitly asks to retain a checkout or branch. Remove finished task, conflict-resolution, installer, and release helpers. Never delete `develop`, and never leave the base clone on `main` merely because `main` was promoted or released.
- **Issue-closing keywords (`Closes #N`, `Fixes #N`) go in the `develop -> main` promotion PR's
  body, and nowhere else.** The keywords are `close`, `closes`, `closed`, `fix`, `fixes`, `fixed`,
  `resolve`, `resolves`, and `resolved`. Each closes the issue it directly precedes once the text
  holding it reaches the **default branch** (`main`). A feature -> `develop` PR targets another
  branch, so it registers no closing reference itself. Its squash commit's message is still what
  the repository's squash setting composes, read live with
  `gh api "repos/<owner>/<repo>" --jq .squash_merge_commit_message`. Where that reads `PR_BODY`, as
  it does in the hub, the PR body becomes the commit message. So a `Fixes #N` in that body lands
  on `develop` and closes #N when the promotion brings the commit to `main`. That holds whatever
  the promotion body says. A direct-push commit message on `develop` behaves the same way. So a
  feature PR body or a direct-push commit carries no closing keyword. It names the issues it fixes,
  where it names them, in the inert `Closes on promotion: #N, #M` line. The promotion PR's body
  carries one closing keyword per issue those lines name. In an operational repository that line
  is required, as "Operational repositories (the complete delta)" below sets. A change that undoes
  a fix not yet on `main` names that fix's issues in one `Reopens on promotion:` line. It writes
  that line where a `Closes on promotion:` line would go. A rollback committed as an ordinary change
  is one. The line is required because a rollback often carries no revert marker for the range to
  show. The promotion body takes no closing keyword for an issue when the latest change naming it
  on either line uses that line. Closing by hand is the ordinary route wherever the keyword cannot fire. Cases include a
  promotion that already merged without it, or completed work with no promotion imminent. Closing by hand is
  not a repair for a botched promotion. Cite the squash SHA and re-read that commit before closing.
- **A closing keyword fires inside a sentence that negates it.** GitHub matches the keyword and
  the reference alone, with at most a colon between them, and reads no other word. So each of
  `does not fix #N` and `narrowed rather than closed: #N` closes its issue. Where text names an
  issue it leaves open, keep every keyword away from the reference, as in `#N stays open`. Reading the
  text misses this. So check a promotion PR mechanically after opening it and after each body
  amendment. Check it again when reporting it ready and before merging it, since a merge into
  `develop` moves the range.
  Compare the `refs`
  `gh api graphql -f query='query($o:String!,$r:String!,$n:Int!){repository(owner:$o,name:$r){pullRequest(number:$n){closingIssuesReferences(first:100){totalCount nodes{number repository{nameWithOwner}}}}}}' -f o="<owner>" -f r="<repo>" -F n="<number>" --jq '.data.repository.pullRequest.closingIssuesReferences | {total: .totalCount, refs: [.nodes[] | "\(.repository.nameWithOwner)#\(.number)"]}'`
  prints with the intended set, each written `<owner>/<repo>#N`. A reference to another
  repository's issue is a closure too. A `total` other than the count of `refs` means the set was not
  read whole, so stop and report it rather than clearing the promotion. The `closingIssuesReferences`
  field `gh pr view` reads prints no total, so a short list from it reads as a whole one. GitHub
  also fills the set over the first moments after the pull request opens or its body changes. So a
  read then can come back short with a `total` that matches it, missing an intended closure or an
  unintended one. So after an open or a body change, read again 30 seconds apart until two reads in a
  row agree, at most five more times. Compare the set they agree on. Reads still disagreeing
  then are reported rather than cleared. Then scan the range's commit messages, since a keyword there closes
  its issue at the promotion merge too:
  `log="$(git log --format=%B origin/main..origin/develop)" && printf '%s\n' "$log" | grep -n -i -E '\b(close[sd]?|fix(e[sd])?|resolve[sd]?):?[[:space:]]+[[:alnum:]_./:-]*(#|/issues/)[0-9]'`,
  run after `git fetch origin`. Each line it prints is a closure the promotion merge makes
  whatever its body says. Name any unintended one in the promotion PR's ready report. An exit
  status of 1 means no closure. Any other failure means the range was never scanned, so stop and
  report it rather than clearing the promotion.
- **Neither ruleset requires branches to be up to date before merging.** The reasons differ on
  each branch (a graph-based check that would fail every release on `main`, a check that stalls
  bot auto-merge on `develop`). Detail: `references/branch-protection-and-promotion.md`.
- **Configuring branch protection: import the committed ruleset payloads, don't hand-build them.**
  Exactly two rulesets, named `develop` and `main`. Full procedure, including the operational
  `develop` payload and the brownfield-repo signing caveat:
  `references/branch-protection-and-promotion.md`.
- **Dependabot and codegen target both `main` and `develop` in parallel.** Each branch absorbs
  its own bot PRs independently so neither falls behind. The merge-bot dispatches the merge
  form (`--squash`/`--merge`) that matches each PR's base ruleset. Codegen output must be
  deterministic from its inputs alone, never per-run state, or the two branches' legs conflict on
  every promotion. Full mechanics: `references/branch-protection-and-promotion.md`.
- **App-token workflows authenticate with Client ID, not the deprecated App ID.** Use
  `client-id: ${{ secrets.CODEGEN_APP_CLIENT_ID }}` at any new App-token call site.

## Publishing (release model)

- **PRs build fast and publish nothing.** A PR only
  smoke-tests (unit tests plus a reduced build of the changed targets), it never pushes anything.
  `publish-release.yml` is the sole publisher, and each run builds a **single trigger branch**
  (`main` a release, `develop` a prerelease).
- **A human merge never auto-publishes.** Publishing fires on a **`workflow_dispatch`** of
  `main`/`develop` (a human-initiated release) under every publishing model. What else publishes
  is the model the registry `releaseTrigger` declares, and `WORKFLOW.md` "Release Model" tables
  every model with how to choose one. `dispatch-only` publishes on nothing else, and a source-only repo
  declaring no build-target type takes it. `scheduled` also publishes on a weekly `main` schedule. `scheduled-upstream-pin` adds a
  bot push of the upstream pin file. `bot-push` publishes on a **bot push to `main` that touches a
  shipped input** instead of a schedule. A push is gated on `github.actor`, so a human
  merge/promotion skips it.
- **The changes-detection job is a required check that must succeed, not just not fail.** A
  paths-filter error must never let a target-changing PR merge with its smoke build silently
  skipped. A skipped smoke job (no matching change) passes, `failure`/`cancelled` blocks.
- **Versioning is semantic and maintainer-controlled.** `version.json`'s `major.minor` is the
  version floor. The maintainer edits it for functional changes only, in the PR that introduces
  the work, never on a fixed cadence or mechanically after a release. The hub's `spec/audit.py`
  check `version.floor-agent` reports each floor move made in a commit carrying an agent
  `Co-authored-by` trailer or "Generated with" line. A registry `driftNote` naming that check clears a move once the
  maintainer confirms it, by naming its commit SHA as a code span. The change moving the floor
  also adds the `HISTORY.md` entry naming the new `major.minor` line, so no version ships
  undocumented. That holds for a PR and for an operational repo's direct commit alike. NBGV appends the git height automatically
  on every commit. So a release always gets a fresh build version with **no post-release bump**
  and no develop-ahead requirement.
- **Docs reference the 2-digit `major.minor` line, never a 3-digit build.** `README.md`,
  `HISTORY.md`, and release notes name the version as `Version 1.0` (the floor), never the concrete
  build height. That height is both wrong (the real height differs) and a maintenance trap.
  "Correcting" `1.0` to `1.0.0` is a defect.
- **A no-op publish (unchanged NBGV `SemVer2`) on a schedule or push trigger re-pushes nothing to
  any target keyed on the version string.** Docker is the exception: it always re-pushes to pick up
  upstream base-image refreshes. Full guarantee and the `version.json` `pathFilters` boundary:
  `references/release-publish-mechanics.md`.
- **A package push can fail after the release is already cut**, since it runs after the release
  task and no gate covers it. A full re-run is always available inside its bounded
  window and is the only route once the branch tip has moved:
  `references/release-publish-mechanics.md`.
- **Adding, dropping, or wiring a release target** is covered in
  `references/release-publish-mechanics.md`: which leaf task, which artifact-naming contract,
  which seam a given output belongs to. Tracking an upstream release from a wrapper repo is
  covered there too. Seams are a GitHub
  Release asset, a package-registry push, an image-registry push, a filesystem deploy, or a
  source-only repo with no build layer at all.
  See also `WORKFLOW.md` for the full CI/CD contract this section's rules are load-bearing
  excerpts of.

## Operational repositories (the complete delta)

Everything above is the `release` model. An `operational` repo (registry `workflowModel:
operational`) tracks a live service's running state rather than shipping versioned units of
delivery. It differs from the `release` model in exactly these ways, and everything not listed here
stays the same:

- **Commit configuration directly to `develop`.** There is no feature branch requirement, the
  maintainer commits straight to `develop`, and only *occasionally* opens a `develop -> main` PR to
  bless a known-good snapshot. The `develop` ruleset drops the PR and status-check gate, so direct
  signed pushes are allowed (force-push, deletion, and unsigned commits are still blocked). CI
  runs on the push as **advisory** feedback that never rejects a commit.
- **The commit is made in place, by the maintainer and an agent alike.** It lands in the live
  checkout the running service reads, on `develop`, so the maintainer sees it where he edits. An
  agent may take a worktree or a pull request into `develop` instead, and neither is required.
  The host write guard allows the in-place commit only once the repository's
  `.github/agent-policy.json` on `main` lists `develop` in its `guard` section. The maintainer's
  merge to `main` therefore grants the exemption, and until then the guard denies it.
- **A change reaching `develop` names the issues it fixes in one line**, such as
  `Closes on promotion: #N, #M`. A direct push writes the line in its commit message. A pull
  request into `develop` writes it in its body. The promotion reads a merged pull request's line
  from its body, never from its commits. The words `on promotion:` keep GitHub from reading the line as a closing keyword. The promotion
  PR carrying the change puts a closing keyword in its own body for each issue the line names, per the
  closing-keyword bullet above. Its body takes no closing keyword for a change without the line.
- **A PR into `develop` stays available, and CI runs on it, reported but not required.** Dropping
  the requirement permits the direct push. It does not withdraw the pull request, so a change worth
  reviewing takes one and both paths into `develop` are legitimate.
- **Take the pull request whenever the change is not one a reader takes in at a glance and
  reverts cleanly.** What decides it is the shape of the change, not a line count. Restructuring
  rather than adjusting a value is the pull request case. So is touching several files at once. So
  is introducing a device, an integration, or an automation that did not exist before. So is
  anything whose failure shows up on the live service rather than in a lint run. So is a change the
  author cannot state in one sentence. This stays a judgment call by design because a
  `pull_request` rule added to the operational `develop` ruleset would gate the direct push too.
  That would withdraw the allowance the model exists to give.
- **The `main` promotion gate is unchanged.** The shared `main` ruleset still **enforces** the
  required `Check pull request workflow status job` on the `develop -> main` PR. For an operational
  repo that check is lint/validation, with unit tests only for a .NET test project or a Python suite
  the validator runs. A test in the repo's own `.github/actions/validate/action.yml` hook counts too.
  The check is editorconfig/EOL plus a domain linter
  such as a Home Assistant or ESPHome config validation. So `develop` stays the live surface
  and a broken config can never reach `main`.
- **Release only by manual dispatch.** Operational repos carry `releaseTrigger: dispatch-only` and
  run no codegen or auto-publish bots. They publish **only** on a manual `workflow_dispatch` (the
  same source-only release the publisher already supports: tag, source zip, README, LICENSE,
  NBGV-versioned), never automatically. The `develop -> main` promotion just blesses a known-good
  snapshot, a release is a separate, deliberate dispatch.
- **Fleet sync still applies.** Dependabot's dual-target sync and the App-signed merge-bot run on
  **every** tier, operational included. So both branches stay in sync and a promotion stays a
  clean forward merge.
- **Line-ending policy differs too**, following the consuming app's native platform rather than the
  fleet LF default, per the registry `lineEndings` field. That rule belongs to
  `comment-and-doc-style`, not repeated here.
