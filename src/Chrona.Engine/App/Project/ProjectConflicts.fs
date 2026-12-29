/// Changes not stored, and records edited outside Chrona (21, 34, 41).
module Chrona.Engine.App.ProjectConflicts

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
open Chrona.Engine.App.ProjectTrack
open Chrona.Engine.App.ProjectMore

let internal activityLabel (activity: Activity) =
    let times =
        match interval activity with
        | Some(start, finish) -> $", {Format.clock start} – {Format.clock finish}"
        | None -> ""

    $"{quoted activity.Classification.Description} on {Format.longDate activity.Occurrence.LocalDate}{times}"

/// What the change was, in a few words.
let internal conflictTitle (case: ConflictCase) =
    match case.Request.Activities, case.Request.References, case.Request.Members, case.Request.RemovedMembers with
    | _ when case.Request.Periods.IsSome -> "Your change to the period settings was not saved"
    | _ when not case.Request.Reviews.IsEmpty -> "Your period review was not saved"
    | [ activity ], [], [], [] when activity.Revision = 1 -> $"Your new entry {quoted activity.Classification.Description} was not saved"
    | [ activity ], [], [], [] -> $"Your change to {quoted activity.Classification.Description} was not saved"
    | [], (_ :: _), [], [] -> "Your change to the lists was not saved"
    | [], [], _, _ -> "Your change to People was not saved"
    | activities, _, _, _ -> "Your change to " + plural activities.Length "activity" "activities" + " was not saved"

/// Why an approval or a return was refused, for the approver: how the
/// submission they decided ended, and what waits for them now.
let private decidedTooLate (model: Model) (mine: PeriodReview.PeriodReview) =
    let name = personName model mine.ActorId
    let outcome = if mine.Kind = PeriodReview.Approval then "approved" else "returned"

    let ending =
        model.Reviews
        |> List.filter (fun step -> step.SubmissionId = mine.SubmissionId && step.Kind <> PeriodReview.Submission)
        |> List.sortBy (fun step -> step.Kind = PeriodReview.Approval)
        |> List.tryHead

    let overlaps (step: PeriodReview.PeriodReview) =
        step.ActorId = mine.ActorId && step.Period.Start <= mine.Period.Finish && mine.Period.Start <= step.Period.Finish

    let why =
        match ending, awaitingMine model |> List.exists overlaps with
        | None, _ -> "that submission no longer waits for approval."
        | Some step, true when step.Kind = PeriodReview.Rejection ->
            $"it was already returned, and {name} submitted it again. Review the new submission on the timesheet period."
        | Some step, false when step.Kind = PeriodReview.Rejection -> "it was already returned."
        | Some _, true -> $"{name} withdrew it and submitted it again. Review the new submission on the timesheet period."
        | Some _, false -> $"{name} withdrew it. There is nothing to review until they submit it again."

    match ending with
    // Someone else decided first, and it still stands.
    | Some step when step.Kind = PeriodReview.Approval && mine.Kind = PeriodReview.Approval ->
        $"{name}'s time for {periodLabel mine.Period} was already approved by {personName model step.By}, so there is nothing left to approve. Set this aside."
    | Some step when step.Kind = PeriodReview.Approval ->
        $"{name}'s time for {periodLabel mine.Period} was not returned: it was already approved by {personName model step.By}. An approved period is changed only by reopening it. Set this aside."
    | _ -> $"{name}'s time for {periodLabel mine.Period} was not {outcome}: {why} Set this aside."

