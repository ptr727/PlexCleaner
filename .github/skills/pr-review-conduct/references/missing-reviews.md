# When a Review Does Not Arrive

The detail behind "Which Reviewers a Repository Actually Has" and "Expected review loop" in
`SKILL.md`. Read it when a reviewer posted a skip or a rate-limit notice, or posted nothing. Read
it too when a bounded `wait` timed out, or ended `REQUEST_NOT_RECORDED`. Merge Gate items are in
`SKILL.md`.

## What a Reviewer's Output Says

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
  differs by reviewer. It can be a review with an empty body, the shape "Advisory Reviewers" in
  `references/coverage.md` calls ordinary. A CodeRabbit clean pass can leave no review object at all. It then shows only in
  CodeRabbit's summary comment, as a line saying no actionable comments were generated. That line
  counts only where the commit range the summary's review details print ends at the current head.
  So read the reviews and the comments both, since either can hold the third case.
- **Copilot's absence blocks where no local pass stands in, and is answered elsewhere.**
  Merge Gate item 2 requires Copilot's own coverage of the current head. Where the review policy
  hands the head to a local pass, by default off the default branch, an attested local pass stands
  in for it. "Expected review loop" step 3 is where a missing one is answered, on the terms stated there. A refusal naming the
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

## A Request That Stalls

A pending effort-labeled request can complete without a `copilot_work_started` timeline event, so
absence of that event never proves the request is abandoned. The bounded timeout reports `PENDING`
when no review or terminal answer arrives. `requested=yes` reports that the request was accepted
rather than that a round is coming. An accepted request can sit unpicked, printing the same digest
as one about to be served. So a driver reading that field as progress is waiting on evidence it
does not hold.

After a timeout carrying `requested=yes`, rerun `wait` for another bounded interval by default, because the
request may still be active. Where a second bounded wait times out as well, read the pending set.
In that case, clear it only where no human or team reviewer is requested alongside the bot. That
is because the clear replaces that set rather than adding to it, and nothing restores a request it
drops. A stall on a pull request that has a human or team reviewer requested goes to the
maintainer instead. So does one still pending after the wait that follows a clear. The clear
leaves the next `wait` nothing outstanding to defer to, so that run requests afresh. Its own
auto-request line is what says so. That is because `wait` reads the reviewer's node id out of the
repository's recent reviews, and polls without requesting where it finds none. The hub's
`docs/pr-reviewer-reference.md` carries the mutation, and an agent seat can run it. By contrast,
removing and re-adding the reviewer in the pull request UI is a step only the maintainer can take.
This recovery replaces only the review request and never changes the effort setting.

A `wait` ending `REQUEST_NOT_RECORDED`, exit 40, is a different state and takes none of this
recovery. The request returned success and left neither a pending reviewer nor a review-request
event. That is how an exhausted Copilot allowance has shown itself. So clearing and requesting
again does not clear this state, and it goes to the maintainer.
