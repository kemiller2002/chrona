/// Time already submitted stays held whatever the period length becomes,
/// nothing is submitted twice, and each submission can still be reopened.
[<Xunit.Collection("Store")>]
module Chrona.Tests.StorePeriodLockTests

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

let private opened (github: InMemoryStore) =
    let device = Device(github, RepositoryVisibility.Private, "production")
    device.Open()
    device

let private cadence (device: Device) (name: string) =
    device.Ui("periodCadence", name)
    device.Ui("savePeriodSettings", "")
    Assert.Empty device.Model.Store.Conflicts

let private goTo (device: Device) (period: string) = device.Send(LocationMoved $"#/periods/{period}")

let private idOf (device: Device) (description: string) =
    device.Model.Ledger.Activities |> Map.findKey (fun _ a -> a.Classification.Description = description)

let private codes (form: Form) (device: Device) =
    device.Model.Problems.TryFind form |> Option.defaultValue [] |> List.map code

let private rows (list: string) (device: Device) =
    match (Project.project device.Model |> Map.ofList)[list] with
    | Chrona.Engine.View.Items rows -> rows |> List.map Map.ofList
    | other -> failwith $"%A{other}"

let private spans (device: Device) =
    rows "periodSubmissions" device
    |> List.map (fun row -> match row["span"] with Chrona.Engine.View.Text text -> text | other -> failwith $"%A{other}")

/// Each entry is in one submission not reopened, at most.
let private onceEach (device: Device) =
    let live =
        device.Model.Reviews
        |> List.groupBy _.SubmissionId
        |> List.filter (fun (_, steps) -> steps |> List.forall (fun s -> s.Kind <> PeriodReview.Reopening && s.Kind <> PeriodReview.Rejection))
        |> List.collect (fun (_, steps) -> steps |> List.filter (fun s -> s.Kind = PeriodReview.Submission))

    let covered = live |> List.collect _.Covered |> List.map fst
    Assert.Equal<string list>(List.distinct covered, covered)

    for one in live do
        for other in live do
            if one <> other then
                Assert.True(one.Period.Finish < other.Period.Start || other.Period.Finish < one.Period.Start, $"%A{one.Period} and %A{other.Period} overlap")

/// Oct 1 and Oct 7 recorded; the week of Oct 5 to 11 submitted; periods are
/// monthly from then on.
let private weekThenMonth () =
    let github = InMemoryStore()
    let device = opened github
    record device "09:00" "10:00" "Submitted work"
    recordOn device "2026-10-01" "Before the week"
    device.Ui("submitPeriod", "")
    cadence device "monthly"
    github, opened github

[<Fact>]
let ``time in a submitted week is not added, edited, removed or attested once periods are monthly`` () =
    let github, device = weekThenMonth ()
    let id = idOf device "Submitted work"
    let history = github.State.History.Length

    device.Send(LocationMoved $"#/activity/{id}?on=2026-10-07")
    device.Ui("voidReason", "test")
    device.Ui("voidActivity", "")
    Assert.Equal<string list>([ "CHRONA.REVIEW.SUBMITTED_PERIOD" ], codes VoidForm device)
    amendFrom device id "Changed"
    Assert.Equal<string list>([ "CHRONA.REVIEW.SUBMITTED_PERIOD" ], codes AmendForm device)
    record device "11:00" "12:00" "Late"
    Assert.Equal<string list>([ "CHRONA.REVIEW.SUBMITTED_PERIOD" ], codes ManualForm device)
    device.Ui("attestStatement", "All of it")
    device.Ui("attestDay", "")
    Assert.Equal<string list>([ "CHRONA.REVIEW.SUBMITTED_PERIOD" ], codes AttestForm device)
    Assert.Equal(history, github.State.History.Length)

    // The rest of the month is open.
    recordOn device "2026-10-02" "Another day"
    Assert.Empty device.Model.Store.Conflicts
    Assert.Equal(history + 1, github.State.History.Length)

[<Fact>]
let ``the old submission is reopened from the new period's page, and only its days`` () =
    let github, device = weekThenMonth ()
    goTo device "2026-10-01"
    Assert.Equal<string list>([ "Oct 5 – Oct 11" ], spans device)
    Assert.True(viewFlag "periodHeld" device.Model)
    Assert.False(viewFlag "periodHeldWhole" device.Model)
    let submission = device.Model.Reviews.Head.SubmissionId

    device.Ui("reopenPeriod", submission, "")
    Assert.Equal<string list>([ "CHRONA.ENTRY.MISSING_FIELD" ], codes ReviewForm device)
    device.Ui("reopenReason", "A late entry")
    device.Ui("reopenPeriod", submission, "")
    Assert.Empty device.Model.Store.Conflicts
    Assert.Contains("Reopened", device.Model.Announcement)

    let reader = opened github
    Assert.Equal(Activity.Reopened, reader.Model.Ledger.Activities[idOf reader "Submitted work"].Review)
    record reader "11:00" "12:00" "Late"
    Assert.Empty(codes ManualForm reader)

    // Submitted again, the month is one submission.
    goTo reader "2026-10-01"
    reader.Ui("submitPeriod", "")
    Assert.Empty reader.Model.Store.Conflicts
    let after = opened github

    match PeriodReview.held after.Model.Reviews octocat.ActorId with
    | [ only ] ->
        Assert.Equal((DateOnly(2026, 10, 1), DateOnly(2026, 10, 31)), (only.Period.Start, only.Period.Finish))
        Assert.Equal(3, only.Covered.Length)
    | other -> failwith $"%A{other}"

