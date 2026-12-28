/// The device's timers (WI-0055): where this device keeps them, a kept timer
/// recovered explicitly with its elapsed time (10.2), and what the browser's
/// tabs kept meanwhile taken over rather than overwritten.
module Chrona.Engine.App.UpdateDeviceTimer

open System
open Chrona.Domain
open Chrona.Domain.Diagnostics
open Chrona.Domain.Time
open Chrona.Domain.Activity
open Chrona.Engine.App.ModelPorts
open Chrona.Engine.App.ModelForms
open Chrona.Engine.App.Model
open Chrona.Engine.App.Update
open Chrona.Engine.App.UpdateCommands
open Chrona.Engine.App.UpdateHeldTimers
open Chrona.Engine.App.UpdateTimerKeeping
open Chrona.Engine.App.UpdateRecording
open Chrona.Engine.App.UpdateCorrections
open Chrona.Engine.App.UpdateReports
open Chrona.Engine.App.UpdatePlaces
open Chrona.Engine.App.UpdatePeriods
open Chrona.Engine.App.UpdateCandidates
open Chrona.Engine.App.UpdateMembers
open Chrona.Engine.App.UpdateResolving
open Chrona.Engine.App.UpdateEvents

/// Whether this device keeps an active or stopped timer for the person (WI-0055).
let hasKeptTimer (model: Model) = not (kept model).IsEmpty

/// Reading everything this device keeps of the person's timers: the first
/// entry last, when both are taken in together.
let internal loadTimers (model: Model) = [ LoadTimer(shelfKey model); LoadTimer(timerKey model) ]

/// Whether someone is working here whose timer this device keeps.
let internal keepsTimers (model: Model) =
    match model.Identity.Mode with
    | SignedInMode
    | LocalOnly -> true
    | _ -> false

/// The records cannot be opened (offline at startup, for example), but the
/// person's own timer on this device keeps working.
let internal offlineTimer (model: Model) =
    model.Identity.Mode = SignedInMode
    && model.Store.Failure.IsSome
    && hasKeptTimer model

// ---- decided, or on its way ----------------------------------------------------------

let private ids = List.map TimerRecord.idOf

let private decided (now: string list) (model: Model) =
    { model with
        SettledTimers = now @ (model.SettledTimers |> List.except now)
        SavingTimers = model.SavingTimers |> List.filter (fun timer -> not (List.contains (TimerRecord.idOf timer) now)) }

/// Timers this page let go are remembered: one discarded, or stopped too soon
/// to count, as decided; one saved as on its way, until GitHub has it or the
/// person sets the refused change aside. A deployment that stores nothing has
/// it at once. Handed to another tab, it is on its way still.
let private remembering (msg: Msg) (before: Model) (model: Model) =
    let unsent = if model.Store.Kind = InMemory then Set.empty else unsentTimers model

    let over =
        match msg with
        | StoreAnswered(_, Committed)
        | Ui(("keepStored" | "redoChange"), _, _, _) -> Set.difference (unsentTimers before) (unsentTimers model) |> Set.toList
        | _ -> []

    let here = ids (kept model) @ ids model.SavingTimers @ model.SettledTimers
    // Only the person decides about a timer: one missing for any other reason
    // is not one that was decided.
    let gone =
        match msg with
        | Ui _ -> kept before |> List.filter (fun timer -> not (List.contains (TimerRecord.idOf timer) here))
        | _ -> []

    let saving, settled = gone |> List.partition (fun timer -> unsent.Contains(TimerRecord.idOf timer))
    decided (ids settled @ over |> List.distinct) { model with SavingTimers = model.SavingTimers @ saving }

/// Whether two models are the same person's work in the same organization.
let private sameDesk (before: Model) (model: Model) =
    keepsTimers before && keepsTimers model && timerKey before = timerKey model

/// The page after a message, with its timers in order: where it has no active
/// one, one another tab left active is this page's to pause and stop.
let internal ordered (msg: Msg) (before: Model) (model: Model) =
    if not (sameDesk before model) then
        model, []
    else
        let model = remembering msg before model
        if model.Timer = Timer.Idle && not model.OtherTimers.IsEmpty then arrange (kept model) model else model, []

/// The device keeps the person's timers whenever they change, under their own
/// keys; a different person or organization is never written for, and has
/// theirs read instead. Signing out without keeping them leaves nothing
/// behind but what could not be read.
let internal keeping (msg: Msg) (before: Model) (model: Model) (effects: Effect list) =
    let signingOut =
        List.contains SignOut effects
        && not (effects |> List.exists (function LeaveDevice(KeptUnsent, _) -> true | _ -> false))

    if signingOut && keepsTimers before then
        model, forgetting before @ effects
    elif sameDesk before model then
        let model, writes = keep msg model
        model, effects @ writes
    elif keepsTimers model then
        { model with TimerKeeping = nothingKept }, effects @ (loadTimers model |> List.filter (fun load -> not (List.contains load effects)))
    else
        model, effects

