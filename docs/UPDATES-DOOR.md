# The updates door

JulOS keeps ONE list of the updates that wait: the store apps, the JulOS agents on the machines, and JulOS itself. A connected app (the Rechner app) can read that list, start an update and follow its steps. The list is made by a worker; a request only reads what is stored (decision 21.12), it never asks the docker app or an agent.

## Getting the right

The app connects to JulOS with the base's connect flow and asks for the scope `updates`. Like `hosts`, it is a strong right: only the owner of this JulOS gives it on the consent page, and a store code never carries it (`StoreRules.IsStrong`, `LinkRules.OwnerOnly`). The key is not bound to a person: the app names in `X-JulOS-Person` any active person who has a role in THAT app (decision 42, 122). Without the scope the door answers 401.

## What a person sees

The owner of the centre sees every item. Another person sees only the agents of their own machines (and the jobs of those). An item or job a person may not see is answered as `not_found`, the same as one that does not exist. An unknown person, a blocked one and one with no role in the calling app are one answer, `unknown_person`.

## The three doors

```
curl https://julos.example.com/api/updates/v1 -H "Authorization: Bearer $KEY" -H "X-JulOS-Person: $PERSON"
curl -X POST https://julos.example.com/api/updates/v1/start -H "Authorization: Bearer $KEY" -H "X-JulOS-Person: $PERSON" -d '{"id":"app:todo"}'
curl https://julos.example.com/api/updates/v1/jobs/$JOB -H "Authorization: Bearer $KEY" -H "X-JulOS-Person: $PERSON"
```

### `GET /api/updates/v1`

```json
{"items":[
  {"id":"julos","kind":"julos","machine":"JulOS","app":"julos","name":"JulOS","from":"1.0.1-dev.28","to":"1.0.1-dev.29","security":false,"restart":true,"state":"ready","startable":false},
  {"id":"app:todo","kind":"app","machine":"JulOS","app":"todo","name":"Todo","from":"1.3.0","to":"1.3.1","security":false,"restart":true,"state":"running","startable":true,"jobId":"00000000-0000-7000-8000-0000000000c1"},
  {"id":"agent:00000000-0000-7000-8000-0000000000b1","kind":"agent","machineId":"00000000-0000-7000-8000-0000000000b1","machine":"Server","name":"JulOS agent","from":"0.7.1","to":"0.9.0","security":false,"restart":true,"size":48210,"state":"ready","startable":true}
 ],
 "checkedAt":"2026-12-22T10:00:00.0000000+00:00"}
```

`kind` is `app` (a store app), `agent` (the agents of one machine: one item per machine, it updates every agent that is connected) or `julos`. The store apps and JulOS itself have no host row: their `machine` is `JulOS` and there is no `machineId`. `state` is `ready`, `running`, `asks`, `done` (stays for an hour), `put_back` (rolled back) or `failed`; a put back or failed item stays until the version changes or it is started again. A `done` item stays `done` until the list was read anew and shows a version NEWER than the one the run installed, even when the source still says the old one runs (for a machine with an agent that was not connected this means: until a newer agent is shipped). `asks`: the docker app waits for a person's answer; `answerUrl` is the page of this JulOS (`/store/installs/{id}`, the owner of the centre) that leads to the question. `startable` is false for a `done` one and for what has no button yet (JulOS itself and the system apps, whose start answers `not_yet`), so the app shows no button for it. `jobId` is the last job. `size` is only known for an agent (the shipped file). `checkedAt` is when the worker last looked (null before the first look). The order: JulOS, the apps, the agents.

An app is `startable` only when the docker app says `renewKeeps: true` for it: without that word a renew writes the stack file anew from the recipe and loses what a person changed there, so nothing starts it (`not_yet`).

What waits: an installed, non-foreign store app whose catalog `version` is higher than its `runningVersion` (both must be readable versions; a tag such as `latest`, or a docker app that does not say what runs, makes no item); a machine with any agent (system service or session) that is behind the shipped agent file (`from` is the oldest of them) and old enough to take the order (0.4.0 and later). `restart` is true for every item (a stack is rolled out again, an agent restarts); `security` is false: no source says it yet, and an unknown flag is never guessed. The version order is semantic (`1.0.1-dev.9` below `1.0.1-dev.28` below `1.0.1`).

### `POST /api/updates/v1/start`

Body `{"id":"app:todo"}`, no step-up (the button is the yes). Answer:

```json
{"jobId":"00000000-0000-7000-8000-0000000000c1"}
```

