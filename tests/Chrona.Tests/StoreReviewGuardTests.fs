/// Who may reopen what they submitted, whose step counts when devices'
/// clocks differ, and what a submission or reopening is checked against
/// before it is stored.
[<Xunit.Collection("Store")>]
module Chrona.Tests.StoreReviewGuardTests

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

let private config = configuration "production"

let private openedAs (person: Session) (browser: Browser) (github: InMemoryStore) =
    let device = Device(github, RepositoryVisibility.Private, "production", person, config, browser)
    device.Open()
    device

let private opened (github: InMemoryStore) = openedAs octocat (Browser()) github
let private teammate (github: InMemoryStore) = openedAs hubot (Browser()) github
let private goTo (device: Device) (period: string) = device.Send(LocationMoved $"#/periods/{period}")
let private at (minute: float) (device: Device) = device.Now <- start.AddMinutes minute

let private found result = match result with Ok value -> value | Error error -> failwith $"%A{error}"

let private codes (form: Form) (device: Device) =
    device.Model.Problems.TryFind form |> Option.defaultValue [] |> List.map code

let private said (device: Device) = device.Model.Problems.TryFind ReviewForm |> Option.defaultValue [] |> List.map (ProjectWords.describe device.Model) |> String.concat " "

let private diverged (device: Device) =
    device.Model.Store.Conflicts |> List.collect _.Divergences |> List.map (Reconcile.diagnostic >> code)

let private rows (list: string) (device: Device) =
    match (Project.project device.Model |> Map.ofList)[list] with
    | Chrona.Engine.View.Items rows -> rows |> List.map Map.ofList
    | other -> failwith $"%A{other}"

let private idOf (device: Device) (description: string) =
    device.Model.Ledger.Activities |> Map.findKey (fun _ a -> a.Classification.Description = description)

let private review (device: Device) (description: string) = device.Model.Ledger.Activities[idOf device description].Review

let private submit (device: Device) =
    goTo device "2026-10-05"
    device.Ui("submitPeriod", "")

let private reopen (device: Device) =
    goTo device "2026-10-05"
    device.Ui("reopenReason", "A late entry")
    device.Ui("reopenPeriod", "")

/// The administrator's organization, with hubot admitted to their own time.
let private withMember (approval: bool) =
    let github = InMemoryStore()
    let owner = opened github
    owner.Ui("memberId", "1001")
    owner.Ui("memberName", "hubot")
    owner.Ui("memberAccess", "ownTime")
    owner.Ui("admitMember", "")

    if approval then
        owner.Send(Ui("periodApprovalRequired", None, "", Some true))
        owner.Ui("savePeriodSettings", "")

    record owner "07:00" "07:30" "Owner's own"
    github

// ---- 1. Who may reopen ------------------------------------------------------------------

[<Fact>]
let ``someone with access to their own time only reopens what they submitted, where nobody approves it`` () =
    let github = withMember false
    let device = teammate github
    record device "08:00" "08:30" "Mine"
    submit device
    Assert.True(viewFlag "periodHeldWhole" device.Model)
    reopen device
    Assert.Empty(codes ReviewForm device)
    Assert.Empty device.Model.Store.Conflicts
    let reader = teammate github
    Assert.Equal(Activity.Reopened, review reader "Mine")
    record reader "09:00" "09:30" "Late"
    Assert.Empty(codes ManualForm reader)

[<Fact>]
let ``approved time still needs access to reopen time, and nothing tells the person to do what they cannot`` () =
    let github = withMember true
    let device = teammate github
    record device "08:00" "08:30" "Mine"
    submit device
    // Waiting for approval, it is still theirs to withdraw.
    reopen device
    Assert.Empty(codes ReviewForm device)
    at 5.0 device
    submit device

    let approver = opened github
    goTo approver "2026-10-05"
    let waiting = PeriodReview.awaitingApproval true approver.Model.Reviews |> List.exactlyOne
    at 10.0 approver
    approver.Ui("approveSubmission", waiting.SubmissionId, "")
    Assert.Empty approver.Model.Store.Conflicts

    let after = teammate github
    reopen after
    Assert.Equal<string list>([ "CHRONA.AUTH.UNAUTHORIZED_CAPABILITY" ], codes ReviewForm after)
    Assert.False(viewFlag "canReopenPeriod" after.Model)
    Assert.False(viewFlag "periodHeldWhole" after.Model)
    let state = viewText "periodReviewState" after.Model
    Assert.DoesNotContain("reopen it to change", state)
    Assert.Contains("Nobody else can reopen it for you yet", state)

    record after "09:00" "09:30" "Late"
    Assert.Equal<string list>([ "CHRONA.REVIEW.SUBMITTED_PERIOD" ], codes ManualForm after)
    let text = after.Model.Problems[ManualForm] |> List.map (ProjectWords.describe after.Model) |> String.concat " "
    Assert.DoesNotContain("Reopen that submission", text)
    Assert.Contains("Nobody else can reopen it for you yet", text)

    // Nor once the organization stops asking for approval.
    let owner = opened github
    owner.Send(Ui("periodApprovalRequired", None, "", Some false))
    owner.Ui("savePeriodSettings", "")
    let after = teammate github
    reopen after
    Assert.Equal<string list>([ "CHRONA.AUTH.UNAUTHORIZED_CAPABILITY" ], codes ReviewForm after)

