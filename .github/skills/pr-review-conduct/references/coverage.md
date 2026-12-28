# Reading Coverage of the Current Head

The detail behind Merge Gate item 2 in `SKILL.md`, which "this item" means throughout. Read it
when the digest shows the head as anything but covered, prints a `refusal=`, or `merge` refuses as
`CHECKS_PENDING`. Read it too before attesting a promotion, or merging one that reads
`coverage=none`. Every other item number is one of that gate's.

## Which Route Covers a Head

The review policy can hand a head to a local pass, by default on a pull request into a branch
other than the default. Such a head can carry an attested local pass instead, `coverage=local` in
the digest. That holds where the whole review history is in view and no round on record states
partial coverage. A policy that waits on no Copilot round drops that condition. That is a Copilot
that is off, ungated, or past its cap. No refusal or pending request on the head then stands
against the attestation either, since no round is coming to settle it. A promotion re-reviews
content its feature pull requests already carried. So under the hub's default review policy, the
hosted review runs once per change, at the promotion. There a pull request into the default
branch, a promotion among them, always carries a Copilot round on its head. A repository's own
`.github/agent-policy.json` can move, cap, or hold that round until the head's checks pass.
`pr_review.py` applies it, so follow the digest and the exit code rather than this paragraph's
default.

`pr_review.py` reads coverage into the digest's `coverage=` field, and only partial coverage is an
exit code, `42`. That is a head round stating partial, or a head round reading `UNKNOWN` beside an
earlier partial round. So is a head with non-refusal rounds, none stating coverage, beside one.

## File Tables

A round covering the head that states full coverage satisfies this item where no other head round
reads `UNKNOWN` or partial. Where none states any, a round covering the head whose own file table
names exactly the changed files covers it, `coverage=table`. That is the reading a Copilot round
at Balanced review effort gives. Where no round covering the head carries a table of its own, the
newest round that does stands in as `coverage=carried:table`. Its table has to name exactly the
changed files. The bound is that file set rather than file recency. The carry exists for a later
head that changed those files and drew a round with no table of its own.

Either table may leave out an added, modified, renamed, or deleted file with no changed line, such
as a binary. That holds while some changed file has one. A table row noted as possibly not
reviewed does not cover its file, and nor does a row that says nothing readable. A table with such
a row for a changed file stands in for nothing, and the digest names the noted rows. An attested
local pass covers that head.

A head owed a Copilot round may carry a table of its own.
The newest one then has to name exactly the changed files. On a develop -> main promotion, a file
that only green Dependabot bumps changed is taken out of that comparison. The head reads
`coverage=dependabot`, which satisfies this item, where that covers every changed file or the
table names the rest. A table stands in only where no Copilot round on the pull request, on any
commit, states partial coverage. So a pull request that ever had a partial round goes to the
maintainer.

## An Attested Pass on a Head Owed a Copilot Round

The review policy owes a Copilot round to some heads, by default those of a pull request into the
default branch, a promotion among them. On such a head a file table stays the first route to this
item. An attested local pass covers it instead, `coverage=local`, only where no Copilot round
covering it states coverage or carries a table of its own. A table with a noted row that otherwise
matches is the exception. No file table may already stand in, since a carried table is read
first. That pass runs at the `frontier` tier over the whole diff against the pull request's base,
`main...develop` on a promotion. It holds only where no round on record states partial coverage
and the whole review history is in view. No refusal on the head may stand against it. A spent cap
waives none of these here, since a Copilot round already covers the head. A head round whose own
table names other than exactly the changed files keeps this route closed, since that table says
what Copilot read. So does a head no Copilot round covers yet, since that round is still owed.

The maintainer adopted one exception as a standing rule. It applies to a develop -> main promotion
whose newest head round's own table names only changed files, and not all of them. There the
attested pass still covers the head, `coverage=local`. It does so where each file that table
leaves out was read on the develop pull request that last changed it. That read is an attestation
of that pull request's merged head against `develop`. A Copilot round on that head whose table
names the file also counts, where that round names no finding at all. A noted row names nothing
there. A round on that pull request stating partial coverage withdraws that table's read, though
not an attestation's. A file only green Dependabot bumps changed, or one with no changed line,
need not be named, as above. `pr_review.py` reads this exception.

