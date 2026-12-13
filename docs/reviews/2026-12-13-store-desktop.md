# Review 2026-12-13: store-desktop

A Fable reviewer, then a Fable verifier that tried to refute each finding. Only confirmed findings are in 2026-12-13-FIXES.md.

## SD-01 (medium, confirmed)

`src/JulOS/Service/Store/ChangeInstalled.cs:33` UninstallApp revokes the link (and through the link hook deletes the app's entry at the AI app over HTTP) BEFORE it asks the docker app. The class comment promises 'one transaction: when the docker app refuses, the link stays', but the AI entry removal is an outbound call that a rollback cannot undo (LinkHooks.ChangedAsync -> RemoveEntryAsync -> IAiEntries.DeleteAsync).

**Scenario:** Owner presses Uninstall for a store app that has the right 'ai'; the docker app is unreachable or answers install_busy / not_installed. RevokeByIdAsync + NotifyChangedAsync already deleted the entry at the AI app; then DockerAppException -> error result -> the transaction rolls back. JulOS now shows the app as linked with ai_remote_id pointing to an entry that no longer exists: the app's AI key is dead although nothing was uninstalled. Fix direction: ask the docker app first (it needs no write), revoke afterwards.

**Verifier:** Traced. ChangeInstalled.cs:33-34 runs RevokeByIdAsync + NotifyChangedAsync before the docker call at line 39. The hook LinkHooks.ChangedAsync (Logic/Links/LinkHooks.cs:98-101) calls RemoveEntryAsync, which does the HTTP delete IAiEntries.DeleteAsync at once. On DockerAppException the service returns an error and base/src/Base.Service/RequestScope.cs:229-230 rolls back: the key, the sign-in client and ai_remote_id are back, but the entry at the AI app is gone. Reachable for every store app linked with the right 'ai' (StoreRules.CodeFor gives it when the AI app is connected) whenever the docker app is unreachable or refuses (install_busy, not_installed, system_app). Nothing in between stops it.

## SD-02 (medium, confirmed)

`src/JulOS/Service/Store/ReadStore.cs:38` 'Linked' on the store list is only true when the newest row of the app has kind 'install'. A reinstall writes a newer row with kind 'reinstall' (same origin, link untouched), so the app loses its 'linked' badge after every reinstall although LatestSql computed linked = true.

**Scenario:** App installed by the store and linked -> owner presses Reinstall -> row kind='reinstall' becomes the latest -> StorePage.State shows 'installed' instead of 'linked' from then on (also when the reinstall failed and the app still runs linked). The condition should exclude only kind 'uninstall'.

**Verifier:** Traced. Reinstall (ChangeInstalled.cs:76) writes a row kind='reinstall' with the origin of the last install, so LatestSql computes linked=true for it. ReadStore.cs:38 then demands last.Kind == "install", so StoreApp.Linked is false and StorePage.cs:29 no longer shows the 'linked' badge. The comment on line 37 only wants to exclude an uninstall. No other place corrects it.

## SD-03 (low, confirmed)

`src/JulOS/Service/Store/ChangeInstalled.cs:31` The uninstall finds the link to revoke only by the origin of the app's last store install (any state, also a failed one), without checking that the link at that origin belongs to this app (l.app_id). A link of ANOTHER app that now lives at that origin is revoked.

**Scenario:** App A was installed (or tried, failed) by the store at host h1; later app B is installed at h1 and linked; A is installed again outside the store (directly at the docker app, other host), so the catalog shows it installed. Owner uninstalls A in the store: LastOriginAsync gives https://h1, the query matches B's connected app, B's key is revoked, its sign-in client blocked and its sessions ended. The app-id fallback is only used when the origin is null.

**Verifier:** Traced, narrow. StoreStore.LastOriginAsync takes the origin of the newest kind='install' row in any state. The query in ChangeInstalled.cs:29-32 then matches by a.origin alone; l.app_id is only used when the origin is null. InstallApp does not check that an address belonged to another app before, so app B can be linked at A's old origin. It needs A to be installed again outside the store (otherwise the docker app answers not_installed and the transaction rolls back, though B's AI entry is still deleted through SD-01). Severity low is right.

## SD-04 (low, confirmed)

`src/JulOS/Pages/Store/InstallProgressPage.cs:42` I18N-01: raw codes are put into visible text. The page sub passes row.Kind ('install' / 'reinstall' / 'uninstall') as the value of {kind} in 'store.job_sub = {kind}: {app}', although the texts store.kind.* exist; line 54 prints the docker app's raw addressState code in brackets.

**Scenario:** German owner opens the progress page of an uninstall: the sub line reads 'uninstall: <App>' and the address fact reads '<address> (pending)' or whatever code the docker app sent, in English, on a German page.

**Verifier:** Traced. InstallProgressPage.cs:42 passes row.Kind as the value of {kind}; Say only calls h.T(key, values) (base/src/Base.Ui/Components.cs:22-25), values are not translated, and store.job_sub is '{kind}: {app}' in de.txt and en.txt. The texts store.kind.* exist and are used correctly on line 51. Line 54 appends the raw addressState of the docker app (DockerAppClient.cs:128, any string up to 500 characters). The rule is real: I18N-01 in the repository's CLAUDE.md, point 7.

## SD-05 (low, confirmed)

`src/JulOS/Pages/Store/InstallProgressPage.cs:21` Free texts of the outside server reach pages although StoreRules.KnownCodes and DockerAppException state that 'a text of an outside server never reaches a page': the step detail (line 21), the warnings (line 59) and the 'blocked' reason on InstallPage.cs:47 are printed as the docker app sent them (escaped, up to 500 characters each, not translated). Either the comment or the behaviour is wrong (I18N-01).