[<Fact>]
let ``time recorded offline into an approved week is kept, and says who can reopen it`` () =
    let github = withMember true
    let device = teammate github
    record device "08:00" "08:30" "Mine"
    let laptop = teammate github
    laptop.Offline <- true
    record laptop "09:00" "09:30" "Offline work"
    submit device
    let approver = opened github
    approver.Ui("approveSubmission", (PeriodReview.awaitingApproval true approver.Model.Reviews |> List.exactlyOne).SubmissionId, "")
    laptop.Offline <- false
    laptop.Wake()
    Assert.Equal<string list>([ "CHRONA.REVIEW.SUBMITTED_PERIOD" ], diverged laptop)
    let text = rowText "conflicts" "detail" laptop.Model
    Assert.DoesNotContain("Reopen that submission", text)
    Assert.Contains("Nobody else can reopen it for you yet", text)

[<Fact>]
let ``a withdrawal made while the approver approved does not reopen approved time`` () =
    let github = withMember true
    let device = teammate github
    record device "08:00" "08:30" "Mine"
    submit device
    device.Offline <- true
    at 5.0 device
    reopen device
    let approver = opened github
    at 6.0 approver
    approver.Ui("approveSubmission", (PeriodReview.awaitingApproval true approver.Model.Reviews |> List.exactlyOne).SubmissionId, "")
    device.Offline <- false
    device.Wake()
    Assert.Equal<string list>([ "CHRONA.AUTH.UNAUTHORIZED_CAPABILITY" ], diverged device)
    Assert.Contains("approved", rowText "conflicts" "detail" device.Model)
    Assert.Equal(Activity.Approved, review (teammate github) "Mine")

// ---- 2. Steps belong to a submission, whatever the clocks say -----------------------------

[<Fact>]
let ``a submission made offline before another was reopened is still waiting for approval`` () =
    let github = withMember true
    let first = teammate github
    record first "08:00" "08:30" "Mine"
    let laptop = teammate github
    laptop.Offline <- true
    at 1.0 laptop
    submit laptop
    at 5.0 first
    submit first
    at 10.0 first
    reopen first
    laptop.Offline <- false
    laptop.Wake()
    Assert.Empty laptop.Model.Store.Conflicts

    let reader = teammate github
    goTo reader "2026-10-05"
    Assert.Contains("waiting for approval", viewText "periodReviewState" reader.Model)
    let approver = opened github
    goTo approver "2026-10-05"
    Assert.Single(rows "approvals" approver) |> ignore

[<Fact>]
let ``a week submitted on a device whose clock is ahead is open once reopened`` () =
    let github = InMemoryStore()
    let ahead = opened github
    record ahead "09:00" "10:00" "Work"
    at 120.0 ahead
    submit ahead
    let device = opened github
    at 5.0 device
    reopen device
    Assert.Empty device.Model.Store.Conflicts
    let reader = opened github
    goTo reader "2026-10-05"
    Assert.False(viewFlag "periodHeld" reader.Model)
    record reader "11:00" "12:00" "Late"
    Assert.Empty(codes ManualForm reader)

// ---- 3. A refused change does not come in with a review step -------------------------------

