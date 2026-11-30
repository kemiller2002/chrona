/// How Chrona's recorded messages reach Summa and Summa's feedback reaches
/// Chrona (WI-0061, DF-CHRONA-2026-0008).
///
/// Summa decides where it receives Chrona's messages; today it reads them
/// as a batch, one canonical message per line (DF-SUMMA-2026-0039). Chrona
/// therefore depends on a port, not on a place: an `Endpoint` sends recorded
/// messages and collects feedback. `Handoff` is the batch Summa reads today;
/// an endpoint Summa may later offer is another implementation of the same
/// port, and nothing recorded changes.
///
/// `exchange` is the only effect here, and it is the port's: it sends what
/// is due, settles each entry from the answer, then collects and applies
/// feedback once. Everything it decides is `Outbox`'s pure functions.
module Chrona.Summa.Transport

open System
open Chrona.Domain

/// One recorded message, as sent: its id is the contract's idempotency key.
type Outbound = { MessageId: string; Text: string }

/// Summa's answer for one message.
type Answer =
    /// Stored, or already stored under the same id (a retry).
    | Accepted
    /// Read and refused, with Summa's reason.
    | Rejected of reason: string

/// The port Summa's side is reached through.
[<NoEquality; NoComparison>]
type Endpoint =
    { /// Sends a batch. `Ok` answers by message id; a message with no answer
      /// is treated as not delivered and sent again. `Error` means the batch
      /// did not reach Summa, or its answer was lost.
      Send: Outbound list -> Async<Result<Map<string, Answer>, string>>
      /// The feedback Summa has for Chrona, as wire text. Summa may give the
      /// same feedback again; it is applied once.
      Collect: unit -> Async<Result<string list, string>> }

/// What one exchange did.
[<NoComparison>]
type Exchanged =
    { Workflow: Review.Workflow
      Outbox: Outbox.Outbox
      /// Message ids Summa accepted in this exchange.
      Delivered: string list
      /// Message ids that will be sent again.
      Retrying: string list
      /// Message ids Summa refused.
      Refused: string list
      /// Feedback received for the first time in this exchange.
      Received: Outbox.FeedbackReceipt list
      /// Why sending or collecting did not complete, if it did not.
      Problems: string list }

/// At most this many messages go in one batch.
[<Literal>]
let BatchSize = 50

/// The next batch to send: what is due, oldest first.
let batch (outbox: Outbox.Outbox) =
    Outbox.due outbox
    |> List.truncate BatchSize
    |> List.map (fun entry -> { MessageId = entry.MessageId; Text = entry.Text })

/// The outbox after sending `sent`, from Summa's answer: accepted entries
/// are delivered, rejected ones refused, and everything else, including a
/// batch that failed as a whole, is sent again.
let settle (at: DateTimeOffset) (sent: Outbound list) (answer: Result<Map<string, Answer>, string>) (outbox: Outbox.Outbox) =
    sent
    |> List.fold
        (fun current message ->
            match answer with
            | Error reason -> Outbox.failed at reason message.MessageId current
            | Ok answers ->
                match answers.TryFind message.MessageId with
                | Some Accepted -> Outbox.delivered at message.MessageId current
                | Some(Rejected reason) -> Outbox.refuse at reason message.MessageId current
                | None -> Outbox.failed at "Summa gave no answer for this message" message.MessageId current)
        outbox

/// Applies every feedback message once, in the order given.
let applyFeedback
    (context: Ledger.CommandContext)
    (organizationId: string)
    (texts: string list)
    (workflow: Review.Workflow, outbox: Outbox.Outbox)
    =
    texts
    |> List.fold
        (fun (workflow: Review.Workflow, outbox: Outbox.Outbox, received: Outbox.FeedbackReceipt list) text ->
            if outbox.Feedback.ContainsKey(Outbox.feedbackIdOf text) then
                workflow, outbox, received
            else
                let next, recorded, receipt = Outbox.receive context organizationId text (workflow, outbox)
                next, recorded, received @ [ receipt ])
        (workflow, outbox, [])

/// One exchange with Summa through `endpoint`: send what is due, settle it,
/// then collect and apply feedback. The caller stores the resulting outbox
/// (and the activities the feedback changed) in one commit; until it does,
/// nothing is lost, because a retry resends the same messages and feedback
/// already received is not applied again.
let exchange (endpoint: Endpoint) (context: Ledger.CommandContext) (organizationId: string) (workflow: Review.Workflow, outbox: Outbox.Outbox) =
    async {
        let sent = batch outbox

        let! answer =
            match sent with
            | [] -> async { return Ok Map.empty }
            | _ -> endpoint.Send sent

        let settled = settle context.At sent answer outbox

        let outcome (pick: Outbox.Delivery -> bool) =
            sent
            |> List.filter (fun message -> settled.Entries.TryFind message.MessageId |> Option.exists (fun (e: Outbox.Entry) -> pick e.Delivery))
            |> List.map _.MessageId

        let! feedback = endpoint.Collect()

        let workflow, outbox, received =
            match feedback with
            | Ok texts -> applyFeedback context organizationId texts (workflow, settled)
            | Error _ -> workflow, settled, []

        return
            { Workflow = workflow
              Outbox = outbox
              Delivered = outcome (function Outbox.Delivered _ -> true | _ -> false)
              Retrying = outcome (function Outbox.Failed _ -> true | _ -> false)
              Refused = outcome (function Outbox.Refused _ -> true | _ -> false)
              Received = received
              Problems =
                [ match answer with
                  | Error reason -> $"sending: {reason}"
                  | Ok _ -> ()
                  match feedback with
                  | Error reason -> $"collecting feedback: {reason}"
                  | Ok _ -> () ] }
    }

/// The batch Summa reads today (DF-SUMMA-2026-0039): one canonical message
/// per line, pasted into Summa's import, and Summa's feedback pasted back the
/// same way. Pure; the person carries the text.
module Handoff =

    /// The due messages as Summa's import reads them.
    let text (outbox: Outbox.Outbox) =
        batch outbox |> List.map _.Text |> String.concat "\n"

    /// The messages in a pasted batch, one per non-blank line.
    let lines (text: string) =
        text.Split('\n')
        |> Array.map (fun line -> line.Trim())
        |> Array.filter (fun line -> line <> "")
        |> Array.toList

    /// The person handed the batch to Summa and Summa's import accepted it.
    let handedOff (at: DateTimeOffset) (messageIds: string list) (outbox: Outbox.Outbox) =
        messageIds |> List.fold (fun current id -> Outbox.delivered at id current) outbox
