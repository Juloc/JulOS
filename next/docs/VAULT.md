# The vault (for app builders)

JulOS keeps small JSON documents for the apps that are connected to it, per app and per person, encrypted. JulOS does not read them: what is in a document, and how it changes between versions of your app, is yours. Use it for what should live in one place, for example the machine connections of an app.

## Getting the right

Connect your app to JulOS with the connect protocol and ask for the scope `vault`. The key you get is the bearer of every call. Your app's entries are yours alone: another app, even for the same person and the same key, never sees them.

## The door

Prefix `/api/vault/v1`. No cookie, no origin check; the proof is the key.

| Header | |
|---|---|
| `Authorization: Bearer <connect key>` | required; a wrong key is 401 (and counted per address) |
| `X-Vault-Person: <sub>` | required; the `sub` the sign-in centre gave the person. Unknown or blocked: 404 `unknown_person` |
| `If-Match: <version>` | required for PUT and DELETE; `0` creates, `N` replaces or deletes only at version N |

| Call | Answer |
|---|---|
| `GET /entries` | `{"entries":[{"key","version","size","updated"}]}` sorted by key |
| `GET /entries/{key}` | `{"key","version","updated","value":<the JSON as stored>}`, or 404 `not_found` |
| `PUT /entries/{key}` | body: any JSON value, stored byte for byte; `{"key","version"}` with the new version |
| `DELETE /entries/{key}` | 204 |

Keys match `^[a-z0-9][a-z0-9._-]{0,99}$` (else 400 `bad_key`).

Errors are `{"error":{"code","message"}}`: 400 `bad_key`, `bad_json`, `bad_version`; 404 `unknown_person`, `not_found`; 409 `conflict` (also carries `"version":<current>`), `full`; 413 `too_large`; 428 `version_needed`; 429 when too many wrong keys came from one address.

## Limits

A value is at most 64 KiB; one app holds at most 500 entries and 4 MiB per person (409 `full`).

## Example

```sh
KEY=jos_...   # the connect key of your app
PERSON=00000000-0000-4000-8000-000000000001
curl -X PUT https://julos.example.com/api/vault/v1/entries/server.one -H "Authorization: Bearer $KEY" -H "X-Vault-Person: $PERSON" -H "If-Match: 0" -d '{"host":"192.0.2.10","port":22}'
# {"key":"server.one","version":1}
curl https://julos.example.com/api/vault/v1/entries/server.one -H "Authorization: Bearer $KEY" -H "X-Vault-Person: $PERSON"
curl -X PUT https://julos.example.com/api/vault/v1/entries/server.one -H "Authorization: Bearer $KEY" -H "X-Vault-Person: $PERSON" -H "If-Match: 1" -d '{"host":"192.0.2.11","port":22}'
curl -X DELETE https://julos.example.com/api/vault/v1/entries/server.one -H "Authorization: Bearer $KEY" -H "X-Vault-Person: $PERSON" -H "If-Match: 2"
```

Read, change, write with the version you read: a 409 means someone else changed it; read again and merge. When the key of your app is revoked, the entries stay; connecting the same origin again finds them. Delete your entries yourself before unlinking if you want them gone.