[<Fact>]
let ``time refused because its week was submitted elsewhere is not stored by a later reopening`` () =
    let github = InMemoryStore()
    let first = opened github
    record first "09:00" "10:00" "First"
    let laptop = opened github
    laptop.Offline <- true
    record laptop "11:00" "12:00" "Offline work"
    at 1.0 laptop
    submit laptop
    at 2.0 laptop
    reopen laptop
    at 3.0 first
    submit first
    laptop.Offline <- false
    laptop.Wake()

    let reader = opened github
    Assert.Equal<string list>([ "First" ], descriptions reader)
    Assert.Equal(Activity.Submitted, review reader "First")
    Assert.Single reader.Model.Reviews |> ignore
    // All three are kept for the person, each saying why.
    Assert.Equal(3, laptop.Model.Store.Conflicts.Length)
    let details = rows "conflicts" laptop |> List.map (fun row -> string row["detail"])
    Assert.Contains(details, fun text -> text.Contains "no longer submitted")

[<Fact>]
let ``a submission already reopened elsewhere is not reopened again`` () =
    let github = InMemoryStore()
    let one = opened github
    record one "09:00" "10:00" "Work"
    submit one
    let two = opened github
    two.Offline <- true
    at 5.0 two
    reopen two
    at 6.0 one
    reopen one
    at 7.0 one
    submit one
    two.Offline <- false
    two.Wake()
    Assert.Single two.Model.Store.Conflicts |> ignore
    let reader = opened github
    Assert.Equal(Activity.Submitted, review reader "Work")
    Assert.Equal(3, reader.Model.Reviews.Length)

// ---- 4. Nothing on the days submitted is left out ------------------------------------------

[<Fact>]
let ``a submission that misses an entry stored since is refused, and made again with it`` () =
    let github = InMemoryStore()
    let first = opened github
    record first "09:00" "10:00" "First"
    let other = opened github
    record other "11:00" "12:00" "From the other device"
    submit first

    Assert.Equal<string list>([ "CHRONA.REVIEW.TIME_LEFT_OUT" ], diverged first)
    let text = rowText "conflicts" "detail" first.Model
    Assert.Contains("From the other device", text)
    Assert.Contains("submit it again", text)
    Assert.Empty (opened github).Model.Reviews

    // The page shows it now; submitting again covers both.
    Assert.Equal<string list>([ "First"; "From the other device" ], descriptions first)
    first.Ui("keepStored", first.Model.Store.Conflicts.Head.Id, "")
    at 5.0 first
    submit first
    Assert.Empty first.Model.Store.Conflicts
    Assert.Equal(2, (opened github).Model.Reviews.Head.Covered.Length)

/// As the version before this could leave it: a week submitted without an
/// entry already stored on its days.
let private leftOut () =
    let github = InMemoryStore()
    let device = opened github
    record device "09:00" "10:00" "First"
    submit device
    let submission = device.Model.Reviews.Head
    let write (text: string option) =
        let folder = folderOf config
        github.WriteExternally(folder.Location, orgPath (ReviewRecord.path submission |> found |> RelativePath.render), text)

    write None
    record (opened github) "11:00" "12:00" "Left out"
    write (Some(ReviewRecord.encode submission |> found))
    github

[<Fact>]
let ``time an older Chrona left out of a submission is shown, and reopening makes it submittable`` () =
    let github = leftOut ()
    let device = opened github
    goTo device "2026-10-05"
    Assert.True(viewFlag "hasUncoveredTime" device.Model)
    Assert.Contains(rows "uncoveredTime" device, fun row -> (string row["title"]).Contains "Left out")
    Assert.Contains("not part of", viewText "periodReviewState" device.Model)
    at 40.0 device
    reopen device
    Assert.Empty device.Model.Store.Conflicts
    at 41.0 device
    submit device
    Assert.Empty device.Model.Store.Conflicts
    let reader = opened github
    goTo reader "2026-10-05"
    Assert.False(viewFlag "hasUncoveredTime" reader.Model)
    Assert.Equal(Activity.Submitted, review reader "Left out")
    Assert.Equal(120, reader.Model.Ledger.Activities |> Map.toList |> List.sumBy (fun (_, a) -> a.Minutes))

// ---- 5 and 6. Months not read ---------------------------------------------------------------

/// Work on both sides of a month's end, submitted or not; a page that could
/// read October only.
let private acrossMonths (submitted: bool) =
    let github = InMemoryStore()
    let device = opened github
    record device "09:00" "10:00" "October"
    recordOn device "2026-07-30" "July end"
    recordOn device "2026-08-01" "August start"

    if submitted then
        goTo device "2026-07-27"
        device.Ui("submitPeriod", "")

    let page = opened github
    // August is read; July cannot be.
    page.Send(LocationMoved "#/month/2026-08")
    page.Offline <- true
    goTo page "2026-07-27"
    github, page

