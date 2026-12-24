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
2. A review is confirmed on the **current head SHA**. The review policy can hand a head to a local
   pass, by default on a pull request into a branch other than the default. Such a head can carry an
   attested local pass instead, `coverage=local` in the digest.
   That holds where the whole review history is in view and no round on record states partial coverage. A policy that waits on no Copilot round drops that condition. That is a Copilot that is off, ungated, or past its cap. No refusal or pending request on the head then stands against the attestation either, since no round is coming to settle it. A promotion re-reviews content its feature pull requests already carried.
   So under the hub's default review policy, the hosted review runs once per change, at the
   promotion. There a pull request into the default branch, a promotion among them, always
   carries a Copilot round on its head. A repository's own `.github/agent-policy.json` can move,
   cap, or hold that round until the head's checks pass. `pr_review.py` applies it, so follow
   the digest and the exit code rather than this paragraph's default. A review is matched
   by commit SHA rather than assumed from a green merge-state. A push makes checks go green *before* the
   re-review lands, and the matched review is **read**, not just counted. A review can carry the
   head SHA and still decline the PR outright, or say it read only part of the changed files.
   `pr_review.py` reads coverage into the digest's `coverage=` field, and only partial coverage
   is an exit code, `42`. That is a head round stating partial, or a head round reading `UNKNOWN`
   beside an earlier partial round. So is a head with non-refusal rounds, none stating coverage,
   beside one. A round covering the head that states full coverage satisfies this item where no
   other head round reads `UNKNOWN` or partial. Where none states any, a round covering the head
   whose own file table names exactly the changed files covers it, `coverage=table`. That is the
   reading a Copilot round at Balanced review effort gives. Where no round covering the head carries a table of its own, the newest round
   that does stands in as `coverage=carried:table`. Its table has to name exactly the changed files.
   The bound is that file set rather than file recency. The carry exists for a later head that
   changed those files and drew a round with no table of its own.
   Either table may leave out an added, modified, renamed, or deleted file with no changed line,
   such as a binary. That holds while some changed file has one.
   A table row noted as possibly not reviewed does not cover its file, and nor does a row that
   says nothing readable. A table with such a row for a changed file stands in for nothing, and
   the digest names the noted rows. An attested local pass covers that head. A head owed a
   Copilot round may carry a table of its own. The newest one then has to name exactly the
   changed files. On a develop -> main promotion, a
   file that only green Dependabot bumps changed is taken out of that comparison. The head reads
   `coverage=dependabot`, which satisfies this item, where that covers every changed file or the
   table names the rest.
   A table stands in only where no Copilot round on the pull request, on any commit, states
   partial coverage. So a pull request that ever had a partial round goes to the maintainer.
   The review policy owes a Copilot round to some heads, by default those of a pull request into
   the default branch, a promotion among them. On such a head a file table stays the first route to
   this item. An attested local pass covers it instead, `coverage=local`, only where no Copilot
   round covering it states coverage or carries a table of its own. A table with a noted row
   that otherwise matches is the exception. No table above may already
   stand in, since a carried table is read first. That pass
   runs at the `frontier` tier over the whole diff against the pull request's base,
   `main...develop` on a promotion. It holds only where no round on record states partial
   coverage and the whole review history is in view. No refusal on the head may stand against it.
   A spent cap waives none of these here, since a Copilot round already covers the head. A head
   round whose own table names other than exactly the changed files keeps this route closed,
   since that table says what Copilot read. So does a head no Copilot round covers yet, since
   that round is still owed. The maintainer adopted one exception as a standing rule. It
   applies to a develop -> main promotion whose newest head round's own table names only
   changed files, and not all of them. There the attested pass still covers the head,
   `coverage=local`. It does so where each file that table leaves out was read on the develop
   pull request that last changed it. That read is an attestation of that pull request's merged
   head against `develop`. A Copilot round on that head whose table names the file also counts,
   where that round names no finding at all. A noted row names nothing there. A round on that pull request stating partial
   coverage withdraws that table's read, though not an attestation's. A file only green Dependabot bumps changed, or one with no changed
   line, need not be named, as above. `pr_review.py` reads this exception.
   `coverage=none` and `coverage=UNKNOWN` leave this item unsatisfied and decide no exit code,
   so read the field rather than the exit.
   The coverage this item requires is Copilot's, the attested local pass above, or that green
   Dependabot reading, and CodeRabbit and Qodo are advisory. That is because the hub's `docs/pr-reviewer-evaluation.md` "Status"
   names Copilot the incumbent and says no candidate is a required reviewer. An advisory
   reviewer's absence blocks nothing, while its findings owe item 3 exactly as Copilot's do.
   A review of the head it has started and not finished is not an absence. While a CodeRabbit
   or Qodo check on the head has neither passed nor failed, `merge` refuses as `CHECKS_PENDING`,
   whatever the merge state reads. `wait` holds an attested head then too. A reviewer whose newest
   output is a rate limit posted since the check began posts no review, so its check holds
   nothing. The registration grace is not an absence either. A CodeRabbit or Qodo reviewer asked
   by comment registers its check only after the ask. The grace runs 90 seconds from the latest
   of the head's push, its last check settling, and its newest trusted review ask. A hosted
   reviewer's own check, Copilot's included, never counts as that settling. A trusted ask
   is one from an owner, member, or collaborator. The grace ends early once a CodeRabbit or Qodo
   check that did not conclude `SKIPPED` begins at or after that ask.
   Until then `merge` refuses as `CHECKS_PENDING`, on a line naming when the grace ends. `wait`
   holds an attested head then too.
   A CodeRabbit or Qodo check can read `success` over a rate limit, and a rate limit is not
   coverage of the head.
   `pr_review.py`'s `review_on_head` names Copilot's own coverage specifically, not "no review of
   any kind covers this head". An advisory reviewer carrying the exact head under
   `other_reviewed`, with an empty review body and no new threads, is not a missing review. It is
   its own ordinary "reviewed, nothing to flag" shape.
   A refusal is not that coverage, so this item stays unsatisfied under one, and the loop clears
   it where it can. A file-count refusal is cleared by splitting the pull request. A refusal saying
   every changed file is in Copilot's default review exclusions says nothing about the content, and
   no round follows it. The attested local pass covers that head where the review policy hands it
   to a local pass. By default that is a pull request into a branch other than the default. Where none can, it goes to the maintainer, `wait` exiting `41` as
   `REVIEW_EXCLUDED_FILES_ONLY`. `pr_review.py wait` exits `41` on every other refusal and quota
   state no local pass covers, its `status=` line naming which. The digest's `refusal=` field carries a
   refusal on this pull request.
   `refusal=QUOTA` or `refusal=ERROR` means the pull request's newest Copilot review is an
   account-quota refusal or an error refusal read as a possible quota hit. That review can sit on
   this head or an earlier one. Where the review policy hands heads to a local pass, by default off
   the default branch, an attested later head clears it, `coverage=local`. One on
   this head clears it too where the policy waits on no Copilot round. Otherwise nothing the loop does clears it, which is the case "Which
   Reviewers a Repository Actually Has" below states. An error refusal whose `RUN LOG READING` line says
   transient is the exception. `wait` re-requests it once and exits `30` while that request is
   pending. A second error refusal in a row, or a re-request made with no round answering it,
   reads as possible quota. A held head exits `41` as `COPILOT_ERROR_TRANSIENT`, its request
   waiting on `--request`.
   `status=COPILOT_QUOTA_EXHAUSTED_REPO_WIDE` is that same
   account state read from the reviewer's activity elsewhere when this head carries none of its
   own. A refusal holding across several heads with no cause its body names reaches it the
   slower way. That exit is `wait`'s alone. `status` exits 0 over a refusal, carrying it as
   `refusal=` in the digest line instead. So reading `status`'s exit code as the absence of a
   refusal would falsely satisfy this item on the exact state it exists to catch. That is where
   the unsatisfied item goes to the maintainer. The coverage the other reviewers gave that head is
   read rather than counted, and named to the maintainer. The maintainer's permission under item 5
   is what allows the merge. Item 2 is never waived, and a merge over an unsatisfied one is theirs to authorize.

   One further case satisfies this item where no coverage reaches the head, and it is the only
   such case. The maintainer adopted it as a standing rule. It applies to a develop -> main
   promotion on which `pr_review.py` reads `coverage=none`. That promotion satisfies item 2 where each
   of these holds on the live head:

   - Every change it carries had full coverage on its own feature -> develop pull request, from its
     attested local pass or a Copilot round. That pull request met item 2 at its merged head by
     coverage, not by permission. Failing that, each file it changed has positive evidence of a
     full read, at the head that last changed the file or a later one. A Copilot table row, on that pull
     request or on the promotion, is such evidence where it is neither noted nor blank, as above. It counts only where no
     Copilot round on the pull request holding it, on any commit, states partial coverage. A round stating full coverage is evidence for every file. So is the
     attestation `pr_review.py attest` published on the feature pull request, for each file the attested
     head's diff held. That head is held to the same rule, the head that last changed the file or a
     later one. The attestation counts only from an owner, member, or collaborator, with the marker
     on its own line outside any code span or fence. The attestation's base has to be the one the
     pull request merged into. A local receipt does not count, since removing its worktree deletes
     it. A path `git diff -M100%` against the merge base reports as `R100` needs no read evidence,
     since no byte of it changed. A Dependabot pull request counts as covered where it changed only
     dependency manifests and lockfiles and merged into `develop` with its head's checks green.
     `pr_review.py` reads it off the promotion's commits. Where it reads `coverage=dependabot`,
     this case is not reached.
     A change pushed directly to `develop` has no feature pull request. So an attestation published
     on the promotion counts for each file in the attested head's diff, under the same conditions.
     Its base is `main`. A Copilot round on the final head is still required, with
     item 3 closed.
   - Every review thread on the promotion is resolved, and every check passes.
   - `coverage=none` is the only reason `pr_review.py` does not report the promotion ready, read
     from the digest's lines. A `VERDICT WITH NO COUNTED FINDING` headline, exit `50`, is a second
     reason until it is answered under item 3, and not after. A `shapes=HELD` hold is another
     until its acknowledgment posts under item 4. A `title=HELD` hold is another until the
     title is corrected, and not after. A `status=CLOSING_KEYWORDS_MISSING` hold is another until
     the body states each issue it names. Where the body states one and GitHub links no such
     issue, that hold goes to the maintainer, as its line says. A `status=CLOSING_SET_UNREAD`
     hold is another until a re-read reads the range whole. Where every re-read still prints it,
     it goes to the maintainer, as its line says.

   The merge then runs with `--match-head-commit` set to the head those were checked on. The
   evidence names each constituent pull request and how its coverage was stated. A
   `backlog-burndown` away-mode worker records it on the promotion pull request, and an attended
   merge reports it to the maintainer. Any other shortfall still goes to the maintainer. One example is a promotion
   carrying a change whose own pull request lacked that coverage. A pull request another lane
   merged with no attested local pass and no review round is one such. The case answers item 2 alone, so item 5's permission is still owed.
   Every pull request other than a promotion owes this item's coverage in full.