A store app is a reinstall at the docker app (`POST /installs` with `replace: true`); an agent is told by the agent updater to fetch the new file, check its sum and replace itself (every connected agent of the machine). One job per item at a time. A second start of a `done` item answers the job that finished (`200`, the same `jobId`) and sends nothing. The list may be a quarter hour old, so the start first asks what would be installed now (the docker app's catalog; the shipped agent file): another version than the item's `to`, or one that is not higher than what runs, is `changed`, nothing is sent and the list is made again within seconds. A key may ask at most 30 starts an hour (`429` `rate_limited` with `Retry-After`).

History (like `store.install`): `updates.start` once for a start whose order went out (the person named, what, from, to, the app's address); `updates.refused` for an unknown person, for a person who may not start the item and for a key without the right `updates`, at most once an hour per key and reason. JulOS itself and the system apps answer `not_yet` until the docker app has its door for them (it refuses `replace` for a system app).

### `GET /api/updates/v1/jobs/{jobId}`

```json
{"id":"00000000-0000-7000-8000-0000000000c1","item":"app:todo",
 "steps":[
  {"key":"backup","state":"done","lines":[{"key":"keep","text":"Keep the running version","state":"done"},{"key":"data","text":"Leave the data untouched","state":"done"}],"startedAt":"2026-12-22T10:00:01.0000000+00:00","endedAt":"2026-12-22T10:00:04.0000000+00:00"},
  {"key":"download","state":"done","lines":[{"key":"catalog","text":"Read the new version from the catalog","state":"done"},{"key":"image","text":"Fetch the new image","state":"done"}],"startedAt":"...","endedAt":"..."},
  {"key":"install","state":"running","lines":[{"key":"save","text":"Save the new version of the stack","state":"running"},{"key":"check","text":"Check the stack file","state":"wait"}],"startedAt":"..."},
  {"key":"restart","state":"wait","lines":[{"key":"start","text":"Start the new containers","state":"wait"},{"key":"healthy","text":"Wait until they are healthy","state":"wait"}]},
  {"key":"check","state":"wait","lines":[{"key":"address","text":"Check the address","state":"wait"},{"key":"version","text":"Confirm the new version runs","state":"wait"}]}
 ],
 "outcome":null,"fraction":0.5}
```

The five steps are always there, in this order: `backup`, `download`, `install`, `restart`, `check`; a step is `wait`, `running`, `done` or `failed`. The lines of each step are known in advance (English text, stable `key`), so a page can show them from the start and nothing moves. `startedAt` and `endedAt` are when the worker first saw the step running and ended. `done`, `total` and `unit` are left out: no source gives a count yet. While the docker app waits for a person's answer the job also carries `"state":"asks"` and `answerUrl`; `outcome` stays `null`. A question that is never answered ends like any job after three hours (`timeout`). `outcome` is `null` while the job runs, then `done`, `put_back` or `failed`, and `code` says why (`ok`, `rolled_back`, `no_reconnect`, `lost`, `timeout`, or the docker app's own code). `fraction` is the share done, 0 to 1 (a done step counts one, a running one a half).

Where the source says less, the progress is partial or simulated, never a false end:

- A store app: the docker app's reinstall job has the steps `catalog`, `stack`, `start`, `address`; they are `download`, `install`, `restart` and `check`. It has no backup step (the running version stays in its history before the new one is saved), so `backup` is simulated: it runs until the job shows a step and is done from then on. A step that runs shows its first line running. An order that may have arrived (no answer in time, a connection that broke, an answer that cannot be read) keeps its job: after five minutes JulOS asks the docker app once a minute which version runs; the new one is `done`, still the old one after 30 minutes is `failed` `lost`, a docker app that cannot be asked leaves it until the three hours (`timeout`). `check` never reads done before the outcome says the app runs (`ok`, `ok_no_address`, `ok_address_pending`); then every step is done. `rolled_back` is `put_back`; any other outcome is `failed`, with the step that ran (else the first not done) failed. A job the docker app lost (`lost`) or that never ended in three hours (`timeout`) fails where it stood.
- An agent: the agent answers the order after it fetched, checked and replaced its file, so backup (nothing to back up), download and install read done at once and `restart` runs; it is done when EVERY agent role that took the order has a link with the new version (everything done, `ok`; a behind agent that was not connected is not waited for, and the machine stays on the list for it), and failed with `no_reconnect` when it does not within three minutes.

## Refusals

| Status | Code | When |
|---|---|---|
| 401 | | no or a wrong key, or the key has no `updates` right |
| 404 | `unknown_person` | the `sub` is unknown, the person is blocked, or holds no role in the calling app |
| 404 | `not_found` | no such item or job, or one the person may not see |
| 400 | `bad_request` | the start body is not a JSON object `{"id"}` (at most 1 KB) |
| 409 | `not_yet` | JulOS itself or a system app: no button until the docker app has its door |
| 409 | `running` | the item has a job that runs |
| 409 | `changed` | another version would be installed now than the list names (or it would not be higher than what runs): read the list again |
| 429 | `rate_limited` | more than 30 starts of this key in an hour (`Retry-After`) |
| 409 | `current`, `too_old` | an agent that is up to date, or too old to update itself |
| 409 | the docker app's code | `install_busy`, `not_installed`, `exists`, ... as `docs/STORE-LINK.md` lists them |
| 502 | `unreachable` | no agent of the machine is connected |
| 502 | `docker_unreachable`, `docker_not_connected`, ... | the docker app cannot be asked |
| 503 | `no_file` | this server ships no agent file |

The answer of a refusal is `{"error":{"code":"...","message":"..."}}`.

## The worker and the notices

`UpdateWorker` runs a round every 3 seconds: every 15 minutes it asks the docker app for its catalog (when it does not answer, the app rows stay as they were) and reads the agents of every active person, and writes the list; it looks at each running job (the docker app's job, or the agent's link) and keeps the steps; it sends the notices that wait through the base's notifications:

- `update.available`, once per item and version (a table `update_announced` remembers it): to the owner of the machine for an agent, to the owner of the centre for the rest;
- `update.done` and `update.put_back`, once per job, to the person who started it (when that account is gone the notice is dropped); a failure is on the list and nobody is pushed.

**One notice for each app or machine** (`UpdateNotices.Stale`, after each sending round): only the newest stays; an `update.available` goes when its version is not offered any more (done, installed another way, withdrawn), an `update.put_back` when the update is gone; an `update.done` stays until a newer notice of the item. Rows written by earlier versions are tidied by the same rule. No other notice is touched.

The texts are `notice.update.*` in `de.txt` and `en.txt`, in the language the person chose. Tables: `update_items`, `update_jobs`, `update_announced` (migration 027); a month after it ended a job is forgotten.

Not here: the visible parts (the tray key with the count, the overlay while JulOS updates itself) belong to the desk, the screens to the Rechner app.
