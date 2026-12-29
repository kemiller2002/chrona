---
id: CHRONA-DEPLOYMENT-CONFIGURATION
title: Configuring a Chrona deployment
status: accepted
version: 1.1.0
created: 2026-10-08
updated: 2026-10-13
owners:
  - chrona
related_documents:
  - docs/requirements/CHRONA-DATA-LOCATION.md
  - research/decisions/DF-CHRONA-2026-0004--sign-in-through-fides-client-over-limen-requests.md
tags: [deployment, configuration, identity, fides, storage, arca]
provenance:
  contributions:
    EXE-20261008T121136332Z-c6255241:
      operations: [created]
      at: 2026-10-08T12:33:12.572Z
      actor:
        kind: agent
        id: anthropic/claude-code
        provider: anthropic
        model: unknown
        runtime: claude-code
      reason: "Sign-in through Fides and the deployment's configuration document (WI-0029)"
    EXE-20261008T125405928Z-c10c8445:
      operations: [modified]
      at: 2026-10-08T13:16:03.773Z
      actor:
        kind: agent
        id: anthropic/claude-code
        provider: anthropic
        model: unknown
        runtime: claude-code
      reason: "Document the organization section and storage behaviour (WI-0032)"
    EXE-20261008T132359552Z-11bd758b:
      operations: [modified]
      at: 2026-10-08T13:35:19.911Z
      actor:
        kind: agent
        id: anthropic/claude-code
        provider: anthropic
        model: unknown
        runtime: claude-code
      reason: "Organizations as a list, and people (WI-0031)"
    EXE-20261008T134532885Z-23ecf533:
      operations: [modified]
      at: 2026-10-08T13:50:50.909Z
      actor:
        kind: agent
        id: anthropic/claude-code
        provider: anthropic
        model: unknown
        runtime: claude-code
      reason: "Bootstrap administrators and the dedicated-repository recommendation (WI-0053)"
    EXE-20261008T170251044Z-ea692e3e:
      operations: [modified]
      at: 2026-10-08T17:06:10.093Z
      actor:
        kind: unknown
        id: anthropic/claude-code
        provider: anthropic
        model: claude-opus-5-5
        runtime: claude-code
      reason: "Deployment: GitHub Pages in local demo mode (WI-0066)"
    EXE-20261008T194553879Z-750991d9:
      operations: [modified]
      at: 2026-10-08T20:50:41.576Z
      actor:
        kind: agent
        id: anthropic/claude-code
        provider: anthropic
        model: unknown
        runtime: claude-code
      reason: "Deep links on the Pages site and the sign-in return target (WI-0071)"
    EXE-20261222T171422547Z-1d74b590:
      operations: [modified]
      at: 2026-12-22T17:14:38.000Z
      actor:
        kind: agent
        id: anthropic/claude-code
        provider: anthropic
        model: unknown
        runtime: claude-code
---

# Configuring a Chrona deployment

A deployment configures Chrona with one document, `chrona.deployment.json`,
served beside the page (`web/chrona.deployment.json` in this repository).
The page reads it when it starts. Chrona hard-codes no repository, owner,
branch, base path, sign-in host or client id (CHX-DATALOC-001, CHX-022).
The repository's copy is a local deployment; a deployment replaces it.

```json
{
  "environment": "production",
  "environmentName": "production",
  "location": { "owner": "acme", "repository": "chrona-data", "branch": "main", "basePath": "deployments/prod" },
  "identity": {
    "exchange": "https://fides.acme.example",
    "application": "chrona-production",
    "provider": "github",
    "clientId": "Iv23li...",
    "redirectUri": "https://chrona.acme.example/"
  },
  "organizations": [
    { "id": "org_acme", "displayName": "Acme Consulting", "slug": "acme", "timeZone": "America/New_York",
      "administrators": [ "583231" ] },
    { "id": "org_eu", "displayName": "Acme Europe", "slug": "acme-eu", "timeZone": "Europe/Berlin",
      "administrators": [ "583231", "1001" ],
      "location": { "owner": "acme-eu", "repository": "chrona-eu", "branch": "main", "basePath": "" } }
  ]
}
```

