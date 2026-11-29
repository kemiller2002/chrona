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

module Chrona.Tests.SummaTransportFixture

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

let ok =
    function
    | Ok value -> value
    | Error problems -> failwith $"%A{problems}"

let zone = tryZone "America/New_York" |> ok
let at (h: int) (m: int) = DateTimeOffset(2026, 10, 7, h + 4, m, 0, TimeSpan.Zero)

let ctxAt performer (instant: DateTimeOffset) =
    { Performer = performer
      At = instant
      Source = "chrona-web"
      Zone = zone
      References = references
      CorrelationId = None }

let actor = ctxAt "github:583231" (DateTimeOffset(2026, 10, 7, 22, 0, 0, TimeSpan.Zero))
let approver = ctxAt "github:1001" (DateTimeOffset(2026, 10, 7, 22, 0, 0, TimeSpan.Zero))
let later minutes = ctxAt "github:1001" (approver.At.AddMinutes(float minutes))
let config = { ApprovalRequired = true }
let policies = [ legacyDefault "org_acme" ]
let day = DateOnly(2026, 10, 7)

let activity id (h, m) minutes : A.Activity =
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
let staged (items: A.Activity list) =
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
let published () =
    let workflow = staged [ activity "A1" (9, 0) 37; activity "A2" (10, 0) 45 ]
    let workflow, outbox, _ = Outbox.publish config policies approver "A1" (workflow, Outbox.empty) |> ok
    let workflow, outbox, _ = Outbox.publish config policies (later 1) "A2" (workflow, outbox) |> ok
    workflow, outbox

// ---- A fake Summa endpoint --------------------------------------------------------------

/// Summa's side, as far as Chrona can see it: it reads each message with the
/// contract's codec, stores a publication once per message id (a second
/// send is a retry), refuses what it is told to, and gives its feedback
/// every time it is asked, as Summa derives it from its books.
type FakeSumma() =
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

let run (summa: FakeSumma) context state =
    Transport.exchange summa.Endpoint context "org_acme" state |> Async.RunSynchronously

let invoiced (publicationId: string) (activityId: string) (organization: string) =
    Codec.encodeFeedback (
        InvoicedExternally
            { OrganizationId = organization
              PublicationId = publicationId
              ActivityId = activityId
              Revision = 1
              InvoiceReference = "INV-2026-0042"
              At = approver.At.AddHours 1.0 }
    )

let outcomeCodes (receipt: Outbox.FeedbackReceipt) =
    match receipt.Outcome with
    | Outbox.Applied -> []
    | Outbox.NotApplied diagnostics -> diagnostics |> List.map code
