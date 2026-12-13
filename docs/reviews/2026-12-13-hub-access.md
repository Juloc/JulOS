# Review 2026-12-13: hub-access

A Fable reviewer, then a Fable verifier that tried to refute each finding. Only confirmed findings are in 2026-12-13-FIXES.md.

## HA-01 (medium, confirmed)

`docs/SIGN-IN.md:12` docs/SIGN-IN.md still describes the old JulOS, not the code on dev (C-11, DOC rules: a wrong doc is worse than none).

**Scenario:** A reader or reviewer follows the doc: it names files that do not exist (Logic/OidcRules.cs, Services/OidcService.cs, Oidc/OidcEndpoints.cs, Data/OidcFlowStore.cs), an administration under /api/security/oidc (now pages under /centre), tests that do not exist (RouteSecurityTests, OidcAdminTests, OidcClientTests, OidcHardeningTests, lines 42, 54, 87, 162, 215, 218), 'GET/POST /oidc/end-session' with a confirm form posting to /oidc/end-session (line 51, 70; the code maps GET only and the form posts to /oidc/end-session/confirm), 'no passkeys' (the ID token carries amr hwk/user for a passkey session) and 'end-session checks Origin'. The section 'What a security review should look at first' points at seven places that are gone.

**Verifier:** docs/SIGN-IN.md still describes the old layout. Line 12 names Logic/OidcRules.cs, Services/Oidc*.cs, Data/Oidc*.cs and Oidc/; src/JulOS only has Logic|Service|Data|Pages/Hub with Issuer* files. Lines 191 and 198 put the administration under /api/security/oidc; it is now pages under /centre. Lines 42, 54, 87, 162, 215, 218 name RouteSecurityTests, OidcAdminTests, OidcClientTests, OidcHardeningTests; none exist under tests/ (there: IssuerDoorsTests, IssuerFlowTests, IssuerLogoutTests, IssuerRulesTests, CentreTests, AccessTests). Lines 51 and 70 say GET/POST /oidc/end-session with a form posting there; IssuerDoors.cs:33 maps GET only and the form is the page /oidc/end-session/confirm (IssuerPaths.cs:12, IssuerEndSessionPage). Line 10 says 'no passkeys' while line 138 of the same doc and IssuerTokens.cs:39 give amr hwk/user for a passkey. Lines 192 and 215 describe an Origin check on end-session that the page (form token, SEC-04) no longer uses. Lines 210-218 point at files that are gone. C-11 is a real rule in the core rules.

## HA-02 (medium, confirmed)

`src/JulOS/Logic/Access/JoinHook.cs:67` A request for access can only be made while registering a NEW account; a person who already has an account can never ask (again), although RefuseAppRequest and SECURITY-REVIEW-3 say 'may ask again'.

**Scenario:** App in mode approval. Person registers via /register?for=<client id>, the owner refuses (RefuseAppRequest, Service/Access/RequestServices.cs:34 'They keep their account ... and may ask again'). AccessStore.AddRequestAsync is called only from JoinHook.RegisteredAsync; registering again fails with 'name taken'. The person is left with an active account, no role, and /oidc/no-access shows only 'to JulOS'. The same holds for any existing member who wants into another app in mode approval or open: there is no way but the owner's role page.

