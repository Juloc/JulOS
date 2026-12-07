# Changelog

Versions follow SemVer. The version stands in `Directory.Build.props`.

## Unreleased

- The command `import-accounts`: carries the accounts of a restored old JulOS (people with their ids, password hashes, authenticator secrets re-sealed, recovery codes, passkeys, the sub the apps know them by, the security history, owner as administrator) into an empty new database in one transaction. Migration `001_person_sub.sql`.
- The sign-in centre (OIDC issuer) of the old JulOS, on the same addresses: discovery, `/oidc/authorize`, `/oidc/token`, `/oidc/jwks`, `/oidc/userinfo`, `/oidc/end-session` and the back-channel logout; code flow with PKCE S256, ES256 ID tokens with the role of the person in the app, the sign-in and the confirmation as pages of the base. Migration `002_issuer.sql`. `import-accounts` now also carries the apps (client id and secret as they are), the roles per app, the signing keys (re-sealed with the new key) and the address of the centre.

- The administration of the sign-in centre, for its owner: `/centre` (the apps with state, roles and sessions, the address, the owner, the signing keys), register an app (the secret is shown once), change, block and unblock, a new secret, remove, the role of each person per app (give, change, take away), the address of the centre, hand over to another administrator and rotate the signing key; every step asks for a proof and writes a history line. **Behaviour change against 3b:** only the pinned owner (the setting `oidc.owner`, carried by `import-accounts`) is `admin` in every app; another administrator of JulOS has the role of `oidc_roles` like anybody else.
- `SignToolStatement` signs the statement of the hub for one tool call of the `ai` app (`tool+jwt`, 30 seconds), as the old centre did and as the tool door of the base accepts it.

## 0.1.0

- Made from base 2.0.0-dev.8 with `new-app.sh`.
- Start page only; the example feature of the start app is removed. The move is planned in `docs/ON-BASE.md` of the repository root.
