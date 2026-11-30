/// Publishing approved time, withdrawing a publication, handing the batch
/// over and pasting Summa's feedback, through the Summa screen and the store
/// (WI-0090; requirements expansion 17, 34, 39 and 45; DF-CHRONA-2026-0008).
/// Against Arca's in-memory GitHub and a Summa that is only the text of its
/// messages: the real end-to-end check waits on Summa's deployment (Summa
/// WI-0036).
[<Xunit.Collection("Store")>]
module Chrona.Tests.StoreSummaTests

open System
open Xunit
open Arca
open Chrona.Domain
open Chrona.Domain.Diagnostics
open Chrona.Engine.View
open Chrona.Engine.App
open Chrona.Engine.App.ModelPorts
open Chrona.Engine.App.Update
open Chrona.Application
open Chrona.Summa
open Chrona.Tests.StoreBrowserFixture
open Chrona.Tests.StoreDeviceFixture
open Chrona.Tests.StoreFixtures
open Chrona.Tests.SummaTransportFixture
open Chrona.Tests.StorePublicationTests

let private rowsOf (key: string) (device: Device) =
    match (Project.project device.Model |> Map.ofList)[key] with
    | Items rows -> rows |> List.map Map.ofList
    | other -> failwith $"%A{other}"

let private idsOfRows (key: string) (device: Device) =
    rowsOf key device
    |> List.map (fun row ->
        match row["id"] with
        | Text id -> id
        | other -> failwith $"%A{other}")
    |> List.sort

/// An organization that requires approval; hubot recorded and submitted time,
/// and the owner approved it. The owner also has time of their own that was
/// never submitted. Returns the records, the owner's device and hubot's time.
let private approvedByOwner () =
    let github = InMemoryStore()
    let hubotConfig = configuration "production"
    let owner = Device(github, RepositoryVisibility.Private, "production")
    owner.Open()
    owner.Ui("memberId", "1001")
    owner.Ui("memberName", "hubot")
    owner.Ui("memberAccess", "ownTime")
    owner.Ui("admitMember", "")
    owner.Send(Ui("periodSubmissionExpected", None, "", Some true))
    owner.Send(Ui("periodApprovalRequired", None, "", Some true))
    owner.Ui("savePeriodSettings", "")
    record owner "07:00" "07:30" "Owner's own"

    let teammate = Device(github, RepositoryVisibility.Private, "production", hubot, hubotConfig)
    teammate.Open()
    record teammate "08:00" "08:30" "Hubot's work"
    teammate.Ui("submitPeriod", "")

    let approver = Device(github, RepositoryVisibility.Private, "production")
    approver.Open()
    let submission = PeriodReview.awaitingApproval true approver.Model.Reviews |> List.exactlyOne
    approver.Send(Ui("approveSubmission", Some submission.SubmissionId, "", None))
    Assert.Empty(approver.Model.Store.Pending)
    let theirs = approver.Model.Reviewing |> List.exactlyOne
    github, approver, teammate, theirs

// ---- publishing only approved time ------------------------------------------------------

[<Fact>]
let ``only time approved in a stored period review is published, in one commit with its activity`` () =
    let github, owner, _, theirs = approvedByOwner ()
    owner.Send(LocationMoved "#/summa")
    // The owner's own time was never submitted, so it is not offered.
    Assert.Equal<string list>([ theirs.ActivityId ], idsOfRows "summaReady" owner)
    let commits = github.State.History.Length

    owner.Ui("publishApproved", "")

    Assert.Equal(commits + 1, github.State.History.Length)
    Assert.Equal("1 activity published, recorded for Summa. Hand the batch over next.", announced owner)
    Assert.Equal<string list>([], idsOfRows "summaReady" owner)
    Assert.Equal(Activity.Published, (owner.Model.Reviewing |> List.exactlyOne).Publication)
    Assert.True(owner.Model.Ledger.Activities |> Map.forall (fun _ a -> a.Publication = Activity.Unpublished), "the owner's unapproved time stays unpublished")

    // The publication is recorded for Summa with the approval that covers it.
    let status = owner.Model.Publications
    Assert.Equal(1, status.Awaiting.Length)
    Assert.Contains(hubot.ActorId, status.Batch)
    Assert.Equal(1, pathsUnder github "records/chrona.publication/" |> List.length)

    // Another device reads the same: published, and waiting to be handed over.
    let other = open' github
    Assert.Equal(status, other.Model.Publications)

    // The person whose time it is sees it published.
    let theirsAgain = Device(github, RepositoryVisibility.Private, "production", hubot, configuration "production")
    theirsAgain.Open()
    Assert.Equal(Activity.Published, (theirsAgain.Model.Ledger.Activities |> Map.toList |> List.exactlyOne |> snd).Publication)

