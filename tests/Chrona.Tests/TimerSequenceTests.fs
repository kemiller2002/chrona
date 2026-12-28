/// Timers under any order of events: two devices (and two tabs of one
/// browser) start, pause, stop, save, discard, lose the connection, sync and
/// reload at random, and every minute timed is always in exactly one place.
/// Some runs add faults: a browser that will not write, saves GitHub refuses
/// for good or never answers, and tabs closed and opened again later. Then no
/// undecided timer is lost while a copy of it could be written, the page says
/// which are not kept, and none is recorded twice.
///
/// The expectation is reckoned apart from Chrona: the test keeps its own
/// clock readings of each timer and what the person decided about it.
/// Seeded, so a failure names the run that repeats it; under a minute.
module Chrona.Tests.TimerSequenceTests

open System
open Xunit
open Arca
open Chrona.Domain
open Chrona.Domain.Activity
open Chrona.Domain.Diagnostics
open Chrona.Engine.App
open Chrona.Engine.App.ModelPorts
open Chrona.Engine.App.Model
open Chrona.Engine.App.Update
open Chrona.Tests.StoreBrowserFixture
open Chrona.Tests.StoreDeviceFixture

/// Where the test believes a timer's time is.
type private Fate =
    | Active
    | Held
    /// The person saved it: recorded, waiting to be sent, or refused by the
    /// records and waiting for their decision; on which page.
    | Saved of page: int
    | Discarded
    /// Saved in one tab without a connection, then discarded in the other:
    /// recorded once with its time if the first tab lived to send it.
    | Contested
    /// The page said the browser did not keep it, or could not be told that
    /// it was discarded, and closed: it may be gone, or be found as it was.
    | Risked

type private Expected =
    { Home: int
      /// Seconds timed before the present run, and when that run began.
      Seconds: float
      Since: DateTimeOffset option
      Fate: Fate }

    member this.At(now: DateTimeOffset) =
        this.Seconds + (match this.Since with Some since -> (now - since).TotalSeconds | None -> 0.0)

    /// Nearest whole minute, a half rounding up.
    member this.Minutes = int (floor (this.Seconds / 60.0 + 0.5))

[<NoComparison; NoEquality>]
type private Page = { Browser: Browser; Device: Device; Home: int; Open: bool }

/// What a run did and came to.
type private Outcome =
    { Timers: int
      Recorded: int
      /// Refused by the records and waiting for the person at the end.
      Refused: int
      /// Told as not kept, and closed all the same.
      Risked: int
      /// Refused by GitHub for good, or never answered, and faults of storage.
      Faults: int }

let private timedBy (activities: Activity seq) =
    activities
    |> Seq.filter (fun a -> a.EntryMethod = EntryMethod.Timer && consumesTime a)
    |> Seq.collect (fun a -> a.Lineage |> List.map (fun timer -> timer, a.Minutes))
    |> Seq.groupBy fst
    |> Seq.map (fun (timer, parts) -> timer, parts |> Seq.sumBy snd)
    |> Map.ofSeq

let private ledger (device: Device) = device.Model.Ledger.Activities |> Map.toSeq |> Seq.map snd

let private activeId (model: Model) =
    match model.Timer with
    | Timer.Running timer
    | Timer.Paused timer -> Some timer.TimerId
    | Timer.Idle -> None

let private heldIds (model: Model) = UpdateHeldTimers.heldTimers model |> List.map UpdateHeldTimers.idOf

let private inConflict (device: Device) =
    device.Model.Store.Conflicts |> List.collect (fun case -> case.Request.Activities |> List.collect _.Lineage) |> List.distinct