**Scenario:** The docker app reports a step detail or a warning in English (or any text a compromised docker app chooses): it stands verbatim on the owner's German page of the store, e.g. a misleading instruction inside the trusted JulOS frame.

**Verifier:** The behaviour is as described: DockerAppClient.Text takes any string up to 500 characters; step detail (InstallProgressPage.cs:21), warnings (line 59) and 'blocked' (InstallPage.cs:47) are printed escaped but untranslated. That contradicts the sentence 'a text of an outside server never reaches a page' at StoreRules.cs:36 and the comment on DockerAppException. Limiting note: the StoreStore class comment calls the steps 'the docker app's own words', so showing them looks deliberate; the comment in StoreRules is about refusal codes. It is an inconsistency plus an I18N-01 deviation, not an injection (output is escaped). Low is right.

## SD-06 (low, confirmed)

`src/JulOS/Pages/Store/InstallProgressPage.cs:49` The failure notice is the same for every kind of job: 'store.failed.other' says 'The job failed. The docker app took the app back', which is wrong for a failed uninstall or reinstall (the app is still there). In addition a failed uninstall leaves the app running but unlinked (the link was revoked and committed with the row), and the store offers no way to link it again (Reinstall sends no code by design).

**Scenario:** Owner uninstalls an app, the docker app's job fails halfway: the page says the docker app took the app back, the list shows the app 'installed' (not linked), people can no longer sign in to it, and the only store actions are Reinstall (no link) and Uninstall again.

**Verifier:** Traced. InstallProgressPage.cs:49 uses store.failed.other for every kind; the text (en.txt/de.txt:481) says the docker app took the app back, which fits only a failed install. Second part also holds: UninstallApp commits the revoke together with the row once the docker app accepted the job; if the job later fails (InstallPoll -> SaveJobAsync state 'failed'), nothing restores the link. Reinstall sends hubLink null, so the store cannot relink; only uninstall again and a fresh install, or the app's own connect outside the store.

## SD-07 (low, confirmed)

`src/JulOS/Logic/Store/StoreStore.cs:69` GiveUpAfter (3 hours) is documented as ending 'a job that never ended' as timeout, but the poll (src/JulOS/Workers/Store/InstallPoll.cs:33, adjoining area) applies it only when the docker app could NOT be asked (job is null). A job the docker app keeps answering without an outcome never times out.

**Scenario:** The docker app's job hangs (answers GET /installs/{id} with no outcome for days). The row stays state='running' forever; StoreStore.RunningAsync(app) stays true, so Install, Reinstall and Uninstall of that app are refused with store.busy and the store has no way to end the row.

**Verifier:** Traced. Workers/Store/InstallPoll.cs:33: gone = 'timeout' only when job is null, that is when the docker app could not be asked. When JobAsync answers without outcome, SaveJobAsync keeps state 'running' (ended=false) forever. StoreStore.RunningAsync(app) then blocks Install, Reinstall and Uninstall with store.busy; no service ends a row by hand. This contradicts the class comment of InstallPoll ('one that never ended as timeout'). It needs a hanging job at the docker app, so low.

## SD-08 (low, confirmed)

`src/JulOS/Service/Store/StoreErrors.cs:12` Dead code: StoreErrors.NoLink (and its texts err.store.no_link in en.txt/de.txt:532) is used nowhere. On line 19 a doc comment for IsOwnerSql was left above OwnerAndConfigAsync (two summaries on one method, none on IsOwnerSql). ReadStore.cs:20 also selects 'origin' in the Latest query and never reads it.

**Scenario:** No runtime effect; leftover of an earlier uninstall design (refusal when the store did not know the link) that the app-id fallback replaced.

**Verifier:** Checked by grep: StoreErrors.NoLink occurs only at its definition (StoreErrors.cs:12) and its texts at Texts/en.txt:532 and de.txt:532; no test uses it. StoreErrors.cs:19-20 has two summary comments on OwnerAndConfigAsync, the first belongs to IsOwnerSql on line 30. ReadStore.cs:20 selects origin (column 4) and reads columns 0-3 and 5 only. No runtime effect.

## SD-09 (low, refuted)

`src/JulOS/Service/Store/InstallApp.cs:51` The check 'only a link the store made is replaced' looks at live[0] only, of a query without ORDER BY; and no database rule keeps two jobs of one app from running (store_installs has no unique index on app where state='running', the RunningAsync check is a plain read in the transaction).

**Scenario:** (a) Two live connected apps share the origin (one by the store, one by consent): depending on row order the install passes with Replace=true and its code may replace the owner's own link. (b) Two different sessions of the owner (each with its own proof) post Install for the same app at the same moment: both pass RunningAsync, both issue a code and start a job at the docker app; only the docker app's own install_busy stands in the way.

**Verifier:** (a) is not reachable: base/src/Base.Accounts/Migrations/006_connect.sql:17 has a unique index on connected_apps (lower(origin)), and app_links has connected_app_id as primary key (Migrations/006_app_links.sql:11). The query can give at most one row, so live[0] without ORDER BY is safe. (b) is true as stated (Migrations/007_store.sql has no unique index for running rows, RunningAsync is a plain read), but leads to no wrong result: the docker app allows one job per app and refuses the second with install_busy, and then InstallApp returns an error and the transaction with the second code and row rolls back. The code comment at StoreStore.cs:47 names the docker app as the lock. An optional hardening would be a partial unique index on store_installs (app) where state = 'running', not a defect.
