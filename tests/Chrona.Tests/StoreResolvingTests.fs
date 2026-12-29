/// What was not stored, resolved by the person (WI-0035: 21, 23, 26, 34), and
/// records edited outside Chrona reviewed before they are trusted again (41).
[<Xunit.Collection("Store")>]
module Chrona.Tests.StoreResolvingTests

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

// ---- Resolving what was not stored (WI-0035: 21, 23, 26, 34) ------------------------------

[<Fact>]
let ``a stale edit is redone on the current version only when the person saves it again`` () =
    let github, first, second = twoDevices ()
    let id = first.Model.Ledger.Activities |> Map.toList |> List.head |> fst
    amendFrom first id "From the first device"
    amendFrom second id "From the second device"
    let case = second.Model.Store.Conflicts.Head
    Assert.Equal("Redo yours on the current version", rowText "conflicts" "redoLabel" second.Model)

    // Redoing puts the person's version into the correction form of the
    // current record; nothing is written until they save it.
    let commits = github.State.History.Length
    second.Ui("redoChange", case.Id, id)
    second.Send(LocationMoved $"#/activity/{id}")
    Assert.Empty(second.Model.Store.Conflicts)
    Assert.Equal(commits, github.State.History.Length)
    let detail = second.Model.Detail.Value
    Assert.Equal("From the second device", detail.Amend.Description)
    Assert.Equal(second.Model.Ledger.Activities[id].Revision, detail.Revision)

    second.Ui("amendReason", "Redone after a conflict")
    second.Ui("saveAmend", "")
    Assert.Empty(second.Model.Store.Conflicts)
    Assert.Equal(None, second.Model.Store.Problem)

    let reader = Device(github, RepositoryVisibility.Private, "production")
    reader.Open()
    Assert.Equal("From the second device", reader.Model.Ledger.Activities[id].Classification.Description)

[<Fact>]
let ``keeping what is stored sets the person's change aside, knowingly, and writes nothing`` () =
    let github, first, second = twoDevices ()
    let id = first.Model.Ledger.Activities |> List.ofSeq |> List.head |> _.Key
    amendFrom first id "From the first device"
    amendFrom second id "From the second device"
    let commits = github.State.History.Length

    // Until the person decides, it is an obligation, and the day is not saved.
    Assert.Contains("was not saved", rowText "obligations" "title" second.Model)
    Assert.Equal("Not saved: changed elsewhere", (Project.project second.Model |> Map.ofList)["storeHeadline"] |> function Chrona.Engine.View.Value(Chrona.Engine.View.Text t) -> t | other -> failwith $"%A{other}")

    second.Ui("keepStored", second.Model.Store.Conflicts.Head.Id, "")
    Assert.Empty(second.Model.Store.Conflicts)
    Assert.Equal("Your change was set aside. What is stored stays.", second.Model.Announcement)
    Assert.Equal(commits, github.State.History.Length)
    Assert.Equal("From the first device", second.Model.Ledger.Activities[id].Classification.Description)

[<Fact>]
let ``new time that overlaps what was stored since goes back into the form, to be changed and saved`` () =
    let github, first, second = twoDevices ()
    record first "09:00" "10:00" "Pairing"
    record second "09:30" "10:30" "Overlap"
    let case = second.Model.Store.Conflicts.Head
    let mine = match case.Divergences with [ Reconcile.OverlapsStored(mine, _) ] -> mine | other -> failwith $"%A{other}"

    second.Ui("redoChange", case.Id, mine.ActivityId)
    let draft = second.Model.Manual
    Assert.Equal<string list>([ "2026-10-07"; "09:30"; "2026-10-07"; "10:30"; "Overlap" ], [ draft.StartDate; draft.StartTime; draft.EndDate; draft.EndTime; draft.Classification.Description ])

    second.Ui("manualStartTime", "10:00")
    second.Ui("manualEndTime", "11:00")
    second.Ui("saveManual", "")
    Assert.Empty(second.Model.Store.Conflicts)

    let reader = Device(github, RepositoryVisibility.Private, "production")
    reader.Open()
    Assert.Equal<string list>([ "Overlap"; "Pairing"; "Setup" ], descriptions reader)