[<Fact>]
let ``submitting the month submits only the days not submitted yet, and none of it twice`` () =
    let github, device = weekThenMonth ()
    device.Now <- DateTimeOffset(2026, 10, 30, 14, 0, 0, TimeSpan.FromHours -4.0)
    recordOn device "2026-10-20" "After the week"
    goTo device "2026-10-01"
    Assert.True(viewFlag "canSubmitPeriod" device.Model)
    device.Ui("submitPeriod", "")
    Assert.Empty(codes ReviewForm device)
    Assert.Empty device.Model.Store.Conflicts

    let reader = opened github
    onceEach reader
    Assert.All(reader.Model.Ledger.Activities |> Map.toList, fun (_, a) -> Assert.Equal(Activity.Submitted, a.Review))
    goTo reader "2026-10-01"
    Assert.Equal<string list>([ "Oct 1 – Oct 4"; "Oct 5 – Oct 11"; "Oct 12 – Oct 31" ], spans reader)
    Assert.False(viewFlag "canSubmitPeriod" reader.Model)
    // Its audit entries are stored, one for each submission.
    Assert.Equal(3, reader.Model.Ledger.Audit |> List.filter (fun e -> e.Command = "submit") |> List.length)

    // Weekly again: every week the month's submissions reach is still held.
    cadence reader "weekly"
    recordOn reader "2026-10-02" "Too late"
    Assert.Equal<string list>([ "CHRONA.REVIEW.SUBMITTED_PERIOD" ], codes ManualForm reader)

[<Fact>]
let ``a submitted week that reaches into the next month holds its days there, and reopens whole`` () =
    let github = InMemoryStore()
    let device = opened github
    record device "09:00" "10:00" "October work"
    recordOn device "2026-09-29" "September end"
    recordOn device "2026-10-02" "October start"
    goTo device "2026-09-28"
    device.Ui("submitPeriod", "")
    Assert.Empty device.Model.Store.Conflicts
    cadence device "monthly"

    let reader = opened github
    recordOn reader "2026-10-03" "In the old week"
    Assert.Equal<string list>([ "CHRONA.REVIEW.SUBMITTED_PERIOD" ], codes ManualForm reader)
    goTo reader "2026-10-01"
    Assert.Equal<string list>([ "Sep 28 – Oct 4" ], spans reader)
    reader.Ui("reopenReason", "Late")
    reader.Ui("reopenPeriod", reader.Model.Reviews.Head.SubmissionId, "")
    Assert.Empty(codes ReviewForm reader)

    // September's part is open again too, though the page is October's.
    let after = opened github
    goTo after "2026-09-01"
    Assert.All([ "September end"; "October start" ], fun name -> Assert.Equal(Activity.Reopened, after.Model.Ledger.Activities[idOf after name].Review))
    Assert.False(viewFlag "periodHeld" after.Model)

[<Fact>]
let ``an entry recorded offline into time another device submitted meanwhile is kept, not stored, and saved after reopening`` () =
    let github = InMemoryStore()
    let first = opened github
    record first "09:00" "10:00" "First"
    let laptop = opened github
    laptop.Offline <- true
    record laptop "11:00" "12:00" "Offline work"
    first.Ui("submitPeriod", "")
    cadence first "monthly"
    laptop.Offline <- false
    laptop.Wake()

    Assert.Equal<string list>([ "First" ], descriptions (opened github))
    let case = laptop.Model.Store.Conflicts |> List.exactlyOne
    Assert.Equal<string list>([ "CHRONA.REVIEW.SUBMITTED_PERIOD" ], case.Divergences |> List.map (Reconcile.diagnostic >> code))
    Assert.Contains("Oct 5 – Oct 11", rowText "conflicts" "detail" laptop.Model)

    goTo laptop "2026-10-01"
    laptop.Ui("reopenReason", "Offline work")
    laptop.Ui("reopenPeriod", laptop.Model.Reviews.Head.SubmissionId, "")
    laptop.Ui("retryChange", case.Id, "")
    Assert.Empty laptop.Model.Store.Conflicts
    Assert.Equal<string list>([ "First"; "Offline work" ], descriptions (opened github))

[<Fact>]
let ``an entry for a submitted period in a month this page has not read is not stored`` () =
    let github = InMemoryStore()
    let device = opened github
    record device "09:00" "10:00" "October"
    recordOn device "2026-07-07" "July"
    goTo device "2026-07-06"
    device.Ui("submitPeriod", "")
    cadence device "monthly"
    let other = opened github
    recordOn other "2026-07-08" "Too late"
    Assert.Single other.Model.Store.Conflicts |> ignore
    let reader = opened github
    goTo reader "2026-07-01"
    Assert.Equal<string list>([ "July"; "October" ], descriptions reader)

