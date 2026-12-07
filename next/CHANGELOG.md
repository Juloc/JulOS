# Changelog

Versions follow SemVer. The version stands in `Directory.Build.props`.

## Unreleased

- The command `import-accounts`: carries the accounts of a restored old JulOS (people with their ids, password hashes, authenticator secrets re-sealed, recovery codes, passkeys, the sub the apps know them by, the security history, owner as administrator) into an empty new database in one transaction. Migration `001_person_sub.sql`.
- The sign-in centre (OIDC issuer) of the old JulOS, on the same addresses: discovery, `/oidc/authorize`, `/oidc/token`, `/oidc/jwks`, `/oidc/userinfo`, `/oidc/end-session` and the back-channel logout; code flow with PKCE S256, ES256 ID tokens with the role of the person in the app, the sign-in and the confirmation as pages of the base. Migration `002_issuer.sql`. `import-accounts` now also carries the apps (client id and secret as they are), the roles per app, the signing keys (re-sealed with the new key) and the address of the centre.

## 0.1.0

- Made from base 2.0.0-dev.8 with `new-app.sh`.
- Start page only; the example feature of the start app is removed. The move is planned in `docs/ON-BASE.md` of the repository root.
