# Standard OIDC clients

JulOS is the sign-in centre of its own apps, which carry the base and use its client. This page is about the other kind: an app of another platform that has **no base code** and signs in with a standard OIDC client library (a stock handler of its framework). The branch `feat/oidc-standard-clients` makes the centre serve it, without changing what today's base apps see.

The centre is the issuer in `src/JulOS/Logic/Hub/` and `src/JulOS/Service/Hub/` (decisions 11 to 13, 18, 113 to 117). This page has three parts: what a standard client needs, what the centre had before this branch, and what the branch adds.

## 1. What a standard client needs

A stock client library does these things, and nothing else. It asks the discovery document once, then:

1. reads `issuer`, `authorization_endpoint`, `token_endpoint`, `jwks_uri`, `userinfo_endpoint`, `end_session_endpoint` and the lists (`scopes_supported`, `id_token_signing_alg_values_supported`, `code_challenge_methods_supported`, `grant_types_supported`, `token_endpoint_auth_methods_supported`) from it, and refuses a document whose `issuer` differs from the address it was given (so the issuer must be written without a trailing slash and the document must answer at the address the library builds: the well-known path with and without a trailing slash);
2. sends the browser to the authorization endpoint with `response_type=code`, a `state`, a `nonce`, PKCE (`S256`) and the scopes it wants, among them `openid`, `profile`, `email`, a roles scope and `offline_access`;
3. posts the code and the verifier to the token endpoint with its secret (in the form or in the `Authorization` header) and checks the ID token against the key set at `jwks_uri` (signature with the key named by `kid`, `iss`, `aud`, `exp`, `nonce`). Most libraries accept RS256 everywhere; ES256 is not accepted by every one;
4. keeps its own session, and calls its own back end with the access token as a Bearer token: the back end checks it against the same key set (a signed JWT, `aud` = its client id) and reads the person's role from it;
5. renews with the refresh token (`grant_type=refresh_token`); the new refresh token replaces the old one;
6. signs out through `end_session_endpoint` (with `id_token_hint` and `post_logout_redirect_uri`) and accepts the back-channel logout token at its own address (type `logout+jwt`, `sid` and `sub`, the `events` claim, no `nonce`).

What the library cannot do: read anything that is not in the document or the key set, run code of the platform it does not know, or follow a rule such as "a token is opaque, ask the issuer". It never sends a JulOS-specific field.

## 2. What exists

| Need | State before this branch |
|---|---|
| Discovery (`/.well-known/openid-configuration`) | Served, issuer without a trailing slash, `S256`, `client_secret_basic` and `client_secret_post`, back-channel flags, `end_session_endpoint`. Lists only `openid`, `profile`, `code`/`authorization_code`, ES256. One spelling of the path. |
| JWKS (`/oidc/jwks`) | Served, EC P-256 keys only (`kty`, `crv`, `x`, `y`, `kid`, `alg`), active key plus retired keys during their grace. |
| Authorization code + PKCE | Served. `CheckAuthorizeRequest` requires `S256` and a well-formed challenge from every app, `plain` is refused, the return address is compared exactly, an unknown or blocked app gets an error page and no redirect. Code: 60 seconds, single use, hash only, reuse revokes what came of it. |
| Token endpoint | `authorization_code` only. Secret by form or Basic, wrong logins counted per address, constant-time comparison, same answer for an unknown app. Returns an opaque access token (5 minutes, hash only) and a signed ID token. |
| Roles | One role per person and app (`oidc_roles`), the owner of the centre is `admin` everywhere. The ID token and userinfo carry `role` always. No entitlements, no quotas, no role scope. |
| Access token | Opaque, only valid at `/oidc/userinfo`. An app cannot verify it itself. |
| Refresh tokens | None. `offline_access` is passed over. |
| Signing | One active ES256 key (`oidc_keys`, private part sealed with `SecretBox`), rotation by the owner, retired keys in the JWKS for the lifetime of a token plus five minutes. A database rule allows exactly one active key. |
| Back-channel logout | Served: a queue (`oidc_logouts`), a signed `logout+jwt` per grant, retries, fair taking across apps, address checks. It is queued when a session ends (any way), and by `AppRegistry.EndSessionsAsync` on a role change or removal, a role dropped from the app, a block and a re-link. |
| Client ids | 32 hex characters made by the centre; `LooksLikeClientId` refuses anything else. |
| Access only with a role | Served: no role, no code (the "no access" page, or `access_denied` for `prompt=none`); re-checked at the exchange and at userinfo. |
| Registering an app | By the owner on a page of the centre, or by a link (`LinkStore`). A secret is shown once, only its hash is stored. |

Two facts shape the design. Every change that must end an app's sessions already runs through one statement, `IssuerFlow.EnqueueSql` (used by `AppRegistry.EndSessionsAsync`), so refresh tokens can be revoked in the same place. And a role of a person in an app is read in one place, `IssuerApps.RoleOfAsync`.

## 3. What this branch adds

Migration `021_standard_clients.sql` (020 belongs to `feat/session-grant-dangerous`). Everything below is for the new kind of client unless it says otherwise; a base app is read as it was (decision 124).

