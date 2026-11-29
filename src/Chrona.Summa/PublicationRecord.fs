/// The outbox as Arca records in the organization's folder (WI-0061,
/// requirement 39, DF-CHRONA-2026-0008):
///
/// - `records/chrona.publication/<activity>/<message id>.json`: one message
///   Chrona owes Summa, with its canonical wire text and how far it got.
///   Mutable only in its delivery; its message never changes.
/// - `records/chrona.summa-feedback/<yyyy>/<id>.json`: one message from
///   Summa and what became of it. Immutable: created once, which is what
///   makes feedback apply exactly once across devices (a second create of
///   the same id is refused by the store).
///
/// Loading validates every record: its envelope, place and fields, that its
/// stored text is a message of the contract that agrees with them, and,
/// against the activities Chrona holds, that its source activity and
/// revision exist (`unsourced`). Nothing unusable is overwritten.
///
/// Pure.
module Chrona.Summa.PublicationRecord

open System
open Arca
open Summa.Contracts.ChronaBilling.V1
open Chrona.Domain
open Chrona.Domain.Diagnostics
open Chrona.Domain.Codec
open Chrona.Summa.Outbox

let private typeOf (name: string) =
    match RecordType.create name with
    | Ok found -> found
    | Error text -> invalidOp ("internal: not a record type: " + text)

/// The record type of a stored publication message.
let publicationType = typeOf "chrona.publication"

/// The record type of a received feedback message.
let feedbackType = typeOf "chrona.summa-feedback"

let publicationSchema =
    { Type = publicationType
      OldestReadable = 1
      Current = 1 }

let feedbackSchema =
    { Type = feedbackType
      OldestReadable = 1
      Current = 1 }

let private segments (texts: string list) =
    texts
    |> List.fold
        (fun state text ->
            state
            |> Result.bind (fun found ->
                Segment.create text
                |> Result.mapError (LocationError.describe >> InvalidDataLocation)
                |> Result.map (fun next -> found @ [ next ])))
        (Ok [])

let private keyWith (recordType: RecordType) (partition: string list) (id: string) =
    match RecordId.create id with
    | Error _ -> Error(UnstorableRecord(id, "not a stable record id"))
    | Ok recordId ->
        segments partition
        |> Result.map (fun partition ->
            { Type = recordType
              Partition = partition
              Id = recordId })

let private pathOfKey key =
    Layout.recordPath key |> Result.mapError (LocationError.describe >> InvalidDataLocation)

let entryKey (entry: Entry) = keyWith publicationType [ entry.ActivityId ] entry.MessageId

let entryPath (entry: Entry) = entryKey entry |> Result.bind pathOfKey

let private year (at: DateTimeOffset) = at.ToUniversalTime().Year.ToString("0000")

let receiptKey (receipt: FeedbackReceipt) = keyWith feedbackType [ year receipt.At ] receipt.FeedbackId

let receiptPath (receipt: FeedbackReceipt) = receiptKey receipt |> Result.bind pathOfKey

// ---- Bodies ---------------------------------------------------------------------------

let private number (n: int) = Json.Number(decimal n)

let private deliveryJson =
    function
    | Pending -> Json.objectOf [ "state", Json.String "pending"; "attempts", number 0; "at", Json.Null; "reason", Json.Null ]
    | Failed(n, at, reason) ->
        Json.objectOf [ "state", Json.String "failed"; "attempts", number n; "at", Json.String(instantText at); "reason", Json.String reason ]
    | Delivered(n, at) -> Json.objectOf [ "state", Json.String "delivered"; "attempts", number n; "at", Json.String(instantText at); "reason", Json.Null ]
    | Refused(n, at, reason) ->
        Json.objectOf [ "state", Json.String "refused"; "attempts", number n; "at", Json.String(instantText at); "reason", Json.String reason ]

let entryBody (entry: Entry) =
    Json.objectOf
        [ "messageId", Json.String entry.MessageId
          "kind", Json.String(kindName entry.Kind)
          "publicationId", Json.String entry.PublicationId
          "organizationId", Json.String entry.OrganizationId
          "activityId", Json.String entry.ActivityId
          "revision", number entry.Revision
          "text", Json.String entry.Text
          "recordedAt", Json.String(instantText entry.RecordedAt)
          "delivery", deliveryJson entry.Delivery ]

