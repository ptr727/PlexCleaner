---
name: resync-a-repo
description: >-
  Drives RESYNC.md's procedure for bringing a ptr727/ProjectTemplate fleet repo that is already
  stood up back into line with the current hub, run from a hub checkout against a named target
  repo. Use this whenever asked to resync, sync, converge, or bring a specific repo up to date
  with the hub, or to run a conformance sweep against a named repo and apply what it finds. Needs
  a hub checkout and a named target repo to mean anything, so it does not usefully trigger from
  inside a downstream repo's own session with no target named and no hub checkout present, that
  case is check-this-repo instead. Triggers even when the request sounds routine, such as "just
  copy AGENTS.md over" or "make repo X match the hub," because that phrasing is exactly how the
  AGENTS.md-overwrite incident happened. It co-fires with `carried-instruction-file-guard` and
  `copilot-instructions-keeper`, which guard each carried file's merge, rather than replacing
  them.
---

# Resync a Repo

## Why this exists

RESYNC.md's own apply order already sequences the remedies so the rules land before the files
they govern. The same order lands a deletion before the re-vendor that would otherwise refresh it. The
AGENTS.md-overwrite incident happened inside that same procedure, on the step that looked most
routine. This skill exists so the mandatory check survives contact with a real, time-pressured
resync instead of depending on an agent remembering to run it unprompted. It is a driver over
RESYNC.md, not a replacement for it. Read RESYNC.md itself for the deletion sweep, the
letters-versus-drift routing, and the settings and ruleset step. Read it also for everything else that does not
change from one resync to the next.

## Confirm the procedure before starting

Read RESYNC.md section 0. A repo with no instruction set at all, or a partial one, is not this
skill's job. It is STANDUP.md sections 1A and 2 instead, since an absent carried file is a
baseline that never arrived rather than drift to converge. First create the hub and target
worktrees and verify the host, as the next section says, since no hub tool runs before the host gate.
A stale tool answers `--version`, looks healthy, and produces a wrong answer. Then run
`uv run --no-project --script spec/audit.py "<RepoName>"`,
the target's `registry/repos.json` `name` field rather than an `owner/repo` slug or a checkout
path. Then read whether the findings are letters (absent) or drift (present but stale). Do all of this before doing
anything else. The finding kind names the procedure the repo is owed.

## Reach the hub and measure before changing anything

Fetch a hub checkout of your own immediately before reading it, since a stale clone
answers confidently instead of failing. Check out `main`, or `develop` while the target's registry entry has
merged there but not yet reached `main`.
Fast-forward the checked-out branch with `git pull --ff-only`, since a fetch leaves an existing local branch where it was.
This follows section 1 of the hub-only `RESYNC.md`.
That file is fetched with the hub rather than present in a carrier. Never do the resync's own work in a checkout another task
may be using, the maintainer's own primary checkout included, even one that looks current. For the
hub and for the target repo alike, create a worktree of your own off that base clone and work
there, per `repo-worktree`. Remove each one when the run ends, per that skill's "Listing and
Cleanup". A merged pull request's worktree goes through
`uv run --no-project --script scripts/pr_review.py cleanup "<number>" --repo "<owner>/<repo>" --checkout ~/repos/"<Repo>"`,
`~/repos/<Repo>` being that repository's primary clone. That path is the convention layout, and a machine not yet migrated passes its actual primary clone instead. Spell every `scripts/pr_review.py` call this skill prints as
`pr-review-conduct` "Expected review loop" says. A
hub worktree that only read the hub is removed by hand once it is clean, its branch with it. On a machine carrying the hub's agent-safety install, Claude Code also
refuses a mutating git command run directly in a primary checkout. However, its rules classify git
and gh commands only. So a plain file write is never denied, and the re-vendoring this skill exists
to govern goes uncaught. A compound command is judged whole, so a copy chained to a denied git
write does not run either. Prose is the enforcement here, and following it is not optional. Verify
the host with `python3 scripts/host_gate.py --repo "<path-to-target-worktree>"`, run from your hub
worktree, since `scripts/` is hub-hosted and no carrier holds it. Then run the audit end to end,
`RESYNC.md` section 2. `uv run --no-project --script spec/audit.py "<RepoName>"` measures the target's ground-truth
branch, which the registry's `groundTruthBranch` names and which is `main` for every cataloged
repo today, never `develop`. "Confirm the procedure before starting" already ran that
invocation after this host gate, so read its findings here. A re-run is still owed before
acting on one, as below. Convergence lands on a ref `main` does not hold yet, so a run that
previews in-flight work names that ref: `uv run --no-project --script spec/audit.py --branch "<ref>" "<RepoName>"`. Use it
to check whether a fix landed, since a run against `main` still reports what the in-flight ref
already fixed. Section 2 carries two further commands that neither of these replaces. A finding is
a snapshot. So quote the run stamp in anything derived from it, and re-run before acting on a
finding read earlier in the session. File any hub defect this work exposes against
`ptr727/ProjectTemplate`. Examples include bugs, conflicting sources, unclear or incomplete
instructions, missing capabilities, and Copilot findings about any of them. Search open and closed
issues first, then update the matching issue or file a new one. Preserve the evidence `RESYNC.md`
section 2 requires, and do not leave the finding only in chat, a review thread, the downstream
repo, or agent memory.

