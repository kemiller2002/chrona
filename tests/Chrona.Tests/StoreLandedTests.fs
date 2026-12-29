/// Changes that reached GitHub although this browser could not store that
/// they did (its storage was full): opened again, they are known as stored,
/// and never undo what others did since. Review steps leave an entry's
/// revision as it is, so its revision alone does not tell.
[<Xunit.Collection("Store")>]
module Chrona.Tests.StoreLandedTests

open Xunit
open Arca
open Chrona.Domain
open Chrona.Engine.App.ModelPorts
open Chrona.Engine.App.Model
open Chrona.Engine.App.Update
open Chrona.Tests.StoreBrowserFixture
open Chrona.Tests.StoreDeviceFixture
open Chrona.Tests.StoreFixtures

let private openedIn (browser: Browser) (github: InMemoryStore) (person: Session) =
    let device = Device(github, RepositoryVisibility.Private, "production", person, configuration "production", browser)
    device.Open()
    device.Send(LocationMoved "#/periods/2026-10-05")
    device

let private opened github person = openedIn (Browser()) github person

let private at (minute: float) (device: Device) = device.Now <- start.AddMinutes minute

let private submit minute (device: Device) =
    at minute device
    device.Ui("submitPeriod", "")

let private reopen minute (device: Device) =
    at minute device
    device.Ui("reopenReason", "A mistake")
    device.Ui("reopenPeriod", "")

let private waiting (device: Device) = PeriodReview.awaitingApproval true device.Model.Reviews |> List.exactlyOne

let private approve minute (device: Device) =
    at minute device
    device.Ui("approveSubmission", (waiting device).SubmissionId, "")

let private giveBack minute (device: Device) =
    at minute device
    let id = (waiting device).SubmissionId
    device.Ui("reviewNote", id, "Which client?")
    device.Ui("rejectSubmission", id, "")

let private correct minute (device: Device) =
    at minute device
    let id = device.Model.Ledger.Activities |> Map.findKey (fun _ found -> found.Classification.Description = "Mine")
    amendFrom device id "Mine, corrected"
    device.Send(LocationMoved "#/periods/2026-10-05")

/// Approval required, and hubot, who may reopen approved time too, has
/// recorded a week.
let private prepared () =
    let github = InMemoryStore()
    let approver = opened github octocat
    approver.Ui("memberId", "1001")
    approver.Ui("memberName", "hubot")
    approver.Ui("memberAccess", "administrator")
    approver.Ui("admitMember", "")
    approver.Send(Ui("periodApprovalRequired", None, "", Some true))
    approver.Ui("savePeriodSettings", "")
    record approver "07:00" "07:30" "Setup"
    let person = opened github hubot
    record person "08:00" "08:30" "Mine"
    record person "09:00" "09:30" "Mine too"
    github

/// What GitHub holds of hubot's week: each entry's text, revision and review
/// state, and the review steps made.
let private held (github: InMemoryStore) =
    let model = (opened github hubot).Model

    (model.Ledger.Activities
     |> Map.toList
     |> List.map (fun (_, found) -> found.Classification.Description, found.Revision, found.Review)
     |> List.sort),
    (model.Reviews |> List.map (fun step -> step.SubmissionId, step.Kind) |> List.sort)

/// `mine` is made offline by the person (`who`), kept, and stored on GitHub
/// while this browser's storage is full; then `since` is done elsewhere.
/// Opened again with room, nothing is written, reported or left.
let private landsOnce (who: Session) (before: InMemoryStore -> unit) (mine: Device -> unit) (since: InMemoryStore -> unit) =
    let github, browser = prepared (), Browser()
    before github
    let device = openedIn browser github who
    device.Offline <- true
    mine device
    let made = (queued browser).Length
    Assert.NotEqual(0, made)
    let commits = github.State.History.Length
    device.Full <- true
    device.Offline <- false
    device.Wake()
    Assert.Equal(commits + made, github.State.History.Length)
    Assert.NotEmpty(queued browser)
    device.Close()

    since github
    let expected = held github
    let commits = github.State.History.Length
    let back = openedIn browser github who
    Assert.Empty(back.Model.Store.Conflicts |> List.map (fun case -> $"%A{case.Divergences}"))
    Assert.Equal(expected, held github)
    Assert.Equal(commits, github.State.History.Length)
    Assert.Empty(queued browser)
    Assert.Equal("All changes saved", headline back)

let private nothing (_: InMemoryStore) = ()
let private byApprover act minute github = opened github octocat |> act minute
let private byPerson act minute github = opened github hubot |> act minute

[<Theory>]
[<InlineData("approved")>]
[<InlineData("returned")>]
[<InlineData("nothing")>]
let ``a submission stored already is not made again over its decision`` (decision: string) =
    landsOnce hubot nothing (submit 1.0) (fun github ->
        match decision with
        | "approved" -> byApprover approve 2.0 github
        | "returned" -> byApprover giveBack 2.0 github
        | _ -> ())

[<Theory>]
[<InlineData(true)>]
[<InlineData(false)>]
let ``a week withdrawn, corrected and submitted again, stored already, keeps the decision made on it`` (approved: bool) =
    landsOnce
        hubot
        (byPerson submit 1.0)
        (fun device ->
            reopen 2.0 device
            correct 3.0 device
            submit 4.0 device)
        (byApprover (if approved then approve else giveBack) 5.0)

[<Theory>]
[<InlineData(false)>]
[<InlineData(true)>]
let ``a withdrawal stored already does not withdraw what was submitted since`` (approved: bool) =
    landsOnce hubot (byPerson submit 1.0) (reopen 2.0) (fun github ->
        byPerson submit 3.0 github
        if approved then byApprover approve 4.0 github)

[<Theory>]
[<InlineData(false)>]
[<InlineData(true)>]
let ``a reopening of approved time stored already does not reopen what was submitted since`` (approved: bool) =
    landsOnce
        hubot
        (fun github ->
            byPerson submit 1.0 github
            byApprover approve 2.0 github)
        (reopen 3.0)
        (fun github ->
            byPerson submit 4.0 github
            if approved then byApprover approve 5.0 github)

[<Theory>]
[<InlineData("nothing")>]
[<InlineData("reopened")>]
[<InlineData("submitted")>]
[<InlineData("corrected")>]
let ``an approval stored already is not made again, nor refused, whatever came of the time`` (since: string) =
    landsOnce octocat (byPerson submit 1.0) (approve 2.0) (fun github ->
        if since <> "nothing" then byPerson reopen 3.0 github
        if since = "corrected" then byPerson correct 4.0 github
        if since = "submitted" || since = "corrected" then byPerson submit 5.0 github)

[<Theory>]
[<InlineData("nothing")>]
[<InlineData("submitted")>]
[<InlineData("corrected")>]
[<InlineData("approved")>]
let ``a return stored already is not made again, nor refused, whatever came of the time`` (since: string) =
    landsOnce octocat (byPerson submit 1.0) (giveBack 2.0) (fun github ->
        if since = "corrected" then byPerson correct 3.0 github
        if since <> "nothing" then byPerson submit 4.0 github
        if since = "approved" then byApprover approve 5.0 github)
