/// Publication transport and stored publication records (WI-0061,
/// DF-CHRONA-2026-0008; requirements expansion 17, 26, 39 and 45;
/// scenarios 35-38): every message is recorded before it is sent, sent
/// again as the same message after a failure or a lost answer, never sent
/// again once Summa accepted or refused it, and Summa's feedback is applied
/// exactly once. Against a fake Summa endpoint that reads the contract with
/// Summa's own codec, and Arca's in-memory provider.
///
/// Not a real Summa: the end-to-end check waits on a deployment
/// (Summa WI-0036).

module Chrona.Tests.SummaTransportTests

open System
open Xunit
open Arca
open Summa.Contracts.ChronaBilling.V1
open Chrona.Tests.Support
open Chrona.Domain.Diagnostics
open Chrona.Domain.Time
open Chrona.Domain.Ledger
open Chrona.Domain.Billing
open Chrona.Domain.Review
open Chrona.Summa

module A = Chrona.Domain.Activity
module Fixture = Chrona.Tests.PersistenceFixture
open Chrona.Tests.SummaTransportFixture

// ---- Recording and sending --------------------------------------------------------------

[<Fact>]
let ``a publication is recorded before it is sent, then delivered once`` () =
    let workflow, outbox = published ()
    let entry = outbox.Entries["pub-org_acme-A1-r1"]

    Assert.Equal(A.Published, workflow.Ledger.Activities["A1"].Publication)
    Assert.Equal(Outbox.Pending, entry.Delivery)
    Assert.Equal((Outbox.Publish, "A1", 1), (entry.Kind, entry.ActivityId, entry.Revision))
    // The recorded text is the contract's canonical message, sent as it is.
    Assert.True(Codec.decodePublication entry.Text |> Result.isOk)
    Assert.Equal<string list>([ "pub-org_acme-A1-r1"; "pub-org_acme-A2-r1" ], Outbox.due outbox |> List.map _.MessageId)

    let summa = FakeSumma()
    let exchanged = run summa (later 5) (workflow, outbox)

    Assert.Equal<string list>([ "pub-org_acme-A1-r1"; "pub-org_acme-A2-r1" ], exchanged.Delivered)
    Assert.Equal<string list>([ entry.Text; outbox.Entries["pub-org_acme-A2-r1"].Text ], summa.Received)
    Assert.Equal(Outbox.Delivered(1, (later 5).At), exchanged.Outbox.Entries["pub-org_acme-A1-r1"].Delivery)
    Assert.Empty(Outbox.due exchanged.Outbox)

    // Nothing is due, so nothing is sent again.
    let again = run summa (later 10) (exchanged.Workflow, exchanged.Outbox)
    Assert.Empty(again.Delivered)
    Assert.Equal(2, summa.Received.Length)

[<Fact>]
let ``a batch that does not reach Summa is sent again later as the same message`` () =
    let workflow, outbox = published ()
    let summa = FakeSumma(Unreachable = 1)

    let first = run summa (later 5) (workflow, outbox)
    Assert.Empty(first.Delivered)
    Assert.Equal<string list>([ "pub-org_acme-A1-r1"; "pub-org_acme-A2-r1" ], first.Retrying)
    Assert.Equal<string list>([ "sending: Summa could not be reached" ], first.Problems)

    match first.Outbox.Entries["pub-org_acme-A1-r1"].Delivery with
    | Outbox.Failed(1, _, _) -> ()
    | other -> failwith $"%A{other}"

    let second = run summa (later 10) (first.Workflow, first.Outbox)
    Assert.Equal<string list>([ "pub-org_acme-A1-r1"; "pub-org_acme-A2-r1" ], second.Delivered)
    Assert.Equal(Outbox.Delivered(2, (later 10).At), second.Outbox.Entries["pub-org_acme-A1-r1"].Delivery)
    Assert.Equal(2, summa.Stored.Count)

[<Fact>]
let ``a lost answer is a retry that Summa reads as the same publication, never a second one`` () =
    let workflow, outbox = published ()
    let summa = FakeSumma(LoseAnswers = 1)

    let first = run summa (later 5) (workflow, outbox)
    Assert.Equal<string list>([ "pub-org_acme-A1-r1"; "pub-org_acme-A2-r1" ], first.Retrying)
    Assert.Equal(2, summa.Stored.Count)

    let second = run summa (later 10) (first.Workflow, first.Outbox)
    Assert.Equal<string list>([ "pub-org_acme-A1-r1"; "pub-org_acme-A2-r1" ], second.Delivered)

    // Sent twice, byte for byte the same, and stored once.
    Assert.Equal(4, summa.Received.Length)
    Assert.Equal<string list>(summa.Received |> List.take 2, summa.Received |> List.skip 2)
    Assert.Equal(2, summa.Stored.Count)

