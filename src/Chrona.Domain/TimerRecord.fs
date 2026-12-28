/// The device's own unfinished timer, kept in this browser so it survives a
/// refresh, a restart or a lost connection (requirements expansion 10.1,
/// 10.2; WI-0055).
///
/// It is not a record and never an authority: it holds this person's active
/// or stopped-but-not-completed timers on this device, nothing else, under
/// keys of their own, and they become activities only through the usual
/// completion and its rules. Elapsed time is always derived from their
/// segments' timestamps.
///
/// Two entries keep them. The first (`key`) holds one timer in format 1, as
/// every Chrona has written it: the active one, or the last one stopped. The
/// second (`shelfKey`), which is format 2, holds every timer, that one too: a
/// tab of a Chrona from before the second entry writes over the first as it
/// always did, and what it wrote over is still in the second.
///
/// Pure.
module Chrona.Domain.TimerRecord

open System
open Arca
open Chrona.Domain.Timer
open Chrona.Domain.Codec

/// What the device keeps.
type Kept =
    | KeptRunning of ActiveTimer
    | KeptPaused of ActiveTimer
    /// Stopped, its time held until it is completed (every segment closed).
    | KeptStopped of ActiveTimer

/// The format of one kept timer.
[<Literal>]
let Format = 1

/// The format of the entry that keeps every timer.
[<Literal>]
let ShelfFormat = 2

/// Every timer, and what the browser's tabs tell each other.
type Shelf =
    {
        Timers: Kept list
        /// Timers the person saved whose change is not stored yet: some tab
        /// sends it, or the browser keeps it. Held again if neither is so.
        Saving: Kept list
        /// Timers decided (stored, or discarded), by id, newest first: a tab
        /// that still shows one lets it go instead of keeping it again. None
        /// is ever dropped: how long another tab stays out of sight is not
        /// known, and an id is some fifty characters.
        Settled: string list
        /// Kept texts this Chrona cannot read, as they were found.
        Unread: string list
    }

let emptyShelf = { Timers = []; Saving = []; Settled = []; Unread = [] }

let timerOf (kept: Kept) =
    match kept with
    | KeptRunning timer
    | KeptPaused timer
    | KeptStopped timer -> timer

let idOf (kept: Kept) = (timerOf kept).TimerId

/// How far a kept timer has come: stopped after active, each pause and resume
/// after the one before, and of two stopped the one that timed more. Two tabs
/// that kept one timer agree on the one further along.
let progress (kept: Kept) =
    let segments = (timerOf kept).Segments
    let timed = segments |> List.sumBy (fun s -> s.Finish |> Option.map (fun finish -> (finish - s.Start).Ticks) |> Option.defaultValue 0L)

    match kept with
    | KeptRunning _ -> 0, 2 * segments.Length, timed
    | KeptPaused _ -> 0, 2 * segments.Length + 1, timed
    | KeptStopped _ -> 1, 0, timed

/// When a kept timer last started or stopped timing.
let lastChange (kept: Kept) =
    (timerOf kept).Segments |> List.fold (fun latest s -> max latest (defaultArg s.Finish s.Start)) DateTimeOffset.MinValue

/// The browser storage key for one person's timer in one organization.
let key (organizationId: string) (actorId: string) =
    $"chrona.timer.{organizationId}.{ActivityRecord.actorSegment actorId}"

/// The browser storage key for all their timers.
let shelfKey (organizationId: string) (actorId: string) =
    $"chrona.timers.{organizationId}.{ActivityRecord.actorSegment actorId}"

let private segmentJson (segment: Segment) =
    Json.objectOf
        [ "start", Json.String(instantText segment.Start)
          "finish", (segment.Finish |> Option.map (instantText >> Json.String) |> Option.defaultValue Json.Null) ]

let private keptJson (kept: Kept) =
    let state, timer =
        match kept with
        | KeptRunning t -> "running", t
        | KeptPaused t -> "paused", t
        | KeptStopped t -> "stopped", t

    Json.objectOf
        [ "chronaTimer", Json.Number(decimal Format)
          "state", Json.String state
          "timerId", Json.String timer.TimerId
          "organizationId", Json.String timer.OrganizationId
          "actorId", Json.String timer.ActorId
          "deviceId", Json.String timer.DeviceId
          "zoneId", Json.String timer.ZoneId
          "segments", Json.Array(timer.Segments |> List.map segmentJson)
          "classification",
          (timer.Classification |> Option.map ActivityRecord.classificationJson |> Option.defaultValue Json.Null) ]

/// The kept timer as canonical text.
let encode (kept: Kept) = Json.canonicalText (keptJson kept)