[<Fact>]
let ``a second publish of the same time publishes nothing again`` () =
    let github, owner, _, _ = approvedByOwner ()
    owner.Send(LocationMoved "#/summa")
    owner.Ui("publishApproved", "")
    let commits = github.State.History.Length

    owner.Ui("publishApproved", "")
    Assert.Equal(commits, github.State.History.Length)
    Assert.Equal("No approved time is waiting to be published.", announced owner)
    Assert.Equal(1, owner.Model.Publications.Awaiting.Length)

    // Even asked of the store directly, the store decides on what it holds.
    owner.Publish(PublishApproved [ (owner.Model.Reviewing |> List.exactlyOne).ActivityId ])
    Assert.Equal(commits, github.State.History.Length)
    Assert.Contains("Nothing changed", announced owner)
    Assert.Contains("CHRONA.PUBLICATION.DUPLICATE", announced owner)

[<Fact>]
let ``the store refuses time that is not approved, whatever it is asked, and changes nothing`` () =
    let github, owner, _, theirs = approvedByOwner ()
    let own = owner.Model.Ledger.Activities |> Map.toList |> List.head |> fst
    let commits = github.State.History.Length

    owner.Publish(PublishApproved [ own ])
    Assert.Equal(commits, github.State.History.Length)
    Assert.Contains("CHRONA.PUBLICATION.NOT_APPROVED", announced owner)
    Assert.Equal(Activity.Unpublished, owner.Model.Ledger.Activities[own].Publication)

    // All or none: approved time asked for with time that is not approved is not published.
    owner.Publish(PublishApproved [ theirs.ActivityId; own ])
    Assert.Equal(commits, github.State.History.Length)
    Assert.Empty(owner.Model.Publications.Awaiting)
    Assert.Equal(Activity.Unpublished, (owner.Model.Reviewing |> List.exactlyOne).Publication)

    // Time that does not exist is refused too.
    owner.Publish(PublishApproved [ "ACT-nothing" ])
    Assert.Equal(commits, github.State.History.Length)
    Assert.Contains("ACT-nothing", announced owner)

[<Fact>]
let ``someone without the access to publish billable time cannot publish, even their own approved time`` () =
    let github, owner, teammate, theirs = approvedByOwner ()
    let back = Device(github, RepositoryVisibility.Private, "production", hubot, configuration "production")
    back.Open()
    let commits = github.State.History.Length

    back.Publish(PublishApproved [ theirs.ActivityId ])
    Assert.Equal(commits, github.State.History.Length)
    Assert.Contains("You may not publish or withdraw time here", announced back)
    Assert.Equal(Activity.Unpublished, back.Model.Ledger.Activities[theirs.ActivityId].Publication)

    // Nor through the screen: the engine refuses where the command was made.
    back.Send(LocationMoved "#/summa")
    back.Ui("publishApproved", "")
    Assert.Equal(commits, github.State.History.Length)
    Assert.True(viewFlag "hasSummaProblems" back.Model)

// ---- the hand-off --------------------------------------------------------------------

