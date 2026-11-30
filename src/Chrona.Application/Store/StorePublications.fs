/// Handing publications to Summa and applying its feedback, through the store
/// port (CHX-170, CHX-390, CHX-450; WI-0089, DF-CHRONA-2026-0008).
///
/// The batch is the endpoint Summa has today (`Transport.Handoff`): the person
/// copies the messages recorded for Summa, hands them to Summa's import, and
/// confirms it; Summa's feedback is pasted back, one message per line. There
/// is no automatic feed, and none is made here.
///
/// Each request is decided by the pure `Outbox` and `Transport` rules on what
/// is stored, and made durable in one commit, conditioned on the records as
/// read: the publication records, the feedback receipts and the activities
/// the feedback changed (with their audit entries and the activity index)
/// land together or not at all, so a receipt never exists without its effect
/// and feedback is applied once on every device. Only while the records are
/// read from GitHub and nothing of this page's own waits to be sent, as the
/// inboxes are (`InboxPass`): a request that cannot be made durable changes
/// nothing, and says why.
module internal Chrona.Application.StorePublications

open System
open Arca
open Summa.Contracts
open Summa.Contracts.ChronaBilling.V1
open Chrona.Domain
open Chrona.Domain.Diagnostics
open Chrona.Summa
open Chrona.Engine.App
open Chrona.Engine.App.ModelPorts
open Chrona.Application.Store
open Chrona.Application.StoreState
open Chrona.Application.StoreUnsentQueue
open Chrona.Application.StoreIndex
open Chrona.Application.StorePage
open Chrona.Application.StoreReads
open Chrona.Application.StorePublicationStatus

let private failed (reason: string) = [ Update.PublicationAnswered(Error reason) ]

let private plural (count: int) (one: string) (many: string) = if count = 1 then $"1 {one}" else $"{count} {many}"

/// The publication a piece of feedback names, when it can be read.
let private publicationOf (text: string) =
    match Codec.decodeFeedback text with
    | Ok(InvoicedExternally found) -> Some found.PublicationId
    | Ok(AdjustmentNeeded found) -> Some found.PublicationId
    | Error _ -> None

/// Whose time, and which months of it, this feedback is about and this page
/// has not read: applying it to activities that were not read would record it
/// as not applied for good, so they are read first.
let private unread (state: Opened) (loaded: PublicationRecord.Loaded) (texts: string list) =
    texts
    |> List.choose publicationOf
    |> List.choose (fun id -> Outbox.publication id loaded.Outbox)
    |> List.choose (sourceOf loaded.Outbox)
    |> List.distinct
    |> List.filter (fun (actor, month) ->
        if actor = state.Session.ActorId then
            not (state.Months.Contains month)
        else
            not (state.Others.Contains(actor, month)))

/// Why activities were refused, in words, with the stable codes.
let private refusedBecause (what: string) (refusals: Publishing.Refusal list) =
    let each =
        refusals
        |> List.map (fun refusal -> $"{refusal.ActivityId} ({describeAll refusal.Diagnostics})")
        |> String.concat ", "

    $"{what}: {each}. Nothing changed."

/// What a request does to the outbox and the workflow restored from it.
let private decide
    (config: Review.ReviewConfig)
    (context: Ledger.CommandContext)
    (organizationId: string)
    (request: PublicationRequest)
    (workflow: Review.Workflow, outbox: Outbox.Outbox)
    =
    match request with
    | PublishApproved ids ->
        match Publishing.publishApproved config [ Billing.legacyDefault organizationId ] context ids (workflow, outbox) with
        | Error refusals -> Error(refusedBecause "These cannot be published" refusals)
        | Ok(next, recorded, entries) ->
            Ok(next, recorded, plural entries.Length "activity" "activities" + " published, recorded for Summa. Hand the batch over next.")
    | WithdrawPublications ids ->
        match Publishing.withdrawAll context ids (workflow, outbox) with
        | Error refusals -> Error(refusedBecause "These cannot be withdrawn" refusals)
        | Ok(recorded, entries) ->
            Ok(workflow, recorded, plural entries.Length "withdrawal" "withdrawals" + " recorded for Summa. Hand the batch over next.")
    | HandedOff ids ->
        let due = Outbox.due outbox |> List.map _.MessageId |> Set.ofList
        let handed = ids |> List.filter due.Contains

        if handed.IsEmpty then
            Error "None of these messages is waiting to be handed over; nothing changed."
        else
            Ok(workflow, Transport.Handoff.handedOff context.At handed outbox, $"{handed.Length} marked as handed over to Summa.")
    | FeedbackPasted text ->
        match Transport.Handoff.lines text with
        | [] -> Error "Nothing was pasted; nothing changed."
        | lines ->
            let next, recorded, received = Transport.applyFeedback context organizationId lines (workflow, outbox)
            let applied = received |> List.filter (fun receipt -> receipt.Outcome = Outbox.Applied) |> List.length
            let kept = received.Length - applied
            let already = lines.Length - received.Length

            let said =
                [ $"{applied} applied"
                  if kept > 0 then $"{kept} kept without being applied, with why"
                  if already > 0 then $"{already} already received" ]
                |> String.concat ", "

            Ok(next, recorded, said + ".")