/// One random run. `shared`: the two pages are tabs of one browser; else they
/// are two devices. `faulty`: the browser, GitHub and the tabs fail at times.
let private run (shared: bool) (faulty: bool) (seed: int) (steps: int) =
    let random = Random seed
    let github = InMemoryStore()
    let mutable now = start
    let mutable timers: Map<string, Expected> = Map.empty
    let mutable trail: string list = []

    let openPage (offline: bool) (browser: Browser) home =
        let device = Device(github, RepositoryVisibility.Private, "production", browser)
        device.Now <- now
        device.Offline <- offline
        device.Open()
        { Browser = browser; Device = device; Home = home; Open = true }

    let first = Browser()
    let pages = [| openPage false first 0; openPage false (if shared then first else Browser()) (if shared then 0 else 1) |]
    record pages[0].Device "08:00" "08:30" "Setup"
    pages[1].Device.Return()

    let fail (why: string) =
        failwith $"""seed {seed}, shared {shared}: {why}{Environment.NewLine}{String.Join(Environment.NewLine, List.rev trail)}"""

    let expect (condition: bool) (why: unit -> string) = if not condition then fail (why ())

    let mutable faults = 0
    // The browsers that refuse any write at random.
    let unsteady = Collections.Generic.HashSet<int>()
    let mutable risked = 0
    let change id (f: Expected -> Expected) = if timers[id].Fate <> Risked then timers <- timers.Add(id, f timers[id])

    let risk id =
        if timers[id].Fate <> Risked then
            risked <- risked + 1
            change id (fun e -> { e with Fate = Risked })

    /// A timer was decided where the browser would not write that it was: it
    /// may come back from what it holds, or go on in another tab.
    let untold (page: Page) id =
        let refusing = unsteady.Contains page.Home || page.Browser.Full(TimerRecord.shelfKey "org_acme" "github:583231")
        let named = page.Browser.Storage.Values |> Seq.exists (fun text -> text.Contains(id: string))
        let shown (other: Page) = other.Open && UpdateHeldTimers.kept other.Device.Model @ other.Device.Model.SavingTimers |> List.exists (TimerRecord.idOf >> (=) id)


        let told =
            match page.Browser.Storage.TryGetValue(TimerRecord.shelfKey "org_acme" "github:583231") with
            | true, text -> TimerRecord.decodeShelf text |> Result.exists (fun shelf -> List.contains id shelf.Settled)
            | _ -> false

        if refusing && not told && (named || shared && Seq.exists shown pages) then
            risk id

    /// The timers a page says the browser does not have.
    let notKept (page: Page) = UpdateTimerKeeping.notKept page.Device.Model |> List.map TimerRecord.idOf

    /// Whether GitHub has this timer's time, as a device that saw none of it
    /// reads there.
    let stored id = (timedBy (ledger (openPage false (Browser()) 9).Device)).ContainsKey id

    /// The page closes. What it said was not kept may go with it.
    let shut index =
        notKept pages[index] |> List.iter risk
        pages[index].Device.Close()
        pages[index] <- { pages[index] with Open = false }

    let close (at: DateTimeOffset) (e: Expected) = { e with Seconds = e.At at; Since = None }

    /// What the page shows after an action is what the test expects of it.
    let check (index: int) =
        let page = pages[index]
        let device = page.Device
        let model = device.Model
        let held = UpdateHeldTimers.heldTimers model |> List.map (fun h -> UpdateHeldTimers.idOf h, h.Stopped.TotalMinutes) |> Map.ofList
        let recorded = timedBy (ledger device)

        for KeyValue(id, minutes) in recorded do
            let expected = timers[id]
            // Recorded only when saved, once, and with exactly its time.
            expect (expected.Fate.IsSaved || expected.Fate = Contested || expected.Fate = Risked) (fun () -> $"{id} is recorded but {expected.Fate}")
            expect (expected.Fate = Risked || minutes = expected.Minutes) (fun () -> $"{id} recorded {minutes}, timed {expected.Minutes}")

        for KeyValue(id, minutes) in held do
            let expected = timers[id]
            expect (expected.Fate = Risked || minutes = expected.Minutes) (fun () -> $"{id} holds {minutes}, timed {expected.Minutes}")
            expect (not (recorded.ContainsKey id)) (fun () -> $"{id} is held and recorded")

        // The page's list shows each held timer with its duration.
        let shown =
            match Project.project model |> Map.ofList |> Map.find "heldTimers" with
            | Chrona.Engine.View.Items rows ->
                rows
                |> List.map Map.ofList
                |> List.filter (fun row -> row["stopped"] = Chrona.Engine.View.Flag true)
                |> List.map (fun row -> row["id"], row["duration"])
            | other -> fail $"%A{other}"

        let wanted = held |> Map.toList |> List.map (fun (id, minutes) -> Chrona.Engine.View.Text id, Chrona.Engine.View.Text(Format.minutes minutes))
        expect (List.sort shown = List.sort wanted) (fun () -> $"shows %A{shown}, not %A{wanted}")

        // Every timer of this device that is not decided is on the page.
        if not shared then
            for KeyValue(id, expected) in timers do
                if expected.Home = page.Home then
                    match expected.Fate with
                    | Active -> expect (activeId model = Some id) (fun () -> $"{id} is no longer timed")
                    | Held -> expect (held.ContainsKey id) (fun () -> $"{id} is no longer held")
                    | Saved _ ->
                        // A page opened offline shows the records as last read:
                        // what was stored since shows once it is online again.
                        expect
                            (recorded.ContainsKey id
                             || List.contains id (inConflict device)
                             || model.Store.Failure.IsSome
                             || device.Offline && stored id)
                            (fun () -> $"{id} was saved and is nowhere")
                    | Discarded
                    | Contested -> expect (not (held.ContainsKey id)) (fun () -> $"{id} came back")
                    | Risked -> ()

    let returned index =
        pages[index].Device.Now <- now
        pages[index].Device.Return()

    let reopen index =
        pages[index] <- openPage pages[index].Device.Offline pages[index].Browser pages[index].Home

        // A change saved in a tab the browser keeps nothing for goes with
        // the page; the timer it came from is then held again. Not so where
        // the other tab saved it too, or GitHub has it and did not say so.
        if shared then
            for id in heldIds pages[index].Device.Model do
                if timers[id].Fate = Saved index then
                    if (UpdateTimerKeeping.unsentTimers pages[1 - index].Device.Model).Contains id then
                        change id (fun e -> { e with Fate = Saved(1 - index) })
                    elif not (stored id) then
                        change id (fun e -> { e with Fate = Held })

    /// Something goes wrong, or is right again, on this page.
    let fault (index: int) (say: string -> unit) =
        let page = pages[index]
        let device = page.Device
        faults <- faults + 1

        match random.Next 7 with
        | 0
        | 1 ->
            let slot key = key = TimerRecord.key "org_acme" "github:583231"
            let full, name = [| (fun _ -> true), "nothing"; slot, "not the first entry"; (slot >> not), "not the second entry"; (fun _ -> false), "all" |][min 3 (random.Next 10)]
            say $"the browser keeps {name}"
            page.Browser.Full <- full
            unsteady.Remove page.Home |> ignore

            if name = "all" then
                for i in 0..1 do
                    if pages[i].Open && obj.ReferenceEquals(pages[i].Browser, page.Browser) then
                        returned i
                        expect (notKept pages[i]).IsEmpty (fun () -> $"page {i} still says %A{notKept pages[i]} is not kept")
        | 2 ->
            say (if device.Forbidding.IsSome then "may write to GitHub" else "may not write to GitHub")
            device.Forbidding <- (if device.Forbidding.IsSome then None else Some(StorageFailure.Refused WriteRefusal.ReadOnlyAccess))
        | 3 ->
            match random.Next 3 with
            | 0 ->
                say "the next answer is lost"
                device.DropNextAnswer()
            | 1 ->
                say "the next answer is lost, with the connection"
                device.DisconnectDuringNextCommit()
            | _ ->
                say "the next change is lost, with the connection"
                device.LoseNextCommit()
        | 5 ->
            say "the browser refuses now and then"
            unsteady.Add page.Home |> ignore
            page.Browser.Full <- fun _ -> random.Next 3 = 0
        | 4 ->
            say "the session is renewed"
            device.Send(IdentityChanged(ModelForms.SignedInAs octocat))
        | _ ->
            say "close"
            shut index

    let act (index: int) =
        let page = pages[index]
        let device = page.Device
        // Going to another tab shows it, which catches it up.
        if shared then returned index
        device.Now <- now
        let model = device.Model
        let say (what: string) = trail <- $"""{now.ToString "HH:mm:ss"} page {index}: {what}""" :: trail
        let ready = model.Store.Failure.IsNone && not model.Store.Opening

        match (if faulty && random.Next 5 = 0 then 100 else random.Next 12) with
        | 100 -> fault index say
        | 0
        | 1
        | 2 when ready && (activeId model).IsNone ->
            say "start"
            device.Ui("timerActivityType", activityType device.Model)
            device.Ui("timerProject", project device.Model)
            device.Ui("timerDescription", $"Timer {timers.Count}")
            device.Ui("startTimer", "")

            match activeId device.Model with
            | Some id -> timers <- timers.Add(id, { Home = page.Home; Seconds = 0.0; Since = Some now; Fate = Active })
            | None -> fail "the timer did not start"
        | 0
        | 1
        | 2 when (activeId model).IsSome ->
            let id = (activeId model).Value
            say $"stop {id}"
            device.Ui("stopTimer", "")
            change id (close now)
            change id (fun e -> { e with Fate = (if e.Minutes = 0 then Discarded else Held) })
        | 3 when (activeId model).IsSome ->
            let id = (activeId model).Value

            match model.Timer with
            | Timer.Running _ ->
                say $"pause {id}"
                device.Ui("pauseTimer", "")
                change id (close now)
            | _ ->
                say $"resume {id}"
                device.Ui("resumeTimer", "")
                change id (fun e -> { e with Since = Some now })
        | 4
        | 5
        | 6 when ready && not (heldIds model).IsEmpty ->
            let id = (heldIds model)[random.Next (heldIds model).Length]
            say $"save {id}"
            device.Ui("completeHeld", id, "")
            device.Ui("completePurpose", "Delivery")
            device.Send(Ui("confirmLongTimer", None, "", Some true))
            device.Ui("saveCompletion", "")

            if List.contains id (heldIds device.Model) then
                // Refused only for time already recorded; it stays held.
                expect
                    (device.Model.Problems[CompletionForm] |> List.forall (function OverlapsActivity _ -> true | _ -> false))
                    (fun () -> $"{id} was refused: %A{device.Model.Problems[CompletionForm]}")
            else
                change id (fun e -> { e with Fate = Saved index })
                if shared then untold page id
        | 7 when ready && not (heldIds model).IsEmpty ->
            let id = (heldIds model)[random.Next (heldIds model).Length]
            say $"discard {id}"
            device.Ui("discardHeld", id, "")
            device.Ui("discardHeldConfirmed", "")
            change id (fun e -> { e with Fate = (if shared && e.Fate.IsSaved then Contested else Discarded) })
            untold page id
        | 8 ->
            say (if device.Offline then "online" else "offline")
            device.Offline <- not device.Offline
            device.Wake()
        | 9 ->
            say "reload"
            shut index
            reopen index
        | 10 when
            ready
            && not model.Store.Conflicts.IsEmpty
            && UpdateResolving.retriable model.Store.Conflicts.Head.Divergences
            && random.Next 3 > 0
            ->
            say $"try {model.Store.Conflicts.Head.Id} again"
            device.Ui("retryChange", model.Store.Conflicts.Head.Id, "")
        | 10 when ready && not model.Store.Conflicts.IsEmpty ->
            // Refused by the records: the person keeps what is stored.
            let case = model.Store.Conflicts.Head
            let ids = case.Request.Activities |> List.collect _.Lineage |> List.distinct
            say $"""keep what is stored over {String.Join(",", ids)}"""
            device.Ui("keepStored", case.Id, "")
            // Refused because the other tab's save of it was stored: that stands.
            for id in ids do
                if not (stored id) then
                    let other = pages[1 - index].Device.Model
                    let elsewhere = shared && (UpdateTimerKeeping.unsentTimers other).Contains id
                    change id (fun e -> { e with Fate = (if elsewhere then Contested else Discarded) })
                    untold page id
        | _ ->
            say "sync"
            device.Wake()
            returned index

    for _ in 1..steps do
        now <- now.AddSeconds(float (random.Next(5, 25 * 60)))
        let index = random.Next 2

        if pages[index].Open then
            act index
        else
            trail <- $"""{now.ToString "HH:mm:ss"} page {index}: open""" :: trail
            reopen index

        // A tab has a timer as it was before the other one's change, which
        // the browser would not pass on, as that one says: either may go on.
        if shared && pages[0].Open && pages[1].Open then
            for one in 0..1 do
                let other = UpdateHeldTimers.kept pages[1 - one].Device.Model |> List.map TimerRecord.idOf
                notKept pages[one] |> List.filter (fun id -> List.contains id other) |> List.iter risk

        if pages[index].Open then check index

    // Nothing fails any more, and what GitHub refused is tried again.
    if faulty then
        for index in 0..1 do
            pages[index].Browser.Full <- fun _ -> false
            if not pages[index].Open then reopen index
            pages[index].Device.Forbidding <- None

        for _ in 1..3 do
            for index in 0..1 do
                pages[index].Device.Offline <- false
                pages[index].Device.Wake()
                returned index
                expect (notKept pages[index]).IsEmpty (fun () -> $"page {index} still says %A{notKept pages[index]} is not kept")

                for case in pages[index].Device.Model.Store.Conflicts do
                    if UpdateResolving.retriable case.Divergences then pages[index].Device.Ui("retryChange", case.Id, "")

    // Everyone online again, every change sent, every page reloaded.
    for _ in 1..3 do
        for index in 0..1 do
            pages[index].Device.Offline <- false
            pages[index].Device.Wake()
            returned index

    for page in pages do
        page.Device.Close()

    for index in 0..1 do
        trail <- $"end: page {index} reloaded" :: trail
        pages[index] <- openPage false pages[index].Browser pages[index].Home
        pages[index].Device.Wake()

    for index in 0..1 do
        returned index
        check index

    // A device that saw none of it reads what is stored: each saved timer's
    // time once, nothing else, and no two entries over each other.
    let reader = openPage false (Browser()) 9
    let final = timedBy (ledger reader.Device)
    let waiting = pages |> Seq.collect (fun page -> UpdateHeldTimers.kept page.Device.Model) |> Seq.map TimerRecord.idOf |> Set.ofSeq

    // A tab closed before its change was stored: the timer is held again.
    if shared then
        for id in waiting do
            if timers[id].Fate.IsSaved then change id (fun e -> { e with Fate = Held })

    let refused = pages |> Seq.collect (fun page -> inConflict page.Device) |> Seq.filter (final.ContainsKey >> not) |> Set.ofSeq

    let saved = timers |> Map.toSeq |> Seq.filter (fun (id, e) -> e.Fate.IsSaved && not (refused.Contains id)) |> Seq.sumBy (fun (_, e) -> e.Minutes)
    let recorded = final |> Map.toSeq |> Seq.filter (fun (id, _) -> timers[id].Fate <> Contested && timers[id].Fate <> Risked) |> Seq.sumBy snd
    expect (recorded = saved) (fun () -> $"{recorded} minutes stored, {saved} saved")

    let spans =
        ledger reader.Device |> Seq.filter consumesTime |> Seq.choose interval |> Seq.sortBy fst |> List.ofSeq

    expect (spans |> List.pairwise |> List.forall (fun ((_, finish), (next, _)) -> finish <= next)) (fun () -> "stored entries overlap")

    // And what is not saved is still on its device, each timer once.
    let waiting = waiting |> Set.filter (fun id -> timers[id].Fate <> Risked)
    let undecided = timers |> Map.filter (fun _ e -> e.Fate = Active || e.Fate = Held) |> Map.keys |> Set.ofSeq
    expect (waiting = undecided) (fun () -> $"kept %A{waiting}, undecided %A{undecided}")

    { Timers = timers.Count
      Recorded = recorded
      Refused = refused.Count
      Risked = risked
      Faults = faults }