## Advisory Reviewers

The coverage this item requires is Copilot's, an attested local pass, or the green
Dependabot reading "File Tables" describes, and CodeRabbit and Qodo are advisory. That is because the hub's
`docs/pr-reviewer-evaluation.md` "Status" names Copilot the incumbent and says no candidate is a
required reviewer. An advisory reviewer's absence blocks nothing, while its findings owe item 3
exactly as Copilot's do.

A review of the head it has started and not finished is not an absence. While a CodeRabbit or Qodo
check on the head has neither passed nor failed, `merge` refuses as `CHECKS_PENDING`, whatever the
merge state reads. `wait` holds an attested head then too. A reviewer whose newest output is a
rate limit posted since the check began posts no review, so its check holds nothing. The
registration grace is not an absence either. A CodeRabbit or Qodo reviewer asked by comment
registers its check only after the ask. The grace runs 90 seconds from the latest of the head's
push, its last check settling, and its newest trusted review ask. A hosted reviewer's own check,
Copilot's included, never counts as that settling. A trusted ask is one from an owner, member, or
collaborator. The grace ends early once a CodeRabbit or Qodo check that did not conclude `SKIPPED`
begins at or after that ask. Where the review policy covers neither bot on the base, the grace
opens only after a trusted ask. While the grace is open, `merge` refuses as `CHECKS_PENDING`, on a
line naming when it ends. `wait` holds an attested head then too.

A CodeRabbit or Qodo check can read `success` over a rate limit, and a rate limit is not coverage
of the head. `pr_review.py`'s `review_on_head` names Copilot's own coverage specifically, not "no
review of any kind covers this head". An advisory reviewer carrying the exact head under
`other_reviewed`, with an empty review body and no new threads, is not a missing review. It is its
own ordinary "reviewed, nothing to flag" shape.

## Refusals

A refusal is not coverage, so this item stays unsatisfied under one, and the loop clears it
where it can. A file-count refusal is cleared by splitting the pull request. A refusal saying
every changed file is in Copilot's default review exclusions says nothing about the content, and
no round follows it. The attested local pass covers that head where the review policy hands it to
a local pass. By default that is a pull request into a branch other than the default. Where none
can, it goes to the maintainer, `wait` exiting `41` as `REVIEW_EXCLUDED_FILES_ONLY`. `pr_review.py
wait` exits `41` on every other refusal and quota state no local pass covers, its `status=` line
naming which. The digest's `refusal=` field carries a refusal on this pull request.

`refusal=QUOTA` or `refusal=ERROR` means the pull request's newest Copilot review is an
account-quota refusal or an error refusal read as a possible quota hit. That review can sit on
this head or an earlier one. Where the review policy hands heads to a local pass, by default off
the default branch, an attested later head clears it, `coverage=local`. One on this head clears it
too where the policy waits on no Copilot round. Otherwise nothing the loop does clears it, which
is the case the Copilot bullet in `references/missing-reviews.md` states. An error refusal whose `RUN
LOG READING` line says transient is the exception. `wait` re-requests it once and exits `30` while
that request is pending. A second error refusal in a row, or a re-request made with no round
answering it, reads as possible quota. A held head exits `41` as `COPILOT_ERROR_TRANSIENT`, its
request waiting on `--request`. `status=COPILOT_QUOTA_EXHAUSTED_REPO_WIDE` is that same account
state read from the reviewer's activity elsewhere when this head carries none of its own. A
refusal holding across several heads with no cause its body names reaches it the slower way. That
exit is `wait`'s alone. `status` exits 0 over a refusal, carrying it as `refusal=` in the digest
line instead. So reading `status`'s exit code as the absence of a refusal would falsely satisfy
this item on the exact state it exists to catch. That is where the unsatisfied item goes to the
maintainer. The coverage the other reviewers gave that head is read rather than counted, and named
to the maintainer. The maintainer's permission under item 5 is what allows the merge. Item 2 is
never waived, and a merge over an unsatisfied one is theirs to authorize.

## A Promotion With No Coverage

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
