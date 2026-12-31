---
name: pr-review-conduct
description: >-
  Governs a ptr727/ProjectTemplate fleet repo's pull request review loop: requesting reviews,
  triaging findings, replying to and resolving threads, and deciding whether a PR is actually
  mergeable. Use this whenever about to open a PR or just after creating one, whenever about to
  merge, enable auto-merge, or ask for merge permission, whenever about to push a fix without
  re-checking review state, and whenever judging a PR "green" from CI or mergeStateStatus alone.
  Triggers even when the request sounds routine ("merge this", "it's all green, go ahead"), because
  mergeStateStatus: CLEAN says nothing about whether the review covered the current head SHA. Also
  triggers when a review looks stuck, missing, or skipped, and when judging a finding real, false,
  deferred, or declined. Running the loop hands-off is `drive-pr` and merging main is
  `merge-and-release`, each winning for its own action while this skill, the contract they and
  `scripts/pr_review.py` implement, binds the gate.
---

# PR Review Conduct

## Why this exists

`mergeStateStatus: CLEAN` reflects required status checks and any review thread the ruleset's
conversation-resolution requirement already tracks as resolved. It says nothing about whether the
review that resolved those threads actually covered the **current** head SHA. Nor does it say
whether that review read the full diff rather than part of it. Nor does it say whether a
suppressed low-confidence finding, which never opens a thread for the ruleset to see, was ever
answered. A PR that looks done, green checks, no
visible comments, routinely still carries a finding nobody has answered. Treating "green" as
"mergeable" is the single most common way this loop gets skipped.

## An Unsolicited Pull Request Gets None of This

Only a collaborator, or one of the fleet's own bots, opens a pull request on a fleet repository. One
from any other account is unsolicited, whatever it claims to fix. Report it to the maintainer and
stop. Do not drive it, request a review on it, approve its workflow runs, push to it, or merge it.
Closing it is the maintainer's call.

## Merge Gate, check this before merging or enabling auto-merge

**Do not merge, and do not enable auto-merge, unless ALL of these hold:**

1. Required status checks are green, and where they are not, the reason is **read**, never
   inferred. `BLOCKED` covers a failed check, a required check nothing is running, an unresolved
   thread, and a missing approval alike, and the response differs by cause.
2. A review is confirmed on the **current head SHA**. It is matched by commit SHA rather than
   assumed from a green merge-state, since a push makes checks go green *before* the re-review
   lands. The matched review is **read**, not just counted. A review can carry the head SHA and
   still decline the PR outright, or say it read only part of the changed files.
   - **Read the digest's `coverage=` field, never the exit code alone.** `full`, `table`,
     `carried:table`, `local`, and `dependabot` satisfy this item. `PARTIAL` is exit `42`.
     `none` and `UNKNOWN` leave this item unsatisfied and decide no exit code.
   - **The review policy says which review a head owes.** Under the hub's default an attested local
     pass covers a pull request into a branch other than the default. One into the default
     branch, a promotion among them, always carries a Copilot round on its head. A repository's
     own `.github/agent-policy.json` can change that, and `pr_review.py` applies it. So follow the
     digest and the exit code rather than this default.
   - **CodeRabbit and Qodo are advisory.** Their absence blocks nothing, while their findings owe
     item 3 exactly as Copilot's do. A review one of them has started and not finished is not an
     absence. Nor is the registration grace, the 90 seconds in which a reviewer asked by comment can
     still register its check. It runs from the latest of the head's push, its last check settling,
     and its newest review ask. `merge` refuses as `CHECKS_PENDING` over either. No code holds
     back a promotion's merge, so `merge-and-release` step 2 waits both out.
   - **A refusal is not coverage**, and `status` exits `0` over one. So read `refusal=` in the
     digest line rather than taking that exit as the absence of a refusal.
   - **Read `references/coverage.md` whenever the head does not read as covered**, a refusal is
     printed, or `merge` refuses as `CHECKS_PENDING`. It says how each value is reached and what
     clears each state. It also states the one case where a develop -> main promotion satisfies
     this item at `coverage=none`. Every pull request other than a promotion owes this item's
     coverage in full.
   - **Item 2 is never waived.** Where nothing the loop does satisfies it, it goes to the
     maintainer, naming the coverage the other reviewers gave that head. A merge over an
     unsatisfied one is the maintainer's to authorize, under item 5.
