/// Timed work survives what goes wrong around it: a browser whose storage is
/// full or blocked, a save GitHub refuses for good or never answers, and a
/// tab closed while its change was on the way.
[<Xunit.Collection("Store")>]
module Chrona.Tests.StoreTimerLossTests

open System
open Xunit
open Arca
open Chrona.Domain
open Chrona.Domain.Diagnostics
open Chrona.Engine.App
open Chrona.Engine.App.ModelPorts
open Chrona.Engine.App.Model
open Chrona.Engine.App.Update
open Chrona.Tests.StoreBrowserFixture
open Chrona.Tests.StoreDeviceFixture
open Chrona.Tests.StoreFixtures

let private slot = TimerRecord.key "org_acme" "github:583231"
let private shelf = TimerRecord.shelfKey "org_acme" "github:583231"

let private startTimer (minute: float) (description: string) (device: Device) =
    device.Now <- start.AddMinutes minute
    device.Ui("timerActivityType", activityType device.Model)
    device.Ui("timerProject", project device.Model)
    device.Ui("timerDescription", description)
    device.Ui("startTimer", "")

let private stopTimer (minute: float) (device: Device) =
    device.Now <- start.AddMinutes minute
    device.Ui("stopTimer", "")

let private timer (from: float) (until: float) (description: string) (device: Device) =
    startTimer from description device
    stopTimer until device

let private save (device: Device) =
    device.Ui("completePurpose", "Delivery")
    device.Ui("saveCompletion", "")

let private reopened (github: InMemoryStore) (browser: Browser) (minute: float) =
    let device = Device(github, RepositoryVisibility.Private, "production", browser)
    device.Now <- start.AddMinutes minute
    device.Open()
    device

let private opened (github: InMemoryStore) (browser: Browser) =
    let device = reopened github browser 0.0
    record device "08:00" "08:30" "Setup"
    device

let private heldMinutes (device: Device) =
    UpdateHeldTimers.heldTimers device.Model |> List.map _.Stopped.TotalMinutes |> List.sort

let private running (device: Device) = match device.Model.Timer with Timer.Running _ -> true | _ -> false

let private timed (device: Device) =
    device.Model.Ledger.Activities
    |> Map.toList
    |> List.map snd
    |> List.filter (fun a -> a.EntryMethod = Activity.EntryMethod.Timer && Activity.consumesTime a)
    |> List.sumBy _.Minutes

let private view (device: Device) = Project.project device.Model |> Map.ofList
let private flag key device = (view device)[key] = Chrona.Engine.View.Value(Chrona.Engine.View.Flag true)
let private text key device = match (view device)[key] with Chrona.Engine.View.Value(Chrona.Engine.View.Text t) -> t | other -> failwith $"{other}"

/// What a page opened somewhere else finds stored.
let private storedElsewhere (github: InMemoryStore) = timed (reopened github (Browser()) 600.0)

let private noAccess = StorageFailure.Refused WriteRefusal.ReadOnlyAccess

// ---- storage that cannot be written ------------------------------------------------------

[<Theory>]
[<InlineData(false)>]
[<InlineData(true)>]
let ``with the browser's storage full, starting a second timer never costs the held one its place`` (both: bool) =
    let github, browser = InMemoryStore(), Browser()
    let device = opened github browser
    timer 0.0 30.0 "Analysis" device
    browser.Full <- fun key -> both || key = shelf
    startTimer 31.0 "Call" device
    device.Close()

    let again = reopened github browser 40.0
    Assert.Equal<int list>([ 30 ], heldMinutes again)

[<Fact>]
let ``where the second entry never could be written, the first keeps the held timer, and the new one is said not to be kept`` () =
    let github, browser = InMemoryStore(), Browser()
    let device = opened github browser
    browser.Full <- fun key -> key = shelf
    timer 0.0 30.0 "Analysis" device
    Assert.False(flag "timersNotKept" device)
    startTimer 31.0 "Call" device
    Assert.Contains("Call", text "timersNotKeptText" device)
    Assert.DoesNotContain("Analysis", text "timersNotKeptText" device)
    device.Close()
    let again = reopened github browser 40.0
    Assert.Equal<int list>([ 30 ], heldMinutes again)

    // The held one saved, the first entry is free for the running one.
    startTimer 41.0 "Call" again
    again.Ui("completeHeld", (UpdateHeldTimers.heldTimers again.Model).Head |> UpdateHeldTimers.idOf, "")
    save again
    Assert.False(flag "timersNotKept" again)
    again.Close()
    let last = reopened github browser 50.0
    Assert.True(running last)
    Assert.Equal(30, timed last)

