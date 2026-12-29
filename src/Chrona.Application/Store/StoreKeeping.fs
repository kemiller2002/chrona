/// Keeping each change in this browser as soon as it is made. The store does
/// one job at a time, and a job may wait seconds for GitHub; a change made
/// meanwhile waits for its own job, but not to be stored. Until that job
/// runs, every save of the queue carries the change after what it holds, so
/// the queue as stored is always what a page opened next must send, in order.
module internal Chrona.Application.StoreKeeping

open System
open Arca
open Chrona.Engine.App
open Chrona.Engine.App.ModelPorts
open Chrona.Engine.App.Model
open Chrona.Application.Store
open Chrona.Application.StoreState
open Chrona.Application.StoreUnsentQueue
open Chrona.Application.StorePage

let private keyOf (entry: QueueEntry) = entry.Operation.IdempotencyKey

/// One save or load of the queue at a time: each writes the whole queue.
let private inTurn (page: Page) (work: Async<'a>) =
    async {
        do!
            Async.FromContinuations(fun (go, _, _) ->
                if page.Storing then
                    page.StoringNext.Enqueue go
                else
                    page.Storing <- true
                    go ())

        let! result = Async.Catch work

        if page.StoringNext.Count > 0 then
            page.Bridge.Defer(page.StoringNext.Dequeue())
        else
            page.Storing <- false

        return
            match result with
            | Choice1Of2 value -> value
            | Choice2Of2 error -> raise error
    }

/// The queue with these changes after what it holds: still to send, and
/// conditioned on nothing, so they are decided on what GitHub holds first.
let private carrying (incoming: Incoming list) (queue: OfflineQueue) =
    let known = queue.Entries |> List.map keyOf |> Set.ofList

    incoming
    |> List.filter (fun change -> not (known.Contains change.Id))
    |> List.fold
        (fun queue change ->
            match OfflineQueue.enqueueFor change.Account change.At change.Operation queue with
            | Ok(next, _) -> next
            | Error _ -> queue)
        queue

/// Tells the engine what this browser's storage holds, when that changed.
let private tell (page: Page) (held: Set<string>) (problem: string option) (again: bool) =
    if again || held <> page.Stored || problem <> page.StoreProblem then
        page.Stored <- held
        page.StoreProblem <- problem
        page.Bridge.Emit [ Update.ChangesKept(Set.toList held, problem) ]

/// The queue this tab holds, as the page uses it: every save carries the
/// changes whose jobs have not run, and every load leaves them out, since
/// those jobs still take them up.
let keeping (page: Page) (folder: Namespace) (owned: Arca.Limen.OwnedQueue) : Arca.Limen.OwnedQueue =
    let durable = owned.Mode <> Arca.Limen.DurabilityMode.MemoryOnly
    let mutable last = OfflineQueue.create OfflinePolicy.QueueWrites

    let holds (queue: OfflineQueue) =
        if durable then queue.Entries |> List.map keyOf |> Set.ofList else Set.empty

    let save (queue: OfflineQueue) =
        /// A change the browser will not store does not keep the others out:
        /// tried with every change, then without those refused before, then
        /// with none it does not hold already.
        let rec attempt (choices: Incoming list list) =
            async {
                match choices with
                | [] -> return Error QueueStoreFailure.Unavailable, []
                | incoming :: fewer ->
                    let next = carrying incoming queue

                    match! owned.Store.Save next with
                    | Ok() -> return Ok next, incoming
                    | Error failure when fewer.IsEmpty || (owned.Diagnostics()).Ownership = Arca.Limen.OwnershipState.OwnedElsewhere -> return Error failure, []
                    | Error failure ->
                        let! result, carried = attempt fewer
                        // Why the rest is not stored.
                        page.StoreRefusal <- Some(describeQueueStore failure)
                        return result, carried
            }

        async {
            let all = page.Incoming
            let tried = all |> List.filter (fun change -> not (page.RefusedToStore.Contains change.Id) || page.Stored.Contains change.Id)
            let stored = all |> List.filter (fun change -> page.Stored.Contains change.Id)
            page.StoreRefusal <- None

            match! attempt (List.distinctBy (List.map _.Id) [ all; tried; stored ]) with
            | Ok next, carried ->
                last <- queue
                let taken = queue.Entries |> List.map keyOf |> Set.ofList
                let held = carried |> List.map _.Id |> Set.ofList
                page.RefusedToStore <- all |> List.map _.Id |> List.filter (held.Contains >> not) |> Set.ofList
                // The queue itself holds these now.
                page.Incoming <- page.Incoming |> List.filter (fun change -> not (taken.Contains change.Id))
                tell page (holds next) page.StoreRefusal false
                return Ok()
            | Error failure, _ ->
                // What the browser stored before is there still, unless it
                // closed the storage under the page.
                let held =
                    match (owned.Diagnostics()).Ownership with
                    | Arca.Limen.OwnershipState.ConnectionLost -> Set.empty
                    | _ -> page.Stored

                tell page held (Some(describeQueueStore failure)) false
                return Error failure
        }

    let load () =
        async {
            let! loaded = owned.Store.Load()

            let! unseen =
                match owned.Mode, loaded with
                | Arca.Limen.DurabilityMode.IndexedDb, Ok _ -> async.Return None
                | _ -> StoreUnseen.inFolder page folder

            page.Bridge.Emit [ Update.ChangesUnseen unseen ]

            match loaded with
            | Ok found ->
                let ours = page.Incoming |> List.map _.Id |> Set.ofList

                let left =
                    found |> Option.map (OfflineQueue.discardUnsent (fun entry -> ours.Contains(keyOf entry)) >> fst)

                last <- left |> Option.defaultValue (OfflineQueue.create OfflinePolicy.QueueWrites)
                tell page (found |> Option.map holds |> Option.defaultValue Set.empty) None true
                return Ok left
            | Error failure -> return Error failure
        }

    // Saves again what was saved last, with every change made since.
    page.StoreAgain <- fun () -> inTurn page (async { return! save last }) |> Async.Ignore

    { owned with
        Store =
            { Load = fun () -> inTurn page (async { return! load () })
              Save = fun queue -> inTurn page (async { return! save queue }) } }

/// Stores a change now, while the store is busy with something else: made on
/// what this page read, for the account it was read for.
let keepNow (page: Page) (operation: Opened -> StoreRequest -> Operation option) (request: StoreRequest) =
    match page.Opened, page.LastOpen with
    | Some state, Some(_, session, _) when
        state.Owned.IsSome
        && session.ActorId = state.Session.ActorId
        && session.OrganizationId = state.Session.OrganizationId
        ->
        match operation state request, accountOf state.Session with
        | Some operation, Some who ->
            page.Incoming <-
                page.Incoming
                @ [ { Id = request.CommitId
                      Account = who.Account
                      At = page.Now ()
                      Operation = operation } ]

            page.Bridge.Start(
                async {
                    do! page.StoreAgain ()
                    return []
                }
            )
        | _ -> ()
    | _ -> ()

/// The browser closed its storage under the page: nothing is known to be
/// stored until the queue is opened and saved again.
let storageClosed (page: Page) =
    if page.Opened |> Option.exists _.Owned.IsSome then
        tell page Set.empty (Some "The browser closed the storage that keeps unsent changes; Chrona is opening it again.") false

/// Whether this browser's storage holds the entry.
let stored (page: Page) (entry: QueueEntry) = page.Stored.Contains(keyOf entry)

/// Another tab took the queue over: it has everything stored there, and
/// sends it. The engine is told, and jobs of those changes still to run do
/// nothing.
let handOver (page: Page) (queue: OfflineQueue) =
    let theirs, ours = page.Incoming |> List.partition (fun change -> page.Stored.Contains change.Id)
    page.Incoming <- ours
    page.HandedOver.UnionWith(theirs |> List.map _.Id)
    page.Handed.AddRange(queue.Entries |> List.filter (fun entry -> waits entry && stored page entry) |> List.map keyOf)
    page.Handed.AddRange(theirs |> List.map _.Id)

/// The change's job ran and left it in no queue (nothing to store, or
/// refused without one): it is not left behind in the browser either.
let release (page: Page) (commitId: string) =
    async {
        if page.Incoming |> List.exists (fun change -> change.Id = commitId) then
            page.Incoming <- page.Incoming |> List.filter (fun change -> change.Id <> commitId)

            match page.Opened with
            | Some state when state.Owned.IsSome && page.Stored.Contains commitId -> do! page.StoreAgain ()
            | _ -> ()
    }
