# The hosts door

JulOS keeps the list of the person's machines and the agent on each. A connected app can read that list; it never gets a token or a secret.

## Getting the right

The app connects to JulOS with the base's connect flow and asks for the scope `hosts`. An administrator of this JulOS agrees on the consent page; the app receives a key. The consent says that the right covers the machines of every person of this JulOS: the key is not bound to the person who agreed, and the app may name any active person in `X-JulOS-Person` (decision 42, the same trust as the right `signin`). Grant it only to an app you trust with every person's machine list.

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
| 404 | `unknown_person` | the `sub` is unknown or the person is blocked (one answer for both) |

The same host address, 192.0.2.10 in these examples, is never a real one. Saved connections and logins are not here: keep them in the vault (`docs/VAULT.md`).
