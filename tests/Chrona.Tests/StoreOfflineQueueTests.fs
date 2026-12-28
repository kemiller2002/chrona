/// Offline: the queue of unsent changes in this browser, sent in order on
/// reconnect, reconciled when an answer was lost (WI-0033: 21, 23, 31, 33,
/// 34).
[<Xunit.Collection("Store")>]
module Chrona.Tests.StoreOfflineQueueTests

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

// ---- Offline: the queue of unsent changes (WI-0033: 21, 23, 31, 33, 34) ---------------------

[<Fact>]
let ``scenario 33: time recorded offline waits in this browser, is shown as unsent, and is sent in order on reconnect`` () =
    let github = InMemoryStore()
    let browser = Browser()
    let device = Device(github, RepositoryVisibility.Private, "production", browser)
    device.Open()
    record device "08:00" "08:30" "Setup"
    let commits = github.State.History.Length
    Assert.Empty(queued browser)

    device.Offline <- true
    record device "09:00" "10:00" "Pairing"
    record device "11:00" "12:00" "Review"

    // Nothing reached GitHub; both wait in this browser, and the page says so.
    Assert.Equal(commits, github.State.History.Length)
    Assert.Equal(2, (queued browser).Length)
    Assert.Equal(2, device.Model.Store.Pending.Length)
    Assert.True(device.Model.Store.Sync.Offline)
    Assert.Equal("Offline: 2 changes wait to be sent", headline device)
    Assert.Contains("not reached GitHub", rowText "obligations" "title" device.Model)
    Assert.Equal<string list>([ "Pairing"; "Review"; "Setup" ], descriptions device)

    // Back online, the back-off ends: both are sent, in order, one commit each.
    device.Offline <- false
    device.Wake()
    Assert.Equal(commits + 2, github.State.History.Length)
    Assert.Empty(queued browser)
    Assert.Empty(device.Model.Store.Pending)
    Assert.False(device.Model.Store.Sync.Offline)
    Assert.Equal("All changes saved", headline device)

    let reader = Device(github, RepositoryVisibility.Private, "production")
    reader.Open()
    Assert.Equal<string list>([ "Pairing"; "Review"; "Setup" ], descriptions reader)

[<Fact>]
let ``unsent changes survive closing the page, and are sent when the records next open`` () =
    let github = InMemoryStore()
    let browser = Browser()
    let device = Device(github, RepositoryVisibility.Private, "production", browser)
    device.Open()
    record device "08:00" "08:30" "Setup"
    device.Offline <- true
    record device "09:00" "10:00" "Pairing"
    let commits = github.State.History.Length

    // The page closes while offline; later it opens again, online.
    device.Close()
    let reopened = Device(github, RepositoryVisibility.Private, "production", browser)
    reopened.Open()
    Assert.Equal(commits + 1, github.State.History.Length)
    Assert.Empty(queued browser)
    Assert.Empty(reopened.Model.Store.Pending)
    Assert.Equal<string list>([ "Pairing"; "Setup" ], descriptions reopened)

[<Fact>]
let ``a change whose answer was lost with the connection is reconciled before anything is sent again`` () =
    let github = InMemoryStore()
    let browser = Browser()
    let device = Device(github, RepositoryVisibility.Private, "production", browser)
    device.Open()
    record device "08:00" "08:30" "Setup"
    let commits = github.State.History.Length

    // It lands, but the answer is lost and GitHub is then out of reach.
    device.DisconnectDuringNextCommit()
    record device "09:00" "10:00" "Pairing"
    Assert.Equal(commits + 1, github.State.History.Length)

    match device.Model.Store.Problem with
    | Some(OutcomeUnknown _) -> ()
    | other -> failwith $"%A{other}"

    // Reopened online, it is found to have landed: it is not sent again.
    device.Close()
    let reopened = Device(github, RepositoryVisibility.Private, "production", browser)
    reopened.Open()
    Assert.Equal(commits + 1, github.State.History.Length)
    Assert.Empty(queued browser)
    Assert.Equal<string list>([ "Pairing"; "Setup" ], descriptions reopened)