/// What diverged, for the person.
let internal divergenceText (model: Model) (divergence: Reconcile.Divergence) =
    match divergence with
    | Reconcile.ActivityChanged(mine, Some stored) when mine.Classification <> stored.Classification ->
        $"{quoted stored.Classification.Description} was changed elsewhere first. Stored now: {activityLabel stored}. Yours: {activityLabel mine}."
    | Reconcile.ActivityChanged(_, Some stored) -> $"{activityLabel stored} was changed elsewhere first."
    | Reconcile.ActivityChanged(mine, None) -> $"{activityLabel mine} is no longer stored as Chrona's: it was moved, removed or changed outside Chrona."
    | Reconcile.ReferenceChanged(mine, _) -> $"{quoted mine.Name} was changed elsewhere first."
    | Reconcile.MembershipChanged(mine, _) -> $"{mine.Principal.DisplayName}'s access was changed elsewhere first."
    | Reconcile.MemberGone principalId ->
        let name = model.Roster.Members.TryFind principalId |> Option.map _.Principal.DisplayName |> Option.defaultValue principalId
        $"{name} was already removed elsewhere."
    | Reconcile.OverlapsStored(mine, stored) -> $"{activityLabel mine} overlaps {activityLabel stored}, stored since."
    | Reconcile.CandidateChanged(mine, _) -> $"The observation {quoted mine.Observation.ObservationId} from {mine.Observation.SourceSystem} was decided elsewhere first."
    | Reconcile.PeriodsChanged _ -> "The organization's period settings were changed elsewhere first. Review them under More and save again."
    | Reconcile.TimeSubmitted(mine, held) ->
        let next =
            if UpdatePeriods.mayReopen model held then
                "Reopen that submission on its timesheet period, then try again."
            else
                $"{cannotReopen model held} Your entry is kept here meanwhile."

        $"{activityLabel mine} is in time you already submitted ({periodLabel held.Period}). {next}"
    | Reconcile.TimeLeftOut(mine, left) ->
        let entries = left |> List.map activityLabel |> String.concat "; "
        $"{periodLabel mine.Period} was not submitted: time recorded elsewhere was not in it ({entries}). Set this aside, look at the period again, then submit it again."
    | Reconcile.SubmissionEnded mine when mine.Kind <> PeriodReview.Reopening -> decidedTooLate model mine
    | Reconcile.SubmissionEnded mine -> $"{periodLabel mine.Period} was not reopened: the submission you reopened is no longer submitted. Look at its timesheet period, and set this aside."
    | Reconcile.ApprovedSince mine -> $"{periodLabel mine.Period} was approved before it was reopened. {cannotReopen model mine}"
    | Reconcile.SubmittedAlready(_, held) -> $"{periodLabel held.Period} was already submitted, and no day is submitted twice. Set this aside, then submit what is left."
    | Reconcile.KeptChanging -> "The records kept changing elsewhere while it was being saved. Nothing was found wrong with it."
    | Reconcile.StoreRefused reason -> reason

/// The divergence the person can redo through a form, if any: none for one
/// entry of a change whose entries stand together.
let internal redoable (model: Model) (case: ConflictCase) =
    (if UpdateResolving.separable case.Request then case.Divergences else [])
    |> List.tryPick (function
        | Reconcile.ActivityChanged(mine, Some _) ->
            match model.Ledger.Activities.TryFind mine.ActivityId with
            | Some current when current.Record = Recorded && mine.Record = Recorded && current.Classification <> mine.Classification ->
                Some "Redo yours on the current version"
            | _ -> None
        | Reconcile.OverlapsStored(mine, _) when mine.Revision = 1 && model.Zone.IsSome -> Some "Change your entry's time"
        | _ -> None)

/// Whether nothing stored stands in this change's place: it is only set aside.
let private nothingToKeep =
    function
    | Reconcile.StoreRefused _
    | Reconcile.SubmittedAlready _
    | Reconcile.TimeLeftOut _
    | Reconcile.SubmissionEnded _
    | Reconcile.ApprovedSince _ -> true
    | _ -> false

let internal conflictView (model: Model) =
    [ flag "hasConflicts" (not model.Store.Conflicts.IsEmpty)
      items
          "conflicts"
          [ for case in model.Store.Conflicts do
                let redo = redoable model case

                [ t "id" case.Id
                  t "title" (conflictTitle case)
                  t "detail" (case.Divergences |> List.map (divergenceText model) |> String.concat " ")
                  t "code" (case.Divergences |> List.map (Reconcile.diagnostic >> code) |> List.distinct |> commaList)
                  f "noRetry" (not (UpdateResolving.retriable case.Divergences))
                  f "noRedo" redo.IsNone
                  // Where nothing stored stands against it, there is nothing to keep.
                  t "keepLabel" (if case.Divergences |> List.forall nothingToKeep then "Set it aside" else "Keep what is stored")
                  t "redoLabel" (defaultArg redo "") ] ]
      flag "hasConflictProblems" (model.Problems.ContainsKey ConflictForm)
      items "conflictProblems" (problemItems model ConflictForm)
      flag "hasOutsideEdits" (not model.Store.Held.IsEmpty)
      items
          "outsideEdits"
          [ for held in model.Store.Held |> List.sortBy (fun a -> a.Occurrence.LocalDate, a.Occurrence.LocalTime, a.ActivityId) do
                [ t "id" held.ActivityId
                  t "title" (activityLabel held)
                  t "detail" $"{Format.minutes held.Minutes}, {referenceName model Reference.Project held.Classification.ProjectId}. Purpose: {held.Classification.BusinessPurpose}" ] ]
      flag "hasOutsideEditProblems" (model.Problems.ContainsKey OutsideEditForm)
      items "outsideEditProblems" (problemItems model OutsideEditForm) ]
