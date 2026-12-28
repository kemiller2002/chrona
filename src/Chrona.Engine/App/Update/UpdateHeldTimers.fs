/// Stopped timers held until the person saves or discards each (10.1, 10.2):
/// one is in the completion form, the others wait beside it, and none ever
/// takes another's place. A held timer's time is not recorded time.
module Chrona.Engine.App.UpdateHeldTimers

open System
open Chrona.Domain
open Chrona.Domain.Time
open Chrona.Engine.App.ModelForms
open Chrona.Engine.App.Model
open Chrona.Engine.App.Update
open Chrona.Engine.App.UpdateCommands

let internal ofStopped (stopped: Timer.Stopped) =
    { Stopped = stopped
      Draft = stopped.Timer.Classification |> Option.map ofClassification |> Option.defaultValue emptyClassification
      Confirmed = false }

let idOf (held: HeldTimer) = held.Stopped.Timer.TimerId

/// Every held timer, the last one stopped first.
let heldTimers (model: Model) =
    let inForm =
        model.Stopped
        |> Option.map (fun stopped ->
            { Stopped = stopped
              Draft = model.CompletionDraft
              Confirmed = model.LongTimerConfirmed })

    Option.toList inForm @ model.Held
    |> List.sortByDescending (fun held -> TimerRecord.lastChange (TimerRecord.KeptStopped held.Stopped.Timer), idOf held)

/// These timers held, with this one, or else the last one stopped, in the form.
let internal holding (chosen: string option) (held: HeldTimer list) (model: Model) =
    let inForm = held |> List.tryFind (fun h -> Some(idOf h) = chosen) |> Option.orElse (List.tryHead held)
    let same = (inForm |> Option.map idOf) = (model.Stopped |> Option.map _.Timer.TimerId)

    { (if same then model else clear CompletionForm model) with
        Stopped = inForm |> Option.map _.Stopped
        CompletionDraft = inForm |> Option.map _.Draft |> Option.defaultValue emptyClassification
        LongTimerConfirmed = inForm |> Option.exists _.Confirmed
        Held = held |> List.filter (fun h -> Some(idOf h) <> (inForm |> Option.map idOf))
        Discarding = model.Discarding |> Option.filter (fun id -> held |> List.exists (fun h -> idOf h = id)) }

/// A timer just stopped goes into the form; one that was there waits.
let internal hold (stopped: Timer.Stopped) (model: Model) =
    holding (Some stopped.Timer.TimerId) (ofStopped stopped :: heldTimers model) model

/// A held timer the person saved or discarded.
let internal release (timerId: string) (model: Model) =
    holding (model.Stopped |> Option.map _.Timer.TimerId) (heldTimers model |> List.filter (fun h -> idOf h <> timerId)) model
    |> clear CompletionForm

/// What is still held, said after one was decided.
let internal stillHeld (model: Model) =
    match (heldTimers model).Length with
    | 0 -> ""
    | 1 -> " 1 stopped timer is still held."
    | n -> $" {n} stopped timers are still held."

/// The held timer an event names; without a key, the one in the form.
let private named (key: string option) (model: Model) =
    let wanted = key |> Option.orElse (model.Stopped |> Option.map _.Timer.TimerId)
    heldTimers model |> List.tryFind (fun h -> Some(idOf h) = wanted)

let internal completeHeld (key: string option) (model: Model) =
    match named key model with
    | Some held -> holding (Some(idOf held)) (heldTimers model) model, []
    | None -> model, []

let internal askDiscard (key: string option) (model: Model) =
    { model with Discarding = named key model |> Option.map idOf }, []

let internal discardHeld (model: Model) =
    match named model.Discarding model with
    | Some held when model.Discarding.IsSome ->
        let released = release (idOf held) model
        { released with Announcement = $"Discarded {Format.minutes held.Stopped.TotalMinutes}. It was not saved." + stillHeld released }, []
    | _ -> model, []

// ---- what this device keeps ------------------------------------------------------

