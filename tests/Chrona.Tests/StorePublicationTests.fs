/// The stored outbox in the application (WI-0089; requirements expansion 17,
/// 34, 39 and 45; DF-CHRONA-2026-0008): the publication records and Summa's
/// feedback receipts are read through the store port from GitHub with the
/// records, validated, and shown as obligations; handing a batch over and
/// pasting feedback are made durable in one commit with the activities they
/// change. Against Arca's in-memory GitHub and a Summa that is only the text
/// of its messages: the real end-to-end check waits on Summa's deployment
/// (Summa WI-0036).
[<Xunit.Collection("Store")>]
module Chrona.Tests.StorePublicationTests

open System
open Xunit
open Arca
open Chrona.Domain
open Chrona.Domain.Diagnostics
open Chrona.Engine.App
open Chrona.Engine.App.ModelPorts
open Chrona.Engine.App.Update
open Chrona.Application
open Chrona.Summa
open Chrona.Tests.StoreBrowserFixture
open Chrona.Tests.StoreDeviceFixture
open Chrona.Tests.StoreFixtures
open Chrona.Tests.SummaTransportFixture

let private config = configuration "production"
let private folder = folderOf config

/// An organization whose person recorded two activities, and a second device
/// that has not opened the records yet.
let private recorded () =
    let github = InMemoryStore()
    let first = Device(github, RepositoryVisibility.Private, "production")
    first.Open()
    record first "08:00" "08:30" "Setup"
    record first "09:00" "09:45" "Pairing"
    github, first

/// What the first device recorded, approved, staged and published, as
/// Chrona's rules make it. `revision` raises the revision the messages name.
let private publishedFrom (device: Device) (revision: int) =
    let ledger = device.Model.Ledger
    let ids = ledger.Activities |> Map.toList |> List.map fst
    let first = ledger.Activities |> Map.toList |> List.head |> snd

    let ledger =
        { ledger with
            Activities = ledger.Activities |> Map.map (fun _ a -> { a with Revision = revision }) }

    let day = first.Occurrence.LocalDate

    let staged =
        Review.start ledger
        |> Review.submit actor "S1" (day, day) ids
        |> ok
        |> Review.approve SummaTransportFixture.config approver "S1" None
        |> ok
        |> Review.stage SummaTransportFixture.config policies approver ids
        |> ok

    ids
    |> List.fold
        (fun (workflow, outbox) id ->
            let workflow, outbox, _ = Outbox.publish SummaTransportFixture.config policies approver id (workflow, outbox) |> ok
            workflow, outbox)
        (staged, Outbox.empty)

let mutable private sequence = 0

/// Chrona's own commit of these changes: what a publishing Chrona writes.
let private commit (github: InMemoryStore) (changes: Change list) =
    sequence <- sequence + 1

    let context: Storage.OperationContext =
        { Actor = { Kind = ActorKind.Human; Id = ActorId.create "github:583231" |> ok }
          ProviderIdentity = None
          CorrelationId = CorrelationId.create $"seed-{sequence}" |> ok
          IdempotencyKey = IdempotencyKey.create $"idem-seed-{sequence}" |> ok
          At = DateTimeOffset(2026, 10, 8, 12, 0, 0, TimeSpan.Zero) }

    match Storage.operation folder context "seed" changes |> ok |> github.Provider.Commit |> Async.RunSynchronously with
    | Ok _ -> ()
    | Error failure -> failwith $"%A{failure}"

/// Stores the outbox and, where asked, the activities as the workflow left them.
let private store (github: InMemoryStore) (workflow: Review.Workflow) (outbox: Outbox.Outbox) (activities: bool) =
    let activityChanges =
        if not activities then
            []
        else
            workflow.Ledger.Activities
            |> Map.toList
            |> List.map (fun (_, a) ->
                let path = ActivityRecord.path a |> ok

                match github.Provider.Read folder path |> Async.RunSynchronously |> ok with
                | ReadOutcome.Found found -> Change.Update(path, ActivityRecord.encode a |> ok, found.Revision)
                | other -> failwith $"%A{other}")

    commit github (activityChanges @ (PublicationRecord.changes PublicationRecord.none outbox |> ok))

let private open' (github: InMemoryStore) =
    let device = Device(github, RepositoryVisibility.Private, "production")
    device.Open()
    device

let private obligationIds (device: Device) =
    match (Project.project device.Model |> Map.ofList)["obligations"] with
    | Chrona.Engine.View.Items rows ->
        rows
        |> List.choose (List.tryPick (function "id", Chrona.Engine.View.Text id -> Some id | _ -> None))
    | other -> failwith $"%A{other}"

let private announced (device: Device) = device.Model.Announcement
let private pathsUnder (github: InMemoryStore) (prefix: string) = storedPaths github |> List.filter (fun p -> p.Contains prefix)

// ---- Read through the store port, validated, shown as obligations -----------------------