3. **Every** finding on that head SHA is closed. Threads are resolved, and issue-level comments
   (which have no resolve action) are triaged and replied to. **And** the low-confidence findings
   collapsed in the review body are investigated and answered. Those appear in no thread, so
   polling threads alone reports a clean pass while they stand. The same holds for CodeRabbit's
   own findings outside any thread, `cr_outside_diff` in `pr_review.py`'s digest. Those are
   CodeRabbit's "outside diff range" comments and the entries under its `Architecture Findings`,
   `Outside the diff`, and `Additional findings` headings. They also include CodeRabbit's group
   badged `Additional comments` under its `Inline Comments` heading. Qodo's findings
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
   it in the conversation, adds no badge. Qodo marks a fixed finding `Resolved` itself. Whether
   it marks a disproved one `Dismissed` when asked has not been measured. So answer a disproved
   one with a comment that mentions the Qodo login the digest's remedy line names. It asks Qodo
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

Whether a reviewer covers a repository at all is decided by product terms this fleet observes
rather than sets. Whether it reviewed this pull request is decided by those terms together
with configuration a repository commits itself. So respond to what the reviewers actually did on
the pull request in front of you. Do not decide from a repository property what a reviewer
must have done.

- **A reviewer that posted a skip notice is available for the asking.** It says it did not review
  automatically, which is not the same as not reviewing at all. Comment the reviewer's documented
  review command, such as `@coderabbitai review`, and wait for the result as with any other
  requested review. The agent driving the loop posts that comment itself, on the same standing as
  requesting a Copilot round. It posts it at most once per pull request, on the head the drive
  judges final, and never after a rate-limit notice. That is because the reviewer caps its reviews
  per pull request and its absence blocks nothing.
