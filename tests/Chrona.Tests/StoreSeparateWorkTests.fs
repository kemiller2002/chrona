/// A person overrules "Duplicate": an observation taken for the same work as
/// another is separate work once they say so, and only then.
[<Xunit.Collection("Store")>]
module Chrona.Tests.StoreSeparateWorkTests

open System
open Xunit
open Arca
open Chrona.Domain
open Chrona.Domain.Diagnostics
open Chrona.Engine.App
open Chrona.Engine.App.ModelPorts
open Chrona.Engine.App.ModelForms
open Chrona.Engine.App.Model
open Chrona.Engine.App.Update
open Chrona.Application
open Chrona.Integration.TimeObservationV1
open Chrona.Tests.StoreBrowserFixture
open Chrona.Tests.StoreDeviceFixture
open Chrona.Tests.StoreFixtures

let private serialized (observation: TimeObservation) = serialize observation

let private open' (github: InMemoryStore) (browser: Browser) =
    let device = Device(github, RepositoryVisibility.Private, "production", browser)
    device.Open()
    device

/// Two observations with one source, project and time, for different work.
let private twoAlike (timing: string -> Timing) =
    let github = InMemoryStore()
    let first = open' github (Browser())
    record first "08:00" "08:30" "Setup"

    let file id item text =
        fileInInbox github "github" id (serialized { observedWork id (project first.Model) 9 with Timing = timing id; WorkItemId = Some item; Description = Some text })

    file "a" "PR-7" "Reviewed PR 7"
    file "b" "PR-9" "Fixed the login fault"
    github

let private halfHours () = twoAlike (fun _ -> Duration 30)

let private goTo (device: Device) (id: string) = device.Send(LocationMoved $"#/candidates/CAND-github-{id}")

let private accept (device: Device) (id: string) =
    goTo device id
    device.Ui("candidateActivityType", activityType device.Model)
    device.Ui("candidatePurpose", "Delivery")
    device.Ui("acceptCandidate", "")

let private disposition (device: Device) (id: string) =
    (device.Model.Candidates |> List.find (fun c -> c.CandidateId = $"CAND-github-{id}")).Disposition

let private minutes (device: Device) = device.Model.Ledger.Activities |> Map.toList |> List.sumBy (fun (_, a) -> a.Minutes)

let private openPath = orgPath "records/chrona.candidate/open/CAND-github-b.json"
let private decidedPath = orgPath "records/chrona.candidate/decided/2026/10/CAND-github-b.json"

[<Fact>]
let ``work taken for a duplicate is saved once the person says it is separate, and every device reads both`` () =
    let github = halfHours ()
    let device = open' github (Browser())
    Assert.Equal(Observations.Duplicate "CAND-github-a", disposition device "b")

    // It cannot be accepted as it stands, and the page offers the choice instead.
    goTo device "b"
    Assert.False(viewFlag "candidateDecidable" device.Model)
    Assert.True(viewFlag "candidateTakenForSame" device.Model)
    Assert.Contains("Reviewed PR 7", viewText "candidateSameAs" device.Model)

    device.Ui("separateWork", "")
    Assert.Empty device.Model.Store.Pending
    Assert.Empty device.Model.Store.Conflicts
    Assert.Equal(Observations.Pending, disposition device "b")
    Assert.False(viewFlag "candidateTakenForSame" device.Model)
    Assert.True(viewFlag "candidateDecidable" device.Model)
    Assert.Contains("separate work", device.Model.Announcement)
    // Saying so records no time by itself.
    Assert.Equal(30, minutes device)

    accept device "b"
    accept device "a"
    let reader = open' github (Browser())
    Assert.Equal(90, minutes reader)
    Assert.Equal<string list>([ "Fixed the login fault"; "Reviewed PR 7"; "Setup" ], descriptions reader)
    // Who said it was separate, and that it had been taken for the other, stays.
    let decisions = (reader.Model.Candidates |> List.find (fun c -> c.CandidateId = "CAND-github-b")).Decisions
    Assert.Equal<string list>([ "chrona"; octocat.ActorId; octocat.ActorId ], decisions |> List.map _.By)
    Assert.Equal(Observations.Duplicate "CAND-github-a", decisions.Head.Disposition)
    Assert.Equal(Observations.Pending, decisions[1].Disposition)

