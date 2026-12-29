/// A device whose clock is behind loses no time: no change is stored as made
/// before what it follows, a record an older Chrona stored that way is read,
/// and where a stored record truly cannot be read its hours are said to be
/// missing wherever time is totalled.
[<Xunit.Collection("Store")>]
module Chrona.Tests.StoreClockTests

open System
open Xunit
open Arca
open Chrona.Domain
open Chrona.Domain.Activity
open Chrona.Domain.Ledger
open Chrona.Engine.App
open Chrona.Engine.App.ModelPorts
open Chrona.Engine.App.ModelForms
open Chrona.Engine.App.Update
open Chrona.Application
open Chrona.Tests.PersistenceFixture
open Chrona.Tests.StoreBrowserFixture
open Chrona.Tests.StoreDeviceFixture
open Chrona.Tests.StoreFixtures

// ---- what is written ---------------------------------------------------------

let private first = activity "A-1" (10, 7) (9, 0) 60
let private second = activity "A-2" (10, 7) (10, 0) 30

let private evidence: Evidence =
    { Id = "EV-1"
      Url = "https://example.test/1"
      Kind = "document"
      Label = "Notes"
      CapturedAt = at 10 7 7 55
      Hash = None
      Source = None
      Notes = None }

let private part id minutes : SplitPart =
    { ActivityId = id
      Minutes = minutes
      Classification = None
      EvidenceIds = [] }

let private noChange: Amendment =
    { Classification = Some { first.Classification with Description = "Corrected" }
      Billability = None
      BillingReference = None
      Retime = None
      Reason = "Typo" }

/// Every command that changes a record, on two entries made at 8:00.
let private commands: (string * (Activity -> Activity) * Command) list =
    [ "amend", id, Amend("A-1", 1, noChange)
      "void", id, Void("A-1", 1, "Not work")
      "restore", (fun a -> { a with Record = Voided "Not work" }), Restore("A-1", 1)
      "split", id, Split("A-1", 1, [ part "A-3" 20; part "A-4" 40 ])
      "merge", id, Merge([ "A-1", 1; "A-2", 1 ], "A-5", None)
      "evidence-link", id, LinkEvidence("A-1", 1, evidence)
      "evidence-unlink", (fun a -> { a with Evidence = [ evidence ] }), UnlinkEvidence("A-1", 1, "EV-1") ]

let commandNames () : obj array seq = commands |> Seq.map (fun (name, _, _) -> [| box name |])

[<Theory>]
[<MemberData(nameof commandNames)>]
let ``no change is stored as made before the revision it follows`` (name: string) =
    let _, prepare, command = commands |> List.find (fun (found, _, _) -> found = name)

    let before =
        { Activities = [ prepare first; second ] |> List.map (fun a -> a.ActivityId, a) |> Map.ofList
          Audit = [] }

    // The device says 7:55: five minutes before the entries were made.
    let after = execute { context with At = at 10 7 7 55 } before command |> ok
    let changed = Persistence.changedBetween before after
    Assert.NotEmpty changed

    for activity in changed do
        Assert.True(activity.LastChangedAt >= activity.CreatedAt, $"{activity.ActivityId} was changed before it was made")

        match before.Activities.TryFind activity.ActivityId with
        | Some followed -> Assert.True(activity.LastChangedAt >= followed.LastChangedAt)
        | None -> ()

[<Fact>]
let ``a change made on a clock that is right keeps its own time`` () =
    let before = { Activities = Map.ofList [ "A-1", first ]; Audit = [] }
    let after = execute { context with At = at 10 7 18 0 } before (Amend("A-1", 1, noChange)) |> ok
    Assert.Equal(at 10 7 18 0, after.Activities["A-1"].LastChangedAt)

// ---- what is read ------------------------------------------------------------

let private stored (activity: Activity) =
    { Path = ActivityRecord.path activity |> ok
      Content = ActivityRecord.encode activity |> ok
      Revision = Revision "r1" }

let private codesOf (activity: Activity) =
    let snapshot = Persistence.load [ stored activity ]
    snapshot.Activities.Count, snapshot.Problems |> List.map Diagnostics.code