// ---- recovering ------------------------------------------------------------------------

let private unreadNotes (texts: string list) =
    let zoneUnknown text = TimerRecord.decode text |> Result.isOk

    [ if texts |> List.exists (zoneUnknown >> not) then
          "A timer kept in this browser could not be read. It was left as it is."
      if texts |> List.exists zoneUnknown then
          "A stopped timer kept in this browser names an unknown time zone. It was left as it is." ]

/// What the page found kept when it opened, in words.
let private recovered (model: Model) =
    let minutes timer = Format.minutes (Timer.elapsedMinutes model.Now (TimerRecord.timerOf timer))
    let held = heldTimers model |> List.map (fun h -> Format.minutes h.Stopped.TotalMinutes)

    match kept model with
    | [] -> []
    | [ TimerRecord.KeptRunning _ as timer ] -> [ $"Your timer was recovered and is still running: {minutes timer} so far." ]
    | [ TimerRecord.KeptPaused _ as timer ] -> [ $"Your paused timer was recovered: {minutes timer} so far." ]
    | [ TimerRecord.KeptStopped _ ] -> [ $"Your stopped timer was recovered: {held.Head} held. Complete the record to save it." ]
    | many ->
        [ $"Your {many.Length} timers were recovered."
          for timer in many do
              match timer with
              | TimerRecord.KeptRunning _ -> $"One is still running: {minutes timer} so far."
              | TimerRecord.KeptPaused _ -> $"One is paused: {minutes timer} so far."
              | TimerRecord.KeptStopped _ -> ()
          if not held.IsEmpty then
              $"""Stopped and held: {String.Join(", ", held)}.""" ]

/// What the other tabs changed since, in words: only that.
let private changes (back: string list) (before: Model) (model: Model) =
    let had = kept before |> List.map (fun timer -> TimerRecord.idOf timer, timer) |> Map.ofList
    let minutes timer = Format.minutes (Timer.elapsedMinutes model.Now (TimerRecord.timerOf timer))
    let stopped = function TimerRecord.KeptStopped _ -> true | _ -> false
    let isNew timer = not (had.ContainsKey(TimerRecord.idOf timer))
    let again, others = kept model |> List.filter isNew |> List.partition (fun timer -> List.contains (TimerRecord.idOf timer) back)
    let held, active = others |> List.partition stopped

    let ended =
        kept model |> List.filter (fun timer -> stopped timer && (had.TryFind(TimerRecord.idOf timer) |> Option.exists (stopped >> not)))

    let each = List.map minutes >> fun minutes -> String.Join(", ", (minutes: string list))

    [ if not ended.IsEmpty then $"Your timer was stopped in another Chrona tab: {each ended} held."
      match held with
      | [] -> ()
      | [ _ ] -> $"A timer stopped in another Chrona tab is held here too: {each held}."
      | _ -> $"{held.Length} timers stopped in another Chrona tab are held here too: {each held}."
      if not active.IsEmpty then $"A timer started in another Chrona tab is shown here too: {each active} so far."
      if not again.IsEmpty then $"A saved timer did not reach GitHub, so it is held here again: {each again}." ]

/// What the page says when the records first open.
[<Literal>]
let internal RecordsOpen = "Your records are open."

/// Said now, and again when the records open; with the records, when they
/// opened just before. What the person just did is not talked over: what the
/// timers became is on the page.
let private say (opening: bool) (notes: string list) (model: Model) =
    match String.Join(" ", notes) with
    | "" -> model
    | note ->
        { model with
            Announcement =
                if model.Announcement.StartsWith RecordsOpen then $"{RecordsOpen} {note}"
                elif opening || model.Announcement = "" then note
                else model.Announcement
            TimerNote = if model.Store.Opening then Some note else None }

/// The timers whose time is recorded (each entry names the timer it came
/// from), by this Chrona or an older one. Known once it is known what this
/// tab only has on its way, which the records on the page include.
let private recordedTimers (model: Model) =
    if model.Store.Kind = InMemory || model.QueueRead then
        model.Ledger.Activities
        |> Map.toList
        |> List.map snd
        |> List.filter (fun a -> a.EntryMethod = EntryMethod.Timer && a.ActorId = model.Session.ActorId)
        |> List.collect _.Lineage
        |> Set.ofList
        |> fun recorded -> Set.difference recorded (unsentTimers model)
    else
        Set.empty

/// Whether this tab keeps and sends the browser's unsent changes, so a saved
/// timer in none of them is on its way nowhere.
let private sendsForAll (model: Model) =
    model.QueueRead && model.Store.Kind <> InMemory && model.Store.Sync.Holder = HeldHere && canWork model

