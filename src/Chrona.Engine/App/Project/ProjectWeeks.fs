/// The week, a period and projects (CHX-460).
module Chrona.Engine.App.ProjectWeeks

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
open Chrona.Engine.App.ProjectConflicts
open Chrona.Engine.App.ProjectCandidates
open Chrona.Engine.App.ProjectObligations
open Chrona.Engine.App.ProjectDetail
open Chrona.Engine.App.ProjectReview
open Chrona.Engine.App.ProjectReports

/// The person's own records that were read.
let internal mine (model: Model) =
    model.Ledger.Activities |> Map.toList |> List.map snd |> List.filter (fun a -> a.ActorId = model.Session.ActorId)

/// One row per day from `first` to `last`: its counted time, linked to the
/// day's ledger (with the same project filter).
let internal dayRows (model: Model) (project: string option) (first: DateOnly) (last: DateOnly) (counted: Activity list) =
    [ for offset in 0 .. last.DayNumber - first.DayNumber do
          let date = first.AddDays offset
          let onDay = counted |> List.filter (fun a -> a.Occurrence.LocalDate = date)

          [ t "id" (Format.isoDate date)
            t "label" (Format.longDate date)
            t "total" (Format.minutes (onDay |> List.sumBy _.Minutes))
            t "count" (plural onDay.Length "entry" "entries")
            t "href" (hrefOf model (Places.Day(date, project))) ] ]

let internal projectOptions (model: Model) (project: string option) =
    [ t "id" ""; t "name" "All projects"; f "selected" project.IsNone ]
    :: (Reference.all Reference.Project model.References
        |> List.map (fun item -> [ t "id" item.Id; t "name" item.Name; f "selected" (Some item.Id = project) ]))

let internal weekView (model: Model) =
    let on, project =
        match model.Place with
        | Places.Week(on, project) -> on, project
        | _ -> Model.today model, None

    let week = weekOf model on

    let counted =
        mine model
        |> List.filter (fun a -> consumesTime a && Periods.contains week a.Occurrence.LocalDate && project |> Option.forall ((=) a.Classification.ProjectId))

    let total = counted |> List.sumBy _.Minutes
    let billed = counted |> List.sumBy (fun a -> Billing.billableMinutes (billing model) a.Minutes)

    [ flag "screenWeek" (shows model (function Places.ThisWeek | Places.Week _ -> true | _ -> false))
      text "weekTitle" (periodLabel week)
      text "weekTotal" (Format.minutes total)
      text "weekBilled" (Format.minutes billed)
      text "weekDecimal" (Format.decimalHours total)
      text "weekEntryCount" (plural counted.Length "entry" "entries")
      items "weekDays" (dayRows model project week.Start week.Finish counted)
      items "weekProjectOptions" (projectOptions model project)
      flag "weekFiltered" project.IsSome
      text "weekFilterName" (project |> Option.map (referenceName model Reference.Project) |> Option.defaultValue "") ]

let internal cadenceLabel =
    function
    | Periods.Daily -> "Daily"
    | Periods.Weekly -> "Weekly"
    | Periods.Biweekly _ -> "Every two weeks"
    | Periods.SemiMonthly -> "Twice a month"
    | Periods.Monthly -> "Monthly"

let private closedText (model: Model) (last: PeriodReview.PeriodReview) =
    if UpdatePeriods.mayReopen model last then "Closed: reopen it to change its time." else $"Closed. {cannotReopen model last}"

/// The person's own period as reviewed, in words (14).
let internal reviewStateText (model: Model) (state: PeriodReview.PeriodState) =
    match state with
    | PeriodReview.Open -> "Open: not submitted."
    | PeriodReview.AwaitingApproval submission ->
        $"Submitted {localStamp model submission.At}; waiting for approval. Its time cannot be changed until it is approved, returned or reopened."
    | PeriodReview.Closed({ Kind = PeriodReview.Approval } as approval) ->
        let note = approval.Note |> Option.map (fun note -> $" \"{note}\"") |> Option.defaultValue ""
        $"Approved by {personName model approval.By} {localStamp model approval.At}.{note} {closedText model approval}"
    | PeriodReview.Closed submission -> $"Submitted {localStamp model submission.At}. {closedText model submission}"
    | PeriodReview.Returned rejection ->
        $"Returned by {personName model rejection.By} {localStamp model rejection.At}: {defaultArg rejection.Note String.Empty} Correct it and submit it again."

