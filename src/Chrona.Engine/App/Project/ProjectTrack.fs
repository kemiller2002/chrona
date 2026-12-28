/// Track: the timer, completing a stopped timer, and manual entry.
module Chrona.Engine.App.ProjectTrack

open System
open Chrona.Domain
open Chrona.Domain.Diagnostics
open Chrona.Domain.Time
open Chrona.Domain.Activity
open Chrona.Engine.View
open Chrona.Engine.App.ModelPorts
open Chrona.Engine.App.ModelForms
open Chrona.Engine.App.Model
open Chrona.Engine.App.ProjectWords
open Chrona.Engine.App.ProjectShell
open Chrona.Engine.App.ProjectToday

/// The person's recent combinations, as the forms offer them (33).
let internal recentRows (model: Model) =
    UpdateRecording.recentCombinations model
    |> List.mapi (fun index c ->
        let parts =
            [ referenceName model Reference.ActivityType c.ActivityTypeId
              referenceName model Reference.Project c.ProjectId
              c.Description ]
            |> List.filter (String.IsNullOrWhiteSpace >> not)

        [ t "id" (string index); t "label" (String.Join(" · ", parts)) ])

let internal timer (model: Model) =
    let active =
        match model.Timer with
        | Timer.Running timer
        | Timer.Paused timer -> Some timer
        | Timer.Idle -> None

    let classification = active |> Option.bind _.Classification
    let span = active |> Option.map (elapsedSpan model) |> Option.defaultValue TimeSpan.Zero

    let state, stateText =
        match model.Timer with
        | Timer.Running _ -> "running", "Timing now"
        | Timer.Paused _ -> "paused", "Paused"
        | Timer.Idle -> "idle", "Not running"

    [ text "timerState" state
      text "timerStateText" stateText
      flag "timerIdle" (state = "idle")
      flag "timerRunning" (state = "running")
      flag "timerPaused" (state = "paused")
      flag "timerActive" active.IsSome
      text "timerTitle" (classification |> Option.map (fun c -> referenceName model Reference.ActivityType c.ActivityTypeId) |> Option.defaultValue "Ready when you are")
      text
          "timerProjectLine"
          (classification
           |> Option.map (fun c ->
               let project = referenceName model Reference.Project c.ProjectId
               if String.IsNullOrWhiteSpace c.Description then project else $"{project} · {c.Description}")
           |> Option.defaultValue "Choose an activity type and a project, then start.")
      text "timerElapsed" (Format.elapsed span)
      text "timerElapsedSpoken" (Format.elapsedSpoken span)
      text
          "timerStarted"
          (active
           |> Option.map (fun t -> $"Started at {timerClock model t (List.head t.Segments).Start} · exact elapsed time")
           |> Option.defaultValue "Elapsed time comes from the start and stop instants, never a counter.")
      items "timerRecent" (recentRows model)
      items "timerTypeOptions" (options model Reference.ActivityType model.TimerDraft.ActivityTypeId)
      items "timerProjectOptions" (options model Reference.Project model.TimerDraft.ProjectId)
      flag "timerTypeUnset" (model.TimerDraft.ActivityTypeId = "")
      flag "timerProjectUnset" (model.TimerDraft.ProjectId = "")
      text "timerDescription" model.TimerDraft.Description
      flag "hasTimerProblems" (model.Problems.ContainsKey TimerForm)
      items "timerProblems" (problemItems model TimerForm)
      // The compact chip shown everywhere but Track.
      flag "showTimerChip" (active.IsSome && model.Place <> Places.Track)
      text "timerChipTitle" (classification |> Option.map (fun c -> referenceName model Reference.ActivityType c.ActivityTypeId) |> Option.defaultValue "") ]

/// What a kept timer is for, in words.
let private timerName (model: Model) (timer: Timer.ActiveTimer) =
    match timer.Classification with
    | None -> "Unnamed work"
    | Some c ->
        [ referenceName model Reference.ActivityType c.ActivityTypeId; referenceName model Reference.Project c.ProjectId; c.Description ]
        |> List.filter (String.IsNullOrWhiteSpace >> not)
        |> fun parts -> String.Join(" · ", parts)

/// A timer's clock time with its day, unless that is today.
let private timerStamp (model: Model) (timer: Timer.ActiveTimer) (instant: DateTimeOffset) =
    let zone = tryZone timer.ZoneId |> Result.toOption |> Option.orElse model.Zone
    let date = zone |> Option.map (fun zone -> (occurrence zone instant).LocalDate) |> Option.defaultValue (DateOnly.FromDateTime instant.UtcDateTime)
    let clock = timerClock model timer instant
    if date = Model.today model then clock else $"{clock} on {Format.longDate date}"