/// Every timer of the person's on this page: active here, active in another
/// tab, and held.
let kept (model: Model) =
    [ match model.Timer with
      | Timer.Running timer -> yield TimerRecord.KeptRunning timer
      | Timer.Paused timer -> yield TimerRecord.KeptPaused timer
      | Timer.Idle -> ()
      yield! model.OtherTimers
      for held in heldTimers model do yield TimerRecord.KeptStopped held.Stopped.Timer ]

/// A stopped timer's time again from what was kept; None in a zone this
/// device does not know.
let private stoppedOf (timer: Timer.ActiveTimer) =
    tryZone timer.ZoneId
    |> Result.toOption
    |> Option.bind (fun zone ->
        let finish = TimerRecord.lastChange (TimerRecord.KeptStopped timer)
        Timer.stop zone finish (Timer.Paused timer) |> Result.toOption |> Option.map snd)

/// Whether this Chrona can show a kept timer.
let internal readable (timer: TimerRecord.Kept) =
    match timer with
    | TimerRecord.KeptStopped stopped -> (stoppedOf stopped).IsSome
    | _ -> true

/// The page holding exactly these timers: its own active one stays, another
/// takes its place only where it has none, and forms keep what was typed.
let internal arrange (timers: TimerRecord.Kept list) (model: Model) =
    let active = timers |> List.filter (function TimerRecord.KeptStopped _ -> false | _ -> true)

    let own =
        match model.Timer with
        | Timer.Running timer
        | Timer.Paused timer -> active |> List.tryFind (fun k -> TimerRecord.idOf k = timer.TimerId)
        | Timer.Idle -> None
        |> Option.orElse (active |> List.sortByDescending TimerRecord.lastChange |> List.tryHead)

    let known = heldTimers model

    let held =
        timers
        |> List.choose (function
            | TimerRecord.KeptStopped timer ->
                match known |> List.tryFind (fun h -> h.Stopped.Timer = timer) with
                | Some already -> Some already
                | None -> stoppedOf timer |> Option.map ofStopped
            | _ -> None)
        |> List.sortByDescending (fun h -> TimerRecord.lastChange (TimerRecord.KeptStopped h.Stopped.Timer), idOf h)

    let timer =
        match own with
        | Some(TimerRecord.KeptRunning timer) -> Timer.Running timer
        | Some(TimerRecord.KeptPaused timer) -> Timer.Paused timer
        | _ -> Timer.Idle

    let others = active |> List.filter (fun k -> Some(TimerRecord.idOf k) <> (own |> Option.map TimerRecord.idOf))
    let model = { holding (model.Stopped |> Option.map _.Timer.TimerId) held model with OtherTimers = others }

    match model.Timer, timer with
    | before, after when before = after -> model, []
    // A run this page did not start needs its own wake-ups.
    | _, Timer.Running _ ->
        let generation = model.TickGeneration + 1
        { model with Timer = timer; TickGeneration = generation }, [ Wake(generation, TickMs) ]
    | _ -> { model with Timer = timer }, []

/// A timer another tab runs, stopped from here and held.
let internal stopOther (ctx: Ctx) (key: string option) (model: Model) =
    match model.OtherTimers |> List.tryFind (fun k -> Some(TimerRecord.idOf k) = key) with
    | None -> model, []
    | Some other ->
        let timer = TimerRecord.timerOf other
        let state = match other with TimerRecord.KeptRunning t -> Timer.Running t | _ -> Timer.Paused timer
        let left = { clear TimerForm model with OtherTimers = model.OtherTimers |> List.filter ((<>) other) }

        match tryZone timer.ZoneId |> Result.bind (fun zone -> Timer.stop zone ctx.Now state) with
        | Error problem -> withProblems TimerForm [ problem ] model, []
        | Ok(_, stopped) when stopped.Pieces.IsEmpty ->
            { left with Announcement = "Timer stopped after less than thirty seconds. Nothing was recorded." }, []
        | Ok(_, stopped) ->
            { hold stopped left with
                Announcement = $"Timer stopped: {Format.minutes stopped.TotalMinutes} held. Complete the record to save it." },
            []