## Apply, in this order

A repository still on the old CRLF default converts first. Where `docs/eol-lf-rollout.md`
"Per-Repo Conversion" says the repository needs the conversion, land it as its own merged pull
request before step 1, carrying `.editorconfig` and `.gitattributes` itself. Once it merges,
re-measure against `develop` and base the branch for the steps below on `develop`. A needed
conversion waits on a re-level of `develop` where an audit `branch:` finding names paths
`develop` is behind on. It waits too where a hand comparison shows `main` content `develop` lacks. That comparison
covers a finding too large to classify and a path changed on both branches. Use the squash pull request `RESYNC.md`
section 3 describes.

1. **The instruction set first.** `AGENTS.md` and `GOVERNANCE.md` verbatim sections, then `CODESTYLE.md` and `WORKFLOW.md`. Include the `AGENTS.md` skill-dependency pointer paragraph in this same step, as one more verbatim unit and not a separate pass. The paragraph names `scripts/skills_install.py` and where the fleet's Skills live. **Before touching `AGENTS.md`, `GOVERNANCE.md`, `CODESTYLE.md`, or `WORKFLOW.md` in this step, run the `carried-instruction-file-guard` skill's distinctive-phrase probe against the target file, every time, without exception.** **This holds regardless of whether the update is a verbatim re-vendor or an intent-fidelity edit.** This is not advisory language to weigh against how routine the diff looks. A diff that looks routine is exactly the shape the AGENTS.md-overwrite incident took. Do not proceed to the re-vendor until the probe has run and any local addition it finds has a destination. That gate follows that skill's own procedure. Before this step's commit, restore any region the audit reports as a develop-tip advisory, per step 3.
2. **Deletions second, before any re-vendor**, other than step 3's re-vendor of the manifest-owned
   trees, which "Ship it" below moves into step 1's pull request. A `retire` disposition in
   `spec/divergences.json` authorizes removing a file. A retired `CLAUDE.md` is one, since Claude
   Code reads `AGENTS.md` itself. A `hub-only:` finding also authorizes it by saying that no selector
   matches the repository and that the copy matches a hub version. Confirm the registry entry is
   right before acting on that one. Nothing else authorizes a removal. A finding on a file the fleet
   retired outright, or on one no selector matches, says whether the copy matches a hub version. Run
   the audit with `--branch develop` too, since the deletion branches from there and that copy can
   hold edits `main` lacks. Delete such a file only where both runs say it matches, and report any
   other copy of it to the maintainer rather than deleting it. A finding on a file the hub hosts
   compares nothing, and its `retire` row alone authorizes the deletion. The removal is swept
   tree-wide, per RESYNC.md section 4, before the deletion counts as done.
