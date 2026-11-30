/// Chrona's stored publication records and Summa's feedback, applied once
/// (requirements expansion 17, 39 and 45; WI-0061, DF-CHRONA-2026-0008).
///
/// Every message Chrona owes Summa is recorded here first, as an entry with
/// its canonical wire text, before anything is sent. Sending is then a
/// retry-safe replay of that exact text: an entry's message id is the
/// contract's idempotency key (the publication id, or the withdrawal of
/// one), so sending it again after a failure or a lost answer is a retry
/// that Summa reads as the same publication, never a second one.
///
/// Every message Summa sends back is recorded once, by a stable id derived
/// from its canonical text, with what became of it: applied, or not applied
/// with the stable diagnostics saying why. The same feedback again, from
/// any device, finds its receipt and changes nothing, so feedback is applied
/// exactly once.
///
/// Pure: no transport, clock or I/O. The time is the caller's
/// (`CommandContext.At`).
module Chrona.Summa.Outbox

open System
open System.Security.Cryptography
open System.Text
open Summa.Contracts
open Summa.Contracts.ChronaBilling.V1
open Chrona.Domain
open Chrona.Domain.Diagnostics

module A = Chrona.Domain.Activity

/// What a recorded message asks of Summa.
type Kind =
    /// `BillableTimePublished`.
    | Publish
    /// `PublicationWithdrawn`.
    | Withdraw

/// Where a recorded message is on its way to Summa.
type Delivery =
    /// Recorded, not yet sent.
    | Pending
    /// The last attempt did not reach Summa, or its answer was lost: it is
    /// sent again, as the same message.
    | Failed of attempts: int * at: DateTimeOffset * reason: string
    /// Summa accepted it.
    | Delivered of attempts: int * at: DateTimeOffset
    /// Summa read it and refused it. It is not sent again: it is an
    /// obligation for a person.
    | Refused of attempts: int * at: DateTimeOffset * reason: string

/// One message Chrona owes Summa, as recorded before it is sent.
type Entry =
    { /// The record's id: the publication id for a publication, and
      /// `withdraw-<publication id>` for its withdrawal.
      MessageId: string
      Kind: Kind
      PublicationId: string
      OrganizationId: string
      ActivityId: string
      /// The activity revision the message is about.
      Revision: int
      /// The canonical wire text, sent exactly as recorded.
      Text: string
      RecordedAt: DateTimeOffset
      Delivery: Delivery }

/// What became of one message from Summa.
type FeedbackOutcome =
    | Applied
    | NotApplied of Diagnostic list

/// One message from Summa, as received.
type FeedbackReceipt =
    { /// Stable: the same feedback always has the same id.
      FeedbackId: string
      /// The publication it names, when it could be read.
      PublicationId: string option
      Text: string
      Outcome: FeedbackOutcome
      At: DateTimeOffset }

/// The organization's stored publication records and feedback receipts.
type Outbox =
    { /// By message id.
      Entries: Map<string, Entry>
      /// By feedback id.
      Feedback: Map<string, FeedbackReceipt> }

let empty =
    { Entries = Map.empty
      Feedback = Map.empty }

/// The message id of a publication, or of its withdrawal.
let messageIdOf (kind: Kind) (publicationId: string) =
    match kind with
    | Publish -> publicationId
    | Withdraw -> "withdraw-" + publicationId

let kindName =
    function
    | Publish -> "publish"
    | Withdraw -> "withdraw"

let private sha256 (text: string) =
    SHA256.HashData(Encoding.UTF8.GetBytes text) |> Convert.ToHexStringLower

/// The stable id of a message from Summa: a digest of its canonical text,
/// so the same feedback has the same id however often it arrives. Text that
/// is not a message is identified by a digest of the text itself.
let feedbackIdOf (text: string) =
    match Codec.decodeFeedback text with
    | Ok feedback -> "fb-" + (sha256 (Codec.encodeFeedback feedback)).Substring(0, 40)
    | Error _ -> "fb-x-" + (sha256 text).Substring(0, 40)