[<Fact>]
let ``an edit queued offline that another device changed first becomes a conflict on reconnect, neither side dropped`` () =
    let github = InMemoryStore()
    let browser = Browser()
    let laptop = Device(github, RepositoryVisibility.Private, "production", browser)
    laptop.Open()
    record laptop "09:00" "10:00" "Pairing"
    let id = laptop.Model.Ledger.Activities |> Map.toList |> List.head |> fst
    let phone = Device(github, RepositoryVisibility.Private, "production")
    phone.Open()

    laptop.Offline <- true
    amendFrom laptop id "From the laptop, offline"
    amendFrom phone id "From the phone"
    laptop.Offline <- false
    laptop.Wake()

    match laptop.Model.Store.Conflicts with
    | [ { Divergences = [ Reconcile.ActivityChanged(mine, Some stored) ] } ] ->
        Assert.Equal("From the laptop, offline", mine.Classification.Description)
        Assert.Equal("From the phone", stored.Classification.Description)
    | other -> failwith $"%A{other}"

    Assert.Empty(queued browser)
    Assert.Equal("From the phone", laptop.Model.Ledger.Activities[id].Classification.Description)

[<Fact>]
let ``another account's unsent changes in this browser are never sent with this account's credential`` () =
    let github = InMemoryStore()
    let browser = Browser()
    let config = configuration "production"
    let owner = Device(github, RepositoryVisibility.Private, "production", browser)
    owner.Open()
    owner.Ui("memberId", "1001")
    owner.Ui("memberName", "hubot")
    owner.Ui("memberAccess", "ownTime")
    owner.Ui("admitMember", "")
    owner.Offline <- true
    record owner "09:00" "10:00" "Pairing"
    let commits = github.State.History.Length

    // Someone else signs in on this browser: octocat's change stays unsent.
    owner.Close()
    let other = Device(github, RepositoryVisibility.Private, "production", hubot, config, browser)
    other.Open()
    Assert.True(canWork other.Model)
    Assert.Equal(commits, github.State.History.Length)
    Assert.Equal(3, (queued browser).Length)
    Assert.False(other.Model.Store.Sync.KeptInBrowser)
    Assert.Contains("Another account", other.Model.Store.Sync.Note.Value)
    Assert.True(other.Model.Ledger.Activities.IsEmpty)

    // When octocat opens the records again, it is sent.
    other.Close()
    let back = Device(github, RepositoryVisibility.Private, "production", browser)
    back.Open()
    Assert.Equal(commits + 3, github.State.History.Length)
    Assert.Empty(queued browser)

[<Fact>]
let ``without browser storage, changes are still sent, and the page says they would not survive closing it`` () =
    let github = InMemoryStore()
    let browser = Browser(Refusing = Some "unavailable", IndexedDb = false)
    let device = Device(github, RepositoryVisibility.Private, "production", browser)
    device.Open()
    Assert.False(device.Model.Store.Sync.KeptInBrowser)
    record device "08:00" "08:30" "Setup"
    Assert.Equal(None, device.Model.Store.Problem)
    Assert.Empty(device.Model.Store.Pending)

    device.Offline <- true
    record device "09:00" "10:00" "Pairing"
    Assert.Contains("Keep this page open", (Project.project device.Model |> Map.ofList)["storeDetail"] |> function Chrona.Engine.View.Value(Chrona.Engine.View.Text t) -> t | other -> failwith $"%A{other}")

    device.Offline <- false
    device.Wake()
    Assert.Empty(device.Model.Store.Pending)

[<Fact>]
let ``time for a month not read yet cannot be checked offline, so it is refused, not queued unchecked`` () =
    let github = InMemoryStore()
    let browser = Browser()
    let device = Device(github, RepositoryVisibility.Private, "production", browser)
    device.Open()
    record device "08:00" "08:30" "Setup"
    device.Offline <- true

    device.Ui("manualActivityType", activityType device.Model)
    device.Ui("manualProject", project device.Model)
    device.Ui("manualStartDate", "2026-08-03")
    device.Ui("manualEndDate", "2026-08-03")
    device.Ui("manualStartTime", "09:00")
    device.Ui("manualEndTime", "10:00")
    device.Ui("manualDescription", "August")
    device.Ui("manualPurpose", "Delivery")
    device.Ui("manualReason", "From notes")
    device.Ui("saveManual", "")

    // Kept for the person, who may try it again; never sent by itself.
    match device.Model.Store.Conflicts with
    | [ { Divergences = [ Reconcile.StoreRefused reason ] } ] -> Assert.Contains("have not been read yet", reason)
    | other -> failwith $"%A{other}"

    Assert.DoesNotContain("August", descriptions device)
    Assert.Empty(queued browser)
    device.Offline <- false
    device.Wake()
    Assert.DoesNotContain("August", descriptions (reopenedElsewhere github))
    device.Ui("retryChange", device.Model.Store.Conflicts.Head.Id, "")
    Assert.Contains("August", descriptions device)
    Assert.Empty device.Model.Store.Conflicts

