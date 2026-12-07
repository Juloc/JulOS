# Changelog

Versions follow SemVer. The version stands in `Directory.Build.props`.

## Unreleased

- The command `import-accounts`: carries the accounts of a restored old JulOS (people with their ids, password hashes, authenticator secrets re-sealed, recovery codes, passkeys, the sub the apps know them by, the security history, owner as administrator) into an empty new database in one transaction. Migration `001_person_sub.sql`.

## 0.1.0

- Made from base 2.0.0-dev.8 with `new-app.sh`.
- Start page only; the example feature of the start app is removed. The move is planned in `docs/ON-BASE.md` of the repository root.