**Verifier:** AccessStore.AddRequestAsync has exactly one caller: JoinHook.RegisteredAsync (JoinHook.cs:67), reached only via JoinKind.Registered, i.e. when a new account is made. Pages/Access holds only InvitePage, RegistrationPage and RequestPages (the owner's answer pages); IssuerNoAccessPage (Pages/Hub/IssuerPages.cs:38) shows a notice and one button 'to JulOS', no way to ask. After RefuseAppRequest (RequestServices.cs:34 'may ask again', also SECURITY-REVIEW-3 question 2) the account stays, so the same name cannot register again. The comment promises something the code cannot do. Not checked by running.

## HA-03 (medium, refuted)

`src/JulOS/Logic/Hub/IssuerFlow.cs:18` The copied session-validity rule (IssuerFlow.Valid, a copy of the base's internal SessionStore.Valid) claims a guarding test 'IssuerSessionRuleTests' that does not exist; the copy is an unmarked workaround for a base-internal part (C-14/CODE-07, duplicated security logic).

**Scenario:** grep finds IssuerSessionRuleTests only in this comment, not under tests/. Today both strings are equal. When the base changes what a valid session is (a new state, a new condition), the token exchange, userinfo and EnqueueForEndedSessionsAsync keep the old rule silently: tokens are issued or kept for sessions the base no longer accepts, or grants are logged out wrongly. Same pattern, also unmarked: Identity.Of in Service/Access/InviteServices.cs:45 ('the base's own CallerIdentity is internal; this is the same').

**Verifier:** The guarding test exists, only under another name: tests/JulOS.Tests/Hub/IssuerDoorsTests.cs:28 'What_the_centre_calls_a_valid_session_is_what_the_base_calls_one' compares the base's ResolveCallerAsync with IssuerFlow.SessionAsync for idle time, longest life and a blocked person. So the copy is not unguarded. Both strings are equal today (base SessionStore.cs:34). The comment says openly that the base's rule is internal. What remains is small: the comment names a test class 'IssuerSessionRuleTests' that does not exist (stale name), the test does not cover the set-up condition (totp_confirmed or hub_sub), and neither copy (IssuerFlow.Valid, Identity.Of in InviteServices.cs:47) is marked as a stopgap for the base in the sense of C-14.

## HA-04 (low, confirmed)

`src/JulOS/Service/Hub/DeliverLogoutTokens.cs:29` One dead app with 50 or more due logout entries starves the logout tokens of every other app, against the class comment ('a dead or slow app holds no other back').

**Scenario:** DueLogoutsAsync takes the 50 oldest due entries by id; per app the loop breaks at the first failure and only that one entry gets a later next_at. An app whose back-channel address is unreachable and that has >= 50 due entries (blocked with many sessions, or entries piled up while it was down) fills the whole window every 3-second round; one of its entries is tried per round, entries of other apps with higher ids are never selected until fewer than 50 of the dead app remain due (each needs five tries over about 36 minutes). Sessions in the other apps outlive the sign-out for that long. Unlikely at family size, real with many sessions.

**Verifier:** IssuerFlow.DueLogoutsAsync (IssuerFlow.cs:116) takes 'order by l.id limit 50' over all apps; DeliverLogoutTokens.cs:31-34 groups by app and breaks at the first failure, and only that one entry gets a later next_at (RetryLogoutAsync). The other entries of the dead app stay due and fill the window again in the next round (every 3 s, IssuerLogoutWorker). Entries of other apps with higher ids are not selected while 50 or more older entries of the dead app are due. Detail to correct in the scenario: entries in backoff leave the window, so with exactly 50 the block is partial; with clearly more it is full until the dead app's entries have moved into the long waits (one try per round). The class comment 'a dead or slow app holds no other back' is then wrong. Low, needs many sessions in one app.

## HA-05 (low, confirmed)

`src/JulOS/Service/Hub/SetAppRole.cs:30` Giving a role on the role page does not remove the person's waiting request for that app.

**Scenario:** Person waits in app_requests (mode approval). The owner gives them a role through /centre/apps/<id>/roles/<user> instead of the request page. AppRegistry.SetRoleAsync writes oidc_roles only; the row in app_requests stays, the app page keeps listing the request, and a later 'approve' with the suggested default role overwrites the role just given (without ending the person's sessions in the app, ApproveAppRequest queues no logout).

**Verifier:** SetAppRole.cs:30 calls AppRegistry.SetRoleAsync, which writes or deletes oidc_roles only (AppRegistry.cs:102-106). Nothing deletes from app_requests except DropRequestAsync, called only by ApproveAppRequest and RefuseAppRequest. AppRegistry.RequestsSql (line 34) lists requests with no filter on an existing role, and the role page offers every active person (PeopleSql), which includes a waiting person. A later approve runs SetRoleAsync with the form's role and overwrites the role; ApproveAppRequest (RequestServices.cs:21-31) calls no EndSessionsAsync, so the app sessions keep the old role until the next sign-in.

## HA-06 (low, confirmed)

`src/JulOS/Logic/Access/JoinHook.cs:48` An invitation whose role the app dropped meanwhile finishes silently without a role: the 'person without a place' the hook is meant to prevent.

**Scenario:** Owner or member invites a person to app A with role 'viewer'. Before the person finishes, the owner removes 'viewer' from the app's roles (UpdateApp deletes oidc_roles rows but not app_invites). At finish InvitedAsync finds the row, hits 'continue' (role not offered), forgets the invite and returns null: an active account with no role anywhere and no notice to anybody. If the app was deleted instead, the rows cascade away and a member's invitation fails with access.invite_no_app while the owner's passes with no role.

**Verifier:** JoinHook.cs:46-52: for a stored invite whose role the app no longer offers the loop does 'continue', then forgets the invite and returns null: the person is made with no role and nothing is audited. UpdateApp/AppRegistry.UpdateAsync delete only oidc_roles rows for dropped roles (AppRegistry.cs:80), not app_invites. For a deleted app the rows cascade (004_access.sql), invited.Count is 0, and the branch at lines 41-45 passes for an administrator's invite and fails with access.invite_no_app for a member's. The summary of the class says the hook refuses 'a person without a place'; this path makes one. Low, needs a role change between invite and finish.

## HA-07 (low, confirmed)

`src/JulOS/Service/Hub/IssuerDoors.cs:320` After a sign-out the browser is still sent to the post-logout address of a BLOCKED app.

**Scenario:** ReadSignOut builds the hint with apps.FindByClientIdAsync(...) without checking Enabled (Service/Hub/ReadSignOut.cs:28), and the door and IssuerEndSessionPage.Post (Pages/Hub/IssuerPages.cs:102) take hint.App.PostLogoutUris. An old ID token of an app the owner blocked plus its registered post_logout_redirect_uri still redirects the person there (with state). 'A blocked app gets nothing' holds for codes and tokens but not here. The target computation is also written twice (door and page).

**Verifier:** ReadSignOut.cs:27 builds the hint with apps.FindByClientIdAsync, which has no filter on enabled (IssuerApps.cs:23-24); the Enabled check exists only for the back link at line 33. IssuerDoors.EndSessionAsync (line 320) and IssuerEndSessionPage.Post (IssuerPages.cs:102) both take hint.App.PostLogoutUris, so a still valid signed ID token of a blocked app plus its registered address redirects there with state. The address is a registered one, so it is no open redirect; the harm is small. The target computation is indeed written twice.

## HA-08 (low, confirmed)

`src/JulOS/Logic/Hub/IssuerKeys.cs:119` Every reload of the key cache creates new ECDsa objects for all stored keys and never disposes the old ones.

**Scenario:** LoadCoreAsync runs whenever the 30-second cache is stale (every token, JWKS or state check after that), and builds one ECDsa per row of oidc_keys (retired keys stay 30 days). The replaced Loaded value is dropped without Dispose, so native key handles are freed only by the finalizer; on a busy centre this is a steady stream of undisposed crypto handles.

**Verifier:** IssuerKeys.LoadCoreAsync creates one ECDsa.Create() per row (line 119) on every reload; LoadAsync replaces _cache without disposing the old Loaded, and PurgeAsync sets _cache = null the same way; the file has no Dispose at all. So the handles are freed by the finalizer only. The size is small: at most one reload per 30 s and a few keys, so a few objects per half minute; no failure follows from it. A plain Dispose on replace would be wrong, because callers may still sign with the old Loaded.

## HA-09 (low, refuted)

`src/JulOS/Logic/Access/AccessStore.cs:78` Registration per app is an acknowledged workaround around the base's single mode (decision 29; SECURITY-REVIEW-3 finding 2 'Worked around'), and the owner forbids workarounds.

**Scenario:** SyncInstanceAsync and ApplyAsync overwrite the base setting people.registration with 'members' or 'open' and the hook refuses per app. Consequences that stay open: an administrator's change on /settings/installation is silently reverted at the next start or app change; the base's own /people/invite page stays reachable for members and makes invitations that can only fail at the invitee's finish (access.invite_no_app), a second way to invite beside /invite (one way per thing); a person waiting in mode approval is an active account (review finding 3, still open for the owner).

**Verifier:** The facts are right but nothing here is an undocumented defect: it is decision 29 in docs/DECISIONS.md (line 33) and findings 1, 2, 3 and 5 of docs/SECURITY-REVIEW-3.md, each with a state (fixed, worked around and asked of the base, open for the owner, accepted) and with the comments in AccessStore.cs:45 and 74-77 saying the same. The unsafe direction is covered: JoinHook.CanRegisterAsync and RegisteredAsync refuse per app, and a member's base invitation without an app is refused at finish (JoinHook.cs:41-45). The rule cited ('the owner forbids workarounds') is not in the core rules; C-14 allows a part built in the project when the base is told, and the review says 'Asked of the base: a per-app pending state'. What is left is an owner question, already written down (question 1 of the review), and a missing C-14 stopgap comment in the code.
