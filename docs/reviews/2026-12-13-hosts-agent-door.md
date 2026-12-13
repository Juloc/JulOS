# Review 2026-12-13: hosts-agent-door

A Fable reviewer, then a Fable verifier that tried to refute each finding. Only confirmed findings are in 2026-12-13-FIXES.md.

## HAD-01 (medium, confirmed)

`src/JulOS/Service/Hosts/ForwardServices.cs:20` The agent door trusts the person an app names; the app's key is not bound to the person who agreed (DATA-03). The same holds for the hosts door (AgentDoorServices.cs:72).

**Scenario:** An administrator connects an app with the scope `agent`. The consent text says "the agents on your machines" (docs/AGENT-DOOR.md:7). ConnectedApps.PassAsync only checks key and scope; ResolveForwardTarget then takes any active person's sub from X-JulOS-Person. The app, or anyone who holds its key, can send /v1/host/* requests to the system service of every person's machine and list every person's machines, although only one person agreed. This follows decisions 56/57, but the consent wording and the docs ("the person agrees") promise less than the code gives. I did not check whether the consent page limits who may grant `agent`.

**Verifier:** The code facts hold: HostDoors.CheckForward/CheckApp only call ConnectedApps.PassAsync(ctx, scope) (base ConnectStore.cs:330, key + scope, no person), and ResolveForwardTarget/ReadHostsForApp take any active person's sub from X-JulOS-Person (PersonSubs.FindAsync). But this is the recorded design, not a DATA-03 breach: decision 42 says literally "Any app with the right may ask for any active person", decisions 56/57 reuse it, and the statements still name the owner. The connect pages are all BasePermissions.Settings (ConnectPage.cs:20, ConnectAskPages.cs:14), so only an administrator grants the scope. What remains real is the wording: en.txt:640/641 ("your machines"), docs/HOSTS-DOOR.md:7 and docs/AGENT-DOOR.md:7 ("The person agrees", "your machines") promise one person's machines while the key reaches every active person's. Severity is low (text/doc), not medium.

## HAD-02 (medium, confirmed)

`src/JulOS/Service/Hosts/AgentDoorServices.cs:30` Re-pairing replaces the token of a role but does not close the open link that was opened with the old token.

**Scenario:** A machine has a connected agent. The person presses "pair again" and redeems the new code (HostStore.RedeemAsync overwrites token_hash). RedeemAgentCode never calls AgentLinks.Disconnect, so the link opened with the now invalid token stays in _links. AgentLinks.For keeps sending app requests and updates to it until a new agent of the same role connects. If the new agent runs elsewhere or fails to start, the old agent is served without end and shown as online.

**Verifier:** HostStore.RedeemAsync (HostStore.cs:87-90) overwrites token_hash for (host_id, role); RedeemAgentCode (AgentDoorServices.cs:25-33) has no AgentLinks and never disconnects. The token is checked only once in HostDoors.Link (FindAgent before the WebSocket is accepted), so the old link stays in _links under (host, role): AgentLinks.Get/For/Of/Status keep returning it, the forward door and UpdateAgent keep using it, and it shows as online, until a new link of the same role replaces it (AgentLinks.cs:77) or it ends by itself. The page text even promises the opposite: host.pair_again_text "an agent stops when the new one of its kind has paired". Normally the installer restarts the agent on the same machine, so the window is short; it stays open when the new agent runs elsewhere or never connects (the case of a leaked token).

## HAD-03 (medium, confirmed)

`src/JulOS/Service/Hosts/HostDoors.cs:105` A link can register after its token was revoked: the token is checked once, the link is put into _links only after the handshake (up to 10 s), and Disconnect runs before the commit.

**Scenario:** (a) An agent reconnects: FindAgent passes, the hello is still awaited. The person removes the agent or deletes the machine now: links.Disconnect(host) finds nothing, then RunAsync registers the link (AgentLinks.cs:77). (b) DeleteHost/RemoveAgent call Disconnect inside the transaction (HostServices.cs:64, 98); an agent that reconnects before the commit still passes FindAgent. In both cases a revoked agent stays connected. After a later re-pairing of only the other role, AgentLinks.For returns this stale link for its role, because it never compares the wanted link with the enrolled roles.

