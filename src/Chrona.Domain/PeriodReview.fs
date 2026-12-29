/// A person's timesheet period under review (requirements expansion 14, 15,
/// 26; WI-0036): the submissions, approvals, rejections and reopenings
/// made of it, kept as immutable records, and what they make of the period.
///
/// A period is open until its time is submitted. Submitted, it waits for
/// approval where the organization requires it, and is closed otherwise;
/// approved, it is closed. Rejected or reopened, it is open again, for
/// correction. While a period waits for approval or is closed, its time is
/// not changed, not added to and not attested: it is reopened first
/// (`CHRONA.REVIEW.SUBMITTED_PERIOD`).
///
/// A submission holds the days it was made for, whatever the organization's
/// period length becomes later. No two submissions that hold a person's time
/// cover the same day: under a new period length, only the days not
/// submitted yet are submitted, and each submission is reopened as it was
/// made.
///
/// Pure.
module Chrona.Domain.PeriodReview

open System
open Chrona.Domain.Diagnostics
open Chrona.Domain.Activity
open Chrona.Domain.Periods

/// What was done to a person's period.
type ReviewKind =
    | Submission
    | Approval
    | Rejection
    | Reopening

/// One step of a period's review, as recorded.
type PeriodReview =
    { Kind: ReviewKind
      /// Whose time.
      ActorId: string
      Period: Period
      /// The submission this step belongs to: the submission's own id, or
      /// the one approved, rejected or reopened.
      SubmissionId: string
      /// Who acted: the person submitting, the approver, the reviewer who
      /// rejected, or whoever reopened.
      By: string
      At: DateTimeOffset
      /// The exact activity revisions covered (14).
      Covered: Review.Covered
      /// The approval's optional note, the rejection's reason, or the
      /// reopening's reason.
      Note: string option }

/// What a person's period is now.
type PeriodState =
    /// Nothing submitted, or rejected or reopened since: time can change.
    | Open
    /// Submitted, waiting for approval.
    | AwaitingApproval of submission: PeriodReview
    /// Submitted where no approval is required, or approved.
    | Closed of last: PeriodReview
    /// Rejected: open for correction, with the reason.
    | Returned of rejection: PeriodReview

let kindName =
    function
    | Submission -> "submission"
    | Approval -> "approval"
    | Rejection -> "rejection"
    | Reopening -> "reopening"

let kindOf =
    function
    | "submission" -> Some Submission
    | "approval" -> Some Approval
    | "rejection" -> Some Rejection
    | "reopening" -> Some Reopening
    | _ -> None

/// Where a step comes in a period's review: a submission, then its
/// decision, then a reopening. Steps made at the same instant follow it.
let private rank =
    function
    | Submission -> 0
    | Approval
    | Rejection -> 1
    | Reopening -> 2

/// Whether a submission's steps end it: returned or reopened, it holds
/// nothing any more, whenever the clocks that made its steps say that was.
let private ended (steps: PeriodReview list) =
    steps |> List.exists (fun step -> step.Kind = Rejection || step.Kind = Reopening)

/// The steps of one person's period by submission, each in the order steps
/// are made: the submissions that ended first, then those that hold.
let private bySubmission (reviews: PeriodReview list) (actorId: string) (period: Period) =
    reviews
    |> List.filter (fun review -> review.ActorId = actorId && review.Period = period)
    |> List.groupBy _.SubmissionId
    |> List.map (fun (_, steps) -> steps |> List.sortBy (fun step -> rank step.Kind, step.At))
    |> List.sortBy (fun steps -> not (ended steps), steps.Head.At)

/// The reviews of one person's period, in the order they were made. Devices'
/// clocks differ, so a step follows the submission it belongs to, and a
/// submission not ended follows those that were, whatever the instants say.
let ofPeriod (reviews: PeriodReview list) (actorId: string) (period: Period) =
    bySubmission reviews actorId period |> List.concat

/// What the reviews make of a person's period.
let stateOf (approvalRequired: bool) (reviews: PeriodReview list) (actorId: string) (period: Period) =
    match ofPeriod reviews actorId period |> List.tryLast with
    | None -> Open
    | Some({ Kind = Submission } as last) when approvalRequired -> AwaitingApproval last
    | Some({ Kind = Submission } as last) -> Closed last
    | Some({ Kind = Approval } as last) -> Closed last
    | Some({ Kind = Rejection } as last) -> Returned last
    | Some { Kind = Reopening } -> Open

/// Whether time in the period is held as it is: submitted or closed.
let isHeld =
    function
    | AwaitingApproval _
    | Closed _ -> true
    | Open
    | Returned _ -> false

let private overlap (a: Period) (b: Period) = a.Start <= b.Finish && b.Start <= a.Finish

