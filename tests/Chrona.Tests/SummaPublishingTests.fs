/// Publishing approved time and withdrawing publications over a whole choice
/// of activities (WI-0090; requirements expansion 17, 39 and 45): approval is
/// the stored period review's, the outcome is all or none, and a withdrawal
/// is recorded once and delivered once. Pure.
module Chrona.Tests.SummaPublishingTests

open System
open Xunit
open Chrona.Domain
open Chrona.Domain.Diagnostics
open Chrona.Domain.Ledger
open Chrona.Domain.Review
open Chrona.Summa
open Chrona.Tests.SummaTransportFixture

module A = Chrona.Domain.Activity

let private recorded (items: A.Activity list) =
    items |> List.fold (fun ledger a -> execute actor ledger (Record a) |> ok) empty

let private period = Periods.containing (Periods.defaultConfig "America/New_York") day

/// The period review steps of a submission and its approval, as stored.
let private steps (kind: PeriodReview.ReviewKind) (ledger: Ledger) =
    let covered = ledger.Activities |> Map.toList |> List.map (fun (id, a) -> id, a.Revision)

    { Kind = kind
      ActorId = "github:583231"
      Period = period
      SubmissionId = "S1"
      By = (if kind = PeriodReview.Approval then "github:1001" else "github:583231")
      At = approver.At
      Covered = covered
      Note = None }
    : PeriodReview.PeriodReview

/// The activities as a person's period review leaves them: submitted, then approved.
let private approvedLedger (items: A.Activity list) =
    let ledger = recorded items
    let ids = items |> List.map _.ActivityId

    let workflow =
        start ledger |> submit actor "S1" (day, day) ids |> ok |> approve config approver "S1" None |> ok

    workflow.Ledger

let private publish (workflow: Workflow) (ids: string list) =
    Publishing.publishApproved config policies approver ids (workflow, Outbox.empty)

let private codes (refusals: Publishing.Refusal list) =
    refusals |> List.map (fun r -> r.ActivityId, r.Diagnostics |> List.map code)

let private two = [ activity "A1" (9, 0) 37; activity "A2" (10, 0) 45 ]

// ---- the stored period reviews are the approval ---------------------------------------

[<Fact>]
let ``approved time is staged, published and recorded for Summa in one step`` () =
    let ledger = approvedLedger two
    let reviews = [ steps PeriodReview.Submission ledger; steps PeriodReview.Approval ledger ]
    let workflow = PeriodReview.workflowWithApprovals ledger reviews

    let published, outbox, entries = publish workflow [ "A1"; "A2" ] |> ok

    Assert.Equal(2, entries.Length)
    Assert.Equal<string list>([ "pub-org_acme-A1-r1"; "pub-org_acme-A2-r1" ], entries |> List.map _.MessageId)
    Assert.True(published.Ledger.Activities |> Map.forall (fun _ a -> a.Publication = A.Published))
    Assert.Equal<string list>([ "pub-org_acme-A1-r1"; "pub-org_acme-A2-r1" ], Outbox.due outbox |> List.map _.MessageId)
    // The message carries the approval the stored review recorded.
    Assert.Contains("github:1001", entries.Head.Text)

[<Fact>]
let ``time that is not approved is refused with why, and nothing is published`` () =
    let ledger = recorded two
    let workflow = PeriodReview.workflowWithApprovals ledger [ steps PeriodReview.Submission ledger ]

    let refusals = publish workflow [ "A1"; "A2" ] |> function Error r -> r | Ok _ -> failwith "published"

    Assert.Equal<(string * string list) list>(
        [ "A1", [ "CHRONA.PUBLICATION.NOT_APPROVED" ]; "A2", [ "CHRONA.PUBLICATION.NOT_APPROVED" ] ],
        codes refusals
    )

[<Fact>]
let ``an activity marked approved is not published without the stored approval that covers it`` () =
    // The activity says Approved, but the period reviews hold no approval.
    let ledger = approvedLedger two
    let workflow = PeriodReview.workflowWithApprovals ledger [ steps PeriodReview.Submission ledger ]

    let refusals = publish workflow [ "A1" ] |> function Error r -> r | Ok _ -> failwith "published"
    Assert.Equal<(string * string list) list>([ "A1", [ "CHRONA.PUBLICATION.NOT_APPROVED" ] ], codes refusals)

[<Fact>]
let ``a rejection is not an approval`` () =
    let ledger = approvedLedger two
    let workflow = PeriodReview.workflowWithApprovals ledger [ steps PeriodReview.Submission ledger; steps PeriodReview.Rejection ledger ]
    Assert.Empty(workflow.Approvals)
    Assert.True(publish workflow [ "A1" ] |> Result.isError)