[<Fact>]
let ``another application's commits to the shared repository never move Chrona's records under a change`` () =
    let github = InMemoryStore()
    let device = Device(github, RepositoryVisibility.Private, "production")
    device.Open()
    record device "08:00" "08:30" "Setup"
    let commits = github.State.History.Length

    // Another application commits elsewhere in the repository before each of
    // the next three commits (Arca 0.4.0's namespace token, ARCA-CON-005).
    device.Beaten 3
    record device "09:00" "10:00" "Pairing"
    record device "10:00" "10:30" "Review"
    Assert.Empty(device.Model.Store.Conflicts)
    Assert.Equal(None, device.Model.Store.Problem)
    Assert.Equal<string list>([ "Pairing"; "Review"; "Setup" ], descriptions device)
    // Each change was one commit, never tried again: two of Chrona's and
    // the other application's two that came before them.
    Assert.Equal(commits + 4, github.State.History.Length)

[<Fact>]
let ``a change refused only because the folder kept moving is tried again when the person asks`` () =
    let github = InMemoryStore()
    let device = Device(github, RepositoryVisibility.Private, "production")
    device.Open()
    record device "08:00" "08:30" "Setup"

    // Something commits inside Chrona's folder before each of the three
    // attempts.
    device.BeatenInside 3
    record device "09:00" "10:00" "Pairing"
    let case = device.Model.Store.Conflicts.Head
    Assert.Equal<Reconcile.Divergence list>([ Reconcile.KeptChanging ], case.Divergences)
    Assert.Equal("CHRONA.CONCURRENCY.KEPT_CHANGING", rowText "conflicts" "code" device.Model)
    Assert.Equal<string list>([ "Setup" ], descriptions device)

    device.Ui("retryChange", case.Id, "")
    Assert.Empty(device.Model.Store.Conflicts)
    Assert.Equal(None, device.Model.Store.Problem)
    Assert.Equal<string list>([ "Pairing"; "Setup" ], descriptions device)

    let reader = Device(github, RepositoryVisibility.Private, "production")
    reader.Open()
    Assert.Equal<string list>([ "Pairing"; "Setup" ], descriptions reader)

/// The person's stored time, as a reader opening the records finds it: the
/// day, the description and the minutes of each, in order.
let private storedTime (github: InMemoryStore) =
    let reader = Device(github, RepositoryVisibility.Private, "production")
    reader.Open()

    reader.Model.Ledger.Activities
    |> Map.toList
    |> List.map (fun (_, a) -> a.Occurrence.LocalDate.Day, a.Classification.Description, a.Minutes)
    |> List.sort

/// A timer from 22:00 to 00:30, one change of two entries, refused because
/// another device stored calls inside it meanwhile (day of October, from, to).
let private refusedNightTimer (calls: (int * string * string) list) =
    let github, first, second = twoDevices ()
    let local (day: int) (hour: int) (minute: int) = DateTimeOffset(2026, 10, day, hour, minute, 0, TimeSpan.FromHours -4.0)
    second.Now <- local 6 22 0
    second.Ui("timerActivityType", activityType second.Model)
    second.Ui("timerProject", project second.Model)
    second.Ui("timerDescription", "Night work")
    second.Ui("startTimer", "")
    second.Now <- local 7 0 30
    second.Ui("stopTimer", "")

    for day, from, until in calls do
        first.Ui("manualActivityType", activityType first.Model)
        first.Ui("manualProject", project first.Model)
        first.Ui("manualStartDate", $"2026-10-0{day}")
        first.Ui("manualEndDate", $"2026-10-0{day}")
        first.Ui("manualStartTime", from)
        first.Ui("manualEndTime", until)
        first.Ui("manualDescription", "Call")
        first.Ui("manualPurpose", "Delivery")
        first.Ui("manualReason", "From notes")
        first.Ui("saveManual", "")

    second.Ui("completePurpose", "Delivery")
    second.Ui("saveCompletion", "")
    Assert.Equal<int list>([ 120; 30 ], second.Model.Store.Conflicts.Head.Request.Activities |> List.map _.Minutes)
    second.Now <- start
    github, second

