/// Periods under review on Arca (WI-0036): requirements expansion 14, 15 and
/// 26 (the submitted-period restriction).
module Chrona.Tests.PeriodReviewTests

open System
open Xunit
open Chrona.Tests.Support
open Chrona.Domain
open Chrona.Domain.Diagnostics
open Chrona.Domain.Time
open Chrona.Domain.Activity
open Chrona.Domain.Ledger
open Chrona.Domain.Periods
open Chrona.Domain.PeriodReview

let private zone =
    match tryZone "America/New_York" with
    | Ok z -> z
    | Error e -> failwith $"{e}"

let private at (d: int) (h: int) = DateTimeOffset(2026, 10, d, h + 4, 0, 0, TimeSpan.Zero)
let private context performer d = { Performer = performer; At = at d 18; Source = "chrona-web"; Zone = zone; References = references; CorrelationId = None }

let private config approval =
    { defaultConfig "America/New_York" with
        SubmissionExpected = true
        ApprovalRequired = approval }

let private activity id (d: int) =
    let start = at d 9

    { ActivityId = id
      OrganizationId = "ORG-1"
      ActorId = "ACTOR-1"
      Occurrence = occurrence zone start
      Timing = Interval(start, start.AddMinutes 60.0)
      Minutes = 60
      Classification = { ProjectId = "PRJ-1"; ClientId = Some "CLI-1"; EngagementId = None; ActivityTypeId = "ACT-DEV"; Tags = []; Description = "Work"; BusinessPurpose = "Delivery" }
      EntryMethod = Manual
      Billability = Billable
      BillingReference = noBillingReference
      Record = Recorded
      Review = Unsubmitted
      Publication = Unpublished
      Revision = 1
      CreatedAt = at d 8
      LastChangedAt = at d 8
      Reason = None
      WorkItemRef = None
      ExternalRef = None
      Evidence = []
      Lineage = []
      Source = None }

let private ledger (activities: Activity list) : Ledger =
    { Activities = activities |> List.map (fun a -> a.ActivityId, a) |> Map.ofList
      Audit = [] }

// Monday 5 to Sunday 11 October 2026.
let private week = containing (config true) (DateOnly(2026, 10, 7))
let private ok = function Ok value -> value | Error error -> failwith $"%A{error}"

[<Fact>]
let ``a submitted period waits for approval, is closed once approved, and is open again when returned or reopened`` () =
    let start = ledger [ activity "A1" 5; activity "A2" 7 ]
    let c = config true

    let submitted, submission = submit (context "ACTOR-1" 12) c [] "SUB-1" week start |> ok
    Assert.Equal(Submission, submission.Kind)
    Assert.Equal<Review.Covered>([ "A1", 1; "A2", 1 ], submission.Covered)
    Assert.All(submitted.Activities |> Map.toList, fun (_, a) -> Assert.Equal(Submitted, a.Review))
    Assert.Equal(AwaitingApproval submission, stateOf true [ submission ] "ACTOR-1" week)
    Assert.Equal<PeriodReview list>([ submission ], awaitingApproval true [ submission ])

    // Submitting again while it waits is the submitted-period restriction.
    match submit (context "ACTOR-1" 12) c [ submission ] "SUB-2" week submitted with
    | Error [ SubmittedPeriodRestriction s ] -> Assert.Equal(week.Start, s)
    | other -> failwith $"%A{other}"

    let approved, approval = approve (context "MANAGER-1" 13) c [ submission ] "SUB-1" (Some "Thanks") submitted |> ok
    Assert.Equal("MANAGER-1", approval.By)
    Assert.Equal("ACTOR-1", approval.ActorId)
    Assert.Equal(Some "Thanks", approval.Note)
    Assert.All(approved.Activities |> Map.toList, fun (_, a) -> Assert.Equal(Approved, a.Review))
    Assert.Equal(Closed approval, stateOf true [ submission; approval ] "ACTOR-1" week)
    Assert.Empty(awaitingApproval true [ submission; approval ])

    let reopened, reopening = reopen (context "MANAGER-1" 14) c [ submission; approval ] "ACTOR-1" week "A late correction" approved |> ok
    Assert.Equal(Reopening, reopening.Kind)
    Assert.All(reopened.Activities |> Map.toList, fun (_, a) -> Assert.Equal(Reopened, a.Review))
    Assert.Equal(Open, stateOf true [ submission; approval; reopening ] "ACTOR-1" week)

    // Returned for correction: open, with the reason.
    let _, rejection = reject (context "MANAGER-1" 13) c [ submission ] "SUB-1" "Missing a day" submitted |> ok
    Assert.Equal(Returned rejection, stateOf true [ submission; rejection ] "ACTOR-1" week)
    Assert.Equal(Some "Missing a day", rejection.Note)

