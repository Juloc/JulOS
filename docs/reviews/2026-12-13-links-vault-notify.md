# Review 2026-12-13: links-vault-notify

A Fable reviewer, then a Fable verifier that tried to refute each finding. Only confirmed findings are in 2026-12-13-FIXES.md.

## LVN-01 (medium, confirmed)

`src/JulOS/Logic/Links/LinkHooks.cs:66` The grant hook changes the AI app (create new entry, delete old entry, rename) before the database transaction of the grant commits, and nothing puts it right when the transaction fails afterwards.

**Scenario:** An app with the right ai reconnects with a new key (KeyMade, link has ai_remote_id). CreateAsync makes the new entry, RemoveEntryAsync deletes the old one at the AI app. Then a later step throws (LinkStore.SaveAsync at line 82, NoteLinkAsync, a later base step or the commit). The transaction rolls back: app_links still names the old remote id, which is gone at the AI app, the app's old AI key is dead, and the new entry stays at the AI app as an orphan with a live key nobody holds (the cleanup catch at line 76 covers only the inner try). A later reconnect that keeps the key answers ai.keyKept=true for a key that no longer works. Same orphan when the AI app answers 201 with an id but no key or with non-JSON (AiEntries.cs:87-89: the entry exists, an exception is thrown, no delete; JsonException/InvalidOperationException are not AiEntryException).

**Verifier:** Traced in LinkHooks.GrantedAsync: CreateAsync (l.69) and RemoveEntryAsync(old) (l.72) are HTTP calls to the AI app made inside the base's grant transaction (ConnectStore.MakeAsync l.186, commit afterwards). The cleanup catch (l.76) only wraps lines 72-74. LinkStore.SaveAsync (l.82), NoteLinkAsync (l.83) and the commit lie outside it; a throw there (DB error, or the request's ct being cancelled: the door passes ctx.RequestAborted) rolls the transaction back while the old entry is already deleted at the AI app and the new one stays with a key nobody received. app_links then still names the deleted remote id, so a later key-keeping reconnect answers ai.keyKept=true (l.78) for a dead AI key. AiPendingWorker only retries rows of ai_pending, which roll back too, so nothing reconciles. The second part is also true: AiEntries.cs l.87-89 throws after a 201 (JsonException from Parse, or AiEntryException for a missing key) without deleting the entry that was made. Likelihood is low (needs a failure in a narrow window), so medium is the upper bound; I would rate it low to medium.

## LVN-02 (low, confirmed)

`src/JulOS/Logic/Links/LinkHooks.cs:69` The helper name for a renewed AI entry is not cut to the 60 characters every other name is cut to, and holds a hard-coded German word.

**Scenario:** An app whose name has 50 to 60 characters (ConnectRules.NameProblem allows 60) reconnects with a new key: the entry is created as "<name> ·neu<6 hex>" (up to 71 characters) and then renamed to the full app.Name. LinkRules.Names cuts to 60 because the names there are limited; if the AI app refuses the longer name the answer is not 409, CreateAsync throws AiEntryException and the whole reconnect fails. LinkRules.Names itself yields "<60 chars> 2" (62 characters) for the numbered names (LinkRules.cs:103). When the rename fails the German helper name "·neu…" stays visible in the AI app for every language (text not through Texts, I18N-01).

**Verifier:** LinkHooks.cs l.69 builds "{app.Name} ·neu{6 hex}" with no cut: app.Name may be 60 characters (base ConnectRules.NameProblem l.107), so the helper name reaches 71. I checked the AI app's source (sibling repository ai, AiRules.MaxNameLength = 60, used by the name check of the door /api/system/apps): a longer name is refused with a status that is not 409, so AiEntriesHttp.CreateAsync throws AiEntryException at l.86 and the whole reconnect is undone. Reachable for any app with ai whose name has 50 or more characters and that reconnects with a new key. LinkRules.Names l.103 also yields up to 63 characters for the numbered names (base name cut to 60 plus " 2".." 19"), which the AI app refuses the same way. The hard-coded "neu" is real but minor: it is a name sent to another app, only visible when the rename fails; I18N-01 is about texts of the server's own pages, so that part is a nit, not a rule break.

## LVN-03 (medium, confirmed)

`src/JulOS/Pages/Links/InstallCodePage.cs:58` The install code form offers only four of the seven rights; vault, hosts and agent can never be given by an install code of the owner.