let private describe (problems: Problem list) =
    problems |> List.map (fun p -> $"{p.Path}: {p.Message}") |> String.concat "; "

/// The contract version a text names, when it names a well-formed one that
/// this Chrona cannot read: another major version of the contract.
let private otherVersion (text: string) =
    try
        use document = System.Text.Json.JsonDocument.Parse text
        let root = document.RootElement

        match root.ValueKind with
        | System.Text.Json.JsonValueKind.Object ->
            match root.TryGetProperty "contract", root.TryGetProperty "version" with
            | (true, contract), (true, version) when
                contract.ValueKind = System.Text.Json.JsonValueKind.String
                && contract.GetString() = Contract.Name
                && version.ValueKind = System.Text.Json.JsonValueKind.String
                ->
                let found =
                    match version.GetString() with
                    | null -> ""
                    | value -> value

                let m = System.Text.RegularExpressions.Regex.Match(found, @"^(\d+)\.(\d+)$")

                if m.Success && m.Groups[1].Value <> string Contract.Major then Some found else None
            | _ -> None
        | _ -> None
    with :? System.Text.Json.JsonException ->
        None

/// Why text from Summa could not be read, as stable diagnostics: another
/// major version of the contract is
/// `CHRONA.INTEGRATION.UNSUPPORTED_CONTRACT_VERSION`, anything else
/// `CHRONA.INTEGRATION.INVALID_MESSAGE`.
let unreadable (text: string) (problems: Problem list) : Diagnostic list =
    match otherVersion text with
    | Some version -> [ UnsupportedContractVersion $"{Contract.Name} {version} (this Chrona reads {Contract.Major}.x)" ]
    | None -> [ InvalidContractMessage(describe problems) ]

/// The entry that records a message for Summa, at `at`, or why it cannot be
/// recorded: the contract's rules refuse it, or it names no source revision.
let entryOf (at: DateTimeOffset) (message: Publication) : Result<Entry, Diagnostic list> =
    let kind, publicationId, source =
        match message with
        | BillableTimePublished time -> Publish, time.PublicationId, time.Source
        | PublicationWithdrawn withdrawal -> Withdraw, withdrawal.PublicationId, withdrawal.Source

    if source.Revision < 1 then
        Error [ PublicationWithoutSource publicationId ]
    else
        Billing.encode message
        |> Result.mapError (describe >> InvalidContractMessage >> List.singleton)
        |> Result.map (fun text ->
            { MessageId = messageIdOf kind publicationId
              Kind = kind
              PublicationId = publicationId
              OrganizationId = source.OrganizationId
              ActivityId = source.ActivityId
              Revision = source.Revision
              Text = text
              RecordedAt = at
              Delivery = Pending })

/// Records an entry. The same message again is a no-op that keeps how far
/// the recorded one got; other content under the same id is refused, never
/// rewritten.
let record (entry: Entry) (outbox: Outbox) : Result<Outbox, Diagnostic list> =
    match outbox.Entries.TryFind entry.MessageId with
    | Some existing when existing.Text = entry.Text -> Ok outbox
    | Some _ -> Error [ PublicationRecordConflict entry.MessageId ]
    | None -> Ok { outbox with Entries = outbox.Entries.Add(entry.MessageId, entry) }

/// The publication Chrona recorded under this id, if any.
let publication (publicationId: string) (outbox: Outbox) =
    outbox.Entries.TryFind(messageIdOf Publish publicationId)

/// Publishes time staged for publication (`Billing.publish`) and records the
/// message to send, in one step: nothing is published that is not recorded.
let publish
    (config: Review.ReviewConfig)
    (policies: Billing.BillingPolicy list)
    (context: Ledger.CommandContext)
    (activityId: string)
    (workflow: Review.Workflow, outbox: Outbox)
    : Result<Review.Workflow * Outbox * Entry, Diagnostic list> =
    Billing.publish config policies context activityId workflow
    |> Result.bind (fun (published, message) ->
        entryOf context.At message
        |> Result.bind (fun entry -> record entry outbox |> Result.map (fun recorded -> published, recorded, recorded.Entries[entry.MessageId])))

