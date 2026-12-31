---
name: repo-worktree
description: >-
  Mandates and mechanizes task isolation in ptr727/ProjectTemplate fleet repos: every task, a
  continuation included, creates its own git worktree on its own feature branch before its first
  file edit, based on the branch work starts on (develop unless the task is explicitly about
  main-only content, never a tool's default), with a standalone-clone fallback only when the
  executor cannot write the worktree location or its Git metadata and no approval grants it. Also
  covers the fleet layout, preparing hooks in the new tree, and listing and removing worktrees. Use
  this whenever about to create or edit files in a fleet repo, whenever starting or resuming a task,
  whenever the task's branch is already checked out in a shared checkout, and whenever creating,
  listing, or removing a worktree. Triggers even when the session was launched in the primary
  checkout or the change looks like a one-line fix, because two sessions sharing one checkout once
  committed each other's uncommitted files.
---

# Repo Worktree

## Why This Exists

Two agent sessions once ran concurrently in the same primary checkout, on the same feature
branch, neither knowing the other was in the tree. One session's commits swept in the other session's uncommitted files. So two commits landed carrying work their subjects never mention,
committed by a task that never saw it. No rule fired at the moment it was violated, which is the first file edit. The reason is that the commit-time and review-time skills all run after a sweep has already
happened. This skill is that missing task-start surface. `GOVERNANCE.md` "Repository Boundaries
and Write Safety" keeps the isolation law and wins on any disagreement, and the mechanics below
are this skill's own content.

## The Mandate

- **Every task isolates into its own worktree before its first file edit.** All new work begins
  by creating a unique worktree (or clone) on its own feature branch. The primary checkout is
  the maintainer's own surface, so a session launched there isolates before writing rather than
  after noticing contention.
- **An operational repository's live checkout is the exception.** There the standard is a
  direct commit in place on `develop`, in the checkout its consumer uses, per the
  `branching-and-release-model` skill. A worktree stays available and is never required. The
  host write guard allows the in-place commit only where the repository's
  `.github/agent-policy.json` on `main` lists the checked-out branch. Staging stays by explicit
  path, and reset, stash, clean, and a pathspec checkout stay denied there.
- **A continuation re-isolates.** A session resuming prior work finds its branch already checked
  out somewhere and naturally resumes there. That instinct is the hazard, because a branch sitting checked out in a shared tree is exactly how two sessions end up in one checkout. Create a
  fresh worktree for the continuation and check the branch out there.
- **The moment is the first file edit, not the commit.** By commit time another task's
  uncommitted work can already be swept into the staging area, so isolating late protects
  nothing. Reading anywhere is fine, and the worktree exists before the first write.
- **Someone else's tree stays theirs.** A branch that changes when nothing you did changed it means another task is live in that tree. So does an edit of yours reverted with no conflict. The response is to stop rather than to re-apply the edit, per `GOVERNANCE.md` "Repository
  Boundaries and Write Safety".
- **A worktree does not use `git stash`.** The stash is one list per repository, `refs/stash`,
  shared by every worktree, so a `git stash pop` in one worktree can pop another task's entry. A
  task copies work in progress to a scratch directory of its own instead. A task authorized to
  commit can commit it on its own branch.

## The Base Branch

Base the worktree on the branch work starts on for the repository's model, not on whichever
branch a tool defaulted to. GitHub's own "default branch" setting reads `main`, but on every fleet workflow model work starts on `develop`. So a worktree defaulted to "the default branch"
lands on `main` and silently misses everything merged to `develop` but not yet promoted. Branch
from `develop` unless the task is explicitly about `main`-only content, per `GOVERNANCE.md`
"Branching Model". Fetch immediately before creating and base on the remote ref, because a clone
is whatever it last fetched rather than the branch it names.

The base clone is a fetch source, not a place to do task work. `fetch` and `worktree add` run against it for that purpose. Outside the steps below, nothing else mutates its working tree, index, or HEAD while a task is in progress. While a task is in progress and outside those steps, never `checkout`, `pull`, `reset`, `commit`, or any
other such command. The steps are "Listing and Cleanup"'s own terminal step and "Creating a
Worktree"'s return of the base clone to its own working branch. That return applies where a continuation finds the task branch checked out there. That distinction is the one a real incident missed. In that incident, an agent reused a primary checkout as the working directory itself rather than only as the source a
worktree is created from. On a machine carrying the hub's agent-safety install, Claude Code also
makes this a mechanical stop for most of that list. `merge --ff-only`/`pull --ff-only` stay exempt even there. So does a `checkout <ref>`/`switch <ref>` naming exactly one positional that resolves as a ref, with no force flag and no `--` separator. That is the shape this
skill's own steps below run. A `checkout -- .` or a `switch -c <new>` is denied, not being that shape.
Prose remains the only enforcement for a non-Claude-Code agent, for a machine without that
install, and for the shapes the hook itself exempts.

## Creating a Worktree

The fleet layout convention keeps every base clone and every in-flight task visible in one
place:

```text
~/repos/<Repo>                          base clone, on its default/working branch
~/repos/worktrees/<Repo>-<task-slug>    one worktree per in-flight task, own branch
~/repos/upstream/<owner>-<repo>         clone of a repo under another owner, not a fork
```

The top level carries no owner segment because everything in it is the fleet owner's own, an
original repo and a fork alike. A fork is named `<upstream-owner>-<upstream-repo>` at fork time, so a fork of `acme/core` is `acme-core`. Its name identifies the upstream project and stays
unique in the flat namespace without an owner segment of its own. A repository adopted as the
owner's own work rather than kept as a fork is detached from its parent. That repository keeps a plain name, `widget` rather than `initech-widget`, since it no longer tracks anything upstream.

A clone of a repository under another owner is neither of those. Flattening one collides rather than merely reading oddly. The reason is that `acme/core` joined the way a fork is joined **is** the fork's name, `acme-core`. Reduced instead to a bare `core`, `acme/core` names no project and collides with the next
`core` cloned from any other owner. Those clones live one level down under `upstream/`, named by
that same join, so `upstream/acme-core` sits beside the fork it would otherwise land on. The
segment states the relationship rather than the owner, so a reference checkout is told from a
working repo without a `git remote` call. Also, the names under `upstream/` never compete with the flat
namespace above. The join is ambiguous in the abstract, since a hyphen in either half means
`acme-labs/core` and `acme/labs-core` produce one name. The join is kept anyway because it is the fork convention's own join. The ambiguity is inherited from the flat namespace above rather than introduced here. The ambiguity surfaces at clone time as a directory that already exists, where the
second clone takes a hand-picked name. A worktree off one of them keeps the flat worktrees path
under the same name, `~/repos/worktrees/<owner>-<repo>-<task-slug>`. Contributing a change from
such a clone is never a push out of it. Fork the upstream first, per the `upstream-contribution-workflow` skill. That fork's own clone then belongs in the flat
namespace above, under the name this one already has.

```sh
git -C ~/repos/"<Repo>" fetch origin develop
git -C ~/repos/"<Repo>" worktree add ~/repos/worktrees/"<Repo>-<task-slug>" -b "<task-branch>" origin/develop
```

The registered worktree above is the normal path. It keeps the task visible in `git worktree
list`, the fleet worktree directory, and IDE worktree discovery. It also leaves the task in a
durable location the maintainer can inspect after the agent session ends.

Before running that command, inspect the executor's active write boundaries. A linked worktree
requires write access to each of these locations:

- the intended `~/repos/worktrees/<Repo>-<task-slug>` worktree directory
- the base clone's `.git/worktrees/` administrative directory, which holds the index and locks

A writable worktree directory does not make the administrative directory writable. When the
executor has an approval mechanism, request scoped approval for the standard `git worktree add`
command. A declared sandbox boundary is the reason to request that approval, not by itself the
reason to skip the registered worktree.

Use the standard layout when both locations are writable or the executor approves the scoped
write. When approval for the worktree path is unavailable or denied, create a standalone clone
under a writable temporary root. Name it `<temporary-root>/<Repo>-<task-slug>`, fetch immediately,
and create the task branch from `origin/develop`. On Claude Code that clone needs a grant of its
own before its git steps will run, per the paragraph below. So ask for both together rather than
meeting the second after the clone exists. A standalone clone keeps its worktree and Git
administrative directory under the same writable root. It therefore supports edits, explicit-path
staging, commits, and branch updates without sharing the base clone's index.

On Claude Code, a standalone clone is structurally a primary checkout to `gh-write-guard.py`'s own
rule 6 test. Like a primary checkout, the clone has `--git-dir` equal to `--git-common-dir`, since it is not a linked worktree of anything. So the hook denies the git commands this fallback exists to run. Its rules classify git
and gh commands only, so a plain file edit is never denied there and only the git steps need the grant. A compound command is judged whole, though, so an edit chained to a denied git write does
not run either. That grant is `GH_WRITE_GUARD_ALLOW_PRIMARY_CHECKOUT`, the same escape hatch
`host-setup/agent-safety/README.md` in the hub already documents as its requirement 6. That path is not a repo-relative link, since it is hub-local and not carried into every fleet repo. The
maintainer sets it before the session starts, and an agent cannot set it for itself. That is because the guard reads it from the environment the session was launched with. The guard never reads it from an inline `VAR=x` prefix or an `export` the agent runs. So ask for it rather than trying to set it mid-session. This
fallback is exactly the narrow, already-approval-gated case that grant exists for.

A temporary standalone clone is a degraded handoff, not an equivalent location. The base clone
does not register it, `git worktree list` does not show it, and an IDE opened on the base clone
does not discover its changes. The maintainer must navigate to it manually, and the operating
system may reap it as temporary data. State the absolute path as soon as the fallback is chosen
and again in the closing message or report. A handoff issue names the clone by its directory name, per "Listing and Cleanup". Do not present work there as ordinarily reviewable from the primary
workspace.

The `~/repos/"<Repo>"` path is the convention layout, and a machine not yet migrated passes its actual primary clone instead.

```sh
TASK_ORIGIN="$(git -C ~/repos/"<Repo>" remote get-url origin)"
git clone --no-checkout "$TASK_ORIGIN" "<temporary-root>/<Repo>-<task-slug>"
git -C "<temporary-root>/<Repo>-<task-slug>" fetch origin develop
git -C "<temporary-root>/<Repo>-<task-slug>" switch -c "<task-branch>" origin/develop
```

Do not use a linked worktree under the temporary root when the base clone's Git metadata is
read-only. If an existing linked worktree must be kept, index operations require the executor's
scoped approval for that administrative path. Use the standalone clone only after the standard
registered path and its approval route are unavailable.

A continuation attaches the task's existing branch rather than forking a fresh one:

```sh
git -C ~/repos/"<Repo>" fetch origin "<task-branch>"
git -C ~/repos/"<Repo>" worktree add ~/repos/worktrees/"<Repo>-<task-slug>" "<task-branch>"
```

When the base clone holds only the remote-tracking ref, the same command creates the local branch
tracking `origin/<task-branch>` through git's ordinary checkout guessing. So a fresh clone needs
no separate branch setup. Git refuses to attach a branch that is already checked out somewhere else. That refusal is the mandate working, since the branch sitting checked out in a shared
tree is the hazard the continuation rule exists for. `git worktree list` names the checkout
holding it and prints the base clone first, and what to do there depends on which checkout that is.

The base clone holding it is the case "The Base Branch" excepts. Judge its tree by the
hand-removal read in "Listing and Cleanup". When it is clean, return it to its own working
branch, `git -C ~/repos/"<Repo>" checkout develop`, and then create the worktree. Stop when it is not clean, because a dirty shared checkout is the signal that another
task may be live there.

A previous session's own worktree holding it is retired rather than switched. It normally sits at
the very `~/repos/worktrees/<Repo>-<task-slug>` path the command above wants, so `worktree add`
aborts on the existing directory whatever its branch is. Remove it when it is clean by the
hand-removal read in "Listing and Cleanup". Stop when it is not, because a dirty tree there may be uncommitted work. `backlog-burndown` calls this
retire-then-dispatch and cites this skill for it.

A machine not yet migrated to this layout still isolates exactly the same way, since the mandate is the isolation rather than the path. Create the worktree beside whatever layout the machine
has, and note that the base clone may live elsewhere than `~/repos/<Repo>`.

## Agent-Specific Worktree Tools

Provider-specific mechanics stay separate from the general creation procedure above:

- **Claude Code:** its `EnterWorktree` tool acts only on an explicit instruction from the user or
  project instructions. Given a `name`, it creates the worktree under `.claude/worktrees/` and
  bases it on the GitHub default branch. Both differ from the fleet path and base. Create the
  worktree with `git worktree add`, then attach with `EnterWorktree` `path:`, not `name:`.
- **Codex:** no provider-specific creation override applies. Use the general `git worktree add`
  procedure above. Its host-specific writable-root setting lives in `docs/host-setup.md` "Agent
  Worktree Access".
- **opencode:** no provider-specific creation override applies. Use the general
  `git worktree add` procedure above.

## Preparing Git Hooks

A new worktree holds tracked hook configuration but not every generated hook runtime. Prepare
the hooks immediately after creating or attaching the worktree, before the first commit. A
shared `core.hooksPath` value does not make generated files such as `.husky/_/husky.sh` appear
in the new tree.

- **Husky.Net:** When `.husky/pre-commit` sources `.husky/_/husky.sh`, the local .NET tool
  manifest declares Husky.Net, and `git config core.hooksPath` already reads `.husky`, run
  `dotnet tool restore`, then `dotnet husky install` from the worktree root. That generates the
  runtime in this tree and writes `core.hooksPath` back to the value it already holds. Where the
  setting reads anything else, the install would change it for every checkout, so the
  linked-worktree bullet below applies. In a standalone clone, whose config and hooks are its
  own, run `python3 hub_fetch_run.py scripts/enable_hooks.py` from the clone root. It runs the
  same commands but refuses a `core.hooksPath` naming another directory.
- **Python pre-commit:** When `.pre-commit-config.yaml` exists, check for the hook the new tree
  will run before installing anything, from the worktree root, with
  `h="$(git rev-parse --git-path hooks)/pre-commit"; test -x "$h" && grep -q '^# File generated by pre-commit' "$h"`.
  It passes only on an executable hook carrying the framework's own header. Any other executable
  there is not the gate this bullet is about. In a linked worktree with no
  `core.hooksPath` set, that path is the base clone's shared hooks directory. So such a hook already there is the one every checkout runs, and the step is done. Where none is present in a linked
  worktree, the bullet below applies. In a standalone clone the hooks directory is the clone's
  own, so run `uv tool install pre-commit` once per host if not already installed. Then run
  `python3 hub_fetch_run.py scripts/enable_hooks.py` from the clone root. `pre-commit` is never a project dependency, so this is the same
  regardless of profile.
- **Never change a shared hook or its setting from a linked worktree.** A linked worktree is one
  where `git rev-parse --git-dir` and `git rev-parse --git-common-dir`, both run from the worktree
  root, print different paths. Its git config is the base clone's, and so is its hooks directory
  when no `core.hooksPath` is set. So an installer that changes either there changes it for every
  checkout of the repository, the maintainer's own included. Rewriting a setting to the value it
  already holds, as the Husky.Net step above does, changes nothing and is not this case. Switching
  installers is the same act, since `prek install` over a pre-commit framework hook moves the original aside and chains to it. That chaining has left every commit in every checkout failing on the
  chained script. A missing or wrong shared hook is put to the maintainer per `GOVERNANCE.md`
  "Communicating with the User", not repaired from the worktree. A dispatched worker hands it to
  its dispatcher in its report. An away run lists it in its end-of-run report under what needs
  the maintainer, per "Ending an Away Run" in `backlog-burndown`'s
  `references/away-mode.md`. The task does not wait for the
  repair, and CI stays the gate meanwhile. A wrong hook that refuses every commit
  stops the task at its first commit, reported the same way, since it is never bypassed. No agent repairs it by running an installer against
  the shared hooks directory or its setting, from any checkout. The maintainer repairs it by hand.
- **Repository override:** Follow a repository's explicit hook-setup instructions when they differ from these standard cases. The exceptions are the bullet above's. None of them
  may change a shared hook or setting from a linked worktree. None may repair a missing or wrong
  one from any checkout. Do not infer a replacement command from
  the language alone.

Treat hook preparation as worktree setup, not as recovery after a rejected commit. If setup
fails, report that boundary and fix the setup this tree owns, routing a shared hook as the
bullet above says. Never bypass the hook to make the commit succeed.
A commit-time `core.hooksPath` override, `git -c core.hooksPath="<dir>" commit`, is a bypass too,
since git then runs whatever that directory holds, and nothing where it holds nothing.

## Listing and Cleanup

- `git worktree list`, run in any checkout of a repo, names that repo's base clone and every
  worktree with its branch. On the convention layout, one `ls ~/repos/worktrees/` reads what is
  in flight across the whole fleet.
- **Cleanup after merge is the default terminal step.** Run it after a squash merge into `develop`. Run it again after a merge-commit promotion into `main`, unless the user explicitly says to retain a checkout or branch. A merge or release handoff is incomplete while finished task, conflict-resolution, installer, or release worktrees remain registered. A tree handed off, by a refusal reported as it stands or under the leave-first bullet below, is the exception.
- **Verify before removing.** A worktree or branch is removed only once live state proves it
  finished. For a pull request, that proof is its merged state and head SHA read from GitHub. That proof also requires the worktree to be clean and the local branch to be at that head or behind it. `cleanup` below checks that in code. A dirty worktree stops cleanup because force-removing it would discard work. A worktree holding only git-ignored files counts as clean, and removing it deletes them without asking, since `git status --porcelain` never lists them. So `cleanup` names each ignored entry before the removal that deletes it, and the sweep's report names them before `--apply`. A detached
  helper worktree needs no pull request, but its commit must be contained in the branch whose
  completed operation created it.
- **Leave a tree before removing it, or hand the removal off.** Claude Code's built-in removal
  check refuses to delete the shell's current directory, one of the session's working
  directories, or any directory above one. It also holds a target it cannot resolve statically,
  such as one that starts with a variable, for an explicit approval. Auto mode and a dispatched
  worker cannot give that approval. No permission or auto-mode rule lifts either, so never reach the delete through
  another tool. `cleanup` below deletes from a process of its own, which the check never sees. On
  Linux `cleanup` refuses a tree some live process has as its working directory, and names the
  process. That refusal is a backstop. It does not see a process whose directory this user may not
  read. It sees a Claude Code seat only where its session was launched
  in the tree or is running a command there. An idle seat that reached the tree any other way keeps
  no process in it, a dispatched worker between its calls included. `cleanup` deletes the tree
  under such a seat. On any other platform `cleanup` checks only its own directory. On Windows a
  tree another process stands in then fails to remove after the remote branch is already gone. So this bullet binds before
  `cleanup` runs as much as before a hand removal. Never end a process `cleanup` names unless this
  task started it. Report the refusal with the process it names, so that whoever receives
  it runs `cleanup` once that process has left. Which case applies depends on where each seat sits:
  - **A main session whose shell moved into the tree with `cd`.** Read `pwd`. Where it is the tree
    or inside it, change to a directory outside it in a call of its own. On Claude Code a main
    session's `cd` under a working directory carries to the next call.
  - **A session attached to the tree with Claude Code's `EnterWorktree`.** Only `ExitWorktree`
    with `action: "keep"` returns it to its original directory, and that tool runs only when the
    user asks. So an attended session asks the maintainer in a prompt whose option is to leave the
    worktree with `ExitWorktree` and `action: "keep"`. That answer is the request the tool
    requires. Where no maintainer answers, or the maintainer declines, the session hands the
    removal off as the next case does.
  - **A seat that cannot leave.** That is a session launched in the tree or below it, or one
    holding an additional working directory there. It is also a dispatched worker whose working
    directory resets there on every call, since its `cd` does not carry to its next call. Such a seat attempts no
    removal and runs no `cleanup` that would make one. It hands the removal off, naming the exact
    path and the command that removes it. A worker hands it to its dispatcher in its report, and a
    session to the maintainer.
  - **A dispatcher of work that ends in removing a tree that already exists.** The removal
    check guards only the seat that runs the delete, so a worker's `cleanup` can delete its
    dispatcher's directory. A dispatcher sitting in the tree therefore leaves it, or
    hands its removal off, before dispatching that work. It stays outside the tree until the
    worker returns. Every such brief states that the dispatcher is outside the tree, since a
    worker reading no such line hands the removal back. A tree the worker adds itself, such as a
    comparison baseline, needs no such line.
  - **A seat isolated in a tree of its own removing a different tree of the same repository.**
    It stays where it is and names its own tree as `<checkout>` in the hand-removal bullet
    below. Where the worktree-isolation layer still blocks the command,
    it hands the removal off as above.

  A dispatcher reports a tree a
  worker handed it unless it removes the tree itself. A tree
  handed off is named as left for the maintainer, in the session's closing
  message and in any handoff it writes. That naming carries every step the removal leaves, at each relay. Those are the exact
  path, the command that removes it, and the base clone's return to `develop` for a
  `develop`-headed tree. For a tree added over a standalone clone, they are also that clone's exact
  path, since the clone stays until the tree is gone. The clone's deletion is a step only where the
  clone itself is finished. The terminal step and its proof allow it to remain. A handoff is an issue, and a path can name the local account. So it carries no path and no command that holds one. It names a worktree by its branch and its repository-relative role, and a standalone clone by its directory name.
- **A pull request merged into `develop` is cleaned up by one command.** Run
  `uv run --no-project --script scripts/pr_review.py cleanup "<number>" --repo "<owner>/<repo>" --checkout ~/repos/"<Repo>"`
  from a hub checkout outside the worktree it removes, after the
  leave-first bullet above. `~/repos/<Repo>` is the repository's
  primary clone. That path is the convention layout, and a machine not yet migrated passes its actual primary clone instead. It reads the branch from the pull request and deletes the remote branch. It then
  removes every worktree holding the branch without force, deletes the local branch, and
  fast-forwards the base clone's `develop`. Its local refusals are decided before the remote delete. So a dirty worktree, an operation in progress, or a local tip the merge did not carry
  leaves everything in place. A re-check after the delete can still refuse where a concurrent
  session changed a tree in between. The refusal's output then names what was already deleted. Any exit
  other than `0` stops and is reported as it stands rather than finished by hand. The one exception is the submodule refusal the bullet below lets this task clear. The `git branch -D` and the remote delete have no auto-mode rule, so they go through `cleanup`. A worktree that git keeps because it holds a submodule's repository is removed by `cleanup` only once it proves nothing in it is lost. Each submodule must be clean, untracked files included. Every commit its refs and its `HEAD` reflog reach must also be in its own remote after a fetch. Otherwise `cleanup` keeps it and reports the submodule and why it is kept. For an unpushed commit that names the commit and what reaches it. Deleting the submodule's repository by hand can discard that commit, so the bullet below says what to do instead. Spell every `scripts/pr_review.py` call this skill prints as `pr-review-conduct` "Expected review loop" says. `cleanup` forwards to `scripts/pr_cleanup.py`, and
  `scripts/README.md` "`pr_cleanup.py`" in the hub holds the full contract. A conflicted
  promotion's branch, cut from `main` and merging `develop`, takes the same command, run on its
  pull request into `main`.
- **What no pull request `cleanup` takes covers is removed by hand.** That is a `develop`-headed
  promotion's worktree, a detached helper worktree, and a temporary standalone clone. Spell `<exact-path>` out from the filesystem root, as `git worktree list` prints it. Read
  `git -C "<exact-path>" status --porcelain --ignored --untracked-files=normal`. Any line not starting `!!` means the tree is not clean, so stop. Each `!!` line names an ignored file the removal deletes. Before removing the tree, leave it or hand its removal off per the leave-first bullet above. Then remove the exact path with `git -C "<checkout>" worktree remove "<exact-path>"`. `<checkout>` is another checkout of the repository the tree was added from. That is the seat's own tree where it is isolated in one of that repository, and otherwise the base clone or one of its worktrees. For a comparison tree added over a standalone clone it is that clone. There the base clone belongs to another repository, where the command fails with "is not a working tree". Claude Code's agent-safety auto-mode rule allows that command without `--force` or `-f`. It covers a tree the session or its dispatching run added, and never one `cleanup` refused. Build a comparison baseline or head tree as `git worktree add` over the clone the task already has. Prefer that to a second full clone. Before the status read above, delete each `??` path a comparison tree's NUL-delimited status lists, as `<exact-path>/<path>`, since the task created every one. That is `git -C "<exact-path>" status --porcelain --no-renames -z --untracked-files=all | while IFS= read -r -d '' entry; do case $entry in '?? '*) rm -- "<exact-path>/${entry#'?? '}" ;; esac; done`. An untracked file fails the status read. Then remove the comparison tree by that read and command. Where one old file is enough, add no tree. Read the file with `git show "$(git merge-base HEAD "refs/remotes/origin/<base>"):<path>"`, `<base>` being the task's base branch. A temporary standalone clone is instead deleted as the exact
  `<temporary-root>/<Repo>-<task-slug>` directory. First read `git -C "<exact-path>" worktree list`, since a tree added over the clone keeps its Git metadata there and `git worktree remove` cannot run once the clone is gone. Remove every other tree it names by the read and command above. An entry marked `prunable` is no such tree, since git no longer finds a checkout there. Where any other tree stays, keep the clone, and hand its deletion off with that tree's removal per the leave-first bullet above. Delete the clone in a command of its own, as `rm -rf -- "<exact-path>"` in a POSIX shell or `Remove-Item -LiteralPath "<exact-path>" -Recurse -Force` in PowerShell. Spell the path out from the filesystem root, `/` or a Windows drive letter, never from `~` or a variable. Confirm the directory is gone afterwards. Wherever the check still refuses it after leaving, hand it off per the leave-first bullet above. A named branch a hand-removed tree held is left for the
  sweep below. The sweep reads it as finished once `origin/main` or `origin/develop` contains it. `git branch -d` is no substitute, since it judges a branch with no upstream against `HEAD`. So it refuses one merged only into
  `main` while the base clone is on `develop`. Where that branch was pushed, its remote branch is
  reported to the maintainer for deletion, since no pull request `cleanup` takes covers it. Never delete `develop` after a promotion, since it is the permanent integration
  branch.
- **Return the base clone to current `develop`.** `cleanup` does this itself where the base clone
  is on `develop` or on the merged branch with no tracked changes. A base clone on the merged
  branch that it cannot switch is one of its refusals. One on another branch, or on `develop` with
  tracked changes or no fast-forward, exits `0` with `base=kept` on its `status=CLEANED` line.
  That line, and every hand removal, leaves this step to run. The step fetches and prunes `origin` and confirms the base clone is clean by the hand-removal read above.
  It then switches the base clone to `develop` when needed, and fast-forwards it with `git merge --ff-only origin/develop`. Where a `develop`-headed
  tree's removal was handed off, `develop` stays checked out there, and git refuses the switch.
  Leave the base clone on its branch then, as `merge-and-release` step 8 does. Report that
  whoever received the handed-off removal returns it to `develop` after removing that tree. Apart from that case, a completed promotion or
  release does not leave the base clone on `main`. Stop and report a dirty base clone or a
  non-fast-forward instead of switching or reconciling it.
- **What an interrupted or abandoned session left behind is swept.** Run
  `uv run --no-project --script scripts/pr_review.py cleanup --sweep --repo "<owner>/<repo>" --checkout ~/repos/"<Repo>"`
  from a hub checkout. That path is the convention layout, and a machine not yet migrated passes its actual primary clone instead. It fetches and prunes `origin` and writes nothing else. It reports each worktree and branch that is clean, idle past `--min-age-hours` (default 24), and provably
  finished. Adding `--apply` removes what the report lists through the same checks, the remote
  branch of a merged `develop` pull request included. The report reaches other sessions' finished
  work as well as this task's, so `--apply` runs on the maintainer's go-ahead. Its delete is
  unseen by the removal check. The report keeps a tree a live process stands in as `cwd-inside`,
  within the limits the leave-first bullet states. So a listed tree can still hold a live session. The request for that go-ahead says so, and names each tree this session handed off.
- **Prove the cleanup.** Finish with `git status --short --branch --untracked-files=normal` in the base clone and `git worktree list`. The expected result is a clean base clone at `origin/develop` and no worktree belonging only to the completed task. One handed off is the exception, and so is a base clone such a tree keeps off `develop`.
- A worktree that refuses removal is dirty, holds a submodule's repository, or has a live process standing in it, and force is not the fix. The leave-first bullet above covers the last. For the others, look at what is
  uncommitted in it first, by the hand-removal read above. Discarding uncommitted work runs only on explicit instruction,
  per the `git-commit-conventions` skill. Where it holds a submodule's repository, `cleanup` for the pull request that merged it names the submodule and what holds it. `cleanup --sweep` only lists such a worktree as `keep submodules`. So run that `cleanup` where a pull request merged the worktree's branch, and report the worktree to the maintainer otherwise. One refusal can be this task's own to clear: uncommitted changes in a submodule's tree. Commit that work on a new branch of the submodule's and push that branch only where the work is this task's. Its remote must also be under this repository's owner, and otherwise the refusal goes to the maintainer. The merged pull request still pins the submodule's old commit, so report the pushed branch and its repository to the maintainer as well. Never push to a permanent branch such as `develop` or `main`, or to a branch already merged upstream. Then return every submodule to the commit the worktree records, with `git -C "<worktree>" submodule update --checkout --recursive` run at the worktree's root, and run `cleanup` again. Report every other refusal to the maintainer with what it names. That covers a commit reached from a branch, from `HEAD`, or only from its reflog, and a tag. A branch's commit is often one a squash merge already landed upstream. It also covers a shallow submodule, a stash, a paused operation, and an embedded repository. It also covers a git directory named in place of a tree path, and the hand step a failed clear prints for the maintainer.