[<Fact>]
let ``the choice is stored, and reading the records or the inboxes again never asks or undoes it`` () =
    let github = halfHours ()
    let device = open' github (Browser())
    goTo device "b"
    device.Ui("separateWork", "")
    Assert.Contains(openPath, storedPaths github)
    Assert.DoesNotContain(decidedPath, storedPaths github)

    // The producer files the same observation again: it is not judged again.
    fileInInbox github "github" "b" (serialized { observedWork "b" (project device.Model) 9 with Timing = Duration 30 })
    let reader = open' github (Browser())
    reader.Ui("readInboxes", "")
    Assert.Equal(Observations.Pending, disposition reader "b")
    goTo reader "b"
    Assert.False(viewFlag "candidateTakenForSame" reader.Model)
    accept reader "b"
    Assert.Equal(60, minutes reader)

[<Fact>]
let ``a duplicate stays one through reloads, retries and syncs until the person decides`` () =
    let github, browser = halfHours (), Browser()
    let device = open' github browser
    accept device "b"
    Assert.Equal<string list>([ "CHRONA.LIFECYCLE.ILLEGAL_TRANSITION" ], device.Model.Problems[CandidateForm] |> List.map code)
    device.Ui("readInboxes", "")
    device.Offline <- true
    record device "10:00" "10:10" "Offline"
    device.Offline <- false
    device.Wake()
    device.Close()
    let again = open' github browser
    Assert.Equal(Observations.Duplicate "CAND-github-a", disposition again "b")
    Assert.Equal(40, minutes again)

[<Fact>]
let ``time that really overlaps is still refused after the person says it is separate`` () =
    let begins = DateTimeOffset(2026, 10, 7, 9, 0, 0, TimeSpan.FromHours -4.0)
    let github = twoAlike (fun _ -> Interval(begins, begins.AddMinutes 45.0))
    let device = open' github (Browser())
    accept device "a"
    goTo device "b"
    device.Ui("separateWork", "")
    accept device "b"
    Assert.Equal<string list>([ "CHRONA.OVERLAP.OVERLAPS_ACTIVITY" ], device.Model.Problems[CandidateForm] |> List.map code)
    Assert.Equal(75, minutes device)

[<Fact>]
let ``said offline, separate work is sent once and accepted once, even after a reload in a later month`` () =
    let github, browser = halfHours (), Browser()
    let device = open' github browser
    goTo device "b"
    device.Offline <- true
    device.Ui("separateWork", "")
    accept device "b"
    Assert.Equal(2, device.Model.Store.Pending.Length)
    device.Close()

    let later = Device(github, RepositoryVisibility.Private, "production", browser)
    later.Now <- DateTimeOffset(2026, 12, 3, 9, 0, 0, TimeSpan.FromHours -5.0)
    later.Open()
    Assert.Empty later.Model.Store.Conflicts
    Assert.Empty(queued browser)
    let reader = open' github (Browser())
    Assert.Equal(60, minutes reader)

[<Fact>]
let ``said on two devices at once, the second is told it was decided elsewhere, and nothing is counted twice`` () =
    let github = halfHours ()
    let one, two = open' github (Browser()), open' github (Browser())
    goTo two "b"
    accept one "a"
    goTo one "b"
    one.Ui("separateWork", "")
    accept one "b"
    two.Ui("separateWork", "")

    match two.Model.Store.Conflicts with
    | [ { Divergences = [ Reconcile.CandidateChanged _ ] } ] -> ()
    | other -> failwith $"%A{other}"

    Assert.Equal(90, minutes (open' github (Browser())))

[<Fact>]
let ``an acceptance refused and tried again no longer waits for a decision`` () =
    let github = halfHours ()
    let device = open' github (Browser())
    device.Forbidding <- Some(StorageFailure.Refused WriteRefusal.ReadOnlyAccess)
    accept device "a"
    device.Forbidding <- None
    Assert.Equal(Observations.Pending, disposition device "a")
    let case = device.Model.Store.Conflicts |> List.exactlyOne
    device.Offline <- true
    device.Ui("retryChange", case.Id, "")

    match disposition device "a" with
    | Observations.Accepted _ -> ()
    | other -> failwith $"%A{other}"

    device.Offline <- false
    device.Wake()
    Assert.Empty device.Model.Store.Conflicts
    Assert.Equal(60, minutes (open' github (Browser())))

[<Fact>]
let ``the waiting list says when another observation was taken for the same work`` () =
    let device = open' (halfHours ()) (Browser())
    device.Send(LocationMoved "#/candidates")
    Assert.Contains("1 taken for the same work", rowText "candidateList" "detail" device.Model)
    goTo device "b"
    device.Ui("separateWork", "")
    device.Send(LocationMoved "#/candidates")
    Assert.DoesNotContain("taken for the same work", rowText "candidateList" "detail" device.Model)
