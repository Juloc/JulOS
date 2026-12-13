# Port list: fixes of the old JulOS

From step 2 of the move onto the base ([ON-BASE.md](ON-BASE.md)) the old JulOS (`src/`) gets **fixes only**, no new features. Every fix of the old code gets one line here, so it is not lost when the new JulOS replaces it (done by the root move, decision 105: the old `src/` is gone from the tree, see git history before it). A line is closed when the fix is ported (yes) or when the new code makes it unnecessary (say why).

| Date | Commit | What | Ported |
|---|---|---|---|
| 2026-12-07 | (to be filled in) | Thread "App-Verbindungen in JulOS absichern": its fixes to the app links (`Link/AppLinkEndpoints.cs`, `AppKeyEndpoints.cs`, `AppInstallEndpoints.cs`) must be ported in step 4 | partly (step 4 S1 to S3: the rules of the old links and install codes are carried into `next/` (decisions 32 to 36); the thread's own commit is still "to be filled in", so compare its list with the decisions before closing this line) |