[<Fact>]
let ``changing one entry's time stores the change's other entries, once each`` () =
    let github, second = refusedNightTimer [ 7, "00:10", "00:20" ]
    let commits = github.State.History.Length

    // The part after midnight goes back into the form; the part before it
    // fits what is stored, so it is saved.
    second.Ui("redoChange", second.Model.Store.Conflicts.Head.Id, "")
    Assert.Equal<string list>([ "2026-10-07"; "00:00"; "00:30" ], [ second.Model.Manual.StartDate; second.Model.Manual.StartTime; second.Model.Manual.EndTime ])
    Assert.Empty(second.Model.Store.Conflicts)
    Assert.Equal<(int * string * int) list>([ 6, "Night work", 120; 7, "Call", 10; 7, "Setup", 30 ], storedTime github)

    second.Ui("manualStartTime", "00:20")
    second.Ui("manualReason", "From notes")
    second.Ui("saveManual", "")
    Assert.Equal<(int * string * int) list>([ 6, "Night work", 120; 7, "Call", 10; 7, "Night work", 10; 7, "Setup", 30 ], storedTime github)
    Assert.Equal(commits + 2, github.State.History.Length)

[<Fact>]
let ``changing one entry's time keeps the change's other entries for the person while they do not fit either`` () =
    let github, second = refusedNightTimer [ 6, "22:30", "22:40"; 7, "00:10", "00:20" ]
    second.Ui("redoChange", second.Model.Store.Conflicts.Head.Id, "")
    Assert.Equal("2026-10-06", second.Model.Manual.StartDate)

    // Decided again on what is stored: still an overlap, still the person's to decide.
    let rest = List.exactlyOne second.Model.Store.Conflicts
    Assert.Equal<int list>([ 30 ], rest.Request.Activities |> List.map _.Minutes)
    Assert.Equal("Change your entry's time", rowText "conflicts" "redoLabel" second.Model)
    Assert.Equal<(int * string * int) list>([ 6, "Call", 10; 7, "Call", 10; 7, "Setup", 30 ], storedTime github)

/// The page's own records: they must be those stored, whatever was refused.
let private showsWhatIsStored (github: InMemoryStore) (device: Device) =
    let shown =
        device.Model.Ledger.Activities
        |> Map.toList
        |> List.map (fun (_, a) -> a.Occurrence.LocalDate.Day, a.Classification.Description, a.Minutes)
        |> List.sort

    Assert.Equal<(int * string * int) list>(storedTime github, shown)

/// Pairing (09:00 to 10:00) tried again after another device stored a call
/// from 09:30 to 10:00, and refused again.
let private refusedRetry () =
    let github, first, second = twoDevices ()
    second.BeatenInside 3
    record second "09:00" "10:00" "Pairing"
    record first "09:30" "10:00" "Call"
    second.Ui("retryChange", second.Model.Store.Conflicts.Head.Id, "")
    Assert.Equal(1, second.Model.Store.Conflicts.Length)
    github, second

[<Fact>]
let ``a change tried again and refused again is not shown as recorded; its time can be changed and saved`` () =
    let github, second = refusedRetry ()
    showsWhatIsStored github second

    second.Ui("redoChange", second.Model.Store.Conflicts.Head.Id, "")
    second.Ui("manualEndTime", "09:30")
    second.Ui("saveManual", "")
    Assert.False(second.Model.Problems.ContainsKey ManualForm)
    Assert.Equal<(int * string * int) list>([ 7, "Call", 30; 7, "Pairing", 30; 7, "Setup", 30 ], storedTime github)
    showsWhatIsStored github second

    second.Ui("submitPeriod", "")
    Assert.Empty(second.Model.Store.Conflicts)
    let reader = Device(github, RepositoryVisibility.Private, "production")
    reader.Open()
    Assert.All(reader.Model.Ledger.Activities, fun entry -> Assert.Equal(Activity.Submitted, entry.Value.Review))