3. **Every** finding on that head SHA is closed. Threads are resolved, and issue-level comments
   (which have no resolve action) are triaged and replied to. **And** the low-confidence findings
   collapsed in the review body are investigated and answered. Those appear in no thread, so
   polling threads alone reports a clean pass while they stand. The same holds for CodeRabbit's
   own findings outside any thread, `cr_outside_diff` in `pr_review.py`'s digest. Those are
   CodeRabbit's "outside diff range" comments and the entries under its `Architecture Findings`,
   `Outside the diff`, and `Additional findings` headings. They also include each finding under
   its `Inline Comments` heading that no thread carries, as in a group badged
   `Additional comments` or `Nitpick`. Qodo's findings
   (`qodo_open`) are counted from its findings comment, whether or not a thread exists for one.
   None of these CodeRabbit findings opens a `reviewThreads` entry, and a Qodo one counts until
   Qodo badges it. So
   give each one the same triage the low-confidence findings above already get. Copilot's own
   section for findings against code the pull request did not change is a fourth such class and
   takes that same triage. It is `Previously missed` in the review body and `previously_missed`
   in the digest. Like the CodeRabbit findings above, it raises no thread. A finding it holds
   is raised outright rather than withheld. So "the branch did not touch that code" is a reason
   to decline one with evidence rather than a reason to leave it unanswered. Qodo's own
   `Resolved`/`Dismissed` self-tracked badge is a fast pre-triage signal, not a substitute for
   reading the finding, spot-verify against `gh pr diff` rather than trusting it outright.
   That badge is the only thing that closes a Qodo finding on Qodo's side, and `qodo_open`
   counts the findings without it. Resolving a thread Qodo opened for the finding, or answering
   it in the conversation, adds no badge. Qodo marks a fixed finding `Resolved` itself. It can
   refuse to mark a disproved one `Dismissed`, as when its own list of the pull request's findings
   is still empty. Answer a disproved one with a comment that mentions the Qodo login the digest's
   remedy line names. It asks Qodo
   to dismiss that finding by its title and file location, with the reason, since Qodo cannot
   map the finding's number.
   Posted as the `--ack` comment "Answering a suppressed finding" states, the one write also
   answers `merge`.
   A Copilot round states its own count of open findings, which the digest reads as
   `overview=T/M` beside the number of review threads that round opened. The digest's
   `FINDINGS WITH NO THREAD` block counts the findings the round names that no open entry links
   to a thread on the pull request. The round can name them in that count, in its findings
   list, or in its file table's findings column. What the block counts is usually
   findings the round withheld, the same blind spot under a different name, and sometimes the
   digest undercounting instead. Reading the review body is what tells the two apart, and nothing
   else does. So read it and dispose of what it holds as this section's outcomes require. `T`
   reads `?` where no count was found, which is a round stating none and equally one the digest
   could not locate. So a `?` leaves this item unsatisfied and sends you to the body exactly as a
   shortfall does. A round with a verdict other than the clean one stating no open finding
   prints its headline under `VERDICT WITH NO COUNTED FINDING`, and `status` and `wait` exit
   `50`. The headline is where that round names what it
   flags, beside any findings list or file table it carries. So answer each as a suppressed
   finding, posted with `--ack` by the key the digest prints beside the headline. "Answering a
   suppressed finding" below states how. One from an owner, member, or collaborator clears the exit.
   A headline naming a concrete failing input is a real finding under outcome 1, so fix it and
   push. `--ack` refuses `fixed` for a verdict, since the fix moves the head the verdict covers.
   A clean verdict on the same terms prints
   its headline under `CLEAN VERDICT HEADLINE`, which changes no exit code. Read that headline,
   since it can name a nit no thread carries, and answer any such nit with `comment`. A clean
   round whose findings list or file table names a finding prints none, since `FINDINGS WITH NO
   THREAD` names those.
   A finding `suppressed=` counts may be counted in the shortfall too. So answer what the body
   holds rather than what the two numbers add up to.
   What closing a finding owes turns on whether it is `pre-existing`, under the classes
   `local-strict-review` "Disposing of Findings" defines, applied here to a PR-hosted finding. A
   `pre-existing` finding on text inside a canonical Markdown unit takes the tracker bullet of
   outcome 4 of "Every finding ends in a listed outcome" below. An observed-data finding there
   takes that outcome's observed-data bullet instead. Such a unit is one the hub's
   `scripts/canonical_review.py list` names. The tracker bullet applies once per unit rather than once
   per finding. The round gathers that unit's such findings onto the unit's tracker, an open hub
   issue whose title carries the unit key. The change that moves the key retitles it, and
   whichever round first needs it files it. The round answers each finding with that issue's
   link, resolving a thread on that reply. So a `pre-existing` remark on a sentence the change
   never touched costs one link rather than a decline or an issue per finding. The batch runs in
   the hub, which authors the text of every verbatim unit.
   A carrying repository routes a finding on a verbatim unit by fidelity rather than by class,
   since a resync writes the whole text there. It declines the finding under
   that section's outcome 2, ownership sitting elsewhere, and files it on the same tracker.
   A finding on an intent unit is filed there too, since the defect is still fixed at the source.
   An observed-data finding on either kind of unit takes outcome 4's observed-data bullet instead.
   The carrier adapts its own copy of an intent unit meanwhile. Every other finding, a `style`
   remark on untouched text included, takes its own outcome in that section.

   A finding the pull request's own body names under a findings heading needs its record before
   merge, per outcome 4 of "Every finding ends in a listed outcome" below. `pr_review.py status`
   and `wait` read the body for those headings. Each entry under one that references no issue
   prints under `status=FINDINGS_UNRECORDED` and holds the verdict at `50` on any open head, so
   `merge` refuses it. A body edit linking the record clears it on the next read, with no push.
