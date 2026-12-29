/// Timers kept in a browser and on two devices: several held at once, a
/// reload while another runs, two tabs, an older Chrona's stored timer, and
/// two devices whose timers ran at the same time.
module Chrona.Tests.StoreHeldTimerTests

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

let private startTimer (minute: float) (description: string) (device: Device) =
    device.Now <- start.AddMinutes minute
    device.Ui("timerActivityType", activityType device.Model)
    device.Ui("timerProject", project device.Model)
    device.Ui("timerDescription", description)
    device.Ui("startTimer", "")

let private stopTimer (minute: float) (device: Device) =
    device.Now <- start.AddMinutes minute
    device.Ui("stopTimer", "")

let private save (device: Device) =
    device.Ui("completePurpose", "Delivery")
    device.Ui("saveCompletion", "")

/// The same browser's next page: the one before is closed.
let private reopened (github: InMemoryStore) (browser: Browser) (minute: float) =
    let device = Device(github, RepositoryVisibility.Private, "production", browser)
    device.Now <- start.AddMinutes minute
    device.Open()
    device

let private opened (github: InMemoryStore) (browser: Browser) =
    let device = reopened github browser 0.0
    record device "08:00" "08:30" "Setup"
    device

let private runningSince (device: Device) =
    match device.Model.Timer with
    | Timer.Running timer -> Some(Timer.elapsedMinutes device.Now timer)
    | _ -> None

/// Today's timed minutes, as stored.
let private timed (device: Device) =
    device.Model.Ledger.Activities
    |> Map.toList
    |> List.map snd
    |> List.filter (fun a -> a.EntryMethod = Activity.EntryMethod.Timer && Activity.consumesTime a)
    |> List.sumBy _.Minutes

[<Fact>]
let ``a timer running while another is held survives a reload, and so does the held one`` () =
    let github, browser = InMemoryStore(), Browser()
    let device = opened github browser
    startTimer 0.0 "Analysis" device
    stopTimer 60.0 device
    startTimer 70.0 "Call" device
    device.Close()

    let reloaded = reopened github browser 75.0
    Assert.Equal(Some 5, runningSince reloaded)
    Assert.Equal(60, reloaded.Model.Stopped.Value.TotalMinutes)
    stopTimer 80.0 reloaded
    save reloaded
    save reloaded
    Assert.Equal(70, timed reloaded)

// ---- two tabs of one browser -----------------------------------------------------------

let private heldMinutes (device: Device) =
    UpdateHeldTimers.heldTimers device.Model |> List.map _.Stopped.TotalMinutes |> List.sort

[<Fact>]
let ``a timer started in one tab never takes the place of another tab's, and both are kept`` () =
    let github, browser = InMemoryStore(), Browser()
    let first = opened github browser
    let second = reopened github browser 1.0

    // Side by side: the second tab has not seen the first one's timer.
    startTimer 2.0 "Analysis" first
    startTimer 12.0 "Call" second
    first.Close()
    second.Close()

    let later = reopened github browser 32.0
    Assert.Equal(Some 20, runningSince later)
    Assert.Equal(1, later.Model.OtherTimers.Length)
    let other = TimerRecord.idOf later.Model.OtherTimers.Head
    later.Ui("stopOtherTimer", other, "")
    Assert.Equal<int list>([ 30 ], heldMinutes later)
    stopTimer 32.0 later
    Assert.Equal<int list>([ 20; 30 ], heldMinutes later)

[<Fact>]
let ``a timer saved or discarded in one tab is let go by the other, and never comes back`` () =
    let github, browser = InMemoryStore(), Browser()
    let first = opened github browser
    startTimer 0.0 "Analysis" first
    stopTimer 60.0 first
    startTimer 60.0 "Call" first
    stopTimer 70.0 first
    let second = reopened github browser 71.0
    Assert.Equal<int list>([ 10; 60 ], heldMinutes second)

    save first
    first.Ui("discardHeld", "")
    first.Ui("discardHeldConfirmed", "")
    Assert.Empty(heldMinutes first)

    second.Now <- start.AddMinutes 72.0
    second.Return()
    Assert.Empty(heldMinutes second)
    startTimer 73.0 "Review" second
    first.Return()
    Assert.Empty(heldMinutes first)
    Assert.Equal(10, timed second)

[<Fact>]
let ``a tab that still shows a timer another tab stopped takes the stopped one`` () =
    let github, browser = InMemoryStore(), Browser()
    let first = opened github browser
    startTimer 0.0 "Analysis" first
    let second = reopened github browser 10.0
    Assert.Equal(Some 10, runningSince second)
    stopTimer 30.0 first
    second.Now <- start.AddMinutes 45.0
    second.Return()
    Assert.Equal(None, runningSince second)
    Assert.Equal<int list>([ 30 ], heldMinutes second)

