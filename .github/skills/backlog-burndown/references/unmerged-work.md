# Disposing of Work No Pull Request Merged

The checks and commands behind `SKILL.md` "Cleanup Is the Orchestrator's" and "Bounding the Wait on
a Worker". Read it before acting on an abandoned group, on a worker confirmed gone, or on a
standalone clone with no merged pull request. A quoted section name that is no heading here is one
in `SKILL.md`, unless another file or skill is named beside it.

## An Abandoned Group

**The orchestrator discards an abandoned worker's uncommitted edits.** `git-commit-conventions`
lets a command discard work only on the developer's explicit instruction. The maintainer gives it
for this one case through this skill. It reaches the orchestrator as the maintainer's own
invocation, but a worker only as another agent's message. So a worker told to
abandon its branch reports its worktree path and ends without discarding anything. The
orchestrator waits until the dispatch mechanism reports that the worker has ended, per "Bounding
the Wait on a Worker". It then reads a live `git worktree list --porcelain` for a linked worktree,
an entry other than the first, whose `branch` line names the claimed branch. Where one exists, it
runs `git -C "<path>" reset --hard` and then `git -C "<path>" clean -fd`, `<path>` being that entry's
`worktree` line. It discards nothing in any other tree. Where none exists and the worker reported
or recorded no standalone clone, nothing is discarded and the group is stopped for the maintainer
per "Raising a Blocked Question". A standalone clone follows "A Standalone Clone". The
branch's commits stay for the branch check that follows.

An abandoned group, and a dead worker's clean tree, have no merged pull request for
`repo-worktree`'s verify-before-removing step to read. So that step gives way here to a check of
what it exists to establish, that nothing unmerged is being thrown away.
The orchestrator records the local tip with `git rev-parse "refs/heads/<exact-branch>"`.
After `git fetch origin develop`, `git merge-base --is-ancestor "<tip>" refs/remotes/origin/develop` must exit `0`, and the worktree must be clean by `repo-worktree` "Listing and Cleanup"'s hand-removal read.
Where both hold, the worktree and local branch are removed by hand, since `cleanup` needs a merged pull request to read.
The removal is `git worktree remove "<exact-path>"`, then `git update-ref -d "refs/heads/<exact-branch>" "<tip>"`.
That delete refuses only where the branch has moved off the tip the is-ancestor check judged, so it discards nothing that check did not clear.
Spell `<exact-path>` out from the filesystem root, as `git worktree list` prints it.
`git branch -d` would not agree with that check, since it judges a branch with no upstream against `HEAD`, and the fetch does not advance local develop.
Where `git config --get-regexp '^branch\.<exact-branch>\.'` prints anything, `git config --remove-section "branch.<exact-branch>"` then removes the tracking `git branch -d` would have removed.
A refusal stops the group for the maintainer per "Raising a Blocked Question".
Where the branch was never pushed, the orchestrator records the release once both succeed.
It edits the group's claim comment, and the issue returns to the ranking.
Where it was pushed, the orchestrator also deletes the remote branch, since `cleanup` needs a merged pull request to read.
That is the one remote delete this skill types by hand.
The delete runs only where two more checks hold.
The remote tip, read live with `git ls-remote --exit-code origin "refs/heads/<exact-branch>"`, equals the recorded tip.
And no open pull request uses the branch as its head or its base.
`gh pr list --head "<exact-branch>" --state open --json number --jq length` prints `0`, and so does the same command with `--base`.
The delete is `git push origin --delete "<exact-branch>"`, an outward-facing write bound by `GOVERNANCE.md` "Repository Boundaries and Write Safety".
So it names the exact branch, takes every identifier from a live read, and keeps its output unsuppressed.
The orchestrator then reads the ref back with `git ls-remote --exit-code origin "refs/heads/<exact-branch>"`, and only its exit `2`, no matching ref, confirms the delete.
Only after that confirmation is the release recorded on the claim comment, and the issue then returns to the ranking.
Where any check fails or the delete is not confirmed, the claim is kept and the group is stopped for the maintainer per "Raising a Blocked Question".
Where a confirmation fails for an abandoned group, cleanup stops there and the group is stopped for the maintainer.
That stop is per "Raising a Blocked Question", since past that point removal discards work.
A dead worker's clean tree whose branch fails the check is retired alone instead, per "A Worker Confirmed Gone".
Where a pushed branch still heads or bases an open pull request, what goes to the maintainer names that pull request.
A worker still live, a promotion fix included, keeps its worktree until it ends and its group's cleanup runs.