1. **Discovery and key set as a standard client wants them.** `scopes_supported` lists `openid`, `profile`, `email`, `roles`, `offline_access`; `grant_types_supported` adds `refresh_token`; `id_token_signing_alg_values_supported` lists the algorithms that have a key (ES256 always, RS256 once a client uses it); the document answers at both spellings of the well-known path. The key set lists the RSA key with `kty`, `n`, `e`, `kid`, `alg` next to the EC key.
2. **Authorization code + PKCE.** PKCE (`S256`) stays required, now for every app: that is already the behaviour for the existing apps, so nothing is loosened and the new kind needs no flag. `plain` and a missing challenge are refused; the verifier is checked at the exchange. `client_secret_post` and `client_secret_basic` stay. A client id may now also be a slug.
3. **The `roles` scope.** With `roles` the ID token, the access token and userinfo carry `role` (one string), `entitlements` (the permission keys of the app that name the person's role) and `mat_quotas` (a map of quota key to a number or null for no limit; empty until quotas exist). A stored declaration per app (its roles, most powerful first, and its permissions with their roles) is the source: `oidc_apps.roles` keeps the order, the new table `oidc_app_permissions` the permissions. `AppDeclaration.SetAsync` writes it (a later step fills it from the app); tests set it directly. `groups` is left out. A base app keeps its `role` claim whatever it asked.
4. **A signed access token.** For the new kind the access token is a JWT (`typ` `at+jwt`) signed like the ID token: `iss`, `sub`, `aud` = client id, `client_id`, `scope`, `exp` (5 minutes), `iat`, `jti`, `sid`, and the role claims with `roles`. Userinfo accepts it too (and keeps its row so a revoked family also stops userinfo). A base app keeps its opaque token.
5. **Refresh tokens** with `offline_access` (new kind only). Opaque, stored as a hash, rotated at every use, bound to the session, the person and the app. The old one dies; showing a dead one deletes the whole family and the access tokens that came of it and queues the logout of that session. At every refresh the secret, the client being enabled, the session and the person's role are checked again. Revoked on sign-out (the session ends), on a role change or removal (the same statement that queues the back-channel logout), on disabling or deleting the client, and on a new secret.
6. **Back-channel logout** as before (`logout+jwt`, `sub` and `sid`, `events`, no `nonce`), now signed with the client's algorithm. It is sent to `backchannel_logout_uri` on sign-out and on a role change or removal; that path already existed and is now covered by a test for a standard client.
7. **Signing algorithm per client.** `oidc_apps.id_token_signed_response_alg` is `ES256` (default, existing apps) or `RS256` (default for the new kind). The RSA key (2048 bit) is made with .NET's `RSA` class, sealed, rotated and retired exactly like the EC key, one active key per algorithm (the unique index now names the algorithm), made when the first RS256 client needs it. Tests verify ES256 and RS256 tokens with Microsoft's `JsonWebTokenHandler`, with keys read from the key set.
8. **A client of the new kind** by a Logic method for the later store door: `StandardClients.UpsertAsync(tx, slug, origin, paths, ...)` gives the secret (shown once), `RemoveAsync` deletes it. The slug is the client id (lowercase letters, digits, dashes, 2 to 40). Redirect address = origin + callback path, after sign-out = origin + signed-out path, back-channel = origin + path or none. No new page; the client shows in the centre's list of apps like any app.
9. **Access only with a role.** Unchanged and tested for the new kind: no role, no code, and again at the exchange, at every refresh and at userinfo. The owner of the centre has no `admin` role in an app that does not declare one: the first (most powerful) declared role counts for them.

Not in this branch: filling the declaration from the app, quotas, `groups`, a page for the new kind, and a store door that calls `StandardClients`.

## 4. A foreign app's client (decision 129)

The "later store door" of section 3 is `POST /api/store/v1/oidc-client` of the docker app's own door (`docs/STORE-LINK.md`, "Foreign apps"). The docker app installs an app of another platform from its catalog (`foreign: true`) and asks JulOS for its client first, so signing in works at the app's first start:

1. **Made by the door.** `StandardClients.UpsertAsync` with the client id = the app id, the origin the docker app gives, the paths it names (default `/signin-oidc`, `/signout-callback-oidc`, `/backchannel-logout`; `""` is none, which `StandardPaths.SignedOut` now allows: the client then registers no address after sign-out), RS256, the default roles `admin` and `user`, the back channel allowed in the private network (the app is on the same network as the docker app). The secret is in the first answer only; a repeat call changes the addresses and keeps it.
2. **The row `foreign_clients`** (migration 022) says that this door made the client: the app id, the origin and the paths (what the later changes need), the hash of the notify token and the version of the secret it belongs to. It is deleted with the client. A client that exists without this row is never changed or removed by the door.
3. **The roles come from the app.** Every 10 minutes the client's own `GET <origin>/api` is read (`roles`: 1 to 12 role keys) and the roles the client does not have yet are APPENDED at the end; nothing is removed or reordered, the first role and the registration default role stay (removing and ordering is the owner's job in the centre); an app that says nothing usable changes nothing. The owner of the centre holds the first role without a row.
4. **Removed by the door.** `DELETE /api/store/v1/oidc-client?app=` calls `StandardClients.RemoveAsync`; sessions, tokens and refresh rows go with the client.
5. **The app can tell its people things** with the notify token (`POST /api/apps/notify/v1/foreign`): the token is not a client secret and opens nothing else.

What the client has to do is section 1: a stock library with the issuer, the client id and the secret from the answer, PKCE, the scopes `openid profile email roles offline_access`.