/// The last step of each of a person's periods, by its first day.
let private lastSteps (reviews: PeriodReview list) (actorId: string) =
    reviews
    |> List.filter (fun review -> review.ActorId = actorId)
    |> List.map _.Period
    |> List.distinct
    |> List.choose (ofPeriod reviews actorId >> List.tryLast)
    |> List.sortBy (fun last -> last.Period.Start, last.Period.Finish)

/// The last step of each submission that holds a person's time: made for
/// whatever period length was in force then.
let held (reviews: PeriodReview list) (actorId: string) =
    lastSteps reviews actorId
    |> List.filter (fun last ->
        match last.Kind with
        | Submission
        | Approval -> true
        | Rejection
        | Reopening -> false)

/// The submissions holding a person's time on any day of a period.
let heldIn (reviews: PeriodReview list) (actorId: string) (period: Period) =
    held reviews actorId |> List.filter (fun last -> overlap last.Period period)

/// Whether a submission is stored and still holds its period.
let isLive (reviews: PeriodReview list) (step: PeriodReview) =
    bySubmission reviews step.ActorId step.Period
    |> List.exists (fun steps -> steps.Head.SubmissionId = step.SubmissionId && not (ended steps))

/// What reopening a person's period needs them to hold: withdrawing what
/// they submitted themselves, and nobody approved, only that they may
/// submit; approved time, that they may reopen time.
let reopeningNeeds (reviews: PeriodReview list) (actorId: string) (period: Period) =
    let steps = bySubmission reviews actorId period |> List.filter (ended >> not) |> List.concat

    if steps |> List.forall (fun step -> step.Kind = Submission && step.By = actorId) then
        Access.SubmitOwnTime
    else
        Access.ReopenTime

/// The parts of a period a submission returned for correction covered, not
/// submitted again since.
let returnedIn (reviews: PeriodReview list) (actorId: string) (period: Period) =
    lastSteps reviews actorId
    |> List.filter (fun last ->
        last.Kind = Rejection
        && overlap last.Period period
        && (let submittedAt (id: string) = reviews |> List.filter (fun step -> step.SubmissionId = id) |> List.map _.At |> List.min

            reviews
            |> List.forall (fun other ->
                other.ActorId <> actorId
                || not (overlap other.Period last.Period)
                || submittedAt other.SubmissionId <= submittedAt last.SubmissionId)))

/// The days of a period no submission holds, as unbroken runs.
let unsubmittedDays (reviews: PeriodReview list) (actorId: string) (period: Period) : Period list =
    heldIn reviews actorId period
    |> List.fold
        (fun runs last ->
            runs
            |> List.collect (fun run ->
                if not (overlap run last.Period) then
                    [ run ]
                else
                    [ if run.Start < last.Period.Start then { run with Finish = last.Period.Start.AddDays -1 }
                      if run.Finish > last.Period.Finish then { run with Start = last.Period.Finish.AddDays 1 } ]))
        [ period ]

/// Why changing time on these (person, business date) pairs is refused: one
/// diagnostic per submission that holds them. The configuration in force now
/// does not matter: what was submitted stays held as it was submitted.
let restrictions (_: PeriodConfig) (reviews: PeriodReview list) (touched: (string * DateOnly) list) =
    touched
    |> List.distinct
    |> List.collect (fun (actorId, date) -> heldIn reviews actorId { Start = date; Finish = date } |> List.map (fun last -> actorId, last.Period))
    |> List.distinct
    |> List.map (fun (_, period) -> SubmittedPeriodRestriction period.Start)

/// Where an activity is, and where it was, for `restrictions`: moving time
/// out of a held period changes that period too.
let touchedBy (before: Map<string, Activity>) (changed: Activity list) =
    changed
    |> List.collect (fun activity ->
        [ activity.ActorId, activity.Occurrence.LocalDate
          match before.TryFind activity.ActivityId with
          | Some earlier -> earlier.ActorId, earlier.Occurrence.LocalDate
          | None -> () ])
    |> List.distinct

/// Submissions as the review workflow knows them, by id.
let submissions (reviews: PeriodReview list) : Map<string, Review.Submission> =
    reviews
    |> List.filter (fun review -> review.Kind = Submission)
    |> List.map (fun review ->
        review.SubmissionId,
        ({ SubmissionId = review.SubmissionId
           Period = review.Period.Start, review.Period.Finish
           Covered = review.Covered
           SubmittedBy = review.ActorId
           At = review.At }: Review.Submission))
    |> Map.ofList