## A Standalone Clone

**A standalone clone holds its branch alone**, since the base clone does not register it. So the
base-clone commands in "An Abandoned Group" do not reach it, and deleting the clone deletes its local branch too.
The orchestrator finds it under the temporary root the brief named, by the recorded name. A later
run that named another root cannot find it, so its group goes to the maintainer. The
abandoned-worker discard does not run there, so a dirty abandoned clone goes to the
maintainer.
The clone must be clean by `repo-worktree` "Listing and Cleanup"'s hand-removal read, and its tip is read with `git -C "<clone>" rev-parse "refs/heads/<exact-branch>"`.
A clone retired alone, its branch left standing, also needs that tip to equal the remote tip, read
live with `git -C "<clone>" ls-remote --exit-code origin "refs/heads/<exact-branch>"`. The remote then holds the
only copy of the branch. A clone removed with its branch and no merged pull request instead needs
`git -C "<clone>" merge-base --is-ancestor "<tip>" refs/remotes/origin/develop` to exit `0` after
`git -C "<clone>" fetch origin develop`. Its branch, where pushed, then takes the abandoned-group
remote checks, delete, and confirmation first. Where the checks hold, the orchestrator then
deletes the clone's exact directory, per `repo-worktree` "Listing and Cleanup". It also removes the
recorded name from the claim comments. A clone removed with its branch and no merged pull request
has its release recorded once the directory is gone. A clone retired alone keeps its claim. Where
any check fails, the clone is left exactly as it stands and the group is stopped for
the maintainer per "Raising a Blocked Question". The one exception is a dead worker's clone failing
only the is-ancestor check, which takes the retire-alone checks instead.

## A Worker Confirmed Gone

A worker confirmed gone can have died before creating any checkout. Then no entry in a live
`git worktree list --porcelain` names the claimed branch, and the claim comment records no
standalone clone. Where the branch exists nowhere either, `git branch --list "<branch>"` printing
nothing and `git ls-remote --exit-code origin "refs/heads/<branch>"` exiting `2`, the worker left
nothing behind. The orchestrator records the release on the claim comment, and the issue returns
to the ranking. Where the branch exists anyway, or a read cannot be made, the group is stopped
for the maintainer per "Raising a Blocked Question". A claim comment naming a clone the
orchestrator cannot find under the temporary root the brief named is never released here. Its
group is stopped for the maintainer, as "A Standalone Clone" stops one whose clone it cannot
find.

Once a worker that created a checkout is confirmed gone, its worktree decides what follows. A standalone clone recorded
on the claim comment is that worktree, retired or removed per "A Standalone Clone".
Where that fails, the group stops there and no fresh worker is dispatched.
A worktree is judged clean or dirty by `repo-worktree` "Listing and Cleanup"'s hand-removal read.
**A clean one** is cleaned up as an abandoned group's is, per "An Abandoned Group".
That procedure confirms the branch carries no commit that is not already on develop before anything is removed. A worker that
committed its fix and then died leaves a clean tree standing over commits develop has never seen.
So that check is what separates the two. It holds, and once that procedure releases the claim,
the issue returns to the ranking to be dispatched on a new branch. It
fails, and the branch holds the dead worker's work. So the worktree alone is retired, per
"Cleanup Is the Orchestrator's". The branch, its claim, and any pull request it heads stay
standing. A fresh worker is then dispatched on that same branch to finish the drive, in the dead
worker's slot. That is the retire-then-dispatch shape "Raising a Blocked Question" uses. It happens
once per group, so a second worker dying on that branch stops the group for the maintainer instead. **A dirty one is left
exactly as it stands**, and the group is stopped for the maintainer per "Raising a Blocked Question". What goes
to the maintainer names the worktree and what is uncommitted in it. The orchestrator does not commit that work, hand the tree to a
replacement to commit, or remove it, per `GOVERNANCE.md` "Repository Boundaries and Write Safety".
Where the dead worker's branch still heads an open pull request, what goes to the maintainer names that pull request.
