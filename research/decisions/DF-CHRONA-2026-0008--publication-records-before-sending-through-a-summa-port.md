---
id: DF-CHRONA-2026-0008
title: Publications are recorded as Arca records before they are sent, and reach Summa through a port whose first implementation is the batch Summa reads today
status: accepted
version: 1.0.0
created: 2026-11-29
updated: 2026-11-29
owners:
  - chrona
review_cycle: on-trigger
supersedes: []
superseded_by: []
related_documents:
  - research/decisions/DF-CHRONA-2026-0005--records-on-github-through-arca-behind-the-store-port.md
  - docs/requirements/implementation-gap-analysis.md
tags: [summa, integration, publication, transport, arca, idempotency]
derived_from: [DF-CHRONA-2026-0005]
provenance:
  contributions:
    EXE-20261129T085248479Z-fe84476b:
      operations: [created]
      at: 2026-11-29T09:03:29.207Z
      actor:
        kind: agent
        id: anthropic/claude-code
        provider: anthropic
        model: unknown
        runtime: claude-code
      reason: "Record the Summa publication transport design (WI-0061)"
---

# DF-CHRONA-2026-0008 — Publications recorded before sending, through a Summa port

- **Date:** 2026-11-29
- **Status:** accepted
- **Work item:** WI-0061

## Context

WI-0037 installed Summa's Chrona-to-Summa billing contract (summa-contracts
0.1.0) and mapped Chrona onto it (`Chrona.Summa.Billing`). WI-0061 must
deliver `BillableTimePublished` and `PublicationWithdrawn` to Summa, apply
Summa's `InvoicedExternally` and `AdjustmentNeeded`, and keep both durably
(requirements 17, 39, 45). Where Summa receives the messages is Summa's
decision (WI-0061's own description).

What Summa has decided, read from kemiller2002/summa `main` (read-only;
Summa is not changed):

- Summa owns the contract and stores through Arca on GitHub
  (DF-SUMMA-2026-0001, DF-SUMMA-2026-0014).
- Each publication is stored once, keyed by Chrona's ids; a correction is a
  new publication that supersedes the old one (DF-SUMMA-2026-0006).
- Summa receives Chrona's time **as a pasted batch, one canonical message
  per line**, previewed and then accepted (DF-SUMMA-2026-0039). "A file
  picker for an exported file, and an automatic feed from Chrona, are later
  decisions."
- Summa derives its feedback from its books every time
  (`ChronaImport.feedback`); it names no channel that delivers it to Chrona.

So the transport is undecided beyond the batch. The applications deploy
independently, and no Summa endpoint exists yet (its deployment is Summa
WI-0036).

## Decision

1. **Record first, then send.** Every message Chrona owes Summa is an
   entry in the organization's outbox before anything is sent: an Arca
   record `records/chrona.publication/<activity>/<message id>.json` holding
   the contract's canonical wire text and its delivery state. Publishing
   (`Outbox.publish`) records the message in the same step. A withdrawal is
   recorded once (`Outbox.withdraw`).
2. **The message id is the contract's idempotency key.** It is the
   publication id (`pub-<organization>-<activity>-r<revision>`), or
   `withdraw-<publication id>`. Sending is a replay of the recorded text, so
   a failed or unanswered attempt is retried as the same message, which
   Summa stores once. Other content under a recorded id is refused
   (`CHRONA.PUBLICATION.RECORD_CONFLICT`), never rewritten.
3. **Delivery states.** `Pending`, `Failed` (sent again), `Delivered`, and
   `Refused` (Summa read it and said no: not sent again, an obligation). A
   late or repeated answer changes nothing.
4. **Feedback is applied exactly once.** Each message from Summa gets an
   immutable receipt `records/chrona.summa-feedback/<yyyy>/<id>.json`; the
   id is a digest of the canonical text. The same feedback again finds its
   receipt and changes nothing; on another device, the store refuses the
   second create. Feedback is applied only for a publication recorded in
   this outbox, for this organization, under Chrona's rules; anything else
   is kept with its stable codes (`CHRONA.PUBLICATION.UNKNOWN`,
   `CHRONA.AUTH.ORGANIZATION_MISMATCH`,
   `CHRONA.INTEGRATION.UNSUPPORTED_CONTRACT_VERSION`,
   `CHRONA.INTEGRATION.INVALID_MESSAGE`, or Chrona's own refusal) and never
   applied.
5. **A port, not a place.** `Transport.Endpoint` sends a batch (answers by
   message id) and collects feedback. `Transport.exchange` sends what is
   due, settles each entry, then collects and applies feedback; the caller
   stores the outbox and the activities the feedback changed in one commit.
   The first implementation is `Transport.Handoff`: the batch Summa's import
   reads today, one canonical message per line, and Summa's feedback pasted
   back the same way. An endpoint Summa may offer later is another
   implementation of the same port; nothing recorded changes.
6. **Integrity on load (requirement 39).** A stored publication must be a
   valid record in its place whose text is a message of the contract that
   agrees with its fields; one that is not is reported and never written
   over. `PublicationRecord.unsourced` reports a publication whose source
   activity Chrona does not hold, or holds only at an earlier revision
   (`CHRONA.INTEGRITY.PUBLICATION_WITHOUT_SOURCE`).
7. **Pure, in `Chrona.Summa`.** The outbox, records and transport decisions
   are pure functions over immutable values; the port's functions are the
   only effect and are supplied by the caller.

## Alternatives considered

- **Write an outbox folder in a repository Summa reads.** Rejected for now:
  Summa has not chosen it, and Summa must not be changed to read it.
- **Call a Summa HTTP endpoint.** None exists or is decided. The port admits
  one later without changing what is stored.
- **Send without recording.** Rejected: a lost answer could not be retried
  safely, and Summa's feedback could not be checked against what Chrona
  published.

## Consequences

- Reversible: the records are Chrona's own, and the port isolates the
  channel.
- The engine and store do not yet use the outbox: the screens to stage,
  publish and hand off, and storing the outbox through the store port on
  GitHub, are a follow-up work item. Until then the outbox is proven against
  a fake Summa endpoint and Arca's in-memory provider
  (`SummaTransportTests`).
- No real end-to-end check against Summa is claimed: it waits on Summa's
  deployment (Summa WI-0036).
