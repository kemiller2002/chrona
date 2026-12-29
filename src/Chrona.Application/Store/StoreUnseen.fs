/// Unsent changes this browser holds in IndexedDB that this page did not
/// open. Arca keeps a page's queue in localStorage where it cannot write to
/// IndexedDB when the queue is asked for (its storage is full, for example),
/// and does not say that a queue is left there. Reading it needs no room, so
/// Chrona looks, and never changes it here.
module internal Chrona.Application.StoreUnseen

open Arca
open Arca.Limen
open Limen.Store
open Chrona.Application.StoreUnsentQueue
open Chrona.Application.StorePage

/// The work a queue record holds that this browser must not lose.
let private waitingIn (record: QueueRecord) =
    match record.Queue with
    | None -> Ok []
    | Some text -> OfflineQueue.decode text |> Result.map (_.Entries >> List.filter waits) |> Result.mapError ignore

/// Reads the queue's database; None where the browser has no IndexedDB. A
/// connection this page's own queue uses stays open.
let private reading (page: Page) (read: Connection -> Async<Result<'a, unit>>) =
    async {
        match! Store.availability page.Host.Store with
        | Error _
        | Ok Availability.Missing -> return Ok None
        | Ok Availability.Available ->
            match! IndexedDbQueue.openDatabase page.Host.Store with
            | Error _ -> return Error()
            | Ok opened ->
                let! found = read (Connection.Open opened)

                if page.Held.Values |> Seq.forall (fun owned -> owned.Mode <> DurabilityMode.IndexedDb) then
                    do! Store.close page.Host.Store IndexedDbQueue.Database |> Async.Ignore

                return found |> Result.map Some
        | Ok _ -> return Error()
    }

/// How many of a folder's unsent changes are there; Some 0 when there may be
/// some, but they cannot be counted. Where IndexedDB cannot be read at all,
/// Arca's own mark that it held some decides.
let inFolder (page: Page) (folder: Namespace) =
    async {
        let read connection =
            async {
                match! IndexedDbQueue.read page.Host.Store connection (IndexedDbQueue.recordKey folder) with
                | Ok record -> return record |> Option.map waitingIn |> Option.defaultValue (Ok []) |> Ok
                | Error { Class = FailureClass.Undecodable } -> return Ok(Error())
                | Error _ -> return Error()
            }

        match! reading page read with
        | Ok None
        | Ok(Some(Ok [])) -> return None
        | Ok(Some(Ok entries)) -> return Some entries.Length
        | Ok(Some(Error())) -> return Some 0
        | Error() ->
            match! page.Host.LocalStorage(GitHub.LocalStorageRequest.Get(IndexedDbQueue.heldKey folder)) with
            | GitHub.LocalStorageOutcome.Success(Some _) -> return Some 0
            | _ -> return None
    }

/// Every unsent change there, of every organization and account; an error
/// when they cannot all be read.
let everywhere (page: Page) =
    async {
        let read connection =
            async {
                match Op.query IndexedDbQueue.Records None None 1000 false |> List.singleton |> Transaction.readOnly IndexedDbQueue.Database with
                | Error _ -> return Error()
                | Ok transaction ->
                    match! Store.transact page.Host.Store connection transaction with
                    | Ok [ result ] ->
                        return
                            Read.values IndexedDbQueue.codec IndexedDbQueue.Database IndexedDbQueue.Records result
                            |> Result.mapError ignore
                            |> Result.bind (List.fold (fun all record -> Result.bind (fun found -> waitingIn record |> Result.map (List.append found)) all) (Ok []))
                    | _ -> return Error()
            }

        let! found = reading page read
        return found |> Result.map (Option.defaultValue [])
    }