- **A notice naming when the reviewer can next run is a rate limit, and asking does not clear
  it.** It reads like the skip notice above and is the opposite case. The trigger returns the same
  notice rather than a review. So a loop that keeps asking waits on something no amount of asking
  produces. Do not ask again on that pull request, and proceed on the reviewers that did run,
  since an advisory reviewer blocks nothing.
- **Silence is not evidence, and is never read as one on its own.** A reviewer that has posted
  nothing may not have started yet, or may not cover this repository at all. Or it may have
  reviewed and had nothing to say. That case opens no thread, and where it leaves its record
  differs by reviewer. It can be a review with an empty body, the shape Merge Gate item 2 calls
  ordinary. A CodeRabbit clean pass can leave no review object at all. It then shows only in
  CodeRabbit's summary comment, as a line saying no actionable comments were generated. That line
  counts only where the commit range the summary's review details print ends at the current head.
  So read the reviews and the comments both, since either can hold the third case.
- **Copilot's absence blocks where no local pass stands in, and is answered elsewhere.**
  Merge Gate item 2 requires Copilot's own coverage of the current head. Where the review policy
  hands the head to a local pass, by default off the default branch, an attested local pass stands
  in for it. The loop's own request
  step below is where a missing one is answered, on the terms stated there. A refusal naming the
  account quota is its own case rather than a review. So is one saying only that Copilot
  encountered an error, which is what the
  weekly rate limit posts. Each covers no head, so the gate stays unsatisfied where no local pass
  stands in. Nothing the loop does clears it, since re-requesting returns it again and spends quota doing so. Where the
  reviewer's run log names a reset time `pr_review.py` reports it. Where it names a transient
  fetch failure instead, `pr_review.py wait` re-requests once. Where no local pass stands in, every
  other refusal goes to the maintainer rather than into a wait, a repeat of that one included. A
  file-count refusal is the exception, since splitting the pull request clears it.