[<Fact>]
let ``the stored outbox is read with the records and what is unsettled is an obligation`` () =
    let github, first = recorded ()
    let workflow, outbox = publishedFrom first 1
    let ids = outbox.Entries |> Map.toList |> List.map fst
    // One was refused by Summa; feedback for a publication Chrona never recorded was not applied.
    let outbox = Outbox.refuse (later 5).At "the project is closed in Summa" ids.Head outbox
    let _, outbox, receipt = Outbox.receive (later 6) "org_acme" (invoiced "pub-org_acme-X9-r1" "X9" "org_acme") (workflow, outbox)
    Assert.Equal(Outbox.NotApplied [ UnknownPublication "pub-org_acme-X9-r1" ], receipt.Outcome)
    store github workflow outbox true

    let device = open' github
    let status = device.Model.Publications

    Assert.True(status.Known)
    Assert.Equal<string list>([ ids[1] ], status.Awaiting)
    Assert.Equal(outbox.Entries[ids[1]].Text, status.Batch)
    Assert.Equal<string list>([ ids.Head ], status.Refused |> List.map (fun (id, _, _) -> id))
    Assert.Equal("the project is closed in Summa", status.Refused |> List.map (fun (_, _, reason) -> reason) |> List.exactlyOne)
    Assert.Equal<string list>([ "CHRONA.PUBLICATION.UNKNOWN" ], status.NotApplied |> List.map (fun (_, _, codes) -> codes))
    // Nothing the person must read about the records themselves.
    Assert.Empty(device.Model.Store.Integrity)

    let obligations = obligationIds device
    Assert.Contains("summa-refused", obligations)
    Assert.Contains("summa-feedback", obligations)
    Assert.Contains("summa-handoff", obligations)

    // Seen under More, where the obligations lead.
    Assert.True(viewFlag "hasPublications" device.Model)
    Assert.True(viewFlag "hasPublicationRefused" device.Model)
    Assert.True(viewFlag "hasPublicationNotApplied" device.Model)

    // Every device reads the same.
    let other = open' github
    Assert.Equal(status, other.Model.Publications)

[<Fact>]
let ``a store with no publications has none to show, and the records still open`` () =
    let _, first = recorded ()
    Assert.True(first.Model.Publications.Known)
    Assert.Equal<string list>([], first.Model.Publications.Awaiting)
    Assert.DoesNotContain("summa-handoff", obligationIds first)

[<Fact>]
let ``time Summa asked to have adjusted is an obligation`` () =
    let github, first = recorded ()
    let workflow, outbox = publishedFrom first 1

    let adjusted =
        { workflow with
            Ledger =
                { workflow.Ledger with
                    Activities = workflow.Ledger.Activities |> Map.map (fun _ a -> { a with Publication = Activity.AdjustmentRequired }) } }

    store github adjusted outbox true
    let device = open' github
    Assert.Contains("summa-adjustment", obligationIds device)

[<Fact>]
let ``a publication whose source is held at an earlier revision is reported, never trusted`` () =
    let github, first = recorded ()
    let workflow, outbox = publishedFrom first 5
    // The activities stay at the revision the person recorded.
    store github workflow outbox false

    let device = open' github
    let codes = device.Model.Store.Integrity |> List.map code |> List.distinct
    Assert.Equal<string list>([ "CHRONA.INTEGRITY.PUBLICATION_WITHOUT_SOURCE" ], codes)

[<Fact>]
let ``a stored publication that is not a valid record is reported and left as it is`` () =
    let github, first = recorded ()
    let workflow, outbox = publishedFrom first 1
    store github workflow outbox true
    let entry = outbox.Entries |> Map.toList |> List.head |> snd
    let path = PublicationRecord.entryPath entry |> ok |> RelativePath.render
    github.WriteExternally(folder.Location, orgPath path, Some """{"not":"a record"}""")

    let device = open' github
    Assert.Equal<string list>([ "CHRONA.STORAGE.INVALID_RECORD" ], device.Model.Store.Integrity |> List.map code)
    // The second message is still read.
    Assert.Equal(1, device.Model.Publications.Awaiting.Length)

// ---- The hand-off batch, made durable ---------------------------------------------------

[<Fact>]
let ``a batch handed over is recorded in one commit, once, on every device`` () =
    let github, first = recorded ()
    let workflow, outbox = publishedFrom first 1
    store github workflow outbox true

    let device = open' github
    let awaiting = device.Model.Publications.Awaiting
    Assert.Equal(2, awaiting.Length)
    Assert.Equal(2, device.Model.Publications.Batch.Split('\n').Length)

    let commits = github.State.History.Length
    device.Publish(HandedOff awaiting)

    Assert.Equal(commits + 1, github.State.History.Length)
    Assert.Equal("2 marked as handed over to Summa.", announced device)
    Assert.Empty(device.Model.Publications.Awaiting)
    Assert.Equal(2, device.Model.Publications.Delivered)
    Assert.DoesNotContain("summa-handoff", obligationIds device)

    // Again, nothing is waiting: nothing is written.
    device.Publish(HandedOff awaiting)
    Assert.Equal(commits + 1, github.State.History.Length)
    Assert.Contains("None of these messages is waiting", announced device)

    let other = open' github
    Assert.Empty(other.Model.Publications.Awaiting)
    Assert.Equal(2, other.Model.Publications.Delivered)

