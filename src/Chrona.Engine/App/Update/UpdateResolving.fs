/// Changes not stored, and records edited outside Chrona (WI-0035): kept,
/// tried again or redone by the person, and outside edits accepted after
/// the usual rules (21, 23, 34, 41).
module Chrona.Engine.App.UpdateResolving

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
open Chrona.Engine.App.UpdateRecording
open Chrona.Engine.App.UpdateCorrections
open Chrona.Engine.App.UpdateReports
open Chrona.Engine.App.UpdatePlaces
open Chrona.Engine.App.UpdatePeriods
open Chrona.Engine.App.UpdateCandidates
open Chrona.Engine.App.UpdateMembers

/// What sending a request again needs the person to hold now (3): the
/// roster may have changed since it was first sent.
let internal requestNeeds (reviews: PeriodReview.PeriodReview list) (request: StoreRequest) =
    [ for activity in request.Activities do
          if activity.Revision = 1 then Access.RecordOwnTime else Access.AmendOwnTime
      if not request.Attestations.IsEmpty then
          Access.AttestOwnDay
      for review in request.Reviews do
          match review.Kind with
          | PeriodReview.Submission -> Access.SubmitOwnTime
          | PeriodReview.Approval -> Access.ApproveTime
          | PeriodReview.Rejection -> Access.RejectTime
          | PeriodReview.Reopening -> PeriodReview.reopeningNeeds reviews review.ActorId review.Period
      for item in request.References do
          match item.Kind with
          | Reference.ActivityType -> Access.ManageActivityTypes
          | Reference.Tag -> Access.ManageTags
          | Reference.Client
          | Reference.Project
          | Reference.Engagement -> Access.ManageProjects
      if not (request.Members.IsEmpty && request.RemovedMembers.IsEmpty) then
          Access.ManageOrganizationSettings ]
    |> List.distinct

/// The page as it is once a request's records are stored.
let internal applyRequest (request: StoreRequest) (model: Model) =
    let members =
        request.Members
        |> List.fold (fun members (m: Access.Membership) -> Map.add m.Principal.PrincipalId m members) model.Roster.Members

    let audited =
        request.Audit |> List.map _.Entry |> List.filter (fun entry -> not (List.contains entry model.Ledger.Audit))

    { model with
        Ledger =
            { Activities = request.Activities |> List.fold (fun activities a -> Map.add a.ActivityId a activities) model.Ledger.Activities
              Audit = model.Ledger.Audit @ audited }
        References =
            { model.References with
                Items = request.References |> List.fold (fun items item -> Map.add (item.Kind, item.Id) item items) model.References.Items }
        Reviews = model.Reviews @ (request.Reviews |> List.filter (fun review -> not (List.contains review model.Reviews)))
        Candidates =
            model.Candidates
            |> List.map (fun candidate ->
                request.Candidates |> List.tryFind (fun decided -> decided.CandidateId = candidate.CandidateId) |> Option.defaultValue candidate)
        Attestations = model.Attestations @ (request.Attestations |> List.filter (fun a -> not (List.contains a model.Attestations)))
        Store =
            { model.Store with
                Audited = model.Store.Audited + audited.Length }
        Roster =
            { model.Roster with
                Members = request.RemovedMembers |> List.fold (fun members id -> Map.remove id members) members } }

let internal withoutCase (caseId: string) (model: Model) =
    { model with Store = { model.Store with Conflicts = model.Store.Conflicts |> List.filter (fun case -> case.Id <> caseId) } }

let internal findCase (caseId: string) (model: Model) =
    model.Store.Conflicts |> List.tryFind (fun case -> case.Id = caseId)

/// The person keeps what is stored and sets their change aside, knowingly.
let internal keepStored (caseId: string) (model: Model) =
    match findCase caseId model with
    | Some _ ->
        { clear ConflictForm (withoutCase caseId model) with
            Announcement = "Your change was set aside. What is stored stays." },
        [ SettleChange caseId ]
    | None -> model, []