[<Fact>]
let ``a message Summa refuses is an obligation and is not sent again`` () =
    let workflow, outbox = published ()
    let summa = FakeSumma(Reject = set [ "pub-org_acme-A2-r1" ])

    let first = run summa (later 5) (workflow, outbox)
    Assert.Equal<string list>([ "pub-org_acme-A1-r1" ], first.Delivered)
    Assert.Equal<string list>([ "pub-org_acme-A2-r1" ], first.Refused)
    Assert.Equal<string list>([ "pub-org_acme-A2-r1" ], Outbox.refused first.Outbox |> List.map _.MessageId)

    let second = run summa (later 10) (first.Workflow, first.Outbox)
    Assert.Empty(second.Refused)
    Assert.Equal(2, summa.Received.Length)

[<Fact>]
let ``a late answer for a delivered message changes nothing`` () =
    let _, outbox = published ()
    let delivered = Outbox.delivered (later 5).At "pub-org_acme-A1-r1" outbox
    Assert.Equal(delivered, Outbox.failed (later 6).At "late" "pub-org_acme-A1-r1" delivered)
    Assert.Equal(delivered, Outbox.delivered (later 7).At "pub-org_acme-A1-r1" delivered)

[<Fact>]
let ``recording the same message again keeps it; other content under its id is refused`` () =
    let _, outbox = published ()
    let entry = { outbox.Entries["pub-org_acme-A1-r1"] with Delivery = Outbox.Pending }
    let sent = Outbox.delivered (later 5).At entry.MessageId outbox

    Assert.Equal(Ok sent, Outbox.record entry sent)

    match Outbox.record { entry with Text = entry.Text.Replace("\"billableMinutes\":", "\"billableMinutes\": ") } sent with
    | Error [ PublicationRecordConflict "pub-org_acme-A1-r1" ] -> ()
    | other -> failwith $"%A{other}"

// ---- Withdrawal -------------------------------------------------------------------------

[<Fact>]
let ``published time voided afterwards is withdrawn once, and the withdrawal is delivered`` () =
    let workflow, outbox = published ()
    let summa = FakeSumma()
    let sent = run summa (later 5) (workflow, outbox)

    // Still billable as published: nothing to withdraw.
    match Outbox.withdraw (later 6) "A1" (sent.Workflow, sent.Outbox) with
    | Error [ PublicationStateConflict _ ] -> ()
    | other -> failwith $"%A{other}"

    let voided = execute actor sent.Workflow.Ledger (Void("A1", 1, "Duplicate")) |> ok
    let workflow = { sent.Workflow with Ledger = voided }
    let outbox, withdrawal = Outbox.withdraw (later 7) "A1" (workflow, sent.Outbox) |> ok

    Assert.Equal("withdraw-pub-org_acme-A1-r1", withdrawal.MessageId)
    Assert.Equal((Outbox.Withdraw, "pub-org_acme-A1-r1", 2), (withdrawal.Kind, withdrawal.PublicationId, withdrawal.Revision))

    // Withdrawing again, even later, is the withdrawal already recorded.
    let again, same = Outbox.withdraw (later 30) "A1" (workflow, outbox) |> ok
    Assert.Equal(outbox, again)
    Assert.Equal(withdrawal, same)

    let delivered = run summa (later 8) (workflow, outbox)
    Assert.Equal<string list>([ "withdraw-pub-org_acme-A1-r1" ], delivered.Delivered)

    match summa.Stored.TryFind "withdraw-pub-org_acme-A1-r1" with
    | Some(PublicationWithdrawn found) -> Assert.Equal(Voided, found.Reason)
    | other -> failwith $"%A{other}"

// ---- Feedback ---------------------------------------------------------------------------

[<Fact>]
let ``Summa's feedback is applied exactly once, however often Summa gives it`` () =
    let workflow, outbox = published ()
    let summa = FakeSumma(Feedback = [ invoiced "pub-org_acme-A1-r1" "A1" "org_acme" ])

    let first = run summa (later 5) (workflow, outbox)
    Assert.Equal(A.InvoicedExternally, first.Workflow.Ledger.Activities["A1"].Publication)
    Assert.Equal("INV-2026-0042", first.Workflow.Invoices["A1"].InvoiceReference)
    Assert.Equal<Outbox.FeedbackOutcome list>([ Outbox.Applied ], first.Received |> List.map _.Outcome)

    // The same feedback, twice in one answer and again in the next exchange.
    summa.Feedback <- summa.Feedback @ summa.Feedback
    let second = run summa (later 10) (first.Workflow, first.Outbox)
    Assert.Empty(second.Received)
    Assert.Equal(first.Workflow.Ledger.Audit.Length, second.Workflow.Ledger.Audit.Length)
    Assert.Equal(1, second.Outbox.Feedback.Count)

