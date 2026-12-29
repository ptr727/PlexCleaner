# Contributing

This file covers how to raise an issue, who writes the changes, and how AI is used here. The same file is in each of the maintainer's public repositories that take outside issues. Anything specific to this repository is in its [README][readme].

## Questions, Bugs, and Ideas

The README's [Questions or Issues][readme-questions] section says what this repository takes. Use issues for bugs. Where Discussions are on, use them for questions and ideas.

- **Search first.** Read the open and closed issues, and any Discussions, since yours may already have an answer.
- **Raise one topic per post.** Two unrelated problems are two issues.
- **For a bug, say what you did, what you expected, and what happened.** Include the version or image tag, how you run it, and the exact error text or log lines.
- **For an idea, start with the problem.** Say what you are trying to do before you propose a design.
- **Report a security problem privately.** Use **Report a vulnerability** on the repository's Security tab, never a public post.

The maintainer decides what gets worked on and when. An issue or an idea may wait, or be closed without a change.

## Never Post Private Data

Everything you post here is public, and editing it later does not remove the original. Take these out of text, logs, and screenshots first:

- Passwords, API keys, tokens, and any other secret.
- Names, email addresses, account numbers, and other personal details.
- Host names and public addresses of your own systems.

Replace each one with a made-up value, such as `server.example.com`.

## Who Writes the Changes

Only collaborators and the repository's own bots open pull requests. GitHub refuses one from any other account.

If you have an idea that needs code, raise it as you would any other idea, and describe the approach. You may link to a branch in your own fork as an example. If the idea is accepted, a collaborator writes the change here. Saying that you are working on an issue does not reserve it.

## How AI Is Used Here

Much of the older code in the maintainer's repositories was written by hand. New code and workflows make use of AI in a safe and responsible manner.

AI coding agents write much of the new code, tests, and documentation, under the maintainer's direction. They also review changes and may reply to issues from the maintainer's account. They follow the rules in [AGENTS.md][agents] and [GOVERNANCE.md][governance].

The maintainer is responsible for what is merged and released, whoever or whatever wrote it.

An issue written with AI is welcome, and it is held to the same standard as any other:

- **Say that an AI wrote it**, and that a person asked for it and read it.
- **Report only what was observed.** Include the command and its output, or the steps that show the problem.
- **Mark a guess as a guess.** A likely cause that nobody checked is not a finding.
- **File one issue per cause.** Never file a batch of speculative findings.
- **Keep it short.** Give the problem, the evidence, and the effect.

An issue that ignores this may be closed without a reply.

## What a Pull Request Needs

This section is for collaborators, and for the agents working for them.

- **Start from `develop` and target it.** A change reaches `main` when `develop` is promoted, unless the maintainer asks for an urgent fix there.
- **Make one change per pull request**, with tests for the behavior it adds or fixes.
- **Say how it was checked.** State what ran, what it showed, and what was not run.
- **Pass every required check**, and never weaken a check to pass it.
- **Answer every review comment** with a fix, the evidence for declining it, or a link to the issue that records it. Only the maintainer decides to leave a real problem as it is.
- **Get the maintainer's approval before anything merges into `main`.** Passing checks and AI reviews do not replace it.

Updates opened by the repository's own bots, such as dependency bumps, are the exception. They may target `main` directly, and they may merge without that approval once their checks pass.

<!-- Repo -->
[agents]: ./AGENTS.md
[governance]: ./GOVERNANCE.md
[readme]: ./README.md
[readme-questions]: ./README.md#questions-or-issues