/// Records the withdrawal of an activity's publication once its activity was
/// corrected so that it is no longer billable as published
/// (`Billing.withdrawal`). Withdrawing it again returns the withdrawal
/// already recorded.
let withdraw (context: Ledger.CommandContext) (activityId: string) (workflow: Review.Workflow, outbox: Outbox) : Result<Outbox * Entry, Diagnostic list> =
    match workflow.Publications.TryFind activityId with
    | None -> Error [ PublicationStateConflict $"{activityId} has no publication to withdraw" ]
    | Some published ->
        match outbox.Entries.TryFind(messageIdOf Withdraw published.PublicationId) with
        | Some existing -> Ok(outbox, existing)
        | None ->
            match Billing.withdrawal workflow context.At activityId with
            | None -> Error [ PublicationStateConflict $"{activityId} is still billable as published" ]
            | Some message ->
                entryOf context.At message
                |> Result.bind (fun entry -> record entry outbox |> Result.map (fun recorded -> recorded, entry))

let attempts =
    function
    | Pending -> 0
    | Failed(n, _, _)
    | Delivered(n, _)
    | Refused(n, _, _) -> n

/// What is still to be sent, oldest first: pending entries and those whose
/// last attempt failed. Delivered and refused entries are never sent again.
let due (outbox: Outbox) =
    outbox.Entries
    |> Map.toList
    |> List.map snd
    |> List.filter (fun entry ->
        match entry.Delivery with
        | Pending
        | Failed _ -> true
        | Delivered _
        | Refused _ -> false)
    |> List.sortBy (fun entry -> entry.RecordedAt, entry.MessageId)

/// Entries Summa refused: obligations for a person.
let refused (outbox: Outbox) =
    outbox.Entries
    |> Map.toList
    |> List.map snd
    |> List.filter (fun entry ->
        match entry.Delivery with
        | Refused _ -> true
        | _ -> false)

let private settleOne (messageId: string) (next: int -> Delivery) (outbox: Outbox) =
    match outbox.Entries.TryFind messageId with
    | Some entry ->
        match entry.Delivery with
        | Delivered _
        | Refused _ -> outbox
        | Pending
        | Failed _ ->
            { outbox with
                Entries = outbox.Entries.Add(messageId, { entry with Delivery = next (attempts entry.Delivery + 1) }) }
    | None -> outbox

/// Summa accepted the message. Only a pending or failed entry changes, so a
/// late or repeated answer changes nothing.
let delivered (at: DateTimeOffset) (messageId: string) (outbox: Outbox) =
    settleOne messageId (fun n -> Delivered(n, at)) outbox

/// The attempt did not reach Summa, or its answer was lost: sent again later.
let failed (at: DateTimeOffset) (reason: string) (messageId: string) (outbox: Outbox) =
    settleOne messageId (fun n -> Failed(n, at, reason)) outbox

/// Summa read the message and refused it: not sent again.
let refuse (at: DateTimeOffset) (reason: string) (messageId: string) (outbox: Outbox) =
    settleOne messageId (fun n -> Refused(n, at, reason)) outbox