[<Fact>]
let ``time saved in a tab that keeps nothing in the browser is held again if that tab closes before it is stored`` () =
    let github, browser = InMemoryStore(), Browser()
    // The first tab holds the browser's unsent changes; the second does not.
    let first = opened github browser
    let second = reopened github browser 0.0
    Assert.False(second.Model.Store.Sync.KeptInBrowser)
    startTimer 0.0 "Analysis" second
    stopTimer 60.0 second
    second.Offline <- true
    save second
    Assert.Empty(heldMinutes second)
    second.Return()
    Assert.Empty(heldMinutes second)
    second.Close()

    let again = reopened github browser 61.0
    Assert.Equal(0, timed again)
    Assert.Equal<int list>([ 60 ], heldMinutes again)
    save again
    Assert.Equal(60, timed again)
    first.Return()
    Assert.Equal(60, timed first)
    Assert.DoesNotContain("\"timerId\"", browser.Storage[TimerRecord.shelfKey "org_acme" "github:583231"])

// ---- an older Chrona beside this one, or after a rollback -------------------------------

let private slot = TimerRecord.key "org_acme" "github:583231"
let private shelf = TimerRecord.shelfKey "org_acme" "github:583231"

[<Fact>]
let ``an older Chrona sees the timer it always saw, leaves the others alone, and this one finds them again`` () =
    let github, browser = InMemoryStore(), Browser()
    let device = opened github browser
    startTimer 0.0 "Analysis" device
    stopTimer 60.0 device
    startTimer 70.0 "Call" device
    device.Close()

    // Rolled back: it reads its one entry (format 1), stops that timer and
    // saves it, which clears the entry. It never touches the other key.
    Assert.True(match TimerRecord.decode browser.Storage[slot] with Ok(TimerRecord.KeptRunning _) -> true | _ -> false)
    let older = Browser()
    older.Storage[slot] <- browser.Storage[slot]
    let rolledBack = reopened github older 80.0
    stopTimer 80.0 rolledBack
    save rolledBack
    browser.Storage.Remove slot |> ignore

    let forward = reopened github browser 90.0
    Assert.Equal<int list>([ 60 ], heldMinutes forward)
    Assert.Equal(None, runningSince forward)
    Assert.Equal(10, timed forward)
    // With one timer left, it is where an older Chrona would find it.
    Assert.True(TimerRecord.decode browser.Storage[slot] |> Result.isOk)

[<Fact>]
let ``an older tab still open that writes over the one entry it knows costs this one nothing, even closed first`` () =
    let github, browser = InMemoryStore(), Browser()
    let device = opened github browser
    startTimer 0.0 "Analysis" device
    // The older tab starts its own timer: it writes over the entry unread.
    let older = Browser()
    let olderTab = reopened github older 5.0
    startTimer 5.0 "Call" olderTab
    device.Close()
    browser.Storage[slot] <- older.Storage[slot]

    let later = reopened github browser 20.0
    let minutes = UpdateHeldTimers.kept later.Model |> List.map (TimerRecord.timerOf >> Timer.elapsedMinutes later.Now)
    Assert.Equal<int list>([ 15; 20 ], List.sort minutes)

[<Fact>]
let ``an older tab clearing its one entry does not lose the timer this tab runs`` () =
    let github, browser = InMemoryStore(), Browser()
    let device = opened github browser
    startTimer 0.0 "Analysis" device
    browser.Storage.Remove slot |> ignore
    device.Now <- start.AddMinutes 10.0
    device.Return()
    Assert.Equal(Some 10, runningSince device)
    Assert.True(browser.Storage.ContainsKey slot)

[<Fact>]
let ``a timer an older tab already saved is let go once its record is read, not saved twice`` () =
    let github, browser = InMemoryStore(), Browser()
    let device = opened github browser
    startTimer 0.0 "Analysis" device
    stopTimer 60.0 device
    let kept = browser.Storage[slot]
    save device
    device.Close()
    // As an older Chrona leaves it: nothing says the timer was decided.
    browser.Storage.Remove shelf |> ignore
    browser.Storage[slot] <- kept

    let reloaded = reopened github browser 61.0
    Assert.Empty(heldMinutes reloaded)
    Assert.False(browser.Storage.ContainsKey slot)
    Assert.Equal(60, timed reloaded)