[<Fact>]
let ``a device that was beaten to the hand-off changes nothing and says so`` () =
    let github, first = recorded ()
    let workflow, outbox = publishedFrom first 1
    store github workflow outbox true

    let slow = open' github
    let quick = open' github
    quick.Publish(HandedOff quick.Model.Publications.Awaiting)
    let commits = github.State.History.Length

    // The slow device still shows them as waiting; what is stored decides.
    Assert.Equal(2, slow.Model.Publications.Awaiting.Length)
    slow.Publish(HandedOff slow.Model.Publications.Awaiting)
    Assert.Equal(commits, github.State.History.Length)
    Assert.Empty(slow.Model.Publications.Awaiting)

// ---- Summa's feedback, applied once with its effect -------------------------------------

[<Fact>]
let ``pasted feedback is applied once, in the same commit as the activity it changes`` () =
    let github, first = recorded ()
    let workflow, outbox = publishedFrom first 1
    let outbox = outbox.Entries |> Map.fold (fun current id _ -> Outbox.delivered (later 1).At id current) outbox
    store github workflow outbox true

    let device = open' github
    let id, entry = outbox.Entries |> Map.toList |> List.head
    let feedback = invoiced id entry.ActivityId "org_acme"
    let commits = github.State.History.Length

    device.Publish(FeedbackPasted feedback)

    // The receipt, the activity and its audit entry land together.
    Assert.Equal(commits + 1, github.State.History.Length)
    Assert.Equal("1 applied.", announced device)
    Assert.Equal(Activity.InvoicedExternally, device.Model.Ledger.Activities[entry.ActivityId].Publication)
    Assert.Equal(1, pathsUnder github "records/chrona.summa-feedback/2026/" |> List.length)

    // The same feedback again, here or on another device, changes nothing.
    device.Publish(FeedbackPasted feedback)
    Assert.Equal(commits + 1, github.State.History.Length)
    Assert.Equal("0 applied, 1 already received.", announced device)

    let other = open' github
    Assert.Equal(Activity.InvoicedExternally, other.Model.Ledger.Activities[entry.ActivityId].Publication)
    other.Publish(FeedbackPasted feedback)
    Assert.Equal(commits + 1, github.State.History.Length)

[<Fact>]
let ``feedback that cannot be applied is kept with why, changes no time, and is an obligation`` () =
    let github, first = recorded ()
    let workflow, outbox = publishedFrom first 1
    store github workflow outbox true
    let device = open' github
    let before = device.Model.Ledger

    device.Publish(FeedbackPasted(invoiced "pub-org_acme-X9-r1" "X9" "org_acme" + "\n" + invoiced "pub-org_other-A1-r1" "A1" "org_other"))

    Assert.Equal("0 applied, 2 kept without being applied, with why.", announced device)
    Assert.Equal<Map<string, Activity.Activity>>(before.Activities, device.Model.Ledger.Activities)

    let codes = device.Model.Publications.NotApplied |> List.map (fun (_, _, codes) -> codes) |> List.sort
    Assert.Equal<string list>([ "CHRONA.AUTH.ORGANIZATION_MISMATCH"; "CHRONA.PUBLICATION.UNKNOWN" ], codes)
    Assert.Contains("summa-feedback", obligationIds device)

    // Kept for every device, and not decided again.
    let other = open' github
    Assert.Equal(2, other.Model.Publications.NotApplied.Length)

[<Fact>]
let ``feedback about time this page has not read reads it first, so it is not lost`` () =
    let github = InMemoryStore()
    let first = Device(github, RepositoryVisibility.Private, "production")
    first.Open()
    record first "08:00" "08:30" "Setup"
    recordOn first "2026-08-12" "August work"
    let workflow, outbox = publishedFrom first 1
    let outbox = outbox.Entries |> Map.fold (fun current id _ -> Outbox.delivered (later 1).At id current) outbox
    store github workflow outbox true

    // A page that opened on the current month: the published time was not read.
    let device = open' github
    let august = outbox.Entries |> Map.toList |> List.map snd |> List.find (fun e -> not (device.Model.Ledger.Activities.ContainsKey e.ActivityId))
    let id, entry = august.MessageId, august
    device.Publish(FeedbackPasted(invoiced id entry.ActivityId "org_acme"))

    Assert.Equal("1 applied.", announced device)
    Assert.Equal(Activity.InvoicedExternally, device.Model.Ledger.Activities[entry.ActivityId].Publication)

[<Fact>]
let ``nothing is changed while GitHub cannot be reached`` () =
    let github, first = recorded ()
    let workflow, outbox = publishedFrom first 1
    store github workflow outbox true
    let device = open' github
    let commits = github.State.History.Length

    device.Offline <- true
    device.Publish(HandedOff device.Model.Publications.Awaiting)
    Assert.Equal(commits, github.State.History.Length)
    Assert.Contains("Nothing changed", announced device)
    Assert.Equal(2, device.Model.Publications.Awaiting.Length)
