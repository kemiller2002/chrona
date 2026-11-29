/// Publication transport and stored publication records (WI-0061,
/// DF-CHRONA-2026-0008; requirements expansion 17, 26, 39 and 45;
/// scenarios 35-38): every message is recorded before it is sent, sent
/// again as the same message after a failure or a lost answer, never sent
/// again once Summa accepted or refused it, and Summa's feedback is applied
/// exactly once. Against a fake Summa endpoint that reads the contract with
/// Summa's own codec, and Arca's in-memory provider.
///
/// Not a real Summa: the end-to-end check waits on a deployment
/// (Summa WI-0036).

module Chrona.Tests.SummaStorageTests

open System
open Xunit
open Arca
open Summa.Contracts.ChronaBilling.V1
open Chrona.Tests.Support
open Chrona.Domain.Diagnostics
open Chrona.Domain.Time
open Chrona.Domain.Ledger
open Chrona.Domain.Billing
open Chrona.Domain.Review
open Chrona.Summa

module A = Chrona.Domain.Activity
module Fixture = Chrona.Tests.PersistenceFixture
open Chrona.Tests.SummaTransportFixture

// ---- Stored as Arca records -------------------------------------------------------------

let private commit (loaded: PublicationRecord.Loaded) (after: Outbox.Outbox) (state: InMemoryState) =
    let changes = PublicationRecord.changes loaded after |> ok
    let operation = Chrona.Domain.Storage.operation Fixture.ns (Fixture.operationContext ()) "publish time" changes |> ok

    match InMemory.commit operation state with
    | Ok receipt, next -> PublicationRecord.committed after receipt loaded, next
    | Error failure, _ -> failwith $"%A{failure}"

let rec private readAll (folder: RelativePath) (state: InMemoryState) : StoredObject list =
    match InMemory.list Fixture.ns folder state |> fst with
    | Error _ -> []
    | Ok listing ->
        listing.Entries
        |> List.collect (fun entry ->
            if entry.IsFolder then
                readAll entry.Path state
            else
                match InMemory.read Fixture.ns entry.Path state |> fst |> ok with
                | ReadOutcome.Found found -> [ found ]
                | _ -> [])

let private reload (state: InMemoryState) =
    PublicationRecord.folders () |> ok |> List.collect (fun folder -> readAll folder state) |> PublicationRecord.load

[<Fact>]
let ``publication records and feedback receipts are stored, read back as they were, and feedback is not applied again`` () =
    let workflow, outbox = published ()
    let summa = FakeSumma(Feedback = [ invoiced "pub-org_acme-A1-r1" "A1" "org_acme" ])
    let loaded, state = commit PublicationRecord.none outbox InMemory.empty

    // Stored before sending: a reload has both, pending.
    let read = reload state
    Assert.Empty(read.Problems)
    Assert.Equal<Map<string, Outbox.Entry>>(outbox.Entries, read.Outbox.Entries)

    // The exchange's result is stored as one commit: deliveries updated, the receipt created.
    let exchanged = run summa (later 5) (workflow, read.Outbox)
    let _, state = commit read exchanged.Outbox state
    let read = reload state
    Assert.Empty(read.Problems)
    Assert.Equal<Map<string, Outbox.Entry>>(exchanged.Outbox.Entries, read.Outbox.Entries)
    Assert.Equal(1, read.Outbox.Feedback.Count)

    // A reloaded workflow knows what was published and invoiced, from the records alone.
    let restored = Outbox.restore read.Outbox { exchanged.Workflow with Publications = Map.empty; Invoices = Map.empty }
    Assert.Equal<Map<string, PublicationRecord>>(exchanged.Workflow.Publications, restored.Publications)
    Assert.Equal<Map<string, InvoiceReport>>(exchanged.Workflow.Invoices, restored.Invoices)

    // The same feedback after the reload is not applied again.
    let again = run summa (later 10) (restored, read.Outbox)
    Assert.Empty(again.Received)
    Assert.Equal(Ok [], PublicationRecord.changes read again.Outbox)
    ignore loaded

