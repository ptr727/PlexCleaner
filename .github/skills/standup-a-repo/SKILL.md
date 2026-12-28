---
name: standup-a-repo
description: >-
  Drives STANDUP.md's procedure for taking a ptr727/ProjectTemplate fleet repo from nothing (or a
  partial state) to operational against the fleet ground truth, run from a hub checkout for a
  named target repo the maintainer is standing up. Use this whenever asked to stand up, create,
  bootstrap, or onboard a new fleet repo, or to onboard a new repo type. Needs a hub checkout and
  a target repo, new or partially started, to mean anything, so it does not usefully trigger
  inside an already-operational downstream repo's own session with no hub checkout present, that
  case is resync-a-repo for drift or check-this-repo for a self-check instead. Triggers
  even when the request sounds like "just copy the template over" or "spin up a quick repo,"
  because skipping the ordered signing, branch, and instruction-set steps below is exactly how a
  repo ends up unsigned, unrecoverable, or authored against unknown rules.
---

# Stand Up a Repo

## Why this exists

STANDUP.md's own section order exists because several of its steps close a window that cannot be
reopened cheaply. Commit signing has to be correct before the first commit. The long-lived
branches have to exist before any standup commit lands on one. The instruction set has to be
carried before anything else is authored against it. This skill exists so that order survives
contact with a real, time-pressured standup instead of depending on an agent remembering to run
each gate unprompted. It is a driver over STANDUP.md, not a replacement for it. Read STANDUP.md
itself for the full text of every step, the onboarding-a-new-repo-type procedure, and the
cold-start self-test.

## Before starting

Read STANDUP.md section 0A first. Nothing in this procedure creates the GitHub repository or
installs its App. Each is an outward-facing write that needs the maintainer's explicit permission
and inputs. Only the maintainer can supply a repository-scoped secret's value file, which section
4 reads to set both secret stores. So hand that checklist over before step 1 rather than
discovering the gap partway through. A repo with no remote is not partially stood up, it is not started, and only the
maintainer can supply what section 0A lists.

## Apply, in order

1. **Signing, before the first commit.** STANDUP.md section 0: verify, never set, the inherited
   `--global` commit identity and signing configuration, and the host tool floors via
   `python3 scripts/host_gate.py`. The window closes at the first commit, since a repo committed
   under the wrong identity or unsigned cannot be cleanly repaired afterward.

2. **Branches, before the first standup commit.** STANDUP.md section 0B: create `main` and
   `develop` empty, off one signed empty root commit. Then run each later target-repository step on a feature
   branch off `develop`. Never commit standup work directly onto `develop`. `non_fast_forward` on
   both branch payloads, or the missing blocking rule on an operational repo's `develop` ruleset,
   makes that mistake either unrecoverable or silently unprotected. Point `origin` at the
   repository once it exists. Push `main` and `develop` before step 6, since `scripts/carry.py`
   needs `origin/develop`. The fleet's agent-safety kit refuses a commit, a push, and a
   `git checkout -b` in the primary checkout a fresh `git init` makes. So in a session running
   it, the branch block and the seed push are the maintainer's hand-over. Once the repository
   exists, hand the maintainer section 0B's block through `git branch develop`. Read its
   identity and signing output per step 1 before anything is pushed. Then hand over
   `git remote add origin "<url>"` and `git push -u origin main develop`. Wait for the push to
   land. Then create the feature branch as a linked worktree with
   `git worktree add -b "<feature-branch>" "<path>" develop`. Later work on the target repository runs there. Hub commands run from a clean hub checkout.

3. **Classify and catalog.** STANDUP.md section 1: resolve the repo's type(s) against `AUDIT.md`
   section 2, then write or repair its `registry/repos.json` entry and confirm it with
   `spec/validate.py`. The entry and its `SHORT_NAME_PINS` pin are hub edits, so they land
   through a hub pull request into `develop`. The entry describes the repo as the standup pull
   request delivers it, so any `driftNote` about content not yet live starts with `Planned:`. Step 6 waits for it to merge, since `scripts/carry.py`
   refuses a repository the fetched hub's registry does not hold.

4. **The instruction set, before authoring anything.** STANDUP.md section 1A. An existing
   repository that `docs/eol-lf-rollout.md` "Per-Repo Conversion" says needs a line-ending
   conversion lands that conversion first, as its own merged pull request. In that case, the feature
   branch from step 2 is cut again from `develop` after that pull request merges. A `branch:`
   audit finding naming paths `develop` is behind on calls for a re-level of `develop` before
   the conversion, per STANDUP.md section 1A. So does a hand comparison
   showing `main` content `develop` lacks, for a finding too large to classify or a path changed
   on both branches. Then carry
   `AGENTS.md`, `GOVERNANCE.md`, `CODESTYLE.md`, `WORKFLOW.md` and `AUDIT.md`, adapted rather
   than cloned for the ones that describe a repo, plus `.markdownlint-cli2.jsonc` and
   `cspell.json`. A downstream `AUDIT.md` is the short, repository-scoped form that says how the
   repository reaches the hub for its audit and configuration check. Write it from
   `catalog/snippets/configs/AUDIT.md`, filling each placeholder `spec/files.json` declares for it.
   No `CLAUDE.md` is carried, since Claude Code reads `AGENTS.md` itself.
   Read `CODESTYLE.md` and the `GOVERNANCE.md` documentation-style rules before writing any repo
   content of your own, the same window-closes shape as signing in step 1.

