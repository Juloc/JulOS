# The hosts door

JulOS keeps the list of the person's machines and the agent on each. A connected app can read that list; it never gets a token or a secret.

## Getting the right

The app connects to JulOS with the base's connect flow and asks for the scope `hosts`. The owner of this JulOS agrees on the consent page (another administrator cannot give this right, decision 122); the app receives a key. The key is not bound to the person who agreed, and the app may name in `X-JulOS-Person` any active person who has a role in THAT app (decision 42, 122). Grant it only to an app you trust with its people's machine lists.

## Asking

```
curl https://julos.example.com/api/hosts/v1 \
  -H "Authorization: Bearer $KEY" \
  -H "X-JulOS-Person: $PERSON"
```

`$PERSON` is the `sub` the sign-in centre gave for the person.

## Answer

```json
{"hosts":[
  {"id":"00000000-0000-7000-8000-0000000000b1","name":"Server","hostname":"server.example.com","os":"Debian 13",
   "agent":{"online":true,"version":"0.7.1","platform":"linux","kind":"server","caps":["desktop","host","sysinfo"],"lastSeen":"2026-12-07T10:00:00Z"}},
  {"id":"00000000-0000-7000-8000-0000000000b3","name":"Spare","hostname":null,"os":null,"agent":null}
]}
```

`agent` is `null` for a machine without an agent. `online` is true while the agent is connected to JulOS now. A machine can have two agents (the system service and the session agent, decision 93); `agent` then shows them as one: the version and platform of the system service, `online` when either is connected, `caps` the words of both, `kind` `desktop` when a session agent exists, `lastSeen` the later of the two. `caps` are the words the agent reports about itself; they do not say what the routing allows: a new agent that says `host` while it is enrolled for the role `desktop` still gets no `/v1/host/` request (only a legacy agent is asked in the place of the other role). Use the agent door (`docs/AGENT-DOOR.md`) to reach them: it picks the right one by the path. At most 20 machines per person.

## Errors

| Status | Code | When |
|---|---|---|
| 401 | | no or a wrong key, or the key has no `hosts` right |
| 404 | `unknown_person` | the `sub` is unknown, the person is blocked, or the person holds no role in the calling app (one answer for all three; the owner of the centre holds `admin` in every app without a row and always passes while the app's sign-in client is enabled) |

The same host address, 192.0.2.10 in these examples, is never a real one. Saved connections and logins are not here: keep them in the vault (`docs/VAULT.md`).