**Scenario:** LinkRules.Offered holds ai, signin, tools, notify, vault, hosts, agent and Read() (line 19) reads scope_<right> for all seven, but the form has check boxes only for signin, tools, ai and notify (no link.scope.vault/hosts/agent texts exist). The owner makes a code for an app that needs the vault (docs/VAULT.md names the Remote app's connections): the code never carries vault, the installed app's key is refused at /api/vault/v1 with 401, and the owner has no way to add the right on this page. Either the three rights are missing in the form or the three entries in the read loop are dead.

**Verifier:** InstallCodePage.cs l.19 reads scope_<right> for all seven entries of LinkRules.Offered, but the form (l.58-61) has check boxes only for signin, tools, ai and notify; the texts link.scope.vault/hosts/agent do not exist in Texts/en.txt or de.txt (only connect.scope.* for the consent page). Decision 41 says the right vault is deliberately in Offered, and the tests post scope_<s> directly (tests/JulOS.Tests/Links/LinksHost.cs l.178), so the server accepts them; only the owner's form cannot ask for them. I found no decision that limits the owner's form to four rights. An app installed with an owner's code can therefore never get vault, hosts or agent this way (VaultDoors.Check requires the right vault). The consent page remains as another route, so medium is at the upper end.

## LVN-04 (low, confirmed)

`src/JulOS/Service/Links/ReadAppOrigins.cs:13` The service ReadAppOrigins is dead: nothing runs it. Only its SQL constants and Combine are used, by DeskMemory, which repeats the service's Run with three own queries.

**Scenario:** grep over src: the only uses of ReadAppOrigins are DeskMemory.cs:59-62 (ReadAppOrigins.Combine, LinkSql, StoreSql, SignInSql through the data source). No page, door or worker injects or runs the service, so its Run (the batch) and its Info (Permissions.Session) are never executed; the same read exists twice (service batch and DeskMemory). CLAUDE.md still lists it as the door for step 5's desktop. Dead code plus duplicated logic; the constants belong in Logic.

**Verifier:** In src the only uses of ReadAppOrigins are DeskMemory.cs l.59-62 (Combine and the three SQL constants through the data source). No page, door or worker runs the service; its Run (the batch) and its Info are executed only by a test helper (tests/JulOS.Tests/Store/StoreHost.cs l.205, which the finding did not mention). Decision 61 documents that DeskMemory uses "ReadAppOrigins' rule, one function Combine", so the sharing of Combine is intended, but the service itself is dead in production and the read exists twice. CLAUDE.md l.28 and CHANGELOG still name it as the list for the desktop.

## LVN-05 (low, confirmed)

`src/JulOS/Logic/Notify/NoticeDelivery.cs:19` The dedupe key is built from the audience string that was shortened to eight characters for the history line.

**Scenario:** audience = "person=" + first 8 characters of the sub is used for the audit line AND for NotifyDedupe.Seen/Record (lines 22, 54). Two people whose subs begin with the same eight characters: a message with the same dedupe key for the second person within 30 minutes is answered dropped=duplicate and never delivered. With random uuids this is very unlikely, but the key is wrong by construction; the same sub written in another Guid form (upper case, braces: Guid.TryParse takes them) gives a different key, so the dedupe does not hold there either. The full, normalised sub belongs in the key, the short form only in the history.

**Verifier:** NoticeDelivery.cs l.19 builds audience = "person=" + the first 8 characters of the sub as the app sent it, and the same string is the key of NotifyDedupe.Seen (l.22) and Record (l.54) (NotifyRules.cs: key = audience + "|" + dedupe). So the dedupe key holds only 32 bits of the person and the raw spelling: NotifyRules.Problem accepts anything Guid.TryParse takes, so the same sub in upper case or with braces gives another key and the dedupe does not hold, and two subs with the same first 8 characters collide (practically never with random uuids). Wrong by construction, low impact.

## LVN-06 (low, confirmed)

`src/JulOS/Service/Notify/ResolveNotice.cs:33` For a role audience the door gives the app the internal users.id of a person who has no person_sub row yet.

**Scenario:** A person is given a role in an app (owner's page or invitation) but has not signed in through the centre yet, so person_sub has no row (it is made at the first sign-in, IssuerFlow.cs:77). The app posts a message with audience.role: the left join gives sub null, Read falls back to r.GetGuid(0) and the answer's results[].person is the internal user id. Migration 001 says the sub is deliberately not the person's id; the app gets an id that it can use nowhere (the vault and audience.person look up person_sub.sub only) and that differs from the sub it sees later.

**Verifier:** person_sub gets its row only lazily: IssuerFlow.cs l.70/77 (first sign-in through the centre), ConfirmSignOutHint and the import. AppRegistry.cs l.105 gives a role without making one. ResolveNotice.cs l.23 left-joins person_sub and Read (l.33) falls back to r.GetGuid(0), the users.id, which NoticeDelivery l.50 puts into results[].person of the answer to the app. Only the role audience is affected (the person audience needs p.sub = $2). The fallback is deliberate (NotifyRecords.cs l.8: "the id when they have none"), but it contradicts migration 001 (the sub is not the person's id) and gives the app an id that no other door accepts and that differs from the later sub. Low: the id is not a secret that opens anything.

## LVN-07 (low, refuted)

`src/JulOS/Service/Vault/VaultServices.cs:28` The vault takes any active person's sub; it does not check that the person has anything to do with the calling app, unlike the notify door.

**Scenario:** An app that holds only the right vault (a consent does not tie vault to signin; only notify is tied to signin, LinkRules.cs:75) sends X-JulOS-Person with any sub: PersonSubs.FindAsync accepts every active person. The app can write up to 500 entries / 4 MiB for every person of the installation, people who never opened that app included, and 404 unknown_person against 200/404 not_found tells it whether a sub exists and is active. The comment of PersonSubs bases the trust on the right signin, which this door does not require. ResolveNotice limits the same kind of caller to people with a role in THAT app. The entries stay in the app's own namespace, so no data of another app is exposed.

**Verifier:** The behaviour is as described, but it is an explicit, documented decision and not a defect: docs/DECISIONS.md decision 42 says "Any app with the right may ask for any active person: the same trust the sign-in centre already gives a connected app with the right signin", and decision 56 repeats the same lookup for the hosts door. The right vault is granted by the owner on the consent page with its own text. The entries stay in the calling app's namespace (app_id from the checked key), the limits are per app and person, and a sub is a random uuid, so the 404/200 difference cannot be used to enumerate people. The different rule of the notify door (decision 65) is its own decision because a notice reaches a person's bell. The only true remainder is wording: the comment of PersonSubs compares the trust with signin although the door does not require signin. That is a note for the owner, not a finding against a rule.

## LVN-08 (low, confirmed)

`src/JulOS/Logic/Links/InstallCodes.cs:27` The limit of open install codes counts codes that ran out already.

**Scenario:** IssueAsync removes only codes whose end is older than now minus CodeRetention (2 hours) and then counts every row with used_at is null. Twenty codes for twenty origins that were made and never used keep the count at 20 for up to 2 hours after they expired (unless the store worker's purge runs earlier), codes issued by the store count too: the owner gets link.too_many ("Wait or let some run out") although every code has run out after 30 minutes. The count needs "and expires_at > now".

**Verifier:** InstallCodes.IssueAsync l.26 deletes only codes whose expires_at is older than now minus CodeRetention (2 h), and l.27 counts every row with used_at is null, with no check of expires_at. The store worker's purge (Workers/Store/InstallPoll.cs l.43) uses the same 2 h retention, so it does not help earlier. Twenty unused codes for twenty origins therefore block new codes for up to 2.5 hours after they were made, although each expired after 30 minutes; the text link.too_many ("Wait or let some run out") promises the opposite. The cap is global, so unused codes started by the store count too. Low: it needs 20 unused codes in that window.

## LVN-09 (low, confirmed)

`src/JulOS/Logic/Links/LinkHooks.cs:167` Duplicated logic on the base's tables: the revoke of a connected app is written again as raw SQL, and the read of site.address stands twice.

**Scenario:** RevokeAsync updates the base's connected_apps (key_hash = null, revoked_at) itself and then calls ChangedAsync, the same two steps the base's own unlink does (base Connect.cs:154); a change of what a revoke means in the base (another column, another hook) is missed for a replayed install code. The statement "select value #>> '{}' from instance_settings where key = 'site.address'" stands in LinkHooks.cs:137 and IssueInstallCode.cs:35, and the lookup of a person's language (user_settings, key lang) in ApprovalNotices.cs:24 and RequestNoticeWorker.cs:45.

**Verifier:** LinkHooks.RevokeAsync l.167 writes the revoke of connected_apps as its own SQL, while the base has exactly this step as a public method for use inside a transaction: ConnectStore.RevokeByIdAsync(SqlTx, id, ct) (base/src/Base.Accounts/Logic/ConnectStore.cs l.55-62, same update, plus the lock of the origin, which is re-entrant inside the exchange). The copy differs only by "key_hash is not null". The site.address statement stands three times (LinkHooks.cs l.137, IssueInstallCode.cs l.35 and also Service/Store/InstallApp.cs l.41), the language lookup twice (ApprovalNotices.cs l.24, Workers/Access/RequestNoticeWorker.cs l.45). No wrong result today; a maintenance risk on tables the base owns. The line cited as "base Connect.cs:154" is really ConnectStore.cs.

## LVN-10 (low, confirmed)

`src/JulOS/Logic/Notify/ApprovalNotices.cs:15` A class in Logic/ reads the database on its own connection, outside a service (SVC-01).

**Scenario:** ApprovalNotices takes NpgsqlDataSource and runs a select on user_settings itself (line 24) for the person the proposal names. SVC-01: Logic takes a transaction and never opens a connection, Service is the only door into the data. The language should come with the ProposalNotice from the service that made the request (it already reads that person), which also removes the extra trip after the commit.

**Verifier:** The rule is real (base/RULES.md SVC-01: Logic takes a transaction and never opens one; Service is the only door into the backend) and ApprovalNotices (Logic/Notify) takes NpgsqlDataSource and reads user_settings itself at l.24, outside any service, after the door's service has returned. The data it needs could travel in ProposalNotice, which ProposalServices.cs l.69 builds in the service that already knows the person. Weight: a nit. Twelve other classes under Logic/ hold the data source too (settings stores, OwnerMemory, DeskMemory, IssuerFlow), so this is an established pattern in the repository, and the statement is one read with no transaction; nothing goes wrong at run time.