4. Every part of a round covering the head that the tooling could not place is answered. The
   digest prints an excerpt of each under `UNPLACED ON THE HEAD` with a fingerprint for the set.
   It reads `shapes=HELD`, and `status` and `wait` exit `50`.
   - Take an unplaced part that holds observed data while its hold or key still stands. That is
     one on the head, or one from an earlier round now printed under `REVIEWER OUTPUT NOTED`. No
     agent acknowledges such a part, nor the rest of its set or key, until the maintainer answers.
     That holds whatever outcome 4 does with the data. The agent tells the maintainer, or its
     dispatcher, naming the repository, the pull request, and the kind of data, and nothing finer.
     It then stops that unit of work. Once the maintainer answers, the agent posts the
     acknowledgment carrying that answer. Nothing the agent writes quotes or locates the data. That
     holds ahead of the `REVIEWER OUTPUT NOTED` paragraph below and of "Answering a suppressed
     finding". A nested label, in a list, a quote, or a placed part, is not such a part. "Answering
     a suppressed finding" routes it.
   - Read each part whole in the review body, since the excerpt only locates it. Give every item
     in it item 3's outcome: fixed with its SHA, declined with evidence, or recorded under
     outcome 4 of "Every finding ends in a listed outcome".
   - Post the outcomes with
     `uv run --no-project --script scripts/pr_review.py comment "<number>" --repo "<owner>/<repo>" --fingerprint "<fp>" --body "<outcomes>"`. One from an owner, member, or collaborator clears the hold,
     `shapes=ACKNOWLEDGED`. New unplaced text on a new head owes a new acknowledgment.
   - The spelling is a data edit to the matching `scripts/reviewers/*.json` in the hub plus one
     fixture. Whoever acknowledged the part makes it in a pull request of its own, never an issue.
   - An item that reads as neither a finding nor not one goes to the maintainer, per "Escalate to
     the maintainer when" below. Its raw text is quoted unless its part holds observed data.

   A part on an earlier round prints under `REVIEWER OUTPUT NOTED` and decides no exit code. So
   does a label nested in a list, a quote, or a placed part. Read that block rather than the
   `shapes=` field, which names a head hold first. Read each such part by hand, and give any
   finding in it item 3's outcome. Post it with `--ack` by the key beside it. A note on a
   skipped-files list cut short holds no part. Find the files it leaves out among the pull
   request's changed files, and read any that needed review. Give anything the read finds item
   3's outcome, and answer the note's key with that outcome. Where the read finds nothing, answer
   it as `declined`, naming the files read. A reviewer login
   drift prints no key, and `merge` refuses it as `REVIEWER_LOGIN_DRIFT` for the maintainer. Only a
   login change in the hub's `scripts/reviewers/copilot.json` clears it. A part from a round
   whose own head hold was acknowledged reads as answered already. A push is what turned that
   hold into a note.
5. The maintainer has given **explicit** permission to merge.

The agent never merges on its own. A green or CLEAN PR with one open finding is not mergeable,
full stop, whatever the merge-state field says.

## Which Reviewers a Repository Actually Has

Respond to what the reviewers actually did on the pull request in front of you. Product terms and
committed configuration decide what a reviewer covers, so never decide from a repository property
what one must have done. Read `references/missing-reviews.md` where one posted a notice in place of
a review, or posted nothing. These bind there:

- **Ask a reviewer that posted a skip notice at most once per pull request**, on the head the drive
  judges final. Never ask after a rate-limit notice, since asking does not clear it.
- **Silence is not evidence.** Read the reviews and the comments both before calling a review
  missing.
- **Copilot's absence blocks where no local pass stands in.** An advisory reviewer's does not.

## Expected review loop

Open every fleet-owned pull request ready for review. Draft state delays the loop and causes
reviewers to skip, so it has no place in the internal feature-to-develop or develop-to-main
workflow. The separately documented `upstream-contribution-workflow` may use a draft while a
third-party contribution is still being prepared for upstream review.

Opening a pull request starts this loop by default. Creating the PR is not a terminal handoff.
Only an explicit maintainer instruction may stop, defer, or alter the loop. Silence or a request
that says only "open a PR" is not such an instruction.

Run every `scripts/pr_review.py` command below from a hub checkout. The script is hosted there and
is never carried into a downstream repository.

On Claude Code, the host-safety installer's allow rule runs a `scripts/pr_review.py` call without
the auto-mode classifier only where the call matches the rule's text. So run each such command as a
call of its own, spelled exactly as the skill prints it. That holds for every
`scripts/pr_review.py` call a fleet skill prints, in this skill or another. Where the hub checkout sits inside the session's working
directories, a `cd "<hub-checkout>" &&` prefix keeps the match. A `cd` elsewhere may not. A leading
variable assignment leaves the rule unmatched unless Claude Code counts that variable as known-safe.
So does a flag between `uv run` and the script, or a script named by an absolute path or a shell
variable. The classifier then judges the call, and its default rules refuse a merge no human has
approved. So the spelling is owed on the first call. A call refused anyway is a refused write
under `GOVERNANCE.md` "Repository Boundaries and Write Safety", reported rather than re-spelled.
On Claude Code, where the executor restricts uv's cache writes, the cache variable that restriction
needs is such an assignment. So every call there reaches the classifier. A call that merges or
deletes is then reported to the maintainer as a blocked write rather than run. Those calls are
`merge`, `cleanup <number>`, and `cleanup --sweep --apply`. They are the writes the classifier is
known to refuse, a merge even with its gate met and a branch delete on some days. So running one there is a
write fired to see whether it passes, which `GOVERNANCE.md` "Repository Boundaries and Write Safety" forbids. Any other call there runs, and one the classifier refuses is the refused
write above.

