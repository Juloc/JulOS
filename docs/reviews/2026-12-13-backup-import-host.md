# Review 2026-12-13: backup-import-host

A Fable reviewer, then a Fable verifier that tried to refute each finding. Only confirmed findings are in 2026-12-13-FIXES.md.

## BIH-01 (high, confirmed)

`src/JulOS/Integrations/Backup/DbDump.cs:84` Restoring a dump from an older version skips the data steps of the newer migrations, so restored rows silently hold wrong values. RestoreCoreAsync runs the Migrator on the target first (line 84) and then COPYs the old rows in; new columns only get their column default. The class comment (line 25) promises that an older dump restores correctly because 'new columns have defaults'.

**Scenario:** A dump written at migration 010 (backup exists since 010) is restored with `backup restore FILE --force` into a JulOS that knows 011 and 012. 011's `update agents set legacy = true` and `update agents set role = 'desktop' where ...` never run on the restored rows: every agent becomes role 'host' with legacy=false, so AgentRoute's legacy fallback no longer applies and desktop requests to existing agents fail. 012's `update app_requests set notified = true` does not run either, so RequestNoticeWorker announces every old join request to the owner again. Base data migrations behave the same (Base.Web 004 key renames, Base.Accounts 005/016/017). The restore prints 'restore: ok'. The weekly restore test cannot see this, because it only reads the newest dump.

**Verifier:** DbDump.RestoreCoreAsync (src/JulOS/Integrations/Backup/DbDump.cs:84) runs the Migrator first, then truncates (with --force) and COPYs the dump's rows using only the columns the dump names. Columns added later get just their default. 011_agent_roles.sql sets `legacy = true` and role 'desktop' by UPDATE, 012_request_notice.sql sets `notified = true` by UPDATE; both run before the rows exist, so restored agents are host/legacy=false (AgentRoute.Pick needs legacy for the fallback, AgentRoute.cs:34) and old app_requests are notified=false (RequestNoticeWorker announces them again). Nothing after the COPY re-applies data steps; the only version check refuses NEWER dumps. The restore test (BackupRunner.cs:264) reads only the newest dump. Limit: needs a dump older than the running version; backup exists since 010, so 010-era dumps are possible.

## BIH-02 (medium, confirmed)

`src/JulOS/Service/Backup/RecoveryKeyServices.cs:44` ConfirmRecoveryKey confirms whatever key is pending at that moment; it is not bound to the key the owner was shown. A recovery key the owner did not save can become the valid one, with no error.

**Scenario:** The owner makes a key (A is shown, he saves it). The answer is rendered on the POST (BackupPage.cs:98), so a reload or resubmit, or a second tab pressing 'new key', runs NewRecoveryKey again. SetPendingAsync replaces the pending wrap with key B. Pressing 'I have saved it' in the first tab, or the confirm button the card shows for the state 'pending' (BackupPage.cs:176), confirms B. Every backup now carries secret.key.wrapped for B while the password manager holds A; on a new server `backup restore --recovery-key` answers 'the recovery key does not fit'. The confirm form carries no created_at or fingerprint of the shown key that the service could compare.

**Verifier:** ConfirmRecoveryKey.Run (RecoveryKeyServices.cs:44) calls RecoveryStore.ConfirmAsync, which promotes whatever pending_wrapped is there (RecoveryStore.cs:38-41); the input is None. SetPendingAsync overwrites a pending key without notice (on conflict do update). BackupPage shows the key as the answer to the POST (BackupPage.cs:93-98), the dialog's confirm form carries no reference to the shown key (line 121), and the 'pending' card offers confirm and 'new key' side by side with no date (lines 174-178). So: key A shown and saved, a second 'new key' (other tab, or 'new again' then 'later'), then confirm promotes B. Both steps need step-up, so it needs an owner slip, not an attacker; the result (wrapped file for a key nobody saved) is silent.

## BIH-03 (medium, confirmed)

`src/JulOS/Integrations/Backup/BackupRunner.cs:225` A plain secret.key copied to a second target stays there for good once backup.copyPath is changed or cleared. Key files are only ever matched at the current target, and SaveBackupSettings removes nothing at the old one. docs/BACKUP.md says switching the copy off 'removes the plain copies in the folder and at the second place'.