[<Fact>]
let ``a period is not submitted while a month of it is unread, and the page says so and shows no totals`` () =
    let github, page = acrossMonths false
    let commits = github.State.History.Length
    Assert.DoesNotContain("0m", viewText "periodPageExact" page.Model)
    Assert.NotEqual<string>("1h", viewText "periodPageExact" page.Model)
    Assert.DoesNotContain("Nothing", viewText "periodPageSubmission" page.Model)
    page.Ui("submitPeriod", "")
    Assert.Empty page.Model.Reviews
    Assert.Empty page.Model.Store.Pending
    Assert.Equal<string list>([ "CHRONA.REVIEW.PERIOD_NOT_READ" ], codes ReviewForm page)
    Assert.Contains("has not been read yet", said page)
    Assert.True(viewFlag "hasReviewProblems" page.Model)

    // Once read, the message goes and the whole period is submitted.
    page.Offline <- false
    goTo page "2026-10-05"
    goTo page "2026-07-27"
    Assert.Empty(codes ReviewForm page)
    Assert.Equal("2h", viewText "periodPageExact" page.Model)
    page.Ui("submitPeriod", "")
    Assert.Equal(commits + 1, github.State.History.Length)
    Assert.Equal(2, page.Model.Reviews.Head.Covered.Length)

[<Fact>]
let ``a submission is not reopened while a month of it is unread`` () =
    let github, page = acrossMonths true
    page.Ui("reopenReason", "Late")
    page.Ui("reopenPeriod", "")
    Assert.Equal<string list>([ "CHRONA.REVIEW.PERIOD_NOT_READ" ], codes ReviewForm page)
    Assert.Empty page.Model.Store.Pending
    page.Offline <- false
    goTo page "2026-10-05"
    goTo page "2026-07-27"
    page.Ui("reopenReason", "Late")
    page.Ui("reopenPeriod", "")
    let reader = opened github
    goTo reader "2026-07-27"
    Assert.All([ "July end"; "August start" ], fun name -> Assert.Equal(Activity.Reopened, review reader name))

[<Fact>]
let ``a submission kept from an earlier page is decided with its whole period read`` () =
    let github, browser = InMemoryStore(), Browser()
    let device = openedAs octocat browser github
    record device "09:00" "10:00" "October"
    recordOn device "2026-07-30" "July end"
    goTo device "2026-07-27"
    device.Offline <- true
    device.Ui("submitPeriod", "")
    Assert.Single device.Model.Store.Pending |> ignore
    device.Close()

    // Another device records in August, a month the submission's own time does not reach.
    let other = opened github
    recordOn other "2026-08-01" "August start"
    let later = openedAs octocat browser github
    Assert.Equal<string list>([ "CHRONA.REVIEW.TIME_LEFT_OUT" ], diverged later)
    later.Close()

    // Refused, it is told again after a reload, for the same reason.
    let again = openedAs octocat browser github
    Assert.Equal<string list>([ "CHRONA.REVIEW.TIME_LEFT_OUT" ], diverged again)
    let reader = opened github
    goTo reader "2026-07-27"
    Assert.Empty reader.Model.Reviews

[<Fact>]
let ``a reopening kept from an earlier page is stored with its months read, even one that changes no entry`` () =
    let github, browser = InMemoryStore(), Browser()
    let device = openedAs octocat browser github
    record device "09:00" "10:00" "October"
    recordOn device "2026-07-07" "July"
    goTo device "2026-07-06"
    device.Ui("submitPeriod", "")
    device.Ui("reopenReason", "Late")
    device.Ui("reopenPeriod", "")
    device.Close()

    // An older Chrona stored that week submitted twice, and one was reopened.
    let twice = { device.Model.Reviews.Head with SubmissionId = "SUB-old"; At = start.AddMinutes 1.0 }
    github.WriteExternally((folderOf config).Location, orgPath (ReviewRecord.path twice |> found |> RelativePath.render), Some(ReviewRecord.encode twice |> found))
    let device = openedAs octocat browser github
    goTo device "2026-07-06"
    device.Offline <- true
    at 5.0 device
    device.Ui("reopenReason", "Late")
    device.Ui("reopenPeriod", "")
    Assert.Empty (Assert.Single device.Model.Store.Pending).Activities
    device.Close()

    record (opened github) "11:00" "12:00" "Elsewhere"
    let later = openedAs octocat browser github
    Assert.Empty later.Model.Store.Conflicts
    let reader = opened github
    goTo reader "2026-07-06"
    Assert.False(viewFlag "periodHeld" reader.Model)
    Assert.Equal(4, reader.Model.Reviews.Length)