Run `local-strict-review` against the branch's current diff before every push this loop makes. The pass is owed before the push that opens the pull request in step 1 and each one after it. It is owed whatever finding a push answers and whether or not the branch was reviewed once already. A push that delivers content no pass has read is the case the rule is about. So a re-push of a tree a recorded pass already covers needs no second pass. That is because the receipt is keyed on the branch's net content rather than on its commit series. A rebase that leaves the tree alone keeps the receipt only while the merge base holds. Rebasing onto a target that has moved retires the receipt although no file changed. That push owes a pass like any other. Follow that skill's own ordering and record each pass, which is what a capture point reads. The hub's own `pre-push` hook is one, and a repository has none until such a hook is carried to it. A push that hook refuses, where one is present, is the gate working rather than an obstacle to route around. That skill's refusal table says what each refusal means and what clears it.

1. Push changes to the PR branch and open the pull request when it does not exist. Once the push
   lands, run `uv run --no-project --script scripts/pr_review.py attest "<number>" --repo "<owner>/<repo>" --checkout "<worktree>"`.
   `attest` refuses unless the checkout is the pushed head and a recorded pass covers that head.
   Attest after every push a recorded pass covers, the opening push included. The comment `attest`
   posts is the record Merge Gate item 2's promotion case reads, since the receipt goes when its
   worktree does.
2. Run `uv run --no-project --script scripts/pr_review.py status "<number>" --repo "<owner>/<repo>"` once in the foreground and read its output.
3. Send each request the repository's review policy asks for, which step 4's `wait` is what does.
   Under the hub's default that is one Copilot round, on the head of a pull request into the default
   branch. A promotion is one such pull request. Auto-trigger is unreliable, so `wait` fills a
   missed one. On a pull request into any other branch, `wait` reads step 1's
   attestation as `coverage=local` where Merge Gate item 2 allows that reading. There `wait`
   requests a round only where a partial round or a truncated review history is on record. It
   requests none where the policy waits on no Copilot round, Copilot being off, ungated, or past its cap. Pass `wait --request` where a change
   deserves a Copilot round anyway. `wait` also skips the request where
   a review already covers the head, where the answer came outside a formal review, or where it
   detects drift. It skips it under a quota or error refusal too, and where something is already in
   the request set. Something in the request set is the condition the recovery in `references/missing-reviews.md` clears. An error refusal whose run log reads transient is
   the exception, owed one re-request per "Refusals" in `references/coverage.md`. Requesting in the pull request UI is
   the maintainer's route rather than this loop's.
4. Run a bounded `uv run --no-project --script scripts/pr_review.py wait "<number>" --repo "<owner>/<repo>"` in a background process and read its terminal output.
   A completed review raising **no findings** is a valid terminal outcome, so do not re-trigger it
   or read silence as a missing review. A review whose body says it declined to review is the one
   exception, and it is terminal the other way. Nothing follows it, and re-requesting the same
   head only repeats the decline. A transient error refusal, per "Refusals" in `references/coverage.md`, is owed its one
   re-request first.
5. Triage findings (see below).
6. Apply fixes or write a rationale for declines.
7. Reply to each thread, and resolve what was addressed and what was declined on evidence the
   reviewer could check for itself, per outcome 2 below.
8. Re-run the loop after every fix push until the checks are green, the current head is covered,
   and no finding remains open.

The review effort setting is user-controlled. The workflow never selects or changes it. `status` reports `effort=lite`, `effort=balanced`, or `effort=max`, lowercased, when the completed review exposes that metadata. It names an inherited setting apart from a chosen one in a separate `effort_source=default|explicit` field. Both fields read `unknown` when no effort line parses. Missing effort metadata reports `unknown` and does not change coverage or completion. After a timeout carrying `requested=yes`, rerun `wait` for one more bounded interval, since the request may still be active. That field says the request was accepted, never that a round is coming. Where that second wait times out as well, or one ends `REQUEST_NOT_RECORDED`, exit `40`, follow "A Request That Stalls" in `references/missing-reviews.md`. Never clear a pending review request before reading it, since the clear also drops a human or team reviewer and nothing restores one.

Drive to green, a review confirmed on the latest head SHA and every actionable finding closed,
then apply the Merge Gate above. **Never exit this PR-hosted loop early.** Its pre-push
counterpart is bounded instead by `local-strict-review` "Disposing of Findings". A round count
is not a stopping condition here, and neither is patience running out. Reporting only that the
PR was opened is an early exit unless the maintainer explicitly instructed the agent not to
monitor or drive its review.

