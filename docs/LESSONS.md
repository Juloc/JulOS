# Lessons

Mishaps that happened once and must not happen again (rule C-19, DOC-06). Three lines each: what happened, why, what prevents it now. Read this and `base/LESSONS.md` before work. Nothing private (SEC-06).

## 2026-12-01: a read-only reviewer switched the main checkout

- **What:** a review agent told to work "read-only" ran `git checkout --detach` in the main checkout of the repository while builders and the chief were using it. It switched back to `dev` itself; nothing was lost.
- **Why:** "read-only" was read as "don't edit files", not "don't change the checkout"; it wanted to look at a branch's files.
- **Now:** every review brief says: read other branches with `git show <ref>:<path>`, `git diff` or their worktree; never `checkout`, `switch`, `reset`, `stash` or `worktree add` in the main checkout.

## 2026-12-02: commits with a private mail address are public

- **What:** three commits of 2026-11-29 (b3eea37b, f1e66cd5, 4321c0c5) carry the owner's private mail address as author; the first two reached `main` with 0.34.1, the third reached `dev`. Found by the release check of 0.35.0. History is not rewritten (C-09); the address stays visible in this public repository.
- **Why:** those commits were made before the noreply identity was set in this repository and globally (it was set on 2026-11-29); the release check of 0.34.1 did not look at authors.
- **Now:** the noreply address is set globally and in the repository; every release checks `git log --format=%ae origin/main..main` before the push (the release skill does).

## 2026-12-02: the disk of the development machine ran full

- **What:** builders left about 90 headless-browser profiles (about 110 MB each, some 10 GB) and probe stacks in the scratchpad and in Docker; the disk ran full, the Claude app and its timers, loops and build agents stopped, and the owner's services on that machine were down.
- **Why:** every screenshot or browser check started Chromium with a fresh `--user-data-dir` in the scratchpad and nobody deleted it; C-08 looked at load and memory before heavy work, not at the disk.
- **Now:** every brief says: delete browser profiles and temp folders right after use, check `df -h /` before builds, browsers and tests, stop above 85 %; the chief runs an hourly disk guard and removes probe stacks (containers, images, volumes) when a task ends (C-21).

- **2026-12-03, an architecture choice without asking.** The chief put the UI Designer up as static files behind nginx, alone, because the owner had said "deploy it yourself". He was angry when he saw an nginx error page. Prevention: "do it yourself" covers the work, never the choice of shape; a new container, server type or stack is asked first (memory ask-before-architecture), with the family default (a base app) as the recommendation.

- **2026-12-11, a phone desk called done without looking at it.** The phone home screen went live with identical icons, cut-off names and no way to move an icon; the owner found it at once.
- **Why:** the Claude browser pane had lost its sign-in, so nobody looked at 375 px; green tests and a review were taken as enough (C-10).
- **Now:** when the live page cannot be opened, the change is looked at in a local start app or the walkthrough pictures at 375 px and wide, light and dark, before anyone says done; gestures are tried with synthetic touch in the browser pane.

- **2026-12-11, `pkill -f` killed its own shell.** `pkill -f "StartApp.dll"` and `pkill -f "tools/check.sh"` matched the command line of the shell that ran them, so the command itself died (exit 144).
- **Why:** `-f` matches every process whose full command line contains the pattern, the calling shell included.
- **Now:** stop a process by its PID (`pgrep -f ... | grep -v $$`, or remember the PID when starting it), never `pkill -f` with a pattern that is also in the command.

## A post is a page of its own: nothing was loaded for it (step 4)

- What happened: the sheet of an approval chose the dangerous or the routine Allow from the data its `Load` had read, and the level page chose the direction of a change the same way; the first post crashed with a null reference, found by the first test.
- Why: `PageRunner` makes a new page object for a post and runs `Post` WITHOUT `Load` (`Load` runs only to show the page again after a failed post).
- Now: a `Post` reads nothing from fields that `Load` sets. When the service knows (the danger of a request, the level a client has), the post asks the service and follows its refusal code (`tool.not_narrower`; `tool.needs_proof` is gone since 13 Dec, base decision 575). A test posts every form of the page.
- Night 13 Dec: a builder's last commit was pushed without a build because devq had no slot, and a trailing comment swallowed code (CentrePage). Why: "unverified, re-run it" was reported as done. Now: a builder commits nothing it has not at least built (`dotnet build`, seconds, no devq slot needed).
- 15 Dec: `AgentLinkTests.Removing_the_agent_or_deleting_the_machine...` was red on GitHub twice (a 500 instead of a redirect) and green locally. Why: an agent's hello locked its `agents` row and then the `hosts` row, while deleting a host locks `hosts` and then cascades to `agents`. When both ran at once, Postgres broke the deadlock and the delete answered 500. Now: the hello writes the host row first, in the same order as the delete. Two writes that touch the same rows take their locks in one order.
- 19 Dec: a merge commit carried a conflict marker (only the first files of `git status` were read), and another merge ran in the same command line as the check, so it went in on a verdict that read "red" (a run GitHub had cancelled). Both were caught before anything went live. Why: the result was not read before the next step. Now: after a merge, `git grep -l '^<<<<<<< '` is empty before the commit, and a branch goes into `dev` only through `tools/merge-dev.sh` of the agent rules, which merges nothing without a green check of that exact commit (CLAUDE.md rule 11).