**Verifier:** Traced: HostDoors.Link checks the token once (FindAgent), then AcceptWebSocket and AgentLinks.RunAsync; the link enters _links only after HandshakeAsync (HelloTimeout 10 s, AgentLinks.cs:66-78). AgentLinks.Disconnect only removes what is in _links, so a revoke during the handshake finds nothing and the link registers afterwards; nothing re-checks the token. A holder of a token can stretch this window on purpose by delaying the hello, so it is not only a chance race. (b) also holds: DeleteHost/RemoveAgent call links.Disconnect inside Run, before the transaction commits, so a reconnect that reads before the commit still passes FindAgent (window of milliseconds). Effect is limited while the rows are gone: ResolveForwardTarget answers no_agent/not_found and HostViews shows nothing, but UpdateAgent/links.Of still reach it, and after a re-pairing of only the other role AgentRoute.Pick returns the stale link as `wanted` (it checks `enrolled` only for the fallback). Severity rather low to medium.

## HAD-04 (low, confirmed)

`src/JulOS/Integrations/Agents/AgentLinks.cs:77` The replacement of a link is not atomic.

**Scenario:** Two connections of the same agent (host, role) arrive while an old link ends. TryGetValue finds `old`, TryUpdate fails because old was removed or replaced meanwhile, and the else branch `_links[key] = link` overwrites the other new link without disconnecting it. That link keeps running outside the dictionary (heartbeats keep it open) and is never closed or used.

**Verifier:** AgentLinks.cs:77-78: `if (TryGetValue(old) && TryUpdate(key, link, old)) old.Disconnect(); else _links[key] = link;`. When TryUpdate fails because another new link B replaced `old` meanwhile, or when two new links both find no entry, the else branch overwrites B without B.Disconnect(). B's LoopAsync keeps running (the agent's heartbeats reset the idle timer), its finally does TryRemove(key, B) which fails harmlessly, and B is never used or closed by the server. It needs two connections with the same token at the same moment (a cloned token or an overlapping reconnect), so it is rare; low is right.

## HAD-05 (low, confirmed)

`src/JulOS/Service/Hosts/HostDoors.cs:39` The agent's doors count tries by the raw RemoteIpAddress string in the app's own Hits, not by the base's client address key that ConnectedApps.LimitKey uses (duplicated logic).

**Scenario:** A caller with an IPv6 prefix changes its address on every request. The per-address limit of 10 a minute at /api/agent-link/enroll (line 67) never hits, and 60 requests a minute fill the global bucket `enroll:all`. Every real enrolment then gets 429 for as long as the caller goes on. Pairing can be blocked from outside without any key.

**Verifier:** HostDoors.Ip (HostDoors.cs:39) uses ctx.Connection.RemoteIpAddress.ToString(), while the base counts by ClientAddress.Key (base/src/Base.Accounts/Logic/ClientAddress.cs: IPv4-mapped folded, IPv6 cut to /64), which WebClientReader and ConnectedApps.LimitKey use. So a caller inside one IPv6 /64 gets a fresh `enroll:<ip>` bucket per address, the 10-a-minute limit never hits, and `enroll:all` (60 a minute, line 67) fills: real enrolments get 429. Note the global bucket can also be filled from 6 different IPv4 addresses (10 each), so the fix raises the bar but the global cap stays a deliberate trade for the 50-bit code. Same raw key at the link door (line 94).

## HAD-06 (low, confirmed)

`src/JulOS/Pages/Hosts/HostPage.cs:46` The role line says "answered by the old agent" from the words alone; the routing also requires the row to be legacy. The word `desktop` comes from the platform, not the role (AgentLabels.NormalizeCaps, AgentLink.cs:324).