/// One request, made durable in one commit (see the module).
let publicationJob (page: Page) (request: PublicationRequest) () =
    async {
        match page.Opened with
        | None -> return failed "The records are not open; nothing changed."
        | Some { Basis = CachedAt _ } -> return failed "GitHub cannot be reached, so nothing changed. Try again when you are online."
        | Some state when state.Queue.Entries |> List.exists unsent ->
            return failed "Changes of yours are still waiting to reach GitHub. Nothing changed; try again once they are sent."
        | Some({ Publications = None }) -> return failed "The publication records have not been read; nothing changed."
        | Some({ Basis = ReadAt _; Publications = Some loaded } as opened) ->
            // The time the feedback is about is read first.
            let! current =
                async {
                    match request with
                    | FeedbackPasted text ->
                        match unread opened loaded (Transport.Handoff.lines text) with
                        | [] -> return Ok opened
                        | wanted ->
                            let own = wanted |> List.filter (fun (actor, _) -> actor = opened.Session.ActorId) |> List.map (fun (_, month) -> firstOf month)
                            let others = wanted |> List.filter (fun (actor, _) -> actor <> opened.Session.ActorId)
                            return! refreshWith page opened own (opened.Others + Set.ofList others)
                    | HandedOff _
                    | PublishApproved _
                    | WithdrawPublications _ -> return Ok opened
                }

            match current with
            | Error reason -> return failed $"The time the feedback is about could not be read ({reason}). Nothing changed."
            | Ok state ->
                match state.Basis, state.Publications, Time.tryZone state.Organization.TimeZone with
                | ReadAt token, Some loaded, Ok zone ->
                    let at = page.Now ()

                    let context: Ledger.CommandContext =
                        { Performer = state.Session.ActorId
                          At = at
                          Source = "chrona-web"
                          Zone = zone
                          References = Stored.catalogue state.Organization.Id state.Stored
                          CorrelationId = None }

                    let ledger = Persistence.ledgerOf state.Stored.Activities
                    // Approval comes from the stored period reviews, never from
                    // an activity's own status alone.
                    let workflow = Outbox.restore loaded.Outbox (PeriodReview.workflowWithApprovals ledger (Stored.reviews state.Stored))

                    let config: Review.ReviewConfig =
                        { ApprovalRequired = state.Stored.Periods |> Option.exists _.Periods.Config.ApprovalRequired }

                    let allowed =
                        match request with
                        | PublishApproved _
                        | WithdrawPublications _ ->
                            Access.authorize (Stored.roster state.Organization.Id state.Stored) state.Organization.Id state.Session.ActorId Access.PublishBillableTime
                            |> Result.mapError (fun refusal -> $"You may not publish or withdraw time here ({code refusal}). Nothing changed.")
                        | HandedOff _
                        | FeedbackPasted _ -> Ok()

                    match allowed |> Result.bind (fun () -> decide config context state.Organization.Id request (workflow, loaded.Outbox)) with
                    | Error reason -> return failed reason
                    | Ok(next, outbox, said) ->
                        let changedActivities =
                            next.Ledger.Activities
                            |> Map.toList
                            |> List.map snd
                            |> List.filter (fun activity -> ledger.Activities.TryFind activity.ActivityId <> Some activity)

                        let changed =
                            { StoredChanges.nothing with
                                Activities = changedActivities
                                Audit = AuditRecord.place changedActivities next.Ledger.Audit }

                        let changes =
                            match StoredChanges.changes state.Stored changed, PublicationRecord.changes loaded outbox with
                            | Ok records, Ok outboxChanges -> Ok(records @ outboxChanges)
                            | Error diagnostics, _
                            | _, Error diagnostics -> Error diagnostics

                        match changes, operationContext state.Session (page.NewKey "publication") at with
                        | Error diagnostics, _
                        | _, Error diagnostics -> return failed $"This cannot be stored ({describeAll diagnostics}). Nothing changed."
                        | Ok [], _ -> return [ Update.PublicationAnswered(Ok said) ]
                        | Ok changes, Ok operationContext ->
                            let changes = changes @ indexChange state.Index changes

                            match Storage.operation state.Folder operationContext "publications to Summa" changes with
                            | Error diagnostics -> return failed $"This cannot be stored ({describeAll diagnostics}). Nothing changed."
                            | Ok operation ->
                                match! state.Provider.Commit(require token operation) with
                                | Ok receipt ->
                                    let! condition = conditionAfter state receipt

                                    let landed =
                                        { state with
                                            Basis = ReadAt condition
                                            Stored = StoredOverlay.committed changed receipt state.Stored
                                            Publications = Some(PublicationRecord.committed outbox receipt loaded)
                                            Index = indexAfter state.Index operation receipt }

                                    let! landed = afterCommit page landed operation receipt
                                    page.Opened <- Some landed
                                    return [ Update.StoreOpened(contents landed); Update.PublicationAnswered(Ok said) ]
                                | Error failure ->
                                    // The repository moved, or the commit did not land:
                                    // what is stored is read again, and nothing was changed.
                                    let message = failed $"{describeFailure failure} Nothing changed; try again."

                                    match! refresh page state [] with
                                    | Ok fresh -> return [ Update.StoreOpened(contents fresh) ] @ message
                                    | Error _ -> return message
                | _ -> return failed "The organization's time zone is not known; nothing changed."
    }