/// What of a period was submitted, or returned, as another period than it is
/// now (its length changed, or only part of it was left to submit), by day.
/// None where it was only ever submitted whole.
let private partsOf (model: Model) (period: Periods.Period) =
    let actorId = model.Session.ActorId
    let parts = PeriodReview.heldIn model.Reviews actorId period @ PeriodReview.returnedIn model.Reviews actorId period

    match parts with
    | [ only ] when only.Period = period -> []
    | parts -> parts |> List.sortBy _.Period.Start

/// A timesheet period's own page: its summary and its days (15).
let internal periodPage (model: Model) =
    let on =
        match model.Place with
        | Places.Period on -> on
        | _ -> Model.today model

    let period = Periods.containing model.PeriodConfig on
    let summary = Periods.summarize model.PeriodConfig [ billing model ] (Model.today model) (mine model) period
    let counted = mine model |> List.filter (fun a -> consumesTime a && Periods.contains period a.Occurrence.LocalDate)
    let actorId = model.Session.ActorId
    let stateOf = PeriodReview.stateOf model.PeriodConfig.ApprovalRequired model.Reviews actorId
    let state = stateOf period
    let parts = partsOf model period
    let held = PeriodReview.heldIn model.Reviews actorId period
    let mayReopen = UpdatePeriods.mayReopen model

    // Nothing is totalled, or said to be missing, of a month not read.
    let monthRead (date: DateOnly) = UpdatePlaces.monthsRead model { Start = date; Finish = date }
    let read = UpdatePlaces.monthsRead model period
    let ifRead (value: string) = if read then value else "Not read yet"

    let notPart = "Some of this period's time was not part of what was submitted. It is listed below."
    let uncovered = PeriodReview.uncovered model.Reviews actorId period (mine model)

    let unread =
        if model.Store.Reading.IsEmpty then
            "Some of this period could not be read yet, so its totals are not shown. If you are offline, it can be read once you are online."
        else
            "Reading this period's records from GitHub…"

    // Said where the period is submitted: time that cannot be read is in no
    // submission either.
    let missing =
        UpdateReports.missingTime model (fun (person, month) ->
            person = actorId && List.contains month (UpdateReports.monthsBetween period.Start period.Finish))
        |> Option.map (fun text -> $" {text}")
        |> Option.defaultValue ""

    // Time on the days no submission holds: what submitting would submit.
    let left =
        PeriodReview.unsubmittedDays model.Reviews actorId period
        |> List.exists (fun run -> not (PeriodReview.submittable actorId run counted).IsEmpty)

    [ flag "screenPeriod" (shows model (function Places.ThisPeriod | Places.Period _ -> true | _ -> false))
      text "periodPageTitle" (periodLabel period)
      text "periodPageCadence" $"{cadenceLabel model.PeriodConfig.Cadence} timesheet period"
      text "periodPageExact" (ifRead (Format.minutes summary.ExactMinutes))
      text "periodPageBillable" (ifRead (Format.minutes summary.BillableMinutes))
      text "periodPageNonBillable" (ifRead (Format.minutes summary.NonBillableMinutes))
      text "periodPageUnclassified" (ifRead (Format.minutes summary.UnclassifiedMinutes))
      text "periodPageSubmission" (ifRead (submissionText summary.Submission))
      text "periodPageApproval" (ifRead (approvalText summary.Approval))
      items
          "periodDays"
          (dayRows model None period.Start period.Finish counted
           |> List.mapi (fun offset row ->
               if monthRead (period.Start.AddDays offset) then
                   row
               else
                   row |> List.map (function "total", _ -> t "total" "Not read yet" | "count", _ -> t "count" "" | other -> other)))
      // Submitting, reopening and approving (WI-0036).
      text
          "periodReviewState"
          ((match parts, left with
            | _ when not read -> unread
            | [], _ when uncovered.IsEmpty -> reviewStateText model state
            | [], _ -> $"{reviewStateText model state} {notPart}"
            | _ when not uncovered.IsEmpty -> notPart
            | _, true -> "Some of this period is not submitted yet. Submitting it leaves out the days already submitted."
            | _, false -> "Everything recorded in this period is submitted, in the parts below.")
           + missing)
      flag "canSubmitPeriod" (left && permits model Access.SubmitOwnTime)
      text "submitPeriodLabel" (if PeriodReview.heldIn model.Reviews actorId period |> List.isEmpty then "Submit this period" else "Submit the days left")
      flag "hasPeriodParts" (not parts.IsEmpty)
      flag "periodHeld" (not held.IsEmpty)
      flag "canReopenPeriod" (held |> List.exists mayReopen)
      flag "periodHeldWhole" (parts.IsEmpty && held |> List.exists mayReopen)
      // On submitted days, but in no submission: nobody reviews it.
      flag "hasUncoveredTime" (not uncovered.IsEmpty)
      text
          "uncoveredHelp"
          (match held |> List.tryFind (mayReopen >> not) with
           | None -> "Nobody reviews this time as it stands. Reopen the submission that holds its day, then submit it again with this time in it."
           | Some last -> $"Nobody reviews this time as it stands. {cannotReopen model last}")
      items "uncoveredTime" [ for a in uncovered do [ t "id" a.ActivityId; t "title" (activityLabel a); t "total" (Format.minutes a.Minutes) ] ]
      items
          "periodSubmissions"
          [ for part in parts do
                let state = stateOf part.Period

                [ t "id" part.SubmissionId
                  t "span" (periodLabel part.Period)
                  t "state" (reviewStateText model state)
                  t "reopenLabel" $"Reopen {periodLabel part.Period}"
                  f "notHeld" (not (PeriodReview.isHeld state && mayReopen part)) ] ]
      text "reopenReason" model.ReopenReason
      flag "hasReviewProblems" (model.Problems.ContainsKey ReviewForm)
      items "reviewProblems" (problemItems model ReviewForm)
      flag "hasApprovals" (permits model Access.ApproveTime && not (awaitingMine model).IsEmpty)
      items
          "approvals"
          [ for submission in awaitingMine model do
                let covered = submission.Covered |> List.map fst |> Set.ofList
                let theirs = model.Reviewing |> List.filter (fun a -> covered.Contains a.ActivityId)

                [ t "id" submission.SubmissionId
                  t "who" (personName model submission.ActorId)
                  t "period" (periodLabel submission.Period)
                  t "total" (Format.minutes (theirs |> List.sumBy _.Minutes))
                  t "count" (activities theirs.Length)
                  t "note" (model.ReviewNotes.TryFind submission.SubmissionId |> Option.defaultValue "")
                  f "cannotReject" (not (permits model Access.RejectTime)) ] ] ]