5. **Capture the source, if one exists.** STANDUP.md section 1B, only when the repo's content
   replaces a live external system. In that case, capture it and verify the capture against the source before
   anything is scaffolded from it. The reason is that the source is not under version control and cannot be
   re-derived once it stops serving.

6. **The baseline files.** STANDUP.md section 2: copy every `spec/files.json` entry whose
   `appliesTo` matches the repo's selector set, adapted rather than cloned. An entry declared
   `verbatim` for the whole file, such as `CONTRIBUTING.md`, is copied unchanged. Also choose
   `version.json`'s version floor deliberately rather than propagating the template's. Carry
   `AGENTS.md`'s skill-dependency pointer paragraph in this same step, as one more verbatim unit
   and not a separate pass. The paragraph names `scripts/skills_install.py` and where
   the fleet's Skills live. `RESYNC.md` places the
   same carry requirement on a repo already stood up.

7. **The workflows.** STANDUP.md section 3: implement the Actions `WORKFLOW.md` requires for the
   repo's type, reusing `catalog/snippets/workflows/` as the reference implementation rather than
   inventing a shape.

8. **Secrets first, then the pull request, then settings and rulesets.** STANDUP.md section 0B
   step 5 sets this order. First, per STANDUP.md section 4, confirm the remote and the GitHub
   repository agree, before any `configure.sh` run. Then run
   `repo-config/configure.sh apply "<owner>/<repo>" release --secrets-only` (substitute
   `operational` for an operational repo) from the hub at `main`. Use the hub at `develop` instead
   while the repo's registry entry has merged there but not yet reached `main`. It sets only the
   secrets, because the pull request's first CI run needs them (a Docker build's credential step
   exits 1 without them). Then open the standup pull request into `develop`. Wait for its first CI
   run to report the required check. Then run
   `repo-config/configure.sh apply "<owner>/<repo>" release --checkout "<feature-checkout>"`
   (substitute `operational` for an operational repo) from the same hub checkout. Never run it
   from a hand-built or carried copy. It idempotently reconciles the repo to the full committed
   configuration, the secrets included. It runs after that first run so the required check exists
   before a ruleset binds it. The `<feature-checkout>` is the top level of the target repository's
   checkout holding the standup's feature branch. There `apply` also writes the agent policy
   files, `.github/agent-policy.json`, `.coderabbit.yaml`, and `.pr_agent.toml`. It never commits
   them, so commit them to the standup pull request by explicit path and push. Where the repo is public, the first public-interaction limit follows
   `STANDUP.md` section 4's pilot-first rule. Then run the same command's `check` subcommand. A
   non-zero exit there is reported drift or an incomplete check, and the second does not
   establish drift for what it left unchecked. Its causes include `uv` missing on the host, a
   transport error, and a file reported unreadable rather than missing. Resolve the cause and
   rerun `check` until it answers. Then review what it reports. It reads the agent policy files
   from `main`, which receives the pull request's copies only at a later promotion. So step 9's
   `check --ref develop` is the policy-file check that must pass, not this one. The
   pull request then merges, squashed, and step 9 follows.

9. **Verify with the audit.** STANDUP.md section 5: run `AUDIT.md` end to end. The repo is stood
   up only when it passes for its type, or a hub-committed `reports/<repo>/audit.md`
   plus an issue tracks its residual deltas. `AUDIT.md` section 8 defines `<repo>` there.
   The report lands through a hub pull request of its own into `develop`. That pull request also
   rewrites each `Planned:` `driftNote` in the entry to the present tense, or removes it. The
   audit flags `planned` and `yet` there as pending work. Once the standup pull request has merged
   into `develop` and before the promotion that carries it to `main`, verify with
   `spec/audit.py --branch develop "<repo>"` and
   `repo-config/configure.sh check "<owner>/<repo>" release --ref develop`. A carried file
   matching the hub's `develop` but not `main` is an advisory that clears at the next hub promotion.
   A copy that also matches a past `main` revision stays stale drift. The standup's first report
   may come from that `--branch develop` run, per `AUDIT.md` section 8. It quotes the run stamp
   naming the override and states that a re-audit at `main` is owed. That re-audit, after the
   promotion, replaces it. An issue tracks the owed re-audit until it lands.

## Onboarding a new repo type

When a repo matches no existing type in `spec/project-types.json`, that is a type to onboard, not
a repo to force into the nearest existing one. STANDUP.md's "Onboarding a New Repo Type" section
covers the manifest additions (`spec/project-types.json`, `spec/files.json`, `spec/secrets.json`,
`spec/scope-model.md`, `spec/type-model.md`, and the `registry/repos.schema.json` target enum for
a new publish destination). It also covers the cold-start self-test, which proves the result usable by a
context-free agent, not just by the one that wrote it.

## Ship it

One target-repository pull request per standup, beside the hub pull requests steps 3 and 9 name.
It is branched from `develop` per step 2 above, into `develop`, never a direct push to a
protected branch. While its instruction set is partial, a partly
stood-up repository takes this same shape. That is any re-level and conversion pull requests,
then one standup pull request.
`RESYNC.md` section 6 applies once the set is whole. Close the review loop, per the `pr-review-conduct` skill,
before asking the maintainer for merge permission. The maintainer merges, the agent drives to
green and stops.