[<Fact>]
let ``an approval of an earlier revision does not cover a changed activity`` () =
    let ledger = approvedLedger two
    let reviews = [ steps PeriodReview.Submission ledger; steps PeriodReview.Approval ledger ]
    // A1 changed after it was approved: it is at revision 2.
    let changed = { ledger with Activities = ledger.Activities.Add("A1", { ledger.Activities["A1"] with Revision = 2 }) }
    let workflow = PeriodReview.workflowWithApprovals changed reviews

    let refusals = publish workflow [ "A1" ] |> function Error r -> r | Ok _ -> failwith "published"
    Assert.Equal<(string * string list) list>([ "A1", [ "CHRONA.PUBLICATION.NOT_APPROVED" ] ], codes refusals)
    // The unchanged one is still covered.
    Assert.True(publish workflow [ "A2" ] |> Result.isOk)

[<Fact>]
let ``the outcome is all or none: one refusal publishes nothing, and each refusal is named`` () =
    let items = two @ [ { activity "A3" (11, 0) 30 with Billability = A.NonBillable } ]
    let ledger = approvedLedger items
    let workflow = PeriodReview.workflowWithApprovals ledger [ steps PeriodReview.Submission ledger; steps PeriodReview.Approval ledger ]

    match publish workflow [ "A1"; "A2"; "A3"; "A9" ] with
    | Ok _ -> failwith "published"
    | Error refusals ->
        Assert.Equal<string list>([ "A3"; "A9" ], refusals |> List.map _.ActivityId)
        Assert.Equal<string list>([ "CHRONA.LIFECYCLE.UNKNOWN_ACTIVITY" ], codes refusals |> List.find (fst >> (=) "A9") |> snd)

    // Asked for only what passes, it publishes.
    Assert.True(publish workflow [ "A1"; "A2" ] |> Result.isOk)

[<Fact>]
let ``time published already is refused, and publishing the same ids twice in one request records one message`` () =
    let ledger = approvedLedger two
    let workflow = PeriodReview.workflowWithApprovals ledger [ steps PeriodReview.Submission ledger; steps PeriodReview.Approval ledger ]
    let published, outbox, entries = publish workflow [ "A1"; "A1" ] |> ok
    Assert.Equal(1, entries.Length)

    let again = Publishing.publishApproved config policies approver [ "A1" ] (published, outbox)
    Assert.Equal<(string * string list) list>([ "A1", [ "CHRONA.PUBLICATION.DUPLICATE" ] ], again |> function Error r -> codes r | Ok _ -> failwith "published")

// ---- withdrawing ----------------------------------------------------------------------

/// A1 published and then voided.
let private voided () =
    let ledger = approvedLedger two
    let workflow = PeriodReview.workflowWithApprovals ledger [ steps PeriodReview.Submission ledger; steps PeriodReview.Approval ledger ]
    let published, outbox, _ = publish workflow [ "A1"; "A2" ] |> ok
    let a1 = { published.Ledger.Activities["A1"] with Record = A.Voided "Entered twice"; Publication = A.AdjustmentRequired }
    { published with Ledger = { published.Ledger with Activities = published.Ledger.Activities.Add("A1", a1) } }, outbox

[<Fact>]
let ``a corrected publication is withdrawn: recorded once, delivered once`` () =
    let workflow, outbox = voided ()
    Assert.True(Review.withdrawable workflow.Ledger.Activities["A1"])

    let withdrawn, entries = Publishing.withdrawAll (later 1) [ "A1" ] (workflow, outbox) |> ok
    let entry = entries |> List.exactlyOne
    Assert.Equal("withdraw-pub-org_acme-A1-r1", entry.MessageId)
    Assert.Equal(Outbox.Withdraw, entry.Kind)
    Assert.Equal(3, withdrawn.Entries.Count)

    // Withdrawing again records nothing new.
    let again, entries = Publishing.withdrawAll (later 9) [ "A1" ] (workflow, withdrawn) |> ok
    Assert.Equal(withdrawn, again)
    Assert.Equal(entry, entries.Head)

    // Delivered once: a repeated answer changes nothing.
    let delivered = Outbox.delivered (later 2).At entry.MessageId again
    let twice = Outbox.delivered (later 3).At entry.MessageId delivered
    Assert.Equal(delivered, twice)
    Assert.Equal(Outbox.Delivered(1, (later 2).At), twice.Entries[entry.MessageId].Delivery)
    Assert.DoesNotContain(entry.MessageId, Outbox.due twice |> List.map _.MessageId)


[<Fact>]
let ``time still billable as published, or never published, cannot be withdrawn`` () =
    let workflow, outbox = voided ()

    let still = Publishing.withdrawAll (later 1) [ "A2" ] (workflow, outbox)
    Assert.Equal<(string * string list) list>([ "A2", [ "CHRONA.PUBLICATION.STATE_CONFLICT" ] ], still |> function Error r -> codes r | Ok _ -> failwith "recorded")

    let never = Publishing.withdrawAll (later 1) [ "A1"; "A9" ] (workflow, outbox)
    Assert.Equal<string list>([ "A9" ], never |> function Error r -> r |> List.map _.ActivityId | Ok _ -> failwith "recorded")