/// The overlaps a person settles before a kept timer can be saved whole: time
/// already recorded, and the other timers kept here.
let private overlapText (model: Model) (timer: Timer.ActiveTimer) =
    let recorded =
        Timer.overlapsRecorded model.Now timer (model.Ledger.Activities |> Map.toList |> List.map snd)
        |> List.choose (function
            | ConcurrentTimer activityId -> model.Ledger.Activities.TryFind activityId |> Option.map (fun a -> quoted a.Classification.Description)
            | _ -> None)

    let others =
        Timer.concurrent model.Now (UpdateHeldTimers.kept model |> List.map TimerRecord.timerOf)
        |> List.exists (fun (a, b) -> a = timer.TimerId || b = timer.TimerId)

    [ match recorded with
      | [] -> ()
      | names -> $"""It overlaps {String.Join(", ", names)}, already recorded, so it cannot be saved as it is. Correct the recorded time first, or discard this timer."""
      if others then
          "It ran at the same time as another timer kept here. Once one of them is saved, the other cannot be saved as it is." ]
    |> fun notes -> String.Join(" ", notes)

/// The kept timers that wait for the person beside the running one: a list
/// once there are several, each saved or discarded on its own (10.1, 10.5).
let internal held (model: Model) =
    let row (timer: Timer.ActiveTimer) (minutes: int) (stopped: bool) =
        let name = timerName model timer
        let started = timerStamp model timer (List.head timer.Segments).Start
        let ended = timer.Segments |> List.last |> _.Finish |> Option.map (timerStamp model timer)
        let duration = Format.minutes minutes
        // Said with every control, so each names its own timer.
        let which = if stopped then $"""{name}, {duration}, stopped {ended |> Option.defaultValue ""}""" else $"{name}, started {started}"
        let inForm = model.Stopped |> Option.exists (fun s -> s.Timer.TimerId = timer.TimerId)
        let overlap = overlapText model timer

        [ t "id" timer.TimerId
          t "title" name
          t "duration" duration
          t "when" (match stopped, ended with
                    | true, Some ended -> $"{started} to {ended}, not saved yet"
                    | _ -> $"Started {started}, still active in another Chrona tab")
          t "overlap" overlap
          f "hasOverlap" (overlap <> "")
          f "stopped" stopped
          f "active" (not stopped)
          f "inForm" (stopped && inForm)
          f "canComplete" (stopped && not inForm)
          f "canDiscard" (stopped && model.Discarding <> Some timer.TimerId)
          t "completeLabel" $"Complete: {which}"
          t "discardLabel" $"Discard: {which}"
          t "discardId" $"discard-{timer.TimerId}"
          t "stopLabel" $"Stop and hold: {which}" ]

    let timers = UpdateHeldTimers.heldTimers model
    let discarding = timers |> List.tryFind (fun h -> Some(UpdateHeldTimers.idOf h) = model.Discarding)
    let several = timers.Length > 1 || not model.OtherTimers.IsEmpty

    [ flag "severalTimers" several
      text
          "heldSummary"
          (match timers with
           | [] -> "Nothing is stopped and waiting."
           | [ one ] -> $"{Format.minutes one.Stopped.TotalMinutes} is held and not recorded until you save it."
           | many ->
               let each = many |> List.map (fun h -> Format.minutes h.Stopped.TotalMinutes)
               $"""{String.Join(", ", each)}: held separately, and not recorded until you save each one.""")
      items
          "heldTimers"
          [ for other in model.OtherTimers do
                row (TimerRecord.timerOf other) (Timer.elapsedMinutes model.Now (TimerRecord.timerOf other)) false
            for h in timers do
                row h.Stopped.Timer h.Stopped.TotalMinutes true ]
      // The form's buttons, keyed by the timer it is for: each press names
      // that timer, so pressed again it never acts on the next one.
      items
          "completionActions"
          [ for s in Option.toList model.Stopped do
                [ t "id" s.Timer.TimerId
                  f "canDiscard" (not several && discarding.IsNone)
                  t "discardId" $"discard-{s.Timer.TimerId}" ] ]
      // One question at most, keyed by its timer: the answer names it.
      items
          "discardQuestions"
          [ for h in Option.toList discarding do
                [ t "id" (UpdateHeldTimers.idOf h)
                  t "question" $"Discard {Format.minutes h.Stopped.TotalMinutes} of {timerName model h.Stopped.Timer}? It will not be saved anywhere, and this cannot be undone." ] ] ]