[<Fact>]
let ``a change tried again, refused again and set aside is gone, and the period can be submitted`` () =
    let github, second = refusedRetry ()
    second.Ui("keepStored", second.Model.Store.Conflicts.Head.Id, "")
    showsWhatIsStored github second
    second.Ui("submitPeriod", "")
    Assert.Empty(second.Model.Store.Conflicts)
    Assert.Equal<(int * string * int) list>([ 7, "Call", 30; 7, "Setup", 30 ], storedTime github)

[<Fact>]
let ``the entries left of a refused change, refused again, are not shown as recorded; each can be changed and saved`` () =
    let github, second = refusedNightTimer [ 6, "22:30", "22:40"; 7, "00:10", "00:20" ]
    second.Ui("redoChange", second.Model.Store.Conflicts.Head.Id, "")
    showsWhatIsStored github second
    second.Ui("manualEndDate", "2026-10-06")
    second.Ui("manualEndTime", "22:30")
    second.Ui("manualReason", "From notes")
    second.Ui("saveManual", "")
    Assert.False(second.Model.Problems.ContainsKey ManualForm)
    showsWhatIsStored github second

    second.Ui("redoChange", second.Model.Store.Conflicts.Head.Id, "")
    second.Ui("manualStartTime", "00:20")
    second.Ui("manualReason", "From notes")
    second.Ui("saveManual", "")
    Assert.False(second.Model.Problems.ContainsKey ManualForm)
    Assert.Equal<(int * string * int) list>([ 6, "Call", 10; 6, "Night work", 30; 7, "Call", 10; 7, "Night work", 10; 7, "Setup", 30 ], storedTime github)
    showsWhatIsStored github second

    second.Ui("submitPeriod", "")
    Assert.Empty(second.Model.Store.Conflicts)

[<Fact>]
let ``a change refused while the next one waits is not shown as recorded once both are decided`` () =
    let github, first, second = twoDevices ()
    record first "09:30" "10:00" "Call"

    second.Meanwhile(fun () ->
        record second "09:00" "10:00" "Pairing"
        record second "11:00" "11:30" "Review")

    Assert.Equal(1, second.Model.Store.Conflicts.Length)
    Assert.Equal<(int * string * int) list>([ 7, "Call", 30; 7, "Review", 30; 7, "Setup", 30 ], storedTime github)
    showsWhatIsStored github second

// ---- Reviewing records edited outside Chrona (WI-0035: 41) ----------------------------------

[<Fact>]
let ``a record edited outside Chrona is accepted by its person after the usual rules, and is trusted again`` () =
    let github, second, id, _, _ = editedOutside (described "Edited on github.com")
    Assert.Equal<string list>([ id ], second.Model.Store.Held |> List.map _.ActivityId)
    Assert.Contains("Edited on github.com", rowText "outsideEdits" "title" second.Model)
    Assert.Contains("changed outside Chrona", rowText "obligations" "title" second.Model)

    second.Ui("acceptOutsideEdit", id, "")
    Assert.Empty(second.Model.Store.Held)
    Assert.Empty(second.Model.Store.Integrity)
    Assert.Equal(None, second.Model.Store.Problem)
    Assert.Equal(3, second.Model.Ledger.Activities[id].Revision)

    // Its newest commit is Chrona's now: another device trusts it.
    let reader = Device(github, RepositoryVisibility.Private, "production")
    reader.Open()
    Assert.Empty(reader.Model.Store.Held)
    Assert.Empty(reader.Model.Store.Integrity)
    Assert.Equal("Edited on github.com", reader.Model.Ledger.Activities[id].Classification.Description)
    Assert.Equal(3, reader.Model.Ledger.Activities[id].Revision)

