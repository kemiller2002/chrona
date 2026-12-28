/// Every stopped timer is held until the person saves or discards it, however
/// many there are: another one stopped, started or decided never takes its
/// place, and none counts as recorded before it is saved.
[<Xunit.Collection("AppEngine")>]
module Chrona.Tests.HeldTimerTests

open System
open Xunit
open Chrona.Domain
open Chrona.Domain.Diagnostics
open Chrona.Engine.App
open Chrona.Engine.App.ModelForms
open Chrona.Engine.App.Model
open Chrona.Engine.App.Update
open Chrona.Engine.App.UpdateDispatch
open Chrona.Tests.AppEngineFixture

/// A timer run from one instant to another, stopped and left as it is.
let private stopped (from: DateTimeOffset) (until: DateTimeOffset) (description: string) =
    [ from, ui "timerActivityType" activityType
      from, ui "timerProject" project
      from, ui "timerDescription" description
      from, ui "startTimer" ""
      until, ui "stopTimer" "" ]

let private recordedMinutes (model: Model) =
    model.Ledger.Activities |> Map.toList |> List.map snd |> List.filter Activity.consumesTime |> List.sumBy _.Minutes

let private save (at: DateTimeOffset) = [ at, ui "completePurpose" "Delivery"; at, ui "saveCompletion" "" ]

/// An hour of analysis and then ten minutes of a call, neither saved.
let private twoHeld = stopped (at 0.0) (at 60.0) "Analysis" @ stopped (at 70.0) (at 80.0) "Call"

[<Fact>]
let ``a second timer stopped while one is held leaves both to be saved, and all their time is recorded`` () =
    let model, _ = play (twoHeld @ save (at 81.0) @ save (at 82.0)) ready
    Assert.Equal(70, recordedMinutes model)
    Assert.True(model.Stopped.IsNone)

[<Fact>]
let ``each held timer is listed with its own time, and none of it counts as recorded`` () =
    let model, _ = play twoHeld ready
    let rows = itemsOf "heldTimers" model
    Assert.True(flagOf "severalTimers" model)
    Assert.Equal<string list>([ "10m"; "1h" ], rows |> List.map (field "duration"))
    Assert.Equal<string list>([ "Research · HelixNote · Call"; "Research · HelixNote · Analysis" ], rows |> List.map (field "title"))
    Assert.Equal<string list>([ "3:20 PM to 3:30 PM, not saved yet"; "2:10 PM to 3:10 PM, not saved yet" ], rows |> List.map (field "when"))
    // Every control names its own timer.
    Assert.Equal("Complete: Research · HelixNote · Analysis, 1h, stopped 3:10 PM", field "completeLabel" rows[1])
    Assert.Equal(4, rows |> List.collect (fun row -> [ field "completeLabel" row; field "discardLabel" row ]) |> List.distinct |> List.length)

    // Neither the ledger nor a total has it; the reminder says each length.
    Assert.Equal(0, recordedMinutes model)
    Assert.Equal("0m", textOf "dayTimerTotal" model)
    let reminder = itemsOf "obligations" model |> List.find (fun row -> field "id" row = "stopped-timer")
    Assert.Equal("2 stopped timers are waiting to be completed", field "title" reminder)
    Assert.StartsWith("10m, 1h: each is held", field "detail" reminder)

[<Fact>]
let ``choosing another held timer keeps what was typed for the first, and saving one leaves the other`` () =
    let model, _ = play (twoHeld @ [ at 81.0, ui "completePurpose" "Customer call" ]) ready
    let call, analysis = (let rows = itemsOf "heldTimers" model in field "id" rows[0], field "id" rows[1])

    let chosen, effects = update (ctxAt (at 82.0)) (keyed "completeHeld" analysis "") model
    Assert.Equal(60, chosen.Stopped.Value.TotalMinutes)
    Assert.Equal("", chosen.CompletionDraft.BusinessPurpose)
    Assert.Equal<Effect list>([ FocusControl "completion-title" ], effects)

    let saved, effects = play (save (at 83.0)) chosen
    Assert.Equal(60, recordedMinutes saved)
    Assert.Equal("Saved 1h of Analysis. 1 stopped timer is still held.", saved.Announcement)
    Assert.Equal(call, saved.Stopped.Value.Timer.TimerId)
    Assert.Equal("Customer call", saved.CompletionDraft.BusinessPurpose)
    Assert.Contains(FocusControl "completion-title", effects)
    Assert.False(flagOf "severalTimers" saved)

