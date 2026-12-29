/// Observation processing (WI-0050): requirements expansion 19 and scenario
/// tests 25-30 of section 43.
module Chrona.Tests.ObservationTests

open System
open Xunit
open Chrona.Domain
open Chrona.Domain.Diagnostics
open Chrona.Domain.Time
open Chrona.Domain.Activity
open Chrona.Domain.Observations
open Chrona.Tests.Support

let private zone =
    match tryZone "America/New_York" with
    | Ok z -> z
    | Error e -> failwith $"{e}"

let private at (h: int) (m: int) = DateTimeOffset(2026, 10, 7, h, m, 0, TimeSpan.FromHours -4.0)
let private now = at 18 0

let private context: DecisionContext =
    { Ledger = { Performer = "ACTOR-1"; At = now; Source = "chrona-web"; Zone = zone; References = references; CorrelationId = None }
      Zone = zone }

let private observation id (h, m) minutes =
    { ObservationId = id
      SourceSystem = "github"
      OrganizationId = "ORG-1"
      ProjectId = "PRJ-1"
      ActorId = Some "ACTOR-1"
      WorkItemId = Some "GH-42"
      ExternalUrl = Some "https://example.test/pull/42"
      Timing = ObservedInterval(at h m, (at h m).AddMinutes(float minutes))
      Description = Some "Reviewed pull request 42"
      Evidence = [ "pull-request", "https://example.test/pull/42" ]
      ObservedAt = (at h m).AddMinutes(float minutes) }

let private ok result =
    match result with
    | Ok value -> value
    | Error problems -> failwith $"{problems}"

let private refused result =
    match result with
    | Ok _ -> failwith "expected a refusal"
    | Error problems -> problems

let private received (inbox: Inbox) (o: Observation) = record inbox (receive now inbox o)
let private candidate (inbox: Inbox) (o: Observation) = inbox.Candidates[candidateId o.SourceSystem o.ObservationId]
let private reviewed = proposal "ACT-DEV" "Client deliverable"

[<Fact>]
let ``scenario 25: an observation becomes a pending candidate, and acceptance records it with its source`` () =
    let o = observation "OBS-1" (9, 0) 45
    let inbox = received empty o
    let c = candidate inbox o
    Assert.Equal(Pending, c.Disposition)
    Assert.Equal(CandidateRecorded c.CandidateId, inbox.Receipts[("github", "OBS-1")].Outcome)
    // Review is the default: nothing reaches the ledger until someone decides.
    Assert.Equal<Candidate list>([ c ], awaitingReview inbox)

    let inbox, ledger = accept context "A1" c.CandidateId 1 (reviewed o) inbox Ledger.empty |> ok
    let a = ledger.Activities["A1"]
    Assert.Equal(Accepted [ "A1" ], (candidate inbox o).Disposition)
    Assert.Equal(45, a.Minutes)
    Assert.Equal(Imported "github", a.EntryMethod)
    Assert.Equal(PendingClassification, a.Billability)
    Assert.Equal(Some "GH-42", a.WorkItemRef)
    Assert.Equal(Some { SourceSystem = "github"; ObservationId = "OBS-1"; ExternalUrl = Some "https://example.test/pull/42"; IngestedAt = now }, a.Source)
    Assert.Equal<string list>([ "https://example.test/pull/42" ], a.Evidence |> List.map _.Url)
    // The import is audited like any other change (25).
    Assert.Equal("observation:github", (List.last ledger.Audit).Source)
    Assert.Empty(awaitingReview inbox)

[<Fact>]
let ``scenario 26: a candidate changed before acceptance is accepted with changes`` () =
    let o = observation "OBS-1" (9, 0) 45
    let inbox = received empty o
    let changed = { reviewed o with ProjectId = "PRJ-2"; Description = "Code review" }
    let inbox, ledger = accept context "A1" (candidate inbox o).CandidateId 1 changed inbox Ledger.empty |> ok
    Assert.Equal(AcceptedWithChanges [ "A1" ], (candidate inbox o).Disposition)
    Assert.Equal("PRJ-2", ledger.Activities["A1"].Classification.ProjectId)

