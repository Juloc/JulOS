# Lessons

What went wrong in this app, so it happens once (DOC-06). Three lines each: what happened, why, what prevents it now. Read this and `base/LESSONS.md` before work. Nothing private (SEC-06).

## A post is a page of its own: nothing was loaded for it (step 4)

- What happened: the sheet of an approval chose the dangerous or the routine Allow from the data its `Load` had read, and the level page chose the direction of a change the same way; the first post crashed with a null reference, found by the first test.
- Why: `PageRunner` makes a new page object for a post and runs `Post` WITHOUT `Load` (`Load` runs only to show the page again after a failed post).
- Now: a `Post` reads nothing from fields that `Load` sets. When the service knows (the danger of a request, the level a client has), the post asks the service and follows its refusal code (`tool.needs_proof`, `tool.not_narrower`). A test posts every form of the page.
- Night 13 Dec: a builder's last commit was pushed without a build because devq had no slot, and a trailing comment swallowed code (CentrePage). Why: "unverified, re-run it" was reported as done. Now: a builder commits nothing it has not at least built (`dotnet build`, seconds, no devq slot needed).
