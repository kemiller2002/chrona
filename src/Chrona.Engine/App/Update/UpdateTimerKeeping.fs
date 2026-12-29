/// Keeping the person's timers in this browser (WI-0055), which may refuse
/// (its storage is full, or blocked) and which other tabs write to as well.
/// One entry is written at a time, and the next only once the browser has
/// answered: the only stored copy of a timer is never written over before
/// another is kept, and what could not be kept is known, and said.
module Chrona.Engine.App.UpdateTimerKeeping

open System
open Chrona.Domain
open Chrona.Domain.Activity
open Chrona.Engine.App.ModelPorts
open Chrona.Engine.App.ModelForms
open Chrona.Engine.App.Model
open Chrona.Engine.App.Update
open Chrona.Engine.App.UpdateHeldTimers

/// Where this device keeps the person's timer.
let internal timerKey (model: Model) =
    TimerRecord.key model.Session.OrganizationId model.Session.ActorId

/// Where it keeps all of them.
let internal shelfKey (model: Model) =
    TimerRecord.shelfKey model.Session.OrganizationId model.Session.ActorId

/// The timers whose time a request records.
let internal timersOf (request: StoreRequest) =
    request.Activities
    |> List.filter (fun a -> a.Revision = 1 && a.EntryMethod = EntryMethod.Timer)
    |> List.collect _.Lineage

/// This page's changes that GitHub does not have, on their way or refused and
/// waiting for the person: those this browser stored, which outlive the page,
/// and those it did not (yet).
let private unsentChanges (model: Model) =
    model.Store.Pending @ (model.Store.Conflicts |> List.map _.Request)
    |> List.partition (fun request -> model.Store.Kept.Contains request.CommitId)

let private timersIn (requests: StoreRequest list) = requests |> List.collect timersOf |> Set.ofList

/// The timers in this page's changes that are not stored on GitHub.
let unsentTimers (model: Model) =
    let kept, inPage = unsentChanges model
    timersIn (kept @ inPage)

// ---- what the browser holds ------------------------------------------------------