[<Fact>]
let ``the page says which time the browser could not keep, never that it is safe, until it is kept`` () =
    let github, browser = InMemoryStore(), Browser()
    let device = opened github browser
    timer 0.0 30.0 "Analysis" device
    Assert.True(flag "heldSafe" device)
    Assert.False(flag "timersNotKept" device)

    browser.Full <- fun _ -> true
    startTimer 31.0 "Call" device
    Assert.True(flag "timersNotKept" device)
    Assert.Contains("Call", text "timersNotKeptText" device)
    Assert.DoesNotContain("Analysis", text "timersNotKeptText" device)
    Assert.Contains("Keep this page open", text "timersNotKeptText" device)
    stopTimer 41.0 device
    Assert.False(flag "heldSafe" device)

    // Room again: kept at the next thing the person does, and it says so no more.
    browser.Full <- fun _ -> false
    device.Return()
    Assert.True(flag "heldSafe" device)
    Assert.False(flag "timersNotKept" device)
    device.Close()
    Assert.Equal<int list>([ 10; 30 ], heldMinutes (reopened github browser 50.0))

[<Fact>]
let ``when only the first entry cannot be written, every timer is kept in the second`` () =
    let github, browser = InMemoryStore(), Browser()
    let device = opened github browser
    browser.Full <- fun key -> key = slot
    timer 0.0 30.0 "Analysis" device
    startTimer 31.0 "Call" device
    Assert.False(flag "timersNotKept" device)
    device.Close()
    let again = reopened github browser 40.0
    Assert.True(running again)
    Assert.Equal<int list>([ 30 ], heldMinutes again)

[<Fact>]
let ``the last stored copy is not written over for one another tab removed meanwhile`` () =
    let github, browser = InMemoryStore(), Browser()
    let first = opened github browser
    timer 0.0 5.0 "Call" first
    timer 10.0 40.0 "Analysis" first
    // This tab read both entries, each with the last timer.
    let second = reopened github browser 41.0
    browser.Full <- fun key -> key = shelf
    let call = UpdateHeldTimers.heldTimers first.Model |> List.find (fun held -> held.Stopped.TotalMinutes = 5) |> UpdateHeldTimers.idOf
    first.Ui("discardHeld", call, "")
    first.Ui("discardHeldConfirmed", call, "")
    // It could not be written without the discarded one, so it is gone.
    Assert.False(browser.Storage.ContainsKey shelf)

    startTimer 42.0 "Review" second
    Assert.Contains("Review", text "timersNotKeptText" second)
    first.Close()
    second.Close()
    Assert.Contains(30, heldMinutes (reopened github browser 50.0))

[<Fact>]
let ``with storage full, another tab's timer found in the way is not written over`` () =
    let github, browser = InMemoryStore(), Browser()
    let first = opened github browser
    let second = reopened github browser 1.0
    timer 2.0 32.0 "Analysis" first
    browser.Full <- fun key -> key = shelf
    // The second tab has not seen it.
    startTimer 33.0 "Call" second
    first.Close()
    second.Close()
    Assert.Equal<int list>([ 30 ], heldMinutes (reopened github browser 40.0))

[<Fact>]
let ``with storage full, saving and discarding still end each timer once`` () =
    let github, browser = InMemoryStore(), Browser()
    let device = opened github browser
    timer 0.0 30.0 "Analysis" device
    browser.Full <- fun key -> key = shelf
    timer 31.0 41.0 "Call" device
    save device
    save device
    Assert.Equal(40, timed device)
    device.Close()
    let again = reopened github browser 50.0
    Assert.Empty(heldMinutes again)
    Assert.Equal(40, timed again)

// ---- a save GitHub refuses for good ------------------------------------------------------

[<Fact>]
let ``time GitHub refuses for good is kept for the person's decision, across a reload, and saved once when tried again`` () =
    let github, browser = InMemoryStore(), Browser()
    let device = opened github browser
    timer 0.0 20.0 "Analysis" device
    device.Forbidding <- Some noAccess
    save device
    Assert.Equal(1, device.Model.Store.Conflicts.Length)
    Assert.Equal(0, timed device)
    Assert.Contains("not saved", device.Model.Announcement)
    Assert.Contains("20m", device.Model.Announcement)
    Assert.Equal("Not saved", text "storeHeadline" device)
    Assert.Contains("not write to it", rowText "conflicts" "detail" device.Model)
    device.Close()

    let again = reopened github browser 30.0
    let case = Assert.Single again.Model.Store.Conflicts
    Assert.Empty(heldMinutes again)
    again.Ui("retryChange", case.Id, "")
    Assert.Empty again.Model.Store.Conflicts
    Assert.Equal(20, timed again)
    Assert.Equal(20, storedElsewhere github)
    again.Close()
    let last = reopened github browser 40.0
    Assert.Empty(heldMinutes last)
    Assert.Equal(20, timed last)