[<Fact>]
let ``discarding asks first, names the time, and drops only that timer`` () =
    let model, _ = play twoHeld ready
    let analysis = itemsOf "heldTimers" model |> List.item 1 |> field "id"

    let asked, effects = update (ctxAt (at 81.0)) (keyed "discardHeld" analysis "") model
    Assert.Equal<Effect list>([ FocusControl "confirm-discard" ], effects)
    Assert.Equal("Discard 1h of Research · HelixNote · Analysis? It will not be saved anywhere, and this cannot be undone.", itemsOf "discardQuestions" asked |> List.exactlyOne |> field "question")
    Assert.Equal(2, (itemsOf "heldTimers" asked).Length)

    let kept, effects = update (ctxAt (at 81.0)) (ui "discardHeldCancel" "") asked
    Assert.Equal<Effect list>([ FocusControl $"discard-{analysis}" ], effects)
    Assert.Equal(2, (itemsOf "heldTimers" kept).Length)
    // Confirmed without asking: nothing.
    Assert.Equal(2, (itemsOf "heldTimers" (fst (update (ctxAt (at 81.0)) (ui "discardHeldConfirmed" "") kept))).Length)

    let discarded, effects = update (ctxAt (at 82.0)) (ui "discardHeldConfirmed" "") asked
    Assert.Equal("Discarded 1h. It was not saved. 1 stopped timer is still held.", discarded.Announcement)
    Assert.Equal<string list>([ "10m" ], itemsOf "heldTimers" discarded |> List.map (field "duration"))
    Assert.Contains(FocusControl "completion-title", effects)
    Assert.Equal(0, recordedMinutes discarded)

    // The last one gone: focus goes to the timer.
    let last, effects = play [ at 83.0, ui "discardHeld" ""; at 83.0, ui "discardHeldConfirmed" "" ] discarded
    Assert.True(last.Stopped.IsNone)
    Assert.Contains(FocusControl "start-timer", effects)

[<Fact>]
let ``saving a held timer that overlaps recorded time is refused, says so, and keeps both held timers`` () =
    let model, _ = play (twoHeld @ [ at 90.0, ui "manualActivityType" activityType
                                     at 90.0, ui "manualProject" project
                                     at 90.0, ui "manualStartDate" "2026-10-08"
                                     at 90.0, ui "manualStartTime" "14:30"
                                     at 90.0, ui "manualEndTime" "14:45"
                                     at 90.0, ui "manualDescription" "Phone"
                                     at 90.0, ui "manualPurpose" "Delivery"
                                     at 90.0, ui "saveManual" "" ]) ready

    let analysis = itemsOf "heldTimers" model |> List.find (fun row -> field "duration" row = "1h")
    Assert.Equal("It overlaps \"Phone\", already recorded, so it cannot be saved as it is. Correct the recorded time first, or discard this timer.", field "overlap" analysis)
    Assert.Contains(itemsOf "obligations" model, fun row -> field "title" row = "Your stopped timer overlaps \"Phone\", already recorded")

    let refused, _ = play ((at 91.0, keyed "completeHeld" (field "id" analysis) "") :: save (at 91.0)) model
    Assert.Contains(refused.Problems[CompletionForm], (function OverlapsActivity _ -> true | _ -> false))
    Assert.Equal<string list>([ "10m"; "1h" ], itemsOf "heldTimers" refused |> List.map (field "duration"))
    Assert.Equal(15, recordedMinutes refused)

[<Fact>]
let ``save or discard pressed again for a timer that is gone does nothing to the next one`` () =
    let model, _ = play (twoHeld @ [ at 81.0, ui "completePurpose" "Customer call" ]) ready
    let rows = itemsOf "heldTimers" model
    let call, analysis = field "id" rows[0], field "id" rows[1]

    // The other one is ready to be saved too, so nothing else would stop it.
    let model, _ =
        play
            [ at 82.0, keyed "completeHeld" analysis ""
              at 82.0, ui "completePurpose" "Delivery"
              at 82.0, keyed "completeHeld" call "" ]
            model

    let twice, _ = play [ at 83.0, keyed "saveCompletion" call ""; at 83.0, keyed "saveCompletion" call "" ] model
    Assert.Equal(10, recordedMinutes twice)
    Assert.Equal(analysis, twice.Stopped.Value.Timer.TimerId)

    let twice, _ =
        play
            [ at 83.0, keyed "discardHeld" call ""
              at 83.0, keyed "discardHeldConfirmed" call ""
              at 83.0, keyed "discardHeldConfirmed" call ""
              at 83.0, keyed "discardHeld" analysis ""
              at 83.0, keyed "discardHeldConfirmed" call "" ]
            model

    Assert.Equal(analysis, twice.Stopped.Value.Timer.TimerId)
    // The page names the timer on each of those controls.
    Assert.Equal(analysis, itemsOf "completionActions" twice |> List.exactlyOne |> field "id")
    Assert.Equal(analysis, itemsOf "discardQuestions" twice |> List.exactlyOne |> field "id")

