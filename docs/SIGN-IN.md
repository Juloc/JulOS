# Sign-in centre (JulOS as OpenID Connect provider)

Status: built, in the code on `dev`; not yet released. JulOS is the one place where a person signs in, and every app of the family signs in **through JulOS** with the standard OpenID Connect flow. This page describes the code as it is; where the code and this page differ, the code is right and this page is the fault. How the centre came to be: [ON-BASE.md](ON-BASE.md) step 3b (decisions 11 to 13), the administration step 3c (decisions 18 to 21), how people come into an app step 3d and 3e (decisions 28 to 30, SECURITY-REVIEW-3.md (git history)).

## What it is, and what it is not

- **Authorization code with PKCE (S256) only.** No implicit or hybrid flow, no password grant, no client credentials, no refresh tokens, no dynamic registration, no consent screen (the apps are your own).
- **Our own small code on Microsoft's token library** (`Microsoft.IdentityModel.JsonWebTokens`: signing and checking of the JWTs). No ready-made OIDC server.
- **Every app keeps its own session.** The ID token is the proof, once, that JulOS vouched for the person. **Signing out at JulOS ends the app sessions** through back-channel logout.
- **People live in JulOS, with one role per app.** The pinned owner (setting `oidc.owner`) has `admin` in every app; anybody else, an administrator of JulOS too, needs a role given in that app, else there is **no code** and no token (page "No access", no redirect to the app).
- **The way in is the base's.** Without a session `/oidc/authorize` sends the person to the base's `/sign-in?next=...` (password and code, or a passkey, with the base's lockout and history) and back to the same request.

## Where it lives

| What | Where |
|---|---|
| Public doors (`/.well-known/openid-configuration`, `/oidc/jwks`, `/oidc/authorize`, `/oidc/token`, `/oidc/userinfo`, `/oidc/end-session`) | `Service/Hub/IssuerDoors.cs`; the list `RawDoors` in `Data/Hub/IssuerPaths.cs` |
| One service per rule | `Service/Hub/`: `CheckAuthorizeRequest`, `IssueAuthorizationCode`, `ExchangeAuthorizationCode`, `ReadUserInfo`, `ReadSignOut`, `ConfirmSignOutHint`, `SignOutThroughApp`, `DeliverLogoutTokens`, `ReadDiscovery`, `ReadJwks` |
| Pages a person sees | `Pages/Hub/IssuerPages.cs`: `/oidc/problem`, `/oidc/no-access`, `/oidc/signed-out`, `/oidc/end-session/confirm` |
| Rules, tokens, keys, flow store | `Logic/Hub/`: `IssuerRules` (pure), `IssuerTokens`, `IssuerKeys`, `IssuerFlow`, `IssuerApps`, `IssuerSettings`, `IssuerOwner`, `IssuerNet` |
| Back-channel call | `Integrations/Hub/LogoutDelivery.cs`, `IssuerHttp.cs`; the worker `Workers/Hub/IssuerLogoutWorker.cs` (every 3 s) |
| Administration (the owner alone) | pages under `/centre` (`Pages/Hub/Centre*.cs`, `App*.cs`), services `RegisterApp`, `UpdateApp`, `SetAppRole`, `SetAppEnabled`, `NewAppSecret`, `DeleteApp`, `SaveCentreAddress`, `RotateSigningKey`, `SetCentreOwner`; writes in `Logic/Hub/AppRegistry.cs` |
| How people come into an app | `Logic/Access`, `Service/Access`, `Pages/Access` (modes per app, invitation, request, the button "Zugang anfragen" on the page "No access") |
| Tests | `tests/JulOS.Tests/Hub/` (`IssuerFlowTests`, `IssuerLogoutTests`, `IssuerDoorsTests`, `IssuerHubClientTests`, `IssuerRulesTests`, `CentreTests`), `tests/JulOS.Tests/Access/AccessTests.cs` |

## The flow

```
App                              Browser                         JulOS
 |  redirect to /oidc/authorize ---->|-------------------------------->|  checks the app and the exact return address
 |                                   |                                 |  no session: /sign-in; session: role in this app? no: page "No access"
 |<------ redirect to the app: ?code=...&state=...&iss=... -----------|  code: 60 s, once, bound to app, address, PKCE challenge and JulOS session
 |  POST /oidc/token (secret, code, code_verifier) ------------------->|  checks all of it, issues ID token and access token (5 min each)
 |<----------------------------------- id_token, access_token ---------|
 |  checks the ID token (signature from /oidc/jwks, iss, aud, exp, nonce), creates ITS OWN session
 ...
 |<-------- POST logout_token (back channel) --------------------------|  when the JulOS session ends, for every app that got a token for it
```

- `max_age` and `prompt=login` ask nobody to sign in again (decision 117): they are checked for form only, the code is issued and `auth_time` tells the app when the sign-in was; `prompt=none` answers `login_required` or `access_denied` at once and shows nothing.
- **The session cookie is `SameSite=Strict`**, so a visit from another site arrives without it. The doors then answer once with a page that moves on by itself from JulOS's own site (no script; the mark `_bounced` prevents a loop), and the cookie comes along. As a result `prompt=none` across sites always answers `login_required`.
- Answers that go on to an address (the app, a page of the centre) are pages that move on by themselves (`GoOn`), never a 303, because the content policy has `form-action 'self'`. The answer is always a query (`form_post`, fragment and JWT modes are refused or answered as a query).
- An unknown app, a blocked app and a return address that is not entered **exactly** give the same page `/oidc/problem`, and never a redirect.

## The doors, one by one

They lie outside `/api` on the paths the apps know, are the reasoned exception to "every address needs a session" (SEC-03) and each protects itself. There is no CORS.

| Door | Protection |
|---|---|
| `GET /.well-known/openid-configuration` | public, read only; also `julos_display_name` ("JulOS") for the apps' button; 120 per minute and address |
| `GET /oidc/jwks` | public parts only (`kty`, `crv`, `x`, `y`, `kid`) |
| `GET /oidc/authorize` | app and exact return address registered; `response_type=code`, PKCE `S256` and `state` required, `nonce` supported, scope `openid` required; 120 per minute and address |
| `POST /oidc/token` | form body; `client_secret_basic` or `client_secret_post` (never both); code, address and PKCE verifier must match; ten wrong secrets lock the address for a growing time, **but the lock only turns away wrong secrets**; 60 per minute; `no-store` |
| `GET`/`POST /oidc/userinfo` | the access token in the `Authorization: Bearer` header only; valid while the session lives, the app is on and the person still has the role; 120 per minute |
| `GET /oidc/end-session` | RP-initiated logout, see below; 60 per minute |

The pages of the centre cannot be framed (`frame-ancestors 'none'`); only the authorize answers may be framed by JulOS itself, so an app in a window of the desk can sign in.

## Claims

ID token (`typ JWT`, `alg ES256`, `kid`): `iss` (the public address from the setting, never the `Host` header), `sub` (the person's stable id for the apps, `users.oidc_sub`), `aud` (the one `client_id`), `exp`/`iat` (5 minutes), `auth_time`, `nonce`, `sid` (this JulOS session for this app, not the cookie value), `amr`, `name` and `preferred_username` (scope `profile`), `role`. `amr` is `["pwd","otp"]` for password and code and `["hwk","user"]` for a passkey (no `mfa`); an app that wants a phishing-resistant sign-in checks for `hwk` ([PASSKEYS.md](PASSKEYS.md)). The access token is opaque, kept only as a hash, 5 minutes. A token is never a way into JulOS itself.

The same ES256 key signs two other tokens that are neither ID tokens nor hints: the logout token (`typ logout+jwt`) and the statement for a tool call (`typ tool+jwt`, [TOOL-STATEMENTS.md](TOOL-STATEMENTS.md)). `id_token_hint` refuses both.

## Sign-out

- **Settings** (decision 165). The ID token of an app of the family carries `locale`, `zoneinfo` and `base_ui` {`scheme`, `accent`, `density`} with what the person set (unset is absent). A change of one of the five puts an entry `settings` per app the person is signed in to into the queue of the logout tokens (trigger, migration 033); it goes to the same address as `settings_token` (a signed `settings+jwt`), with the same retries.
- **Back-channel logout** (OpenID Connect Back-Channel Logout 1.0). Every token exchange writes a **grant** (session, app, `sid`). The worker moves every grant whose session is no longer valid into the queue `oidc_logouts`, whatever ended it (sign-out, device removed, expiry, blocked person, password changed). Queued too: an app that is **blocked**, a person whose **role** in an app changed or was taken away, and a **reused code**.
- **Access ended** (claim `access_ended: true`, always with `sub`, never a `sid`). When a person may no longer use an app (the role taken or no longer offered by the app, the app switched off for them, the person blocked or deleted), every app of the family concerned gets **one** such token per person, also when the person has no session there, because they may hold keys without one; a block or delete tells every app of the family. The app then ends sessions, keys and links (base: `AccessEnding`). A sign-out, an account switch, an ended session or a new password never carries the claim, nor does blocking an app. Giving the role back does not bring keys back; the next sign-in clears the app's mark. An app of another platform is not told: it knows no such claim.
- **Delivery** (`DeliverLogoutTokens`): `POST logout_token=<JWT>` to the registered address of that app only, no redirect, no proxy, 5 seconds, the body of the answer is never read. Apps are served at the same time, one app in order up to its first failure. The entries are taken fairly across apps, and when an app was not reached the rest of its due entries wait as long as the failed one, so **a dead app holds no other back**. Retry after 10 s, 1 min, 5 min, 30 min (five tries), then it is final; when a token that says "access ended" is given up or may not be sent, the owner gets a notice that names app and person. If issuer or key are only missing for a while the entries wait 1 minute without using a try. History: `oidc.logout.ok` or `oidc.logout.failed` (plain, the reason only in the log). Deleting an app sends nothing (block it first when its sessions must end).
- **The target address** is checked when it is entered **and at every connection after the name is resolved** (base `Outbound` with the rules of `IssuerNet`): `https` (or `http` only in development), never loopback (outside development) or link-local; addresses of the local network only with the app's tick "App on the local network".
- **End-session** (`GET /oidc/end-session`). With a valid `id_token_hint` (we signed it, an app that is **on**, `sid` and person fit **this** session: `ConfirmSignOutHint`) the session ends at once. Otherwise the door sends the browser to the page `/oidc/end-session/confirm`, a form that carries the base's one-time form token bound to the session (SEC-04) and posts to that same page; only that post signs out. Afterwards the browser goes back to `post_logout_redirect_uri` only for a valid hint of an app that is on and an address that is entered exactly (`IssuerRules.PostLogoutTarget`, one place for door and page); in every other case to `/oidc/signed-out`, which offers a link back only for an app that is on and has exactly one address entered. A logout token or a tool statement is never a hint.

## Several accounts on one browser

Base decision 1156 (`SeveralAccounts`): each account signs in once with its own password or passkey and is then switched in one press; a kept session answers nothing, at the centre either. When an account leaves the active place (switch, another account, sign-out):

1. Its session is marked as kept aside; from then on it gives no code, no grant, no userinfo.
2. Its grants move into the logout queue, its codes, access and refresh tokens go. A code exchange under way holds the session row, so the switch waits and then ends that grant too; a grant younger than 30 seconds is told a second time after 20 seconds (the app may not have made its session yet).
3. The queue is sent at once; the person waits at most 3 seconds. Each app ends the sessions of that `sid` and the next silent sign-in is the next person.
4. An app that did not take its token: the desk on this browser keeps its windows, widgets and tile closed for every other person and says why. Such a token is never given up (every 30 minutes after the fifth try). It opens again when the token arrived, when the person it belongs to is back, or when the app signed in anew on this browser. An app of the family gets its back-channel address from its sign-in address when none was entered (`AppRules.FamilyBackchannel`; migration 036 for those registered before); any other app without one stays closed for other persons there as long as a session can live (180 days). All closed apps stand in one notice.

5. While the browser holds more than one account the desk adds `desk_as=<sub>` to what it opens; an app on this base ends a session of anybody else, also one of its own password or passkey. An app that names an older base stays closed meanwhile. Every grant remembers its browser, so a logout token queued by any way (role lost, app blocked, session ran out) keeps the app closed there.

Which answers to a logout token count as what: base decision 1156.

Not covered: a session an app made with its own password or passkey when the app is opened by its own address or from another site than the desk; a link from a notice or a bookmark that opens a closed app in a tab of its own.

## Keys

ES256 (P-256). The private part lies in the database only sealed (`SecretBox`, the row's id as associated data) and only for the active key. A rotation (`/centre/keys/rotate`) retires the old key: its private part is deleted at once, its public part stays in the JWKS for 10 minutes (token life plus 5) and in the database for 30 days (for hints). The key objects are cached for 30 seconds; a reload keeps the objects of unchanged rows and disposes the ones it dropped one reload later. **A wrong server key** (`JULOS_SECRET_KEY` or `secret.key`): the active key cannot be opened, the centre answers 503, and nothing is deleted or replaced; with the right key it goes on. "Renew" is the owner's deliberate step.

## Setting it up

- The **public address of JulOS** (`oidc.issuer`: `https`, no path; `JULOS_PUBLIC_URL` or `/centre/address`) is the `iss` of every token. Until it is set the centre is off. The owner is pinned (`oidc.owner`, first the oldest active administrator) and changes only on purpose (`/centre/owner`); if the pinned account is gone nobody is owner until the row `oidc.owner` is deleted from `instance_settings`.
- Per app (`/centre/apps/new`, `/centre/apps/<id>`, owner alone): name, **return addresses** (exact, one per line; `https`, or `http` only to `localhost`, `127.0.0.1`, `[::1]`, `*.localhost`; no wildcard, fragment or user:password), addresses after sign-out, the back-channel address, the roles the app knows, the tick "App on the local network". The secret (256 bit, stored as a SHA-256 hash, compared in constant time) is shown **once**; a new one stops the old one at once. Every change asks for a fresh proof where the service declares a step-up (`StepUp`), and is in the history.
- Roles: the keys must be the app's own role keys; a role the app drops is taken from everybody who had it (their sessions in the app end).
- How people come into an app (mode per app: invite, members, approval, open; invitation; the request) is in SECURITY-REVIEW-3.md (git history) and `Logic/Access`.
- An app can create its own client by sending the owner to the base's connect page (`want=ai,signin`); the exchange is in [SCOPE-HUB.md](SCOPE-HUB.md), part (e). The apps in a window of the desk: [ON-BASE.md](ON-BASE.md) step 5.
- **Two services on one machine** (development, containers): browser, app and JulOS must use the same address for each of them (the issuer is in every token, the return address is compared exactly). One Docker network, a name under `.localhost` per service used as the network alias, the same port inside and outside, `JULOS_PUBLIC_URL=http://julos.localhost:<port>`, and the tick "App on the local network" for the app.

## Threats and what answers them

- **Stolen or guessed code:** 256 bit, 60 seconds, once, only a hash stored, bound to app, address, PKCE challenge and session; a wrong address or verifier burns it. A code presented twice revokes what it gave (access token deleted, logout token for the app's session); redeeming, grant and access token are one transaction.
- **Code injection, open redirect, mix-up:** PKCE S256 required with the verifier compared in constant time, `state` required, exact return address, no wildcard, `iss` in the response and in every token (RFC 9207), the issuer is a setting.
- **App secret guessed:** see the token door; a blocked app gets nothing at any door (no code, no token, no userinfo, no way back after a sign-out).
- **Person without a role:** no code and a page; checked again at the exchange and at userinfo.
- **Forged token:** the algorithm is fixed (`none` and HS256 never accepted, also not for a hint), `aud` is exactly one client.
- **Cross-site request:** the administration is pages with the base's form token and origin check, owner only; end-session asks first unless the hint fits the session. **Known limit:** the bounce lifts `SameSite=Strict` for `authorize` and `end-session` (GET): any site can make a signed-in person's browser ask for a code, but the code goes only to the registered return address and only an app that checks `state` accepts it.
- **Stolen database dump:** secrets, codes and access tokens are hashes; the signing key is sealed with the server key, which is not in the database.

## What is missing on purpose

Refresh tokens, dynamic client registration, implicit/hybrid/password flows, `form_post` answers, consent screens, pairwise subject identifiers, encrypted ID tokens, session management through an iframe or front-channel logout, several owners, roles with rights (a role is a key the app interprets), deleting an app and ending its sessions in one step.

## What a security review should look at first

1. `Service/Hub/ExchangeAuthorizationCode.cs` and `Logic/Hub/IssuerFlow.cs`: the redeem transaction (what burns a code, the replay path), the grant and queue statements, `IssuerFlow.Valid` (a copy of the base's session rule, kept equal by `IssuerDoorsTests`).
2. `Service/Hub/CheckAuthorizeRequest.cs` and `IssueAuthorizationCode.cs`: the order of the checks, the role test, `max_age` and `prompt` (form only, decision 117).
3. `Service/Hub/IssuerDoors.cs`: client authentication parsing (Basic, form), the bounce and its loop guard, the end-session rules, the rate limits.
4. `Logic/Hub/IssuerKeys.cs`: creation race, the sealed private key, rotation, what `id_token_hint` accepts (`IssuerTokens.ReadHintAsync`).
5. `Logic/Hub/AppRegistry.cs` and the services of the administration: owner check, "Really?" (the base's `StepUp`, decision 762), role change ends sessions.
6. `Integrations/Hub/LogoutDelivery.cs`, `Logic/Hub/IssuerNet.cs`: the target filter at connect time, no redirect, no proxy, no body read.
7. `Logic/Access/JoinHook.cs`, `AppJoin.cs`, `Service/Access/AskServices.cs`: who gets a role when a person registers or asks.