**Scenario:** keyCopy is on and copyPath is /mnt/a, so /mnt/a/secret.key is written. The owner changes copyPath to /mnt/b (or empties it) and later switches keyCopy off. SyncKeyFilesAsync and SyncKeysAtTargetAsync delete only at /mnt/b; with an empty path CopyKeyFilesOnlyAsync returns at line 126. /mnt/a keeps the plain key beside all its dumps while the page and the doc say the plain copies are gone.

**Verifier:** Key files are matched only at cfg.CopyPath: CopyKeyFilesOnlyAsync returns at once for a null path (BackupRunner.cs:126) and SyncKeysAtTargetAsync deletes only at the current target (225-228). SaveBackupSettings.Run (SaveBackupSettings.cs:28-43) overwrites or deletes backup.copyPath without touching the old folder. So a plain secret.key written to /mnt/a stays there after the path is changed or cleared, also after keyCopy goes off. Nuance: docs/BACKUP.md line 41-42 says 'at the second place', which is literally the current one, so the doc is incomplete rather than plainly false; the leftover plain key beside the old dumps is real.

## BIH-04 (low, confirmed)

`src/JulOS/Logic/Backup/BackupRules.cs:63` The guard 'not the data folder, not inside it or above it' can be passed for the root folder. Normal() trims the trailing slash, so the root becomes the empty string, and Inside() answers false for an empty folder.

**Scenario:** copy_path = '/.' (or '/./'). PathShapeOk passes (length 2, no '..'); Path.GetFullPath gives '/', Normal gives ''; none of the three comparisons in CopyPathProblem matches, so the value is stored. The second target is then '/', which lies above the data folder: dumps, secret.key.wrapped and, with keyCopy on, the plain key are written into the container root, and a file named secret.key there is deleted when keyCopy is off. Plain '/' is only refused by the length check, by accident.

**Verifier:** BackupRules.CopyPathProblem returns null for '/.' : PathShapeOk passes (length 2, starts with '/', no '..'), Normal gives '' (GetFullPath '/' then TrimEnd), none of the equality tests match, Inside('', x) is false and Inside(dataDir, '') is false because of `folder.Length > 0` (BackupRules.cs:63-73). So the 'not above the data folder' rule has a hole for the root. What limits it: SaveBackupSettings.Run then calls BackupFiles.FolderProblem(path) (line 33), which writes a probe file; the image runs as a non-root user (Dockerfile:31 USER $APP_UID, only /data chowned), so '/' is not writable and the value is refused there by accident. Reachable only where the process may write to '/' (container run as root, dev run). Low is right.

## BIH-05 (low, confirmed)

`src/JulOS/Service/Backup/RunBackup.cs:21` 'Back up now' runs the whole dump, the copy to the second target and its read-back inside the POST request, under the request's cancel token. The audit line is written only after the run.

**Scenario:** A large database or a slow share as second target: the phone sleeps or the reverse proxy times out, c.Ct cancels, and RunAsync throws OperationCanceledException. Cancelled during the dump: the .tmp is deleted, no status and no audit line 'backup.run' are written, and the owner sees a broken page. Cancelled during CopyToTargetAsync: the local dump exists, but the copy status keeps the result of the previous run.

**Verifier:** RunBackup.Run passes c.Ct to runner.RunAsync (RunBackup.cs:21); c.Ct comes from PageContext built with ctx.RequestAborted (base/src/Base.Ui/PageHost.cs:270). In BackupRunner.RunAsync every catch excludes OperationCanceledException (lines 50, 58, 160), so a client abort during the dump deletes the .tmp and writes neither a status nor the audit line (the audit call is after the run, line 22); an abort during CopyToTargetAsync leaves the copy status of the previous run. Effect is limited to slow runs (large database, slow share) and the next daily run repairs it.

## BIH-06 (low, confirmed)

`src/JulOS/Service/Backup/ReadBackup.cs:33` The read of the page computes the SHA-256 of every dump it has not seen yet, inside the request. The cache lives only in memory, so the first visit after every start reads all dumps in full (up to 90 days of them). The page declares no [Budget] and the part is not a Deferred (PERF-01, SHELL-02).

**Scenario:** keepDays is 30 and each dump is several hundred MB. After an update or restart the owner opens /settings/backup; ChecksumStateAsync reads every file before the page answers, which takes seconds to minutes instead of 30 ms. The same happens once for every new dump.