[<Fact>]
let ``without approval a submitted period is closed at once, and approving is refused`` () =
    let c = config false
    let submitted, submission = submit (context "ACTOR-1" 12) c [] "SUB-1" week (ledger [ activity "A1" 5 ]) |> ok
    Assert.Equal(Closed submission, stateOf false [ submission ] "ACTOR-1" week)

    match approve (context "MANAGER-1" 13) c [ submission ] "SUB-1" None submitted with
    | Error [ ApprovalNotEnabled ] -> ()
    | other -> failwith $"%A{other}"

[<Fact>]
let ``time in a held period is restricted with a stable code, wherever it moves`` () =
    let c = config true
    let _, submission = submit (context "ACTOR-1" 12) c [] "SUB-1" week (ledger [ activity "A1" 5 ]) |> ok
    let reviews = [ submission ]

    match restrictions c reviews [ "ACTOR-1", DateOnly(2026, 10, 9) ] with
    | [ problem ] -> Assert.Equal("CHRONA.REVIEW.SUBMITTED_PERIOD", code problem)
    | other -> failwith $"%A{other}"

    // Another person's time, and the next week, are not held.
    Assert.Empty(restrictions c reviews [ "ACTOR-2", DateOnly(2026, 10, 9); "ACTOR-1", DateOnly(2026, 10, 12) ])

    // Moving time out of a held week touches that week too.
    let before = Map.ofList [ "A1", activity "A1" 5 ]
    let moved = { activity "A1" 12 with Revision = 2 }
    Assert.NotEmpty(restrictions c reviews (touchedBy before [ moved ]))

[<Fact>]
let ``nothing to submit, a missing reason and an unknown submission are refused with stable codes`` () =
    let c = config true

    match submit (context "ACTOR-1" 12) c [] "SUB-1" week (ledger []) with
    | Error [ problem ] -> Assert.Equal("CHRONA.REVIEW.NOTHING_TO_SUBMIT", code problem)
    | other -> failwith $"%A{other}"

    let submitted, submission = submit (context "ACTOR-1" 12) c [] "SUB-1" week (ledger [ activity "A1" 5 ]) |> ok

    match reject (context "MANAGER-1" 13) c [ submission ] "SUB-1" " " submitted with
    | Error [ MissingField "reason" ] -> ()
    | other -> failwith $"%A{other}"

    match approve (context "MANAGER-1" 13) c [ submission ] "SUB-9" None submitted with
    | Error [ problem ] -> Assert.Equal("CHRONA.REVIEW.UNKNOWN_SUBMISSION", code problem)
    | other -> failwith $"%A{other}"

    match reopen (context "ACTOR-1" 13) c [ submission ] "ACTOR-1" week "" submitted with
    | Error [ MissingField "reason" ] -> ()
    | other -> failwith $"%A{other}"

[<Fact>]
let ``a submission whose time changed since is stale and cannot be approved`` () =
    let c = config true
    let submitted, submission = submit (context "ACTOR-1" 12) c [] "SUB-1" week (ledger [ activity "A1" 5 ]) |> ok
    let changed = ledger [ { submitted.Activities["A1"] with Revision = 2; Review = Reopened } ]

    match approve (context "MANAGER-1" 13) c [ submission ] "SUB-1" None changed with
    | Error [ StaleApproval "A1" ] -> ()
    | other -> failwith $"%A{other}"

[<Fact>]
let ``review steps and the period configuration are stored as records and read back exactly`` () =
    let c = config true
    let _, submission = submit (context "ACTOR-1" 12) c [] "SUB-1" week (ledger [ activity "A1" 5 ]) |> ok
    let rejection = { submission with Kind = Rejection; By = "MANAGER-1"; At = at 13 10; Note = Some "Missing a day" }

    for review in [ submission; rejection ] do
        let text = ReviewRecord.encode review |> ok
        let record = Arca.Record.decode Arca.Record.DefaultMaxBytes text |> ok
        Assert.Equal(review, ReviewRecord.ofBody record.Body |> ok)
        Assert.Equal("records/chrona.review/ACTOR-1/2026/10/" + ReviewRecord.idOf review + ".json", ReviewRecord.path review |> ok |> Arca.RelativePath.render)

    // A rejection must say why.
    let text = ReviewRecord.encode { rejection with Note = None } |> ok
    let record = Arca.Record.decode Arca.Record.DefaultMaxBytes text |> ok
    Assert.True(ReviewRecord.ofBody record.Body |> Result.isError)

    for cadence in [ Daily; Weekly; Biweekly(DateOnly(2026, 9, 21)); SemiMonthly; Monthly ] do
        let stored: PeriodConfigRecord.StoredPeriods =
            { Config = { c with Cadence = cadence; WeekStart = DayOfWeek.Sunday }
              Revision = 3
              ChangedBy = "MANAGER-1"
              ChangedAt = at 13 9 }

        let record = Arca.Record.decode Arca.Record.DefaultMaxBytes (PeriodConfigRecord.encode stored |> ok) |> ok
        Assert.Equal(stored, PeriodConfigRecord.ofBody "America/New_York" record.Body |> ok)

    Assert.Equal("records/chrona.configuration/periods.json", PeriodConfigRecord.path () |> ok |> Arca.RelativePath.render)