/// Timers found in the browser joined with this page's: none is dropped for
/// another, of one timer the copy further along stays, one that was decided
/// or is recorded is let go, and a saved one that nobody sends is held again.
let private joined (opening: bool) (found: TimerRecord.Shelf) (model: Model) =
    let recorded = recordedTimers model
    let unsent = unsentTimers model
    let further a b = if TimerRecord.progress b > TimerRecord.progress a then b else a
    let furthest timers = timers |> List.groupBy TimerRecord.idOf |> List.map (snd >> List.reduce further)
    let isIn (these: string list) timer = List.contains (TimerRecord.idOf timer) these

    let already =
        kept model @ model.SavingTimers @ found.Timers @ found.Saving |> ids |> List.distinct |> List.filter recorded.Contains

    let settled = already @ (model.SettledTimers @ (found.Settled |> List.except model.SettledTimers) |> List.except already)
    // One in a change of this tab's is on its way, though an entry the
    // browser would not write over still has it as held.
    let sent = kept model @ found.Timers |> List.filter (isIn (Set.toList unsent))
    let saving = model.SavingTimers @ found.Saving @ sent |> List.filter (isIn settled >> not) |> furthest

    let back, saving =
        if sendsForAll model then
            saving |> List.partition (fun timer -> not (unsent.Contains(TimerRecord.idOf timer)))
        else
            [], saving

    let shown, unknown =
        found.Timers @ back |> List.filter (isIn (settled @ ids saving) >> not) |> List.partition readable

    let mine = kept model |> List.filter (isIn (settled @ ids saving) >> not)
    let unread = model.UnreadTimers @ (found.Unread @ List.map TimerRecord.encode unknown |> List.distinct |> List.except model.UnreadTimers)

    let next, effects =
        arrange (furthest (mine @ shown)) { model with SettledTimers = settled; SavingTimers = saving; UnreadTimers = unread }

    let here = ids (kept model @ found.Timers)

    let letGo =
        [ if already |> List.exists (fun id -> List.contains id here) then
              "A timer kept here was already saved, so it is no longer held."
          if not opening && ids (kept model) |> List.exists (fun id -> List.contains id settled && not (List.contains id already)) then
              "A timer shown here was saved or discarded in another Chrona tab." ]

    let notes =
        if opening then
            unreadNotes unread @ recovered next @ letGo
        else
            unreadNotes (List.except model.UnreadTimers unread) @ changes (ids back) model next @ letGo

    say opening notes next, effects

/// The records, or where this tab's changes stand, moved: saved timers that
/// are recorded now are let go, and those on their way nowhere held again.
let internal tended (model: Model) =
    if keepsTimers model then joined false TimerRecord.emptyShelf model else model, []

/// What a kept text holds. Kept texts an earlier Chrona could not read are
/// tried again.
let private contents (isShelf: bool) (text: string option) : TimerRecord.Shelf =
    match text with
    | None -> TimerRecord.emptyShelf
    | Some text when isShelf ->
        match TimerRecord.decodeShelf text with
        | Error _ -> { TimerRecord.emptyShelf with Unread = [ text ] }
        | Ok found ->
            let again = found.Unread |> List.map (fun text -> text, TimerRecord.decode text)

            { found with
                Timers = found.Timers @ (again |> List.choose (snd >> Result.toOption))
                Unread = again |> List.choose (function text, Error _ -> Some text | _ -> None) }
    | Some text ->
        match TimerRecord.decode text with
        | Error _ -> { TimerRecord.emptyShelf with Unread = [ text ] }
        | Ok timer -> { TimerRecord.emptyShelf with Timers = [ timer ] }

let private isKey (key: string) (model: Model) = keepsTimers model && (key = timerKey model || key = shelfKey model)

/// Another tab's timers, where this page was about to write or what it relied
/// on: joined with this page's, and kept again with them.
let internal timerFound (key: string) (value: string option) (model: Model) =
    if isKey key model then
        { model with TimerKeeping = { model.TimerKeeping with Asked = None } }
        |> holds key value
        |> joined false (contents (key = shelfKey model) value)
    else
        model, []

/// What was written over all the same is joined too; the write is answered next.
let internal timerReplaced (key: string) (value: string option) (model: Model) =
    if isKey key model then joined false (contents (key = shelfKey model) value) model else model, []

/// What the browser kept for the person (10.2): recovered explicitly, never
/// silently discarded, and never over a timer already here. The second entry
/// waits for the first.
let internal timerLoaded (key: string) (value: string option) (model: Model) =
    if not (isKey key model) then
        model, []
    elif key = shelfKey model then
        let model = holds key value model
        { model with TimerKeeping = { model.TimerKeeping with Reading = true } }, []
    else
        let shelf = if model.TimerKeeping.Reading then contents true model.TimerKeeping.Shelf else TimerRecord.emptyShelf
        let slot = contents false value
        let opening = not model.TimerKeeping.Read
        let model = holds key value model

        joined
            opening
            { shelf with
                Timers = slot.Timers @ shelf.Timers
                Unread = slot.Unread @ shelf.Unread |> List.distinct }
            { model with TimerKeeping = { model.TimerKeeping with Read = true; Reading = false } }
