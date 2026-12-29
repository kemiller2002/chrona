/// Every change is stored in this browser as soon as it is made, however long
/// GitHub takes over the one before it; the page counts only what is stored,
/// says what is not, and warns on leaving only then.
[<Xunit.Collection("Store")>]
module Chrona.Tests.StoreKeepingTests

open System
open Xunit
open Arca
open Chrona.Domain
open Chrona.Engine.App
open Chrona.Engine.App.ModelPorts
open Chrona.Engine.App.ModelForms
open Chrona.Engine.App.Model
open Chrona.Engine.App.Update
open Chrona.Application
open Chrona.Tests.StoreBrowserFixture
open Chrona.Tests.StoreDeviceFixture
open Chrona.Tests.StoreFixtures

let private on (github: InMemoryStore) (browser: Browser) =
    let device = Device(github, RepositoryVisibility.Private, "production", browser)
    device.Open()
    device

/// A page with its reference data stored, that GitHub now leaves waiting.
let private waitingPage () =
    let github, browser = InMemoryStore(), Browser()
    let device = on github browser
    record device "08:00" "08:30" "Setup"
    device.Slow <- true
    github, browser, device

let private three (device: Device) =
    record device "09:00" "10:00" "First"
    record device "10:00" "11:00" "Second"
    record device "11:00" "12:00" "Third"

/// What the browser holds, in the order it is sent.
let private kept (browser: Browser) =
    let folder = folderOf (configuration "production")

    queued browser
    |> List.collect (fun entry -> (OfflineQueue.operationOf folder entry.Operation |> ok).Changes |> StoredChanges.changedOf |> ok |> _.Activities)
    |> List.map _.Classification.Description

let private warns (device: Device) = viewFlag "leaveWarns" device.Model

/// Answers everything GitHub was asked, however often it is asked again.
let private answerAll (device: Device) =
    device.Slow <- false
    device.Offline <- false

    while device.Sleeping > 0 do
        device.Wake()

/// Every entry reached GitHub, each in one commit of its own, in order.
let private storedOnce (github: InMemoryStore) (expected: string list) =
    Assert.Equal<string list>(List.sort expected, descriptions (reopenedElsewhere github))

[<Fact>]
let ``each change is stored at once, though GitHub has not answered the one before`` () =
    let github, browser, device = waitingPage ()
    device.Offline <- true
    three device
    // The first is still on its way.
    Assert.Equal(1, device.Sleeping)
    Assert.Equal<string list>([ "First"; "Second"; "Third" ], kept browser)
    Assert.False(warns device)

    // Killed here, nothing is lost and the order stays.
    device.Close()
    let commits = github.State.History.Length
    let back = on github browser
    answerAll back
    storedOnce github [ "Setup"; "First"; "Second"; "Third" ]
    Assert.Equal(commits + 3, github.State.History.Length)
    Assert.Empty(queued browser)

[<Fact>]
let ``changes stored while one was sent are each sent once, by the page that made them`` () =
    let github, browser, device = waitingPage ()
    let commits = github.State.History.Length
    three device
    answerAll device
    Assert.Equal(commits + 3, github.State.History.Length)
    Assert.Empty(queued browser)
    Assert.Empty device.Model.Store.Pending
    Assert.Empty device.Model.Store.Conflicts
    storedOnce github [ "Setup"; "First"; "Second"; "Third" ]

[<Fact>]
let ``an entry made and corrected while GitHub is slow keeps both changes, in order`` () =
    let github, browser, device = waitingPage ()
    device.Offline <- true
    record device "09:00" "10:00" "First"
    record device "10:00" "11:00" "Second"
    let id = device.Model.Ledger.Activities |> Map.findKey (fun _ a -> a.Classification.Description = "Second")
    amendFrom device id "Second, corrected"
    Assert.Equal<string list>([ "First"; "Second"; "Second, corrected" ], kept browser)

    device.Close()
    let back = on github browser
    answerAll back
    Assert.Empty back.Model.Store.Conflicts
    storedOnce github [ "Setup"; "First"; "Second, corrected" ]