[<Fact>]
let ``a review step fits what is stored when only the review state differs and the step is legal from it`` () =
    let stored = Stored.load []
    let a = activity "A1" 5
    let snapshot = { stored with Activities = { stored.Activities with Activities = Map.ofList [ "A1", { Activity = a; Path = ActivityRecord.path a |> ok; Revision = Arca.Revision "r1"; ContentHash = "" } ] } }

    match Reconcile.decide snapshot { StoredChanges.nothing with Activities = [ { a with Review = Submitted } ] } with
    | Ok changed -> Assert.Equal(1, changed.Activities.Length)
    | Error divergences -> failwith $"%A{divergences}"

    // Approving time that is not submitted (it was reopened meanwhile) diverges.
    match Reconcile.decide snapshot { StoredChanges.nothing with Activities = [ { a with Review = Approved } ] } with
    | Error [ Reconcile.ActivityChanged _ ] -> ()
    | other -> failwith $"%A{other}"

// ---- Submissions made for another period length ------------------------------------------

let private span (a: int) (b: int) : Period = { Start = DateOnly(2026, 10, a); Finish = DateOnly(2026, 10, b) }

let private submission id (period: Period) covered : PeriodReview =
    { Kind = Submission
      ActorId = "ACTOR-1"
      Period = period
      SubmissionId = id
      By = "ACTOR-1"
      At = at 12 10
      Covered = covered |> List.map (fun id -> id, 1)
      Note = None }

[<Fact>]
let ``the days left of a period are those no submission of that person holds`` () =
    let month = span 1 31
    let week = submission "S1" (span 5 11) []
    let days reviews = unsubmittedDays reviews "ACTOR-1" month
    Assert.Equal<Period list>([ month ], days [])
    Assert.Equal<Period list>([ month ], days [ { week with ActorId = "ACTOR-2" } ])
    Assert.Equal<Period list>([ span 1 4; span 12 31 ], days [ week ])
    Assert.Equal<Period list>([ month ], days [ week; { week with Kind = Reopening; At = at 12 11 } ])
    Assert.Equal<Period list>([ month ], days [ week; { week with Kind = Rejection; At = at 12 11 } ])
    Assert.Equal<Period list>([ span 1 4; span 12 14; span 20 31 ], days [ week; submission "S2" (span 15 19) []; submission "S3" (span 8 11) [] ])
    // One that reaches in from before, and one that covers it all.
    Assert.Equal<Period list>([ span 5 31 ], days [ submission "S1" { month with Start = DateOnly(2026, 9, 28); Finish = DateOnly(2026, 10, 4) } [] ])
    Assert.Empty(days [ submission "S1" { month with Start = DateOnly(2026, 9, 28); Finish = DateOnly(2026, 11, 1) } [] ])

[<Fact>]
let ``only the days left with time are submitted, one submission for each run, and never a day twice`` () =
    let config = config false
    let start = ledger [ activity "A1" 2; activity "A2" 6; activity "A3" 20 ]
    let context = context "ACTOR-1" 30

    // Nothing submitted before: exactly the one submission there always was.
    let whole, one = submit context config [] "SUB-1" (span 1 31) start |> ok
    Assert.Equal(Ok(whole, [ one ]), submitRest context config [] "SUB-1" (span 1 31) start)

    let held, week = submit context config [] "SUB-1" (span 5 11) start |> ok
    Assert.Equal<Diagnostic list>([ SubmittedPeriodRestriction(DateOnly(2026, 10, 5)) ], (match submit context config [ week ] "SUB-2" (span 1 31) held with Error e -> e | Ok _ -> []))
    let all, rest = submitRest context config [ week ] "SUB-2" (span 1 31) held |> ok
    Assert.Equal<(string * Period * Review.Covered) list>([ "SUB-2", span 1 4, [ "A1", 1 ]; "SUB-2-2", span 12 31, [ "A3", 1 ] ], rest |> List.map (fun r -> r.SubmissionId, r.Period, r.Covered))
    Assert.All(all.Activities |> Map.toList, fun (_, a) -> Assert.Equal(Submitted, a.Review))

    // Nothing left with time.
    Assert.Equal<Diagnostic list>([ SubmittedPeriodRestriction(DateOnly(2026, 10, 1)) ], (match submitRest context config (week :: rest) "SUB-3" (span 1 31) all with Error e -> e | Ok _ -> []))
    Assert.Equal<Diagnostic list>([ NoTimeToSubmit(DateOnly(2026, 10, 1)) ], (match submitRest context config [] "SUB-3" (span 1 31) (ledger []) with Error e -> e | Ok _ -> []))

