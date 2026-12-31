# Reading a File Claim That No Comment Settles

The reads behind two bullets of `SKILL.md` "Grouping and File Claims". Read it when a branch in
flight has no claim comment, or when a live group needs a file a parked group claims. Read it too
when a parked group resumes. A quoted section name that is no heading here is one in `SKILL.md`, unless another
file or skill is named beside it.

## A Branch With No Claim Comment

**A branch no claim comment covers still has to yield a file set.** The maintainer's own
worktree and a hand-driven task's branch are in flight and carry no claim comment. So
reading only the comments records them as holding nothing. That is the collision the file claims
exist to prevent rather than the absence of one. The exception is the branch of an open
conflicted-promotion cut. "Grouping and File Claims" excludes it, so it claims no
file and none of these reads is run for it. Read any other such branch itself. This read
lists what it has committed:

```sh
set -o pipefail
git diff --name-only --no-renames -z "origin/<base>...<branch>" |
  while IFS= read -r -d '' path; do printf '%s\n' "$path"; done
```

For a registered worktree, this read lists what it holds uncommitted:

```sh
set -o pipefail
git -C "<worktree>" status --porcelain --no-renames -z --untracked-files=all |
  while IFS= read -r -d '' entry; do printf '%s\n' "${entry#???}"; done
```

Both reads are NUL-delimited, since plain output quotes an unusual path. Each splits that
stream in the shell with `read -d ''`, as the baseline cleanup in "Dispatching a Worker" does,
and prints one path per line. Take each path from those lines, never from the raw stream. A
tool display that drops the NUL bytes shows two paths as one string that matches no claim. A
read that exits non-zero is unavailable rather than empty. With `--no-renames`, a rename lists its source path as a
deletion of its own.
`<base>` is the `baseRefName` of the branch's pull request where it has one, and `develop`
otherwise. That is because `repo-worktree` "The Base Branch" lets a task branch from `main`. Read against
`develop`, a `main`-based branch can list files it never touched, which errs toward a collision
rather than a miss. `develop` itself is always read against `develop`, even while a promotion pull
request gives it the base `main`. Where
any read it needs is unavailable the set is unknown rather than empty, and an unknown set collides with
every group. So ask the maintainer what that branch holds, per "Raising a Blocked Question".

## A File a Parked Group Claims

**A file a parked group claims can pass to a live group**, which then need not wait for it. It
passes only where the parked branch, read live, holds no commit touching that file. After
`git fetch --prune origin`, run `git log --full-history --format=%H "origin/<base>..<ref>" -- "<file>"`, with `<base>` as
"A Branch With No Claim Comment" gives it. Run it for `<branch>` and for `origin/<branch>`, whichever exist. Run it with `git -C "<clone>"`
for `<branch>` in a standalone clone the claim comment names, too. Each exiting 0 and printing nothing is that read.
It reads commits rather than that section's net diff, so an edit the branch later reverted still holds the file. The `--full-history` flag keeps a merge from hiding a side-branch commit it resolved back out. A merge of `<base>` into the branch can list too, which errs toward keeping the file with the parked group.
The parked branch's checkouts must also hold no uncommitted change to the file. They are the worktree
`git worktree list --porcelain` shows holding `<branch>`, and any standalone clone the claim comment names.
So `git -C "<checkout>" status --porcelain --untracked-files=all -- "<file>"` exits 0 and prints nothing in each.
A non-zero exit, or no ref to read, is a read that cannot be made. A read
that cannot be made keeps the file with the parked group. Record the pass on the parked group's claim
comment, keeping its `**Backlog burndown claim` opening. Add a line opening with
`**Passed (<date>):**` that names the file and the receiving group's issues. A file
such a line names is no longer that claim's. When the parked group resumes, the seat running "The
Round" steps 1 to 3 predicts its file set again. It verifies that set as any prediction is verified.
Once it verifies, that seat rewrites
the claim comment with that set and drops each `**Passed` line. A promotion fix takes a
parked holder's file whatever its branch holds, per "The Promotion Boundary" step 5.