let private many (shared: bool) (faulty: bool) (seeds: int seq) (steps: int) =
    let results = seeds |> Seq.map (fun seed -> run shared faulty seed steps) |> List.ofSeq
    // The runs did exercise timers, and some time was saved.
    Assert.True(results |> List.sumBy _.Timers > 3 * results.Length)
    Assert.True(results |> List.sumBy _.Recorded > 0)
    Assert.Equal(faulty, results |> List.sumBy _.Faults > 0)
    Assert.True(faulty || results |> List.forall (fun result -> result.Risked = 0))
    results

[<Fact>]
let ``two devices, in any order of events, neither lose nor double a minute`` () =
    let results = many false false [ 1..60 ] 40
    // Some runs met the records refusing a save made meanwhile elsewhere.
    Assert.True(results |> List.exists (fun result -> result.Refused > 0))

[<Fact>]
let ``two tabs of one browser, in any order of events, neither lose nor double a minute`` () =
    // 5047: one timer saved in both tabs without a connection.
    many true false (5047 :: [ 1001..1040 ]) 45 |> ignore

[<Theory>]
[<InlineData(false, 2001)>]
[<InlineData(true, 3001)>]
let ``with storage, saves and tabs failing, no undecided timer is lost while it could be kept, and none is recorded twice`` (shared: bool) (first: int) =
    let results = many shared true [ first .. first + 39 ] 50
    // Most is kept all the same: what a page said it could not keep is rare.
    Assert.True(results |> List.exists (fun result -> result.Risked > 0))
    let risked, timers = results |> List.sumBy _.Risked, results |> List.sumBy _.Timers
    Assert.True(risked < timers / 4, $"{risked} of {timers} timers were not kept")