[<Fact>]
let ``submissions stored overlapping before they could not be are each reopened, and a day is open only once neither holds it`` () =
    let config = config false
    let submitted id d = { activity id d with Review = Submitted }
    let start = ledger [ submitted "A1" 2; submitted "A2" 6 ]
    let week, month = submission "S1" (span 5 11) [ "A2" ], submission "S2" (span 1 31) [ "A1"; "A2" ]
    let day (d: int) reviews = restrictions config reviews [ "ACTOR-1", DateOnly(2026, 10, d) ] |> List.length
    let states (l: Ledger) = l.Activities |> Map.toList |> List.map (fun (_, a) -> a.Review)

    let first, reopening = reopen (context "ACTOR-1" 30) config [ week; month ] "ACTOR-1" month.Period "Late" start |> ok
    let reviews = [ week; month; reopening ]
    Assert.Equal<ReviewState list>([ Reopened; Submitted ], states first)
    Assert.Equal((0, 1), (day 2 reviews, day 6 reviews))

    let second, last = reopen (context "ACTOR-1" 30) config reviews "ACTOR-1" week.Period "Late" first |> ok
    Assert.Equal<ReviewState list>([ Reopened; Reopened ], states second)
    Assert.Equal(0, day 6 (reviews @ [ last ]))

[<Fact>]
let ``a period's steps follow their submission, whatever the clocks that made them say`` () =
    let week = span 5 11
    let first = { submission "S1" week [ "A1" ] with At = at 12 14 }
    let step kind (of': PeriodReview) hour = { of' with Kind = kind; At = at 12 hour; Note = Some "Late" }
    let last reviews = stateOf true reviews "ACTOR-1" week

    // Submitted on a device whose clock is ahead of the one that reopened it.
    Assert.Equal(Open, last [ first; step Reopening first 10 ])
    Assert.Equal(Closed(step Approval first 10), last [ first; step Approval first 10 ])
    Assert.Empty(held [ first; step Reopening first 10 ] "ACTOR-1")

    // Submitted offline before another was made, reopened and stored.
    let offline = { submission "S2" week [ "A1" ] with At = at 12 9 }
    let reviews = [ first; step Reopening first 15; offline ]
    Assert.Equal(AwaitingApproval offline, last reviews)
    Assert.Equal<PeriodReview list>([ offline ], awaitingApproval true reviews)
    Assert.Equal<Period list>([], unsubmittedDays reviews "ACTOR-1" week)

    // Returned, then submitted again and reopened: open, not returned.
    let second = { submission "S3" week [ "A1" ] with At = at 12 16 }
    Assert.Equal(Open, last [ first; step Rejection first 15; second; step Reopening second 17 ])
    Assert.Equal(Returned(step Rejection second 17), last [ first; step Reopening first 15; second; step Rejection second 17 ])

[<Fact>]
let ``a week an older Chrona stored submitted twice is open once reopened`` () =
    let week = span 5 11
    let one, two = submission "S1" week [ "A1" ], { submission "S2" week [ "A1" ] with At = at 12 11 }
    let ledger = ledger [ { activity "A1" 6 with Review = Submitted } ]
    let after, reopened = reopenAll (context "ACTOR-1" 13) (config false) [ one; two ] "ACTOR-1" week "Late" ledger |> ok
    Assert.Equal<string list>([ "S2"; "S1" ], reopened |> List.map _.SubmissionId)
    Assert.Equal(2, reopened |> List.map ReviewRecord.idOf |> List.distinct |> List.length)
    Assert.Empty(held ([ one; two ] @ reopened) "ACTOR-1")
    Assert.Equal(Reopened, after.Activities["A1"].Review)
    Assert.Equal(1, after.Audit.Length)