[<Theory>]
[<InlineData(true)>]
[<InlineData(false)>]
let ``a session renewed while the page is open costs no timer and nothing being typed`` (canKeep: bool) =
    let github, browser = InMemoryStore(), Browser()
    let device = opened github browser
    browser.Full <- fun _ -> not canKeep
    timer 0.0 20.0 "Analysis" device
    device.Ui("completePurpose", "Half a sent")
    startTimer 21.0 "Call" device
    device.Send(IdentityChanged(ModelForms.SignedInAs octocat))
    device.Return()
    Assert.True(running device)
    Assert.Equal<int list>([ 20 ], heldMinutes device)
    Assert.Equal("Half a sent", device.Model.CompletionDraft.BusinessPurpose)
    Assert.Empty device.Model.SettledTimers
    save device
    Assert.Equal(20, storedElsewhere github)

[<Fact>]
let ``saved time whose unsent change the browser no longer has is held again, once`` () =
    let github, browser = InMemoryStore(), Browser()
    let device = opened github browser
    timer 0.0 20.0 "Analysis" device
    device.Offline <- true
    save device
    device.Close()

    // The browser let its database go, and kept localStorage.
    let left = Browser()
    for entry in browser.Storage do left.Storage[entry.Key] <- entry.Value
    let again = reopened github left 30.0
    Assert.Equal<int list>([ 20 ], heldMinutes again)
    save again
    Assert.Equal(20, storedElsewhere github)
    again.Close()
    Assert.Empty(heldMinutes (reopened github left 40.0))

[<Fact>]
let ``refused time the person sets aside is gone for good, and not held again`` () =
    let github, browser = InMemoryStore(), Browser()
    let device = opened github browser
    timer 0.0 20.0 "Analysis" device
    device.Forbidding <- Some noAccess
    save device
    device.Ui("keepStored", device.Model.Store.Conflicts.Head.Id, "")
    device.Close()
    let again = reopened github browser 30.0
    Assert.Empty again.Model.Store.Conflicts
    Assert.Empty(heldMinutes again)
    Assert.Equal(0, timed again)

[<Fact>]
let ``time refused in a tab that keeps nothing is held again once that tab closes`` () =
    let github, browser = InMemoryStore(), Browser()
    let first = opened github browser
    let second = reopened github browser 0.0
    timer 0.0 20.0 "Analysis" second
    second.Forbidding <- Some noAccess
    save second
    second.Close()
    first.Now <- start.AddMinutes 30.0
    first.Return()
    Assert.Equal<int list>([ 20 ], heldMinutes first)
    save first
    Assert.Equal(20, storedElsewhere github)

[<Fact>]
let ``an entry typed by hand, an edit and a removal that GitHub refuses are kept too`` () =
    let github, browser = InMemoryStore(), Browser()
    let device = opened github browser
    let setup = device.Model.Ledger.Activities |> Map.toList |> List.head |> fst
    device.Forbidding <- Some noAccess
    record device "09:00" "10:00" "Pairing"
    amendFrom device setup "Setup, corrected"
    device.Send(LocationMoved "#/today")
    device.Send(LocationMoved $"#/activity/{setup}")
    device.Ui("voidReason", "Not work")
    device.Ui("voidActivity", "")
    Assert.Equal(3, device.Model.Store.Conflicts.Length)
    // Nothing refused is shown as recorded.
    Assert.Equal<string list>([ "Setup" ], descriptions device)
    device.Close()

    let again = reopened github browser 30.0
    Assert.Equal(3, again.Model.Store.Conflicts.Length)
    let pairing = again.Model.Store.Conflicts |> List.find (fun case -> case.Request.Activities.Head.Classification.Description = "Pairing")
    again.Ui("retryChange", pairing.Id, "")
    Assert.Equal<string list>([ "Pairing"; "Setup" ], descriptions again)

// ---- a save GitHub never answered --------------------------------------------------------

