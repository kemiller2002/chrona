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

let private ok =
    function
    | Ok value -> value
    | Error problems -> failwith $"%A{problems}"

let private zone = tryZone "America/New_York" |> ok
let private at (h: int) (m: int) = DateTimeOffset(2026, 10, 7, h + 4, m, 0, TimeSpan.Zero)

let private ctxAt performer (instant: DateTimeOffset) =
    { Performer = performer
      At = instant
      Source = "chrona-web"
      Zone = zone
      References = references
      CorrelationId = None }

let private actor = ctxAt "github:583231" (DateTimeOffset(2026, 10, 7, 22, 0, 0, TimeSpan.Zero))
let private approver = ctxAt "github:1001" (DateTimeOffset(2026, 10, 7, 22, 0, 0, TimeSpan.Zero))
let private later minutes = ctxAt "github:1001" (approver.At.AddMinutes(float minutes))
let private config = { ApprovalRequired = true }
let private policies = [ legacyDefault "org_acme" ]
let private day = DateOnly(2026, 10, 7)

let private activity id (h, m) minutes : A.Activity =
    let start = at h m

    { ActivityId = id
      OrganizationId = "org_acme"
      ActorId = "github:583231"
      Occurrence = occurrence zone start
      Timing = A.Interval(start, start.AddMinutes(float minutes))
      Minutes = minutes
      Classification =
        { ProjectId = "PRJ-1"
          ClientId = Some "CLI-1"
          EngagementId = None
          ActivityTypeId = "ACT-DEV"
          Tags = []
          Description = "Work"
          BusinessPurpose = "Delivery" }
      EntryMethod = A.Manual
      Billability = A.Billable
      BillingReference = A.noBillingReference
      Record = A.Recorded
      Review = A.Unsubmitted
      Publication = A.Unpublished
      Revision = 1
      CreatedAt = at 8 0
      LastChangedAt = at 8 0
      Reason = None
      WorkItemRef = None
      ExternalRef = None
      Evidence = []
      Lineage = []
      Source = None }

/// Recorded, submitted, approved and staged for publication.
let private staged (items: A.Activity list) =
    items
    |> List.fold (fun ledger a -> execute actor ledger (Record a) |> ok) empty
    |> start
    |> submit actor "S1" (day, day) (items |> List.map _.ActivityId)
    |> ok
    |> approve config approver "S1" None
    |> ok
    |> stage config policies approver (items |> List.map _.ActivityId)
    |> ok

/// A1 and A2 published and recorded, not yet sent.
let private published () =
    let workflow = staged [ activity "A1" (9, 0) 37; activity "A2" (10, 0) 45 ]
    let workflow, outbox, _ = Outbox.publish config policies approver "A1" (workflow, Outbox.empty) |> ok
    let workflow, outbox, _ = Outbox.publish config policies (later 1) "A2" (workflow, outbox) |> ok
    workflow, outbox

// ---- A fake Summa endpoint --------------------------------------------------------------

/// Summa's side, as far as Chrona can see it: it reads each message with the
/// contract's codec, stores a publication once per message id (a second
/// send is a retry), refuses what it is told to, and gives its feedback
/// every time it is asked, as Summa derives it from its books.
type private FakeSumma() =
    member val Stored: Map<string, Publication> = Map.empty with get, set
    member val Received: string list = [] with get, set
    member val Unreachable = 0 with get, set
    member val LoseAnswers = 0 with get, set
    member val Reject: Set<string> = Set.empty with get, set
    member val Feedback: string list = [] with get, set
    member val FeedbackDown = false with get, set

    member this.Endpoint: Transport.Endpoint =
        { Send =
            fun batch ->
                async {
                    if this.Unreachable > 0 then
                        this.Unreachable <- this.Unreachable - 1
                        return Error "Summa could not be reached"
                    else
                        let answers =
                            batch
                            |> List.map (fun (message: Transport.Outbound) ->
                                this.Received <- this.Received @ [ message.Text ]

                                match Codec.decodePublication message.Text with
                                | Error problems -> message.MessageId, Transport.Rejected $"%A{problems}"
                                | Ok _ when this.Reject.Contains message.MessageId -> message.MessageId, Transport.Rejected "the project is closed in Summa"
                                | Ok publication ->
                                    if not (this.Stored.ContainsKey message.MessageId) then
                                        this.Stored <- this.Stored.Add(message.MessageId, publication)

                                    message.MessageId, Transport.Accepted)
                            |> Map.ofList

                        if this.LoseAnswers > 0 then
                            this.LoseAnswers <- this.LoseAnswers - 1
                            return Error "the connection closed before Summa answered"
                        else
                            return Ok answers
                }
          Collect =
            fun () ->
                async {
                    if this.FeedbackDown then
                        return Error "Summa could not be reached"
                    else
                        return Ok this.Feedback
                } }