[<Fact>]
let ``the batch is marked handed over only after the person confirms it, once`` () =
    let github, owner, _, _ = approvedByOwner ()
    owner.Send(LocationMoved "#/summa")
    owner.Ui("publishApproved", "")
    let commits = github.State.History.Length
    Assert.True(viewFlag "hasSummaBatch" owner.Model)

    // Asking is not confirming: nothing is written.
    owner.Ui("handedOver", "")
    Assert.True(viewFlag "summaConfirming" owner.Model)
    Assert.Equal(commits, github.State.History.Length)
    owner.Ui("handedOverCancel", "")
    Assert.Equal(commits, github.State.History.Length)
    Assert.Equal(1, owner.Model.Publications.Awaiting.Length)

    let awaiting = owner.Model.Publications.Awaiting
    owner.Ui("handedOver", "")
    owner.Ui("handedOverConfirmed", "")
    Assert.Equal(commits + 1, github.State.History.Length)
    Assert.Empty(owner.Model.Publications.Awaiting)
    Assert.Equal(1, owner.Model.Publications.Delivered)
    Assert.False(viewFlag "hasSummaBatch" owner.Model)

    // Another page that still shows it waiting cannot hand it over again.
    let stale = open' github
    Assert.Equal(1, stale.Model.Publications.Delivered)
    stale.Publish(HandedOff awaiting)
    Assert.Equal(commits + 1, github.State.History.Length)

// ---- withdrawing a publication ---------------------------------------------------------

/// The first activity was published, then voided and so no longer billable
/// as published; the second was published and is unchanged.
let private withdrawable () =
    let github, first = recorded ()
    let workflow, outbox = publishedFrom first 1
    let voided =
        workflow.Ledger.Activities
        |> Map.toList
        |> List.head
        |> snd
        |> fun a -> { a with Record = Activity.Voided "Entered twice"; Publication = Activity.AdjustmentRequired }

    let workflow = { workflow with Ledger = { workflow.Ledger with Activities = workflow.Ledger.Activities.Add(voided.ActivityId, voided) } }
    // Everything published was handed over already.
    let outbox = outbox.Entries |> Map.fold (fun current id _ -> Outbox.delivered (later 1).At id current) outbox
    store github workflow outbox true
    github, voided

[<Fact>]
let ``a withdrawal is recorded once, in one commit, and delivered once`` () =
    let github, voided = withdrawable ()
    let device = open' github
    device.Send(LocationMoved "#/summa")
    Assert.Equal<string list>([ voided.ActivityId ], idsOfRows "summaWithdraw" device)
    Assert.Empty(device.Model.Publications.Awaiting)
    let commits = github.State.History.Length

    device.Ui("withdrawPublication", voided.ActivityId, "")

    Assert.Equal(commits + 1, github.State.History.Length)
    Assert.Equal("1 withdrawal recorded for Summa. Hand the batch over next.", announced device)
    Assert.Empty(idsOfRows "summaWithdraw" device)
    Assert.Equal<string list>([ voided.ActivityId ], device.Model.Publications.Withdrawing)
    let withdrawn = device.Model.Publications.Awaiting |> List.exactlyOne
    Assert.Equal("withdraw-" + (Billing.publicationId voided.OrganizationId voided.ActivityId 1), withdrawn)

    // Asked again, even directly of the store, nothing more is recorded.
    device.Publish(WithdrawPublications [ voided.ActivityId ])
    Assert.Equal(commits + 1, github.State.History.Length)
    Assert.Equal(1, device.Model.Publications.Awaiting.Length)

    // Handed over, it is delivered once and not again.
    device.Ui("handedOver", "")
    device.Ui("handedOverConfirmed", "")
    Assert.Equal(commits + 2, github.State.History.Length)
    Assert.Empty(device.Model.Publications.Awaiting)
    device.Publish(HandedOff [ withdrawn ])
    Assert.Equal(commits + 2, github.State.History.Length)
    Assert.Contains("None of these messages is waiting", announced device)

    let other = open' github
    Assert.Empty(other.Model.Publications.Awaiting)
    Assert.Equal<string list>([ voided.ActivityId ], other.Model.Publications.Withdrawing)
    Assert.Empty(idsOfRows "summaWithdraw" other)

