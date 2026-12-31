---
name: merge-and-release
description: >-
  Merges a ready develop -> main promotion PR in a ptr727/ProjectTemplate fleet repo and, when
  asked, dispatches the release, in this hub refreshing this machine's installed Skills and its
  host-safety kit as part of that release step. Use this whenever asked to merge main, ship or cut a release, or finish a
  promotion whose PR is green and fully resolved. When the request does not say how far ("merge
  main", "ship it"), ask once whether to merge only or merge and release. Triggers even when the
  phrasing is as short as "merge main and release", because that already states the scope and is
  itself the explicit, current go-ahead, though never a substitute for the pr-review-conduct Merge
  Gate: a promotion PR not green and fully resolved is reported, not merged. Where a merge or
  dispatch is performed this skill wins over `branching-and-release-model`, which supplies the
  policy, and a `backlog-burndown` away-mode run invoked with scope main or release is the one
  standing go-ahead it accepts in place of asking.
---

# Merge and Release

## Why This Exists

Once drive-pr (or a maintainer by hand) leaves a promotion PR ready, the same steps follow every
time. The steps are to merge it, and usually dispatch the release it unblocks. In this hub a promotion can
also change `.agents/skills` content this very session depends on, and the host-safety kit under
`host-setup/agent-safety/`. So the release step always carries a Skills refresh and a kit install
with it there, never a separate branch to ask about. This is because an ambiguous "merge and
release" on the hub must not leave the maintainer unsure whether either got refreshed. One
skill covers all of it, scoped down by what the maintainer actually asks for.

## How Far to Go

- Read the invocation for an explicit scope first. "Just merge" or "merge only" means stop after
  the merge. "Merge and release", "ship it", or "cut a release" means also dispatch, and in this
  hub also refresh Skills and the host-safety kit as part of that same step. Act on either
  without asking.
- When the request names no scope ("merge main"), ask once, before merging: merge only, or merge
  and release. Recommend "merge and release" as the default on a release-model repo, a promotion
  merged without its release is the more common regret there. Recommend "merge only" as the
  default on an operational repo (registry `workflowModel: operational`). There a release is a
  separate, deliberate dispatch rather than an automatic follow-on to a promotion, per
  branching-and-release-model's "Operational repositories" delta.
- Detect the hub automatically, `git remote get-url origin` or `gh repo view --json
  nameWithOwner` naming `ptr727/ProjectTemplate`. There the release scope silently includes the
  Skills refresh and the kit install. A downstream repo never sees either, since it has no
  `.agents/skills` or `host-setup/agent-safety/` of its own.

## What Invoking This Skill Authorizes

- Naming this skill, and answering its how-far question, is the maintainer's explicit, current
  go-ahead. That go-ahead is to merge the promotion PR and to perform the scope chosen, for the one
  repo and PR in front of the agent. It is never a standing mode carried to the next PR. In the
  hub, a release scope also covers step 7's Skills refresh and kit install on this machine.
  The go-ahead covers a `decision` hold only where the maintainer was told of it and then gave or
  renewed the go-ahead.
- The one standing grant is a `backlog-burndown` away-mode run the maintainer invoked with scope
  `main` or `release`. That invocation names in advance each promotion that run makes, in that
  session only. A worker handing a promotion here under it asks no how-far question, since the scope
  states it. The Merge Gate is still re-verified per promotion.
- It is never permission to merge a PR that fails the Merge Gate. Re-verify the gate at
  invocation time, a check from earlier in the session can be stale.

## The Procedure

1. Identify the open develop -> main promotion PR for this repo, stop and report if none is open.
   Where a conflicted-promotion cut is open beside the pull request it superseded, the cut is the one to merge.
   First finish its steps through the one closing the superseded pull request, as `branching-and-release-model`'s
   `references/branch-protection-and-promotion.md` states them.
2. Record the promotion's live head, `gh pr view "<number>" --repo owner/repo --json headRefOid
   --jq .headRefOid`. Then, from a hub checkout, `scripts/` is not carried into downstream repos,
   run `uv run --no-project --script scripts/pr_review.py status "<number>" --repo owner/repo` on it and confirm the
   pr-review-conduct Merge Gate. Spell every `scripts/pr_review.py` call this skill prints as
   `pr-review-conduct` "Expected review loop" says. Where the gate is not met, stop and report exactly what is missing rather than
   merging on a partial gate. A digest carrying `state=MERGED` is a promotion merged since step 1 found it
   open, whose `merge=UNKNOWN` never clears, so stop re-reading it. Confirm its `merge_commit=` per
   step 4, run the approved-head comparison below against its `head=`, and report both. Dispatch
   nothing on the chosen scope alone, since whoever merged it may have released it already. Where
   a release scope was chosen, look, then ask. Confirm the publisher exists as step 5 does. Read it
   at `<merge-sha>` below rather than at a tip step 4 confirmed, since `main` may have moved past
   the merge. Where it is absent report the missing publisher. Otherwise read the publisher's
   runs on the merge commit, `gh run list --repo owner/repo --workflow publish-release.yml --commit
   "<merge-sha>" --json databaseId,event,headBranch,status,conclusion,createdAt`. `<merge-sha>` is
   the full 40-character SHA, `gh pr view "<number>" --repo owner/repo --json mergeCommit --jq
   .mergeCommit.oid`, since the digest's 8-character `merge_commit=` matches no run. Report whether
   a release started, naming each run with its event, status, and conclusion. A read that fails is
   reported with its output, never taken as no release started. A run found there, whether
   running, finished, or failed, is reported and never re-dispatched from here. Where none
   started, ask the maintainer whether to dispatch, and name `main`'s current tip where it has
   moved past the merge commit. The release scope does not answer that question, since it was
   chosen for a merge this session would make. Under an away-mode grant, which cannot ask, dispatch
   nothing. File the question as a `decision` issue in this repository instead, naming the
   promotion's number and full merge SHA. An open `decision` issue is what an away run's final
   report carries to him. Acting on its answer is his, since no step here starts from an
   issue. Attended, on his yes, run steps 5 and 6, with step 6 matching against `main`'s tip read immediately before the dispatch. On
   anything else, dispatch nothing. Either way the merge has landed, so go on to step 7 where a
   release scope was chosen, and then step 8. A digest carrying
   `state=CLOSED` is a stop to report. A digest reading `coverage=none` is not a partial gate where the promotion meets the
   one case that skill's `references/coverage.md` states. Check that case again on every re-run below, for
   the head step 3 merges. That file says where its evidence goes, attended and under an away-mode grant.
   Where the gate is met, let a review still to come register, since no code holds back the merge
   step 3 makes. Run `timeout 1800 gh pr checks "<number>" --repo owner/repo --watch`, in a
   background process. Once it returns, wait 90 seconds, the registration grace of Merge Gate item 2,
   and run it once more. On a host with no GNU `timeout`, bound the watch as step 6 does. Judge the
   result by a read rather than by how the watch exited. Run
   `gh pr checks "<number>" --repo owner/repo --json name,bucket --jq '.[] | select(.bucket == "pending") | .name'`.
   It has to exit `0`. Stop and report where it does not, or where it names a check. A CodeRabbit or
   Qodo check left pending by a rate limit is the exception, since it holds nothing per
   `pr-review-conduct`'s `references/coverage.md` "Advisory Reviewers". Then run `status` again, and
   go on only where the gate is still met.
   Confirm the digest's `head=` is a prefix of the recorded SHA. Where it is not, run this step again
   from its start, that wait included.
   That way the SHA step 3 merges is the one the gate verified. Take the head
   the maintainer last approved, the one drive-pr's ready report named where he approved none later.
   Where it is not a prefix of the recorded one, stop and re-ask with the commits added,
   `gh api "repos/owner/repo/compare/<approved>...<recorded>" --jq '.commits[] | .sha[:8] + " " +
   (.commit.message | split("\n")[0])'`. A yes to this re-ask or step 3's approves the recorded head,
   and this step starts again. The reason to ask is that a feature PR squashed into `develop`
   after that approval moves the head onto content the maintainer never saw. Under an away-mode
   standing grant this comparison is skipped, even where the worker holds a ready report. Content
   another session merged meanwhile rides along, as `backlog-burndown` "Away Mode" accepts.
   Where there is no such head, a promotion made ready by hand, the go-ahead covers the head
   this step recorded.
   Whichever case set it, run the closing-set check `branching-and-release-model` states in its
   negated-keyword bullet on the head step 3 merges. This step runs from a hub checkout, so read
   the range's commit messages from the target rather than with a local `git log`:
   `gh api --paginate "repos/owner/repo/compare/main...<sha>" --jq '.commits[].commit.message' > "<file>"`.
   Run that read on its own and stop the merge on a non-zero exit, since a failed read is not a
   range with no closure. Then run that bullet's `grep` over `<file>`. Stop and report any closure
   it prints that the promotion body does not state, rather than merging.
   `status` checks the other direction itself, an issue the range's `Closes on promotion:` lines
   name that the body leaves out. The gate is not met while it prints
   `status=CLOSING_KEYWORDS_MISSING` or `status=CLOSING_SET_UNREAD`, whatever its exit.
3. Read the promotion's `decision` holds right before the merge, so one filed during step 2's waits
   is seen. From a hub checkout, list every open promotion, a cut included, with
   `uv run --no-project --script scripts/pr_review.py merge "<number>" --repo owner/repo --open-promotions`,
   a read that never merges. Where it lists a pull request the cut superseded, go back to step 1.
   Read the comments of each one listed with the command `session-handoff` "Resuming" gives.
   "Promoting" in `backlog-burndown`'s `references/away-mode.md` states when a `decision` issue named
   there holds the promotion. A read that fails stops the merge and is reported, never taken as no
   hold. Under an away-mode grant, "Promoting" also says what a hold does. Attended, where the
   go-ahead does not cover a hold, per "What Invoking This Skill Authorizes", stop. Name each such
   hold and the recorded head, and re-ask.
   Where none of that stops the merge, run
   `gh pr merge "<number>" --merge --match-head-commit "<sha>" --repo owner/repo`, where `<sha>` is
   the head step 2 recorded. The server then
   refuses the merge if the head moved past that SHA. Never `--delete-branch`, the promotion
   PR's head is `develop`.
4. Confirm the merge landed, `mergedAt` set, `main`'s tip matching the merge commit.
5. When the chosen scope includes a release, confirm the publisher exists on `main`'s tip from
   step 4. Every fleet repository releases, so its `releaseTrigger` selects no case here. Read
   `gh api "repos/owner/repo/contents/.github/workflows/publish-release.yml?ref=<main-sha>" --jq
   .path`, `<main-sha>` being the full SHA step 4 confirmed. An answer naming the path means the
   publisher exists. An HTTP 404 means it is absent. That repository owes a publisher the audit
   reports as drift, so report it, and dispatch and run-correlation (step 6) do not apply. Any
   other failure is reported with its output, never read as either answer. Where it exists, dispatch
   explicitly, `gh workflow run publish-release.yml --ref main --repo owner/repo`, or `--ref
   develop` only when the maintainer explicitly asked for a prerelease dispatch instead.
6. Correlate the specific run this dispatch produced rather than assuming the newest one is it.
   `gh run list --repo owner/repo --workflow publish-release.yml --branch main --event
   workflow_dispatch --json databaseId,createdAt,headSha` (or `--branch develop` for a prerelease
   dispatch). Match it by `headSha` against the dispatched ref's tip (`main`'s tip confirmed in
   step 4, or `develop`'s current tip for a prerelease). Also match it by `createdAt` against the
   dispatch time. `gh run list` can momentarily omit a just-created run, so a single query reporting zero
   candidates is not yet "never started". Poll the list itself, within a bounded interval, until
   exactly one candidate matches. A concurrent run of a different event on the same branch must
   never be mistaken for this one. More than one candidate is as inconclusive as zero. A run whose
   `headSha` does not match the expected tip at all (rather than simply being absent) means the
   dispatched ref moved. That move happened between step 4's confirmation and the dispatch itself.
   Report that distinctly, the ref changed mid-dispatch, rather than folding it into an ordinary absent-run
   timeout. Report and stop rather than guessing once the interval elapses with zero or more than
   one candidate still matching. Only once exactly one candidate is confirmed, poll that one run
   id to completion in one further bounded background wait with an explicit, finite timeout.
   The timeout is 4500 seconds (75 minutes) unless the maintainer states a different bound for this
   specific release. That covers a slow check using the whole 45 minutes the hub's Windows suite may
   take, and the release jobs after it. Use `timeout 4500 gh run watch "<run-id>" --repo owner/repo
   --exit-status` on a host with GNU `timeout`, with the maintainer's bound in place of 4500 where they
   state one. On a host without it (macOS without coreutils, native Windows), use the equivalent bounded-wait mechanism
   enforcing the same bound. Never pipe `gh run watch` into another command unless the shell running it sets
   `pipefail`. That is because without it a pipeline reports its last stage's exit status and
   `gh run watch ... | tail` reports whether `tail` succeeded rather than whether the run
   did. Read the watch's own exit status, or read the conclusion back with
   `gh run view "<run-id>" --repo owner/repo --json status,conclusion`.
   Report a timeout separately from a completed run's own conclusion, the tag or
   version it produced. A run that fails, times out, or never starts is reported, never silently
   retried.
7. In the hub, when the chosen scope includes a release, refresh this machine's Codex and opencode
   copy from the promoted `main`. Do it in a detached worktree of its own, never by switching an existing
   checkout to `main`. The reason is that the checkout Claude Code loads in place would move with it. Run `git fetch origin main`, then `git worktree add --detach
   "<worktree>" origin/main` at a new path in the fleet worktree layout. From that worktree run
   `python3 scripts/skills_install.py --snapshot-only`, then `python3 scripts/skills_install.py
   --report`, and confirm its snapshot reads current. A fresh worktree holds nothing uncommitted
   or ignored under `.agents/skills/` or `.claude-plugin/`, the paths the installer reads, so
   the copy holds exactly the promoted commit. `--snapshot-only` leaves the Claude Code
   registration untouched, and that channel needs no refresh here. It loads the registered
   directory in place, the one `--report` names under `live`, and serves whatever it holds at
   read time. So where that is the primary checkout on `develop`, Claude Code sessions on this
   machine load `develop`. Where `live.vcs` reads `archive`, that directory is the tree the hub's
   `host-setup/bootstrap.sh` or `bootstrap.ps1` keeps rather than a checkout. There it holds what
   that bootstrap fetched, the commit `live.commit` names where it is not null. It holds that until
   `bootstrap.sh --skills` or `bootstrap.ps1 -Skills` runs again, which this step does not do.
   From the same worktree, also run `python3 host-setup/agent-safety/claude/install.py --report`.
   The host-safety kit, its rendered `CLAUDE.md` included, is refreshed only by its own installer.
   So where that report reads anything other than CURRENT, first rule out a rollback. The report
   judges payload digests alone, so a kit newer than `main` also reads stale. Read the commit its
   `This machine:` line names after `hub`. Install only where that commit carries no `-dirty`
   suffix and `git merge-base --is-ancestor "<commit>" origin/main` exits 0, or where the report
   reads NOT INSTALLED. Any other result, a kit installed from `develop` or from a dirty tree
   among them, is reported to the maintainer rather than installed over. Where the install is
   owed, run `python3 host-setup/agent-safety/claude/install.py` with no arguments from the same
   worktree, which installs the promoted kit. The installer is idempotent, and it backs up a `CLAUDE.md` edited by
   hand before rewriting it. Then run `--report` again and confirm it reads CURRENT. A failed
   install, or a second report still not CURRENT, is reported to the maintainer with its actual
   output, never retried. Where this seat may not run the installer, a permission denial among
   the causes, report that to the maintainer rather than working around it. This step only runs
   the installer, and never edits the kit's files or this machine's settings by hand. Where the
   install ran, also report that sessions on this machine need a restart to load the new hooks
   and `CLAUDE.md`. Run the rules refresh only where the kit read CURRENT in this step, or was
   installed here and then read CURRENT. From the same worktree, run
   `python3 host-setup/agent-safety/global_rules.py --report`, the writer of the Codex and opencode
   global rules. Where the kit was left alone, its commit not an ancestor of `main` or carrying
   `-dirty`, leave the rules alone too. They come from the same tree. Report both to the
   maintainer together. Where the rules are not current, run `python3 host-setup/agent-safety/global_rules.py`, then
   `--report` again. A SHADOWED Codex is reported to the maintainer and not fixed, since the override
   is theirs. An EDITED file is rewritten after its backup, and that is reported. A failure is reported
   with its output, never retried. Then, whatever any report said, leave the worktree and remove
   it, per the leave-first bullet in `repo-worktree` "Listing and Cleanup". A shell that moved in
   with `cd` changes to the hub checkout this skill runs from, in a call of its own. Then run
   `git -C "<checkout>" worktree remove "<worktree>"`, `<checkout>` being that hub checkout.
   Spell `<worktree>` out from the filesystem root, as `git worktree list` prints it. A
   seat that cannot leave hands the removal off as that bullet says. Removing it leaves the skills
   snapshot, the installed kit, and their stamps unchanged. A result that does not read current
   is reported to the maintainer. The skills `--report` exits on the snapshot alone. This step runs whether step 5
   or 6 dispatched, skipped, or failed a release. That is because it is gated only on the chosen scope,
   never on the release outcome. This refreshes only the machine running
   this session, per skill-lifecycle, every other machine still refreshes on its own next run or
   `docs/host-setup.md` "Fleet Skills Install" cadence.
8. Run cleanup regardless of how steps 5 through 7 ended. No release configured, a dispatch
   failure, an ambiguous run match, a timeout, a failed run, or a hub refresh all still reach
   this step. So does step 2 finding the promotion already merged. The merge already landed
   by then, in step 3 or before step 2 read it. Before each removal below, leave the tree it
   removes, or hand that removal off, per the leave-first bullet in `repo-worktree` "Listing and
   Cleanup". Every part below is required:
   - A `develop`-headed promotion PR's own worktree, where one exists: fetch and prune, remove the worktree, then bring the base
     clone to current `develop`. To do so, check `develop` out first only where it sits on another
     branch, and fast-forward it with `git merge --ff-only origin/develop`. Where the
     worktree's removal was handed off, `develop` stays checked out there, so the base clone
     cannot take it. Leave the base clone on its branch. Report that whoever received the handed-off removal returns it to `develop` after removing the tree. Where that checkout
     is needed, removing first, not after, matters. The reason is that the base clone cannot check out `develop`
     while the promotion worktree still has it checked out. That is because one branch checked out
     in two worktrees at once is refused outright. Never delete `develop`: it is the promotion PR's
     own head. The repo's auto-delete-head-branches setting is kept off fleet-wide for exactly
     this reason, so nothing does this automatically.
   - A conflicted promotion's own branch, where one exists. That promotion's head is a branch cut
     from `main` that merges `develop` rather than `develop` itself. Run the `cleanup <number>` command the next bullet names on the promotion PR. It removes that branch's worktree, its local
     branch, and its remote branch.
   - A defensive sweep for anything drive-pr's own cleanup should already have removed but might
     not have. The causes include an interrupted loop, a fix landed by hand outside that skill, or
     a maintainer merge in the GitHub UI. `git worktree list` for any worktree still registered under this
     task's feature branches, `git branch -vv` for any local feature branch, `git ls-remote
     --heads origin` for any matching remote feature branch. For each such branch, read the one
     merged pull request into `develop` it headed. Fail loud on any count other than one rather
     than reading an empty answer as safe: `gh pr list --head "<branch>" --base develop --state
     merged --repo owner/repo --json number --jq 'if length == 1 then .[0].number else
     error("expected exactly one merged PR for this head, got \(length)") end'`. Then run
     `uv run --no-project --script scripts/pr_review.py cleanup "<number>" --repo owner/repo --checkout ~/repos/"<Repo>"`
     from a hub checkout outside the worktree it removes, after leaving it, as this step's
     opening says. `~/repos/<Repo>` is the repository's
     primary clone. That path is the convention layout, and a machine not yet migrated passes its actual primary clone instead. See `repo-worktree` "Listing and Cleanup". The `cleanup` command re-reads that pull request and
     repeats the merged, base, head-repository, and tip checks in code. It refuses a permanent or
     protected branch, deletes the remote branch, and confirms it by reading the ref back. It treats
     a remote branch already gone as done, so a prior interrupted attempt finishes rather than
     stops. It then removes the worktree and local branch. Its local refusals, a dirty worktree
     among them, are decided before the remote delete. `repo-worktree` "Listing and Cleanup"
     says what a refusal after it and a `base=kept` line each leave to do. Exit `0` is done, and
     any other exit stops and reports. `1` is a refusal, and `2` is an unanswered read or an unconfirmed
     delete. `64` is a target under an owner other than the hub checkout's own `origin`, or an
     unreadable `origin`. A registry refusal is a `1`.
     `cleanup` also refuses while another open pull request in the repository has the branch as its head or base, naming each.
     Where this seat cannot run `cleanup`, it reports the cleanup instead of running its steps by hand. That report goes to whoever dispatched this seat, or to the maintainer where nothing dispatched it. It names the pull request number and `--repo`.
     No direct `git push origin --delete`, ref API delete, `git worktree remove`, or `git branch -D` runs on a feature branch from this skill. That is because `cleanup` is the one place holding the checks.
     Never apply this sweep to `develop` or `main`
     themselves, only to feature branches a drive-pr loop created.
   - What no single pull request names: run
     `uv run --no-project --script scripts/pr_review.py cleanup --sweep --repo owner/repo --checkout ~/repos/"<Repo>"`
     and report what it lists. In that command `~/repos/<Repo>` is the convention layout, and a machine not yet migrated passes its actual primary clone instead. The sweep writes nothing but a fetch, and `--apply` runs only on the
     maintainer's go-ahead, since the report reaches other sessions' finished work too.

## Mechanics Live Elsewhere

- The Merge Gate itself: pr-review-conduct.
- Never delete develop, no-op republish, the operational repos' dispatch-only model:
  branching-and-release-model.
- What the dispatch actually builds and publishes: workflow-ci-contract.
- Skills install and report semantics: skill-lifecycle.
- Cleanup mechanics: repo-worktree.

## Stop and Report, Never Guess

- A merge conflict, a newly failing check, or a gate item that regressed since drive-pr finished
  are each a stop. Report the exact state, never force or retry blindly.
- A merge refused by `--match-head-commit` means the head moved past the SHA it was given.
  Attended, stop and report the commits added, named as step 2 names them, and never retry with
  the new SHA on the old go-ahead. Under an away-mode grant, re-run step 2 on the new head instead.
- `gh pr merge` or `gh workflow run` failing is reported with its actual output, never
  suppressed, never assumed harmless on the agent's side alone.