[<Fact>]
let ``the page counts only what is stored, and warns on leaving only until it is`` () =
    let _, browser, device = waitingPage ()
    device.Offline <- true
    record device "09:00" "10:00" "First"
    answerAll device
    device.Offline <- true
    record device "10:00" "11:00" "Second"
    Assert.Equal("Offline: 1 change waits to be sent", headline device)
    Assert.False(warns device)

    device.Meanwhile(fun () ->
        record device "11:00" "12:00" "Third"
        // The browser has not answered yet.
        Assert.Equal<string list>([ "Second" ], kept browser)
        Assert.Equal("Offline: 1 change waits to be sent", headline device)
        Assert.Contains("1 more change is still being saved in this browser. Keep this page open", viewText "storeDetail" device.Model)
        Assert.True(warns device))

    Assert.Equal<string list>([ "Second"; "Third" ], kept browser)
    Assert.Equal("Offline: 2 changes wait to be sent", headline device)
    Assert.False(warns device)

[<Fact>]
let ``nothing is said to be kept before anything is`` () =
    let _, browser, device = waitingPage ()
    device.Offline <- true

    device.Meanwhile(fun () ->
        device.Send(ConnectionChanged false)
        record device "09:00" "10:00" "First"
        Assert.Empty(kept browser)
        Assert.Equal("Offline: 1 change is still being saved", headline device)
        Assert.True(warns device))

    Assert.False(warns device)

[<Fact>]
let ``a full browser is said plainly, what it kept before stays kept, and nothing is lost while the page is open`` () =
    let github, browser, device = waitingPage ()
    device.Offline <- true
    record device "09:00" "10:00" "First"
    device.Full <- true
    record device "10:00" "11:00" "Second"
    device.Send(ConnectionChanged false)
    Assert.Equal<string list>([ "First" ], kept browser)
    Assert.Equal("Offline: 1 change waits to be sent", headline device)
    Assert.Contains("1 more change is in this page only", viewText "storeDetail" device.Model)
    Assert.Contains("full", viewText "storeDetail" device.Model)
    Assert.True(warns device)

    // Room again: the next change takes the one before it along.
    device.Full <- false
    record device "11:00" "12:00" "Third"
    Assert.Equal<string list>([ "First"; "Second"; "Third" ], kept browser)
    Assert.False(warns device)
    answerAll device
    storedOnce github [ "Setup"; "First"; "Second"; "Third" ]

[<Fact>]
let ``another tab that takes over gets every change stored here, and each is sent once`` () =
    let github, browser, first = waitingPage ()
    let second = on github browser
    first.Offline <- true
    three first
    let commits = github.State.History.Length
    second.Ui("takeOverQueue", "")
    first.Settle()
    Assert.Equal(commits + 3, github.State.History.Length)
    answerAll first
    Assert.Empty first.Model.Store.Pending
    Assert.Empty first.Model.Store.Conflicts
    Assert.Equal(commits + 3, github.State.History.Length)
    Assert.Empty(queued browser)
    storedOnce github [ "Setup"; "First"; "Second"; "Third" ]

[<Fact>]
let ``a tab that keeps nothing in the browser says its changes are in the page only`` () =
    let github, browser, _ = waitingPage ()
    let second = on github browser
    second.Offline <- true
    record second "09:00" "10:00" "First"
    Assert.Empty(kept browser)
    Assert.Equal("Offline: 1 change is in this page only", headline second)
    Assert.True(warns second)
    // It may not be left behind as kept either.
    second.Ui("signOut", "")
    Assert.True(viewFlag "signOutCannotKeep" second.Model)

[<Fact>]
let ``changes the browser cleared are stored again, all of them`` () =
    let github, browser, device = waitingPage ()
    device.Offline <- true
    three device
    device.ClearIndexedDb()
    Assert.True(warns device)
    device.Offline <- false
    answerAll device
    Assert.False(warns device)
    storedOnce github [ "Setup"; "First"; "Second"; "Third" ]
    Assert.Empty(queued browser)

[<Fact>]
let ``signing out while GitHub is slow keeps every change for the account, or discards every one`` () =
    for keep in [ true; false ] do
        let github, browser, device = waitingPage ()
        device.Offline <- true
        three device
        device.Ui("signOut", "")
        device.Ui((if keep then "signOutKeep" else "signOutDiscard"), "")
        if not keep then device.Ui("signOutDiscardConfirmed", "")

        if keep then
            Assert.True(signedOut device)
        else
            device.Wake()
            while not (signedOut device) && device.Sleeping > 0 do device.Wake()

        device.Close()
        let back = on github browser
        answerAll back
        storedOnce github (if keep then [ "Setup"; "First"; "Second"; "Third" ] else [ "Setup" ])
        Assert.Empty(queued browser)

