/// An approval or return names a submission that is still waiting: one the
/// person withdrew, or made again, since the approver's page was read is not
/// decided, and records an older Chrona left that way can be put right.
[<Xunit.Collection("Store")>]
module Chrona.Tests.StoreApprovalTests

open System
open Xunit
open Arca
open Chrona.Domain
open Chrona.Domain.Diagnostics
open Chrona.Engine.App
open Chrona.Engine.App.ModelPorts
open Chrona.Engine.App.ModelForms
open Chrona.Engine.App.Model
open Chrona.Engine.App.Update
open Chrona.Application
open Chrona.Tests.StoreBrowserFixture
open Chrona.Tests.StoreDeviceFixture
open Chrona.Tests.StoreFixtures

let private opened (github: InMemoryStore) (person: Session) =
    let device = Device(github, RepositoryVisibility.Private, "production", person, configuration "production")
    device.Open()
    device.Send(LocationMoved "#/periods/2026-10-05")
    device

let private at (minute: float) (device: Device) = device.Now <- start.AddMinutes minute

/// The review state hubot's entries share, as GitHub holds them.
let private state (github: InMemoryStore) =
    (opened github hubot).Model.Ledger.Activities |> Map.toList |> List.map (fun (_, found) -> found.Review) |> List.distinct |> List.exactlyOne

let private codes (device: Device) = device.Model.Problems.TryFind ReviewForm |> Option.defaultValue [] |> List.map code

let private waiting (device: Device) = PeriodReview.awaitingApproval true device.Model.Reviews

let private rowsOf (list: string) (device: Device) =
    match (Project.project device.Model |> Map.ofList)[list] with
    | Chrona.Engine.View.Items rows -> rows |> List.map Map.ofList
    | other -> failwith $"%A{other}"

let private withdraw (minute: float) (device: Device) =
    at minute device
    device.Ui("reopenReason", "A mistake")
    device.Ui("reopenPeriod", "")
    Assert.Empty(codes device)

let private submit (minute: float) (device: Device) =
    at minute device
    device.Ui("submitPeriod", "")
    Assert.Empty(codes device)
    Assert.Empty device.Model.Store.Conflicts

/// Approves or returns the submission.
let private decide (approve: bool) (minute: float) (submissionId: string) (device: Device) =
    at minute device

    if approve then
        device.Ui("approveSubmission", submissionId, "")
    else
        device.Ui("reviewNote", submissionId, "Which client?")
        device.Ui("rejectSubmission", submissionId, "")

/// Approval required, hubot's week submitted, and the approver's page open on it.
let private submitted () =
    let github = InMemoryStore()
    let approver = opened github octocat
    approver.Ui("memberId", "1001")
    approver.Ui("memberName", "hubot")
    approver.Ui("memberAccess", "ownTime")
    approver.Ui("admitMember", "")
    approver.Send(Ui("periodApprovalRequired", None, "", Some true))
    approver.Ui("savePeriodSettings", "")
    record approver "07:00" "07:30" "Setup"
    let person = opened github hubot
    record person "08:00" "08:30" "Mine"
    record person "09:00" "09:30" "Mine too"
    submit 1.0 person
    let approver = opened github octocat
    github, person, approver, (waiting approver |> List.exactlyOne).SubmissionId

[<Theory>]
[<InlineData(true, true, true)>]
[<InlineData(true, true, false)>]
[<InlineData(true, false, true)>]
[<InlineData(true, false, false)>]
[<InlineData(false, true, true)>]
[<InlineData(false, true, false)>]
[<InlineData(false, false, true)>]
[<InlineData(false, false, false)>]
let ``a submission withdrawn since the approver's page was read is not decided on it`` (approve: bool, offline: bool, resubmitted: bool) =
    let github, person, approver, first = submitted ()

    if offline then
        approver.Offline <- true
        decide approve 4.0 first approver

    withdraw 2.0 person
    if resubmitted then submit 3.0 person

    if offline then
        approver.Offline <- false
        approver.Wake()
    else
        decide approve 4.0 first approver

    // Refused, in words for an approver, and nothing was stored.
    let case = approver.Model.Store.Conflicts |> List.exactlyOne
    Assert.True((match case.Divergences with [ Reconcile.SubmissionEnded _ ] -> true | _ -> false), $"%A{case.Divergences}")
    let text = rowText "conflicts" "detail" approver.Model
    Assert.StartsWith("hubot's time", text)
    Assert.Contains((if approve then "was not approved" else "was not returned"), text)
    Assert.Contains((if resubmitted then "submitted it again" else "until they submit it again"), text)
    Assert.DoesNotContain("reopened", text)

    let reader = opened github hubot
    Assert.Equal((if resubmitted then Activity.Submitted else Activity.Reopened), state github)
    Assert.DoesNotContain(reader.Model.Reviews, fun step -> step.Kind = PeriodReview.Approval || step.Kind = PeriodReview.Rejection)

    // The approver's page shows what waits now, and deciding that works.
    Assert.Equal((if resubmitted then 1 else 0), (rowsOf "approvals" approver).Length)

    if not resubmitted then submit 5.0 person

    let page = if resubmitted then approver else opened github octocat
    let current = waiting page |> List.exactlyOne
    Assert.NotEqual<string>(first, current.SubmissionId)
    page.Ui("keepStored", case.Id, "")
    decide approve 6.0 current.SubmissionId page
    Assert.Empty(codes page)
    Assert.Empty page.Model.Store.Conflicts

    match state github, approve with
    | Activity.Approved, true
    | Activity.Rejected _, false -> ()
    | other -> failwith $"%A{other}"

