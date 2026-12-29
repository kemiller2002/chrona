/// Periods under review (WI-0036): settings, submitting, reopening, and
/// approving or returning another person's submission (14, 15).
module Chrona.Engine.App.UpdatePeriods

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

/// The period on screen: the period page's, or the one holding today.
let selectedPeriod (model: Model) = Periods.containing model.PeriodConfig (selectedDate model)

/// Saves the organization's period settings as edited (15): the stored
/// configuration's next revision.
let internal savePeriodSettings (ctx: Ctx) (model: Model) =
    let saved: PeriodConfigRecord.StoredPeriods =
        { Config = model.PeriodConfig
          Revision = model.PeriodsStored |> Option.map (fun stored -> stored.Revision + 1) |> Option.defaultValue 1
          ChangedBy = model.Session.ActorId
          ChangedAt = ctx.Now }

    { clear PeriodForm model with
        PeriodsStored = Some saved
        Announcement = "Period settings saved." }
    |> sendRequest { emptyRequest (ctx.NewId "COMMIT") with Periods = Some saved }

/// Sends review steps with the activities they changed and their audit
/// entries, as one change.
let internal sendReviews (ctx: Ctx) (changedActivities: Activity list) (entries: Ledger.AuditEntry list) (reviews: PeriodReview.PeriodReview list) (model: Model) =
    sendRequest
        { emptyRequest (ctx.NewId "COMMIT") with
            Activities = changedActivities
            Reviews = reviews
            Audit = AuditRecord.place changedActivities entries }
        { model with Reviews = model.Reviews @ reviews }

let private spanText (period: Periods.Period) = $"{Format.longDate period.Start} to {Format.longDate period.Finish}"

/// A period is submitted or reopened whole: not while a month of it is still
/// unread, or time in it would be left out. It is read again meanwhile.
let private stillReading (period: Periods.Period) (model: Model) =
    model |> withProblems ReviewForm [ PeriodNotRead period.Start ] |> readNeeded

/// Whether the person may reopen this submission of theirs, as it stands.
let mayReopen (model: Model) (submission: PeriodReview.PeriodReview) =
    PeriodReview.reopeningNeeds model.Reviews submission.ActorId submission.Period
    |> Access.authorize model.Roster model.Session.OrganizationId model.Session.ActorId
    |> Result.isOk

/// Submits what is not submitted yet of the person's period on screen (14).
let internal submitPeriod (ctx: Ctx) (model: Model) =
    let period = selectedPeriod model

    match zoneOrProblem model with
    | Error problems -> withProblems ReviewForm problems model, []
    | Ok _ when not (monthsRead model period) -> stillReading period model
    | Ok zone ->
        match PeriodReview.submitRest (commandContext ctx model zone) model.PeriodConfig model.Reviews (ctx.NewId "SUB") period model.Ledger with
        | Error problems -> withProblems ReviewForm (List.distinct problems) model, []
        | Ok(ledger, reviews) ->
            let entries = ledger.Audit |> List.skip model.Ledger.Audit.Length
            let spans = reviews |> List.map (_.Period >> spanText) |> String.concat ", and "

            { clear ReviewForm model with
                Ledger = ledger
                Store = { model.Store with Audited = ledger.Audit.Length }
                Announcement = if model.PeriodConfig.ApprovalRequired then $"Submitted {spans} for approval." else $"Submitted {spans}." }
            |> sendReviews ctx (changed model.Ledger ledger) entries reviews

/// Reopens the person's own period on screen, or the submission of theirs
/// named (one made for another period length; 14), with the reason:
/// withdrawing a submission nobody approved needs only that they may submit;
/// reopening approved time needs that they may reopen time.
let internal reopenPeriod (ctx: Ctx) (submissionId: string option) (model: Model) =
    let actorId = model.Session.ActorId

    let period =
        submissionId
        |> Option.bind (fun id -> PeriodReview.held model.Reviews actorId |> List.tryFind (fun last -> last.SubmissionId = id))
        |> Option.map _.Period
        |> Option.defaultValue (selectedPeriod model)

    let needed = PeriodReview.reopeningNeeds model.Reviews actorId period

    match Access.authorize model.Roster model.Session.OrganizationId actorId needed, zoneOrProblem model with
    | Error refusal, _ -> withProblems ReviewForm [ refusal ] model, []
    | _, Error problems -> withProblems ReviewForm problems model, []
    | Ok(), Ok _ when not (monthsRead model period) -> stillReading period model
    | Ok(), Ok zone ->
        match PeriodReview.reopenAll (commandContext ctx model zone) model.PeriodConfig model.Reviews actorId period model.ReopenReason model.Ledger with
        | Error problems -> withProblems ReviewForm (List.distinct problems) model, []
        | Ok(ledger, reviews) ->
            let entries = ledger.Audit |> List.skip model.Ledger.Audit.Length

            { clear ReviewForm model with
                Ledger = ledger
                ReopenReason = ""
                Store = { model.Store with Audited = ledger.Audit.Length }
                Announcement = $"Reopened {spanText period}. Its time can be changed again." }
            |> sendReviews ctx (changed model.Ledger ledger) entries reviews

/// Approves or returns another person's submission (14), over their time
/// as read for review.
let internal decideSubmission (ctx: Ctx) (approve: bool) (submissionId: string) (model: Model) =
    match zoneOrProblem model with
    | Error problems -> withProblems ReviewForm problems model, []
    | Ok zone ->
        let theirs: Ledger.Ledger =
            { Activities = model.Reviewing |> List.map (fun a -> a.ActivityId, a) |> Map.ofList
              Audit = [] }

        let note = model.ReviewNotes.TryFind submissionId |> Option.map _.Trim() |> Option.filter ((<>) "")
        let context = commandContext ctx model zone

        let decided =
            if approve then
                PeriodReview.approve context model.PeriodConfig model.Reviews submissionId note theirs
            else
                PeriodReview.reject context model.PeriodConfig model.Reviews submissionId (defaultArg note "") theirs

        match decided with
        | Error problems -> withProblems ReviewForm (List.distinct problems) model, []
        | Ok(ledger, review) ->
            let decidedActivities = changed theirs ledger
            let names = model.Roster.Members.TryFind review.ActorId |> Option.map _.Principal.DisplayName |> Option.defaultValue review.ActorId

            { clear ReviewForm model with
                Reviewing =
                    model.Reviewing
                    |> List.map (fun a -> decidedActivities |> List.tryFind (fun d -> d.ActivityId = a.ActivityId) |> Option.defaultValue a)
                ReviewNotes = model.ReviewNotes.Remove submissionId
                Announcement =
                    if approve then
                        $"Approved {names}'s time, {Format.longDate review.Period.Start} to {Format.longDate review.Period.Finish}."
                    else
                        $"Returned {names}'s time, {Format.longDate review.Period.Start} to {Format.longDate review.Period.Finish}, for correction." }
            |> sendReviews ctx decidedActivities ledger.Audit [ review ]