/// The submissions waiting for approval, oldest first: each person's period
/// whose last step is its submission.
let awaitingApproval (approvalRequired: bool) (reviews: PeriodReview list) =
    reviews
    |> List.map (fun review -> review.ActorId, review.Period)
    |> List.distinct
    |> List.choose (fun (actorId, period) ->
        match stateOf approvalRequired reviews actorId period with
        | AwaitingApproval submission -> Some submission
        | _ -> None)
    |> List.sortBy _.At

/// The time a person can submit for a period: what they recorded in it that
/// is not voided or superseded.
let submittable (actorId: string) (period: Period) (activities: Activity list) =
    activities
    |> List.filter (fun a -> a.ActorId = actorId && consumesTime a && contains period a.Occurrence.LocalDate)

/// The time on a submission's days that was not part of it: stored
/// elsewhere while it was made, by a Chrona that did not check. Nobody
/// reviews it until the submission is reopened and made again.
let uncovered (reviews: PeriodReview list) (actorId: string) (period: Period) (activities: Activity list) =
    let holding = heldIn reviews actorId period
    let covered = holding |> List.collect _.Covered |> List.map fst |> Set.ofList

    submittable actorId period activities
    |> List.filter (fun a ->
        holding |> List.exists (fun last -> contains last.Period a.Occurrence.LocalDate)
        && (not (covered.Contains a.ActivityId)
            || (match a.Review with
                | Submitted
                | Approved -> false
                | _ -> true)))

/// The review workflow over the ledger, with the submissions recorded.
let workflowOf (ledger: Ledger.Ledger) (reviews: PeriodReview list) =
    { Review.start ledger with Submissions = submissions reviews }

/// The approvals the stored review steps record, oldest first: the exact
/// activity revisions each covered, which is what publication checks
/// (`Billing.billableTime`). An approval is a stored step, never inferred
/// from an activity's own review status.
let approvalsOf (reviews: PeriodReview list) : Review.Approval list =
    reviews
    |> List.filter (fun review -> review.Kind = Approval)
    |> List.sortBy _.At
    |> List.map (fun review ->
        { SubmissionId = review.SubmissionId
          Approver = review.By
          At = review.At
          Period = review.Period.Start, review.Period.Finish
          Covered = review.Covered
          Note = review.Note })

/// The review workflow over the ledger, with the stored submissions and
/// approvals: what publishing time is decided on.
let workflowWithApprovals (ledger: Ledger.Ledger) (reviews: PeriodReview list) =
    { workflowOf ledger reviews with Approvals = approvalsOf reviews }

/// Submits a person's period (14): every activity of theirs in it, at its
/// exact revision. Refused while a submission holds any day of it, or when
/// there is nothing in it to submit.
let submit
    (context: Ledger.CommandContext)
    (config: PeriodConfig)
    (reviews: PeriodReview list)
    (submissionId: string)
    (period: Period)
    (ledger: Ledger.Ledger)
    =
    let actorId = context.Performer
    let mine = submittable actorId period (ledger.Activities |> Map.toList |> List.map snd)

    match heldIn reviews actorId period, mine with
    | last :: _, _ -> Error [ SubmittedPeriodRestriction last.Period.Start ]
    | [], [] -> Error [ NoTimeToSubmit period.Start ]
    | [], items ->
        Review.submit context submissionId (period.Start, period.Finish) (items |> List.map _.ActivityId) (workflowOf ledger reviews)
        |> Result.map (fun workflow ->
            let submission = workflow.Submissions[submissionId]

            workflow.Ledger,
            { Kind = Submission
              ActorId = actorId
              Period = period
              SubmissionId = submissionId
              By = actorId
              At = context.At
              Covered = submission.Covered
              Note = None })

/// Submits what is not submitted yet of a person's period: one submission
/// where nothing in it was submitted before, otherwise one for each unbroken
/// run of days left that has time. `submissionId` names the first; the ids
/// of the others are made from it.
let submitRest
    (context: Ledger.CommandContext)
    (config: PeriodConfig)
    (reviews: PeriodReview list)
    (submissionId: string)
    (period: Period)
    (ledger: Ledger.Ledger)
    =
    let actorId = context.Performer
    let all = ledger.Activities |> Map.toList |> List.map snd
    let runs = unsubmittedDays reviews actorId period |> List.filter (fun run -> not (submittable actorId run all).IsEmpty)

    match runs, heldIn reviews actorId period with
    | [], last :: _ -> Error [ SubmittedPeriodRestriction last.Period.Start ]
    | [], [] -> Error [ NoTimeToSubmit period.Start ]
    | _ ->
        runs
        |> List.indexed
        |> List.fold
            (fun state (index, run) ->
                state
                |> Result.bind (fun (ledger, made) ->
                    let id = if index = 0 then submissionId else $"{submissionId}-{index + 1}"
                    submit context config reviews id run ledger |> Result.map (fun (next, review) -> next, made @ [ review ])))
            (Ok(ledger, []))