**Verifier:** ReadBackup.Run (ReadBackup.cs:30-35) calls BackupFiles.ChecksumStateAsync for every dump not in _checked, and that hashes the whole file (BackupFiles.cs:100-108). The cache is a field of the service; services are singletons (base/src/Base.Service/ServiceRegistration.cs:28), so it holds for the life of the process but is empty after every start, and every new dump is hashed on the next visit. ReadBackup is Op.Read, BackupPage (BackupPage.cs:16) declares no [Budget] and uses no Deferred. Real cost depends on dump size (seconds only for dumps of hundreds of MB); PageBudgetTests cannot see it because the test folder has no dumps. Low is right.

## BIH-07 (low, confirmed)

`src/JulOS/Integrations/Backup/BackupRunner.cs:61` When the key files cannot be written after a good dump, the run returns 'key_files' before Prune. The worker then retries every hour, and each retry writes a new full dump that is never pruned.

**Scenario:** recovery.ConfirmedAsync or the write of secret.key.wrapped fails repeatedly (disk nearly full, a database error). BackupWorker calls _schedule.Failed, so RunAsync runs hourly; each run leaves a new julos-db-*.sql.gz and line 63 (Prune) is never reached. That is 24 unpruned dumps a day on the disk that also holds the data.

**Verifier:** In BackupRunner.RunAsync the dump is already renamed into place (line 47) when WriteKeyFilesAsync fails; the method returns FailAsync('key_files') at line 61, before Prune at line 63. BackupWorker.StepAsync calls _schedule.Failed on a failed outcome (BackupWorker.cs:49), and BackupSchedule.Failed sets the next run to now + 1 hour, so each hourly retry writes another full dump with a new timestamped name. Prune is by age (keepDays), so the extra dumps also stay for keepDays once runs succeed again. The trigger must be a lasting failure of only the key step (a secret.key or secret.key.wrapped in the folder that cannot be read or replaced, a failing read of backup_recovery); narrow but permanent when it happens.

## BIH-08 (low, confirmed)

`src/JulOS/Service/Backup/BackupCommand.cs:171` Exit code 3 has two opposite meanings. The doc and the class comment say 3 = 'the key does not fit the dump' and nothing changed. Line 171 also returns 3 when the database WAS restored and committed but the key file could not be renamed into place.

**Scenario:** A script around `backup restore` treats exit 3 as 'nothing changed, try another key' and runs the restore again, or starts the server. The database is already the restored one while secret.key is still the old key (the new one waits as secret.key.new), so every sealed value fails to open.

**Verifier:** BackupCommand.cs:152 returns 3 when sealed values do not open and everything was rolled back; line 171 returns 3 after `committed = true`, when the database is restored but File.Move of secret.key.new failed. The class comment (line 20) and docs/BACKUP.md line 64 and 69 define 3 as 'the key does not fit the dump' with database and key file as they were. The two cases need opposite reactions. The printed text is clear, only the code is ambiguous.

## BIH-09 (low, confirmed)

`src/JulOS/Service/Import/ImportAccounts.cs:34` The check that the counts add up runs after InTransactionAsync has committed. If it throws, ImportCommand prints 'import: nothing was written' and exits 1 although everything is written. AccountWriter's comment claims a count that does not match leaves the database as it was.

**Scenario:** Any ImportCount line with Old != New + Skipped (today only reachable through a future change to the report, since the present lines are equal by construction). The operator reads 'nothing was written', runs the import again and gets 'already has N account(s)'. The check belongs inside the transaction, or it is dead code.

**Verifier:** ImportAccounts.RunAsync (ImportAccounts.cs:33-34): InTransactionAsync returns the report after committing, then the Counts check throws ImportException; ImportCommand catches it and prints 'import: nothing was written' (ImportCommand.cs:46/51), which would be false. AccountWriter's comment (lines 9-11) says a count that does not match leaves the database as it was; that holds only for its own VerifyAsync inside the transaction, not for this outer check. As the finding itself says, ImportCount.Matches (Old == New + Skipped) is true by construction today, so no wrong result is reachable now: a latent defect plus a comment that does not fit.

## BIH-10 (low, refuted)

`src/JulOS/Logic/Import/ConnectionPlanner.cs:32` A connection of a kind the map does not know is counted as 'failed decrypt'. The report then names a wrong cause.