**Scenario:** A machine has only a new, non-legacy system service whose platform does not end in `-host`. NormalizeCaps adds `desktop`, so the page shows `host.role.by_old` for the desktop line, and the hosts door reports kind `desktop` with the cap `desktop` (docs/HOSTS-DOOR.md:29 says `desktop` only when a session agent exists). AgentRoute.Pick refuses the fallback (not legacy), so every non-host path answers `agent_offline`. The page and the door promise something the routing refuses. I did not check which platform names the agent really sends.

**Verifier:** The mismatch of the two rules is real: HostPage.RoleLine (HostPage.cs:45-46) shows host.role.by_old as soon as any agent's words hold the role; AgentView carries no Legacy flag at all (HostViews.AgentOf), while AgentRoute.Pick also demands legacy(other) (AgentRoute.cs:34) and RedeemAsync sets legacy = false on every new enrolment. The reviewer's exact example is not reachable with the shipped agent: the system service always reports platform linux-host (julos-agent.py:2124, 3085), so NormalizeCaps adds no `desktop`. A reachable case is a single agent started without --role and newly enrolled (desktop_hello line 2138 reports desktop + host, row not legacy): the page says the host line is "answered by the older single agent" and the hosts door lists the cap `host`, but every /v1/host/* request gets agent_offline. Low is right.

## HAD-07 (low, refuted)

`src/JulOS/Service/Hosts/HostServices.cs:126` The update limit answers with the error of the enrolment codes.

**Scenario:** A person presses "update agent" more than 6 times in a minute. UpdateAgent returns HostErrors.TooManyCodes (`host.too_many_codes`, "Too many codes in a short time"), a text about something the person did not do (I18N-02: a code with its own fitting text).

**Verifier:** UpdateAgent does return HostErrors.TooManyCodes (HostServices.cs:126), but the person does not see "Too many codes": a page turns the code into err.host.too_many_codes (I18N-02), and that text is generic in both languages: en.txt:634 "Too many tries in a short time. Please wait a moment.", de.txt:634 "Zu viele Versuche in kurzer Zeit. Bitte kurz warten.". It fits the update limit. I18N-02 is met (the code has a text). Only the code name and the English log message ("Too many codes") are imprecise, which is a naming nit, not a wrong text for the person.

## HAD-08 (low, confirmed)

`src/JulOS/Pages/Hosts/HostPage.cs:36` A post with an unknown `do` reports success.

**Scenario:** A post to /hosts/<id> with a missing or unknown `do` field redirects with the notice `host.saved`, although nothing was saved (C-03 in spirit: a false success). It should be an error or a redirect without a notice.

**Verifier:** HostPage.Post (HostPage.cs:35-36): the default branch of `switch (form.Get("do"))` redirects with the notice host.saved ("Saved.") although no service ran. The page's own buttons always send a known `do`, so it only shows for a hand-made or broken post; low, but the false success is traceable.

## HAD-09 (low, confirmed)

`src/JulOS/Pages/Hosts/HostNewPage.cs:53` Rename, pair and delete opened from the machine's page lead back to the list, not to the machine.

**Scenario:** On /hosts/<id> the person opens "rename" (HostPage.cs:78). Save redirects to /hosts, and cancel/close of the rename (line 59-61), pair (HostPairPage.cs:38) and delete dialogs point to /hosts. Without script, and after a save with script, the person lands on the list instead of the machine they were on. AgentRemovePage does it right and goes back to /hosts/<id>. Not checked in a browser.

**Verifier:** Traced in code: HostRenamePage.Post redirects to "/hosts" (HostNewPage.cs:53) and its DialogCard close and cancel are "/hosts" (59-61); HostPairPage's confirm cancels to "/hosts" (HostPairPage.cs:38); HostDeletePage cancels to "/hosts". HostPage.cs:59-61 opens all three from /hosts/<id>, so from there a rename save and every cancel without script lands on the list. AgentRemovePage returns to /hosts/<id>. Two limits: the same dialogs are also opened from the list (HostsPage.cs:63-66), where /hosts is right, so a fixed target cannot fit both; and with script the dialog opens over the page, where close behaviour was not checked in a browser. Delete's success going to /hosts is correct. A look-and-flow nit, low.

## HAD-10 (low, confirmed)

`src/JulOS/Integrations/Agents/AgentLink.cs:171` Dead code carried over from the old JulOS.

**Scenario:** No caller in src or tests for: AgentLabels.HostSupport with MinDesktopHostVersion (AgentLink.cs:314, 332), AgentLabels.PrintableLines (368), the whole progress path (no caller passes onProgress to RequestAsync, so case "progress", AgentProgress and PrintableIndented never run: 171-183, 295, 359), the empty HandleBinary (189), AgentLinks.IsOnline (AgentLinks.cs:49), AgentLinkStatus.Since (never read), UpdateOutcome.AgentSaid with AgentUpdater.ErrorText (AgentUpdater.cs:7, 36-52: computed, never shown), and AgentCredentials.IsRole, a pure pass-through to AgentRoute.IsRole (AgentCredentials.cs:18).

**Verifier:** Checked with grep over src and tests/JulOS.Tests: no caller of AgentLabels.HostSupport (its only use of MinDesktopHostVersion), AgentLabels.PrintableLines, AgentLinks.IsOnline; nobody reads AgentLinkStatus.Since or UpdateOutcome.AgentSaid (so AgentUpdater.ErrorText is computed for nothing); the only RequestAsync caller (ForwardServices.cs:56) passes no onProgress, so case "progress", AgentProgress, Pending.OnProgress and PrintableIndented never run. Two items are overstated: HandleBinary is called (AgentLink.cs:113) and is an intended, commented drop of binary frames, not dead code; AgentCredentials.IsRole has one caller (HostStore.cs:69) and is only a redundant pass-through.

## HAD-11 (low, confirmed)

`src/JulOS/Service/Hosts/AgentDoorServices.cs:12` The refusals of one door mix languages in fixed strings.

**Scenario:** A wrong enrolment code answers `Der Code ist ungültig oder abgelaufen.` and `Nicht angemeldet.` in German, while every other answer of the same doors (HostDoors.cs:66-77: "Too many tries", "The request is not valid.") is English. The installer shows a mix of both to the person, whatever their language (I18N-01/02: texts go through Texts or carry a code with a text).

**Verifier:** AgentRefusals.BadCode carries the German message "Der Code ist ungültig oder abgelaufen." and HostDoors.Enroll sends it as is (HostDoors.cs:81, no.Message), while the same door answers "Too many tries, please wait a moment.", "The request is too large.", "The request is not valid." in English. The agent prints the message to the person (julos-agent.py enroll: "Einrichtung abgelehnt (%d): %s"). I18N-02 asks for a stable code plus an English message. One part is overstated: "Nicht angemeldet." (AgentRefusals.Unknown) is never sent, because HostDoors.Link writes its own "Not signed in." (line 101); that German string is only an unused message.

## HAD-12 (low, confirmed)

`src/JulOS/Integrations/Agents/AgentLink.cs:166` The answer limit counts UTF-16 characters, not bytes, and the docs name 600 kB.

**Scenario:** An agent answers with a body of 400,000 two-byte characters (800 kB of UTF-8). `json.Length > MaxResponseBytes` is false, so the answer passes although docs/AGENT-DOOR.md:92 promises 502 `agent_bad_answer` above 600 kB. An answer over 1,000,000 bytes breaks the whole link (ProtocolViolation, line 146): the app gets `agent_offline` instead of `agent_bad_answer`, and every other running request to that agent fails too.

**Verifier:** AgentLink.cs:166 compares `json.Length` (UTF-16 chars of GetRawText) with AgentLimits.MaxResponseBytes = 600_000 (AgentReply.cs:18). A body of 400,000 two-byte characters is 800 kB of UTF-8, below MaxTextBytes (1,000,000, ReceiveAsync) and below 600,000 chars, so it passes although docs/AGENT-DOOR.md:92 names 600 kB. A message above 1,000,000 bytes throws ProtocolViolation in ReceiveAsync; LoopAsync ends, every pending request gets AgentUnavailableException with the default failure, and ForwardAgentRequest maps that to agent_offline (ForwardServices.cs:61), not agent_bad_answer; the link closes for all running requests. Low is right (the agent is the person's own).