[<Theory>]
[<InlineData(true)>]
[<InlineData(false)>]
let ``a timer an older Chrona saved months ago is let go once its month can be read, and nothing is refused until then`` (offline: bool) =
    let days (count: float) = count * 24.0 * 60.0
    let github, browser = InMemoryStore(), Browser()
    let device = opened github browser
    startTimer 0.0 "Analysis" device
    let running = browser.Storage[slot]
    stopTimer 60.0 device
    save device
    device.Close()
    // An older Chrona saved it, and its first entry was left as it ran.
    browser.Storage.Remove shelf |> ignore
    browser.Storage[slot] <- running

    let later = Device(github, RepositoryVisibility.Private, "production", browser)
    later.Now <- start.AddMinutes(days 75.0)
    later.Offline <- offline
    later.Open()

    if offline then
        // The page opens as ever, and keeps the timer it cannot judge.
        Assert.True((runningSince later).IsSome)
        Assert.DoesNotContain("could not be read", later.Model.Announcement)
        later.Offline <- false
        later.Wake()
        later.Return()

    Assert.Equal(None, runningSince later)
    Assert.Empty(heldMinutes later)
    Assert.False(browser.Storage.ContainsKey slot)
    Assert.Equal(60, timed later)

// ---- signing out, and another organization --------------------------------------------

[<Fact>]
let ``signing out counts every timer, and discarding them leaves nothing on the device`` () =
    let github, browser = InMemoryStore(), Browser()
    let device = opened github browser
    startTimer 0.0 "Analysis" device
    stopTimer 60.0 device
    startTimer 70.0 "Call" device
    device.Ui("signOut", "")
    let view = Project.project device.Model |> Map.ofList
    Assert.Equal(Chrona.Engine.View.Value(Chrona.Engine.View.Text "Your 2 timers are on this device. Signing out must not leave them behind without your knowing."), view["signOutSummary"])
    device.Ui("signOutKeep", "")
    Assert.True(browser.Storage.ContainsKey slot && browser.Storage.ContainsKey shelf)

    let again = reopened github browser 80.0
    Assert.Equal(Some 10, runningSince again)
    Assert.Equal<int list>([ 60 ], heldMinutes again)
    again.Ui("signOut", "")
    again.Ui("signOutDiscard", "")
    again.Ui("signOutDiscardConfirmed", "")
    Assert.DoesNotContain(browser.Storage.Keys, (fun key -> key.StartsWith "chrona.timer"))

// ---- two devices ----------------------------------------------------------------------

[<Fact>]
let ``two devices' timers that ran at the same time are both kept, and the second is saved only once the person decides`` () =
    let github = InMemoryStore()
    let laptop = opened github (Browser())
    let phone = reopened github (Browser()) 0.0
    startTimer 0.0 "Analysis" laptop
    startTimer 20.0 "Call" phone
    Assert.Equal(Some 20, (laptop.Now <- phone.Now; runningSince laptop))
    stopTimer 50.0 phone
    stopTimer 60.0 laptop

    // The phone's is saved; the laptop hears of it and keeps its own, unsaved.
    save phone
    laptop.Return()
    save laptop
    Assert.Contains(laptop.Model.Problems[Model.CompletionForm], (function OverlapsActivity _ -> true | _ -> false))
    Assert.Equal<int list>([ 60 ], heldMinutes laptop)
    Assert.Equal(30, timed laptop)

    // The laptop's is the right one: the phone's is removed, then it is saved.
    let call = phone.Model.Ledger.Activities |> Map.toList |> List.map snd |> List.find (fun a -> a.Classification.Description = "Call")
    laptop.Send(LocationMoved $"#/entries/{call.ActivityId}?on=2026-10-08")
    laptop.Ui("voidReason", "Same work as the laptop's timer")
    laptop.Ui("voidActivity", "")
    laptop.Send(LocationMoved "#/track")
    save laptop
    Assert.Empty(heldMinutes laptop)
    phone.Return()
    Assert.Equal(60, timed phone)

[<Fact>]
let ``time saved is held again if the page dies before the browser stored its entry, and recorded once if it dies after`` () =
    for storedFirst in [ false; true ] do
        let github, browser = InMemoryStore(), Browser()
        let device = opened github browser
        startTimer 0.0 "Analysis" device
        stopTimer 60.0 device
        device.Offline <- true
        device.Slow <- true
        // The store is busy with this one, for as long as GitHub is slow.
        record device "09:00" "10:00" "Before"

        let reopenedHolds (expected: int list) (saved: int) =
            device.Close()
            let again = reopened github browser 61.0
            Assert.Equal<int list>(expected, heldMinutes again)
            Assert.Equal(saved, timed again)

        if storedFirst then
            save device
            reopenedHolds [] 60
        else
            device.Meanwhile(fun () ->
                save device
                reopenedHolds [ 60 ] 0)