After an authorized merge, run the `repo-worktree` post-merge cleanup procedure unless the user explicitly asks to retain the checkout or branch. For a merge into `develop` that procedure is `uv run --no-project --script scripts/pr_review.py cleanup "<number>" --repo "<owner>/<repo>" --checkout ~/repos/"<Repo>"`, run from a hub checkout. In that command `~/repos/<Repo>` is the convention layout, and a machine not yet migrated passes its actual primary clone instead. The pull request loop is incomplete while its finished worktree or local task branch remains. Where that cleanup was handed off per the leave-first bullet in `repo-worktree` "Listing and Cleanup", what it would remove is the exception. The report handing it off carries what that bullet names. A conflicted promotion's branch merged into `main` takes the same command, run on the promotion pull request. The loop is also incomplete until the base clone returns to fetched and fast-forwarded `develop`. A handed-off cleanup leaves that step to whoever received it.

## Every finding ends in a listed outcome

A finding that committed text holds observed data takes outcome 4's observed-data bullet,
whatever its class, ahead of every other outcome. That applies once the data is confirmed as
observed. A value the repository constructed is disproved under outcome 2 instead. So is a
value outside the rule's scope, such as a date, an amount, a balance, or a private-range IP
address. `GOVERNANCE.md` "Representative Data in Agent-Authored Text" bounds only what its first
bullet calls identifying data.

1. **Real, so fix it, and fix the class rather than the instance.** A reviewer samples rather
   than enumerates, so sweep for the finding's siblings before replying. Fix each one sitting
   in a file the diff already touches or that this change itself made wrong. Each of the rest takes
   the outcome a `pre-existing` finding takes under outcome 4, per `GOVERNANCE.md` "Verification Discipline". That sweep is owed the first time the finding is
   raised, not once it recurs. Take the fix through `local-strict-review` the same way the push
   that opened the pull request went, per `pr-review-conduct` "Expected review loop". Then reply
   with the fixing commit SHA. A branch already reviewed once has not been reviewed for the fix.
   That is the round the `local-strict-review` pass gets dropped on, and the churn
   `local-strict-review` exists to stop. For a finding on platform-specific code (PowerShell, a macOS- or WSL-only
   path), "fixed" means executed on that platform, per
   `agent-conduct` "Before Claiming Done". A fix reasoned out by analogy to a tested equivalent
   elsewhere is not yet fixed. The reply says so rather than claiming the SHA closes it.
2. **Not real, or real but structurally out of scope, so decline in the thread with evidence.**
   Disprove a wrong finding with the command and its output, the code path that makes it
   impossible, or the rule that governs it. A finding that is factually correct but not this
   repo's to fix declines the same way. A verbatim-fidelity manifest entry byte-locking the section
   is one such case, and ownership that sits elsewhere is another. Name the boundary and cite what
   proves it. A hardening finding that `GOVERNANCE.md` "Trust Boundaries and Hardening Effort"
   rules out declines the same way, citing that section and the input or deployment it turns on. Each shape closes the thread on
   its own evidence, and the agent resolves such a thread itself rather than leaving it for the
   maintainer. What makes that safe is the evidence being checkable by anyone,
   a command and its output, the code path, the quoted rule, a byte-identical diff. So a decline
   resting on anything weaker is not one of these. An assertion ("this is fine") does not close a
   finding. Outcome 3's value call is the maintainer's, so that thread stays open until they
   answer it.
3. **Real, fixable here, but deliberately left as is, a value call rather than a scope
   boundary, so it is the maintainer's, not the agent's.** Reach for this only once outcome 2 is
   ruled out, since a scope boundary declines on its own evidence and never needs this outcome. State the finding and why the fix is unwanted, and get an explicit answer in the same
   turn, before moving to other work. A plan to ask later is resolution by silence the moment
   attention moves elsewhere. If the maintainer is not reachable right now, leave the thread open
   and say so, rather than treating the intention to ask as the asking.