[<Theory>]
[<InlineData(true)>]
[<InlineData(false)>]
let ``a decision made offline is saved while the submission still waits`` (approve: bool) =
    let github, _, approver, first = submitted ()
    approver.Offline <- true
    decide approve 2.0 first approver
    approver.Offline <- false
    approver.Wake()
    Assert.Empty approver.Model.Store.Conflicts
    Assert.Equal((if approve then Activity.Approved else Activity.Rejected "Which client?"), state github)

/// What the approver is told, and nothing else diverging.
let private told (approver: Device) =
    match (approver.Model.Store.Conflicts |> List.exactlyOne).Divergences with
    | [ Reconcile.SubmissionEnded _ ] -> rowText "conflicts" "detail" approver.Model
    | other -> failwith $"%A{other}"

[<Theory>]
[<InlineData(true)>]
[<InlineData(false)>]
let ``time corrected before it was submitted again is not decided by the old page either`` (approve: bool) =
    let github, person, approver, first = submitted ()
    withdraw 2.0 person
    let entry = person.Model.Ledger.Activities |> Map.toList |> List.head |> fst
    person.Send(LocationMoved $"#/activity/{entry}")
    person.Ui("amendDescription", "Mine, corrected")
    person.Ui("amendReason", "Typo")
    person.Ui("saveAmend", "")
    person.Send(LocationMoved "#/periods/2026-10-05")
    submit 3.0 person
    decide approve 4.0 first approver
    Assert.Contains("submitted it again", told approver)
    Assert.Equal(Activity.Submitted, state github)

[<Fact>]
let ``a submission another page returned is not approved on an old one`` () =
    let github, _, approver, first = submitted ()
    decide false 2.0 first (opened github octocat)
    decide true 3.0 first approver
    let text = told approver
    Assert.Contains("already returned", text)
    Assert.DoesNotContain("withdrew", text)

[<Theory>]
[<InlineData(true, false)>]
[<InlineData(true, true)>]
[<InlineData(false, false)>]
[<InlineData(false, true)>]
let ``an approver who acts second on an approved week is told it was approved, in words for an approver`` (approve: bool, offline: bool) =
    let github, _, approver, first = submitted ()
    let other = opened github octocat

    if offline then
        approver.Offline <- true
        decide approve 3.0 first approver
        decide true 2.0 first other
        approver.Offline <- false
        approver.Wake()
    else
        decide true 2.0 first other
        decide approve 3.0 first approver

    let text = told approver
    Assert.StartsWith("hubot's time", text)
    Assert.Contains((if approve then "was already approved" else "was not returned: it was already approved"), text)
    Assert.Contains("octocat", text)
    Assert.DoesNotContain("you already submitted", text)
    Assert.False(viewFlag "hasConflictProblems" approver.Model)

    // Nothing to try again, only to set aside; what is stored stays.
    match rowsOf "conflicts" approver |> List.exactlyOne |> Map.find "noRetry" with
    | Chrona.Engine.View.Flag true -> ()
    | other -> failwith $"%A{other}"

    Assert.Equal(Activity.Approved, state github)
    let approvals = (opened github hubot).Model.Reviews |> List.filter (fun step -> step.Kind = PeriodReview.Approval)
    Assert.Single approvals |> ignore

[<Fact>]
let ``where approval was switched off since, the approver is told it no longer waits`` () =
    let github, _, approver, first = submitted ()
    let settings = opened github octocat
    settings.Send(Ui("periodApprovalRequired", None, "", Some false))
    settings.Ui("savePeriodSettings", "")
    decide true 3.0 first approver
    let text = told approver
    Assert.Contains("no longer waits for approval", text)
    Assert.DoesNotContain("withdrew", text)
    Assert.Equal(Activity.Submitted, state github)

/// As an older Chrona could leave it: the week withdrawn and submitted
/// again, and then the withdrawn submission decided. The steps made since
/// are out of sight for as long as that decision takes.
let private stuck (approve: bool) =
    let github, person, approver, first = submitted ()
    withdraw 2.0 person
    submit 3.0 person

    let since =
        person.Model.Reviews
        |> List.filter (fun step -> step.SubmissionId <> first || step.Kind <> PeriodReview.Submission)

    let found result = match result with Ok value -> value | Error error -> failwith $"%A{error}"

    let write (text: PeriodReview.PeriodReview -> string option) =
        for step in since do
            let path = ReviewRecord.path step |> found |> RelativePath.render
            github.WriteExternally((folderOf (configuration "production")).Location, orgPath path, text step)

    write (fun _ -> None)
    let approver = opened github octocat
    decide approve 4.0 first approver
    Assert.Empty(codes approver)
    Assert.Empty approver.Model.Store.Conflicts
    write (ReviewRecord.encode >> found >> Some)
    github

[<Theory>]
[<InlineData(true)>]
[<InlineData(false)>]
let ``a stuck submission says the person must withdraw it and submit again, and doing so frees it`` (approve: bool) =
    let github = stuck approve
    let approver = opened github octocat
    let current = waiting approver |> List.exactlyOne
    decide true 10.0 current.SubmissionId approver
    Assert.Equal<string list>([ "CHRONA.REVIEW.STALE_APPROVAL" ], codes approver |> List.distinct)
    let text = (rowsOf "reviewProblems" approver |> List.exactlyOne)["text"] |> string
    Assert.Contains("withdraw", text)
    Assert.Contains("submit it again", text)

    let person = opened github hubot
    withdraw 11.0 person
    submit 12.0 person
    let approver = opened github octocat
    decide true 13.0 (waiting approver |> List.exactlyOne).SubmissionId approver
    Assert.Empty(codes approver)
    Assert.Empty approver.Model.Store.Conflicts
    Assert.Equal(Activity.Approved, state github)