// ---- what is stored --------------------------------------------------------------------

let private shelfKey = TimerRecord.shelfKey "org-1" "person-1"
let private slotKey = TimerRecord.key "org-1" "person-1"

/// These steps on a page in a browser that keeps its timers: the page, and
/// what the browser holds.
let private keeping (steps: (DateTimeOffset * Msg) list) (held: Map<string, string>) (model: Model) =
    let model, _, held = playIn (fun _ _ -> ()) steps (model, held)
    model, held

let private okay (result: Result<'a, string>) = result |> Result.defaultWith failwith

let private shelfIn (held: Map<string, string>) = held[shelfKey] |> TimerRecord.decodeShelf |> okay

[<Fact>]
let ``the first entry is stored exactly as before, and every timer beside it in the new format`` () =
    let one, held = keeping (stopped (at 0.0) (at 60.0) "Analysis") Map.empty ready
    Assert.StartsWith("{\"actorId\":\"person-1\",\"chronaTimer\":1,", held[slotKey])
    Assert.Equal(TimerRecord.KeptStopped one.Stopped.Value.Timer, TimerRecord.decode held[slotKey] |> okay)

    // The running timer takes the entry an older Chrona reads; the other
    // entry has both, so an older tab that writes over the first costs nothing.
    let _, both = keeping (twoHeld |> List.truncate 9) Map.empty ready
    Assert.True(match TimerRecord.decode both[slotKey] with Ok(TimerRecord.KeptRunning _) -> true | _ -> false)
    let shelf = shelfIn both
    Assert.Equal<string list>([ "Call"; "Analysis" ], shelf.Timers |> List.choose (fun k -> (TimerRecord.timerOf k).Classification |> Option.map _.Description))
    Assert.Equal(shelf, TimerRecord.encodeShelf shelf |> TimerRecord.decodeShelf |> okay)

    // An older Chrona's only entry is read as it was, whoever wrote it.
    let read, _ = play [ at 61.0, TimerLoaded(slotKey, Some held[slotKey]) ] ready
    Assert.Equal(60, read.Stopped.Value.TotalMinutes)

[<Fact>]
let ``a kept timer that cannot be read never hides the others and is never written over`` () =
    let _, held = keeping twoHeld Map.empty ready
    let load (held: Map<string, string>) = [ at 85.0, TimerLoaded(shelfKey, held.TryFind shelfKey); at 85.0, TimerLoaded(slotKey, held.TryFind slotKey) ]

    // One entry of the list, from a newer Chrona: the first timer is still here.
    let analysis = (shelfIn held).Timers |> List.find (fun k -> (TimerRecord.timerOf k).Classification.Value.Description = "Analysis") |> TimerRecord.encode
    let broken = held.Add(shelfKey, held[shelfKey].Replace(analysis, analysis.Replace("\"zoneId\"", "\"zoneColour\"")))
    Assert.NotEqual<string>(held[shelfKey], broken[shelfKey])
    let model, after = keeping (load broken) broken ready
    Assert.Equal(10, model.Stopped.Value.TotalMinutes)
    Assert.Contains("could not be read", model.Announcement)
    let kept = shelfIn after
    Assert.Equal(1, kept.Unread.Length)
    Assert.Contains("zoneColour", kept.Unread.Head)

    // The whole of one entry: a page with no timer leaves it where it is, and
    // the next timer started moves it aside, never over it.
    let future = Map.ofList [ slotKey, "{\"chronaTimer\":9}" ]
    let idle, after = keeping (load future) future ready
    Assert.Equal<Map<string, string>>(future, after)
    let _, after = keeping [ for _, msg in chooseForTimer @ [ start, ui "startTimer" "" ] -> at 86.0, msg ] after idle
    Assert.Equal<string list>([ future[slotKey] ], (shelfIn after).Unread)

[<Fact>]
let ``at no moment between two writes is a held timer in neither entry`` () =
    let steps = twoHeld @ stopped (at 90.0) (at 120.0) "Review" @ save (at 121.0) @ save (at 122.0) @ save (at 123.0)

    let ids (held: Map<string, string>) =
        [ yield! held.TryFind slotKey |> Option.map (TimerRecord.decode >> okay >> TimerRecord.idOf) |> Option.toList
          yield! held.TryFind shelfKey |> Option.map (fun text -> (TimerRecord.decodeShelf text |> okay).Timers |> List.map TimerRecord.idOf) |> Option.defaultValue [] ]
        |> Set.ofList

    let wanted (model: Model) = UpdateHeldTimers.kept model |> List.map TimerRecord.idOf |> Set.ofList
    let mutable before = Map.empty

    let wrote (model: Model) (held: Map<string, string>) =
        Assert.True(Set.isSubset (Set.intersect (wanted model) (ids before)) (ids held))
        before <- held

    let last, _ =
        steps
        |> List.fold
            (fun (model, held) step ->
                let next, _, held = playIn wrote [ step ] (model, held)
                Assert.Equal<Set<string>>(wanted next, ids held)
                next, held)
            (ready, Map.empty)

    Assert.Equal(100, recordedMinutes last)

[<Fact>]
let ``a month read only to judge a kept timer, and not read, says nothing`` () =
    let reading month (model: Model) = { model with Announcement = "Before."; Store = { model.Store with Reading = [ month ] } }
    let told place month = (update (ctxAt start) (StoreReadFailed "No connection.") (reading month { ready with Place = place }) |> fst).Announcement
    Assert.Equal("Before.", told Places.Track (2026, 1))
    Assert.StartsWith("That month could not be read.", told (Places.Month(2026, 1)) (2026, 1))

[<Fact>]
let ``the next write waits for the browser's answer to the one before`` () =
    let writes effects = effects |> List.choose (function SaveTimer _ as write -> Some write | _ -> None)
    let answer model write = match write with SaveTimer(key, _, value, _) -> update (ctxAt (at 1.0)) (TimerSaved(key, value, Ok())) model | _ -> failwith "a write"
    let chosen, _ = play chooseForTimer ready |> fun (model, _) -> model, ()
    let model, effects = update (ctxAt start) (ui "startTimer" "") chosen
    let first = writes effects |> List.exactlyOne

    // Not answered: whatever else happens, nothing more is written.
    let model, effects = update (ctxAt (at 0.02)) (ui "pauseTimer" "") model
    Assert.Empty(writes effects)
    let model, effects = update (ctxAt (at 0.04)) (ui "resumeTimer" "") model
    Assert.Empty(writes effects)

    let _, effects = answer model first
    Assert.Single(writes effects) |> ignore

// ---- what is said ----------------------------------------------------------------------

[<Fact>]
let ``timers are said to be recovered when the page opens, and coming back says only what changed`` () =
    let page, held, first = (let model, _, held = playIn (fun _ _ -> ()) twoHeld (ready, Map.empty) in model, held, model.Stopped.Value.Timer.TimerId)
    let load (held: Map<string, string>) = [ at 85.0, PageReturned; at 85.0, TimerLoaded(shelfKey, held.TryFind shelfKey); at 85.0, TimerLoaded(slotKey, held.TryFind slotKey) ]

    let opened, held = keeping (List.tail (load held)) held ready
    Assert.StartsWith("Your 2 timers were recovered.", opened.Announcement)

    // Nothing changed: nothing is said, and the last words are not repeated.
    let returned, held = keeping (load held) held opened
    Assert.Equal("", returned.Announcement)

    // One discarded and another stopped there meanwhile.
    let _, there =
        keeping
            ([ at 90.0, keyed "discardHeld" first ""; at 90.0, keyed "discardHeldConfirmed" first "" ] @ stopped (at 91.0) (at 96.0) "Review")
            held
            page

    let told, _ = keeping (load there) there returned
    Assert.Equal("A timer stopped in another Chrona tab is held here too: 5m. A timer shown here was saved or discarded in another Chrona tab.", told.Announcement)

    // What the person just did is not talked over.
    let started, _ = keeping [ for _, msg in chooseForTimer @ [ start, ui "startTimer" "" ] -> at 97.0, msg ] there returned
    Assert.Equal("Timer started.", started.Announcement)
    Assert.Equal<string list>([ "5m"; "1h" ], itemsOf "heldTimers" started |> List.filter (fun row -> field "stopped" row = "True") |> List.map (field "duration"))