4. **Deferred past this pull request, or on text it did not touch, so record it.** Every finding
   ends in one of three ways. It is fixed under outcome 1, declined under outcome 2 or by the
   maintainer's answer under outcome 3, or recorded here. Outside the observed-data bullet below, a
   line in the pull request body is not a record, and dropping a finding is not an outcome.
   An `introduced` finding fixable here and deliberately left as is takes outcome 3 instead.
   A spent edit budget still ends the review loop, and any other `introduced` finding it leaves
   open is recorded here, never only listed. An edge case on code this change wrote is
   `introduced`. Where `GOVERNANCE.md` "Trust Boundaries and Hardening Effort" lets it earn a fix
   or a record, it takes the fix. Otherwise it is declined under outcome 2 with that section's
   reason.
   The class is the one `local-strict-review` "Disposing of Findings" defines, and the first
   bullet that fits decides:
   - A finding that committed text holds observed data takes the route `GOVERNANCE.md`
     "Representative Data in Agent-Authored Text" sets, and the first case that fits decides.
     Sweep for its siblings as outcome 1 does, since a reviewer samples, and give each one the
     route its own case sets. Read the visibility of the repository holding the data live. Data no pushed commit holds is removed from the unpushed commits
     before the push, and needs no record. A spent edit budget does not end that case, since the
     push waits on it. Two kinds are escalated per "Escalate to the maintainer when", and their
     threads stay open. One is data in a public repository's pushed history, the hub's included.
     The other is data in a carrying repository's copy of hub-authored text. In a private repository, pushed data is
     replaced here, even in a file this change does not otherwise touch. Where the current text
     no longer holds it, nothing is replaced, and the record below is still owed. On a develop ->
     main promotion pull request, a replacement lands in a feature pull request of its own, with
     its record. Where nothing is replaced, the record goes in the promotion's own body. Its body line goes under an `Observed data recorded` heading with the location
     and the kind, never the value. Where another pull request's review raised it, the line names
     that one too. The pull request holding the record takes the `history-data` label, and so
     does the one whose review raised it. Where the repository lacks that label, the maintainer is
     told. A thread raising a recorded finding is answered with a pointer to its body line and
     resolved. Where a live read shows a carrying repository private, data escalated from its copy
     of hub-authored text is recorded the same way. Its line names the kind of data and that it sits
     in hub-authored text in place of a location. Its thread stays open, since it is escalated.
     Every observed secret also goes to the maintainer for revocation, whatever else its
     case requires, naming only the repository and the kind of data. A seat that cannot reach the
     maintainer hands that notice to whoever dispatched it. The notice is not an escalation, so it
     stops nothing, and its case's own route continues. A seat with no dispatcher lists it in its
     final report, never in a handoff issue.
   - A local pass before the push that opens the pull request can raise a `pre-existing`
     correctness defect in a file the diff already touches. That defect is fixed here under
     outcome 1. That covers wrong behavior and a false or unfollowable instruction, and not a
     remark on wording. The reach is the file, as outcome 1's class sweep reaches it. Its fix is
     text this change wrote, so a finding on that fix is `introduced` and spends the same edit
     budget. One that budget leaves unfixed takes the first bullet below that fits. One raised by a
     pass after the opening push, or by a PR-hosted review, takes it too. So a push after the opening one is
     never owed for one, and the bound holds once per pull request. This bullet
     does not apply on a develop -> main promotion pull request. Its diff is a batch of merged
     changes, and each fix there needs a feature pull request of its own. Nor does it apply to a
     canonical unit in a carrying repository, which `pr-review-conduct` "Merge Gate" item 3 routes
     to the hub.
   - A `pre-existing` finding on a canonical Markdown unit keeps the per-unit tracker
     `pr-review-conduct` "Merge Gate" item 3 describes, since that already costs one link per unit.
   - A question for the maintainer, or a fix that belongs to another repository, is not recorded
     by the test below. The question takes outcome 3 or "Escalate to the maintainer when",
     whichever fits. The fix declines under outcome 2. It is filed there where `GOVERNANCE.md`
     "Repository Boundaries and Write Safety" and the session's own scope both allow that write.
     It goes to the maintainer otherwise. Where work here waits on that fix, it also takes the
     local record `GOVERNANCE.md` "Durable Knowledge and Self-Improvement" requires. Where the
     fix went to the maintainer and no upstream issue exists, that record names the other
     repository and the fix. It is edited to name the upstream issue once one is filed. A deferral noted
     only in a thread is lost the moment the PR merges, so each of these leaves its record where
     its outcome says.
   - Every other finding is recorded by one test. **Can you name an input or a state, and the
     wrong result it produces today?** Yes means it breaks, and it is filed once as an issue of
     its own. No means it works today and could be better, and it takes one line on the
     repository's findings ledger. The finding states that failure. One whose failure cannot be
     stated takes the ledger, whatever its tone. The common kinds route this way:

     | Finding | Record |
     | --- | --- |
     | A crash, an exception, or an abort | issue |
     | Wrong logic or wrong output | issue |
     | A gate or check that passes what it should fail, or fails what it should pass | issue |
     | A test that cannot fail | issue |
     | A false statement in a rule, doc, comment, or help text that someone would act on | issue |
     | A security or secret exposure | issue |
     | Performance bad enough to time out or fail a run | issue |
     | A performance improvement | ledger |
     | Duplication or consolidation | ledger |
     | Wording, style, or readability | ledger |
     | A missing test for behavior that is correct today | ledger |
     | A doc that is incomplete but true | ledger |
     | A nice-to-have, or a feature idea | ledger |

     Three rules decide the edges. Unsure means an issue, since a wrongly filed issue costs a
     reclassification and a wrongly filed ledger line hides a break. Reclassify, never delete.
     Severity does not change the route. Within the issue route a label carries it, `pre-existing`
     for a defect this change did not introduce. Where an issue's class has other sites, that one
     issue names each. An open issue for that class takes the new sites instead of a new one,
     unless a fix for it is already merged or claimed.
   - The findings ledger is one open issue per repository, labeled `findings-ledger`, which the
     hub's `STANDUP.md` and `RESYNC.md` create. Where a repository has none yet, a finding bound
     for it takes an issue of its own instead. Each finding is one comment on that issue, in one form:

     ```text
     - [ ] <path>: <class>. <one sentence>. From #<PR>.
     ```

     `From` names `owner/repo#<PR>` where that pull request is in another repository than the
     ledger. No line goes in the issue's body, and a change to a line edits its own comment alone.
     So seats writing at once never overwrite each other's lines. An open line is a visible
     comment that opens with `- [ ]`, from an account with write access. Any other comment there,
     such as a claim, is not a line. Two seats can still each create a ledger. So a writer adds to
     the lowest-numbered open one, and a reader reads every open one. A repository with no ledger
     has zero lines, and a read that failed has not shown that.
     A line ends in one of three ways, and each turns its `- [ ]` into `- [x]`. It is ticked with the pull request that fixed it. It is struck with
     `Dropped (<date>): <reason>` by the maintainer or by a triage pass stating its reason. Or it
     is promoted to an issue of its own that the line links, once it breaks something or needs a
     decision. An issue found to describe only an improvement becomes a ledger line and closes
     with a pointer to it.

   The seat disposing of a finding records it before the merge. That seat is a local pass's
   driver, `drive-pr`, or a dispatched worker. The body names each recorded finding under
   one heading, `Recorded findings`, with its location, its class, and a link to its issue. A
   ledger line links its own comment by URL. A findings heading is any heading whose text holds `findings`
   or opens with `Out of scope` or `Held for the maintainer`. One opening with `Fixed`, `Declined`,
   `Resolved`, or `Disproven` is not, since those end states need no record. Such a subheading
   inside a findings section ends that part of it. A paragraph reading `None` is not an entry. Nor is the line
   `🤖 Generated with [Claude Code](https://claude.com/claude-code)` alone as the body's last non-blank
   line, not counting a CodeRabbit release-notes block that ends the body. A ledger line's own
   `From #<PR>` naming this pull request is not its link. Every entry under one links an
   issue, and "Merge Gate" item 3 holds one that does not. A thread raising a recorded finding is
   answered with that link and resolved. A reviewer's suppressed finding has no thread, so its
   answer is `Deferred to <issue>` per `pr-review-conduct` "Answering a suppressed finding". A
   local-pass finding owes no pointer beyond its body line. A sibling that outcome 1's class
   sweep leaves unfixed takes the bullet a `pre-existing` finding would take. An issue or a
   ledger line goes in the repository where the fix has to land. For a finding against carried
   content, that is the repository authoring the content rather than the one carrying it. A
   record filed where nobody may make the fix is a deferral nobody can close. Where a final report
   or a handoff names a finding this outcome records in an issue or a ledger line, it cites that
   record. The issue the cross-repository bullet above files, and the local blocker record it
   requires, are such records. Naming one without that citation is a defect in the report. The ledger exists because filing
   every finding as an issue of its own is the expensive path. From 2026-10-16 to 2026-10-23, 108
   of 329 non-handoff issues filed across four fleet repositories carried `pre-existing`. Each
   one costs a lane, a pull request, and a review once worked. A fix inside a pull request
   already open costs only rounds that pull request already pays for.