The hub's `docs/pr-reviewer-reference.md` records what each reviewer does, what shapes it, and
which repositories its plan covers. That is the record for a reviewer whose behavior still
surprises you after reading what it posted.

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
   the request set. Something in the request set is the condition the recovery below clears. An error refusal whose run log reads transient is
   the exception, owed one re-request per Merge Gate item 2. Requesting in the pull request UI is
   the maintainer's route rather than this loop's.
4. Run a bounded `uv run --no-project --script scripts/pr_review.py wait "<number>" --repo "<owner>/<repo>"` in a background process and read its terminal output.
   A completed review raising **no findings** is a valid terminal outcome, so do not re-trigger it
   or read silence as a missing review. A review whose body says it declined to review is the one
   exception, and it is terminal the other way. Nothing follows it, and re-requesting the same
   head only repeats the decline. A transient error refusal under Merge Gate item 2 is owed its one
   re-request first.
5. Triage findings (see below).
6. Apply fixes or write a rationale for declines.
7. Reply to each thread, and resolve what was addressed and what was declined on evidence the
   reviewer could check for itself, per outcome 2 below.
8. Re-run the loop after every fix push until the checks are green, the current head is covered,
   and no finding remains open.

The review effort setting is user-controlled. The workflow never selects or changes it. `status` reports `effort=lite`, `effort=balanced`, or `effort=max`, lowercased, when the completed review exposes that metadata. It names an inherited setting apart from a chosen one in a separate `effort_source=default|explicit` field. Both fields read `unknown` when no effort line parses. Missing effort metadata reports `unknown` and does not change coverage or completion. A pending effort-labeled request can complete without a `copilot_work_started` timeline event, so absence of that event never proves the request is abandoned. The bounded timeout reports `PENDING` when no review or terminal answer arrives. `requested=yes` reports that the request was accepted rather than that a round is coming. An accepted request can sit unpicked, printing the same digest as one about to be served. So a driver reading that field as progress is waiting on evidence it does not hold. After a timeout carrying it, rerun `wait` for another bounded interval by default, because the request may still be active. Where a second bounded wait times out as well, read the pending set. In that case, clear it only where no human or team reviewer is requested alongside the bot. That is because the clear replaces that set rather than adding to it, and nothing restores a request it drops. A stall on a pull request that has a human or team reviewer requested goes to the maintainer instead. So does one still pending after the wait that follows a clear. The clear leaves the next `wait` nothing outstanding to defer to, so that run requests afresh. Its own auto-request line is what says so. That is because `wait` reads the reviewer's node id out of the repository's recent reviews, and polls without requesting where it finds none. The hub's `docs/pr-reviewer-reference.md` carries the mutation, and an agent seat can run it. By contrast, removing and re-adding the reviewer in the pull request UI is a step only the maintainer can take. This recovery replaces only the review request and never changes the effort setting. A `wait` ending `REQUEST_NOT_RECORDED`, exit 40, is a different state and takes none of this recovery. The request returned success and left neither a pending reviewer nor a review-request event. That is how an exhausted Copilot allowance has shown itself. So clearing and requesting again does not clear this state, and it goes to the maintainer.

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
     route its own case sets. Read the visibility live. Data no pushed commit holds is removed from the unpushed commits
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