[<Fact>]
let ``scenario 27: a rejected candidate stays, with its reason; it cannot be decided again`` () =
    let o = observation "OBS-1" (9, 0) 45
    let inbox = received empty o
    let id = (candidate inbox o).CandidateId
    Assert.Equal<Diagnostic list>([ MissingField "reason" ], reject context id 1 " " inbox |> refused)
    let inbox = reject context id 1 "Not billable work" inbox |> ok
    let c = candidate inbox o
    Assert.Equal(Rejected "Not billable work", c.Disposition)
    Assert.Equal<Disposition list>([ Pending; Rejected "Not billable work" ], c.Decisions |> List.map _.Disposition)
    Assert.Equal<Diagnostic list>([ IllegalTransition("Rejected", "decide") ], accept context "A1" id 2 (reviewed o) inbox Ledger.empty |> refused)
    Assert.Equal<Diagnostic list>([ RevisionConflict(1, 2) ], reject context id 1 "again" inbox |> refused)

[<Fact>]
let ``scenario 28: the same observation again is idempotent, and the same work under another id is a duplicate`` () =
    let o = observation "OBS-1" (9, 0) 45
    let inbox = received empty o

    match receive now inbox o with
    | AlreadyReceived receipt -> Assert.Equal(inbox.Receipts[("github", "OBS-1")], receipt)
    | other -> failwith $"{other}"

    let again = { o with ObservationId = "OBS-2" }
    let inbox = received inbox again
    Assert.Equal(Duplicate(candidateId "github" "OBS-1"), (candidate inbox again).Disposition)
    Assert.Equal(CandidateRecorded(candidateId "github" "OBS-2"), inbox.Receipts[("github", "OBS-2")].Outcome)
    Assert.Equal(1, (awaitingReview inbox).Length)
    // Different work from the same source is not a duplicate.
    let other = observation "OBS-3" (11, 0) 45
    Assert.Equal(Pending, (candidate (received inbox other) other).Disposition)

[<Fact>]
let ``scenario 29: a candidate stored without its receipt is repaired, never decided twice`` () =
    let o = observation "OBS-1" (9, 0) 45

    let inbox, receipt =
        match receive now empty o with
        | NewCandidate(c, r) -> { empty with Candidates = Map.ofList [ c.CandidateId, c ] }, r
        | other -> failwith $"{other}"

    // The receipt write failed after the candidate was stored.
    match receive (now.AddMinutes 5.0) inbox o with
    | ReceiptRepair repaired ->
        Assert.Equal(receipt.Outcome, repaired.Outcome)
        let fixedInbox = record inbox (ReceiptRepair repaired)
        Assert.Equal(1, fixedInbox.Candidates.Count)
        Assert.Equal<Decision list>((candidate inbox o).Decisions, (candidate fixedInbox o).Decisions)
    | other -> failwith $"{other}"

[<Fact>]
let ``scenario 30: an invalid payload is told apart from a valid observation that is rejected`` () =
    let receipt = invalid now "github" "OBS-9" [ "$.timing: expected an interval or a duration" ]
    let inbox = recordInvalid empty receipt
    Assert.Equal(InvalidObservation [ "$.timing: expected an interval or a duration" ], inbox.Receipts[("github", "OBS-9")].Outcome)
    Assert.Empty(inbox.Candidates)

    // A readable observation the domain cannot accept as it stands is kept
    // as a candidate needing attention, not discarded.
    let future = { observation "OBS-10" (9, 0) 45 with Timing = ObservedInterval(now, now.AddHours 1.0) }
    let inbox = received inbox future
    Assert.Equal(NeedsAttention [ FutureTime ], (candidate inbox future).Disposition)

[<Fact>]
let ``a trusted source is accepted at once; if its time cannot be recorded it needs attention`` () =
    let policy =
        { SourceSystem = "github"
          AutoAccept = true
          DefaultActivityTypeId = Some "ACT-DEV"
          DefaultBusinessPurpose = Some "Client deliverable" }

    let o = observation "OBS-1" (9, 0) 45
    let inbox, ledger, receipt = ingest context policy "A1" empty Ledger.empty o
    Assert.Equal(Accepted [ "A1" ], (candidate inbox o).Disposition)
    Assert.Equal(CandidateRecorded(candidateId "github" "OBS-1"), receipt.Outcome)

    // Overlapping time from the same source: recorded nowhere, kept for a person.
    let overlap = observation "OBS-2" (9, 30) 30
    let inbox, ledger, _ = ingest context policy "A2" inbox ledger overlap
    Assert.Equal(NeedsAttention [ OverlapsActivity "A1" ], (candidate inbox overlap).Disposition)
    Assert.False(ledger.Activities.ContainsKey "A2")

    // Without a policy the default is review.
    let other = observation "OBS-3" (13, 0) 30
    let inbox, _, _ = ingest context (reviewEverything "github") "A3" inbox ledger other
    Assert.Equal(Pending, (candidate inbox other).Disposition)