[<Fact>]
let ``an outside edit that claims a state only Chrona gives is never accepted, and stays held`` () =
    let github, second, id, _, _ =
        editedOutside (fun activity -> { described "Approved on github.com" activity with Review = Activity.Approved })

    let commits = github.State.History.Length
    second.Ui("acceptOutsideEdit", id, "")
    Assert.Equal<string list>([ "CHRONA.INTEGRITY.EXTERNAL_STATE_CLAIM" ], second.Model.Problems[OutsideEditForm] |> List.map code)
    Assert.Equal<string list>([ id ], second.Model.Store.Held |> List.map _.ActivityId)
    Assert.Equal(commits, github.State.History.Length)

[<Fact>]
let ``an outside edit changed again after it was reviewed is not accepted on the strength of the earlier review`` () =
    let github, second, id, original, write = editedOutside (described "First outside edit")
    write (described "Second outside edit" original)

    second.Ui("acceptOutsideEdit", id, "")

    match second.Model.Store.Conflicts with
    | [ { Divergences = [ Reconcile.ActivityChanged(mine, None) ] } ] -> Assert.Equal("First outside edit", mine.Classification.Description)
    | other -> failwith $"%A{other}"

    let reader = Device(github, RepositoryVisibility.Private, "production")
    reader.Open()
    Assert.Equal<string list>([ id ], reader.Model.Store.Held |> List.map _.ActivityId)
    Assert.Equal("Second outside edit", reader.Model.Store.Held.Head.Classification.Description)

[<Fact>]
let ``an outside edit in a period submitted since is accepted only once that is reopened`` () =
    let github, second, id, _, _ = editedOutside (described "Edited on github.com")
    record second "15:00" "15:05" "Other work"
    second.Ui("submitPeriod", "")
    let commits = github.State.History.Length
    second.Ui("acceptOutsideEdit", id, "")
    Assert.Equal<string list>([ "CHRONA.REVIEW.SUBMITTED_PERIOD" ], second.Model.Problems[OutsideEditForm] |> List.map code)
    Assert.Equal(commits, github.State.History.Length)

    second.Ui("reopenReason", "To accept it")
    second.Ui("reopenPeriod", "")
    second.Ui("acceptOutsideEdit", id, "")
    Assert.Empty(second.Model.Store.Held)

[<Fact>]
let ``an outside edit does not move time out of the submission that covers it`` () =
    // Edited on github.com after it was submitted: it is on another week's day now.
    let github, id =
        let github = InMemoryStore()
        let device = Device(github, RepositoryVisibility.Private, "production")
        device.Open()
        record device "09:00" "10:00" "Pairing"
        device.Ui("submitPeriod", "")
        let id, activity = device.Model.Ledger.Activities |> Map.toList |> List.head
        let start = activity.CreatedAt.AddDays -8.0
        let zone = Time.tryZone "America/New_York" |> Result.defaultWith (fun e -> failwith $"%A{e}")

        let moved =
            { activity with
                Timing = Activity.Interval(start.AddHours -3.0, start.AddHours -2.0)
                Occurrence = Time.occurrence zone (start.AddHours -3.0)
                Review = Activity.Unsubmitted
                Revision = 2 }

        let render (a: Activity.Activity) = ActivityRecord.path a |> Result.map RelativePath.render |> Result.defaultWith (fun e -> failwith $"%A{e}")
        let folder = (folderOf (configuration "production")).Location
        github.WriteExternally(folder, orgPath (render activity), None)
        github.WriteExternally(folder, orgPath (render moved), Some(ActivityRecord.encode moved |> Result.defaultWith (fun e -> failwith $"%A{e}")))
        github, id

    let device = Device(github, RepositoryVisibility.Private, "production")
    device.Open()
    device.Send(LocationMoved "#/day/2026-09-30")
    Assert.Equal<string list>([ id ], device.Model.Store.Held |> List.map _.ActivityId)
    device.Ui("acceptOutsideEdit", id, "")
    Assert.Equal<string list>([ "CHRONA.REVIEW.SUBMITTED_PERIOD" ], device.Model.Problems[OutsideEditForm] |> List.map code)