/// Applies one message from Summa, exactly once: the same message again
/// finds its receipt and changes nothing. Feedback is applied only for a
/// publication Chrona recorded here, for this organization, under Chrona's
/// rules (`Billing.receive`); anything else is recorded as not applied with
/// its stable diagnostics, never applied.
let receive
    (context: Ledger.CommandContext)
    (organizationId: string)
    (text: string)
    (workflow: Review.Workflow, outbox: Outbox)
    : Review.Workflow * Outbox * FeedbackReceipt =
    let id = feedbackIdOf text

    match outbox.Feedback.TryFind id with
    | Some receipt -> workflow, outbox, receipt
    | None ->
        let receipt publicationId outcome =
            { FeedbackId = id
              PublicationId = publicationId
              Text = text
              Outcome = outcome
              At = context.At }

        let next, made =
            match Codec.decodeFeedback text with
            | Error problems -> workflow, receipt None (NotApplied(unreadable text problems))
            | Ok feedback ->
                let organization, publicationId =
                    match feedback with
                    | InvoicedExternally found -> found.OrganizationId, found.PublicationId
                    | AdjustmentNeeded found -> found.OrganizationId, found.PublicationId

                if organization <> organizationId then
                    workflow, receipt (Some publicationId) (NotApplied [ OrganizationMismatch ])
                else
                    match publication publicationId outbox with
                    | None -> workflow, receipt (Some publicationId) (NotApplied [ UnknownPublication publicationId ])
                    | Some _ ->
                        match Billing.receive context organizationId text workflow with
                        | Ok applied -> applied, receipt (Some publicationId) Applied
                        | Error(Billing.Refused diagnostics) -> workflow, receipt (Some publicationId) (NotApplied diagnostics)
                        | Error(Billing.OtherOrganization _) -> workflow, receipt (Some publicationId) (NotApplied [ OrganizationMismatch ])
                        | Error(Billing.NotAMessage problems) -> workflow, receipt (Some publicationId) (NotApplied(unreadable text problems))

        next, { outbox with Feedback = outbox.Feedback.Add(id, made) }, made

/// Feedback that was not applied: obligations for a person (expansion 34).
let notApplied (outbox: Outbox) =
    outbox.Feedback
    |> Map.toList
    |> List.map snd
    |> List.filter (fun receipt ->
        match receipt.Outcome with
        | NotApplied _ -> true
        | Applied -> false)
    |> List.sortBy (fun receipt -> receipt.At, receipt.FeedbackId)

/// The publication record an entry holds, read from its own text.
let publicationRecordOf (entry: Entry) : Review.PublicationRecord option =
    match entry.Kind, Codec.decodePublication entry.Text with
    | Publish, Ok(BillableTimePublished time) ->
        Some
            { PublicationId = time.PublicationId
              ActivityId = time.Source.ActivityId
              Revision = time.Source.Revision
              BillableMinutes = time.BillableMinutes
              PolicyId = time.Policy.PolicyId
              PolicyVersion = time.Policy.Version
              At = time.PublishedAt }
    | _ -> None

/// The workflow's publications and Summa's invoice reports, as the stored
/// records say: each activity's latest publication, and each invoice report
/// that was applied. This is how a reloaded workflow knows what it
/// published, so publishing and feedback are decided on what is stored.
let restore (outbox: Outbox) (workflow: Review.Workflow) : Review.Workflow =
    let publications =
        outbox.Entries
        |> Map.toList
        |> List.choose (snd >> publicationRecordOf)
        |> List.groupBy _.ActivityId
        |> List.map (fun (activityId, records) -> activityId, records |> List.maxBy _.Revision)
        |> Map.ofList

    let invoices =
        outbox.Feedback
        |> Map.toList
        |> List.map snd
        |> List.filter (fun receipt -> receipt.Outcome = Applied)
        |> List.sortBy (fun receipt -> receipt.At, receipt.FeedbackId)
        |> List.choose (fun receipt ->
            match Codec.decodeFeedback receipt.Text with
            | Ok(InvoicedExternally found) when
                publications.TryFind found.ActivityId
                |> Option.exists (fun p -> p.PublicationId = found.PublicationId && p.Revision = found.Revision)
                ->
                Some(
                    found.ActivityId,
                    ({ PublicationId = found.PublicationId
                       ActivityId = found.ActivityId
                       Revision = found.Revision
                       InvoiceReference = found.InvoiceReference
                       At = found.At }
                    : Review.InvoiceReport)
                )
            | _ -> None)
        |> Map.ofList

    { workflow with
        Publications = publications
        Invoices = invoices }
