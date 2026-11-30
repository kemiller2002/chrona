/// Publishing time to Summa (CHX-170, CHX-390, CHX-450; WI-0090): which
/// approved time can be published, which publications can be withdrawn, and
/// the events of the Summa screen (copy the batch, confirm it was handed
/// over, paste Summa's feedback).
///
/// Every rule is the domain's and Summa's contract's: this module only
/// chooses what to ask the store for. The store decides again on the records
/// as read, and everything it records is one commit with the activities.
module Chrona.Engine.App.UpdateSumma

open Chrona.Domain
open Chrona.Domain.Activity
open Chrona.Engine.App.ModelPorts
open Chrona.Engine.App.ModelForms
open Chrona.Engine.App.Model
open Chrona.Engine.App.Update
open Chrona.Engine.App.UpdateCommands
open Chrona.Engine.App.UpdatePlaces

let private reviewConfig (model: Model) : Review.ReviewConfig =
    { ApprovalRequired = model.PeriodConfig.ApprovalRequired }

let private policies (model: Model) = [ Billing.legacyDefault model.Session.OrganizationId ]

/// The time the person holds, theirs and what they read to approve, with the
/// approvals the stored period reviews record.
let internal workflowOf (model: Model) =
    let all = (model.Ledger.Activities |> Map.toList |> List.map snd) @ model.Reviewing

    let ledger: Ledger.Ledger =
        { Activities = all |> List.map (fun a -> a.ActivityId, a) |> Map.ofList
          Audit = [] }

    PeriodReview.workflowWithApprovals ledger model.Reviews

/// Whether this time can be published now: approved where approval is
/// required (by a stored approval of this exact revision), billable,
/// recorded, with a project, and not published already.
let private publishable (model: Model) (workflow: Review.Workflow) (activity: Activity) =
    let config = reviewConfig model

    (match activity.Publication with
     | Unpublished
     | ReadyForPublication
     | AdjustmentRequired -> true
     | NotBillable
     | Published
     | InvoicedExternally -> false)
    && (Review.candidate config (policies model) workflow activity.ActivityId |> Result.isOk)
    && (not config.ApprovalRequired || (Review.coveringApproval workflow activity).IsSome)

let private byDate (activities: Activity list) =
    activities |> List.sortBy (fun a -> a.Occurrence.LocalDate, a.Occurrence.LocalTime, a.ActivityId)

/// The approved time that can be published now, oldest first.
let internal ready (model: Model) =
    let workflow = workflowOf model

    workflow.Ledger.Activities |> Map.toList |> List.map snd |> List.filter (publishable model workflow) |> byDate

/// Billable, recorded time that is not published and cannot be yet:
/// not approved, or without a project.
let internal waiting (model: Model) =
    let workflow = workflowOf model
    let publishableIds = ready model |> List.map _.ActivityId |> Set.ofList

    workflow.Ledger.Activities
    |> Map.toList
    |> List.map snd
    |> List.filter (fun a ->
        a.Record = Recorded
        && a.Billability = Billable
        && a.Publication = Unpublished
        && not (publishableIds.Contains a.ActivityId))
    |> byDate

/// Published time that was corrected so that it is no longer billable as
/// published, whose withdrawal is not yet recorded.
let internal withdrawable (model: Model) =
    let recorded = Set.ofList model.Publications.Withdrawing

    (workflowOf model).Ledger.Activities
    |> Map.toList
    |> List.map snd
    |> List.filter (fun a -> Review.withdrawable a && not (recorded.Contains a.ActivityId))
    |> byDate

/// What a request to the store came to, in words, for the Summa screen.
let internal answered (result: Result<string, string>) (model: Model) =
    let text, refused =
        match result with
        | Ok text -> text, false
        | Error text -> text, true

    { model with
        Summa =
            { model.Summa with
                Answer = text
                Refused = refused
                Applying = false
                // Pasted feedback is kept until it was applied.
                Feedback = if model.Summa.Applying && not refused then "" else model.Summa.Feedback }
        Announcement = text }

let private ask (request: PublicationRequest) (said: string) (model: Model) =
    { clear SummaForm model with
        Summa = { model.Summa with Answer = ""; Refused = false }
        Announcement = said },
    [ Publications request ]

let private refuse (text: string) (model: Model) =
    { model with
        Summa = { model.Summa with Answer = text; Refused = true; Applying = false }
        Announcement = text },
    []

/// The events of the Summa screen.
let internal onSumma (name: string) (key: string option) (value: string) (model: Model) =
    let batch = model.Publications.Batch

    match name with
    | "publishApproved" ->
        match ready model with
        | [] -> refuse "No approved time is waiting to be published." model
        | found -> ask (PublishApproved(found |> List.map _.ActivityId)) $"Publishing {found.Length} activities." model
    | "withdrawPublication" ->
        let id = defaultArg key ""

        match withdrawable model |> List.tryFind (fun a -> a.ActivityId = id) with
        | Some _ -> ask (WithdrawPublications [ id ]) "Recording the withdrawal." model
        | None -> refuse "That publication cannot be withdrawn: its time is still billable as published, or its withdrawal is already recorded." model
    | "copyBatch" when batch <> "" -> { clear SummaForm model with CopyStatus = "" }, [ CopyText(BatchCopy, batch) ]
    | "copyBatch" -> refuse "There is no batch to copy." model
    // Marking a batch handed over cannot be undone, so it asks first.
    | "handedOver" when batch <> "" -> { clear SummaForm model with Summa = { model.Summa with ConfirmingHandoff = true } }, [ FocusControl "hand-off-confirmed" ]
    | "handedOver" -> refuse "There is no batch to hand over." model
    | "handedOverCancel" -> { model with Summa = { model.Summa with ConfirmingHandoff = false } }, [ FocusControl "hand-off-copy" ]
    | "handedOverConfirmed" when model.Summa.ConfirmingHandoff && not model.Publications.Awaiting.IsEmpty ->
        let next, effects = ask (HandedOff model.Publications.Awaiting) "Marking the batch as handed over to Summa." model
        { next with Summa = { next.Summa with ConfirmingHandoff = false } }, effects
    | "handedOverConfirmed" -> { model with Summa = { model.Summa with ConfirmingHandoff = false } }, []
    | "summaFeedback" -> { model with Summa = { model.Summa with Feedback = value } }, []
    | "applyFeedback" when model.Summa.Feedback.Trim() = "" -> refuse "Paste Summa's feedback first: one message per line." model
    | "applyFeedback" ->
        let next, effects = ask (FeedbackPasted model.Summa.Feedback) "Applying Summa's feedback." model
        { next with Summa = { next.Summa with Applying = true } }, effects
    | other -> invalidArg (nameof name) $"Unknown Summa event: {other}"

/// The events the Summa screen sends.
let internal isSummaEvent (name: string) =
    match name with
    | "publishApproved"
    | "withdrawPublication"
    | "copyBatch"
    | "handedOver"
    | "handedOverCancel"
    | "handedOverConfirmed"
    | "summaFeedback"
    | "applyFeedback" -> true
    | _ -> false