let internal projectState (item: Reference.Item) =
    if item.Status = Reference.Active then "Offered for new work" else "Archived: kept on past records"

let internal projectsView (model: Model) =
    let projects = Reference.all Reference.Project model.References

    [ flag "screenProjects" (shows model ((=) Places.Projects))
      flag "projectsEmpty" projects.IsEmpty
      items
          "projectList"
          (projects
           |> List.map (fun item -> [ t "id" item.Id; t "name" item.Name; t "state" (projectState item); t "href" (hrefOf model (Places.Project item.Id)) ])) ]

/// One project: the person's time on it, and where to look further.
let internal projectView (model: Model) =
    let id =
        match model.Place with
        | Places.Project id -> id
        | _ -> ""

    let item = Reference.all Reference.Project model.References |> List.tryFind (fun item -> item.Id = id)

    let entries =
        mine model
        |> List.filter (fun a -> a.Classification.ProjectId = id && (match a.Record with Superseded _ -> false | _ -> true))
        |> List.sortByDescending (fun a -> a.Occurrence.LocalDate, a.Occurrence.LocalTime, a.ActivityId)

    let counted = entries |> List.filter consumesTime
    let total = counted |> List.sumBy _.Minutes
    let today = Model.today model

    [ flag "screenProject" (shows model (function Places.Project _ -> true | _ -> false))
      text "projectName" (item |> Option.map _.Name |> Option.defaultValue "")
      text "projectState" (item |> Option.map projectState |> Option.defaultValue "")
      text "projectTotal" (Format.minutes total)
      text "projectBilled" (Format.minutes (counted |> List.sumBy (fun a -> Billing.billableMinutes (billing model) a.Minutes)))
      text "projectEntryCount" (plural counted.Length "entry" "entries")
      flag "projectEmpty" (entries.IsEmpty && model.Store.Reading.IsEmpty)
      flag "projectReading" (not model.Store.Reading.IsEmpty)
      items
          "projectEntries"
          (entries
           |> List.truncate 50
           |> List.map (fun a ->
               [ t "id" a.ActivityId
                 t "detail" (Format.longDate a.Occurrence.LocalDate + (match a.Record with Voided _ -> " · removed from totals" | _ -> ""))
                 t "title" a.Classification.Description
                 t "duration" (Format.minutes a.Minutes)
                 t "href" (hrefOf model (Places.Entry(a.ActivityId, Some a.Occurrence.LocalDate))) ]))
      text "projectTodayHref" (hrefOf model (Places.Day(today, Some id)))
      text "projectWeekHref" (hrefOf model (Places.Week((weekOf model today).Start, Some id)))
      text "projectReportHref" (hrefOf model (Places.Reports { Places.allReports with ProjectId = Some id })) ]