// ---- What was refused is kept until the person decides (23, 34) -----------------------------

/// A laptop whose three offline hours another device's call overlaps, back
/// online: the change was refused, and the person has not decided yet.
let private refusedOffline () =
    let github = InMemoryStore()
    let browser = Browser()
    let laptop = Device(github, RepositoryVisibility.Private, "production", browser)
    laptop.Open()
    record laptop "07:00" "07:30" "Setup"
    let phone = Device(github, RepositoryVisibility.Private, "production")
    phone.Open()
    laptop.Offline <- true
    record laptop "09:00" "12:00" "Three hours"
    record phone "11:50" "12:10" "Call"
    laptop.Offline <- false
    laptop.Wake()
    Assert.Equal(1, laptop.Model.Store.Conflicts.Length)
    github, browser, laptop, phone

let private reopenedIn (github: InMemoryStore) (browser: Browser) (page: Device) =
    page.Close()
    let next = Device(github, RepositoryVisibility.Private, "production", browser)
    next.Open()
    next

/// The descriptions of the changes that wait for the person's decision.
let private refusals (device: Device) =
    device.Model.Store.Conflicts |> List.collect (_.Request.Activities >> List.map _.Classification.Description)

[<Fact>]
let ``a refused change survives a reload, blocks nothing after it, and is never sent by itself`` () =
    let github, browser, laptop, _ = refusedOffline ()
    let commits = github.State.History.Length

    let reopened = reopenedIn github browser laptop
    Assert.Equal<string list>([ "Three hours" ], refusals reopened)
    Assert.Equal("Not saved: changed elsewhere", headline reopened)
    Assert.Equal("Change your entry's time", rowText "conflicts" "redoLabel" reopened.Model)
    Assert.Equal<string list>([ "Call"; "Setup" ], descriptions reopened)
    Assert.Empty(reopened.Model.Store.Pending)
    Assert.Equal(commits, github.State.History.Length)

    // Later changes are sent past it, and it is still there.
    record reopened "13:00" "13:30" "Later"
    Assert.Empty(reopened.Model.Store.Pending)
    Assert.Equal(commits + 1, github.State.History.Length)
    let again = reopenedIn github browser reopened
    Assert.Equal<string list>([ "Three hours" ], refusals again)
    Assert.Equal<string list>([ "Call"; "Later"; "Setup" ], descriptions again)

[<Fact>]
let ``a refused change is forgotten once the person decides it, and only that one`` () =
    let github, browser, laptop, phone = refusedOffline ()
    laptop.Offline <- true
    record laptop "14:00" "15:00" "Fourth hour"
    record phone "14:30" "14:40" "Second call"
    laptop.Offline <- false
    laptop.Wake()
    Assert.Equal<string list>([ "Three hours"; "Fourth hour" ], refusals laptop)

    // One set aside: the other still waits after a reload.
    laptop.Ui("keepStored", laptop.Model.Store.Conflicts.Head.Id, "")
    let reopened = reopenedIn github browser laptop
    Assert.Equal<string list>([ "Fourth hour" ], refusals reopened)

    // The other redone at a time that is free: stored once, and gone.
    reopened.Ui("redoChange", reopened.Model.Store.Conflicts.Head.Id, "")
    reopened.Ui("manualStartTime", "14:40")
    reopened.Ui("saveManual", "")
    let last = reopenedIn github browser reopened
    Assert.Empty(last.Model.Store.Conflicts)
    Assert.Equal("All changes saved", headline last)
    Assert.Equal<string list>([ "Call"; "Fourth hour"; "Second call"; "Setup" ], descriptions last)

[<Fact>]
let ``a refused change set aside while another's outcome is unknown stays decided after a reload`` () =
    let github, browser, laptop, phone = refusedOffline ()
    record phone "15:00" "16:00" "Second call"
    record laptop "15:30" "16:30" "Fourth hour"
    laptop.DisconnectDuringNextCommit()
    record laptop "13:00" "13:30" "Sent"
    laptop.Ui("keepStored", laptop.Model.Store.Conflicts.Head.Id, "")

    let reopened = reopenedIn github browser laptop
    Assert.Equal<string list>([ "Fourth hour" ], refusals reopened)
    Assert.Equal<string list>([ "Call"; "Second call"; "Sent"; "Setup" ], descriptions reopened)