[<Fact>]
let ``time still billable as published cannot be withdrawn, and nothing is recorded`` () =
    let github, first = recorded ()
    let workflow, outbox = publishedFrom first 1
    let id = workflow.Ledger.Activities |> Map.toList |> List.head |> fst
    store github workflow outbox true
    let device = open' github
    let commits = github.State.History.Length

    device.Publish(WithdrawPublications [ id ])
    Assert.Equal(commits, github.State.History.Length)
    Assert.Contains("CHRONA.PUBLICATION.STATE_CONFLICT", announced device)
    Assert.Empty(device.Model.Publications.Withdrawing)

    device.Publish(WithdrawPublications [ "ACT-nothing" ])
    Assert.Equal(commits, github.State.History.Length)

// ---- pasted feedback: malformed, for another organization, unknown ---------------------

[<Fact>]
let ``pasted feedback that is malformed, for another organization or unknown is kept and not applied`` () =
    let github, first = recorded ()
    let workflow, outbox = publishedFrom first 1
    let outbox = outbox.Entries |> Map.fold (fun current id _ -> Outbox.delivered (later 1).At id current) outbox
    store github workflow outbox true
    let device = open' github
    device.Send(LocationMoved "#/summa")
    let before = device.Model.Ledger.Activities
    let commits = github.State.History.Length

    let pasted =
        [ "this is not a message of the contract"
          invoiced "pub-org_acme-X9-r1" "X9" "org_acme"
          invoiced "pub-org_other-A1-r1" "A1" "org_other" ]
        |> String.concat "\n"

    device.Ui("summaFeedback", pasted)
    device.Ui("applyFeedback", "")

    Assert.Equal(commits + 1, github.State.History.Length)
    Assert.Equal("0 applied, 3 kept without being applied, with why.", announced device)
    Assert.Equal<Map<string, Activity.Activity>>(before, device.Model.Ledger.Activities)

    let codes = device.Model.Publications.NotApplied |> List.map (fun (_, _, codes) -> codes) |> List.sort
    Assert.Equal<string list>([ "CHRONA.AUTH.ORGANIZATION_MISMATCH"; "CHRONA.INTEGRATION.INVALID_MESSAGE"; "CHRONA.PUBLICATION.UNKNOWN" ], codes)
    // Each is kept and listed on the screen, and the pasted text is cleared.
    Assert.Equal(3, rowsOf "publicationNotApplied" device |> List.length)
    Assert.Equal("", viewText "summaFeedback" device.Model)
    Assert.True(viewFlag "hasPublicationNotApplied" device.Model)

    // Pasted again, they are already received: nothing more is written.
    device.Ui("summaFeedback", pasted)
    device.Ui("applyFeedback", "")
    Assert.Equal(commits + 1, github.State.History.Length)
    Assert.Equal("0 applied, 3 already received.", announced device)

[<Fact>]
let ``pasting nothing, or with GitHub unreachable, applies nothing and keeps what was pasted`` () =
    let github, first = recorded ()
    let workflow, outbox = publishedFrom first 1
    store github workflow outbox true
    let device = open' github
    device.Send(LocationMoved "#/summa")
    let commits = github.State.History.Length

    device.Ui("applyFeedback", "")
    Assert.Equal(commits, github.State.History.Length)
    Assert.True(viewFlag "summaAnswerRefused" device.Model)

    device.Ui("summaFeedback", invoiced "pub-org_acme-X9-r1" "X9" "org_acme")
    device.Offline <- true
    device.Ui("applyFeedback", "")
    Assert.Equal(commits, github.State.History.Length)
    Assert.Contains("Nothing changed", announced device)
    Assert.False(String.IsNullOrEmpty(viewText "summaFeedback" device.Model))