let private outcomeJson =
    function
    | Applied -> Json.objectOf [ "kind", Json.String "applied"; "codes", Json.Array [] ]
    | NotApplied diagnostics -> Json.objectOf [ "kind", Json.String "notApplied"; "codes", Json.Array(diagnostics |> List.map (code >> Json.String)) ]

let receiptBody (receipt: FeedbackReceipt) =
    Json.objectOf
        [ "feedbackId", Json.String receipt.FeedbackId
          "publicationId", textOrNull receipt.PublicationId
          "text", Json.String receipt.Text
          "outcome", outcomeJson receipt.Outcome
          "at", Json.String(instantText receipt.At) ]

let private encodeWith (key: Result<RecordKey, Diagnostic>) (schema: SchemaSupport) (mutability: Mutability) (body: Json) (id: string) =
    key
    |> Result.bind (fun (found: RecordKey) ->
        { Id = found.Id
          Type = schema.Type
          SchemaVersion = schema.Current
          Mutability = mutability
          Body = body }
        |> Record.encode Record.DefaultMaxBytes
        |> Result.mapError (fun _ -> UnstorableRecord(id, "the record is too large")))

/// An entry's canonical stored text.
let encodeEntry (entry: Entry) =
    encodeWith (entryKey entry) publicationSchema Mutability.Mutable (entryBody entry) entry.MessageId

/// A receipt's canonical stored text.
let encodeReceipt (receipt: FeedbackReceipt) =
    encodeWith (receiptKey receipt) feedbackSchema Mutability.Immutable (receiptBody receipt) receipt.FeedbackId

let private delivery (value: Json) : Decoded<Delivery> =
    closed [ "at"; "attempts"; "reason"; "state" ] value
    |> Result.bind (fun () ->
        match text "state" value, integer "attempts" value, optionalText "at" value, optionalText "reason" value with
        | Ok "pending", Ok 0, Ok None, Ok None -> Ok Pending
        | Ok "failed", Ok n, Ok(Some at), Ok(Some reason) when n >= 1 -> ofInstantText "at" at |> Result.map (fun at -> Failed(n, at, reason))
        | Ok "delivered", Ok n, Ok(Some at), Ok None when n >= 1 -> ofInstantText "at" at |> Result.map (fun at -> Delivered(n, at))
        | Ok "refused", Ok n, Ok(Some at), Ok(Some reason) when n >= 1 -> ofInstantText "at" at |> Result.map (fun at -> Refused(n, at, reason))
        | Error e, _, _, _
        | _, Error e, _, _
        | _, _, Error e, _
        | _, _, _, Error e -> Error e
        | Ok state, _, _, _ -> Error $"'delivery' is not a consistent '{state}' delivery")

let private kindOf =
    function
    | "publish" -> Ok Publish
    | "withdraw" -> Ok Withdraw
    | other -> Error $"'{other}' is not a publication kind"

/// An entry from its record body. Its stored text must be a message of the
/// contract that says what the fields say.
let entryOfBody (value: Json) : Decoded<Entry> =
    closed [ "activityId"; "delivery"; "kind"; "messageId"; "organizationId"; "publicationId"; "recordedAt"; "revision"; "text" ] value
    |> Result.bind (fun () ->
        match
            text "messageId" value,
            text "kind" value |> Result.bind kindOf,
            text "publicationId" value,
            text "organizationId" value,
            text "activityId" value,
            integer "revision" value,
            text "text" value,
            instant "recordedAt" value
        with
        | Ok messageId, Ok kind, Ok publicationId, Ok organizationId, Ok activityId, Ok revision, Ok wire, Ok recordedAt ->
            field "delivery" value
            |> Result.bind delivery
            |> Result.bind (fun delivery ->
                let source =
                    match Summa.Contracts.ChronaBilling.V1.Codec.decodePublication wire with
                    | Ok(BillableTimePublished time) -> Ok(Publish, time.PublicationId, time.Source)
                    | Ok(PublicationWithdrawn withdrawal) -> Ok(Withdraw, withdrawal.PublicationId, withdrawal.Source)
                    | Error _ -> Error "'text' is not a message of the contract"

                source
                |> Result.bind (fun (wireKind, wirePublication, wireSource) ->
                    if revision < 1 then
                        Error "'revision' names no source revision"
                    elif
                        wireKind <> kind
                        || wirePublication <> publicationId
                        || wireSource.OrganizationId <> organizationId
                        || wireSource.ActivityId <> activityId
                        || wireSource.Revision <> revision
                        || messageIdOf kind publicationId <> messageId
                    then
                        Error "the record disagrees with the message it holds"
                    else
                        Ok
                            { MessageId = messageId
                              Kind = kind
                              PublicationId = publicationId
                              OrganizationId = organizationId
                              ActivityId = activityId
                              Revision = revision
                              Text = wire
                              RecordedAt = recordedAt
                              Delivery = delivery }))
        | Error e, _, _, _, _, _, _, _
        | _, Error e, _, _, _, _, _, _
        | _, _, Error e, _, _, _, _, _
        | _, _, _, Error e, _, _, _, _
        | _, _, _, _, Error e, _, _, _
        | _, _, _, _, _, Error e, _, _
        | _, _, _, _, _, _, Error e, _
        | _, _, _, _, _, _, _, Error e -> Error e)