/// Every timer as canonical text.
let encodeShelf (shelf: Shelf) =
    Json.canonicalText (
        Json.objectOf
            [ "chronaTimers", Json.Number(decimal ShelfFormat)
              "timers", Json.Array(shelf.Timers |> List.map keptJson)
              "saving", Json.Array(shelf.Saving |> List.map keptJson)
              "settled", Json.Array(shelf.Settled |> List.map Json.String)
              "unread", Json.Array(shelf.Unread |> List.map Json.String) ]
    )

let private segmentOf (value: Json) : Decoded<Segment> =
    closed [ "finish"; "start" ] value
    |> Result.bind (fun () ->
        match instant "start" value, optionalText "finish" value with
        | Ok start, Ok None -> Ok { Start = start; Finish = None }
        | Ok start, Ok(Some finish) ->
            ofInstantText "finish" finish
            |> Result.bind (fun finish ->
                if finish < start then Error "a segment finishes before it starts" else Ok { Start = start; Finish = Some finish })
        | Error e, _
        | _, Error e -> Error e)

let private keptOf (value: Json) : Decoded<Kept> =
    closed [ "actorId"; "chronaTimer"; "classification"; "deviceId"; "organizationId"; "segments"; "state"; "timerId"; "zoneId" ] value
    |> Result.bind (fun () -> integer "chronaTimer" value)
    |> Result.bind (fun format -> if format = Format then Ok() else Error $"timer format {format}, not {Format}")
    |> Result.bind (fun () ->
        let classification =
            match field "classification" value with
            | Ok Json.Null -> Ok None
            | Ok _ -> ActivityRecord.classificationOf value |> Result.map Some
            | Error e -> Error e

        match
            text "state" value,
            text "timerId" value,
            text "organizationId" value,
            text "actorId" value,
            text "deviceId" value,
            text "zoneId" value,
            list "segments" segmentOf value,
            classification
        with
        | Ok state, Ok id, Ok organization, Ok actor, Ok device, Ok zone, Ok segments, Ok classification ->
            let timer =
                { TimerId = id
                  OrganizationId = organization
                  ActorId = actor
                  DeviceId = device
                  ZoneId = zone
                  Segments = segments
                  Classification = classification }

            let openSegments = segments |> List.filter (fun s -> s.Finish.IsNone) |> List.length

            match state, openSegments with
            | _, _ when segments.IsEmpty -> Error "a timer has at least one segment"
            | "running", 1 when (List.last segments).Finish.IsNone -> Ok(KeptRunning timer)
            | "paused", 0 -> Ok(KeptPaused timer)
            | "stopped", 0 -> Ok(KeptStopped timer)
            | other, _ -> Error $"'{other}' does not match the timer's segments"
        | Error e, _, _, _, _, _, _, _
        | _, Error e, _, _, _, _, _, _
        | _, _, Error e, _, _, _, _, _
        | _, _, _, Error e, _, _, _, _
        | _, _, _, _, Error e, _, _, _
        | _, _, _, _, _, Error e, _, _
        | _, _, _, _, _, _, Error e, _
        | _, _, _, _, _, _, _, Error e -> Error e)

let private parsed (decode: Json -> Decoded<'a>) (stored: string) =
    match Json.parse stored with
    | Error error -> Error(JsonError.describe error)
    | Ok value -> decode value

/// A kept timer from its text, refusing anything this Chrona did not write.
let decode (stored: string) : Decoded<Kept> = parsed keptOf stored

/// Every timer from its text. One that cannot be read never hides the
/// rest: its text is kept as it is.
let decodeShelf (stored: string) : Decoded<Shelf> =
    let shelfOf (value: Json) =
        closed [ "chronaTimers"; "saving"; "settled"; "timers"; "unread" ] value
        |> Result.bind (fun () -> integer "chronaTimers" value)
        |> Result.bind (fun format -> if format = ShelfFormat then Ok() else Error $"timers format {format}, not {ShelfFormat}")
        |> Result.bind (fun () ->
            match list "timers" Ok value, list "saving" Ok value, texts "settled" value, texts "unread" value with
            | Ok timers, Ok saving, Ok settled, Ok unread ->
                let read = List.map (fun entry -> keptOf entry |> Result.mapError (fun _ -> Json.canonicalText entry))
                let timers, saving = read timers, read saving

                Ok
                    { Timers = timers |> List.choose Result.toOption
                      Saving = saving |> List.choose Result.toOption
                      Settled = settled
                      Unread = unread @ (timers @ saving |> List.choose (function Error text -> Some text | Ok _ -> None)) }
            | Error e, _, _, _
            | _, Error e, _, _
            | _, _, Error e, _
            | _, _, _, Error e -> Error e)

    parsed shelfOf stored
