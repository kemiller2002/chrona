/// What the stored publication records say, for the person and for integrity
/// (CHX-170, CHX-340, CHX-390; WI-0089): the outbox as the engine's plain
/// `PublicationStatus`, the problems of the records read, and which month of
/// whose time each message is about. Pure.
module internal Chrona.Application.StorePublicationStatus

open Summa.Contracts
open Summa.Contracts.ChronaBilling.V1
open Chrona.Domain
open Chrona.Domain.Diagnostics
open Chrona.Summa
open Chrona.Engine.App.ModelPorts
open Chrona.Application.StoreState

/// Whose time, and which month of it, a recorded message is about, read from
/// the message itself: a publication carries its performer and business date,
/// and a withdrawal is about the publication it withdraws.
let sourceOf (outbox: Outbox.Outbox) (entry: Outbox.Entry) : (string * (int * int)) option =
    let published =
        match entry.Kind with
        | Outbox.Publish -> Some entry
        | Outbox.Withdraw -> Outbox.publication entry.PublicationId outbox

    published
    |> Option.bind (fun found ->
        match Codec.decodePublication found.Text with
        | Ok(BillableTimePublished time) -> Some(time.PerformerId, (time.Service.BusinessDate.Year, time.Service.BusinessDate.Month))
        | _ -> None)

/// The reasons a message was refused, or Chrona did not apply feedback.
let private reasonOf =
    function
    | Outbox.Refused(_, _, reason) -> reason
    | _ -> ""

/// The outbox as the engine knows it. The batch is the next messages to
/// hand over, at most `Transport.BatchSize`; `Awaiting` names exactly those.
let statusOf (state: Opened) : PublicationStatus =
    match state.Publications with
    | None -> idlePublications
    | Some loaded ->
        let outbox = loaded.Outbox

        { Known = true
          Awaiting = Transport.batch outbox |> List.map _.MessageId
          Batch = Transport.Handoff.text outbox
          Delivered =
            outbox.Entries
            |> Map.filter (fun _ entry ->
                match entry.Delivery with
                | Outbox.Delivered _ -> true
                | _ -> false)
            |> Map.count
          Withdrawing =
            outbox.Entries
            |> Map.toList
            |> List.map snd
            |> List.filter (fun entry -> entry.Kind = Outbox.Withdraw)
            |> List.map _.ActivityId
            |> List.sort
          Refused = Outbox.refused outbox |> List.map (fun entry -> entry.MessageId, entry.PublicationId, reasonOf entry.Delivery)
          NotApplied =
            Outbox.notApplied outbox
            |> List.map (fun receipt ->
                let reasons =
                    match receipt.Outcome with
                    | Outbox.NotApplied diagnostics -> diagnostics |> List.map code |> List.distinct |> String.concat ", "
                    | Outbox.Applied -> ""

                receipt.FeedbackId, defaultArg receipt.PublicationId "", reasons) }

/// The activities this page holds, whoever's: those read cleanly and those
/// held for review.
let private held (state: Opened) =
    let activities = state.Stored.Activities

    let add (all: Map<string, Activity.Activity>) (id: string) (found: Persistence.StoredActivity) = Map.add id found.Activity all
    Map.fold add (Map.fold add Map.empty activities.HeldForReview) activities.Activities

/// Problems of the stored publication records (39): those that could not be
/// read, and publications whose source activity is not held, or is held at
/// an earlier revision (`PublicationRecord.unsourced`). A message is judged
/// only when the month of its performer's time was read, so what has not
/// been read is never called missing.
let problems (state: Opened) : Diagnostic list =
    match state.Publications with
    | None -> []
    | Some loaded ->
        let read (actor: string, month: int * int) =
            if actor = state.Session.ActorId then
                state.Months.Contains month
            else
                state.Others.Contains(actor, month)

        let judged =
            loaded.Outbox.Entries
            |> Map.filter (fun _ entry -> sourceOf loaded.Outbox entry |> Option.exists read)

        loaded.Problems @ PublicationRecord.unsourced (held state) { loaded.Outbox with Entries = judged }