[<Fact>]
let ``signing in again while GitHub is slow sends every change once`` () =
    let github, browser, device = waitingPage ()
    device.Offline <- true
    three device
    let commits = github.State.History.Length
    // The session is renewed: the records open again in the same page.
    device.Open()
    answerAll device
    record device "13:00" "14:00" "Fourth"
    Assert.Equal(commits + 4, github.State.History.Length)
    storedOnce github [ "Setup"; "First"; "Second"; "Third"; "Fourth" ]
    Assert.Empty(queued browser)

[<Fact>]
let ``a queue killed at any moment and opened again loses nothing and doubles nothing`` () =
    // The page dies after each number of answers from the browser and GitHub.
    for answers in 0..6 do
        let github, browser, device = waitingPage ()
        device.Offline <- (answers % 2 = 0)
        three device

        for _ in 1..answers do
            device.Wake()

        let claimed = device.Model.Store.Pending |> List.filter (fun request -> device.Model.Store.Kept.Contains request.CommitId)
        Assert.Equal(device.Model.Store.Pending.Length, claimed.Length)
        device.Close()
        let back = on github browser
        answerAll back
        storedOnce github [ "Setup"; "First"; "Second"; "Third" ]
        Assert.Empty back.Model.Store.Conflicts
        Assert.Empty(queued browser)

[<Fact>]
let ``a change a full browser would not store is not lost by opening the records again, nor by another tab taking over`` () =
    for takenOver in [ false; true ] do
        let github, browser = InMemoryStore(), Browser()
        let device = on github browser
        record device "08:00" "08:30" "Setup"
        let second = on github browser
        device.Offline <- true
        record device "09:00" "10:00" "First"
        device.Full <- true
        record device "10:00" "11:00" "Second"
        Assert.Equal<string list>([ "First" ], kept browser)
        Assert.True(warns device)

        if takenOver then
            second.Ui("takeOverQueue", "")
            browser.DeliverLockLost()
            Assert.Equal<string list>([ "Second" ], device.Model.Store.Pending |> List.collect _.Activities |> List.map _.Classification.Description)
        else
            // Room again: opening the records stores it.
            device.Full <- false
            device.Offline <- false
            device.Open()
            Assert.False(warns device)

        device.Full <- false
        answerAll device
        storedOnce github [ "Setup"; "First"; "Second" ]
        Assert.Empty(queued browser)

[<Fact>]
let ``changes not stored when the session ends are still warned of, and sent when the person is back`` () =
    let github, browser, device = waitingPage ()
    device.Offline <- true
    device.Full <- true
    record device "09:00" "10:00" "First"
    Assert.True(warns device)
    device.Send(IdentityChanged(SignedOutWith(Some "session_expired")))
    Assert.True(warns device)
    Assert.Contains("1 change you made is in this page only", viewText "unstoredLeftText" device.Model)
    device.Full <- false
    device.Open()
    answerAll device
    Assert.False(warns device)
    storedOnce github [ "Setup"; "First" ]
    Assert.Empty(queued browser)

[<Fact>]
let ``a change taken over while GitHub is out of reach is not called a conflict, however long that lasts`` () =
    let github, browser = InMemoryStore(), Browser()
    let first, second = on github browser, on github browser
    record first "08:00" "08:30" "Setup"
    first.Offline <- true
    second.Offline <- true
    // From here the first tab shows its records from the read cache.
    first.Send(IdentityChanged(SignedInAs octocat))
    record first "09:00" "09:30" "First"
    record first "10:00" "10:30" "Second"
    second.Ui("takeOverQueue", "")
    browser.DeliverLockLost()

    for _ in 1..6 do
        second.Wake()

    answerAll second
    Assert.Empty(second.Model.Store.Conflicts)
    storedOnce github [ "Setup"; "First"; "Second" ]