let private run (summa: FakeSumma) context state =
    Transport.exchange summa.Endpoint context "org_acme" state |> Async.RunSynchronously

let private invoiced (publicationId: string) (activityId: string) (organization: string) =
    Codec.encodeFeedback (
        InvoicedExternally
            { OrganizationId = organization
              PublicationId = publicationId
              ActivityId = activityId
              Revision = 1
              InvoiceReference = "INV-2026-0042"
              At = approver.At.AddHours 1.0 }
    )

let private outcomeCodes (receipt: Outbox.FeedbackReceipt) =
    match receipt.Outcome with
    | Outbox.Applied -> []
    | Outbox.NotApplied diagnostics -> diagnostics |> List.map code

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

// ---- Stored as Arca records -------------------------------------------------------------

let private commit (loaded: PublicationRecord.Loaded) (after: Outbox.Outbox) (state: InMemoryState) =
    let changes = PublicationRecord.changes loaded after |> ok
    let operation = Chrona.Domain.Storage.operation Fixture.ns (Fixture.operationContext ()) "publish time" changes |> ok

    match InMemory.commit operation state with
    | Ok receipt, next -> PublicationRecord.committed after receipt loaded, next
    | Error failure, _ -> failwith $"%A{failure}"

let rec private readAll (folder: RelativePath) (state: InMemoryState) : StoredObject list =
    match InMemory.list Fixture.ns folder state |> fst with
    | Error _ -> []
    | Ok listing ->
        listing.Entries
        |> List.collect (fun entry ->
            if entry.IsFolder then
                readAll entry.Path state
            else
                match InMemory.read Fixture.ns entry.Path state |> fst |> ok with
                | ReadOutcome.Found found -> [ found ]
                | _ -> [])

let private reload (state: InMemoryState) =
    PublicationRecord.folders () |> ok |> List.collect (fun folder -> readAll folder state) |> PublicationRecord.load

[<Fact>]
let ``publication records and feedback receipts are stored, read back as they were, and feedback is not applied again`` () =
    let workflow, outbox = published ()
    let summa = FakeSumma(Feedback = [ invoiced "pub-org_acme-A1-r1" "A1" "org_acme" ])
    let loaded, state = commit PublicationRecord.none outbox InMemory.empty

    // Stored before sending: a reload has both, pending.
    let read = reload state
    Assert.Empty(read.Problems)
    Assert.Equal<Map<string, Outbox.Entry>>(outbox.Entries, read.Outbox.Entries)

    // The exchange's result is stored as one commit: deliveries updated, the receipt created.
    let exchanged = run summa (later 5) (workflow, read.Outbox)
    let _, state = commit read exchanged.Outbox state
    let read = reload state
    Assert.Empty(read.Problems)
    Assert.Equal<Map<string, Outbox.Entry>>(exchanged.Outbox.Entries, read.Outbox.Entries)
    Assert.Equal(1, read.Outbox.Feedback.Count)

    // A reloaded workflow knows what was published and invoiced, from the records alone.
    let restored = Outbox.restore read.Outbox { exchanged.Workflow with Publications = Map.empty; Invoices = Map.empty }
    Assert.Equal<Map<string, PublicationRecord>>(exchanged.Workflow.Publications, restored.Publications)
    Assert.Equal<Map<string, InvoiceReport>>(exchanged.Workflow.Invoices, restored.Invoices)

    // The same feedback after the reload is not applied again.
    let again = run summa (later 10) (restored, read.Outbox)
    Assert.Empty(again.Received)
    Assert.Equal(Ok [], PublicationRecord.changes read again.Outbox)
    ignore loaded