[<Fact>]
let ``a record changed on a clock that was behind is read, with its hours`` () =
    let behind = { first with Revision = 2; LastChangedAt = first.CreatedAt.AddMinutes -5.0 }
    let snapshot = Persistence.load [ stored behind ]
    Assert.Empty snapshot.Problems
    // As it is stored, so what follows it is still decided against it.
    Assert.Equal(behind, snapshot.Activities["A-1"].Activity)

    // The next change puts its times in order again.
    let after = execute { context with At = first.CreatedAt.AddMinutes -3.0 } (Persistence.ledgerOf snapshot) (Amend("A-1", 2, noChange)) |> ok
    Assert.True(after.Activities["A-1"].LastChangedAt >= first.CreatedAt)

[<Fact>]
let ``damaged records are still reported, and not read`` () =
    let refused = 0, [ "CHRONA.INTEGRITY.IMPOSSIBLE_REVISION" ]
    // Chrona makes a record and gives it both times at once.
    Assert.Equal(refused, codesOf { first with LastChangedAt = first.CreatedAt.AddMinutes -5.0 })
    Assert.Equal(refused, codesOf { first with Revision = 0 })
    Assert.Equal(refused, codesOf { first with Revision = -1; LastChangedAt = first.CreatedAt.AddMinutes -5.0 })

// ---- on a device -------------------------------------------------------------

let private opened (github: InMemoryStore) =
    let device = Device(github, RepositoryVisibility.Private, "production")
    device.Open()
    device

[<Fact>]
let ``an entry corrected on a device five minutes behind keeps its hours everywhere`` () =
    let github = InMemoryStore()
    let device = opened github
    record device "09:00" "10:00" "Pairing"
    let id = device.Model.Ledger.Activities |> Map.toList |> List.exactlyOne |> fst
    let behind = opened github
    behind.Now <- start.AddMinutes -5.0
    amendFrom behind id "Pairing, corrected"

    let reader = opened github
    Assert.Empty reader.Model.Store.Integrity
    Assert.Equal<string list>([ "Pairing, corrected" ], descriptions reader)
    reader.Send(LocationMoved "#/periods/2026-10-05")
    Assert.Equal("1h", viewText "periodPageExact" reader.Model)

// ---- what cannot be read -----------------------------------------------------

let private damage (github: InMemoryStore) (activity: Activity) =
    let path = ActivityRecord.path activity |> ok |> RelativePath.render
    github.WriteExternally((folderOf (configuration "production")).Location, orgPath path, Some "{ broken")

[<Fact>]
let ``hours that cannot be read are said to be missing from the totals, the period and the export`` () =
    let github = InMemoryStore()
    let device = opened github
    record device "09:00" "10:00" "Pairing"
    record device "11:00" "12:00" "Review"
    Assert.False(viewFlag "timeMissing" device.Model)
    Assert.DoesNotContain("incomplete", UpdateReports.exportText device.Model)
    damage github (device.Model.Ledger.Activities |> Map.toList |> List.map snd |> List.find (fun a -> a.Classification.Description = "Review"))

    let reader = opened github
    Assert.Equal<string list>([ "Pairing" ], descriptions reader)
    Assert.True(viewFlag "timeMissing" reader.Model)
    Assert.Contains("1 stored record in October 2026 cannot be read", viewText "timeMissingText" reader.Model)

    // Where the period is totalled and submitted.
    reader.Send(LocationMoved "#/periods/2026-10-05")
    Assert.Contains("cannot be read", viewText "periodReviewState" reader.Model)
    // Another month's totals miss nothing.
    reader.Send(LocationMoved "#/periods/2026-08-05")
    Assert.DoesNotContain("cannot be read", viewText "periodReviewState" reader.Model)

    // In the report, on paper and in both exports.
    reader.Send(LocationMoved "#/reports?from=2026-10-01&to=2026-10-31")
    Assert.True(viewFlag "reportIncomplete" reader.Model)
    Assert.Contains("1 stored record in October 2026 cannot be read", viewText "reportIncompleteText" reader.Model)
    Assert.Contains("# incomplete: ", UpdateReports.exportText reader.Model)
    reader.Ui("reportFormat", "json")
    Assert.Contains("\"incomplete\": ", UpdateReports.exportText reader.Model)

    reader.Send(LocationMoved "#/reports?from=2026-08-01&to=2026-08-31")
    Assert.False(viewFlag "reportIncomplete" reader.Model)
    Assert.DoesNotContain("incomplete", UpdateReports.exportText reader.Model)