**Scenario:** An old connection row with a kind other than desktop/screen/vnc/terminal: KindOf gives null, failed++ runs, and `import-connections` prints 'failed decrypt: 1'. The operator suspects a wrong old key file, though the key is right and the row was left out for its kind.

**Verifier:** The code path exists (ConnectionPlanner.cs:32 does failed++ for an unknown kind and ImportConnectionsCommand.cs:43 prints it as 'failed decrypt'), but the scenario needs an old connections row of a kind other than desktop/screen/vnc/terminal, and the old JulOS's table forbids that: `check (kind in ('desktop', 'terminal', 'screen'))` in the frozen old schema (tests/JulOS.Tests/Import/old-schema.sql:43), widened by the old migration 015 only to add 'vnc' (tests/JulOS.Tests/Import/OldInstall.cs:194). KindOf maps all four, so a restored backup of the old JulOS cannot hold such a row and the wrong count cannot be printed. Not checked: the old repository's own migrations after 015 (only the frozen copy and the test fixture here); docs/ARCHITECTURE.md:107 names the same three kinds. At most a naming nit: count unknown kinds in a separate field if the map is ever narrowed.

## BIH-11 (low, confirmed)

`src/JulOS/Workers/Access/RequestNoticeWorker.cs:37` The worker reads and writes the database with its own inline SQL (select of app_requests, select of user_settings, update notified). No service or Logic method is involved. That breaks SVC-01 (the service is the only door; writes live in Logic). It is also a second way beside IssuerLogoutWorker and ToolSweepWorker, which run a service through RequestScope. It is registered in AddTools although it belongs to Access (JulOSHost.cs:196).

**Scenario:** Rule break, not a wrong result by itself: the notice and the mark are not counted or guarded by the framework. A side effect: with no pinned owner the rows are marked notified without anyone being told (line 48), so a later owner never gets the notice for requests that were waiting.

**Verifier:** RequestNoticeWorker.RoundAsync runs four inline statements on the data source, one of them a write (`update app_requests set notified = true`, RequestNoticeWorker.cs:37-48); no Service and no Logic method is involved. SVC-01 (base/RULES.md:35) names the service as the only door and puts writes in Logic. The two comparable workers go through a service with RequestScope.Run (Workers/Tools/ToolSweepWorker.cs:19, Workers/Hub/IssuerLogoutWorker.cs:19); this is the only worker with inline db.Query/Exec/Scalar. It is registered in AddTools (JulOSHost.cs:196) although AddAccess exists (line 140). The 'no owner: mark without telling' part is deliberate (comment at line 48: the request still waits on the app's page), so that is a design choice, not a bug; the rule break and the misplaced registration stand. Also one extra query per row for the owner's language inside the loop (it never changes within a round).

## BIH-12 (low, confirmed)

`CLAUDE.md:32` The map of the repository is behind the code (C-11, DOC rule 'docs change with behaviour'). The row for Migrations ends at 006_app_links.sql, but 007_store to 012_request_notice exist. The Workers row names neither Workers/Hosts/HitsSweepWorker nor the registration of RequestNoticeWorker. The Import row names neither ImportConnections/ImportConnectionsCommand nor the Settings*, Host* and Connection* files of Logic/Import.

**Scenario:** A chat that follows the map (C-22: read by index, not the whole tree) misses migrations 007 to 012 and the import-connections command, and plans a new migration or change against an outdated picture.

**Verifier:** Checked against the tree: src/JulOS/Migrations holds 001 to 012 (007_store, 008_vault, 009_hosts, 010_backup, 011_agent_roles, 012_request_notice), the Migrations row of the map in CLAUDE.md ends at 006_app_links.sql. src/JulOS/Workers/Hosts/HitsSweepWorker.cs exists and is registered (JulOSHost.cs:171) but the map has no word of it (grep for HitsSweep and for a Hosts row finds only the folder list in the first row). Service/Import/ImportConnections.cs and ImportConnectionsCommand.cs and Logic/Import/ConnectionPlanner, ConnectionWriter, HostWriter, IssuerWriter, SettingsMap, SettingsPlanner, SettingsWriter exist; the map names only the accounts and links import. One point of the finding is weaker: RequestNoticeWorker IS named in the Access part of the map (only where it is registered is missing). C-11 / rule 11 of CLAUDE.md apply.