let private awaiting (config: PeriodConfig) (reviews: PeriodReview list) (submissionId: string) =
    awaitingApproval config.ApprovalRequired reviews
    |> List.tryFind (fun review -> review.SubmissionId = submissionId)

/// Approves a submission waiting for approval (14): the approver, the time,
/// the period, the exact revisions and an optional note. Refused when any
/// covered activity changed since it was submitted (stale).
let approve
    (context: Ledger.CommandContext)
    (config: PeriodConfig)
    (reviews: PeriodReview list)
    (submissionId: string)
    (note: string option)
    (ledger: Ledger.Ledger)
    =
    match awaiting config reviews submissionId with
    | None when not config.ApprovalRequired -> Error [ ApprovalNotEnabled ]
    | None -> Error [ UnknownSubmission submissionId ]
    | Some submission ->
        Review.approve { ApprovalRequired = config.ApprovalRequired } context submissionId note (workflowOf ledger reviews)
        |> Result.map (fun workflow ->
            workflow.Ledger,
            { submission with
                Kind = Approval
                By = context.Performer
                At = context.At
                Note = note })

/// Rejects a submission waiting for approval (14), with the reason; the
/// period is open again for correction.
let reject
    (context: Ledger.CommandContext)
    (config: PeriodConfig)
    (reviews: PeriodReview list)
    (submissionId: string)
    (reason: string)
    (ledger: Ledger.Ledger)
    =
    match awaiting config reviews submissionId with
    | None -> Error [ UnknownSubmission submissionId ]
    | Some _ when String.IsNullOrWhiteSpace reason -> Error [ MissingField "reason" ]
    | Some submission ->
        Review.reject context submissionId (reason.Trim()) (workflowOf ledger reviews)
        |> Result.map (fun workflow ->
            workflow.Ledger,
            { submission with
                Kind = Rejection
                By = context.Performer
                At = context.At
                Note = Some(reason.Trim()) })

/// Reopens a person's held period (14: an explicit legal transition), with
/// the reason: its submitted or approved time becomes open again. `period`
/// is the one submitted, whatever the period length is now. Time another
/// submission holds too (one made before submissions stopped overlapping)
/// stays as it is until that one is reopened.
let reopen
    (context: Ledger.CommandContext)
    (config: PeriodConfig)
    (reviews: PeriodReview list)
    (actorId: string)
    (period: Period)
    (reason: string)
    (ledger: Ledger.Ledger)
    =
    let last =
        match stateOf config.ApprovalRequired reviews actorId period with
        | AwaitingApproval last
        | Closed last -> Some last
        | Open
        | Returned _ -> None

    match last with
    | None -> Error [ IllegalTransition("Open", "reopen") ]
    | Some _ when String.IsNullOrWhiteSpace reason -> Error [ MissingField "reason" ]
    | Some last ->
        let covered = last.Covered |> List.map fst |> Set.ofList
        let others = heldIn reviews actorId period |> List.filter (fun other -> other.Period <> period)

        let ids =
            ledger.Activities
            |> Map.toList
            |> List.filter (fun (id, a) ->
                let date = a.Occurrence.LocalDate

                (covered.Contains id || (a.ActorId = actorId && contains period date))
                && not (others |> List.exists (fun other -> contains other.Period date))
                && (match a.Review with
                    | Submitted
                    | Approved -> true
                    | _ -> false))
            |> List.map fst

        Review.reopen context (reason.Trim()) ids (Review.start ledger)
        |> Result.map (fun workflow ->
            workflow.Ledger,
            { last with
                Kind = Reopening
                By = context.Performer
                At = context.At
                Note = Some(reason.Trim()) })

/// Reopens a person's period whole: every submission of it that holds, where
/// an older Chrona stored the same period submitted twice. Each step is made
/// an instant after the one before, since its record is named by it.
let reopenAll
    (context: Ledger.CommandContext)
    (config: PeriodConfig)
    (reviews: PeriodReview list)
    (actorId: string)
    (period: Period)
    (reason: string)
    (ledger: Ledger.Ledger)
    =
    reopen context config reviews actorId period reason ledger
    |> Result.map (fun (reopened, first) ->
        let others =
            bySubmission reviews actorId period
            |> List.filter (ended >> not)
            |> List.map List.last
            |> List.filter (fun last -> last.SubmissionId <> first.SubmissionId)
            |> List.mapi (fun index last ->
                { last with
                    Kind = Reopening
                    By = first.By
                    At = first.At.AddTicks(int64 (index + 1))
                    Note = first.Note })

        reopened, first :: others)