[<Fact>]
let ``a second device cannot apply the same feedback again: its receipt already exists`` () =
    let workflow, outbox = published ()
    let loaded, state = commit PublicationRecord.none outbox InMemory.empty
    let feedback = [ invoiced "pub-org_acme-A1-r1" "A1" "org_acme" ]

    // Two devices decide on the same stored outbox.
    let _, first, _ = Transport.applyFeedback (later 5) "org_acme" feedback (workflow, loaded.Outbox)
    let _, second, _ = Transport.applyFeedback (later 6) "org_acme" feedback (workflow, loaded.Outbox)
    let _, state = commit loaded first state

    // The second device's create of the same receipt is refused by the store.
    let changes = PublicationRecord.changes loaded second |> ok
    let operation = Chrona.Domain.Storage.operation Fixture.ns (Fixture.operationContext ()) "receive feedback" changes |> ok

    match InMemory.commit operation state with
    | Error _, _ -> ()
    | Ok _, _ -> failwith "the same feedback was stored twice"

    Assert.Equal(1, (reload state).Outbox.Feedback.Count)

[<Fact>]
let ``a stored publication without its source activity or revision is reported, never trusted`` () =
    let workflow, outbox = published ()

    Assert.Empty(PublicationRecord.unsourced workflow.Ledger.Activities outbox)

    let missing = workflow.Ledger.Activities.Remove "A2"
    let behind = workflow.Ledger.Activities.Add("A1", { workflow.Ledger.Activities["A1"] with Revision = 0 })

    Assert.Equal<string list>([ "CHRONA.INTEGRITY.PUBLICATION_WITHOUT_SOURCE" ], PublicationRecord.unsourced missing outbox |> List.map code)
    Assert.Equal<Diagnostic list>([ PublicationWithoutSource "pub-org_acme-A1-r1" ], PublicationRecord.unsourced behind outbox)

[<Fact>]
let ``a stored publication that disagrees with its message is reported and left as it is`` () =
    let _, outbox = published ()
    let _, state = commit PublicationRecord.none outbox InMemory.empty
    let entry = outbox.Entries["pub-org_acme-A1-r1"]
    let path = PublicationRecord.entryPath entry |> ok
    let stored = Fixture.storedContent path state

    // Edited outside Chrona: the record says revision 2, its message revision 1.
    let forged =
        { Id = RecordId.create entry.MessageId |> ok
          Type = PublicationRecord.publicationType
          SchemaVersion = 1
          Mutability = Mutability.Mutable
          Body = PublicationRecord.entryBody { entry with Revision = 2 } }
        |> Record.encode Record.DefaultMaxBytes
        |> ok

    let read = PublicationRecord.load [ { stored with Content = forged } ]
    Assert.Empty(read.Outbox.Entries)
    Assert.Equal<string list>([ "CHRONA.STORAGE.INVALID_RECORD" ], read.Problems |> List.map code)

    // It is not written over on a guess.
    match PublicationRecord.changes read outbox with
    | Error [ UnstorableRecord("pub-org_acme-A1-r1", _) ] -> ()
    | other -> failwith $"%A{other}"

[<Fact>]
let ``a message the contract refuses is never recorded`` () =
    let blank =
        PublicationWithdrawn
            { PublicationId = "pub-org_acme-A1-r1"
              Source = { OrganizationId = "org_acme"; ActivityId = "A1"; Revision = 0 }
              Reason = Voided
              WithdrawnAt = approver.At }

    Assert.Equal(Error [ PublicationWithoutSource "pub-org_acme-A1-r1" ], Outbox.entryOf approver.At blank)

    let invalid =
        PublicationWithdrawn
            { PublicationId = " "
              Source = { OrganizationId = "org_acme"; ActivityId = "A1"; Revision = 2 }
              Reason = Voided
              WithdrawnAt = approver.At }

    match Outbox.entryOf approver.At invalid with
    | Error [ InvalidContractMessage _ ] -> ()
    | other -> failwith $"%A{other}"