[<Fact>]
let ``a second device cannot apply the same feedback again: its receipt already exists`` () =
    let workflow, outbox = published ()
    let loaded, state = commit PublicationRecord.none outbox InMemory.empty
    let feedback = [ invoiced "pub-org_acme-A1-r1" "A1" "org_acme" ]

    // Two devices decide on the same stored outbox.
    let _, first, _ = Transport.applyFeedback (later 5) "org_acme" feedback (workflow, loaded.Outbox)
    let _, second, _ = Transport.applyFeedback (later 6) "org_acme" feedback (workflow, loaded.Outbox)
    let _, state = commit loaded first state

    // The second device's create of the same receipt is refused by the store.
    let changes = PublicationRecord.changes loaded second |> ok
    let operation = Chrona.Domain.Storage.operation Fixture.ns (Fixture.operationContext ()) "receive feedback" changes |> ok

    match InMemory.commit operation state with
    | Error _, _ -> ()
    | Ok _, _ -> failwith "the same feedback was stored twice"

    Assert.Equal(1, (reload state).Outbox.Feedback.Count)

[<Fact>]
let ``a stored publication without its source activity or revision is reported, never trusted`` () =
    let workflow, outbox = published ()

    Assert.Empty(PublicationRecord.unsourced workflow.Ledger.Activities outbox)

    let missing = workflow.Ledger.Activities.Remove "A2"
    let behind = workflow.Ledger.Activities.Add("A1", { workflow.Ledger.Activities["A1"] with Revision = 0 })

    Assert.Equal<string list>([ "CHRONA.INTEGRITY.PUBLICATION_WITHOUT_SOURCE" ], PublicationRecord.unsourced missing outbox |> List.map code)
    Assert.Equal<Diagnostic list>([ PublicationWithoutSource "pub-org_acme-A1-r1" ], PublicationRecord.unsourced behind outbox)

[<Fact>]
let ``a stored publication that disagrees with its message is reported and left as it is`` () =
    let _, outbox = published ()
    let _, state = commit PublicationRecord.none outbox InMemory.empty
    let entry = outbox.Entries["pub-org_acme-A1-r1"]
    let path = PublicationRecord.entryPath entry |> ok
    let stored = Fixture.storedContent path state

    // Edited outside Chrona: the record says revision 2, its message revision 1.
    let forged =
        { Id = RecordId.create entry.MessageId |> ok
          Type = PublicationRecord.publicationType
          SchemaVersion = 1
          Mutability = Mutability.Mutable
          Body = PublicationRecord.entryBody { entry with Revision = 2 } }
        |> Record.encode Record.DefaultMaxBytes
        |> ok

    let read = PublicationRecord.load [ { stored with Content = forged } ]
    Assert.Empty(read.Outbox.Entries)
    Assert.Equal<string list>([ "CHRONA.STORAGE.INVALID_RECORD" ], read.Problems |> List.map code)

    // It is not written over on a guess.
    match PublicationRecord.changes read outbox with
    | Error [ UnstorableRecord("pub-org_acme-A1-r1", _) ] -> ()
    | other -> failwith $"%A{other}"

[<Fact>]
let ``a message the contract refuses is never recorded`` () =
    let blank =
        PublicationWithdrawn
            { PublicationId = "pub-org_acme-A1-r1"
              Source = { OrganizationId = "org_acme"; ActivityId = "A1"; Revision = 0 }
              Reason = Voided
              WithdrawnAt = approver.At }

    Assert.Equal(Error [ PublicationWithoutSource "pub-org_acme-A1-r1" ], Outbox.entryOf approver.At blank)

    let invalid =
        PublicationWithdrawn
            { PublicationId = " "
              Source = { OrganizationId = "org_acme"; ActivityId = "A1"; Revision = 2 }
              Reason = Voided
              WithdrawnAt = approver.At }

    match Outbox.entryOf approver.At invalid with
    | Error [ InvalidContractMessage _ ] -> ()
    | other -> failwith $"%A{other}"