[<Theory>]
[<InlineData(true)>]
[<InlineData(false)>]
let ``time whose save got no answer is not lost with its tab, and never saved twice`` (landed: bool) =
    let github, browser = InMemoryStore(), Browser()
    let first = opened github browser
    let second = reopened github browser 0.0
    timer 0.0 60.0 "Analysis" second

    if landed then second.DisconnectDuringNextCommit() else second.LoseNextCommit()
    save second

    match second.Model.Store.Problem with
    | Some(OutcomeUnknown _) -> ()
    | other -> failwith $"%A{other}"

    // Said as it is, not as saved.
    Assert.Equal("GitHub did not say whether 1h of Analysis was saved. It is kept, and checked before anything is sent again.", second.Model.Announcement)

    // Still on its way: not held here, and not forgotten either.
    Assert.Empty(heldMinutes second)
    Assert.Equal(1, second.Model.Store.Pending.Length)
    second.Close()

    first.Now <- start.AddMinutes 61.0
    first.Return()
    Assert.Equal<int list>((if landed then [] else [ 60 ]), heldMinutes first)
    if not landed then save first
    Assert.Equal(60, storedElsewhere github)
    first.Close()
    let last = reopened github browser 70.0
    Assert.Empty(heldMinutes last)
    Assert.Equal(60, timed last)

[<Fact>]
let ``time saved offline and taken over by another tab is sent once by it, and refused there is kept there`` () =
    for refused in [ false; true ] do
        let github, browser = InMemoryStore(), Browser()
        let first = opened github browser
        let second = reopened github browser 0.0
        timer 0.0 60.0 "Analysis" first
        timer 61.0 71.0 "Call" first
        first.Offline <- true
        second.Offline <- true
        first.Ui("completeHeld", (UpdateHeldTimers.heldTimers first.Model |> List.last |> UpdateHeldTimers.idOf), "")
        save first
        second.Now <- start.AddMinutes 72.0
        second.Return()
        // Queued by the first tab: not offered again here, and Call is.
        Assert.Equal<int list>([ 10 ], heldMinutes second)
        second.Ui("takeOverQueue", "")
        browser.DeliverLockLost()
        first.Close()
        if refused then second.Forbidding <- Some noAccess
        second.Offline <- false
        second.Wake()

        if refused then
            Assert.Equal(1, second.Model.Store.Conflicts.Length)
            second.Close()
            let again = reopened github browser 80.0
            again.Ui("retryChange", again.Model.Store.Conflicts.Head.Id, "")
            Assert.Equal<int list>([ 10 ], heldMinutes again)
        else
            Assert.Equal<int list>([ 10 ], heldMinutes second)

        Assert.Equal(60, storedElsewhere github)

[<Fact>]
let ``a refused change kept by the Chrona before this one is still there after the upgrade, beside a held timer`` () =
    let github, browser = InMemoryStore(), Browser()
    let device = opened github browser
    let phone = reopened github (Browser()) 0.0
    timer 0.0 60.0 "Analysis" device
    device.Offline <- true
    save device
    timer 20.0 30.0 "Call" phone
    save phone
    device.Offline <- false
    device.Wake()
    Assert.Equal(1, device.Model.Store.Conflicts.Length)
    device.Close()
    // As the older Chrona leaves the browser: its one entry, and no second.
    browser.Storage.Remove shelf |> ignore

    let upgraded = reopened github browser 90.0
    Assert.Equal(1, upgraded.Model.Store.Conflicts.Length)
    Assert.Empty(heldMinutes upgraded)
    timer 91.0 101.0 "Review" upgraded
    upgraded.Close()
    let again = reopened github browser 102.0
    Assert.Equal<int list>([ 10 ], heldMinutes again)
    Assert.Equal(1, again.Model.Store.Conflicts.Length)
    again.Ui("keepStored", again.Model.Store.Conflicts.Head.Id, "")
    Assert.Equal<int list>([ 10 ], heldMinutes again)

// ---- many decided timers ------------------------------------------------------------------

[<Fact>]
let ``however many timers were decided since, one decided long ago never comes back from a tab left open`` () =
    let github, browser = InMemoryStore(), Browser()
    let device = opened github browser
    timer 0.0 5.0 "First" device
    let stale = reopened github browser 6.0
    device.Ui("discardHeld", "")
    device.Ui("discardHeldConfirmed", "")

    for i in 1..60 do
        timer (float i * 10.0) (float i * 10.0 + 5.0) $"Timer {i}" device
        device.Ui("discardHeld", "")
        device.Ui("discardHeldConfirmed", "")

    stale.Now <- start.AddMinutes 700.0
    stale.Return()
    Assert.Empty(heldMinutes stale)