/// A receipt from its record body. Problems are kept by their stable codes.
let receiptOfBody (value: Json) : Decoded<FeedbackReceipt> =
    closed [ "at"; "feedbackId"; "outcome"; "publicationId"; "text" ] value
    |> Result.bind (fun () ->
        let outcome =
            field "outcome" value
            |> Result.bind (fun o ->
                closed [ "codes"; "kind" ] o
                |> Result.bind (fun () ->
                    match text "kind" o, texts "codes" o with
                    | Ok "applied", Ok [] -> Ok Applied
                    | Ok "notApplied", Ok(_ :: _ as codes) -> Ok(NotApplied(codes |> List.map RecordedProblem))
                    | Ok other, Ok _ -> Error $"'{other}' is not a consistent feedback outcome"
                    | Error e, _
                    | _, Error e -> Error e))

        match text "feedbackId" value, optionalText "publicationId" value, text "text" value, outcome, instant "at" value with
        | Ok id, Ok publicationId, Ok wire, Ok outcome, Ok at ->
            if feedbackIdOf wire <> id then
                Error "'feedbackId' is not the id of the message it holds"
            else
                Ok
                    { FeedbackId = id
                      PublicationId = publicationId
                      Text = wire
                      Outcome = outcome
                      At = at }
        | Error e, _, _, _, _
        | _, Error e, _, _, _
        | _, _, Error e, _, _
        | _, _, _, Error e, _
        | _, _, _, _, Error e -> Error e)

// ---- Loading and storing ---------------------------------------------------------------

/// The outbox as read, with the revision of every record it was read from.
type Loaded =
    { Outbox: Outbox
      /// By namespace-relative path.
      Revisions: Map<string, Revision>
      /// Namespace-relative paths of records that could not be used: they
      /// are reported, and never written over.
      Unusable: Set<string>
      Problems: Diagnostic list }

let none =
    { Outbox = Outbox.empty
      Revisions = Map.empty
      Unusable = Set.empty
      Problems = [] }

