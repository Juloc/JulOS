# Security review of steps 3a to 3e (the accounts, the sign-in centre, the administration, the invitation and registration per app)

Date 7 December 2026, on base 2.0.0-dev.17, by the build chat of slices 3d and 3e (the plan of `ON-BASE.md` asks for it at the end of 3e; the Opus review of the slices is the owner's chief chat's). Rules cited are those of `base/RULES.md`.

## What was checked, and how

Read in full: the token door and the check of the authorize request (`ExchangeAuthorizationCode`, `CheckAuthorizeRequest`), the address guard of the logout delivery (`IssuerNet`), the secret comparison and the start of `IssuerDoors` (limits, `no-store`, body cap), the services of the centre that give a role or open an app, and everything new in 3d and 3e (`JoinHook`, `AppInvites`, `AccessStore`, the services and pages of `Access/`). Read in part, by their tests rather than line by line: the flow store, the key store, the import writer and the tool door (`IssuerFlow`, `IssuerKeys`, `AccountWriter`, `ToolDoors`; their own tests and the earlier slices' reviews stand for them). Not done: a fuzz or load run, a look at the production proxy, the walkthrough in a browser (no Docker here).

Run: all 167 tests against PostgreSQL 16, among them the new `AccessTests` (19) that go through the real pages with a real code of the authenticator.

## Findings

| # | Severity | Finding | State |
|---|---|---|---|
| 1 | medium | The base's own invitation by a member (`/people/invite`, open as soon as one app lets members invite, because the base has ONE mode) cannot name an app and would make a person without a place, bypassing the rules per app. | **Fixed** in 3d: the hook refuses to finish an invitation that is for no app unless an administrator made it (`access.invite_no_app`, test `The_invitation_of_the_base_by_a_member_cannot_make_a_person_without_an_app`). Left: the invited row stays with its name for the day of the link (a member can hold five at a time), so a name can be squatted for a day. |
| 2 | medium | The base has one registration mode and one `pending` state for the installation; per app it cannot tell a newcomer who must wait from one who may come in. | **Worked around, decision 29**: the base's setting is derived from the apps (`members` or `open`, never `approval`), the hook decides per app. Consequence (finding 3). Asked of the base: a per-app pending state. |
| 3 | low | In mode approval the person who waits is an ACTIVE account at JulOS with no role (not the base's `pending`): they can sign in to JulOS and see the pages that are for any signed-in person (account, preferences, their own approvals, which are empty for them). They reach no app and no page of the centre. | **Open, for the owner** (question 1 below). |
| 4 | low | `GET /register?for=<anything>` shows the form while the installation's mode is open, also for an app in mode invite. The refusal comes at the first post, with ONE answer for an unknown, blocked, closed or role-less app, so nothing says which apps exist (AUTH-08). | Accepted (a base page; the hook is asked on the post). |
| 5 | low | The base's setting `people.registration` can be changed by any administrator on `/settings/installation`. Lowering it closes registration; raising it opens only the base's pages: the hook still refuses every app that is not open. JulOS derives it again at the start and at each change of an app. | Accepted: the unsafe direction is covered by the hook. |
| 6 | low | The limits of registration are per client address (`register:<ip>`, five an hour, 200 begun tries) and the address is what the proxy setting makes of it ("Trusted proxies are not set" is logged until it is set). Behind a proxy that is not named, a forged `X-Forwarded-For` could spread tries. | Open, an installation setting of the base: set the trusted proxies on `/settings/installation` before any app is opened. |
| 7 | low | The count of five open invitations of a member is checked and then the person is made: two simultaneous posts can make six. | Accepted (the base's own invitation has the same gap; the harm is one more link). |
| 8 | info | Roles given by the owner's invitation can include `admin` of an app the app lists; a member's can never (the choice offers the default role, which is never `admin`, and `AccessRules.Allowed` checks it again in the service). | By design. |
| 9 | info | The 3a to 3c code: redirect addresses compared exactly, PKCE S256 required, a code works once and a reused code ends the session that came of it, the secret is compared in constant time with a dummy hash for an unknown app, wrong tries are counted per address, answers are `no-store`, the logout delivery refuses loopback, link-local, metadata and (without the app's tick) local-network addresses after the name is resolved. Every step of the centre asks for a proof first and is the owner's alone (tests `CentreTests`). No finding. | Checked |

## Fixed on the way

- The menu showed "Sign-in centre" to every administrator; it is now shown to the owner alone (`Place.Check`, `OwnerMemory`). The page and its services were already the owner's alone (a 403 for another administrator, decision 18), so this was a matter of a wrong link, not of access.
- The import said "the staging database is in use" for a connection that had been closed a moment before (it showed up as a flaky test under load); it looks once more after 1.5 seconds.

## Questions for the owner

1. Is it right that a person who asked for access (mode approval) has an account at JulOS while they wait? The alternative needs the base to hold a person per app (finding 2); until then the owner can delete the account on the people page.
2. Should refusing a request also remove the account that never got a role? Today the account stays and the person may ask again after 24 hours, with the button "Zugang anfragen" on the page "no access" (`RequestAppAccess`).