5. **Keeps recurring although the class was swept, so the rule is what needs fixing.** A finding
   raised repeatedly against correct code means the code is not communicating something. Add the
   comment, sharpen the name, narrow the interface, or fix the rule if the rule is wrong.
   Bouncing the same point across rounds is the signal to escalate the rule itself, not to keep
   re-arguing it. This is not where the class sweep lives. Outcome 1 already owes that on the
   first instance. Reaching here means the sweep ran and the finding came back anyway.

**A disposition decided on one PR does not carry to the next.** The same finding shape recurring
on a sibling repo or PR, even within one batch or one session, gets its own outcome. That is its own
evidence-backed decline (outcome 2) or its own explicit maintainer answer (outcome 3). A prior
instance's outcome is context for the new one, never a standing answer to reuse in its place.

`pr-review-conduct` "Every finding ends in a listed outcome" keeps the full rule, and the
`drive-pr` Skill carries it whole as a generated include, applying it while driving.

## Triaging findings

**A low-confidence (suppressed) finding is not a low-value one.** Judge each against the code,
never against its confidence label. Classify before responding:

- **Bug**, wrong behavior, missing coverage, a real code or doc divergence. Fix it.
- **Hardening that `GOVERNANCE.md` "Trust Boundaries and Hardening Effort" rules out**, including
  a test it says not to write. Decline it under outcome 2, even where it reads as missing coverage.
- **Design finding that `GOVERNANCE.md` "Design Before Code" backs**, such as logic an existing
  helper provides or a per-site fix for a class seen elsewhere. It is not an architectural
  opinion. Fix it, extending the existing helper where this repository holds it, and move the
  class's sites in the touched files onto it. The other sites take outcome 1's class sweep, as
  any sibling does. An extension a helper in another
  repository needs takes outcome 4's bullet for a fix that belongs to another repository.
- **Style or convention**. If the cited rule matches the existing tree, fix the code. If the rule
  contradicts the tree or industry norm, **fix the rule, not the code**. Take such a rule to the
  maintainer (outcome 5) rather than bouncing the same code across rounds.
- **Architectural opinion**, a proposed redesign. Surface it with a recommendation, never apply
  it unilaterally.

## Answering a suppressed finding