| Field | Required | Meaning |
|---|---|---|
| `environment` | yes | `local`, `test`, `staging` or `production`. Production data is never initialized into a public repository without a recorded decision (CHX-027). |
| `environmentName` | yes | A display name for the environment. |
| `location` | no | Where Chrona's data lives (Arca): Chrona owns `<basePath>/chrona` in that repository and nothing else. Use a repository of its own where Chrona's data needs its own permissions (CHX-DATALOC-004). |
| `identity` | no | Sign-in through Fides. Without it the deployment is a local session: one person, in one browser tab. |
| `identity.exchange` | yes | The Fides exchange's origin: https, no path. |
| `identity.application` | yes | The application id registered with the exchange. |
| `identity.provider` | yes | `github`. |
| `identity.clientId` | yes | The GitHub App's public client id. |
| `identity.redirectUri` | yes | The page GitHub returns to, exactly as registered (the Chrona page's address). It carries no fragment: the place a person signed in from is kept in their tab across the round trip and restored after it (CHX-460). |
| `quickDurations` | no | The common durations, in whole minutes (1 to 720), that the manual entry form offers to set the end from the start. Default `[15, 30, 45, 60, 90, 120]`. |
| `sharedDevicePolicy` | no | What signing out does with changes that have not reached GitHub: `ask` (the default) or `discardOnSignOut`. See Sign-in. |
| `organizations` | with `location` | The organizations the deployment serves, the default first. Each has an `id` (immutable; it names the organization's folder), `displayName`, `slug` (lower case), `timeZone` (IANA), its bootstrap `administrators` (GitHub numeric account ids; see People) and, optionally, a `location` of its own, for example to give its data its own permissions (CHX-DATALOC-004). Optionally, `sourcePolicies` (WI-0074): what each observation source may do without review, as `{"sourceSystem", "autoAccept", "activityTypeId", "businessPurpose"}`. A source with `"autoAccept": true` must name the activity type and business purpose its time is recorded with; its observations that name a member become that member's time when the inbox is read, under every ordinary rule, and anything that cannot be recorded as it is waits for a person. A source not listed is reviewed by a person. |

A `location` needs `identity` (someone signed in must write the data) and at
least one organization; organization ids are unique.

**Signing in through Fides' central authority** (Fides 0.4.0, WI-0092).
Instead of an exchange, `identity` may name the authority:

```json
"identity": { "authority": "https://fides.acme.example", "clientId": "chrona",
              "redirectUri": "https://chrona.acme.example/" }
```

| Field | Required | Meaning |
|---|---|---|
| `identity.authority` | yes | The central authority's origin (its OpenID Connect issuer): https, no path. |
| `identity.clientId` | yes | Chrona's client id as registered with the authority. Not a GitHub client id. |
| `identity.redirectUri` | yes | The page the authority returns to, exactly as registered with it. |

The two forms do not mix. With the authority, the page holds Fides' tokens
only: the person signs in at the authority (which signs them in at GitHub
through the environment's one GitHub App), and every GitHub request Chrona
makes goes to `<authority>/arca`, which allows only the repositories and
actions registered for Chrona and calls GitHub as the signed-in person. The
data repositories named by `location` must be listed for the `chrona` client
in the authority's configuration (Fides `docs/hosting/AWS-AUTHORITY.md`). The
policy's `connect-src` then needs the authority's origin only, not
`https://api.github.com`. This path is verified against test doubles only; no
live authority exists yet.

The document is closed: a field Chrona does not define is refused. Every
address must be https; plain http is accepted only for `localhost`,
`127.0.0.1` and `[::1]`, for development. Nothing in it is secret, and there
is no place for a secret: the GitHub App's client secret stays with the
exchange. A document that cannot be read or used stops the page with the
reason; nothing runs for anyone.

## Sign-in

With an `identity` section the page asks the person to sign in with GitHub.
They choose where their token is kept: in the page only (the default; a
reload signs them out) or until the tab closes. Their identity is GitHub's
(`github:<numeric id>`, shown by login); nothing is typed. Signing out
clears the token from the tab and revokes it at GitHub (CHX-023).

Changes wait in the browser until they reach GitHub (offline, for
example). Signing out never leaves them behind without the person knowing,
and never loses them silently. If some are unsent, the person chooses:

- send them now (if GitHub cannot be reached, the choice comes back);
- keep them on this device for this account, to be sent when the same
  account opens the records here again (with `sharedDevicePolicy: "ask"`,
  the default, and only once this browser has stored every one); or
- discard them, after a confirmation that says how many.

With `sharedDevicePolicy: "discardOnSignOut"`, keeping is not offered: on
computers people share, nothing of one account stays behind for the next.
Unsent changes are kept per account; another account signing in on the same
browser never sees or sends them.

A change refused because the records changed elsewhere first counts as unsent
until the person decides it under More. It is kept and discarded with the
others, but never sent by itself. Where the browser can keep nothing, it lives
in the page only, and keeping is not offered.

A running timer, and every stopped timer not yet saved or discarded, also
counts as unsent, and is kept or discarded with the changes. Timers stay in
the browser they were started in: they are never sent to GitHub or to another
device. Chrona needs a little room in the browser's local storage for them. If
there is none, the page says which timers are not kept and asks the person to
keep it open. If this version of Chrona is rolled back, the older one shows one
timer: the active one, or else the last one stopped. The others stay in the
browser and are shown again by a newer version. The older version does not
remove them when someone signs out, so on a shared computer save or discard
held timers before rolling back. A timer the older version discards can be
shown again by the newer one; discard it again there.

If GitHub refuses a change for good (the person may no longer write, or the
change is not valid there), it is kept in the browser. The person sees it
under More, and can try it again or set it aside. It is not sent by itself.

The browser also keeps what GitHub last gave each account (its read cache,
in IndexedDB), so that the records open when GitHub cannot be reached at
the start, shown "as of" when they were read. Signing out clears the
account's read cache, except with `ask` when the person keeps unsent
changes here: then it stays with them. "Clear this device", under More,
removes the unsent-changes queue and the read cache for every account who
signed in on the browser, then signs out; it is offered only when nothing
this page holds for the signed-in account is unsent. If the browser still
holds other unsent changes (kept by another tab, for another organization, or
that could not be opened), it says how many and asks again before deleting
them. Another account's are never deleted this way. If some of what the
browser keeps cannot be read, it may be another account's: then nothing is
cleared, and only clearing the site's data in the browser's settings removes
it. Changes in the browser's older storage (localStorage) stay, and the
question says so when this account has some waiting.

If the browser's storage is full when Chrona opens, it may be unable to open
unsent changes kept there before. The page then says so, and what to do: free
some space and reload. Signing out leaves them where they are.

## Storage

With a `location`, the records open after sign-in. Chrona reads the
repository with the person's GitHub credential and refuses to start: when
it cannot read or write the repository, when the data branch is missing or
does not accept direct changes, and, in production, when the repository is
public (CHX-027). On first use it sets up `<basePath>/chrona` and the
organization's folder `<basePath>/chrona/datasets/<id>`, with the
organization's manifest. Every change is one commit, made only if the
repository is still as it was read; when it moved, Chrona reloads and
decides again, keeping others' independent changes and refusing a change
that no longer fits (CHX-210).

**Use a repository of Chrona's own.** That is the recommended setup. "Moved"
means any commit to the repository, not only Chrona's: in a repository
shared with other applications or other content, every one of their commits
makes Chrona's next save reload and decide again. That is safe, but slower
and uses more of the GitHub rate limit. A dedicated repository also gives
Chrona's data its own permissions (CHX-DATALOC-004). Records edited outside Chrona are held and
listed under More (CHX-410). The person's GitHub account needs write access
to the repository; who may do what inside Chrona is its own roster
(capabilities), separate from GitHub's permissions.

## People

The configuration is the root of trust. Each organization lists its
bootstrap `administrators` by GitHub numeric account id (a person can find
theirs at `https://api.github.com/users/<login>`, or on Chrona's page when
they are not yet a member). Only a listed account can set an organization
up, and it becomes the first administrator; opening an organization first
grants nothing. With no administrators listed, an organization is not set
up; production says so plainly. Only an explicitly `local` environment that
lists no one keeps the first person to open an organization as its
administrator.

An organization whose roster has no administrator who is also listed (for
example one set up before this rule) is held: nothing in it can be done,
and nothing is granted, until a listed account signs in and confirms itself
as administrator.

Anyone else who signs in is told their GitHub account number and asked to
pass it to an administrator, who adds them under More, People, with the
access they need (keeping their own time, reviewing the organization's
time, or administering it). Rosters are stored in the organization's
folder, so the same people can work from any device. With several
organizations, a person chooses which to work in under More.

To make it work for real, a deployment needs a Fides exchange (see Fides'
`docs/hosting/AWS.md`) with this application registered (its origin and
redirect URI), and a GitHub App whose client id is `identity.clientId`.

## Deployment: GitHub Pages

Chrona is published to GitHub Pages by `.github/workflows/pages.yml` on
every push to `main` (and on demand, with *Run workflow*):

- **Address:** <https://chrona.echelonfoundry.com/> (the custom domain set
  in the repository's Pages settings;
  `https://kemiller2002.github.io/chrona/` redirects there). The site root
  sends the browser to the page at `web/`, keeping the place in the
  fragment (`forward.js`; without script, a refresh in `<noscript>`), so
  `https://chrona.echelonfoundry.com/#/day/2026-10-08` opens that day.
- **Deep links (CHX-460).** Every place has an address in the fragment
  (`web/#/reports?from=2026-09-01&to=2026-09-30&group=tag`), listed in
  `.echelon/routes.json`; "Copy link" copies the current view's. The Build
  workflow opens addresses cold against the assembled site
  (`playwright.pages.config.js`), and the Pages workflow opens them against
  the live site after each deploy (`CHRONA_SITE=… npx playwright test -c
  playwright.pages.config.js`).
- **What is published:** the repository's layout (`web/`, `web-kernel/`,
  `build/wasm/wwwroot/` from `npm run build:wasm` in Release, and the
  `dist`/`src` folders of the Limen, Forma and Folio packages), assembled by
  `tools/pages/assemble-site.mjs`. Every address in the page is relative,
  so the site works at a domain's root or under `/chrona/` alike; no
  `<base href>` is set. Navigation is by `#` fragment, so no `404.html`
  fallback is needed. `.nojekyll` is added. The `.br`/`.gz` copies are left
  out: Pages compresses on its own and serves `.wasm` as `application/wasm`.
- **Demo mode.** No Fides exchange or GitHub App exists yet, so the Pages
  deployment is a local session: `deploy/pages/chrona.deployment.json` has
  no `identity` and no `location`. Nobody signs in, nothing is sent
  anywhere, and records are kept in the browser tab only (gone on reload).
  The page shows the banner "Demo — data stays in this browser; GitHub
  sign-in not configured". The repository holds no secret for Pages, and
  needs none: the site is public.
- **Configuration is file-driven.** `deploy/pages/site.json` names the
  deployment configuration that replaces `web/chrona.deployment.json`, the
  banner, and the Content-Security-Policy. The repository's own
  `web/chrona.deployment.json` is untouched and still serves local
  development.

**Turning on real sign-in later** changes `deploy/pages/` only:

1. Add `identity` (and, for stored records, `location` and
   `organizations`) to `deploy/pages/chrona.deployment.json`, as described
   above, with `redirectUri` the page's address,
   `https://chrona.echelonfoundry.com/web/`, registered with the Fides
   exchange and the GitHub App. The client id is public; the client secret
   stays with the exchange and never enters this repository.
2. In `deploy/pages/site.json`, add the exchange's origin and
   `https://api.github.com` to the policy's `connect-src`, and remove
   `banner` (or reword it).
3. Push to `main`; the workflow republishes.

**Security on Pages.** Pages cannot set response headers, so the policy is
a `<meta http-equiv="Content-Security-Policy">` that the assembly inserts
first in `<head>`: scripts, styles and connections from the site's own
origin only, `'wasm-unsafe-eval'` for the .NET WebAssembly runtime, no
inline script or style, `object-src 'none'`, `base-uri 'self'`.
Known deviation: `frame-ancestors` (and `X-Frame-Options`) cannot be
delivered by a meta element, so on Pages another site can frame the page.
In demo mode there is no session or data worth a clickjacking attack;
before real sign-in, host where `frame-ancestors 'none'` can be sent as a
header, or accept the risk with a recorded decision.

**Enabling Pages.** The deploy job runs `actions/configure-pages` with
`enablement: true`. If Pages is not enabled and the workflow's token may not
enable it, the job fails saying so; a repository admin then opens
**Settings → Pages → Build and deployment → Source → GitHub Actions** once
and re-runs the workflow.