let private validated (schema: SchemaSupport) (ofBody: Json -> Decoded<'a>) (key: RecordKey) (stored: StoredObject) =
    let where = RelativePath.render stored.Path

    Integrity.validate key schema Record.DefaultMaxBytes stored
    |> Result.mapError (fun _ -> InvalidStoredRecord(where, "not a valid record of its type"))
    |> Result.bind (fun valid -> ofBody valid.Record.Body |> Result.mapError (fun detail -> InvalidStoredRecord(where, detail)))

let private placed (pathOf: 'a -> Result<RelativePath, Diagnostic>) (stored: StoredObject) (found: 'a) =
    match pathOf found with
    | Ok expected when expected = stored.Path -> Ok found
    | Ok _ -> Error(MisplacedRecord(RelativePath.render stored.Path))
    | Error diagnostic -> Error diagnostic

/// Validates the objects read from the outbox folders.
let load (objects: StoredObject list) : Loaded =
    objects
    |> List.fold
        (fun loaded stored ->
            let where = RelativePath.render stored.Path

            match Layout.keyOf stored.Path with
            | Some key when key.Type = publicationType ->
                match validated publicationSchema entryOfBody key stored |> Result.bind (placed entryPath stored) with
                | Ok entry ->
                    { loaded with
                        Outbox = { loaded.Outbox with Entries = loaded.Outbox.Entries.Add(entry.MessageId, entry) }
                        Revisions = loaded.Revisions.Add(where, stored.Revision) }
                | Error problem ->
                    { loaded with
                        Unusable = loaded.Unusable.Add where
                        Problems = loaded.Problems @ [ problem ] }
            | Some key when key.Type = feedbackType ->
                match validated feedbackSchema receiptOfBody key stored |> Result.bind (placed receiptPath stored) with
                | Ok receipt ->
                    { loaded with
                        Outbox = { loaded.Outbox with Feedback = loaded.Outbox.Feedback.Add(receipt.FeedbackId, receipt) }
                        Revisions = loaded.Revisions.Add(where, stored.Revision) }
                | Error problem ->
                    { loaded with
                        Unusable = loaded.Unusable.Add where
                        Problems = loaded.Problems @ [ problem ] }
            | _ -> loaded)
        none

/// Publications whose source activity Chrona does not hold, or holds only
/// at an earlier revision than the one published (requirement 39). Run it
/// once the activities the outbox names are loaded.
let unsourced (activities: Map<string, Activity.Activity>) (outbox: Outbox) =
    outbox.Entries
    |> Map.toList
    |> List.map snd
    |> List.filter (fun entry ->
        match activities.TryFind entry.ActivityId with
        | None -> true
        | Some activity -> activity.Revision < entry.Revision || activity.OrganizationId <> entry.OrganizationId)
    |> List.map (fun entry -> PublicationWithoutSource entry.PublicationId)

/// The folders the outbox is read from, inside the organization's folder.
let folders () : Result<RelativePath list, Diagnostic> =
    [ publicationType; feedbackType ]
    |> List.map (fun recordType ->
        segments [ Layout.RecordsFolder; RecordType.value recordType ]
        |> Result.bind (RelativePath.ofSegments >> Result.mapError (LocationError.describe >> InvalidDataLocation)))
    |> List.fold
        (fun state next ->
            match state, next with
            | Ok found, Ok path -> Ok(found @ [ path ])
            | Error e, _
            | _, Error e -> Error e)
        (Ok [])

/// The Arca changes that store `after` on top of what was loaded: a create
/// for each new entry and receipt, an update at the revision read for each
/// entry whose delivery moved. An entry that was not read cleanly is not
/// written over.
let changes (loaded: Loaded) (after: Outbox) : Result<Change list, Diagnostic list> =
    let entryChange (entry: Entry) =
        match loaded.Outbox.Entries.TryFind entry.MessageId with
        | Some before when before = entry -> Ok []
        | Some before when before.Text <> entry.Text -> Error [ PublicationRecordConflict entry.MessageId ]
        | existing ->
            match entryPath entry, encodeEntry entry with
            | Ok path, Ok content ->
                match existing, loaded.Revisions.TryFind(RelativePath.render path) with
                | _ when loaded.Unusable.Contains(RelativePath.render path) ->
                    Error [ UnstorableRecord(entry.MessageId, "its stored record must be repaired first") ]
                | None, None -> Ok [ Change.Create(path, content) ]
                | Some _, Some revision -> Ok [ Change.Update(path, content, revision) ]
                | _ -> Error [ UnstorableRecord(entry.MessageId, "its stored record must be repaired first") ]
            | Error d, _
            | _, Error d -> Error [ d ]

    let receiptChange (receipt: FeedbackReceipt) =
        if loaded.Outbox.Feedback.ContainsKey receipt.FeedbackId then
            Ok []
        else
            match receiptPath receipt, encodeReceipt receipt with
            | Ok path, _ when loaded.Unusable.Contains(RelativePath.render path) ->
                Error [ UnstorableRecord(receipt.FeedbackId, "its stored record must be repaired first") ]
            | Ok path, Ok content -> Ok [ Change.Create(path, content) ]
            | Error d, _
            | _, Error d -> Error [ d ]

    let results =
        (after.Entries |> Map.toList |> List.map (snd >> entryChange))
        @ (after.Feedback |> Map.toList |> List.map (snd >> receiptChange))

    match results |> List.collect (function Error e -> e | Ok _ -> []) with
    | [] -> Ok(results |> List.collect (function Ok found -> found | Error _ -> []))
    | problems -> Error problems

/// What is stored once a commit of `after`'s changes landed with `receipt`.
let committed (after: Outbox) (receipt: CommitReceipt) (loaded: Loaded) =
    let revisions =
        receipt.Revisions
        |> Map.filter (fun path _ ->
            [ publicationType; feedbackType ]
            |> List.exists (fun t -> path.StartsWith($"{Layout.RecordsFolder}/{RecordType.value t}/", StringComparison.Ordinal)))
        |> Map.fold
            (fun current path revision ->
                match revision with
                | Some found -> Map.add path found current
                | None -> Map.remove path current)
            loaded.Revisions

    { loaded with
        Outbox = after
        Revisions = revisions }