/// The time this browser could not keep: said on every screen while it is so,
/// for closing or reloading the page would lose it.
let internal notKept (model: Model) =
    let lost = UpdateTimerKeeping.notKept model
    let reason = if model.TimerKeeping.Reason = Some "quota-exceeded" then "its storage is full" else "it does not let Chrona store anything"

    let each =
        [ for timer in lost do
              let active = TimerRecord.timerOf timer
              let minutes = Format.minutes (Timer.elapsedMinutes model.Now active)

              match timer with
              | TimerRecord.KeptStopped _ -> $"{timerName model active}, {minutes}"
              | _ -> $"{timerName model active}, started {timerStamp model active (List.head active.Segments).Start}" ]

    let inForm = model.Stopped |> Option.exists (fun s -> lost |> List.exists (fun timer -> TimerRecord.idOf timer = s.Timer.TimerId))

    [ flag "timersNotKept" (not lost.IsEmpty)
      text "timersNotKeptTitle" (if lost.Length > 1 then "This browser could not keep your timers." else "This browser could not keep your timer.")
      text
          "timersNotKeptText"
          (if lost.IsEmpty then
               ""
           else
               $"""Not kept, because {reason}: {String.Join("; ", each)}. Keep this page open: closing or reloading it loses that time. Chrona tries again each time you do something here.""")
      flag "heldSafe" (model.Stopped.IsSome && not inForm)
      flag "heldNotSafe" (model.Stopped.IsSome && inForm) ]

let internal completion (model: Model) =
    let draft = model.CompletionDraft

    let facts =
        match model.Stopped with
        | Some stopped ->
            let first = stopped.Timer.Segments |> List.head
            let last = stopped.Timer.Segments |> List.last

            [ text
                  "completionTitle"
                  (if model.Held.IsEmpty then
                       "Complete this activity."
                   else
                       $"Complete {timerName model stopped.Timer}, {Format.minutes stopped.TotalMinutes}.")
              text "stoppedTotal" (Format.minutes stopped.TotalMinutes)
              text "stoppedStarted" (timerClock model stopped.Timer first.Start)
              text "stoppedStopped" (last.Finish |> Option.map (timerClock model stopped.Timer) |> Option.defaultValue "")
              text "stoppedPieces" (if stopped.Pieces.Length > 1 then $"Recorded as {stopped.Pieces.Length} activities: one per run and business day." else "Recorded as one activity.")
              flag "stoppedNeedsReview" stopped.NeedsReview.IsSome
              text "stoppedReviewText" (stopped.NeedsReview |> Option.map (describe model) |> Option.defaultValue "") ]
        | None ->
            [ text "completionTitle" ""; text "stoppedTotal" ""; text "stoppedStarted" ""; text "stoppedStopped" ""; text "stoppedPieces" ""; flag "stoppedNeedsReview" false; text "stoppedReviewText" "" ]

    [ flag "hasStopped" model.Stopped.IsSome
      yield! facts
      flag "longTimerConfirmed" model.LongTimerConfirmed
      items "completeTypeOptions" (options model Reference.ActivityType draft.ActivityTypeId)
      items "completeProjectOptions" (options model Reference.Project draft.ProjectId)
      items "completeTagOptions" (tagOptions model draft.Tags)
      flag "completeTypeUnset" (draft.ActivityTypeId = "")
      flag "completeProjectUnset" (draft.ProjectId = "")
      flag "hasCompleteTags" (not (Reference.selectable Reference.Tag model.References).IsEmpty)
      text "completeDescription" draft.Description
      text "completePurpose" draft.BusinessPurpose
      flag "hasCompletionProblems" (model.Problems.ContainsKey CompletionForm)
      items "completionProblems" (problemItems model CompletionForm) ]

let internal manual (model: Model) =
    let draft = model.Manual

    [ flag "hasRecent" (not (UpdateRecording.recentCombinations model).IsEmpty)
      items "manualRecent" (recentRows model)
      items
          "manualDurations"
          (let noStart = Format.parseIsoDate draft.StartDate |> Option.isNone || Format.parseTime draft.StartTime |> Option.isNone

           [ for minutes in UpdateRecording.quickDurations model ->
                 [ t "id" (string minutes); t "label" (Format.minutes minutes); f "disabled" noStart ] ])
      items "manualTypeOptions" (options model Reference.ActivityType draft.Classification.ActivityTypeId)
      items "manualProjectOptions" (options model Reference.Project draft.Classification.ProjectId)
      items "manualTagOptions" (tagOptions model draft.Classification.Tags)
      flag "manualTypeUnset" (draft.Classification.ActivityTypeId = "")
      flag "manualProjectUnset" (draft.Classification.ProjectId = "")
      flag "hasManualTags" (not (Reference.selectable Reference.Tag model.References).IsEmpty)
      text "manualStartDate" draft.StartDate
      text "manualStartTime" draft.StartTime
      text "manualEndDate" draft.EndDate
      text "manualEndTime" draft.EndTime
      text "manualDescription" draft.Classification.Description
      text "manualPurpose" draft.Classification.BusinessPurpose
      text "manualReason" draft.Reason
      text "manualMaxDate" (Format.isoDate (Model.today model))
      flag "hasManualProblems" (model.Problems.ContainsKey ManualForm)
      items "manualProblems" (problemItems model ManualForm) ]