let private read (decode: string -> Codec.Decoded<'a>) (text: string option) = text |> Option.bind (decode >> Result.toOption)

let private slotOf (keeping: TimerKeeping) = read TimerRecord.decode keeping.Slot

let private shelfOf (keeping: TimerKeeping) =
    read TimerRecord.decodeShelf keeping.Shelf |> Option.defaultValue TimerRecord.emptyShelf

/// An entry's whole text, where this Chrona cannot read it.
let private unreadable (decode: string -> Codec.Decoded<'a>) (text: string option) =
    text |> Option.filter (decode >> Result.isError) |> Option.toList

let private unreadIn (keeping: TimerKeeping) =
    unreadable TimerRecord.decode keeping.Slot @ unreadable TimerRecord.decodeShelf keeping.Shelf @ (shelfOf keeping).Unread

/// How far the furthest copy the browser holds of a timer has come.
let private reached (keeping: TimerKeeping) =
    let shelf = shelfOf keeping
    // A text set aside for its unknown zone is still that timer's copy.
    let aside = shelf.Unread |> List.choose (TimerRecord.decode >> Result.toOption)

    let copies =
        Option.toList (slotOf keeping) @ shelf.Timers @ shelf.Saving @ aside
        |> List.groupBy TimerRecord.idOf
        |> List.map (fun (id, copies) -> id, copies |> List.map TimerRecord.progress |> List.max)
        |> Map.ofList

    copies.TryFind

let private undecided (model: Model) = kept model @ model.SavingTimers

/// What the second entry should list: the timers the person has, with those
/// saved in a change only this page has, which every tab may show as held
/// (its entries are the same ones, so saved twice they are stored once); and
/// those saved in a change the browser keeps, or another tab took over.
let private listed (model: Model) =
    let unsent =
        // Being stored now: should the page die first, a timer listed as on
        // its way in no change the browser has is held again when it opens.
        if model.Store.Kind <> InMemory && model.Store.Sync.KeptInBrowser && model.Store.KeepProblem.IsNone then
            Set.empty
        else
            unsentChanges model |> snd |> timersIn

    let inPage, sent = model.SavingTimers |> List.partition (fun timer -> unsent.Contains(TimerRecord.idOf timer))
    kept model @ inPage, sent

/// The timers this page has and the browser does not, or not as far on: they
/// go with the page. One in a change the browser keeps does not.
let notKept (model: Model) =
    match model.TimerKeeping.Reason with
    | None -> []
    | Some _ ->
        let reached = reached model.TimerKeeping
        let elsewhere = unsentChanges model |> fst |> timersIn

        undecided model
        |> List.filter (fun timer ->
            not (elsewhere.Contains(TimerRecord.idOf timer)) && reached (TimerRecord.idOf timer) < Some(TimerRecord.progress timer))

/// The changes only this page has, by commit id. Where the deployment stores
/// nothing, nothing outlives the tab, and the page says so from the start.
let internal inPageOnly (model: Model) =
    match model.Store.Kind with
    | Durable _ -> unsentChanges model |> snd |> List.map _.CommitId |> Set.ofList |> Set.union model.Store.LeftInPage
    | InMemory -> Set.empty

/// Whether leaving the page now would lose something the person made here.
let leaveWarns (model: Model) =
    not (notKept model).IsEmpty || not (inPageOnly model).IsEmpty

// ---- what it should hold ----------------------------------------------------------

/// The first entry, where every Chrona reads one: the active timer, or the
/// last one stopped. What could not be read stays until a timer needs it.
let private wantedSlot (model: Model) =
    match kept model with
    | timer :: _ -> Some(TimerRecord.encode timer)
    | [] when (slotOf model.TimerKeeping).IsSome -> None
    | [] -> model.TimerKeeping.Slot

let private wantedShelf (model: Model) =
    let timers, saving = listed model

    if timers.IsEmpty && saving.IsEmpty && model.SettledTimers.IsEmpty then
        if model.UnreadTimers.IsEmpty then None else model.TimerKeeping.Shelf
    else
        Some(
            TimerRecord.encodeShelf
                { Timers = timers
                  Saving = saving
                  Settled = model.SettledTimers
                  Unread = model.UnreadTimers }
        )

/// Whether the browser already holds all of it, whichever tab wrote it: two
/// tabs that order the same timers differently leave each other's alone.
let private covered (model: Model) =
    let keeping = model.TimerKeeping
    let shelf = shelfOf keeping
    let texts = List.map TimerRecord.encode >> Set.ofList
    let timers, saving = listed model
    let active = List.filter (function TimerRecord.KeptStopped _ -> false | _ -> true)

    let slotCovers =
        match kept model, slotOf keeping with
        | [], slot -> slot.IsNone
        | _, None -> false
        | here, Some timer ->
            let eligible = match active here with [] -> here | running -> running
            (texts eligible).Contains(TimerRecord.encode timer)

    slotCovers
    && (keeping.Shelf = wantedShelf model
        || (keeping.Shelf.IsSome
            && (unreadable TimerRecord.decodeShelf keeping.Shelf).IsEmpty
            && texts shelf.Timers = texts timers
            && texts shelf.Saving = texts saving
            && Set.ofList shelf.Settled = Set.ofList model.SettledTimers
            && Set.ofList shelf.Unread = Set.ofList model.UnreadTimers))

/// Whether going from what the browser holds to `after` loses nothing: no
/// undecided timer is left with a shorter copy, and no text it cannot read
/// is gone.
let private loses (model: Model) (after: TimerKeeping) =
    let before, later = reached model.TimerKeeping, reached after
    let texts = unreadIn after

    undecided model
    |> List.exists (fun timer ->
        let id = TimerRecord.idOf timer
        later id < min (before id) (Some(TimerRecord.progress timer)))
    || (unreadIn model.TimerKeeping |> List.exists (fun text -> List.contains text model.UnreadTimers && not (List.contains text texts)))

/// The next entry to write, if any may be: whichever is safe to write now. A
/// decided timer goes from the second entry first, so nothing brings it back;
/// where that cannot be written, it is removed once the first holds the rest.
let private nextWrite (model: Model) =
    if covered model then
        None
    else
        let keeping = model.TimerKeeping
        let slot = timerKey model, wantedSlot model, (fun value -> { keeping with Slot = value }), keeping.Slot
        let shelf = shelfKey model, wantedShelf model, (fun value -> { keeping with Shelf = value }), keeping.Shelf

        // The other entry, where the write is safe only for what it holds:
        // another tab may have removed that since.
        let trusted key (after: TimerKeeping) =
            let other, held, without =
                if key = timerKey model then
                    shelfKey model, after.Shelf, { after with Shelf = None }
                else
                    timerKey model, after.Slot, { after with Slot = None }

            if loses model without then Some(other, held) else None

        let decided =
            let stored = shelfOf keeping
            stored.Timers @ stored.Saving |> List.exists (fun timer -> List.contains (TimerRecord.idOf timer) model.SettledTimers)

        let refused key value = List.contains (key, Option.isNone value) keeping.Refused

        let candidates =
            if decided then
                let key, _, write, held = shelf
                [ shelf; slot; if refused key (Some "") then key, None, write, held ]
            else
                [ slot; shelf ]

        candidates
        |> List.tryPick (fun (key, value, write, held) ->
            if value <> held && not (refused key value) && not (loses model (write value)) then Some(key, held, value, trusted key (write value)) else None)

/// How long an answer is waited for. The browser answers at once; only a
/// fault in between leaves one out, and the timers must go on being kept.
let private AnswerWait = TimeSpan.FromSeconds 5.0

/// Asks for the next write, one at a time. What the browser refused is tried
/// again when the person does something or comes back.
let internal keep (msg: Msg) (model: Model) =
    let keeping =
        match msg with
        | Ui _
        | PageReturned -> { model.TimerKeeping with Refused = [] }
        | _ -> model.TimerKeeping

    let waiting = keeping.Asked |> Option.exists (fun (_, since) -> (model.Now - since).Duration() < AnswerWait)
    let model = { model with TimerKeeping = keeping }

    if waiting || keeping.Reading then
        model, []
    else
        match nextWrite model with
        | Some(key, held, value, trusting) -> { model with TimerKeeping = { keeping with Asked = Some(key, model.Now) } }, [ SaveTimer(key, held, value, trusting) ]
        | None ->
            let reason = if (notKept model).IsEmpty then None else keeping.Reason
            { model with TimerKeeping = { keeping with Asked = None; Reason = reason } }, []

// ---- what it answered -------------------------------------------------------------

/// This entry now holds this, as far as the page knows.
let internal holds (key: string) (value: string option) (model: Model) =
    let keeping =
        if key = timerKey model then { model.TimerKeeping with Slot = value }
        elif key = shelfKey model then { model.TimerKeeping with Shelf = value }
        else model.TimerKeeping

    { model with TimerKeeping = keeping }

/// The write asked for is over.
let internal answered (key: string) (model: Model) =
    let asked = model.TimerKeeping.Asked |> Option.filter (fun (waiting, _) -> waiting <> key)
    { model with TimerKeeping = { model.TimerKeeping with Asked = asked } }

let internal timerSaved (key: string) (value: string option) (result: Result<unit, string>) (model: Model) =
    let model = answered key model

    match result with
    // Room was made, perhaps for what was refused before.
    | Ok() ->
        let model = holds key value model
        { model with TimerKeeping = { model.TimerKeeping with Refused = [] } }
    | Error reason ->
        { model with
            TimerKeeping =
                { model.TimerKeeping with
                    Refused = (key, value.IsNone) :: model.TimerKeeping.Refused
                    Reason = Some reason } }

/// Both entries as the person leaves without their timers: only what could
/// not be read stays.
let internal forgetting (model: Model) =
    let keeping = model.TimerKeeping
    let unread = (shelfOf keeping).Unread
    let kept (text: string option) = text.IsSome || keeping.Asked.IsSome

    [ if kept keeping.Slot && (unreadable TimerRecord.decode keeping.Slot).IsEmpty then
          ForgetTimers(timerKey model, None)
      if kept keeping.Shelf && (unreadable TimerRecord.decodeShelf keeping.Shelf).IsEmpty then
          ForgetTimers(shelfKey model, (if unread.IsEmpty then None else Some(TimerRecord.encodeShelf { TimerRecord.emptyShelf with Unread = unread }))) ]