[<Fact>]
let ``feedback that is not for a publication Chrona recorded is kept with its reason and never applied`` () =
    let workflow, outbox = published ()

    let unsupported = (invoiced "pub-org_acme-A1-r1" "A1" "org_acme").Replace("\"version\":\"1.0\"", "\"version\":\"2.0\"")
    Assert.Contains("\"version\":\"2.0\"", unsupported)

    let summa =
        FakeSumma(
            Feedback =
                [ invoiced "pub-org_acme-A9-r1" "A9" "org_acme"
                  invoiced "pub-org_acme-A1-r1" "A1" "org_other"
                  unsupported
                  "{\"not\":\"a message\"}" ]
        )

    let exchanged = run summa (later 5) (workflow, outbox)

    let expected =
        [ [ "CHRONA.PUBLICATION.UNKNOWN" ]
          [ "CHRONA.AUTH.ORGANIZATION_MISMATCH" ]
          [ "CHRONA.INTEGRATION.UNSUPPORTED_CONTRACT_VERSION" ]
          [ "CHRONA.INTEGRATION.INVALID_MESSAGE" ] ]

    Assert.Equal(sprintf "%A" expected, sprintf "%A" (exchanged.Received |> List.map outcomeCodes))

    Assert.Equal(A.Published, exchanged.Workflow.Ledger.Activities["A1"].Publication)
    Assert.Empty(exchanged.Workflow.Invoices)
    Assert.Equal(4, (Outbox.notApplied exchanged.Outbox).Length)

    // Asked again, nothing new is received, and nothing is applied.
    let again = run summa (later 10) (exchanged.Workflow, exchanged.Outbox)
    Assert.Empty(again.Received)

[<Fact>]
let ``feedback still arrives when sending fails, and sending is retried when feedback cannot be collected`` () =
    let workflow, outbox = published ()
    let summa = FakeSumma(Unreachable = 1, Feedback = [ invoiced "pub-org_acme-A1-r1" "A1" "org_acme" ])
    let first = run summa (later 5) (workflow, outbox)

    // Not delivered yet, and Summa's report names a publication Chrona recorded: applied.
    Assert.Equal<string list>([ "pub-org_acme-A1-r1"; "pub-org_acme-A2-r1" ], first.Retrying)
    Assert.Equal(A.InvoicedExternally, first.Workflow.Ledger.Activities["A1"].Publication)

    summa.FeedbackDown <- true
    let second = run summa (later 10) (first.Workflow, first.Outbox)
    Assert.Equal<string list>([ "pub-org_acme-A1-r1"; "pub-org_acme-A2-r1" ], second.Delivered)
    Assert.Equal<string list>([ "collecting feedback: Summa could not be reached" ], second.Problems)

// ---- The hand-off Summa reads today -------------------------------------------------------

[<Fact>]
let ``the hand-off is what Summa's import reads: one canonical message per line`` () =
    let workflow, outbox = published ()
    let text = Transport.Handoff.text outbox
    let lines = Transport.Handoff.lines (text + "\n\n")

    Assert.Equal(2, lines.Length)

    for line in lines do
        Assert.True(Codec.decodePublication line |> Result.isOk)

    let handed = Transport.Handoff.handedOff (later 5).At [ "pub-org_acme-A1-r1"; "pub-org_acme-A2-r1" ] outbox
    Assert.Empty(Outbox.due handed)
    Assert.Equal("", Transport.Handoff.text handed)

    // Summa's feedback pasted back is applied once.
    let pasted = Transport.Handoff.lines (invoiced "pub-org_acme-A1-r1" "A1" "org_acme" + "\r\n")
    let after, recorded, received = Transport.applyFeedback (later 6) "org_acme" pasted (workflow, handed)
    Assert.Equal(A.InvoicedExternally, after.Ledger.Activities["A1"].Publication)
    let _, _, none = Transport.applyFeedback (later 7) "org_acme" pasted (after, recorded)
    Assert.Equal(1, received.Length)
    Assert.Empty(none)