[<Fact>]
let ``the entries left of a refused change survive a reload too`` () =
    let github, first, _ = twoDevices ()
    let browser = Browser()
    let laptop = Device(github, RepositoryVisibility.Private, "production", browser)
    laptop.Open()
    let local (day: int) (hour: int) (minute: int) = DateTimeOffset(2026, 10, day, hour, minute, 0, TimeSpan.FromHours -4.0)
    laptop.Now <- local 6 23 0
    laptop.Ui("timerActivityType", activityType laptop.Model)
    laptop.Ui("timerProject", project laptop.Model)
    laptop.Ui("timerDescription", "Night work")
    laptop.Ui("startTimer", "")
    laptop.Now <- local 7 1 0
    laptop.Ui("stopTimer", "")
    record first "00:10" "00:20" "Call"
    first.Ui("manualStartDate", "2026-10-06")
    first.Ui("manualEndDate", "2026-10-06")
    first.Ui("manualActivityType", activityType first.Model)
    first.Ui("manualProject", project first.Model)
    first.Ui("manualStartTime", "23:10")
    first.Ui("manualEndTime", "23:20")
    first.Ui("manualDescription", "Early call")
    first.Ui("manualPurpose", "Delivery")
    first.Ui("manualReason", "From notes")
    first.Ui("saveManual", "")
    laptop.Ui("completePurpose", "Delivery")
    laptop.Ui("saveCompletion", "")
    laptop.Ui("redoChange", laptop.Model.Store.Conflicts.Head.Id, "")
    Assert.Equal<int list>([ 60 ], laptop.Model.Store.Conflicts |> List.collect _.Request.Activities |> List.map _.Minutes)

    let reopened = reopenedIn github browser laptop
    let kept = List.exactlyOne reopened.Model.Store.Conflicts
    Assert.Equal<DateOnly list>([ DateOnly(2026, 10, 7) ], kept.Request.Activities |> List.map _.Occurrence.LocalDate)

[<Fact>]
let ``signing out covers a refused change: kept for its account alone, or discarded with the rest`` () =
    let github, browser, laptop, phone = refusedOffline ()
    phone.Ui("memberId", "1001")
    phone.Ui("memberName", "hubot")
    phone.Ui("memberAccess", "ownTime")
    phone.Ui("admitMember", "")

    laptop.Ui("signOut", "")
    Assert.Equal(Some ChoosingUnsent, laptop.Model.Identity.SignOut)
    laptop.Ui("signOutKeep", "")
    Assert.True(signedOut laptop)
    laptop.Close()

    // Another account sees nothing of it, and cannot clear it away.
    let other = Device(github, RepositoryVisibility.Private, "production", hubot, configuration "production", browser)
    other.Open()
    Assert.True(canWork other.Model)
    Assert.Empty(other.Model.Store.Conflicts)
    Assert.Contains("Another account", other.Model.Store.Sync.Note.Value)
    other.Ui("clearDevice", "")
    other.Ui("clearDeviceConfirmed", "")
    Assert.Contains("Another account's unsent changes", other.Model.Identity.DeviceNote.Value)

    // Its own account finds it again, and may not clear the device either.
    let back = reopenedIn github browser other
    Assert.Equal<string list>([ "Three hours" ], refusals back)
    Assert.False(viewFlag "canClearDevice" back.Model)

    // Discarded, as confirmed: nothing of it stays on the device.
    back.Ui("signOut", "")
    back.Ui("signOutDiscard", "")
    back.Ui("signOutDiscardConfirmed", "")
    Assert.True(signedOut back)
    Assert.Empty((reopenedIn github browser back).Model.Store.Conflicts)

[<Fact>]
let ``a tab that takes the unsent changes over takes the refused one too`` () =
    let github, browser, laptop, _ = refusedOffline ()
    let second = Device(github, RepositoryVisibility.Private, "production", browser)
    second.Open()
    Assert.Empty(second.Model.Store.Conflicts)

    second.Ui("takeOverQueue", "")
    browser.DeliverLockLost()
    Assert.Equal<string list>([ "Three hours" ], refusals second)
    Assert.Empty(laptop.Model.Store.Conflicts)
