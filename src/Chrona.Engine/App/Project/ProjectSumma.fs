/// The Summa screen (CHX-170, CHX-340, CHX-390, CHX-450; WI-0090): approved
/// time ready to publish, publications that can be withdrawn, the batch to
/// hand over, and Summa's feedback to paste back. Nothing here is a rate, an
/// amount or an invoice; Summa owns those.
module Chrona.Engine.App.ProjectSumma

open Chrona.Domain
open Chrona.Domain.Activity
open Chrona.Engine.View
open Chrona.Engine.App.ModelPorts
open Chrona.Engine.App.ModelForms
open Chrona.Engine.App.Model
open Chrona.Engine.App.ProjectWords
open Chrona.Engine.App.ProjectShell

let private row (model: Model) (activity: Activity) =
    [ t "id" activity.ActivityId
      t "href" (hrefOf model (Places.Entry(activity.ActivityId, Some activity.Occurrence.LocalDate)))
      t "title" activity.Classification.Description
      t "date" (Format.longDate activity.Occurrence.LocalDate)
      t "exact" (Format.minutes activity.Minutes)
      t "billed" $"{Format.minutes (Billing.billableMinutes (Billing.legacyDefault model.Session.OrganizationId) activity.Minutes)} billed" ]

/// Why published time can be withdrawn, in words.
let private withdrawReason (activity: Activity) =
    match activity.Record, activity.Billability with
    | Voided _, _ -> "Removed from the totals after it was published."
    | Superseded _, _ -> "Replaced by a split or merge after it was published."
    | _ -> "No longer billable after it was published."

let internal summaView (model: Model) =
    let status = model.Publications
    let ready = UpdateSumma.ready model
    let waiting = UpdateSumma.waiting model
    let withdrawable = UpdateSumma.withdrawable model
    let may = permits model Access.PublishBillableTime

    let approvalNote =
        if model.PeriodConfig.ApprovalRequired then
            "Only time approved in a period review is published."
        else
            "This organization does not require approval, so billable, classified time can be published."

    [ flag "screenSumma" (shows model ((=) Places.Summa))
      text "summaHref" (hrefOf model Places.Summa)
      // The records were read from GitHub: what Chrona holds for Summa is known.
      flag "summaKnown" status.Known
      flag "summaUnknown" (not status.Known)
      flag "summaMay" may
      flag "summaMayNot" (not may)
      text "summaApprovalNote" approvalNote
      flag "hasSummaReady" (not ready.IsEmpty)
      flag "noSummaReady" ready.IsEmpty
      text "summaReadyTitle" (plural ready.Length "approved activity" "approved activities" + " to publish")
      text "summaReadyTotal" (Format.minutes (ready |> List.sumBy _.Minutes))
      text "summaPublishLabel" (if ready.Length = 1 then "Publish 1 activity" else $"Publish {ready.Length} activities")
      items "summaReady" [ for activity in ready -> row model activity ]
      flag "hasSummaWaiting" (not waiting.IsEmpty)
      text
          "summaWaiting"
          (plural waiting.Length "billable activity is" "billable activities are"
           + " not listed: it is not approved yet, or has no project. It is published once it is.")
      flag "hasSummaWithdraw" (not withdrawable.IsEmpty)
      items "summaWithdraw" [ for activity in withdrawable -> row model activity @ [ t "reason" (withdrawReason activity) ] ]
      flag "hasSummaBatch" (status.Batch <> "")
      text "summaBatchTitle" (plural status.Awaiting.Length "message" "messages" + " to hand over")
      text "summaBatch" status.Batch
      flag "summaConfirming" model.Summa.ConfirmingHandoff
      flag "summaCanHandOver" (status.Batch <> "" && not model.Summa.ConfirmingHandoff)
      text "summaFeedback" model.Summa.Feedback
      flag "summaAnswerRefused" (model.Summa.Answer <> "" && model.Summa.Refused)
      flag "summaAnswerOk" (model.Summa.Answer <> "" && not model.Summa.Refused)
      text "summaAnswer" model.Summa.Answer
      flag "hasSummaProblems" (model.Problems.ContainsKey SummaForm)
      items "summaProblems" (problemItems model SummaForm)
      text "summaDelivered" (plural status.Delivered "message was" "messages were" + " accepted by Summa.") ]