/// Sends a refused change, or what is left of it, as a new one: the store
/// decides it again on what is stored then. `model` no longer holds its case.
/// Refused where the person may not make it now (3).
let private sendAgain (ctx: Ctx) (request: StoreRequest) (model: Model) =
    let refusals =
        requestNeeds model.Reviews request
        |> List.choose (fun capability ->
            match Access.authorize model.Roster model.Session.OrganizationId model.Session.ActorId capability with
            | Ok() -> None
            | Error refusal -> Some refusal)

    // It may have waited long: time of a period submitted since is held.
    let held =
        if request.Reviews.IsEmpty then
            PeriodReview.restrictions model.PeriodConfig model.Reviews (PeriodReview.touchedBy model.Ledger.Activities request.Activities)
        else
            []

    match refusals @ held with
    | [] ->
        let request = { request with CommitId = ctx.NewId "COMMIT" }
        let next = applyRequest request model
        Ok({ next with Store = { next.Store with Pending = next.Store.Pending @ [ request ] } }, [ Store request ])
    | refusals -> Error refusals

/// Whether nothing was found wrong with a refused change itself, so it can be
/// sent again as it is.
let retriable (divergences: Reconcile.Divergence list) =
    match divergences with
    | [ Reconcile.KeptChanging ]
    | [ Reconcile.StoreRefused _ ] -> true
    // Refused only because its time was submitted: once that is reopened.
    | _ :: _ -> divergences |> List.forall (function Reconcile.TimeSubmitted _ -> true | _ -> false)
    | [] -> false

/// Sends a change again that was refused only because the repository kept
/// moving, or for a reason that may be gone by now (no access, for example,
/// or time submitted and reopened since):
/// the store decides it again on what is stored then.
let internal retryChange (ctx: Ctx) (caseId: string) (model: Model) =
    match findCase caseId model with
    | Some case when retriable case.Divergences ->
        match sendAgain ctx case.Request (clear ConflictForm (withoutCase caseId model)) with
        | Ok(next, effects) -> { next with Announcement = "Trying your change again." }, effects @ [ SettleChange caseId ]
        | Error refusals -> withProblems ConflictForm refusals model, []
    | _ -> model, []

/// The local wall-clock text a form shows for an instant.
let internal formTime (zone: Zone) (instant: DateTimeOffset) =
    let local = occurrence zone instant
    Format.isoDate local.LocalDate, local.LocalTime.ToString("HH:mm", Globalization.CultureInfo.InvariantCulture)

/// Whether one entry of a change can be redone apart from the rest: it is the
/// only one, or all are new entries that do not depend on each other. The
/// parts of a split or merge, or of a decided observation, stand together.
let internal separable (request: StoreRequest) =
    request.Activities.Length < 2
    || (request.Candidates.IsEmpty && request.Reviews.IsEmpty && request.Activities |> List.forall (fun a -> a.Revision = 1))

/// What is left of a change without one of its entries, and without what was
/// audited of that entry alone. None: nothing is.
let private without (activityId: string) (request: StoreRequest) =
    match request.Activities |> List.filter (fun a -> a.ActivityId <> activityId) with
    | [] -> None
    | rest ->
        Some
            { request with
                Activities = rest
                Audit = request.Audit |> List.filter (fun audited -> audited.Entry.ActivityIds <> [ activityId ]) }

/// The person redoes their version of one activity on what is stored now,
/// through the usual forms and rules: a changed classification goes into
/// the correction form of the current version; new time that overlapped
/// goes back into the manual entry form. The change is then theirs to save;
/// its other entries are sent again, and decided on what is stored then.
let internal redoChange (ctx: Ctx) (caseId: string) (activityId: string) (model: Model) =
    let case = findCase caseId model |> Option.filter (fun case -> separable case.Request)

    /// The case is settled: the entry is in a form, the rest is on its way.
    let settled (activityId: string) (announcement: string) =
        match case |> Option.bind (fun case -> without activityId case.Request) with
        | None -> Ok({ clear ConflictForm (withoutCase caseId model) with Announcement = announcement }, [ SettleChange caseId ])
        | Some rest ->
            sendAgain ctx rest (clear ConflictForm (withoutCase caseId model))
            |> Result.map (fun (next, effects) ->
                { next with Announcement = $"{announcement} The other entries of that change are being saved." }, effects @ [ SettleChange caseId ])

    let opened (place: Places.Place) (result: Result<Model * Effect list, Diagnostic list>) (form: Model -> Model) =
        match result with
        | Error refusals -> withProblems ConflictForm refusals model, []
        | Ok(next, effects) ->
            let moved, more = navigate place (form next)
            moved, more @ effects

    let divergence =
        case
        |> Option.bind (fun case ->
            case.Divergences
            |> List.tryFind (function
                | Reconcile.ActivityChanged(mine, _)
                | Reconcile.OverlapsStored(mine, _) -> activityId = "" || mine.ActivityId = activityId
                | _ -> false))

    match divergence, model.Zone with
    | Some(Reconcile.ActivityChanged(mine, Some _)), _ ->
        let activityId = mine.ActivityId

        match openDetail model activityId with
        | Some current when model.Ledger.Activities[activityId].Record = Recorded ->
            opened
                (Places.Entry(activityId, Some mine.Occurrence.LocalDate))
                (settled activityId "Your version is in the correction form, on the current record. Save it to apply it.")
                (fun next -> { next with Detail = Some { current with Amend = ofClassification mine.Classification } })
        | _ -> model, []
    | Some(Reconcile.OverlapsStored(mine, _)), Some zone when mine.Revision = 1 ->
        let startDate, startTime, endDate, endTime =
            match mine.Timing with
            | Interval(start, finish) ->
                let sd, st = formTime zone start
                let ed, et = formTime zone finish
                sd, st, ed, et
            | DurationOnDate _ ->
                let date = Format.isoDate mine.Occurrence.LocalDate
                date, "", date, ""

        opened
            Places.Track
            (settled mine.ActivityId "Your entry is back in the form. Change its time so it no longer overlaps, then save it.")
            (fun next ->
                { next with
                    Manual =
                        { Classification = ofClassification mine.Classification
                          StartDate = startDate
                          StartTime = startTime
                          EndDate = endDate
                          EndTime = endTime
                          Reason = defaultArg mine.Reason "" } })
    | _ -> model, []