[<Fact>]
let ``the same days submitted on two devices at once are submitted once`` () =
    let github = InMemoryStore()
    let one = opened github
    record one "09:00" "10:00" "Work"
    cadence one "monthly"
    let two = opened github
    two.Offline <- true
    goTo two "2026-10-01"
    two.Now <- start.AddMinutes 5.0
    two.Ui("submitPeriod", "")
    cadence one "weekly"
    one.Send(LocationMoved "#/periods")
    one.Ui("submitPeriod", "")
    two.Offline <- false
    two.Wake()

    let reader = opened github
    Assert.Single reader.Model.Reviews |> ignore
    onceEach reader
    let case = two.Model.Store.Conflicts |> List.exactlyOne
    Assert.Contains("already submitted", rowText "conflicts" "detail" two.Model)
    two.Ui("keepStored", case.Id, "")
    Assert.Equal(Activity.Submitted, two.Model.Ledger.Activities[idOf two "Work"].Review)

[<Fact>]
let ``part of a month returned for correction is open and says why, while the rest stays submitted`` () =
    let github = InMemoryStore()
    let config = configuration "production"
    let owner = opened github
    owner.Ui("memberId", "1001")
    owner.Ui("memberName", "hubot")
    owner.Ui("memberAccess", "ownTime")
    owner.Ui("admitMember", "")
    owner.Send(Ui("periodApprovalRequired", None, "", Some true))
    owner.Ui("savePeriodSettings", "")
    record owner "07:00" "07:30" "Owner's own"

    let member' () =
        let device = Device(github, RepositoryVisibility.Private, "production", hubot, config)
        device.Open()
        device

    let teammate = member' ()
    record teammate "08:00" "08:30" "In the week"
    recordOn teammate "2026-10-01" "Before it"
    teammate.Ui("submitPeriod", "")
    cadence owner "monthly"
    let teammate = member' ()
    goTo teammate "2026-10-01"
    teammate.Ui("submitPeriod", "")
    Assert.Empty teammate.Model.Store.Conflicts

    let approver = opened github
    let waiting = PeriodReview.awaitingApproval true approver.Model.Reviews
    Assert.Equal(2, waiting.Length)
    let early = waiting |> List.find (fun s -> s.Period.Start = DateOnly(2026, 10, 1))
    let week = waiting |> List.find (fun s -> s <> early)
    approver.Ui("approveSubmission", week.SubmissionId, "")
    approver.Ui("reviewNote", early.SubmissionId, "Which client?")
    approver.Ui("rejectSubmission", early.SubmissionId, "")
    Assert.Empty approver.Model.Store.Conflicts

    let back = member' ()
    goTo back "2026-10-01"
    Assert.Equal<string list>([ "Oct 1 – Oct 4"; "Oct 5 – Oct 11" ], spans back)
    Assert.Contains("Which client?", rowText "periodSubmissions" "state" back.Model)
    amendFrom back (idOf back "Before it") "Before it, for Acme"
    Assert.Empty(codes AmendForm back)
    amendFrom back (idOf back "In the week") "Changed"
    Assert.Equal<string list>([ "CHRONA.REVIEW.SUBMITTED_PERIOD" ], codes AmendForm back)
    // An approved week needs whoever may reopen time.
    goTo back "2026-10-01"
    back.Ui("reopenReason", "Mine")
    back.Ui("reopenPeriod", week.SubmissionId, "")
    Assert.Equal<string list>([ "CHRONA.AUTH.UNAUTHORIZED_CAPABILITY" ], codes ReviewForm back)
    back.Ui("submitPeriod", "")
    Assert.Empty back.Model.Store.Conflicts
    onceEach (member' ())

[<Fact>]
let ``a held timer whose time is in a submitted week is refused, stays held, and is saved after the week is reopened`` () =
    let github, device = weekThenMonth ()
    device.Now <- start
    device.Ui("timerActivityType", activityType device.Model)
    device.Ui("timerProject", project device.Model)
    device.Ui("timerDescription", "Timed")
    device.Ui("startTimer", "")
    device.Now <- start.AddMinutes 20.0
    device.Ui("stopTimer", "")
    device.Ui("completePurpose", "Delivery")
    device.Ui("saveCompletion", "")
    Assert.Equal<string list>([ "CHRONA.REVIEW.SUBMITTED_PERIOD" ], codes CompletionForm device)
    Assert.Single(UpdateHeldTimers.heldTimers device.Model) |> ignore

    goTo device "2026-10-01"
    device.Ui("reopenReason", "The timer")
    device.Ui("reopenPeriod", device.Model.Reviews.Head.SubmissionId, "")
    device.Ui("saveCompletion", "")
    Assert.Empty(UpdateHeldTimers.heldTimers device.Model)
    Assert.Contains("Timed", descriptions (opened github))
