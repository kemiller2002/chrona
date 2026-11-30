/// Publishing approved time and withdrawing publications, for a whole choice
/// of activities at once (CHX-170, CHX-390; WI-0090).
///
/// Everything is decided by the rules that already exist: staging and
/// publishing are `Review.stage` and `Review.publish` through `Outbox.publish`
/// (which records the message in the same step), the approval is the one the
/// stored period reviews record for the exact revision
/// (`PeriodReview.workflowWithApprovals`), and a withdrawal is
/// `Outbox.withdraw`. This module only runs them over a list and keeps the
/// outcome whole: either every activity chosen is published (or withdrawn),
/// or none is and each refusal is returned with its activity. Pure.
module Chrona.Summa.Publishing

open Chrona.Domain
open Chrona.Domain.Diagnostics

/// An activity that could not be published or withdrawn, and why.
type Refusal = { ActivityId: string; Diagnostics: Diagnostic list }

/// Collects what each activity decided, keeping the state of those that
/// passed and the refusals of those that did not.
let private over
    (ids: string list)
    (step: string -> 'state -> Result<'state, Diagnostic list>)
    (start: 'state)
    : Result<'state, Refusal list> =
    let state, refusals =
        ids
        |> List.distinct
        |> List.fold
            (fun (state, refusals) id ->
                match step id state with
                | Ok next -> next, refusals
                | Error diagnostics -> state, refusals @ [ { ActivityId = id; Diagnostics = diagnostics } ])
            (start, [])

    if refusals.IsEmpty then Ok state else Error refusals

/// Stages and publishes the chosen activities, recording each message for
/// Summa. Time that is not approved (where approval is required), not
/// billable, without a project, already published, or not held is refused,
/// and then nothing is published.
let publishApproved
    (config: Review.ReviewConfig)
    (policies: Billing.BillingPolicy list)
    (context: Ledger.CommandContext)
    (ids: string list)
    (workflow: Review.Workflow, outbox: Outbox.Outbox)
    : Result<Review.Workflow * Outbox.Outbox * Outbox.Entry list, Refusal list> =
    over
        ids
        (fun id (current: Review.Workflow, recorded: Outbox.Outbox, entries) ->
            let staged =
                match current.Ledger.Activities.TryFind id with
                | Some activity when activity.Publication = Activity.ReadyForPublication -> Ok current
                | _ -> Review.stage config policies context [ id ] current

            staged
            |> Result.bind (fun ready -> Outbox.publish config policies context id (ready, recorded))
            |> Result.map (fun (published, next, entry) -> published, next, entries @ [ entry ]))
        (workflow, outbox, [])

/// Records the withdrawal of each chosen activity's publication. An activity
/// whose time is still billable as published, or that was never published,
/// is refused, and then nothing is recorded. Withdrawing one already
/// withdrawn records nothing again.
let withdrawAll
    (context: Ledger.CommandContext)
    (ids: string list)
    (workflow: Review.Workflow, outbox: Outbox.Outbox)
    : Result<Outbox.Outbox * Outbox.Entry list, Refusal list> =
    over
        ids
        (fun id (recorded: Outbox.Outbox, entries) ->
            Outbox.withdraw context id (workflow, recorded)
            |> Result.map (fun (next, entry) -> next, entries @ [ entry ]))
        (outbox, [])
