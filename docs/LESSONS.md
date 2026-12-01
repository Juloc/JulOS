# Lessons

Mishaps that happened once and must not happen again (rule C-19). Three lines each: what happened, why, what prevents it now.

## 2026-12-01: a read-only reviewer switched the main checkout

- **What:** a review agent told to work "read-only" ran `git checkout --detach` in the main checkout of the repository while builders and the chief were using it. It switched back to `dev` itself; nothing was lost.
- **Why:** "read-only" was read as "don't edit files", not "don't change the checkout"; it wanted to look at a branch's files.
- **Now:** every review brief says: read other branches with `git show <ref>:<path>`, `git diff` or their worktree; never `checkout`, `switch`, `reset`, `stash` or `worktree add` in the main checkout.
