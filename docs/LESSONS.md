# Lessons

Mishaps that happened once and must not happen again (rule C-19). Three lines each: what happened, why, what prevents it now.

## 2026-12-01: a read-only reviewer switched the main checkout

- **What:** a review agent told to work "read-only" ran `git checkout --detach` in the main checkout of the repository while builders and the chief were using it. It switched back to `dev` itself; nothing was lost.
- **Why:** "read-only" was read as "don't edit files", not "don't change the checkout"; it wanted to look at a branch's files.
- **Now:** every review brief says: read other branches with `git show <ref>:<path>`, `git diff` or their worktree; never `checkout`, `switch`, `reset`, `stash` or `worktree add` in the main checkout.

## 2026-12-02: commits with a private mail address are public

- **What:** three commits of 2026-11-29 (b3eea37b, f1e66cd5, 4321c0c5) carry the owner's private mail address as author; the first two reached `main` with 0.34.1, the third reached `dev`. Found by the release check of 0.35.0. History is not rewritten (C-09); the address stays visible in this public repository.
- **Why:** those commits were made before the noreply identity was set in this repository and globally (it was set on 2026-11-29); the release check of 0.34.1 did not look at authors.
- **Now:** the noreply address is set globally and in the repository; every release checks `git log --format=%ae origin/main..main` before the push (the release skill does).