[<Fact>]
let ``accepted imports pass the ordinary rules: an unknown project is refused and the candidate waits`` () =
    let o = { observation "OBS-1" (9, 0) 45 with ProjectId = "PRJ-NONE" }
    let inbox = received empty o
    Assert.Equal<Diagnostic list>([ UnknownReference("project", "PRJ-NONE") ], accept context "A1" (candidate inbox o).CandidateId 1 (reviewed o) inbox Ledger.empty |> refused)
    Assert.Equal(Pending, (candidate inbox o).Disposition)

[<Fact>]
let ``imported work across midnight is recorded on each day it was done, together or not at all`` () =
    let begins = DateTimeOffset(2026, 10, 6, 22, 0, 0, TimeSpan.FromHours -4.0)

    let o =
        { observation "OBS-1" (9, 0) 45 with
            Timing = ObservedInterval(begins, begins.AddHours 5.0)
            Evidence = [ "pull-request", "https://example.test/pull/42"; "commit", "abc123" ] }

    let inbox = received empty o
    let id = (candidate inbox o).CandidateId
    let decided, ledger = accept context "A1" id 1 (reviewed o) inbox Ledger.empty |> ok
    let parts = ledger.Activities |> Map.toList |> List.map snd |> List.sortBy interval
    Assert.Equal<(DateOnly * int) list>([ DateOnly(2026, 10, 6), 120; DateOnly(2026, 10, 7), 180 ], parts |> List.map (fun a -> a.Occurrence.LocalDate, a.Minutes))
    Assert.Equal<Timing list>([ Interval(begins, at 0 0); Interval(at 0 0, at 3 0) ], parts |> List.map _.Timing)
    Assert.Equal(Accepted(parts |> List.map _.ActivityId), (candidate decided o).Disposition)
    Assert.Equal(2, ledger.Audit.Length)
    // Each part names the observation; its evidence is not counted twice.
    Assert.All(parts, fun a -> Assert.Equal(Some "OBS-1", a.Source |> Option.map _.ObservationId))
    Assert.Equal<string list>([ "https://example.test/pull/42"; "abc123" ], parts |> List.collect _.Evidence |> List.map _.Label)

    // Time already recorded on the second day refuses both parts.
    let other = observation "OBS-2" (2, 0) 30
    let _, busy = accept context "B1" (candidate (received inbox other) other).CandidateId 1 (reviewed other) (received inbox other) Ledger.empty |> ok
    Assert.Equal<Diagnostic list>([ OverlapsActivity "B1" ], accept context "A1" id 1 (reviewed o) inbox busy |> refused)

    // More than a day in one piece is still refused.
    let endless = { o with ObservationId = "OBS-3"; Timing = ObservedInterval(begins, begins.AddHours 30.0) }
    let waiting = received empty endless
    Assert.Equal<Diagnostic list>([ DailyCapacityExceeded("2026-10-06", 1800) ], accept context "A1" (candidate waiting endless).CandidateId 1 (reviewed endless) waiting Ledger.empty |> refused)