/// Two tabs of one browser record while GitHub is slow or away, the storage
/// fills up, sessions are renewed, tabs take the queue over and die, all at
/// random. Seeded: a failure names the run that repeats it.
let private randomRun (seed: int) =
    let random = Random seed
    let github, browser = InMemoryStore(), Browser()
    let tabs = [| on github browser; on github browser |]
    record tabs[0] "00:00" "00:05" "Setup"
    tabs[1].Return()
    let mutable made = []
    // Only in a page that died, which had said so.
    let mutable risked = Set.empty
    let mutable trail = []
    let mutable names = Map.empty

    let named (device: Device) (kept: bool) =
        // Those of a session renewed meanwhile are known by their ids only.
        (if kept then [] else device.Model.Store.LeftInPage |> Set.toList |> List.choose names.TryFind)
        @ (device.Model.Store.Pending @ (device.Model.Store.Conflicts |> List.map _.Request)
           |> List.filter (fun request -> device.Model.Store.Kept.Contains request.CommitId = kept)
           |> List.collect _.Activities
           |> List.map _.Classification.Description)

    let why () = $"""seed {seed}: {String.Join(" ", List.rev trail)}"""

    for _ in 1..40 do
        let index = random.Next 2
        let tab = tabs[index]
        let act = random.Next 14

        for request in tabs |> Seq.collect _.Model.Store.Pending do
            for activity in request.Activities do
                names <- names.Add(request.CommitId, activity.Classification.Description)

        trail <- $"{index}:{act}" :: trail

        match act with
        | 0
        | 1
        | 2
        | 3
        | 4 when not tab.Model.Store.Opening && tab.Model.Store.Failure.IsNone ->
            let minute = 10 + 10 * made.Length
            let clock (m: int) = $"{m / 60:D2}:{m % 60:D2}"
            let name = $"Entry {made.Length:D3}"
            record tab (clock minute) (clock (minute + 5)) name
            made <- name :: made
        | 5 -> tab.Offline <- not tab.Offline
        | 6 -> tab.Slow <- not tab.Slow
        | 7
        | 8 -> tab.Wake()
        | 9 -> tab.Full <- not tab.Full
        | 10 ->
            tab.Ui("takeOverQueue", "")
            browser.DeliverLockLost()
        | 11 -> tab.Send(IdentityChanged(SignedInAs octocat))
        | 12 -> tab.Return()
        | 13 ->
            // What it says is kept is there, unless the other tab sent it.
            let held = kept browser
            let sent = descriptions (reopenedElsewhere github)

            for name in named tab true do
                Assert.True(List.contains name held || List.contains name sent, $"{name} was said to be kept, {why ()}")

            Assert.True((named tab false).IsEmpty || warns tab, $"no warning, {why ()}")
            risked <- Set.union risked (Set.ofList (named tab false))
            tab.Close()
            tabs[index] <- on github browser
        | _ -> ()

    for _ in 1..3 do
        for tab in tabs do
            tab.Full <- false
            answerAll tab
            tab.Return()
            answerAll tab

    // All that may be left is a change overtaken by the other tab each time
    // it was sent, which the person decides: said, wherever it is.
    let undecided (device: Device) =
        device.Model.Store.Conflicts
        |> List.map (fun conflict ->
            // Told as the second once the records were opened again.
            match conflict.Divergences with
            | [ Reconcile.KeptChanging ]
            | [ Reconcile.StoreRefused "It could not be saved before. You can try again." ] -> ()
            | other -> Assert.Fail $"%A{other}, {why ()}"

            conflict.Request.Activities |> List.map _.Classification.Description)
        |> List.concat

    // A tab that met the queue while the storage was full keeps its own
    // changes elsewhere in the browser and cannot read what is there; the
    // next page opened reads both.
    for tab in tabs do
        Assert.True(Set.isSubset (Set.ofList (undecided tab)) (Set.ofList (named tab true @ named tab false)), why ())
        Assert.True((warns tab = not (named tab false).IsEmpty), $"warns {warns tab}, {why ()}")
        risked <- Set.union risked (Set.ofList (named tab false))
        tab.Close()

    let decidedLater =
        [ for _ in 1..2 do
              let last = on github browser
              answerAll last
              yield! undecided last
              last.Close() ]

    let final = descriptions (reopenedElsewhere github)
    Assert.True((final = List.distinct final), $"doubled, {why ()}")
    let missing = made |> List.filter (fun name -> not (List.contains name final || List.contains name decidedLater || risked.Contains name))
    Assert.True(missing.IsEmpty, $"%A{missing} lost, {why ()}")
    made.Length, final.Length

[<Fact>]
let ``two tabs, in any order of events, lose nothing they said was kept, and store nothing twice`` () =
    let seeds =
        match Environment.GetEnvironmentVariable "CHRONA_KEEPING_SEEDS" with
        | null | "" -> 25
        | text -> int text

    let results = [ 1..seeds ] |> List.map randomRun
    Assert.True(results |> List.sumBy fst > 10 * seeds)
    Assert.True(results |> List.sumBy snd > 5 * seeds)