/// The person accepts a record of theirs edited outside Chrona, after it
/// passes the rules of a recorded activity (41). It is stored as Chrona's
/// next revision of it.
let internal acceptOutsideEdit (ctx: Ctx) (activityId: string) (model: Model) =
    match model.Store.Held |> List.tryFind (fun a -> a.ActivityId = activityId), zoneOrProblem model with
    | None, _ -> model, []
    | _, Error problems -> withProblems OutsideEditForm problems model, []
    | Some held, Ok zone ->
        let trusted = model.Ledger.Activities |> Map.toList |> List.map snd

        let accepted =
            Persistence.acceptance (commandContext ctx model zone) model.Roster trusted held
            |> Result.bind (fun accepted ->
                // Time submitted is not changed from outside either, nor
                // moved out of the submission that covers it.
                let covering =
                    PeriodReview.held model.Reviews accepted.ActorId
                    |> List.filter (fun last -> last.Covered |> List.exists (fun (id, _) -> id = accepted.ActivityId))
                    |> List.map (fun last -> SubmittedPeriodRestriction last.Period.Start)

                match PeriodReview.restrictions model.PeriodConfig model.Reviews (PeriodReview.touchedBy Map.empty [ accepted ]) @ covering |> List.distinct with
                | [] -> Ok accepted
                | restricted -> Error restricted)

        match accepted with
        | Error problems -> withProblems OutsideEditForm problems model, []
        | Ok accepted ->
            // Accepting is audited like any change to a record (25).
            let entry: Ledger.AuditEntry =
                { Performer = model.Session.ActorId
                  At = ctx.Now
                  Source = "chrona-web"
                  Command = "accept-outside-edit"
                  ActivityIds = [ activityId ]
                  PriorRevisions = [ activityId, held.Revision ]
                  ResultingRevisions = [ activityId, accepted.Revision ]
                  Reason = None
                  CorrelationId = None }

            let request =
                { emptyRequest (ctx.NewId "COMMIT") with
                    Activities = [ accepted ]
                    Accepted = [ held ]
                    Audit = AuditRecord.place [ accepted ] [ entry ] }

            let heldPath =
                ActivityRecord.path held |> Result.toOption |> Option.map Arca.RelativePath.render

            { clear OutsideEditForm model with
                Ledger =
                    { Activities = Map.add activityId accepted model.Ledger.Activities
                      Audit = model.Ledger.Audit @ [ entry ] }
                Store =
                    { model.Store with
                        Held = model.Store.Held |> List.filter (fun a -> a.ActivityId <> activityId)
                        Integrity =
                            model.Store.Integrity
                            |> List.filter (function
                                | ExternalEdit path -> Some path <> heldPath
                                | _ -> true)
                        Pending = model.Store.Pending @ [ request ]
                        Audited = model.Ledger.Audit.Length + 1 }
                Announcement = $"Accepted the outside change to \"{accepted.Classification.Description}\"." },
            [ Store request ]