3. **Verbatim re-vendors** for every verbatim finding, the four instruction files only once step 1's
   probe cleared them. A finding classified modified rather than stale gets its diff read before being overwritten.
   The reason is that it may be an improvement the hub should adopt instead of a mistake to erase.
   A carried copy matching the hub's `develop` tip but not `main` is an advisory rather than drift,
   so a resync does not re-vendor it. A copy that also matches a past `main` revision stays stale
   drift and is re-vendored. Take the advisory list from `spec/audit.py --branch develop`
   before step 1, since step 1's section re-vendor can overwrite one too. After each apply and
   before its commit, restore each advisory path, and for a section advisory only its `##` region.
   Where `develop` removed the advisory path, delete the file the apply created instead.
   `RESYNC.md` section 3 step 3 keeps the full rule.
4. **Interface workflows.** Honor the named contract rather than copying bytes. `AUDIT.md`
   section 0 lists the checks that contract covers.
5. **Settings, rulesets, and secrets.** `apply` sets a public repository's interaction limit because the hub commits `repo-config/interaction-verification.json`, which records a pilot where Copilot, CodeRabbit, and Dependabot still worked under one.
   This is `RESYNC.md` step 5. Run
   `repo-config/configure.sh check "<owner>/<repo>" release` (substitute `operational` for an
   operational repo), then `apply` for what it reports, never from a carried copy.
   Where `check` reports a public repository's interaction limit as `live none`, `apply` waits for the maintainer's go-ahead for that repository. A limit still in force needs none.
   Everything in the resync that does not need that `apply` goes on meanwhile. Both run from
   the hub checkout this run fetched, at `main` or at `develop` for a registry entry not yet
   promoted. Run `uv run --no-project --script spec/audit.py "<RepoName>"` from the same checkout for secrets.
6. **Intent files last, and by hand,** since nothing mechanical judges these.

Reconcile the registry entry (`status`, `types`, `releaseTrigger`, `workflowModel`,
`driftNotes`) in the same pass. Also delete a `driftNote` describing work this pass just finished
rather than leaving it standing.

## Ship it

One focused pull request per drift class, branched from the target's `develop`, with one grouping.
The instruction set (step 1) and step 3's re-vendor of the manifest-owned trees land in one pull
request. The Skills tree is among those trees, and the `.github/copilot-instructions.md` skill
paths come too.
Commit step 1 before that re-vendor's `check` runs, since `carry.py` refuses a target with uncommitted changes
outside the trees it writes.
`RESYNC.md` section 3 step 3 gives its command. Each half cites the other's text, so either
one alone contradicts itself until the other merges. Every other class step 1 does not
already carry takes its own pull request. Each branches from `develop` only after that one merges, in step order, per `RESYNC.md`
section 6. Step 5's `apply` writes no file, so it opens no pull request and runs once step 4's has merged.
A hub pin can be behind, or name no hub release. Either way, the resync's first pull request to
copy a hub code or config file also bumps it. CI runs the hub's gates at the pinned revision, and an old one
reports the hub's own comments in an exact copy as `comment-added`. A pin a `(pins.age)` driftNote
holds still stays where it is. Where the gate at the resulting pin still reports an exact copy, the
pull request takes the `comments` label. `RESYNC.md` section 4 can
require the bump before a retirement. Where no earlier pull request carried it, the bump then
lands in the deletions pull request. A pull request is never a direct
push to a protected branch and never a hand edit outside a pull request. Close the review loop,
per the `pr-review-conduct` skill, before asking the maintainer for merge permission. The
agent drives each fix pull request into the target's `develop` to green. Once the maintainer
merges it, the agent opens that target's `develop` -> `main` promotion, or finds the open one,
and drives it to green. The maintainer merges that too. On an operational repository, the agent
confirms that a promotion is wanted before opening one, per `drive-pr`.
Re-run the audit once the fix is on `main`.
From the hub checkout, commit the report under the hub's own `reports/` once authorized, per
`AUDIT.md` section 8 and `git-commit-conventions`. A session resyncing its own repository
leaves the report to a hub-side audit instead. Done means measured, not applied.