A suppressed finding has no thread and no resolved or unresolved state, so an answer needs to
carry its own context. An observed-data finding is the exception. A `REVIEWER OUTPUT NOTED` key
for a part Merge Gate item 4's lead bullet covers takes no answer until the maintainer answers, per
Merge Gate item 4. Otherwise an
observed-data finding's answer names only the kind of data, per outcome 4's observed-data bullet.
It reads `Listed in the body` for a recorded one and `Awaiting maintainer` for an escalation. Where another pull request holds the record, as on a
promotion, the answer names it. For every other finding, quote it with its `file:line` anchor and enough of the reviewer's
own words to identify it. Give one bold verdict per finding: `Fixed in <SHA>`, `Disproven`,
`No change needed`, `Deferred to <issue>`, `Listed in the body`, or `Awaiting maintainer`. An
`Awaiting maintainer` answer leaves the finding open until a later answer records the
maintainer's decision. State the `(N)` count the block gave so answers can be checked against
findings, and link the review round.
Each collapsed section of such findings, each `FINDINGS WITH NO THREAD` block, and each `REVIEWER
OUTPUT NOTED` part prints a `key=` in the digest. `pr_review.py merge` refuses while one stands
unanswered. One key covers every finding its section or block holds, so answer each finding in the
body. Then post one `--ack <key>=<outcome>` per key, the outcome following the verdicts.
`Fixed in <SHA>` is `fixed`, `Disproven` and `No change needed` are `declined`, and `Deferred to
<issue>` is `filed`. `Listed in the body` is `listed`, and answers an observed-data finding
alone. `Awaiting maintainer` has no outcome, so a key holding such a finding takes no
`--ack` until the maintainer decides. A `REVIEWER OUTPUT NOTED` key for a part Merge Gate
item 4's lead bullet covers takes no `--ack` until the maintainer answers, per Merge Gate item 4. The record counts only from an owner, member, or
collaborator. Code checks that each item carries an outcome, never that the outcome is right,
which stays this section's.
**Read every round, not only the head.** A suppressed finding does not retire when a later push
supersedes it, it just stops showing up in a head-scoped query while still unanswered. Post the answer with `uv run --no-project --script scripts/pr_review.py comment "<number>" --repo "<owner>/<repo>" --ack "<key>=<outcome>" --body "<text>"`
from a hub checkout. Do not use a provider connector or reconstruct the GitHub mutation.

## Escalate to the maintainer when

- A genuine design trade-off surfaces (fail-open vs. fail-closed, refactor scope).
- A finding keeps recurring. Bring the pattern and a recommended fix (rule change or code
  change), don't keep silently re-declining it.
- A finding is judged real but should not be fixed. That decision is never the agent's alone.
- An architectural redesign is proposed rather than a bug fix.
- An item in a part the digest prints under `UNPLACED ON THE HEAD` cannot be told to be a finding
  or not. Quote its raw text in the escalation, unless its part holds observed data, which
  the escalation names by kind only.
- A part that Merge Gate item 4's lead bullet covers holds observed data while its hold or key
  still stands. The escalation names the repository, the pull request, and the kind of data, and nothing finer.
- A finding shows observed data in a public repository's pushed history, or in a carrying
  repository's copy of hub-authored text, per outcome 4's observed-data bullet. The escalation
  names the repository and the kind of data. In any mode, it and any issue, comment, or answer
  it writes name no commit, file, line, or value. They quote none of the reviewer's words.

An agent that cannot reach the maintainer directly escalates to whoever dispatched it and stops
that unit of work there. A dispatched subagent is the ordinary case. Such an agent never substitutes its own
judgment for the escalation because asking is inconvenient from where it sits. It never resolves
the thread to keep moving either. A dispatcher receiving one puts it to the maintainer at the point
that work stopped, per `GOVERNANCE.md` "Communicating with the User". This skill's own
ask-the-maintainer outcome forbids resolution by silence. Deciding the escalated question instead, so
the dispatcher's own work keeps moving, is that same resolution, one seat further from the
maintainer. The escalation may travel through several seats. What stays stopped is the
escalated unit of work, in whichever seat holds it, until the answer arrives. A dispatcher's other
work is not stopped by it.

## Mechanics Live Elsewhere

This skill is the provider-agnostic contract. Use `scripts/pr_review.py` from a hub checkout for
the GitHub-specific API operations, each taking `<number> --repo <owner>/<repo>`. `claims` checks the pull
request description against the branch it describes, catching a commit or `uses:` ref the head no
longer carries. `status` reports coverage, threads, body-only findings, and
shapes in one call. `wait` requests and polls in-process. `comment` posts a PR-conversation
answer after it reads the PR node ID. `merge` squash-merges a feature pull request into
`develop` once the gate's mechanically readable items read met, per `drive-pr` step 4. `reply` answers a thread by matching the finding's own
words instead of a line number a fix push can move. It resolves the thread only when `--resolve`
is given. A finding posted twice on one file, as two threads with the same text, is answered with
`--all-identical`, which the refusal names. The repository's
`.github/copilot-instructions.md` bootstraps Copilot into the `fleet-code-review` skill. Do not reconstruct the API operations by hand.