[<Fact>]
let ``imports that follow each other within a minute across midnight are all accepted, in any order, with every minute`` () =
    let after (seconds: int) (minutes: int) = DateTimeOffset(2026, 10, 6, 22, 0, seconds, TimeSpan.FromHours -4.0).AddMinutes(float minutes)
    let accepted (from: DateTimeOffset, until: DateTimeOffset, id: string) ledger =
        let o = { observation id (9, 0) 45 with Timing = ObservedInterval(from, until) }
        let inbox = received empty o
        accept context id (candidate inbox o).CandidateId 1 (reviewed o) inbox ledger |> ok |> snd

    for seconds in 0..59 do
        let at = after seconds
        let first, second, third = (at 0, at 60, "A"), (at 60, at 150, "B"), (at 150, at 180, "C")

        for order in [ [ first; second; third ]; [ third; second; first ]; [ first; third; second ] ] do
            let ledger = order |> List.fold (fun ledger work -> accepted work ledger) Ledger.empty
            let parts = ledger.Activities |> Map.toList |> List.map snd |> List.sortBy interval
            Assert.Equal(180, parts |> List.sumBy _.Minutes)
            let day = parts |> List.filter (fun a -> a.Occurrence.LocalDate = DateOnly(2026, 10, 6)) |> List.sumBy _.Minutes
            Assert.Equal((if seconds = 0 then 120 else 119), day)
            // Each part is where the work was observed, never before it.
            Assert.Equal<(DateTimeOffset * DateTimeOffset) list>(
                [ at 0, at 60; at 60, after 0 120; after 0 120, at 150; at 150, at 180 ],
                parts |> List.choose interval
            )

    // Under a minute before midnight is no entry of its own; its time counts after it.
    let late = accepted (after 30 119, after 30 149, "L") Ledger.empty
    let only = late.Activities |> Map.toList |> List.map snd |> List.exactlyOne
    Assert.Equal((DateOnly(2026, 10, 7), 30), (only.Occurrence.LocalDate, only.Minutes))

    // Split, a part still ends where the work ended.
    let ledger = accepted (after 30 60, after 30 150, "B") Ledger.empty
    let part id minutes : Ledger.SplitPart = { ActivityId = id; Minutes = minutes; Classification = None; EvidenceIds = [] }
    let split = Ledger.execute context.Ledger ledger (Ledger.Split("B-2", 1, [ part "S1" 30; part "S2" 1 ])) |> ok
    Assert.Equal(Some(after 0 150, after 30 150), interval split.Activities["S2"])

[<Fact>]
let ``a person says a duplicate is separate work: it is theirs to decide, remembers what it was taken for, and records no time`` () =
    let o = observation "OBS-1" (9, 0) 45
    let inbox = received (received empty o) { o with ObservationId = "OBS-2" }
    let original, copy = candidate inbox o, candidate inbox { o with ObservationId = "OBS-2" }
    Assert.Equal(Duplicate original.CandidateId, copy.Disposition)
    Assert.Equal(None, separatedFrom copy)

    // Only as it was seen, only once, and only a duplicate.
    Assert.Equal<Diagnostic list>([ RevisionConflict(2, 1) ], separate context copy.CandidateId 2 inbox |> refused)
    Assert.Equal<Diagnostic list>([ IllegalTransition("Candidate", "separate") ], separate context original.CandidateId 1 inbox |> refused)
    let separated = separate context copy.CandidateId 1 inbox |> ok
    let copy = separated.Candidates[copy.CandidateId]
    Assert.Equal((Pending, 2, [ "chrona"; "ACTOR-1" ]), (copy.Disposition, copy.Revision, copy.Decisions |> List.map _.By))
    Assert.Equal(Some original.CandidateId, separatedFrom copy)
    Assert.Equal<Diagnostic list>([ IllegalTransition("Candidate", "separate") ], separate context copy.CandidateId 2 separated |> refused)

    // Received again, it is not judged again.
    let again = received separated { o with ObservationId = "OBS-2" }
    Assert.Equal(copy, again.Candidates[copy.CandidateId])

    // Its record is the one candidates always had, and it is open again.
    let text = CandidateRecord.encode copy |> ok
    let read = Arca.Record.decode Arca.Record.DefaultMaxBytes text |> ok
    Assert.Equal(copy, CandidateRecord.ofBody read.Body |> ok)
    Assert.Equal("records/chrona.candidate/open/CAND-github-OBS-2.json", CandidateRecord.path copy |> ok |> Arca.RelativePath.render)

    // Two at the same clock time still overlap, whoever says they are separate.
    let decided, ledger = accept context "A1" original.CandidateId 1 (reviewed o) separated Ledger.empty |> ok
    Assert.Equal<Diagnostic list>([ OverlapsActivity "A1" ], accept context "A2" copy.CandidateId 2 (reviewed o) decided ledger |> refused)

[<Fact>]
let ``a duplicate that could not be recorded as it is says why once it is separate`` () =
    let future = { observation "OBS-1" (9, 0) 45 with Timing = ObservedInterval(now, now.AddHours 1.0) }
    let inbox = received empty future
    let alike = received inbox { future with ObservationId = "OBS-2" }
    let id = candidateId "github" "OBS-2"

    match alike.Candidates[id].Disposition with
    | Duplicate _ -> ()
    | other -> failwith $"%A{other}"

    match (separate context id 1 alike |> ok).Candidates[id].Disposition with
    | NeedsAttention(_ :: _) -> ()
    | other -> failwith $"%A{other}"
