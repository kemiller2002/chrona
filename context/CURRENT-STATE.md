# Chrona current state

## Product

Chrona is the Echelon time-tracking application: it records, corrects,
reviews, reports and publishes business time (`PROJECT-CHARTER.md`). It is a
reconstruction of the legacy `time-tracking-application`, keeping its look
and feel and its rules, rebuilt on Limen, Forma, Aegis and Folio
(DF-CHRONA-2026-0001, DF-CHRONA-2026-0002).

## What exists

- `Chrona.Domain`: the pure time domain (activity record, manual entry,
  time zones, overlap, the revision-safe ledger, the timer, billing,
  review, attestation, publication eligibility, reference data, periods,
  reports, inbound observations, legacy compatibility) and, on Arca 0.2.0,
  where data lives: the configured data location, Chrona's own namespace,
  one folder per organization, the organization manifest and the
  public-production refusal (`Storage`, `Organization`, WI-0028), and
  activities as partitioned Arca records with integrity on load
  (`ActivityRecord`, `Persistence`, WI-0051).
- Arca 0.2.0 and Fides 0.2.0 come from attested release assets in
  `vendor/nuget`, installed and proven by Conditor (`conditor.json`,
  `NuGet.config`).
- Sign-in with GitHub through Fides' client (WI-0029), configured by the
  deployment's document `web/chrona.deployment.json`; without an identity
  section the deployment is a local session.
- Capability-based authorization (WI-0030): every command is checked
  against the organization's roster (`Access`).
- Conflict resolution and review of outside edits (WI-0035): a change that
  no longer fits what is stored is decided again by Chrona's rules
  (`Reconcile`) and, if it still does not fit, kept under More for the
  person to resolve; records of theirs edited outside Chrona are accepted
  there after the rules of a recorded activity.
- Offline change queue (WI-0033): changes wait in this browser, write-ahead,
  and are sent in order when GitHub can be reached; the sync state is
  shown.
- Derived state (WI-0034): an activity index kept with every change and
  rebuildable from the records; months not read yet are read on demand.
- The device's timer (WI-0055): kept in this browser per account, recovered
  at startup, usable offline. Every stopped timer is held until it is saved
  or discarded, each on its own. The page says so when the browser cannot keep
  one, and a save GitHub refuses waits for the person's decision.
- Audit trail as records (WI-0056): who changed what is stored with the
  records, immutable, and read back with them.
- One tab holds the unsent changes (WI-0067): a Web Lock through Arca's
  `LocalStorageQueue.own`; another tab says so and can take them over when
  the holding tab closes.
- Summa publication records and transport (WI-0061, DF-CHRONA-2026-0008):
  `Chrona.Summa` records every message for Summa as a `chrona.publication`
  Arca record before it is sent, retries it as the same message (the
  publication id is the contract's idempotency key), and applies Summa's
  feedback exactly once through immutable `chrona.summa-feedback` receipts;
  Summa is reached through a port (`Transport`) whose first implementation
  is the batch Summa's import reads. Tested against a fake Summa endpoint
  and Arca's in-memory provider. The application stores the outbox through
  the store port on GitHub and shows what is unsettled as obligations and
  under More (WI-0089). The Summa screen (`#/summa`, WI-0090) stages and
  publishes approved time (approval is the stored period review's), withdraws
  corrected publications once, copies the batch and marks it handed over
  only after a confirmation, and applies pasted feedback once, keeping
  malformed, other-organization and unknown messages with why. Judging
  publications whose month was not read, an endpoint and the real check
  wait on Summa's deployment (WI-0091, Summa WI-0036).
- `Chrona.Engine` and `Chrona.Application`: the Limen engine and its Aegis
  boundary; `Chrona.Wasm`: the WebAssembly shim.
- The Chrona Forma brand (`brand/chrona.brand.json`) and the legacy
  look-and-feel inventory (`docs/legacy/`).
- Requirement coverage: `docs/requirements/implementation-gap-analysis.md`;
  the ordered backlog: `docs/requirements/backlog-plan.md` and
  `./praxis work ready`.

## Not yet built

Real sign-in and storage
against a deployed Fides exchange (WI-0052), the iPhone VoiceOver pass by a person (WI-0068), and the Summa endpoint and real end-to-end check (WI-0091; the screens are WI-0090, the outbox is stored through the store port, WI-0089, the records, transport port and feedback rules are WI-0061, the contract WI-0037). A deployment with a data
location keeps its records on GitHub through Arca (WI-0032); a local
deployment keeps them in the tab.

## Legacy data

No migration is needed: `kemiller2002/time-tracking-data` holds only demo
records (DF-CHRONA-2026-0002).

## Active work

See `./praxis status` and `HANDOFF.md`.
